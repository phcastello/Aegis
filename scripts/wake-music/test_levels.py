# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""Self-check of the level bookkeeping: voice-to-music and voice-to-noise in dB, at the microphone,
over the span of the word (recomputed here from the components, independently of build())."""
import sys
from pathlib import Path
import numpy as np
sys.path.insert(0, str(Path(__file__).parent))
import sim

root = sys.argv[1]
A = sim.Assets(root)
bad = 0
for pos in (0, 7, 13, 41, 66, 90):
    for spec in ({"bg": "music", "L": -12, "mtype": "instr"}, {"bg": "music_water", "L": 6, "Lw": -5, "mtype": "sing"},
                 {"bg": "water", "Lw": -15}, {"bg": "music", "L": -30, "mtype": "sing", "cancel": 20}):
        c = sim.build(A, dict(spec, pos=pos))
        v, m, n = c["parts"]
        # span from the voice component alone (energy above -35 dB of its own peak), independent of word_span()
        e = np.sqrt(np.convolve(v * v, np.ones(160) / 160, "same")); idx = np.where(e > e.max() * 10 ** (-35 / 20))[0]
        a, b = c["span"]
        # the span is the spoken interval; the room tail may ring on after it, so only the end is bounded from above
        assert abs(idx[0] - a) < 1600 and b <= idx[-1] + 1600, ("span mismatch", idx[0], a, idx[-1], b)
        rv = sim.rms(v[a:b])
        if spec["bg"].startswith("music"):
            got = 20 * np.log10(rv / sim.rms(m[a:b])); want = spec["L"] + spec.get("cancel", 0)
            bad += abs(got - want) > 0.05; print(pos, spec["bg"], "voice/music %.2f dB (want %d)" % (got, want))
        if "water" in spec["bg"]:
            got = 20 * np.log10(rv / sim.rms(n[a:b])); bad += abs(got - spec["Lw"]) > 0.05
            print(pos, spec["bg"], "voice/water %.2f dB (want %d)" % (got, spec["Lw"]))
print("FAIL" if bad else "levels ok", bad)
sys.exit(bool(bad))
