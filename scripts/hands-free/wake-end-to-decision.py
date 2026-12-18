#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
# Copyright (C) 2026 Pedro Hasson Castello
# See ADDITIONAL_TERMS.md for the attribution term.

"""Offline interval from the acoustic end of a wake word to the primary decision sample.

Usage: python3 -I scripts/hands-free/wake-end-to-decision.py FIXTURE_DIR --out-dir DIR
FIXTURE_DIR holds, per case id, <id>.pcm (16-bit little-endian mono 16 kHz), <id>.properties (candidateSample is
the decision index D inside the window, label is the class) and optional <id>.scores.f32le (verifier scores).
Writes DIR/per-case.tsv and DIR/summary.txt. Read only; no network, no device.
The end of the word is an energy estimate; see the limits written to summary.txt.
"""
import argparse
import array
import math
import struct
import sys
from pathlib import Path

FRAME = 160            # 10 ms at 16 kHz, no overlap
RATE_MS = 16           # samples per millisecond
LOOKAHEAD = 2560       # NodeHandsFreeVerificationWindow.kt: LOOKAHEAD_SAMPLES
MARGINS = (6, 9, 12)   # dB above the noise floor; 9 is the primary margin
PRIMARY = 9
FLOOR_PCT = 10         # nearest-rank percentile of frame levels for the noise floor
MAX_GAP = 3            # inactive frames filled between two active frames
MIN_RUN = 5            # active frames needed for a speech run
CLASSES = ("no_speech", "active_at_window_end", "ends_after_decision", "ends_before_decision")
# reference score rule: NodeHandsFreeVerifier.kt maximumScore (BLOCK_SAMPLES, SCORE_LOOKBACK_SAMPLES,
# POST_SAMPLES) and THRESHOLD = 0.5 at line 23
SCORE_BLOCK = 1280
SCORE_LOOKBACK = 7680
SCORE_POST = 2560
SCORE_THRESHOLD = 0.5
TSV_HEADER = ["case_id", "label", "reference_score", "samples", "decision_sample"]
for _m in MARGINS:
    TSV_HEADER += [f"class_m{_m}", f"lag_ms_m{_m}"]
TSV_HEADER.append("note")


def nearest_rank(values, pct):
    ordered = sorted(values)
    rank = max(1, (pct * len(ordered) + 99) // 100)  # ceil(pct * n / 100) in integers
    return ordered[rank - 1]


def read_pcm(path):
    data = path.read_bytes()
    if len(data) % 2:
        raise ValueError("odd pcm byte count")
    samples = array.array("h")
    samples.frombytes(data)
    if sys.byteorder == "big":
        samples.byteswap()
    return samples


def frame_levels(samples):
    levels = []
    for start in range(0, len(samples) - FRAME + 1, FRAME):
        energy = sum(x * x for x in samples[start:start + FRAME])
        rms = math.sqrt(energy / FRAME)
        levels.append(20 * math.log10(max(rms, 1.0) / 32768.0))
    return levels


def classify(levels, decision, margin):
    """Return (class, lag_ms) for one window; lag_ms is None unless the end is observable."""
    frames = len(levels)
    threshold = nearest_rank(levels, FLOOR_PCT) + margin
    active = [level >= threshold for level in levels]
    filled = list(active)
    marks = [i for i, a in enumerate(active) if a]
    for a, b in zip(marks, marks[1:]):
        if b - a - 1 <= MAX_GAP:
            for k in range(a + 1, b):
                filled[k] = True
    runs = []
    i = 0
    while i < frames:
        if not filled[i]:
            i += 1
            continue
        j = i
        while j + 1 < frames and filled[j + 1]:
            j += 1
        if j - i + 1 >= MIN_RUN:
            runs.append((i, j))
        i = j + 1
    before = [run for run in runs if run[0] * FRAME < decision]
    if not before:
        return "no_speech", None
    last = before[-1][1]
    if last == frames - 1:
        return "active_at_window_end", None
    end = (last + 1) * FRAME
    lag = (decision - end) / RATE_MS
    return ("ends_after_decision" if decision < end else "ends_before_decision"), lag


def reference_score(path, decision):
    data = path.read_bytes()
    if not data or len(data) % 4:
        raise ValueError("bad score file size")
    values = struct.unpack(f"<{len(data) // 4}f", data)
    if any(not math.isfinite(v) or v < 0 or v > 1 for v in values):
        raise ValueError("invalid verifier scores")
    best = 0.0
    for i, v in enumerate(values):
        at = (i + 1) * SCORE_BLOCK
        if decision - SCORE_LOOKBACK <= at <= decision + SCORE_POST:
            best = max(best, v)
    return best


def read_properties(path):
    props = {}
    for line in path.read_text().splitlines():
        if "=" in line:
            key, value = line.split("=", 1)
            props[key.strip()] = value.strip()
    return props


def process_case(fixture_dir, case_id):
    row = {"case_id": case_id, "label": "unreadable", "group": "error", "reference": "", "samples": "",
           "decision": "", "results": {m: ("error", None) for m in MARGINS}, "note": ""}
    try:
        props = read_properties(fixture_dir / f"{case_id}.properties")
        row["label"] = props.get("label", "unknown")
        decision = int(props["candidateSample"])
        samples = read_pcm(fixture_dir / f"{case_id}.pcm")
        n = len(samples)
        if n < LOOKAHEAD:
            raise ValueError(f"window of {n} samples is shorter than the lookahead {LOOKAHEAD}")
        if "count" in props and int(props["count"]) != n:
            raise ValueError("count differs from pcm length")
        if not 0 <= decision <= n:
            raise ValueError("decision index outside the window")
    except (OSError, ValueError, KeyError) as exc:
        row["note"] = f"error: {exc}"
        return row
    levels = frame_levels(samples)
    row["group"] = "true_wake_word" if row["label"] == "correct" else "other"
    row["samples"] = n
    row["decision"] = decision
    for m in MARGINS:
        row["results"][m] = classify(levels, decision, m)
    score_path = fixture_dir / f"{case_id}.scores.f32le"
    if score_path.exists():
        try:
            row["reference"] = reference_score(score_path, decision)
        except (OSError, ValueError) as exc:
            row["note"] = f"reference score unavailable: {exc}"
    return row


def fmt_lag(lag):
    return "" if lag is None else f"{lag:.4f}"


def tsv_line(row):
    ref = "" if row["reference"] == "" else f"{row['reference']:.6f}"
    fields = [row["case_id"], row["label"], ref, row["samples"], row["decision"]]
    for m in MARGINS:
        cls, lag = row["results"][m]
        fields += [cls, fmt_lag(lag)]
    fields.append(row["note"])
    return "\t".join(str(f) for f in fields)


def stats_line(lags):
    if not lags:
        return "observable n=0"
    ordered = sorted(lags)
    return (f"observable n={len(lags)} min={ordered[0]:.3f} p10={nearest_rank(lags, 10):.3f} "
            f"p50={nearest_rank(lags, 50):.3f} p90={nearest_rank(lags, 90):.3f} max={ordered[-1]:.3f} "
            f"mean={sum(lags) / len(lags):.3f} lag_gt_0={sum(1 for v in lags if v > 0)}")


def summary_text(rows):
    out = [
        "Method (fixed before the run):",
        "1. Frames of 10 ms (160 samples), no overlap, whole frames only; level = 20*log10(max(rms,1)/32768) dBFS.",
        "2. Noise floor = 10th percentile (nearest rank) of the window's frame levels; active frame = level >= floor + margin"
        " (margins 6, 9, 12 dB; 9 is primary).",
        "3. Inactive gaps of at most 3 frames between active frames are filled; a speech run has at least 5 active frames.",
        "4. Word run = last speech run starting before D; E = sample after its last active frame. Classes in order:"
        " no_speech, active_at_window_end (run reaches the last frame), ends_after_decision (D < E),"
        " ends_before_decision (E <= D).",
        "5. lag_ms = (D - E) / 16 for the two observable classes, never clamped (negative = decided before the word ended);"
        " percentiles are nearest rank over the individual values, no outlier dropped.",
        "",
        "Evidence for D:",
        "- D = candidateSample of each .properties file: the decision index inside the window, the same quantity as"
        " HandsFreeVerificationWindow.candidateSample = decisionSample - begin"
        " (NodeHandsFreeVerificationWindow.kt:33; window end = decision + LOOKAHEAD at :32; LOOKBACK 40000 and"
        " LOOKAHEAD 2560 at :55-56); the verifier test reads the same key (NodeHandsFreeVerifierTest.kt:100).",
        "- Each window's pcm length equals its count key (checked by the script; mismatches are error rows).",
    ]
    lookahead_counts = {}
    for row in rows:
        if row["group"] != "error":
            key = row["samples"] - row["decision"]
            lookahead_counts[key] = lookahead_counts.get(key, 0) + 1
    out.append("- Samples after D (window length minus D), counted over all windows: " +
               ", ".join(f"{k}: {v}" for k, v in sorted(lookahead_counts.items(), reverse=True)) + ".")
    full = lookahead_counts.get(LOOKAHEAD, 0)
    out.append(f"- {full} windows have exactly LOOKAHEAD ({LOOKAHEAD}) samples after D, as expected; the other"
               f" {sum(lookahead_counts.values()) - full} have fewer, so the expectation 'D = length - LOOKAHEAD' is"
               " refuted for them. D is still established by the explicit key. The product also has a prefix"
               " variant that copies only the available samples (NodeHandsFreeVerificationWindow.kt:36-44); the"
               " fixture generator's reason is not recorded in the fixtures.")
    controls = [r for r in rows if r["label"] == "control"]
    out.append(f"- Control windows: {len(controls)} with D = " +
               ", ".join(sorted({str(r['decision']) for r in controls})) + ".")
    out.append("")
    labels = {}
    for row in rows:
        labels[row["label"]] = labels.get(row["label"], 0) + 1
    out.append("Totals:")
    out.append(f"- rows: {len(rows)}; errors: {sum(1 for r in rows if r['group'] == 'error')}")
    out.append("- labels: " + ", ".join(f"{k}={v}" for k, v in sorted(labels.items())))
    out.append("- groups: true wake word = label 'correct' (properties key label); other = every other label"
               " (false_positive, control).")
    refs = [r for r in rows if r["reference"] != ""]
    accepted = sum(1 for r in refs if r["reference"] >= SCORE_THRESHOLD)
    out.append(f"- reference score (product maximumScore rule, accept if >= {SCORE_THRESHOLD}): {len(refs)} cases,"
               f" accepted {accepted}; by group: " + ", ".join(
                   f"{g} accepted {sum(1 for r in refs if r['group'] == g and r['reference'] >= SCORE_THRESHOLD)}"
                   f" of {sum(1 for r in refs if r['group'] == g)}"
                   for g in ("true_wake_word", "other")) + ".")
    out.append("")
    group_names = {"true_wake_word": "true wake word", "other": "other", "error": "unreadable (error rows)"}
    for group, name in group_names.items():
        members = [r for r in rows if r["group"] == group]
        out.append(f"Group {name} (n={len(members)} cases):")
        for m in MARGINS:
            counts = {c: 0 for c in CLASSES}
            counts["error"] = 0
            lags = []
            for r in members:
                cls, lag = r["results"][m]
                counts[cls] += 1
                if lag is not None:
                    lags.append(lag)
            out.append(f"  margin {m} dB{' (primary)' if m == PRIMARY else ''}: " +
                       ", ".join(f"{c}={counts[c]}" for c in CLASSES) + f", error={counts['error']}")
            out.append("    " + stats_line(lags) + " (ms)")
        out.append("")
    out.append("Limits (plain words):")
    out.append("- The end is an energy estimate from 10 ms frame levels, not a phonetic boundary.")
    out.append("- A weak final consonant under the margin makes the lag look longer; the three margins bound that.")
    out.append("- The lag is on the sample timeline: it excludes phone capture latency and everything after the"
               " decision sample (cue path).")
    out.append("- Windows whose end is not observable are counted as active_at_window_end, not measured.")
    out.append("- Windows with less lookahead than LOOKAHEAD are measured as provided; the lag does not need it.")
    out.append("- The reference score is informational here; it is not used by the classes.")
    return "\n".join(out) + "\n"


def main(argv=None):
    parser = argparse.ArgumentParser(description="Acoustic end of the wake word to the primary decision sample.")
    parser.add_argument("fixture_dir", type=Path)
    parser.add_argument("--out-dir", type=Path, required=True)
    args = parser.parse_args(argv)
    ids = sorted({p.stem for p in args.fixture_dir.glob("*.pcm")} |
                 {p.stem for p in args.fixture_dir.glob("*.properties")})
    rows = [process_case(args.fixture_dir, case_id) for case_id in ids]
    args.out_dir.mkdir(parents=True, exist_ok=True)
    lines = ["\t".join(TSV_HEADER)] + [tsv_line(row) for row in rows]
    (args.out_dir / "per-case.tsv").write_text("\n".join(lines) + "\n")
    (args.out_dir / "summary.txt").write_text(summary_text(rows))
    errors = sum(1 for row in rows if row["group"] == "error")
    print(f"cases={len(rows)} errors={errors} out={args.out_dir}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
