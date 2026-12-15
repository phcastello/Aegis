"""Synthetic fixtures only: prove the acoustic latency analyzer's timing, exclusion and coverage rules."""
import array
import importlib.util
import io
import json
import math
from pathlib import Path
import sys
import tempfile
import unittest
import wave

spec = importlib.util.spec_from_file_location("acoustic_latency", Path(__file__).with_name("acoustic-latency.py"))
al = importlib.util.module_from_spec(spec)
spec.loader.exec_module(al)
RATE = 16000


def ms(x):
    return int(x * RATE / 1000)


def noise(seed, n, amp):
    # deterministic pseudo-noise from a fixed-seed linear congruential generator
    state, out = seed, []
    for _ in range(n):
        state = (1103515245 * state + 12345) & 0x7FFFFFFF
        out.append((state >> 8) % (2 * amp + 1) - amp)
    return out


def burst(seed, n, amp):
    # speech-like: noise with a 4 Hz amplitude modulation
    return [int(x * (0.5 + 0.5 * math.sin(2 * math.pi * 4 * i / RATE))) for i, x in enumerate(noise(seed, n, amp))]


def tone(n, amp, hz=1000):
    return [round(amp * math.sin(2 * math.pi * hz * i / RATE)) for i in range(n)]


def mix(total, parts):
    out = [0] * total
    for at, sig in parts:
        for i, x in enumerate(sig):
            out[at + i] += x
    return [max(-32768, min(32767, x)) for x in out]


def write_wav(path, samples, rate=RATE):
    data = array.array("h", samples)
    if sys.byteorder == "big":
        data.byteswap()
    with wave.open(str(path), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(rate)
        w.writeframes(data.tobytes())


def trial(tid, **kw):
    base = {"id": tid, "stimulus": "stim.wav", "wake_end_ms": 500, "request_end_ms": 2500, "kind": "after_cue",
            "class": "simple", "expects_answer": True}
    base.update(kw)
    return base


def stimulus_after_cue():
    # wake word 0-500 ms, operator pause 500-1500 ms, request 1500-2500 ms
    return mix(ms(2500), [(0, burst(1, ms(500), 3000)), (ms(1500), burst(2, ms(1000), 3000))])


def case(tmp, rec_samples, trials, stim=None, cue=True, stim_name="stim.wav"):
    write_wav(tmp / stim_name, stim if stim is not None else stimulus_after_cue())
    write_wav(tmp / "rec.wav", rec_samples)
    if cue:
        write_wav(tmp / "cue.wav", tone(ms(80), 6000))
    man = {"trials": trials}
    if cue:
        man["cue"] = "cue.wav"
    (tmp / "trials.json").write_text(json.dumps(man), encoding="utf-8")
    return al.run(tmp / "rec.wav", tmp / "trials.json")


def record(tid, result="correct", B=None, expects=True, cls="simple", kind="after_cue", excluded=False, A=None):
    return {"id": tid, "kind": kind, "class": cls, "expects_answer": expects, "result": result,
            "excluded": excluded, "exclusion_reason": "stimulus_not_found" if excluded else None,
            "A_acoustic_ms": A, "B_first_sound_acoustic_ms": None, "B_answer_acoustic_ms": B,
            "B_datum_acoustic_ms": None}


class AcousticLatencyTest(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.tmp = Path(self._tmp.name)

    def tearDown(self):
        self._tmp.cleanup()

    def after_cue_recording(self, extra=()):
        # stimulus at 1000 ms; device beep at 1800 ms (A = 300 ms); answer burst at 3900 ms (3500 ms request end)
        parts = [(0, noise(9, ms(5000), 20)), (ms(1000), stimulus_after_cue()), (ms(1800), tone(ms(80), 6000)),
                 (ms(3900), burst(3, ms(600), 3000))] + list(extra)
        return mix(ms(5000), parts)

    def test_A_and_B_first_sound_match_the_truth(self):
        rep = case(self.tmp, self.after_cue_recording(), [trial("t1", result="correct", answer_start_ms=3900)])
        t = rep["trials"][0]
        self.assertFalse(t["excluded"])
        self.assertAlmostEqual(t["stimulus_start_ms"], 1000, delta=1)
        self.assertAlmostEqual(t["A_acoustic_ms"], 300, delta=5)
        self.assertAlmostEqual(t["B_first_sound_acoustic_ms"], 400, delta=20)
        self.assertEqual(t["B_answer_acoustic_ms"], 400)
        self.assertEqual(t["result"], "correct")

    def test_glued_trial_finds_cue_by_matched_filter(self):
        # request 400-1400 ms overlaps the wake word, with a pause inside it (envelope location needs pauses);
        # the beep at wake end + 100 ms sits inside the first request word
        stim = mix(ms(1400), [(0, burst(1, ms(500), 3000)), (ms(400), burst(2, ms(400), 3000)),
                              (ms(900), burst(5, ms(500), 3000))])
        rec = mix(ms(5000), [(0, noise(9, ms(5000), 20)), (ms(1000), stim), (ms(1600), tone(ms(80), 6000)),
                             (ms(2700), burst(3, ms(600), 3000))])
        rep = case(self.tmp, rec, [trial("g1", kind="glued", request_end_ms=1400, wake_end_ms=500, result="correct",
                                         answer_start_ms=2700)], stim=stim)
        t = rep["trials"][0]
        self.assertAlmostEqual(t["A_acoustic_ms"], 100, delta=5)
        self.assertAlmostEqual(t["total_wake_end_to_answer_ms"], 1200, delta=0.01)
        self.assertEqual(t["B_answer_acoustic_ms"], 300)

    def test_missing_cue_is_no_activation_and_counts_against_coverage(self):
        rec = mix(ms(5000), [(0, noise(9, ms(5000), 20)), (ms(1000), stimulus_after_cue()),
                             (ms(3900), burst(3, ms(600), 3000))])
        rep = case(self.tmp, rec, [trial("n1", result="correct", answer_start_ms=3900)])
        t = rep["trials"][0]
        self.assertEqual(t["result"], "no_activation")
        self.assertIsNone(t["A_acoustic_ms"])
        self.assertIsNone(t["beep_onset_ms"])
        self.assertIn("replaced by no_activation", t["notes"][0])
        self.assertEqual(al.summarize([t])["coverage"]["4000"]["covered"], 0)

    def test_absent_stimulus_is_counted_bench_failure(self):
        # pip train: 50 ms pips every 150 ms, a shape that is not in the recording
        other = [0] * ms(1500)
        for k in range(0, ms(1500), ms(150)):
            for i in range(ms(50)):
                other[k + i] = 3000 if i % 2 else -3000
        rec = mix(ms(5000), [(0, noise(9, ms(5000), 20)), (ms(1800), tone(ms(80), 6000))])
        rep = case(self.tmp, rec, [trial("x1", result="correct")], stim=other)
        self.assertTrue(rep["trials"][0]["excluded"])
        self.assertEqual(rep["exclusions"], [{"id": "x1", "reason": "stimulus_not_found"}])
        self.assertEqual(rep["groups"][0]["excluded"]["count"], 1)
        self.assertEqual(rep["groups"][0]["valid"], 0)

    def test_clipped_recorder_is_excluded_and_counted(self):
        rec = self.after_cue_recording()
        rec[ms(1200):ms(1200) + 5] = [32767] * 5
        rep = case(self.tmp, rec, [trial("c1", result="correct")])
        self.assertEqual(rep["exclusions"], [{"id": "c1", "reason": "recorder_clipped"}])

    def test_two_trials_in_one_recording(self):
        rec = mix(ms(10000), [(0, noise(9, ms(10000), 20)), (ms(1000), stimulus_after_cue()),
                              (ms(1800), tone(ms(80), 6000)), (ms(3900), burst(3, ms(600), 3000)),
                              (ms(6000), stimulus_after_cue()), (ms(6800), tone(ms(80), 6000)),
                              (ms(8900), burst(4, ms(600), 3000))])
        rep = case(self.tmp, rec, [trial("a", result="correct", answer_start_ms=3900,
                                         search_from_ms=0, search_to_ms=4500),
                                   trial("b", result="correct", answer_start_ms=8900,
                                         search_from_ms=5000, search_to_ms=9500)])
        a, b = rep["trials"]
        self.assertAlmostEqual(a["A_acoustic_ms"], 300, delta=5)
        self.assertAlmostEqual(b["A_acoustic_ms"], 300, delta=5)
        self.assertEqual(a["B_answer_acoustic_ms"], 400)
        self.assertEqual(b["B_answer_acoustic_ms"], 400)

    def test_no_answer_time_without_operator_mark(self):
        rep = case(self.tmp, self.after_cue_recording(), [trial("m1", result="correct")])
        t = rep["trials"][0]
        self.assertIsNone(t["B_answer_acoustic_ms"])
        self.assertIsNone(t["B_datum_acoustic_ms"])
        self.assertEqual(rep["groups"][0]["correct_without_answer_mark"], 1)
        self.assertAlmostEqual(t["B_first_sound_acoustic_ms"], 400, delta=20)

    def test_output_fields_never_add_A_and_B(self):
        rep = case(self.tmp, self.after_cue_recording(), [trial("f1", result="correct", answer_start_ms=3900)])
        self.assertEqual(set(rep["trials"][0]), set(al.TRIAL_FIELDS))
        self.assertFalse([k for k in al.TRIAL_FIELDS if "plus" in k or "sum" in k])

    def test_coverage_arithmetic_at_three_limits(self):
        items = [record("a", B=1000), record("b", B=1800), record("c", B=3000), record("d", B=None),
                 record("e", result="wrong"), record("f", result="no_activation"),
                 record("i", result="correct", B=500, cls="interruption"),
                 record("s", result="correct", B=500, expects=False, cls="silence_expected"),
                 record("k", result="clarification", B=None), record("x", excluded=True, result="bench_failure")]
        cov = al.summarize(items)["coverage"]
        self.assertEqual({k: (v["covered"], v["denominator"]) for k, v in cov.items()},
                         {"1500": (1, 6), "2000": (2, 6), "4000": (3, 6)})
        self.assertEqual(cov["4000"]["ratio"], 0.5)

    def test_nearest_rank_p95(self):
        self.assertEqual(al.stats(list(range(1, 21)))["p95"], 19)
        self.assertEqual(al.stats(list(range(1, 101)))["p95"], 95)
        self.assertEqual(al.stats(list(range(1, 21)))["p50"], 10.5)
        self.assertEqual(al.stats(list(range(1, 21)))["worst"], 20)

    def test_p95_wording_below_twenty(self):
        self.assertEqual(al.stats(list(range(1, 20)))["p95"], "insufficient sample")
        self.assertEqual(al.stats([])["n"], 0)

    def test_clarifications_and_apart_classes_stay_out_of_coverage(self):
        items = [record("a", B=1000), record("k", result="clarification", B=100),
                 record("i", result="interrupted", cls="interruption", expects=True)]
        cov = al.summarize(items)["coverage"]
        self.assertEqual(cov["4000"]["denominator"], 1)
        self.assertEqual(al.summarize(items)["clarifications"], ["k"])

    def test_bad_manifest_is_rejected(self):
        (self.tmp / "trials.json").write_text(json.dumps({"trials": [trial("z", kind="nope")]}), encoding="utf-8")
        write_wav(self.tmp / "rec.wav", [0] * 160)
        out, err = io.StringIO(), io.StringIO()
        code = al.main(["--recording", str(self.tmp / "rec.wav"), "--manifest", str(self.tmp / "trials.json")],
                       out, err)
        self.assertEqual(code, 2)
        self.assertIn("unknown kind or class", err.getvalue())


if __name__ == "__main__":
    unittest.main()
