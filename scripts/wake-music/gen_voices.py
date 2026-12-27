#!/usr/bin/env python3
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""Synthesize the wake word with voices that were not used to train the detector.

Training used the Piper pt-BR voices cadu, faber and jeff (generate_wakeword_training.py).
Here: Kokoro pf_dora, pm_alex, pm_santa (Apache-2.0), Piper pt_BR edresson (CC BY 4.0) and
Piper pt_PT tugao (CC0). Speed and pitch are varied per clip. Synthetic, not the owner's voice.
"""
import argparse, json, wave
from fractions import Fraction
from pathlib import Path
import numpy as np
from scipy.signal import resample_poly

TEXTS = ["Aéjis.", "Aéjis!", "Aéjis,", "Aéjis"]


def to16k(x, rate, pitch):
    # Resampling by `pitch` shifts pitch (and duration) together; formants move with it.
    f = Fraction(16000 / rate / pitch).limit_denominator(2000)
    return resample_poly(x, f.numerator, f.denominator)


def save(path, x):
    x = x / max(1e-6, np.abs(x).max()) * 0.7
    with wave.open(str(path), "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(16000)
        w.writeframes((x * 32767).astype("<i2").tobytes())


def main():
    a = argparse.ArgumentParser()
    a.add_argument("--voices", type=Path, required=True)
    a.add_argument("--out", type=Path, required=True)
    a.add_argument("--per-voice", type=int, default=24)
    a.add_argument("--train-voices", action="store_true", help="CONTROL ONLY: the three Piper voices the detector was trained on")
    a = a.parse_args()
    a.out.mkdir(parents=True, exist_ok=True)
    rng = np.random.default_rng(15 if a.train_voices else 14)
    meta = []
    from piper import PiperVoice, SynthesisConfig
    if a.train_voices:
        k = None
        engines = [("piper:" + v, PiperVoice.load(str(a.voices / v / "m.onnx")), None) for v in ("cadu", "faber", "jeff")]
    else:
        from kokoro_onnx import Kokoro
        k = Kokoro(str(a.voices / "kokoro/kokoro-v1.0.onnx"), str(a.voices / "kokoro/voices-v1.0.bin"))
        engines = [("kokoro:" + v, None, v) for v in ("pf_dora", "pm_alex", "pm_santa")]
        engines += [("piper:edresson", PiperVoice.load(str(a.voices / "edresson/m.onnx")), None),
                    ("piper:tugao", PiperVoice.load(str(a.voices / "tugao/m.onnx")), None)]
    for name, piper, kvoice in engines:
        for i in range(a.per_voice):
            text = TEXTS[int(rng.integers(len(TEXTS)))]
            speed = float(rng.uniform(0.8, 1.3)); pitch = float(2 ** (rng.uniform(-3, 3) / 12))
            if piper is None:
                x, rate = k.create(text, voice=kvoice, speed=speed, lang="pt-br")
            else:
                cfg = SynthesisConfig(length_scale=1 / speed, noise_scale=float(rng.uniform(0.4, 0.8)))
                chunks = [c.audio_float_array for c in piper.synthesize(text, syn_config=cfg)]
                x, rate = np.concatenate(chunks), piper.config.sample_rate
            x = to16k(np.asarray(x, dtype=np.float64), rate, pitch)
            fn = f"{name.replace(':', '_')}_{i:02d}.wav"
            save(a.out / fn, x)
            meta.append({"file": fn, "voice": name, "text": text, "speed": round(speed, 3), "pitch_ratio": round(pitch, 3), "seconds": round(len(x) / 16000, 2)})
    (a.out / "meta.json").write_text(json.dumps(meta, indent=1, ensure_ascii=False))
    print(len(meta), "clips")


if __name__ == "__main__":
    main()
