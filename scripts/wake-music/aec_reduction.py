#!/usr/bin/env python3
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""How many dB of music the product's AEC3 + gate really removes in the simulated scenes (music only,
last 4 s of the 16 s lead-in, before the voice). usage: aec_reduction.py BENCH_DIR OUT.json [pc]"""
import json, sys
from pathlib import Path
import numpy as np
sys.path.insert(0, str(Path(__file__).parent))
import sim, wake_lib as W
from run_grid import AEC_MODES

root, out = Path(sys.argv[1]), Path(sys.argv[2])
pc = len(sys.argv) > 3
A = sim.Assets(root)
aud = json.loads((root / "results" / ("audible_pc.json" if pc else "audible.json")).read_text())[::3][:40]
res = {}
for mode, (missing, delay) in AEC_MODES.items():
    aec = W.Aec(root, missing)
    for mt in ("instr", "sing"):
        for L in (0, -12, -24):
            red = []
            for pos in aud:
                c = sim.build(A, dict(bg="music", L=L, mtype=mt, pos=pos, scene="pc" if pc else "phone"))
                g = aec.run(c["render_full"], c["mic_full"], delay)
                s = slice(c["lead"] - 4 * sim.RATE, c["lead"])
                red.append(20 * np.log10(sim.rms(c["mic_full"][s].astype(float)) / sim.rms(g[s].astype(float))))
            res[f"{mode}|{mt}|{L}"] = {"mean_db": float(np.mean(red)), "median_db": float(np.median(red)), "min_db": float(np.min(red)),
                                      "max_db": float(np.max(red)), "n": len(red)}
            print(mode, mt, L, round(float(np.mean(red)), 2), flush=True)
    aec.close()
out.write_text(json.dumps(res, indent=1))
