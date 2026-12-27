#!/usr/bin/env python3
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""False accepts per hour: long streams of speech without the wake word over music, water, or both.

Speech: FLEURS pt-BR test split (CC-BY-4.0), room response of a bathroom at 1-3 m, repeated across
segments with different rooms, levels and backgrounds. Counted like the product: the primary detector
fires a candidate (mean of 5 scores >= 0.5, 1 s refractory), the verifier (threshold 0.0692) accepts or
rejects it; only accepted events are false accepts, candidates and verifier runs are reported too.
"""
import argparse, json, os, sys
from multiprocessing import Pool
from pathlib import Path
import numpy as np
from scipy.signal import fftconvolve
sys.path.insert(0, str(Path(__file__).parent))
import sim, wake_lib as W

G = {}
SEG = 600 * sim.RATE
KINDS = ["speech", "speech+instr", "speech+sing", "speech+sing_pt", "speech+water", "speech+instr+water", "speech+sing+water",
         "music_only", "water_only"]


def init(root):
    os.nice(10)
    root = Path(root)
    G["A"] = sim.Assets(root)
    G["pack"] = np.load(root / "data/fleurs_pack.npy", mmap_mode="r")
    G["idx"] = json.loads((root / "data/fleurs_index.json").read_text())
    G["det"] = W.Detector(root / "native-build/libaegis_microwakeword.so", root / "data/models/v2/aegis.int8.tflite")
    G["ver"] = W.load_verifier(root / "data/models/v2")


def speech_track(rng, n):
    out = np.zeros(n)
    t = int(rng.uniform(0.5, 3) * sim.RATE)
    while t < n - 20 * sim.RATE:
        s, ln, _ = G["idx"][int(rng.integers(len(G["idx"])))]
        x = np.asarray(G["pack"][s:s + ln], dtype=np.float64)
        x = fftconvolve(x, sim.rir(rng, "bath", float(rng.choice([1, 2, 3]))))[:ln]
        x *= 10 ** (rng.uniform(-3, 3) / 20) / sim.rms(x)
        end = min(n, t + ln)
        out[t:end] += x[:end - t]
        t += ln + int(rng.uniform(0.5, 4) * sim.RATE)
    return out


def level(x):  # RMS over the active frames (speech), so levels mean the same as in the word-span bench
    e = np.sqrt(np.convolve(x * x, np.ones(160) / 160, "same"))
    a = e > e.max() * 10 ** (-35 / 20)
    return float(np.sqrt(np.mean(x[a] ** 2))) if a.any() else 1.0


def segment(seed, kind):
    rng = sim.rng_for("neg", seed, kind)
    A = G["A"]
    v = speech_track(rng, SEG) if kind.startswith("speech") else np.zeros(SEG)
    Rv = level(v) if v.any() else 1.0
    mix = v.copy()
    parts = kind.replace("music_only", "instr/sing").split("+")
    mk = [p for p in parts if p in ("instr", "sing", "sing_pt")]
    if kind == "music_only":
        mk = [str(rng.choice(["instr", "sing", "sing_pt"]))]
    for m in mk:
        pieces = []
        while sum(map(len, pieces)) < SEG:
            name, x = A.music[m][int(rng.integers(len(A.music[m])))]
            s = int(rng.integers(0, max(1, len(x) - 120 * sim.RATE))); seg = x[s:s + 120 * sim.RATE]
            pieces.append(seg / (sim.rms(seg) + 1e-9))
        mus = np.concatenate(pieces)[:SEG]
        L = float(rng.choice([6, 0, -6, -12, -18, -24])) if v.any() else -30
        vol = float(np.clip((6 - L) / 18, 0, 1))
        sp = sim.speaker(mus, rng, 1 + 3 * vol)
        sp = fftconvolve(sp, sim.rir(rng, "near", 0.05))[:SEG]
        mix += sp / sim.rms(sp) * Rv * 10 ** (-L / 20)
    if "water" in parts or kind == "water_only":
        w = np.concatenate([sim.water(rng) for _ in range(SEG // sim.N + 1)])[:SEG]
        mix += w / sim.rms(w) * Rv * 10 ** (-float(rng.choice([5, 0, -5, -10])) / 20) if v.any() else w / sim.rms(w) * 1500 * 10 ** (rng.uniform(-3, 3) / 20)
    # scale as in the word bench: speech at 1500 RMS unless the mixture would clip
    s = min(1500 / Rv, 30000 / np.abs(mix).max()) if v.any() else min(1, 30000 / np.abs(mix).max())
    return W.pcm16(mix * s + rng.standard_normal(SEG) * 3)


def work(task):
    seed, kind = task
    pcm = segment(seed, kind)
    cands, acc, vs = W.cascade(G["det"], G["ver"], pcm)
    return {"seed": seed, "kind": kind, "seconds": len(pcm) / sim.RATE, "cand": len(cands), "acc": len(acc),
            "verifier_runs": len(cands), "verifier_scores": [round(x, 4) for x in vs]}


def main():
    a = argparse.ArgumentParser()
    a.add_argument("--root", type=Path, required=True)
    a.add_argument("--out", type=Path, required=True)
    a.add_argument("--per-kind", type=int, default=7)
    a.add_argument("--procs", type=int, default=3)
    a = a.parse_args()
    done = set()
    if a.out.exists():
        for l in a.out.read_text().splitlines():
            r = json.loads(l); done.add((r["seed"], r["kind"]))
    todo = [(s, k) for s in range(a.per_kind) for k in KINDS if (s, k) not in done]
    print(len(todo), "segments of 600 s", flush=True)
    with Pool(a.procs, init, (a.root,)) as pool, a.out.open("a") as f:
        for r in pool.imap_unordered(work, todo):
            f.write(json.dumps(r) + "\n"); f.flush()


if __name__ == "__main__" and "--sanity" not in sys.argv:
    main()


def sanity(root):
    """Positive control for the stream harness: insert known wake words (trained voices, dry) into a stream
    and check the cascade still fires there; otherwise a zero false-accept count would prove nothing."""
    init(root)
    out = {}
    for kind in ("speech", "speech+instr", "speech+water"):
        pcm = segment(0, kind)[: 150 * sim.RATE].astype(np.float64)
        hits = 0
        for i, at in enumerate((20, 50, 80, 110)):
            clip = G["A"].clip(sim.CTL + 3 * i)[1]
            on, off = sim.word_span(clip)
            clip = clip / sim.rms(clip[on:off]) * 4000  # a clearly audible word over the stream
            s = at * sim.RATE; pcm[s:s + len(clip)] += clip
            cands, acc, _ = W.cascade(G["det"], G["ver"], W.pcm16(pcm[s - 3 * sim.RATE: s + 3 * sim.RATE]))
            hits += bool(acc)
        out[kind] = f"{hits}/4 inserted words accepted"
    print(json.dumps(out))


if __name__ == "__main__" and len(sys.argv) > 1 and sys.argv[1] == "--sanity":
    sanity(sys.argv[2])
