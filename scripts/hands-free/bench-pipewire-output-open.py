#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
# Copyright (C) 2026 Pedro Hasson Castello
# See ADDITIONAL_TERMS.md for the attribution term.

"""PipeWire output-open bench for the Aegis Linux voice output (pw-play).

Question: how much earlier would a sound start if the pw-play process were already
open and idle when the PCM arrives, compared with spawning it at PCM readiness?
Is an idle pw-play killed before any write digitally silent?

Usage (always with -I):
  python3 -I bench-pipewire-output-open.py --self-test
  python3 -I bench-pipewire-output-open.py                    # null sink, nothing audible
  python3 -I bench-pipewire-output-open.py --use-default-sink # real notebook only, NOT for the server

Default mode plays only into a temporary null sink (aegis-bench-sink), destroyed at the end.
Results are software times on a null sink on this host, not acoustic times on a notebook.
The constant delay of the capture path cancels in differences between variants.
"""
import argparse
import bisect
import datetime
import json
import math
import os
import signal
import statistics
import subprocess
import sys
import threading
import time
from array import array
from collections import Counter
from pathlib import Path

RATE = 24000  # SPEECH_RATE, windows_voice_signal.rs
NS = 1_000_000_000
PW_PLAY = "/usr/bin/pw-play"
PW_RECORD = "/usr/bin/pw-record"
SINK_NAME = "aegis-bench-sink"
SINK_FACTORY_PROPS = ("{ factory.name=support.null-audio-sink node.name=aegis-bench-sink "
                      "media.class=Audio/Sink object.linger=true audio.position=[MONO] }")
PLAY_BASE_PROPS = {"application.name": "Aegis", "media.name": "Aegis voice"}  # linux_voice_audio.rs Output::open
THRESHOLD = 64
ONSET_TIMEOUT_NS = 3 * NS
TAIL_SAMPLES = RATE // 10                  # 100 ms below THRESHOLD after the last active sample
TAIL_TIMEOUT_S = 3.0
MIN_DROPOUT_SAMPLES = RATE // 1000        # 1 ms: shorter gaps are zero crossings of the tone, not dropouts
SETTLE_S = 0.6
AMPLITUDE = 8000
CUE_SAMPLES = 720
STREAM_SAMPLES = RATE // 2                 # 0.5 s
STREAM_CHUNK = RATE * 20 // 1000           # 480 samples = 20 ms
STREAM_CHUNK_NS = 20_000_000
SILENCE_IDLE_S = 1.5
SILENCE_TAIL_NS = NS // 2
VARIANTS = [  # name, trials, pattern, pre-write idle seconds (None = cold)
    ("cue_cold", 30, "cue", None),
    ("cue_pre_0.3s", 30, "cue", 0.3),
    ("stream_cold", 30, "stream", None),
    ("stream_pre_1s", 30, "stream", 1.0),
    ("stream_pre_2s", 30, "stream", 2.0),
    ("silence_idle", 10, "silence", None),
]


def json_compact(obj):
    return json.dumps(obj, separators=(",", ":"))


def sine(n):
    return array("h", (round(AMPLITUDE * math.sin(2 * math.pi * 1000 * i / RATE)) for i in range(n)))


CUE_PCM = sine(CUE_SAMPLES).tobytes()
STREAM_PCM = sine(STREAM_SAMPLES)
STREAM_CHUNKS = [STREAM_PCM[i:i + STREAM_CHUNK].tobytes() for i in range(0, STREAM_SAMPLES, STREAM_CHUNK)]
CUE_ARR = array("h")
CUE_ARR.frombytes(CUE_PCM)


def sample_time_ns(arrival_ns, n, i):
    """Chunk arrival minus the duration of the samples after sample i in that chunk."""
    return arrival_ns - (n - 1 - i) * NS // RATE


def find_onset(chunks, ref_ns):
    """First sample with |x| >= THRESHOLD stamped at or after ref_ns. chunks: (arrival_ns, samples)."""
    for arrival, samples in chunks:
        if arrival < ref_ns:
            continue  # every sample of this chunk is stamped <= its arrival
        n = len(samples)
        for i, s in enumerate(samples):
            if s >= THRESHOLD or s <= -THRESHOLD:
                t = sample_time_ns(arrival, n, i)
                if t >= ref_ns:
                    return t
    return None


def max_abs_window(chunks, start_ns, end_ns):
    best = 0
    for arrival, samples in chunks:
        if arrival < start_ns:
            continue
        n = len(samples)
        for i, s in enumerate(samples):
            if start_ns <= sample_time_ns(arrival, n, i) <= end_ns and abs(s) > best:
                best = abs(s)
    return best


def active_span(samples, start=0, stop=None):
    """Indexes (first, last) of the samples with |x| >= THRESHOLD in samples[start:stop]; (None, None) if none."""
    stop = len(samples) if stop is None else stop
    first = last = None
    for i in range(start, stop):
        if samples[i] >= THRESHOLD or samples[i] <= -THRESHOLD:
            if first is None:
                first = i
            last = i
    return first, last


def integrity(capture, start, written):
    """Sample-index integrity of one trial. capture: whole captured stream; start: index of the trial reference;
    written: the PCM that was written. Returns None when the capture has no active sample at or after start."""
    first, last = active_span(capture, start)
    if first is None:
        return None
    wf, wl = active_span(written)
    dropouts, run = 0, 0
    for i in range(first + 1, last):  # strictly inside the active span
        if capture[i] < THRESHOLD and capture[i] > -THRESHOLD:
            run += 1
        else:
            dropouts += run >= MIN_DROPOUT_SAMPLES
            run = 0
    return {"active_samples": last - first + 1, "expected_active_samples": wl - wf + 1,
            "active_delta_samples": (last - first + 1) - (wl - wf + 1), "dropout_runs": dropouts}


def integrity_summary(rows):
    """Min, p50 and max of active_delta_samples (samples and ms) and the dropout totals of the measured rows."""
    deltas = [r["active_delta_samples"] for r in rows if r.get("active_delta_samples") is not None]
    runs = [r["dropout_runs"] for r in rows if r.get("dropout_runs") is not None]
    out = {"measured": len(deltas), "dropout_runs_total": sum(runs),
           "trials_with_dropout": sum(1 for x in runs if x > 0)}
    for name, v in (("min", min(deltas, default=None)), ("p50", statistics.median(deltas) if deltas else None),
                    ("max", max(deltas, default=None))):
        out[f"active_delta_{name}_samples"] = v
        out[f"active_delta_{name}_ms"] = None if v is None else round(v * 1000 / RATE, 3)
    return out


def percentile_nearest(values, p):
    if not values:
        return None
    s = sorted(values)
    return s[max(1, math.ceil(p / 100 * len(s))) - 1]


class Monitor:
    """Reader thread for the long-lived pw-record monitor capture."""

    def __init__(self, proc):
        self.proc = proc
        self.lock = threading.Lock()
        self.arrivals = []
        self.chunks = []
        self.starts = []  # sample index of each chunk's first sample in flat
        self.flat = array("h")
        self.ended = False
        threading.Thread(target=self._read, daemon=True).start()

    def _read(self):
        fd = self.proc.stdout.fileno()
        pending = b""
        while True:
            try:
                data = os.read(fd, 4800)
            except OSError:
                break
            if not data:
                break
            now = time.monotonic_ns()
            buf = pending + data
            cut = len(buf) - len(buf) % 2
            pending = buf[cut:]
            if cut:
                samples = array("h")
                samples.frombytes(buf[:cut])
                with self.lock:
                    self.arrivals.append(now)
                    self.chunks.append(samples)
                    self.starts.append(len(self.flat))
                    self.flat.extend(samples)
        self.ended = True

    def wait_first_chunk(self, timeout_s):
        deadline = time.monotonic() + timeout_s
        while time.monotonic() < deadline:
            with self.lock:
                if self.arrivals:
                    return True
            time.sleep(0.01)
        return False

    def wait_onset(self, ref_ns, timeout_ns=ONSET_TIMEOUT_NS):
        cursor = None
        while True:
            with self.lock:
                if cursor is None:
                    cursor = bisect.bisect_left(self.arrivals, ref_ns)
                new = list(zip(self.arrivals[cursor:], self.chunks[cursor:]))
                cursor = len(self.arrivals)
            t = find_onset(new, ref_ns)
            if t is not None:
                return t
            if time.monotonic_ns() - ref_ns > timeout_ns:
                return None
            time.sleep(0.005)

    def wait_past(self, end_ns, timeout_s=3.0):
        deadline = time.monotonic() + timeout_s
        while time.monotonic() < deadline:
            with self.lock:
                if self.arrivals and self.arrivals[-1] > end_ns:
                    return True
            time.sleep(0.01)
        return False

    def snapshot(self, from_ns):
        with self.lock:
            i = bisect.bisect_left(self.arrivals, from_ns)
            return list(zip(self.arrivals[i:], self.chunks[i:]))

    def index_at(self, ref_ns):
        """Sample index of the first captured sample stamped at or after ref_ns (None if none has arrived yet)."""
        with self.lock:
            c = bisect.bisect_left(self.arrivals, ref_ns)
            if c >= len(self.arrivals):
                return None
            arrival, samples, start = self.arrivals[c], self.chunks[c], self.starts[c]
        n = len(samples)
        for i in range(n):  # the chunk's last sample is stamped at its arrival, so this loop always finds one
            if sample_time_ns(arrival, n, i) >= ref_ns:
                return start + i
        return None

    def wait_tail(self, start, timeout_s=TAIL_TIMEOUT_S):
        """After the last active sample at or after start, waits for TAIL_SAMPLES below THRESHOLD.
        Returns the number of captured samples at that point (the capture end), or None on timeout."""
        deadline = time.monotonic() + timeout_s
        cursor, last = start, None
        while time.monotonic() < deadline:
            with self.lock:
                new = self.flat[cursor:]
            for k, x in enumerate(new):
                if x >= THRESHOLD or x <= -THRESHOLD:
                    last = cursor + k
            cursor += len(new)
            if last is not None and cursor - last - 1 >= TAIL_SAMPLES:
                return cursor
            time.sleep(0.01)
        return None

    def capture_until(self, end):
        with self.lock:
            return self.flat[:end]


def spawn(args, errlog):
    t0 = time.monotonic_ns()
    proc = subprocess.Popen(args, stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, stderr=errlog)
    return proc, (time.monotonic_ns() - t0) / 1e6


def play_args(props):
    # Same argv order as linux_voice_audio.rs audio_command + Output::open_with_properties.
    return [PW_PLAY, "--raw", "--format=s16", "--channels=1", "--latency=40ms",
            "--rate", str(RATE), "--properties", json_compact(props), "-"]


def stop(proc):
    if proc.poll() is None:
        try:
            if proc.stdin:
                proc.stdin.close()
            proc.wait(timeout=5)
        except Exception:
            proc.kill()
            proc.wait()
    return proc.returncode


def write_all(fd, data):
    view = memoryview(data)
    while len(view):
        view = view[os.write(fd, view):]


def run_play_trial(mon, props, pattern, pre_s, errlog):
    cold = pre_s is None
    res = {"latency_ms": None, "failure": None, "active_samples": None, "expected_active_samples": None,
           "active_delta_samples": None, "dropout_runs": None}
    ref_ns = time.monotonic_ns() if cold else None
    proc, spawn_ms = spawn(play_args(props), errlog)
    res["spawn_call_ms"] = round(spawn_ms, 3)
    try:
        if not cold:
            time.sleep(pre_s)
        if proc.poll() is not None:
            res["failure"] = "pw_play_exited_before_write"
            return res
        if not cold:
            ref_ns = time.monotonic_ns()
        fd = proc.stdin.fileno()
        try:
            if pattern == "cue":
                write_all(fd, CUE_PCM)
            else:
                start = time.monotonic_ns()
                for k, chunk in enumerate(STREAM_CHUNKS):
                    delay = start + k * STREAM_CHUNK_NS - time.monotonic_ns()
                    if delay > 0:
                        time.sleep(delay / NS)
                    write_all(fd, chunk)
        except OSError as exc:
            res["failure"] = f"pw_play_exited_before_write:{type(exc).__name__}"
            return res
        proc.stdin.close()  # like the product's finish()
        onset = mon.wait_onset(ref_ns)
        if onset is None:
            res["failure"] = "no_onset_3s"
        else:
            res["latency_ms"] = round((onset - ref_ns) / 1e6, 3)
            start = mon.index_at(ref_ns)
            end = mon.wait_tail(start) if start is not None else None
            if end is None:
                res["failure"] = "no_tail_3s"
            else:
                m = integrity(mon.capture_until(end), start, CUE_ARR if pattern == "cue" else STREAM_PCM)
                if m is None:
                    res["failure"] = "no_active_in_capture"
                else:
                    res.update(m)
        return res
    finally:
        res["exit_status"] = stop(proc)


def run_silence_trial(mon, props, errlog):
    res = {"latency_ms": None, "failure": None}
    t_spawn = time.monotonic_ns()
    proc, spawn_ms = spawn(play_args(props), errlog)
    res["spawn_call_ms"] = round(spawn_ms, 3)
    try:
        time.sleep(SILENCE_IDLE_S)
        alive = proc.poll() is None
        proc.kill()
        proc.wait()
        t_kill = time.monotonic_ns()
        end = t_kill + SILENCE_TAIL_NS
        if mon.wait_past(end):
            res["silence_max_abs"] = max_abs_window(mon.snapshot(t_spawn), t_spawn, end)
        else:
            res["silence_max_abs"] = None
            res["failure"] = "monitor_stalled"
        if not alive:
            res["failure"] = "pw_play_exited_before_kill"
        return res
    finally:
        res["exit_status"] = stop(proc)


def find_node_ids(name):
    data = json.loads(subprocess.run(["pw-dump"], capture_output=True, text=True, timeout=20).stdout)
    ids = []
    for obj in data:
        info = obj.get("info")
        props = info.get("props", {}) if isinstance(info, dict) else {}
        if obj.get("type", "").endswith(":Node") and props.get("node.name") == name:
            ids.append(obj["id"])
    return ids


def node_audio_rate(name):
    """audio.rate property of the node as PipeWire exposes it in pw-dump, or None."""
    data = json.loads(subprocess.run(["pw-dump"], capture_output=True, text=True, timeout=20).stdout)
    for obj in data:
        info = obj.get("info")
        props = info.get("props", {}) if isinstance(info, dict) else {}
        if obj.get("type", "").endswith(":Node") and props.get("node.name") == name:
            return props.get("audio.rate")
    return None


def create_sink():
    r = subprocess.run(["pw-cli", "create-node", "adapter", SINK_FACTORY_PROPS],
                       capture_output=True, text=True, timeout=20)
    if r.returncode:
        raise RuntimeError(f"pw-cli create-node failed: {r.stderr.strip() or r.stdout.strip()}")
    for _ in range(50):
        ids = find_node_ids(SINK_NAME)
        if ids:
            return ids[0]
        time.sleep(0.1)
    raise RuntimeError(f"null sink not visible in pw-dump: {r.stdout.strip()} {r.stderr.strip()}")


def destroy_sink(nid):
    """Destroy nid, then poll up to 3 s; destroy every node still named SINK_NAME. Returns (gone, left_ids)."""
    if nid is not None:
        subprocess.run(["pw-cli", "destroy", str(nid)], capture_output=True, text=True, timeout=20)
    deadline = time.monotonic() + 3.0
    while True:
        left = find_node_ids(SINK_NAME)
        if not left:
            return True, []
        if time.monotonic() >= deadline:
            return False, left
        for lid in left:
            subprocess.run(["pw-cli", "destroy", str(lid)], capture_output=True, text=True, timeout=20)
        time.sleep(0.1)


def pipewire_version():
    r = subprocess.run([PW_PLAY, "--version"], capture_output=True, text=True, timeout=20)
    for line in (r.stdout + r.stderr).splitlines():
        if line.strip().startswith("Linked with"):
            return line.strip()
    return "unknown"


def uptime():
    return subprocess.run(["uptime"], capture_output=True, text=True, timeout=20).stdout.strip()


def summarize(results, meta):
    lines = ["PipeWire output-open bench: summary",
             "These are software times on a null sink on this host (a server), not acoustic times on the notebook.",
             "The constant delay of the capture path cancels in differences between variants.",
             f"PipeWire: {meta['pipewire']}",
             f"Load average before: {meta['uptime_before']}",
             f"Load average after:  {meta['uptime_after']}",
             f"Sink: {meta['sink']}",
             f"Rates: capture requested {meta['capture_rate']} Hz (pw-record), sink audio.rate {meta.get('sink_audio_rate')}",
             ""]
    p50 = {}
    for name, _n, pattern, _pre in VARIANTS:
        rows = [r for r in results if r["variant"] == name]
        if not rows:
            continue
        ok = [r for r in rows if r["failure"] is None]
        reasons = Counter(r["failure"] for r in rows if r["failure"])
        spawns = [r["spawn_call_ms"] for r in rows]
        lines.append(f"{name}: n={len(rows)} successes={len(ok)} failures={len(rows) - len(ok)} "
                     f"reasons={dict(reasons) if reasons else 'none'}")
        if pattern == "silence":
            sil = [r["silence_max_abs"] for r in rows if r.get("silence_max_abs") is not None]
            lines.append(f"  silence max abs sample (spawn to 0.5 s after kill): {max(sil) if sil else None}")
        else:
            lat = [r["latency_ms"] for r in ok]
            p50[name] = statistics.median(lat) if lat else None
            lines.append(f"  latency ms: p50={p50[name]} p95={percentile_nearest(lat, 95)} "
                         f"min={min(lat) if lat else None} max={max(lat) if lat else None}")
            ig = integrity_summary(rows)
            lines.append(f"  active_delta_samples: min={ig['active_delta_min_samples']} p50={ig['active_delta_p50_samples']} "
                         f"max={ig['active_delta_max_samples']} (ms: min={ig['active_delta_min_ms']} "
                         f"p50={ig['active_delta_p50_ms']} max={ig['active_delta_max_ms']}) measured={ig['measured']}")
            lines.append(f"  dropout_runs total={ig['dropout_runs_total']} trials_with_dropout={ig['trials_with_dropout']}")
        lines.append(f"  spawn call ms p50={statistics.median(spawns):.3f}")
    lines.append("")
    for cold, pre in [("cue_cold", "cue_pre_0.3s"), ("stream_cold", "stream_pre_1s"),
                      ("stream_cold", "stream_pre_2s")]:
        if p50.get(cold) is not None and p50.get(pre) is not None:
            lines.append(f"difference p50 {cold} minus {pre}: {p50[cold] - p50[pre]:.3f} ms")
        else:
            lines.append(f"difference {cold} minus {pre}: not available")
    return "\n".join(lines) + "\n"


def run_bench(args):
    """Returns True when no bench sink is left behind."""
    out = Path(args.out_dir)
    out.mkdir(parents=True, exist_ok=True)
    sink_mode = "default sink (real output)" if args.use_default_sink else f"null sink {SINK_NAME}"
    meta = {"started": datetime.datetime.now().isoformat(timespec="seconds"), "sink": sink_mode,
            "rate": RATE, "capture_rate": RATE, "pipewire": pipewire_version(),
            "uptime_before": uptime()}
    results = []
    sink_id = None
    rec = None
    errlog = open(out / "pw-bench-stderr.log", "a")
    error = None
    sink_gone, sink_left = True, None
    try:
        if not args.use_default_sink:
            sink_id = create_sink()
            meta["sink_audio_rate"] = node_audio_rate(SINK_NAME)
        rec_props = {"stream.capture.sink": True}
        play_props = dict(PLAY_BASE_PROPS)
        if not args.use_default_sink:
            rec_props["target.object"] = SINK_NAME
            play_props["target.object"] = SINK_NAME
        rec = subprocess.Popen([PW_RECORD, "--raw", "--format=s16", "--channels=1", "--rate", str(RATE),
                                "--latency=10ms", "--properties", json_compact(rec_props), "-"],
                               stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=errlog)
        mon = Monitor(rec)
        if not mon.wait_first_chunk(5):
            raise RuntimeError("monitor capture produced no data within 5 s")

        schedule = []
        for rnd in range(max(v[1] for v in VARIANTS)):
            for name, n, pattern, pre in VARIANTS:
                if rnd < n:
                    schedule.append((name, pattern, pre))
        counts = Counter()
        for name, pattern, pre in schedule:
            if pattern == "silence":
                res = run_silence_trial(mon, play_props, errlog)
            else:
                res = run_play_trial(mon, play_props, pattern, pre, errlog)
            counts[name] += 1
            res = {"variant": name, "trial": counts[name], **res}
            results.append(res)
            print(json.dumps({k: res.get(k) for k in ("variant", "trial", "latency_ms", "failure")}), flush=True)
            if len(results) == 5 and all(r["failure"] for r in results):
                raise RuntimeError("first 5 trials all failed; monitor probably does not show the signal")
            time.sleep(SETTLE_S)
    except BaseException as exc:  # recorded, then re-raised after cleanup
        error = f"{type(exc).__name__}: {exc}"
        raise
    finally:
        if rec is not None:
            stop_rec = rec.poll() is None
            if stop_rec:
                rec.terminate()
                try:
                    rec.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    rec.kill()
                    rec.wait()
        if not args.use_default_sink:
            sink_gone, sink_left = destroy_sink(sink_id)
        meta.update({"uptime_after": uptime(), "error": error,
                     "null_sink_removed": sink_gone, "null_sink_left": sink_left,
                     "finished": datetime.datetime.now().isoformat(timespec="seconds")})
        errlog.close()
        variants = {name: integrity_summary([r for r in results if r["variant"] == name])
                    for name, _n, pattern, _pre in VARIANTS if pattern != "silence"
                    and any(r["variant"] == name for r in results)}
        (out / "results.json").write_text(json.dumps({"meta": meta, "variants": variants, "trials": results},
                                                     indent=1) + "\n")
        if results:
            (out / "summary.txt").write_text(summarize(results, meta))
        print(f"null sink removed: {sink_gone}", flush=True)
        if not sink_gone:
            print(f"ERROR: {SINK_NAME} still present after 3 s, node ids {sink_left}", file=sys.stderr, flush=True)
    return sink_gone


def self_test():
    assert sample_time_ns(NS, 10, 9) == NS
    assert sample_time_ns(NS, 10, 0) == NS - 9 * NS // RATE
    a1, a2 = 20_000_000, 40_000_000
    chunk_a = array("h", [0] * 480)
    chunk_b = array("h", [0] * 7 + [63, 64] + [0] * 471)  # 63 is below threshold, 64 is the onset at index 8
    expected = sample_time_ns(a2, 480, 8)
    chunks = [(a1, chunk_a), (a2, chunk_b)]
    assert find_onset(chunks, a1 - 1) == expected
    assert find_onset(chunks, expected) == expected
    assert find_onset(chunks, expected + 1) is None
    assert find_onset(chunks, a2 + 1) is None
    assert find_onset([(a1, chunk_a)], 0) is None
    assert max_abs_window(chunks, a1 - 1, a2) == 64
    assert max_abs_window(chunks, a1 - 1, expected - NS // RATE - 1) == 0  # excludes the 63 at index 7
    assert max(abs(v) for v in sine(CUE_SAMPLES)) == AMPLITUDE
    assert len(CUE_PCM) == 2 * CUE_SAMPLES and len(STREAM_CHUNKS) == 25
    assert percentile_nearest(list(range(1, 101)), 95) == 95
    assert percentile_nearest(list(range(1, 11)), 95) == 10
    assert percentile_nearest([3, 1, 2], 50) == 2
    assert percentile_nearest([], 95) is None
    assert statistics.median([1, 2, 3, 4]) == 2.5
    silence = array("h", [0] * 100)
    tail = array("h", [0] * 3000)
    intact = silence + CUE_ARR + tail
    m = integrity(intact, 100, CUE_ARR)
    assert m["active_delta_samples"] == 0 and m["dropout_runs"] == 0 and m["active_samples"] > 700, m
    clipped = silence + CUE_ARR[240:] + tail  # the first 240 written samples never reach the capture
    m = integrity(clipped, 100, CUE_ARR)
    assert m["active_delta_samples"] == -240 and m["dropout_runs"] == 0, m
    holed_cue = array("h", CUE_ARR)
    holed_cue[300:348] = array("h", [0] * 48)  # a hole of 48 samples inside the active span
    m = integrity(silence + holed_cue + tail, 100, CUE_ARR)
    assert m["active_delta_samples"] == 0 and m["dropout_runs"] == 1, m
    assert integrity(intact, len(intact) - 1000, CUE_ARR) is None
    s = integrity_summary([{"active_delta_samples": d, "dropout_runs": 0} for d in (-240, 0, 0)])
    assert (s["active_delta_min_samples"], s["active_delta_p50_samples"], s["active_delta_max_samples"]) == (-240, 0, 0)
    assert s["active_delta_min_ms"] == -10.0 and s["measured"] == 3 and s["trials_with_dropout"] == 0
    print("self-test OK")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--self-test", action="store_true", help="check onset finder and percentiles, no PipeWire")
    ap.add_argument("--use-default-sink", action="store_true",
                    help="play on the default sink (real notebook only; not for this server)")
    ap.add_argument("--out-dir", default=".",
                    help="directory for results.json, summary.txt and pw-bench-stderr.log (default: current directory)")
    args = ap.parse_args()
    if args.self_test:
        self_test()
        return 0
    signal.signal(signal.SIGTERM, lambda signum, frame: sys.exit(128 + signum))
    return 0 if run_bench(args) else 1


if __name__ == "__main__":
    sys.exit(main())
