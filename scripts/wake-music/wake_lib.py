# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""Run the product wake-word detector on this host exactly as the product does.

Stage 1: libaegis_microwakeword.so (same C++ source as the APK) over the pinned
primary model, 160-sample blocks, mean of 5 scores >= 0.5, one second of
refractory. Stage 2: the openWakeWord verifier on [event-40000, event+2560]
with threshold 0.0692, as in NodeHandsFreeVerifier.kt and the manifest pins.
"""
import ctypes, hashlib, importlib.util, os, sys
from pathlib import Path
import numpy as np

RATE = 16000
PRE, POST, VERIFIER_THRESHOLD = 40000, 2560, 0.0692
CHUNK = 1600  # < refractory (16000): at most one event is reported per call
PINS = {  # sha256 pins from NodeHandsFreeModelBundle.kt (primary v2 + verifier v2)
    "aegis.int8.tflite": "1efa802e2765a6ba276dbeaf0b171901c421570236c31332cf5d6ecc63dc5291",
    "melspectrogram.onnx": "ba2b0e0f8b7b875369a2c89cb13360ff53bac436f2895cced9f479fa65eb176f",
    "embedding_model.onnx": "70d164290c1d095d1d4ee149bc5e00543250a7316b59f31d056cff7bd3075c1f",
    "aegis.onnx": "f8972e52ef82db7735132ff54a725e69c0462ebda2bff14446a612633aa46c8b",
    "initial_features.f32le": "b4ee1271c05d64fed3032f8ddac4d9731c06e03e142052cf231858657e86df16",
}


def sha256(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def check_pins(directory):
    for name, pin in PINS.items():
        got = sha256(Path(directory) / name)
        if got != pin:
            raise ValueError(f"{name}: hash {got} != pin {pin}")


def pcm16(x):
    return np.rint(np.clip(x, -32768, 32767)).astype("<i2")


class Detector:
    def __init__(self, lib, model):
        self.lib = ctypes.CDLL(str(lib))
        self.model = Path(model).read_bytes()
        L = self.lib
        L.aegis_mww_create.argtypes = [ctypes.c_char_p, ctypes.c_size_t]
        L.aegis_mww_create.restype = ctypes.c_void_p
        L.aegis_mww_process.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_int16), ctypes.c_size_t]
        L.aegis_mww_process.restype = ctypes.c_int64
        L.aegis_mww_destroy.argtypes = [ctypes.c_void_p]
        for f in ("last_score", "max_score"):
            getattr(L, "aegis_mww_" + f).argtypes = [ctypes.c_void_p]
            getattr(L, "aegis_mww_" + f).restype = ctypes.c_float

    def run(self, pcm, trace=False):
        """Return (event sample indexes, max 5-score mean, per-block last score trace)."""
        pcm = np.ascontiguousarray(pcm16(pcm))
        h = self.lib.aegis_mww_create(self.model, len(self.model))
        assert h
        events, scores = [], []
        try:
            step = 160 if trace else CHUNK
            for s in range(0, len(pcm), step):
                block = pcm[s:s + step]
                e = self.lib.aegis_mww_process(h, block.ctypes.data_as(ctypes.POINTER(ctypes.c_int16)), len(block))
                assert e != -2
                if e >= 0:
                    events.append(int(e))  # absolute sample index since start
                if trace:
                    scores.append(self.lib.aegis_mww_last_score(h))
            return events, self.lib.aegis_mww_max_score(h), scores
        finally:
            self.lib.aegis_mww_destroy(h)


def load_verifier(directory):
    spec = importlib.util.spec_from_file_location("owwv", Path(__file__).resolve().parents[1] / "wakeword-poc/openwakeword_verifier_reference.py")
    m = importlib.util.module_from_spec(spec); spec.loader.exec_module(m)
    return m.OpenWakeWordVerifier(directory)


def cascade(det, ver, pcm):
    """Product cascade. Returns (candidates, accepted, verifier scores)."""
    pcm = pcm16(pcm)
    cands = det.run(pcm)[0]
    acc, vs = [], []
    for e in cands:
        s, t = max(0, e - PRE), min(len(pcm), e + POST)
        v = float(ver.score(pcm[s:t], e - s))
        vs.append(v)
        if v >= VERIFIER_THRESHOLD:
            acc.append(e)
    return cands, acc, vs


class Desktop:
    """The Windows/Fedora detector (windows_wakeword.rs, linux_wakeword.rs): openWakeWord v2 streaming,
    1280-sample blocks, score >= 0.60, re-armed after 2 blocks < 0.30, 13-block refractory, first 5 scores skipped.
    Runs the same three pinned ONNX graphs the product loads from aegis-open-v2.zip (sha256 3502c2bf...)."""

    def __init__(self, ver):
        self.v = ver

    def run(self, pcm):
        pcm = pcm16(pcm)
        v = self.v
        mel_h = np.ones((76, 32), np.float32); feat = v.initial.copy()
        events, frames, below, armed, last = [], 0, 0, True, None
        for end in range(1280, len(pcm) + 1, 1280):
            raw = pcm[max(0, end - 1760):end].astype(np.float32)[None, :]
            spec = v.mel.run(None, {"input": raw})[0].squeeze().reshape(-1, 32) / 10 + 2
            mel_h = np.concatenate([mel_h, spec])[-76:]
            emb = v.embedding.run(None, {"input_1": mel_h[None, :, :, None].astype(np.float32)})[0].reshape(1, 96)
            feat = np.concatenate([feat, emb])[-16:]
            score = float(v.keyword.run(None, {"features": feat[None].astype(np.float32)})[0].ravel()[0])
            frames += 1
            if frames <= 5:
                continue
            below = below + 1 if score < 0.30 else 0
            if below >= 2:
                armed = True
            if armed and score >= 0.60 and (last is None or frames - last >= 13):
                armed, last = False, frames
                events.append(end)
        return events


class Aec:
    """The APK's AEC3 + gate (HandsFreeExternalMediaProcessor, unchanged Kotlin) through its host batch driver.
    missing_tail_frames=2 drops 2 of every 10 reference frames (20% lost)."""

    def __init__(self, bench, missing_tail_frames=0):
        import subprocess
        self.root = Path(bench)
        cp = (self.root / "aec-classes/classpath.txt").read_text().strip()
        self.p = subprocess.Popen(
            ["java", "-XX:ActiveProcessorCount=1", "-XX:+UseSerialGC", "-Xmx300m", "--enable-native-access=ALL-UNNAMED",
             f"-Djava.library.path={self.root / 'aec-build'}", "-cp", f"{self.root / 'aec-classes'}:{cp}",
             "com.aegis.node.ExternalMediaBatchKt", str(missing_tail_frames)], stdin=subprocess.PIPE, stdout=subprocess.PIPE)

    def run(self, render, mic, delay=0):
        import struct
        n = len(mic)
        assert n % 320 == 0 and len(render) == n
        if delay:  # the reference arrives `delay` samples late
            render = np.concatenate([np.zeros(delay), render])[:n]
        self.p.stdin.write(struct.pack(">i", n) + pcm16(render).tobytes() + pcm16(mic).tobytes()); self.p.stdin.flush()
        assert struct.unpack(">i", self.p.stdout.read(4))[0] == n
        rd = lambda: np.frombuffer(self.p.stdout.read(n * 2), dtype="<i2").copy()
        rd(); rd(); gated = rd(); self.p.stdout.read(8)
        return gated

    def close(self):
        import struct
        self.p.stdin.write(struct.pack(">i", 0)); self.p.stdin.flush(); self.p.wait()
