#!/usr/bin/env python3
"""Offline acoustic latency of hands-free turns from one bench recording (A = activation, B = answer).

Usage: python3 -I scripts/hands-free/acoustic-latency.py --recording REC.wav --manifest TRIALS.json [--json]
One external microphone records the stimulus and the device output on one sample clock; every time is a
position in that recording. No network and no live modules. B_answer and B_datum come only from operator
marks (answer_start_ms, datum_start_ms); the tool never estimates them. A and B are never added together.
"""
import argparse
import array
import json
import math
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
MATCH_MIN = 0.45       # envelope Pearson that accepts a stimulus location (synthetic: true ~0.58 with device output, absent ~0.25)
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
TRIAL_FIELDS = ("id", "kind", "class", "expects_answer", "result_label", "result", "excluded", "exclusion_reason",
                "stimulus_start_ms", "stimulus_score", "wake_end_ms", "request_end_ms", "beep_onset_ms", "beep_score",
                "A_acoustic_ms", "B_first_sound_acoustic_ms", "B_answer_acoustic_ms", "B_datum_acoustic_ms",
                "total_wake_end_to_answer_ms", "notes")


class InputError(Exception):
    pass


def _r(v):
    return None if v is None else round(v, 1)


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


def locate(env, pat, lo, hi):
    # the stimulus must lie inside [lo, hi): 10 ms blocks give a coarse start, 1 ms positions refine it
    m = len(pat)
    first = max(0, math.ceil(lo))
    last = min(len(env), math.floor(hi)) - m
    if m == 0 or last < first:
        return -1.0, None
    coarse = _scores(_blocks(env), _blocks(pat), range(first // 10, last // 10 + 1), True)
    if not coarse:
        return -1.0, None
    _, c = max(coarse)
    # block phase differs from the recording by up to 10 ms, so the fine window reaches one block back and two forward
    fine = _scores(env, pat, range(max(first, c * 10 - 10), min(last, c * 10 + 20) + 1), True)
    return max(fine) if fine else (-1.0, None)


def _raw_match(rec, cue, center, radius):
    # Pearson correlation of the template against the samples; the decisive matched filter
    n = len(cue)
    mu = sum(cue) / n
    c = [x - mu for x in cue]
    cn = math.sqrt(sum(x * x for x in c))
    best = (-1.0, None)
    for p in range(max(0, center - radius), min(len(rec) - n, center + radius) + 1):
        seg = rec[p:p + n]
        mu_s = sum(seg) / n
        ss = sum(x * x for x in seg) - n * mu_s * mu_s
        if ss <= 0 or cn == 0:
            continue
        score = sum(x * y for x, y in zip(seg, c)) / (math.sqrt(ss) * cn)
        if score > best[0]:
            best = (score, p)
    return best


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
               result_label=t["result"], excluded=False, notes=[])
    path = ctx["base"] / t["stimulus"]
    if str(path) not in ctx["stim"]:
        srate, samples = read_wav(path)
        ctx["stim"][str(path)] = envelope(samples, srate)
    stim = ctx["stim"][str(path)]
    lo = 0.0 if t["search_from_ms"] is None else t["search_from_ms"]
    hi = ctx["dur"] if t["search_to_ms"] is None else t["search_to_ms"]
    score, start = locate(env, stim, lo, hi)
    if start is None or score < MATCH_MIN:
        out["stimulus_score"] = _r(score)
        return _excluded(out, "stimulus_not_found")
    out["stimulus_start_ms"], out["stimulus_score"] = _r(start), round(score, 3)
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
            cue_score, beep = find_beep(rec, env, cue, cue_env, rate, wake, wake + CUE_WINDOW_MS)
            if beep is None or cue_score < CUE_MIN:
                beep = None
            else:
                out["beep_score"] = round(cue_score, 3)
                beep_end = beep + len(cue_env)
        if beep is not None:
            out["beep_onset_ms"], out["A_acoustic_ms"] = _r(beep), _r(beep - wake)
    if req is not None:
        r0 = math.ceil(req)
        blocked = (beep, beep_end) if ctx["cue"] is not None and beep is not None else None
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
    if wake is not None and beep is None:
        if label not in (None, "no_activation"):
            out["notes"].append(f"label {label} replaced by no_activation: no beep found")
        out["result"] = "no_activation"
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
    expects = [t for t in valid if t["expects_answer"] and t["class"] not in APART and t["result"] != "clarification"]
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
    expects = [t for t in valid if t["expects_answer"] and t["class"] not in APART and t["result"] != "clarification"]
    return {
        "attempts": len(items), "excluded": {"count": sum(excl.values()), "reasons": dict(excl)},
        "valid": len(valid), "results": dict(Counter(t["result"] for t in valid)), "coverage": coverage(valid),
        "A_activation": stats([t["A_acoustic_ms"] for t in valid if t["A_acoustic_ms"] is not None]),
        "B_answer": stats([t["B_answer_acoustic_ms"] for t in correct if t["B_answer_acoustic_ms"] is not None]),
        "B_datum": stats([t["B_datum_acoustic_ms"] for t in correct if t["B_datum_acoustic_ms"] is not None]),
        "B_first_sound": stats([t["B_first_sound_acoustic_ms"] for t in valid
                                if t["B_first_sound_acoustic_ms"] is not None]),
        "correct_without_answer_mark": sum(1 for t in correct if t["B_answer_acoustic_ms"] is None),
        "failures": dict(Counter(t["result"] for t in expects if t["result"] != "correct")),
        "clarifications": [t["id"] for t in valid if t["result"] == "clarification"],
    }


def build_groups(results):
    groups = [{"group": "overall", "apart": False, **summarize([t for t in results if t["class"] not in APART])}]
    for kind, cls in sorted({(t["kind"], t["class"]) for t in results}):
        rep = summarize([t for t in results if t["kind"] == kind and t["class"] == cls])
        apart = cls in APART
        if apart:
            rep["coverage"] = None
        groups.append({"group": f"{kind}/{cls}", "apart": apart, **rep})
    return groups


def run(recording, manifest):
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
    ctx = {"rec": rec, "rate": rate, "env": env, "dur": len(env), "thr": 2 * floor + ONSET_MARGIN,
           "cue": cue, "stim": {}, "base": manifest.parent}
    results = [analyse(t, ctx) for t in trials]
    return {"method": METHOD, "caveat": CAVEAT, "recording": recording.name, "manifest": manifest.name,
            "sample_rate": rate, "noise_floor_lsb": _r(floor), "onset_threshold_lsb": _r(ctx["thr"]),
            "groups": build_groups(results),
            "clarifications": [r["id"] for r in results if not r["excluded"] and r["result"] == "clarification"],
            "exclusions": [{"id": r["id"], "reason": r["exclusion_reason"]} for r in results if r["excluded"]],
            "trials": results}


def _line(label, s):
    return f"  {label}: n={s['n']} p50={s['p50']} p95={s['p95']} worst={s['worst']}"


def render(rep):
    lines = [rep["method"], rep["caveat"],
             f"recording {rep['recording']} at {rep['sample_rate']} Hz; manifest {rep['manifest']}; "
             f"noise floor {rep['noise_floor_lsb']} LSB; onset threshold {rep['onset_threshold_lsb']} LSB"]
    for g in rep["groups"]:
        lines.append(f"[{g['group']}]" + (" (apart: never in coverage)" if g["apart"] else ""))
        lines.append(f"  attempts {g['attempts']}  excluded {g['excluded']['count']} {g['excluded']['reasons']}"
                     f"  valid {g['valid']}")
        lines.append(f"  results {g['results']}")
        if g["coverage"]:
            lines.append("  coverage " + "  ".join(f"<={k}ms {v['covered']}/{v['denominator']}"
                                                    for k, v in g["coverage"].items()))
        lines.append(_line("A activation (beep found)", g["A_activation"]))
        lines.append(_line("B answer (correct only)", g["B_answer"]))
        lines.append(_line("time to datum (correct only)", g["B_datum"]))
        lines.append(_line("first sound (not an answer)", g["B_first_sound"]))
        lines.append(f"  failures {g['failures']}  correct without answer mark {g['correct_without_answer_mark']}")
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
    args = ap.parse_args(argv)
    try:
        rep = run(args.recording, args.manifest)
    except InputError as e:
        err.write(f"acoustic-latency: {e}\n")
        return 2
    out.write((json.dumps(rep, indent=2) if args.json else "\n".join(render(rep))) + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
