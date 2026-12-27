# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""Acoustic scene simulator for the wake-word-with-music bench (synthetic, seeded).

Everything is measured at the phone microphone. Levels are voice-to-X in dB, computed as
RMS over the span of the spoken word (the word as it reaches the microphone, after the
room response), not over the whole clip. Synthetic voices are not the owner's voice.
"""
import hashlib, json
from pathlib import Path
import numpy as np
import soundfile as sf
from scipy.signal import butter, sosfilt, fftconvolve, resample_poly

RATE, N = 16000, 16000 * 6
CTL = 100000
HIT_BEFORE, HIT_AFTER = 0, int(1.0 * RATE)  # a decision counts if it falls in [word start, word end + 1 s]


def rng_for(*key):
    return np.random.default_rng(int(hashlib.sha256(json.dumps(key).encode()).hexdigest()[:12], 16))


def rms(x):
    return float(np.sqrt(np.mean(np.square(x, dtype=np.float64))) + 1e-9)


def load_mono16k(path):
    x, r = sf.read(str(path), always_2d=True)
    x = x.mean(1)
    from math import gcd
    g = gcd(RATE, r)
    return resample_poly(x, RATE // g, r // g).astype(np.float64)


class Assets:
    def __init__(self, root):
        root = Path(root)
        self.pos, self.ctl = self._load(root, "data/pos_dry"), self._load(root, "data/pos_ctl")
        self.music = {"instr": [], "sing": [], "sing_pt": []}
        for p in sorted((root / "data/music/instrumental").glob("*.mp3")):
            self.music["instr"].append((p.name, load_mono16k(p)))
        for d in ("singing", "singing2", "singing_pt"):
            for p in sorted((root / "data/music" / d).glob("*")):
                if p.suffix.lower() in (".ogg", ".opus", ".mp3", ".flac", ".oga", ".wav"):
                    try:
                        x = load_mono16k(p)
                        if len(x) > N:
                            self.music["sing"].append((p.name, x))
                            if d == "singing_pt":
                                self.music["sing_pt"].append((p.name, x))
                    except Exception:
                        pass


    @staticmethod
    def _load(root, d):
        meta = json.loads((root / d / "meta.json").read_text())
        by = {}
        for m in meta:
            by.setdefault(m["voice"], []).append(m)
        out = []
        for i in range(min(map(len, by.values()))):  # interleave voices so every prefix is balanced
            for v in sorted(by):
                out.append((by[v][i], load_mono16k(root / d / by[v][i]["file"])))
        return out

    def clip(self, pos):  # pos >= CTL is the control set (training voices; not independent of training)
        return self.ctl[pos - CTL] if pos >= CTL else self.pos[pos]


def word_span(x):
    e = np.sqrt(np.convolve(x * x, np.ones(160) / 160, "same"))
    idx = np.where(e > e.max() * 10 ** (-35 / 20))[0]
    return int(idx[0]), int(idx[-1])


def rir(rng, kind, d):
    """Synthetic room response: direct path plus an exponentially decaying diffuse tail.
    kind 'bath': tiled bathroom, RT60 0.9-1.6 s. kind 'room': larger living-room-like, 0.4-0.8 s.
    kind 'near': phone speaker to its own microphone (a few cm): direct-dominated."""
    if kind == "dry":
        h = np.zeros(8); h[0] = 1; return h
    rt = rng.uniform(0.9, 1.6) if kind in ("bath", "near") else rng.uniform(0.4, 0.8)
    vol = rng.uniform(8, 15) if kind in ("bath", "near") else rng.uniform(40, 70)
    dc = 0.057 * np.sqrt(vol / rt)  # critical distance (m)
    dist = 0.05 if kind == "near" else d
    drr = (dc / dist) ** 2  # direct-to-reverberant energy ratio
    t0 = int(dist / 343 * RATE)
    L = int(rt * RATE)
    tail = rng.standard_normal(L) * np.exp(-6.9 * np.arange(L) / (rt * RATE))
    tail[: int(0.0025 * RATE)] = 0
    tail *= np.sqrt(1 / drr / np.sum(tail ** 2))
    h = np.zeros(t0 + L); h[t0] = 1; h[t0:] += tail
    return h


def speaker(x, rng, drive):
    """Small phone speaker: high-pass 400-500 Hz, soft saturation (tanh) at 32 kHz, low-pass 6 kHz."""
    y = resample_poly(x, 2, 1)
    y = sosfilt(butter(2, rng.uniform(400, 500), "hp", fs=2 * RATE, output="sos"), y)
    y /= np.abs(y).max() + 1e-9
    y = np.tanh(drive * y) / np.tanh(drive)
    y = sosfilt(butter(2, 6000, "lp", fs=2 * RATE, output="sos"), y)
    return resample_poly(y, 1, 2)


def water(rng, n=N):
    """Shower water: pink-tilted broadband noise 300-7000 Hz with droplet-like amplitude texture."""
    w = rng.standard_normal(n + 4000)
    f = np.fft.rfft(w); k = np.arange(len(f)); k[0] = 1
    w = np.fft.irfft(f / np.sqrt(k / 50 + 1), len(w))
    w = sosfilt(butter(2, [300, 7000], "bp", fs=RATE, output="sos"), w)
    mod = 1 + 0.3 * sosfilt(butter(2, 60, "lp", fs=RATE, output="sos"), rng.standard_normal(len(w))) * 4
    return (w * np.clip(mod, 0.3, 2))[2000:2000 + n]


def wind(rng, n=N):
    """Wind: low-frequency noise (below ~400 Hz) with slow gusts."""
    w = sosfilt(butter(2, 400, "lp", fs=RATE, output="sos"), rng.standard_normal(n + 4000))
    g = sosfilt(butter(1, rng.uniform(0.2, 1.0), "lp", fs=RATE, output="sos"), rng.standard_normal(len(w)))
    g = np.exp(1.2 * g / (g.std() + 1e-9))
    return (w * g)[2000:2000 + n]


LEAD = 16 * RATE  # music that played before the clip, so the canceller has converged like in a long listen


def music_segment(assets, rng, kind, lead=0):
    name, x = assets.music[kind][int(rng.integers(len(assets.music[kind])))]
    s = int(rng.integers(LEAD, len(x) - N))  # same excerpt whatever `lead` is
    seg = x[s - lead:s + N]
    return name, seg / (rms(x[s:s + N]) + 1e-9)


def build(assets, spec):
    """spec: pos (int), bg ('dry','clean','water','wind','music','music_water'), L (voice/music dB),
    Lw (voice/noise dB), mtype ('instr'|'sing'), scene ('phone'|'pc'), cancel (dB removed from music),
    duck (dB), seed. Returns mic (last 6 s, int16), mic_full/render_full (with a 16 s lead-in of the same
    music, for the canceller), and the word span. render is the clean digital stream sent to the speaker."""
    # the room, distance and word position belong to the clip, so they stay the same across conditions
    room = rng_for("room", spec["pos"], spec.get("scene"), spec["bg"] == "dry")
    rng = rng_for("clip", spec["pos"], spec["bg"], spec.get("L"), spec.get("Lw"), spec.get("mtype"), spec.get("scene"), spec.get("seed", 0))
    meta, dry = assets.clip(spec["pos"])
    pc = spec.get("scene") == "pc"
    d = (1.0, 2.0, 3.0)[spec["pos"] % 3]
    bg = spec["bg"]
    lead = LEAD if bg in ("music", "music_water") else 0
    T = lead + N
    on, off = word_span(dry)
    p = int(room.uniform(2.6, 3.1) * RATE) - on
    v = np.zeros(T); seg = dry[: N - p]; v[lead + p:lead + p + len(seg)] = seg
    h = rir(room, "dry" if bg == "dry" or spec.get("noroom") else ("room" if pc else "bath"), d)  # noroom: the voice has no room, to isolate the additive effect
    vw = fftconvolve(v, h)[:T]
    t0 = int(np.argmax(np.abs(h)))
    a, b = lead + p + on + t0, min(T - 1, lead + p + off + t0)
    Rv = rms(vw[a:b])
    mix = vw.copy()
    mus_part = noi_part = np.zeros(T)
    render = np.zeros(T)
    if bg in ("music", "music_water"):
        name, m = music_segment(assets, rng, spec["mtype"], lead)
        L = spec["L"]
        vol = np.clip((6 - L) / 18, 0, 1)
        drive = 1 + (1.2 if pc else 3.0) * vol  # louder playback, harder saturation
        ms = speaker(m, rng, drive)
        mm = fftconvolve(ms, rir(rng, "near" if not pc else "room", 0.5 if pc else 0.05))[:T]
        g = Rv / rms(mm[a:b]) * 10 ** (-L / 20) * 10 ** (-spec.get("cancel", 0) / 20) * 10 ** (-spec.get("duck", 0) / 20)
        mus_part = g * mm
        mix += mus_part
        # digital reference: the clean stream the player sends to the speaker, echo-path gain 0.5 below it
        render = m / rms(m[lead:]) * (rms(g * mm[a:b]) / 0.5)
    if bg in ("water", "music_water", "wind"):
        gen = wind if bg == "wind" else water
        wn = np.concatenate([gen(rng_for("lead", spec["pos"], bg), lead)] * (lead > 0) + [gen(rng)])
        noi_part = Rv / rms(wn[a:b]) * 10 ** (-spec["Lw"] / 20) * wn
        mix += noi_part
    s = min(1500 / Rv, 30000 / np.abs(mix).max())  # voice at 1500 RMS unless the mixture would clip
    mic = np.rint(np.clip(mix * s + rng.standard_normal(T) * 3, -32768, 32767)).astype("<i2")
    return {"mic": mic[lead:], "mic_full": mic, "render_full": render * s, "lead": lead, "span": (a - lead, b - lead),
            "meta": meta, "dist": d, "voice_rms": Rv * s,
            "parts": (vw[lead:] * s, mus_part[lead:] * s, noi_part[lead:] * s)}  # for the level self-check


def hit(events, span):
    a, b = span
    return any(a - HIT_BEFORE <= e <= b + HIT_AFTER for e in events)
