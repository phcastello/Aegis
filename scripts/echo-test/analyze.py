#!/usr/bin/env python3
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""Reads the recordings of the app's "Teste de eco" and prints whether each way passes.

    python3 scripts/echo-test/analyze.py <folder>

<folder> is searched for the JSON samples the server keeps (origin "echo_test"); nothing else is read. The recordings are
private and never belong in the repository: point this at a copy outside it. Standard library only.

What it measures, for one way at a time (the latest session of that way):
  * the reference she played is lined up with the microphone (delay and gain found on the "alone" stretch);
  * for the app's own canceller (speaker_own) the delayed, scaled reference is taken out of the microphone, the same model
    as HandsFreeBargeInEcho; the other two ways are taken as the phone delivered them;
  * the leak of her voice is learned on the "alone" stretch (how loud the leftover is compared with what she played, and the
    quietest room level). A 100 ms window is "something else" when it is 10 dB above what her voice alone explains, and a
    sound is two such windows in a row;
  * a line is perceived when such a sound starts after the moment it was asked; a false alarm is such a sound in the 60 s
    with nobody but her.
Pass criterion of the design (etapa 4, passo 1): at least 11 of the 12 lines perceived and at most 1 false alarm in the 60 s.
The TV stretch is only counted, for information. It is a small sample: it chooses the way, it promises no percentage.
"""
import base64
import json
import math
import struct
import sys
from operator import mul
from pathlib import Path

RATE = 16000
WINDOW = RATE // 10            # 100 ms
MARGIN_DB = 10.0               # above what her voice alone explains
REF_FLOOR_DB = -50.0           # below this she is taken as silent
MIN_RUN = 2                    # windows in a row that make one sound
MAX_LAG_MS = 600
NEED_PERCEIVED, LINES, MAX_FALSE_ALARMS = 11, 12, 1
WAYS = [("speaker_builtin", "Alto-falante, cancelador do celular"), ("speaker_own", "Alto-falante, cancelador da Aegis"), ("headphones", "Fone")]


def read_wav(text):
    """Samples of a 16 kHz mono 16-bit WAV given as base64."""
    data = base64.b64decode(text)
    if data[:4] != b"RIFF" or data[8:12] != b"WAVE" or data[36:40] != b"data":
        raise ValueError("not the WAV of the app")
    count = struct.unpack_from("<i", data, 40)[0] // 2
    return list(struct.unpack_from(f"<{count}h", data, 44))


def db(square_sum, n):
    return 20 * math.log10(max(math.sqrt(square_sum / max(n, 1)) / 32768.0, 1e-6))


def window_levels(samples):
    """Level in dB of each whole 100 ms window."""
    return [db(sum(x * x for x in samples[i:i + WINDOW]), WINDOW) for i in range(0, len(samples) - WINDOW + 1, WINDOW)]


def _decimate(samples, factor):
    return [sum(samples[i:i + factor]) / factor for i in range(0, len(samples) - factor + 1, factor)]


def fit_echo(mic, ref, limit_seconds=6):
    """Delay (samples) and gain of the reference as it comes back in the microphone: mic[i] is about gain * ref[i - delay].
    Coarse search on 2 kHz averages over the start of the clip, then refined at 16 kHz. Gain 0 when nothing correlates."""
    n = min(len(mic), len(ref), limit_seconds * RATE)
    factor = 8
    m, r = _decimate(mic[:n], factor), _decimate(ref[:n], factor)
    best_lag, best = 0, 0.0
    energy_m = math.sqrt(sum(map(mul, m, m))) or 1.0
    for lag in range(0, MAX_LAG_MS * RATE // 1000 // factor):
        a, b = m[lag:], r[:len(m) - lag]
        e = math.sqrt(sum(map(mul, b, b)))
        if e == 0:
            continue
        c = sum(map(mul, a, b)) / (energy_m * e)
        if c > best:
            best, best_lag = c, lag
    if best < 0.1:
        return 0, 0.0
    centre, best_lag16, best = best_lag * factor, best_lag * factor, -1.0
    for lag in range(max(0, centre - 2 * factor), centre + 2 * factor + 1):
        b = ref[:n - lag]
        c = sum(map(mul, mic[lag:n], b)) / (math.sqrt(sum(map(mul, b, b))) or 1.0)
        if c > best:
            best, best_lag16 = c, lag
    lag = best_lag16
    full_m, full_r = mic[lag:], ref[:len(mic) - lag]
    den = sum(map(mul, full_r, full_r))
    return lag, max(0.0, sum(map(mul, full_m, full_r)) / den) if den else 0.0


def delayed(ref, lag, length):
    return ([0] * lag + ref)[:length] + [0] * max(0, length - lag - len(ref))


def leftover(mic, ref, lag, gain):
    """The microphone with the delayed, scaled reference taken out."""
    shifted = delayed(ref, lag, len(mic))
    return [m - gain * s for m, s in zip(mic, shifted)]


class Way:
    """What her voice alone explains in one way, learned on its 'alone' stretch."""

    def __init__(self, way, alone_mic, alone_ref):
        self.way = way
        self.lag, gain = fit_echo(alone_mic, alone_ref)
        self.gain = gain if way == "speaker_own" else 0.0
        heard = self.heard(alone_mic, alone_ref)
        levels, ref_levels = window_levels(heard), window_levels(delayed(alone_ref, self.lag, len(alone_mic)))
        ratios = sorted(l - r for l, r in zip(levels, ref_levels) if r > REF_FLOOR_DB)
        self.leak = ratios[len(ratios) // 2] if ratios else -120.0
        self.floor = sorted(levels)[len(levels) // 10] if levels else -120.0

    def heard(self, mic, ref):
        return leftover(mic, ref, self.lag, self.gain) if self.gain else list(mic)

    def sounds(self, mic, ref):
        """(start window, windows) of each sound that her voice alone does not explain."""
        levels = window_levels(self.heard(mic, ref))
        ref_levels = window_levels(delayed(ref, self.lag, len(mic)))
        flagged = []
        for level, ref_level in zip(levels, ref_levels):
            expected = max(self.leak + ref_level if ref_level > REF_FLOOR_DB else -120.0, self.floor)
            flagged.append(level > expected + MARGIN_DB)
        found, start = [], None
        for i, flag in enumerate(flagged + [False]):
            if flag and start is None:
                start = i
            elif not flag and start is not None:
                if i - start >= MIN_RUN:
                    found.append((start, i - start))
                start = None
        return found


def way_report(clips):
    """The numbers of one way from its clips, or None when its 'alone' stretch or any of its 12 lines is missing (never a fail for lack of data)."""
    by = lambda part: [c for c in clips if c["part"] == part]
    alone = by("alone")
    if not alone or len(by("phrase")) != LINES:
        return None
    model = Way(clips[0]["way"], alone[0]["mic"], alone[0]["ref"])
    false_alarms = len(model.sounds(alone[0]["mic"], alone[0]["ref"]))
    phrases = by("phrase")
    # A sound that reaches past the moment the line was asked counts; one that ended before it was her own leftover.
    perceived = sum(1 for c in phrases if any((start + length) * WINDOW > c["momentMs"] * RATE // 1000 for start, length in model.sounds(c["mic"], c["ref"])))
    tv = by("tv")
    tv_sounds = len(model.sounds(tv[0]["mic"], tv[0]["ref"])) if tv else None
    return {"lines": len(phrases), "perceived": perceived, "false_alarms": false_alarms, "tv_sounds": tv_sounds,
            "delay_ms": round(model.lag * 1000 / RATE), "leak_db": round(model.leak, 1),
            "passes": perceived >= NEED_PERCEIVED and false_alarms <= MAX_FALSE_ALARMS}


def load(folder):
    """The latest session of each way, from the JSON samples of [folder]."""
    groups = {}
    for path in sorted(Path(folder).rglob("*.json")):
        try:
            sample = json.loads(path.read_text())
            if sample.get("origin") != "echo_test":
                continue
            clip = {"way": sample["echoWay"], "part": sample["echoPart"], "momentMs": sample.get("momentMs") or 0,
                    "mic": read_wav(sample["wav"]), "ref": read_wav(sample["referenceWav"])}
            groups.setdefault((sample["echoWay"], sample["groupId"]), []).append((sample["activatedAt"], clip))
        except (OSError, ValueError, KeyError, TypeError):
            continue  # not one of ours, or damaged: never let one file hide the others
    latest = {}
    for (way, _), items in groups.items():
        when = max(t for t, _ in items)
        if way not in latest or when > latest[way][0]:
            latest[way] = (when, [c for _, c in items])
    return {way: clips for way, (_, clips) in latest.items()}


def verdict(reports):
    missing = [name for way, name in WAYS if reports.get(way) is None]
    if missing:
        return "Faltam gravações completas (o trecho só dela e as 12 frases) em: " + ", ".join(missing) + ". Grave e rode de novo."
    speaker = any(reports[w]["passes"] for w in ("speaker_builtin", "speaker_own"))
    if speaker:
        return "O alto-falante passa: construir o modo completo, com e sem fone."
    if reports["headphones"]["passes"]:
        return "Só o fone passa: modo completo com fone. No alto-falante ela ouve nas pausas e o toque cala; a tela avisa que ali não é full duplex."
    return "Nem o fone passa: parar tudo e voltar com o motivo."


def report_text(clips_by_way):
    reports = {way: way_report(clips_by_way[way]) if way in clips_by_way else None for way, _ in WAYS}
    lines = [f"Teste de eco: precisa de pelo menos {NEED_PERCEIVED} das {LINES} frases percebidas e no máximo {MAX_FALSE_ALARMS} alarme falso nos 60 s só com ela."]
    for way, name in WAYS:
        r = reports[way]
        if r is None:
            lines.append(f"- {name}: gravação incompleta ou ausente.")
            continue
        tv = "sem TV" if r["tv_sounds"] is None else f"{r['tv_sounds']} som(ns) de TV percebidos"
        lines.append(f"- {name}: {r['perceived']} de {r['lines']} frases percebidas, {r['false_alarms']} alarme(s) falso(s), {tv} "
                     f"(atraso {r['delay_ms']} ms, sobra da voz dela {r['leak_db']} dB) -> {'PASSA' if r['passes'] else 'NÃO PASSA'}")
    lines.append(verdict(reports))
    return "\n".join(lines)


def main(argv):
    if len(argv) != 1:
        print(__doc__.split("\n\n")[0] + "\n\nuso: analyze.py <pasta>", file=sys.stderr)
        return 2
    found = load(argv[0])
    if not found:
        print("Nenhuma gravação do teste de eco em " + argv[0], file=sys.stderr)
        return 1
    print(report_text(found))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
