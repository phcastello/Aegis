#!/usr/bin/env python3
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""Gate: prove the host detector equals the product before measuring anything.

1. Pins: the five v2 files match the SHA-256 pins of NodeHandsFreeModelBundle.kt.
2. Same source: the library rebuilt from the current source and the old host library
   give identical per-block scores on the same audio.
3. Independent reference: pymicro-features (the frontend the model was trained with)
   plus LiteRT with reference kernels, same quantisation and 5-score mean.
Audio is synthetic or openly licensed; nothing private is read.
"""
import argparse, json, sys, wave
from pathlib import Path
import numpy as np
sys.path.insert(0, str(Path(__file__).parent))
import wake_lib as W


def read(path):
    with wave.open(str(path)) as w:
        return np.frombuffer(w.readframes(w.getnframes()), "<i2")


def reference_trace(model, pcm):
    """Independent re-implementation of the streaming loop (frontend + interpreter + 5-mean)."""
    from ai_edge_litert.interpreter import Interpreter, OpResolverType
    from pymicro_features import MicroFrontend
    it = Interpreter(model_path=str(model), experimental_op_resolver_type=OpResolverType.BUILTIN_WITHOUT_DEFAULT_DELEGATES)
    it.allocate_tensors()
    i, o = it.get_input_details()[0], it.get_output_details()[0]
    fe, frames, scores, avg, events, last = MicroFrontend(), [], [], [], [], -16000
    latched = False
    pcm = pcm[: len(pcm) // 160 * 160]
    for n in range(0, len(pcm), 160):
        out = fe.process_samples(pcm[n:n + 160].astype("<i2").tobytes())
        assert out.samples_read == 160
        if len(out.features) != 40:  # first blocks: the 30 ms window is not full yet (native processBlock returns false)
            continue
        f = np.asarray(out.features, dtype=np.float32)  # pymicro-features already applies the 0.0390625 scale
        q = np.rint(f / np.float32(i["quantization"][0]) + np.float32(i["quantization"][1]))
        frames.append(np.clip(q, -128, 127).astype(np.int8))
        if len(frames) == 3:
            it.set_tensor(i["index"], np.stack(frames)[None]); it.invoke(); frames = []
            s = (int(it.get_tensor(o["index"]).ravel()[0]) - o["quantization"][1]) * o["quantization"][0]
            scores.append(s)
            if len(scores) >= 5:
                m = float(np.float32(sum(scores[-5:])) / np.float32(5))
                avg.append(m)
                t = n + 160
                if m < 0.3: latched = False
                if m >= 0.5 and not latched and t - last >= 16000:
                    latched = True; last = t; events.append(t)
    return np.asarray(scores, dtype=np.float32), events


def vectors(clips, music, seed=7):
    rng = np.random.default_rng(seed)
    out = {}
    for p in clips:
        x = np.zeros(16000 * 5, dtype=np.int16); v = read(p)
        x[16000:16000 + len(v)] = v[: 16000 * 4 - 100]
        out["voice:" + p.stem] = x
    out["white_noise_-30dBFS"] = pcm(rng.standard_normal(16000 * 6) * 1000)
    out["loud_noise_-6dBFS"] = pcm(rng.standard_normal(16000 * 6) * 16000)
    out["silence"] = np.zeros(16000 * 4, dtype=np.int16)
    out["sweep"] = pcm(12000 * np.sin(2 * np.pi * (100 + 3000 * np.linspace(0, 1, 16000 * 6)) * np.linspace(0, 6, 16000 * 6)))
    if music is not None:
        out["music_slice"] = music
    return out


def pcm(x):
    return np.rint(np.clip(x, -32768, 32767)).astype("<i2")


def main():
    a = argparse.ArgumentParser()
    a.add_argument("--models", type=Path, required=True)
    a.add_argument("--new-lib", type=Path, required=True)
    a.add_argument("--old-lib", type=Path, required=True)
    a.add_argument("--clips", type=Path, nargs="+", required=True)
    a.add_argument("--music", type=Path)
    a.add_argument("--out", type=Path, required=True)
    a = a.parse_args()
    W.check_pins(a.models)
    model = a.models / "aegis.int8.tflite"
    music = None
    if a.music:
        import soundfile as sf
        from scipy.signal import resample_poly
        m, r = sf.read(str(a.music), always_2d=True); m = resample_poly(m.mean(1), 160, r // 100)
        music = pcm(m[16000 * 30:16000 * 50] / np.abs(m).max() * 12000)
    new, old = W.Detector(a.new_lib, model), W.Detector(a.old_lib, model)
    rows, worst_ref, same_src_bad = [], 0, 0
    for name, x in vectors(a.clips, music).items():
        en, mn, sn = new.run(x, trace=True); eo, mo, so = old.run(x, trace=True)
        sn = np.asarray(sn); so = np.asarray(so)
        same = bool(np.array_equal(sn, so) and en == eo)
        same_src_bad += not same
        # native trace holds the last score after every 160-sample block
        nat = sn[4::3]  # first 2 blocks produce no feature frame, so invokes sit at blocks 4,7,10...
        ref, ev_ref = reference_trace(model, x)
        k = min(len(nat), len(ref))
        d = np.abs(nat[:k] * 256 - ref[:k] * 256)
        worst_ref = max(worst_ref, float(d.max()))
        rows.append({"vector": name, "invokes": int(k), "new_vs_old_identical": same, "max_abs_diff_lsb_vs_reference": float(d.max()),
                     "frac_invokes_differing": float((d > 0).mean()), "events_native": en, "events_reference": ev_ref,
                     "max_score_native": float(mn)})
    res = {"models": {k: W.sha256(a.models / k) for k in W.PINS}, "new_lib_sha256": W.sha256(a.new_lib), "old_lib_sha256": W.sha256(a.old_lib),
           "new_equals_old_on_all_vectors": same_src_bad == 0, "worst_diff_lsb_vs_reference": worst_ref, "rows": rows}
    a.out.write_text(json.dumps(res, indent=1))
    print(json.dumps({k: v for k, v in res.items() if k != "rows"}, indent=1))
    for r in rows:
        print(r["vector"][:34].ljust(34), r["invokes"], r["new_vs_old_identical"], r["max_abs_diff_lsb_vs_reference"], round(r["frac_invokes_differing"], 4), r["events_native"], r["events_reference"])


if __name__ == "__main__":
    main()
