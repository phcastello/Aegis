#!/usr/bin/env python3
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""Run the bench grid: simulate each scene, run the product cascade, write one JSON line per clip.

Usage: run_grid.py --root BENCH --exp screen|base|ideal|duck --out FILE.jsonl [--subset aud|all]
Resumable: lines already in the output are skipped. Three worker processes, nice, no GPU.
"""
import argparse, json, os, sys
from multiprocessing import Pool
from pathlib import Path
import numpy as np
sys.path.insert(0, str(Path(__file__).parent))
import sim, wake_lib as W

G = {}
LS = [12, 6, 0, -6, -12, -18, -24, -30]       # voice minus music, dB at the microphone
LW = [10, 5, 0, -5, -10, -15]                  # voice minus water or wind, dB
WATER_WITH_MUSIC = -5                          # shower water assumed 5 dB above the voice when music also plays


def cell(bg, L=None, Lw=None, mtype=None, **kw):
    return dict(bg=bg, L=L, Lw=Lw, mtype=mtype, **kw)


VL = [0, -6, -12, -18, -24, -30]               # levels used for the variants (the measured near-maximum range)


def cells(exp):
    base = [cell("dry"), cell("clean")]
    base += [cell("water", Lw=x) for x in LW] + [cell("wind", Lw=x) for x in LW]
    mus = [cell("music", L=x, mtype=t) for t in ("instr", "sing") for x in LS]
    mw = [cell("music_water", L=x, Lw=WATER_WITH_MUSIC, mtype=t) for t in ("instr", "sing") for x in LS]
    vm = [c for c in mus + mw if c["L"] in VL]
    pc = lambda cs: [dict(c, scene="pc", det="desktop") for c in cs]
    if exp == "base":
        return base + mus + mw
    if exp == "ideal":
        return [dict(c, cancel=x) for x in (10, 20, 30) for c in vm]
    if exp == "duck":
        return [dict(c, duck=14) for c in mus + mw]
    if exp == "aec":
        return [dict(c, aec=m) for m in ("aligned", "late20", "late80", "gaps") for c in vm]
    if exp == "redraw":  # same clean scene, only the 3-LSB microphone noise is drawn again: how fragile is a pass?
        return [dict(c, seed=k) for k in (1, 2, 3) for c in base[:2]]
    if exp == "noroom_mw":  # mild water (voice 10 dB above it) with music, no room: does cancelling the music matter once water is there?
        return [dict(cell("music_water", L=x, Lw=10, mtype=t), noroom=True, **({"cancel": c} if c else {}))
                for t in ("instr", "sing") for x in VL for c in (0, 10, 20, 30)]
    if exp == "pc_redraw":
        return [dict(base[1], seed=k, scene="pc", det="desktop") for k in (1, 2, 3)]
    if exp == "noroom":  # voice without room response: separates the added noise from the reverberation effect
        return [dict(c, noroom=True) for c in base[2:] + mus + mw]
    if exp == "pc_base":
        return pc(base[1:2] + mus + mw)
    if exp == "pc_ideal":
        return pc([dict(c, cancel=x) for x in (10, 20, 30) for c in vm if c["bg"] == "music" and c["L"] in (0, -12, -24)])  # desktop detector is slow: fewer cells
    if exp == "pc_aec":
        return pc([dict(c, aec=m) for m in ("aligned", "late20", "late80", "gaps") for c in vm if c["bg"] == "music" and c["L"] in (0, -12)])  # fewer cells: time
    raise SystemExit("unknown exp " + exp)


def init(root):
    os.nice(10)
    G["A"] = sim.Assets(root)
    G["det"] = W.Detector(Path(root) / "native-build/libaegis_microwakeword.so", Path(root) / "data/models/v2/aegis.int8.tflite")
    G["ver"] = W.load_verifier(Path(root) / "data/models/v2")
    G["desk"] = W.Desktop(G["ver"])
    G["aec"], G["root"] = {}, root


def key(c):
    return json.dumps(c, sort_keys=True)


AEC_MODES = {"aligned": (0, 0), "late20": (0, 320), "late80": (0, 1280), "gaps": (2, 0)}  # (missing frames, delay samples)


def work(task):
    c, pos = task
    clip = sim.build(G["A"], dict(c, pos=pos))
    mic = clip["mic"]
    if c.get("aec"):
        missing, delay = AEC_MODES[c["aec"]]
        if c["aec"] not in G["aec"]:
            G["aec"][c["aec"]] = W.Aec(G["root"], missing)
        mic = G["aec"][c["aec"]].run(clip["render_full"], clip["mic_full"], delay)[clip["lead"]:]
    span = clip["span"]
    inwin = lambda ev: [e for e in ev if span[0] <= e <= span[1] + sim.HIT_AFTER]
    if c.get("det") == "desktop":
        ev = G["desk"].run(mic); cands, acc, vs = ev, ev, []
    else:
        cands, acc, vs = W.cascade(G["det"], G["ver"], mic)
    return {"cell": key(c), "pos": pos, "dist": clip["dist"], "voice": clip["meta"]["voice"],
            "cand": bool(inwin(cands)), "acc": bool(inwin(acc)), "n_cand": len(cands), "n_acc": len(acc),
            "extra_cand": len(cands) - len(inwin(cands)), "extra_acc": len(acc) - len(inwin(acc)),
            "vscore": max(vs) if vs else None, "voice_rms": clip["voice_rms"]}


def main():
    a = argparse.ArgumentParser()
    a.add_argument("--root", type=Path, required=True)
    a.add_argument("--exp", required=True)
    a.add_argument("--out", type=Path, required=True)
    a.add_argument("--subset", default="aud")
    a.add_argument("--procs", type=int, default=3)
    a = a.parse_args()
    npool = len(json.loads((a.root / "data/pos_dry/meta.json").read_text())) if (a.root / "data/pos_dry/meta.json").exists() else 0
    if a.exp == "screen":
        todo = [(cell(b), i) for b in ("dry", "clean") for i in range(npool)]
    elif a.exp == "screen_pc":
        todo = [(cell("clean", scene="pc", det="desktop"), i) for i in range(npool)]
    else:
        if a.subset == "aud":
            pos = json.loads((a.root / ("results/audible_pc.json" if a.exp.startswith("pc_") else "results/audible.json")).read_text())
            if a.exp.startswith("pc_"):  # 368 clips hear the desktop detector in the clean room; 130 random ones keep the run affordable
                import random
                pos = sorted(random.Random(1).sample(pos, 130))
        elif a.subset == "ctl":
            pos = [sim.CTL + i for i in range(100)]  # consecutive: voices and distances both cycle, so each is balanced
        else:
            pos = list(range(0, npool, 8))
        todo = [(c, i) for c in cells(a.exp) for i in pos]
    done = set()
    if a.out.exists():
        for l in a.out.read_text().splitlines():
            r = json.loads(l); done.add((r["cell"], r["pos"]))
    todo = [t for t in todo if (key(t[0]), t[1]) not in done]
    print(len(todo), "clips to run", flush=True)
    with Pool(a.procs, init, (a.root,)) as pool, a.out.open("a") as f:
        for n, r in enumerate(pool.imap_unordered(work, todo, chunksize=8)):
            f.write(json.dumps(r) + "\n")
            if n % 500 == 0:
                f.flush(); print(n, flush=True)


if __name__ == "__main__":
    main()
