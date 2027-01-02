#!/usr/bin/env python3
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""Independent recomputation of a sample of bench numbers.
1. Rebuild random clips from their cell spec in this process and compare the stored hit flags.
2. Recompute the primary-detector hit flags of clean/music clips with the LiteRT + pymicro-features
   reference instead of the native library.
3. Recompute the Wilson and Poisson intervals with scipy's own routines.
usage: verify.py BENCH_DIR"""
import json, random, sys
from pathlib import Path
import numpy as np
sys.path.insert(0, str(Path(__file__).parent))
import sim, wake_lib as W, parity, report

root = Path(sys.argv[1])
A = sim.Assets(root)
det = W.Detector(root / "native-build/libaegis_microwakeword.so", root / "data/models/v2/aegis.int8.tflite")
ver = W.load_verifier(root / "data/models/v2")
rows = []
for f in ("base_aud", "base_ctl", "ideal_aud", "duck_aud"):
    p = root / "results" / (f + ".jsonl")
    if p.exists():
        rows += [json.loads(l) for l in p.read_text().splitlines()]
random.Random(3).shuffle(rows)
same = bad = 0
for r in rows[:60]:
    c = json.loads(r["cell"])
    clip = sim.build(A, dict(c, pos=r["pos"]))
    cands, acc, vs = W.cascade(det, ver, clip["mic"])
    span = clip["span"]
    inwin = lambda ev: any(span[0] <= e <= span[1] + sim.HIT_AFTER for e in ev)
    ok = (inwin(cands), inwin(acc)) == (r["cand"], r["acc"])
    same += ok; bad += not ok
print(f"rebuild: {same}/{same+bad} clips reproduce the stored flags")
agree = tot = 0
for r in rows[60:240]:
    c = json.loads(r["cell"])
    if "aec" in c or c.get("det") == "desktop":
        continue
    clip = sim.build(A, dict(c, pos=r["pos"]))
    _, ev = parity.reference_trace(root / "data/models/v2/aegis.int8.tflite", clip["mic"])
    span = clip["span"]
    got = any(span[0] <= e <= span[1] + sim.HIT_AFTER for e in ev)
    agree += got == r["cand"]; tot += 1
print(f"independent primary detector (LiteRT+pymicro): candidate flag agrees on {agree}/{tot} clips")
from scipy.stats import binomtest, poisson
worst = 0
for k, n in [(0, 130), (5, 130), (31, 100), (130, 130), (2, 100), (77, 123)]:
    a = report.wilson(k, n); b = binomtest(k, n).proportion_ci(confidence_level=0.95, method="wilson")
    worst = max(worst, abs(a[1] - b.low), abs(a[2] - b.high))
print(f"Wilson vs scipy: max abs difference {worst:.2e}")
worst = 0
for k in (0, 1, 3, 12):
    lo, hi = report.poisson(k, 1.0)[1:]
    # exact (Garwood) bounds by definition: P(X>=k | lo)=0.025, P(X<=k | hi)=0.025
    from scipy.optimize import brentq
    lo2 = 0 if k == 0 else brentq(lambda m: poisson.sf(k - 1, m) - 0.025, 1e-9, 100)
    hi2 = brentq(lambda m: poisson.cdf(k, m) - 0.025, 1e-9, 100)
    worst = max(worst, abs(lo - lo2), abs(hi - hi2))
print(f"Poisson vs root finding: max abs difference {worst:.2e}")
