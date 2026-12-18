#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
# Copyright (C) 2026 Pedro Hasson Castello
# See ADDITIONAL_TERMS.md for the attribution term.

"""Offline acoustic latency of hands-free turns from one bench recording (A = activation, B = answer).

Usage: python3 -I scripts/hands-free/acoustic-latency.py --recording REC.wav --manifest TRIALS.json [--json]
One external microphone records the stimulus and the device output on one sample clock; every time is a
position in that recording. No network and no live modules. B_answer and B_datum come only from operator
marks (answer_start_ms, datum_start_ms); the tool never estimates them. A and B are never added together.
Trials are listed in chronological order: a trial without search_from_ms starts searching where the previous
located stimulus ended.
"""
import argparse
import array
import json
import math
import operator
import statistics
import sys
import wave
from collections import Counter
from pathlib import Path

METHOD = ("p50 = statistics.median; p95 = nearest rank (ceil(0.95*n)-th smallest, integer arithmetic), "
          "printed as 'insufficient sample' when n < 20; worst = maximum; no value is dropped")
CAVEAT = ("Caveat: acoustic intervals from one recording on one clock; the software telemetry measures other "
          "points and is compared, never substituted for A or B.")
LIMITS_MS = (1500, 2000, 4000)
P95_MIN_N = 20
MATCH_MIN = 0.45       # envelope Pearson that proposes a stimulus location (synthetic: true ~0.58, unrelated burst ~0.59)
WAVE_MIN = 0.5         # raw Pearson of the leading stimulus that accepts a location (see the calibration step in the protocol)
WAVE_RADIUS_MS = 30    # raw search around each envelope candidate
WAVE_RATE = 8000       # the waveform check runs on the recording decimated to about this rate
# shortcut: envelope candidates checked per trial, in time order; a recording with more false peaks before the true
# stimulus misses it, so raise --match-min or the cap if a played stimulus is reported as stimulus_not_found
CANDIDATE_CAP = 20
CUE_MIN = 0.5          # Pearson correlation of the raw matched filter that accepts the beep
CUE_WINDOW_MS = 5000   # beep search after the end of the wake word
FIRST_SOUND_WINDOW_MS = 10000
SUSTAIN_MS = 60        # a sustained onset is this many consecutive 1 ms frames above the threshold
ONSET_MARGIN = 200     # LSB above twice the noise floor (10th percentile of the 1 ms envelope)
CLIP_MIN = 3           # full-scale samples inside a stimulus span that mark a clipped recorder
KINDS = ("after_cue", "glued", "continuation", "wake_only")
CLASSES = ("simple", "conversational", "tool", "interruption", "silence_expected")
APART = ("interruption", "silence_expected")
RESULTS = ("correct", "wrong", "incomplete", "refused", "clarification", "silence", "no_activation",
           "stt_error", "interrupted", "bench_failure")
BENCH_REASONS = ("stimulus_not_played", "recorder_clipped", "recorder_stopped", "operator_noise", "stimulus_not_found")
PER_GROUP_ONLY = ("coverage", "coverage_is_lower_bound", "B_answer", "B_datum", "B_first_sound",
                  "correct_without_answer_mark", "failures", "clarifications")
TRIAL_FIELDS = ("id", "kind", "class", "expects_answer", "result_label", "result", "result_inferred", "excluded",
                "exclusion_reason", "stimulus_start_ms", "stimulus_score", "wake_end_ms", "request_end_ms",
                "beep_detected", "beep_onset_ms", "beep_score", "A_source", "A_acoustic_ms",
                "B_first_sound_acoustic_ms", "B_answer_acoustic_ms", "B_datum_acoustic_ms",
                "total_wake_end_to_answer_ms", "notes")


class InputError(Exception):
    pass


def _r(v):
    return None if v is None else round(v, 1)


def _unit(v):
    x = float(v)
    if not 0 < x <= 1:
        raise argparse.ArgumentTypeError("threshold must be above 0 and at most 1")
    return x


def read_wav(path):
    try:
        with wave.open(str(path), "rb") as w:
            if w.getsampwidth() != 2:
                raise InputError(f"{path.name}: not 16-bit PCM")
            rate, channels = w.getframerate(), w.getnchannels()
            data = array.array("h", w.readframes(w.getnframes()))
    except (OSError, EOFError, wave.Error) as e:
        raise InputError(f"cannot read {path.name}: {e}")
    if sys.byteorder == "big":
        data.byteswap()
    return rate, data[::channels]  # first channel only


def envelope(samples, rate):
    # mean absolute level per millisecond; frame edges follow the true rate, so 44.1 kHz does not drift
    out = []
    for i in range(len(samples) * 1000 // rate):
        a, b = i * rate // 1000, (i + 1) * rate // 1000
        out.append(sum(map(abs, samples[a:b])) / (b - a))
    return out


def decimate(samples, q):
    # plain block averaging: enough for the waveform check at about WAVE_RATE
    return [sum(samples[i:i + q]) / q for i in range(0, len(samples) - q + 1, q)]


def _blocks(env):
    # 10 ms means, the coarse stage of the search
    return [sum(env[i:i + 10]) / 10 for i in range(0, len(env) - 9, 10)]


def _scores(signal, pattern, starts, centered):
    # normalized correlation at each start; centered=True is Pearson, False is cosine (used for the flat beep level)
    m = len(pattern)
    mu = sum(pattern) / m if centered else 0.0
    pat = [x - mu for x in pattern] if centered else list(pattern)
    pn = math.sqrt(sum(x * x for x in pat))
    out = []
    if pn == 0:
        return out
    for s in starts:
        seg = signal[s:s + m]
        if len(seg) < m:
            break
        mu_s = sum(seg) / m if centered else 0.0
        ss = sum(x * x for x in seg) - m * mu_s * mu_s
        if ss <= 0:
            continue
        out.append((sum(x * y for x, y in zip(seg, pat)) / (math.sqrt(ss) * pn), s))
    return out


def locate(env, pat, lo, hi, min_score):
    # envelope candidates: 10 ms block peaks at or above min_score, each refined to 1 ms; returned in time order
    m = len(pat)
    first = max(0, math.ceil(lo))
    last = min(len(env), math.floor(hi)) - m
    if m == 0 or last < first:
        return []
    coarse = _scores(_blocks(env), _blocks(pat), range(first // 10, last // 10 + 1), True)
    taken, picked = set(), []
    for sc, b in sorted(coarse, reverse=True):
        if sc < min_score:
            break
        if b not in taken:
            picked.append(b)
            taken.update(range(b - 9, b + 10))
    out = []
    for b in picked:
        # block phase differs from the recording by up to 10 ms, so the fine window reaches one block back and two forward
        fine = _scores(env, pat, range(max(first, b * 10 - 10), min(last, b * 10 + 20) + 1), True)
        if fine and max(fine)[0] >= min_score:
            out.append(max(fine))
    return sorted(out, key=operator.itemgetter(1))


def _raw_match(rec, cue, center, radius):
    # Pearson correlation of the template against the samples; the decisive matched filter
    n = len(cue)
    if n == 0:
        return (-1.0, None)
    mu = sum(cue) / n
    c = [x - mu for x in cue]
    cn = math.sqrt(sum(x * x for x in c))
    best = (-1.0, None)
    for p in range(max(0, center - radius), min(len(rec) - n, center + radius) + 1):
        seg = rec[p:p + n]
        mu_s = sum(seg) / n
        ss = sum(map(operator.mul, seg, seg)) - n * mu_s * mu_s
        if ss <= 0 or cn == 0:
            continue
        score = sum(map(operator.mul, seg, c)) / (math.sqrt(ss) * cn)
        if score > best[0]:
            best = (score, p)
    return best


def verify(ctx, pat, start_ms):
    # waveform check: raw Pearson of the decimated leading stimulus near an envelope candidate; the raw peak is the start
    q, rate = ctx["q"], ctx["rate"]
    center = round(start_ms * rate / (1000 * q))
    radius = round(WAVE_RADIUS_MS * rate / (1000 * q))
    score, p = _raw_match(ctx["dec"], pat, center, radius)
    return score, None if p is None else p * q * 1000 / rate


def find_beep(rec, env, cue, cue_env, rate, start, stop):
    # the envelope cosine proposes up to three peaks in [start, stop); the raw matched filter decides among them
    m = len(cue_env)
    first, last = math.ceil(start), min(len(env), math.ceil(stop)) - m
    if m == 0 or last < first:
        return -1.0, None
    peaks = []
    for _, p in sorted(_scores(env, cue_env, range(first, last + 1), False), reverse=True):
        if all(abs(p - q) >= 20 for q in peaks):
            peaks.append(p)
            if len(peaks) == 3:
                break
    best = (-1.0, None)
    radius = max(1, rate * 3 // 1000)
    for p in peaks:
        cand = _raw_match(rec, cue, round(p * rate / 1000), radius)
        if cand[0] > best[0]:
            best = cand
    score, sample = best
    return score, None if sample is None else sample * 1000 / rate


def sustained_onset(env, thr, start, stop, blocked=None):
    # first 1 ms frame that opens a SUSTAIN_MS run above thr; a blocked interval (the beep) breaks any run
    run = 0
    for i in range(max(0, start), min(stop, len(env))):
        if blocked is not None and blocked[0] <= i < blocked[1]:
            run = 0
        elif env[i] >= thr:
            run += 1
            if run == SUSTAIN_MS:
                return i - SUSTAIN_MS + 1
        else:
            run = 0
    return None


def _num(v, where):
    if v is None:
        return None
    if type(v) not in (int, float) or not math.isfinite(v) or v < 0:
        raise InputError(f"{where}: must be a number >= 0 or null")
    return float(v)


def load_manifest(path):
    try:
        with open(path, encoding="utf-8") as f:
            man = json.load(f)
    except (OSError, ValueError):
        raise InputError(f"cannot read {path.name}")
    if not isinstance(man, dict) or not isinstance(man.get("trials"), list) or not man["trials"]:
        raise InputError("manifest needs a non-empty trials list")
    cue = man.get("cue")
    if cue is not None and not isinstance(cue, str):
        raise InputError("cue must be a file name")
    seen, trials = set(), []
    for i, t in enumerate(man["trials"]):
        tid = t.get("id") if isinstance(t, dict) else None
        if not isinstance(tid, str) or not tid or tid in seen:
            raise InputError(f"trial {i}: id must be a unique non-empty string")
        seen.add(tid)
        where = f"trial {tid}"
        if not isinstance(t.get("stimulus"), str):
            raise InputError(f"{where}: stimulus must be a file name")
        if t.get("kind") not in KINDS or t.get("class") not in CLASSES:
            raise InputError(f"{where}: unknown kind or class")
        if type(t.get("expects_answer")) is not bool:
            raise InputError(f"{where}: expects_answer must be true or false")
        kind = t["kind"]
        wake = _num(t.get("wake_end_ms"), where + " wake_end_ms")
        req = _num(t.get("request_end_ms"), where + " request_end_ms")
        if (kind == "continuation" and wake is not None) or (kind == "wake_only" and req is not None):
            raise InputError(f"{where}: wake_end_ms/request_end_ms do not fit kind {kind}")
        if kind in ("after_cue", "glued") and (wake is None or req is None):
            raise InputError(f"{where}: kind {kind} needs wake_end_ms and request_end_ms")
        if wake is not None and req is not None and req < wake:
            raise InputError(f"{where}: request_end_ms precedes wake_end_ms")
        result = t.get("result")
        if result is not None and result not in RESULTS:
            raise InputError(f"{where}: unknown result")
        bench = t.get("bench_reason")
        if (result == "bench_failure") != (bench is not None) or (bench is not None and bench not in BENCH_REASONS):
            raise InputError(f"{where}: bench_failure needs a bench_reason from the closed list")
        frm = _num(t.get("search_from_ms"), where + " search_from_ms")
        to = _num(t.get("search_to_ms"), where + " search_to_ms")
        if frm is not None and to is not None and to <= frm:
            raise InputError(f"{where}: search_to_ms must follow search_from_ms")
        trials.append({"id": tid, "stimulus": t["stimulus"], "kind": kind, "class": t["class"],
                       "expects_answer": t["expects_answer"], "wake_end_ms": wake, "request_end_ms": req,
                       "result": result, "bench_reason": bench, "search_from_ms": frm, "search_to_ms": to,
                       "beep_start_ms": _num(t.get("beep_start_ms"), where + " beep_start_ms"),
                       "answer_start_ms": _num(t.get("answer_start_ms"), where + " answer_start_ms"),
                       "datum_start_ms": _num(t.get("datum_start_ms"), where + " datum_start_ms")})
    return trials, cue


def _excluded(out, reason):
    out.update(excluded=True, exclusion_reason=reason, result="bench_failure")
    return out


def analyse(t, ctx):
    rec, rate, env, thr = ctx["rec"], ctx["rate"], ctx["env"], ctx["thr"]
    out = {k: None for k in TRIAL_FIELDS}
    out.update(id=t["id"], kind=t["kind"], **{"class": t["class"]}, expects_answer=t["expects_answer"],
               result_label=t["result"], result_inferred=False, excluded=False, notes=[])
    if t["result"] == "bench_failure" and t["bench_reason"] == "stimulus_not_played":
        return _excluded(out, "stimulus_not_played")  # not searched; the cursor does not move
    path = ctx["base"] / t["stimulus"]
    if str(path) not in ctx["stim"]:
        srate, samples = read_wav(path)
        if srate != rate:
            raise InputError(f"stimulus {path.name} must have the recording's sample rate")
        ctx["stim"][str(path)] = (envelope(samples, srate), samples)
    stim, pcm = ctx["stim"][str(path)]
    lo = ctx["cursor"] if t["search_from_ms"] is None else t["search_from_ms"]
    hi = ctx["dur"] if t["search_to_ms"] is None else t["search_to_ms"]
    lead = 800 if t["wake_end_ms"] is None else int(min(800, max(300, t["wake_end_ms"])))
    pat = decimate(pcm[:lead * rate // 1000], ctx["q"])
    start = wscore = best = None
    for _, s in locate(env, stim, lo, hi, ctx["match_min"])[:CANDIDATE_CAP]:
        score, pos = verify(ctx, pat, s)
        best = score if best is None else max(best, score)
        if pos is not None and score >= ctx["wave_min"]:
            start, wscore = pos, score
            break
    if start is None:
        out["stimulus_score"] = None if best is None else round(best, 3)
        return _excluded(out, "stimulus_not_found")
    out["stimulus_start_ms"], out["stimulus_score"] = _r(start), round(wscore, 3)
    ctx["cursor"] = start + len(stim)
    a, b = int(start * rate / 1000), int((start + len(stim)) * rate / 1000)
    if sum(1 for x in rec[a:b] if x >= 32767 or x <= -32768) >= CLIP_MIN:
        return _excluded(out, "recorder_clipped")
    if t["result"] == "bench_failure":
        return _excluded(out, t["bench_reason"])
    wake = None if t["wake_end_ms"] is None else start + t["wake_end_ms"]
    req = None if t["request_end_ms"] is None else start + t["request_end_ms"]
    out["wake_end_ms"], out["request_end_ms"] = _r(wake), _r(req)
    beep = beep_end = None
    if wake is not None:
        if ctx["cue"] is None:
            onset = sustained_onset(env, thr, math.ceil(wake), math.ceil(wake) + CUE_WINDOW_MS)
            beep = None if onset is None else float(onset)
        else:
            cue, cue_env = ctx["cue"]
            cue_score, found = find_beep(rec, env, cue, cue_env, rate, wake, wake + CUE_WINDOW_MS)
            if found is not None and cue_score >= ctx["cue_min"]:
                beep, beep_end = found, found + len(cue_env)
                out["beep_score"] = round(cue_score, 3)
        out["beep_detected"] = beep is not None
        if beep is not None:
            out["A_source"] = "detector"
        elif t["beep_start_ms"] is not None:
            if t["beep_start_ms"] < wake:
                out["notes"].append("beep_start_ms precedes wake end, not used")
            else:
                beep = t["beep_start_ms"]
                out["A_source"] = "operator"
                beep_end = None if ctx["cue"] is None else beep + len(ctx["cue"][1])
        if beep is not None:
            out["beep_onset_ms"], out["A_acoustic_ms"] = _r(beep), _r(beep - wake)
    if req is not None:
        r0 = math.ceil(req)
        blocked = None if beep_end is None else (beep, beep_end)
        onset = sustained_onset(env, thr, r0, r0 + FIRST_SOUND_WINDOW_MS, blocked)
        if onset is not None:
            out["B_first_sound_acoustic_ms"] = _r(onset - req)
    ans, datum = t["answer_start_ms"], t["datum_start_ms"]
    if req is not None:
        for field, mark in (("B_answer_acoustic_ms", ans), ("B_datum_acoustic_ms", datum)):
            if mark is None:
                continue
            if mark < req:
                out["notes"].append(f"{field}: operator mark precedes request end, not used")
            else:
                out[field] = _r(mark - req)
    if t["kind"] == "glued" and wake is not None and ans is not None and ans >= wake:
        out["total_wake_end_to_answer_ms"] = _r(ans - wake)
    label = t["result"]
    out["result"] = label or "unlabelled"
    if wake is not None and not out["beep_detected"]:
        if label is None:
            out["result"], out["result_inferred"] = "no_activation", True
            out["notes"].append("result inferred as no_activation: no beep detected and no operator label")
        else:
            out["notes"].append(f"no beep detected; operator label {label} kept")
    return out


def stats(values):
    n = len(values)
    if not n:
        return {"n": 0, "p50": None, "p95": None, "worst": None}
    s = sorted(values)
    k = (95 * n + 99) // 100  # ceil(0.95 * n) in integers
    p95 = round(s[k - 1], 1) if n >= P95_MIN_N else "insufficient sample"
    return {"n": n, "p50": round(statistics.median(s), 1), "p95": p95, "worst": round(s[-1], 1)}


def coverage(valid):
    # clarifications stay in the denominator: they expect an answer and do not give one
    expects = [t for t in valid if t["expects_answer"] and t["class"] not in APART]
    out = {}
    for lim in LIMITS_MS:
        hit = sum(1 for t in expects if t["result"] == "correct" and t["B_answer_acoustic_ms"] is not None
                  and t["B_answer_acoustic_ms"] <= lim)
        out[str(lim)] = {"covered": hit, "denominator": len(expects),
                         "ratio": round(hit / len(expects), 3) if expects else None}
    return out


def summarize(items):
    valid = [t for t in items if not t["excluded"]]
    excl = Counter(t["exclusion_reason"] for t in items if t["excluded"])
    correct = [t for t in valid if t["result"] == "correct"]
    expects = [t for t in valid if t["expects_answer"] and t["class"] not in APART]
    no_mark = sum(1 for t in correct if t["B_answer_acoustic_ms"] is None)
    return {
        "attempts": len(items), "excluded": {"count": sum(excl.values()), "reasons": dict(excl)},
        "valid": len(valid), "results": dict(Counter(t["result"] for t in valid)), "coverage": coverage(valid),
        "A_activation": stats([t["A_acoustic_ms"] for t in valid if t["A_acoustic_ms"] is not None]),
        "beep_not_detected": sum(1 for t in valid if t.get("beep_detected") is False),
        "B_answer": stats([t["B_answer_acoustic_ms"] for t in correct if t["B_answer_acoustic_ms"] is not None]),
        "B_datum": stats([t["B_datum_acoustic_ms"] for t in correct if t["B_datum_acoustic_ms"] is not None]),
        "B_first_sound": stats([t["B_first_sound_acoustic_ms"] for t in valid
                                if t["B_first_sound_acoustic_ms"] is not None]),
        "correct_without_answer_mark": no_mark,
        "coverage_is_lower_bound": no_mark > 0,
        "failures": dict(Counter(t["result"] for t in expects if t["result"] not in ("correct", "clarification"))),
        "clarifications": [t["id"] for t in valid if t["result"] == "clarification"],
    }


def build_groups(results):
    overall = summarize([t for t in results if t["class"] not in APART])
    for k in PER_GROUP_ONLY:  # B, coverage and failures are never pooled across kinds or classes
        overall[k] = None
    groups = [{"group": "overall", "apart": False, **overall}]
    for kind, cls in sorted({(t["kind"], t["class"]) for t in results}):
        rep = summarize([t for t in results if t["kind"] == kind and t["class"] == cls])
        apart = cls in APART
        if apart:
            rep["coverage"] = None
        groups.append({"group": f"{kind}/{cls}", "apart": apart, **rep})
    return groups


def run(recording, manifest, match_min=MATCH_MIN, wave_min=WAVE_MIN, cue_min=CUE_MIN):
    trials, cue_name = load_manifest(manifest)
    rate, rec = read_wav(recording)
    if rate < 1000:
        raise InputError("sample rate below 1 kHz")
    env = envelope(rec, rate)
    if not env:
        raise InputError("recording is empty")
    ordered = sorted(env)
    floor = ordered[len(ordered) // 10]
    cue = None
    if cue_name is not None:
        cue_rate, cue_samples = read_wav(manifest.parent / cue_name)
        if cue_rate != rate:
            raise InputError("cue must have the recording's sample rate")
        cue = (cue_samples, envelope(cue_samples, rate))
    q = max(1, rate // WAVE_RATE)
    ctx = {"rec": rec, "rate": rate, "env": env, "dur": len(env), "thr": 2 * floor + ONSET_MARGIN,
           "cue": cue, "stim": {}, "base": manifest.parent, "cursor": 0.0, "q": q, "dec": decimate(rec, q),
           "match_min": match_min, "wave_min": wave_min, "cue_min": cue_min}
    results = [analyse(t, ctx) for t in trials]
    return {"method": METHOD, "caveat": CAVEAT, "recording": recording.name, "manifest": manifest.name,
            "sample_rate": rate, "noise_floor_lsb": _r(floor), "onset_threshold_lsb": _r(ctx["thr"]),
            "thresholds": {"envelope_min": match_min, "waveform_min": wave_min, "beep_min": cue_min},
            "groups": build_groups(results),
            "clarifications": [r["id"] for r in results if not r["excluded"] and r["result"] == "clarification"],
            "exclusions": [{"id": r["id"], "reason": r["exclusion_reason"]} for r in results if r["excluded"]],
            "trials": results}


def _line(label, s):
    return f"  {label}: n={s['n']} p50={s['p50']} p95={s['p95']} worst={s['worst']}"


def render(rep):
    th = rep["thresholds"]
    lines = [rep["method"], rep["caveat"],
             f"recording {rep['recording']} at {rep['sample_rate']} Hz; manifest {rep['manifest']}; "
             f"noise floor {rep['noise_floor_lsb']} LSB; onset threshold {rep['onset_threshold_lsb']} LSB",
             f"thresholds: envelope >= {th['envelope_min']}, waveform >= {th['waveform_min']}, "
             f"beep >= {th['beep_min']}"]
    for g in rep["groups"]:
        lines.append(f"[{g['group']}]" + (" (apart: never in coverage)" if g["apart"] else ""))
        lines.append(f"  attempts {g['attempts']}  excluded {g['excluded']['count']} {g['excluded']['reasons']}"
                     f"  valid {g['valid']}")
        lines.append(f"  results {g['results']}")
        lines.append(_line("A activation (beep found or operator mark)", g["A_activation"]))
        lines.append(f"  beep not detected {g['beep_not_detected']}")
        if g["group"] == "overall":
            lines.append("  B answer, B datum, first sound, coverage and failures: per group only, not pooled")
            continue
        if g["coverage"]:
            lines.append("  coverage " + "  ".join(f"<={k}ms {v['covered']}/{v['denominator']}"
                                                    for k, v in g["coverage"].items()))
        lines.append(_line("B answer (correct only)", g["B_answer"]))
        lines.append(_line("time to datum (correct only)", g["B_datum"]))
        lines.append(_line("first sound (not an answer)", g["B_first_sound"]))
        lines.append(f"  failures {g['failures']}  correct without answer mark {g['correct_without_answer_mark']}")
        if g["correct_without_answer_mark"]:
            lines.append(f"  WARNING coverage is a lower bound: {g['correct_without_answer_mark']} correct answers "
                         "have no operator mark")
        if g["clarifications"]:
            lines.append(f"  clarifications {', '.join(g['clarifications'])}")
    lines.append("exclusions " + (", ".join(f"{e['id']} ({e['reason']})" for e in rep["exclusions"]) or "none"))
    lines.append("clarifications " + (", ".join(rep["clarifications"]) or "none"))
    return lines


def main(argv=None, out=None, err=None):
    out = out or sys.stdout
    err = err or sys.stderr
    ap = argparse.ArgumentParser(description="Acoustic latency (A activation, B answer) from one bench recording.")
    ap.add_argument("--recording", required=True, type=Path, metavar="REC.wav")
    ap.add_argument("--manifest", required=True, type=Path, metavar="TRIALS.json")
    ap.add_argument("--json", action="store_true", help="print machine output with stable keys")
    ap.add_argument("--match-min", type=_unit, default=MATCH_MIN, help="envelope correlation that proposes a location")
    ap.add_argument("--wave-min", type=_unit, default=WAVE_MIN, help="raw correlation that accepts a stimulus location")
    ap.add_argument("--cue-min", type=_unit, default=CUE_MIN, help="raw correlation that accepts the beep")
    args = ap.parse_args(argv)
    try:
        rep = run(args.recording, args.manifest, args.match_min, args.wave_min, args.cue_min)
    except InputError as e:
        err.write(f"acoustic-latency: {e}\n")
        return 2
    out.write((json.dumps(rep, indent=2) if args.json else "\n".join(render(rep))) + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
