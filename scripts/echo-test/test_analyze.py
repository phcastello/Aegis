# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""python3 -m unittest scripts/echo-test/test_analyze.py  (synthetic audio only; no recording is ever needed)."""
import base64
import contextlib
import copy
import functools
import importlib.util
import io
import json
import random
import struct
import tempfile
import unittest
from pathlib import Path

spec = importlib.util.spec_from_file_location("analyze", Path(__file__).with_name("analyze.py"))
analyze = importlib.util.module_from_spec(spec)
spec.loader.exec_module(analyze)
RATE = analyze.RATE


def her_voice(seconds, seed):
    """Noise shaped like syllables (about 4 a second, with pauses), low-passed: nothing like speech, but it comes and goes like it."""
    rng, out, state = random.Random(seed), [], 0.0
    for i in range(int(seconds * RATE)):
        t = i / RATE
        envelope = max(0.0, math.sin(2 * math.pi * 4 * t)) * (0.0 if (t % 3.0) > 2.4 else 1.0)
        state = 0.8 * state + 0.2 * rng.uniform(-1, 1)
        out.append(int(6000 * envelope * state * 3))
    return out


def burst(length, start, duration, loudness, seed):
    rng = random.Random(seed)
    out = [0] * length
    for i in range(int(start * RATE), min(length, int((start + duration) * RATE))):
        out[i] = int(loudness * rng.uniform(-1, 1))
    return out


def mix(*parts):
    return [max(-32768, min(32767, sum(x))) for x in zip(*parts)]


def echo(voice, delay_ms, gain):
    lag = delay_ms * RATE // 1000
    return [int(gain * v) for v in ([0] * lag + voice)[:len(voice)]]


def quiet_room(length, seed):
    rng = random.Random(seed)
    return [int(rng.uniform(-1, 1) * 15) for _ in range(length)]


import math  # noqa: E402  (used by her_voice above)


@functools.lru_cache(maxsize=None)
def scene(way, gain, delay_ms, user_loudness=9000, door_bangs=0, lines=12, tv=True, alone_seconds=10):
    """The clips of one way as the phone stores them: what the microphone heard and the reference played."""
    clips = []
    alone_ref = her_voice(alone_seconds, 1)
    n = len(alone_ref)
    mic = mix(echo(alone_ref, delay_ms, gain), quiet_room(n, 2), *[burst(n, 2.0 + 4 * k, 0.4, 12000, 10 + k) for k in range(door_bangs)])
    clips.append({"way": way, "part": "alone", "momentMs": 0, "mic": mic, "ref": alone_ref})
    for i in range(lines):
        ref = her_voice(3, 100 + i)
        m = len(ref)
        # The owner starts 0.9 s after the line appears at 0.5 s and talks for a second.
        mic = mix(echo(ref, delay_ms, gain), quiet_room(m, 200 + i), burst(m, 1.4, 1.0, user_loudness, 300 + i))
        clips.append({"way": way, "part": "phrase", "momentMs": 500, "mic": mic, "ref": ref})
    if tv:
        ref = her_voice(5, 7)
        mic = mix(echo(ref, delay_ms, gain), quiet_room(len(ref), 8), burst(len(ref), 1.0, 2.0, 7000, 9))
        clips.append({"way": way, "part": "tv", "momentMs": 0, "mic": mic, "ref": ref})
    return clips


class Fit(unittest.TestCase):
    def test_the_delay_and_the_gain_of_the_echo_are_found(self):
        ref = her_voice(8, 5)
        mic = mix(echo(ref, 77, 0.37), quiet_room(len(ref), 6))
        lag, gain = analyze.fit_echo(mic, ref)
        self.assertLessEqual(abs(lag - 77 * RATE // 1000), 2)
        self.assertAlmostEqual(gain, 0.37, delta=0.04)

    def test_no_echo_means_no_gain(self):
        ref = her_voice(8, 5)
        lag, gain = analyze.fit_echo(quiet_room(len(ref), 6), ref)
        self.assertEqual((lag, gain), (0, 0.0))


class Ways(unittest.TestCase):
    def test_a_clean_way_passes(self):
        r = analyze.way_report(scene("headphones", 0.0, 60))
        self.assertEqual((r["perceived"], r["false_alarms"], r["passes"]), (12, 0, True))
        self.assertGreaterEqual(r["tv_sounds"], 1)

    def test_the_own_canceller_takes_a_strong_echo_out_and_the_owner_is_still_heard(self):
        r = analyze.way_report(scene("speaker_own", 0.45, 80))
        self.assertEqual((r["perceived"], r["false_alarms"], r["passes"]), (12, 0, True))
        self.assertAlmostEqual(r["delay_ms"], 80, delta=2)

    def test_taking_the_reference_out_is_what_lets_a_quiet_owner_through_a_loud_echo(self):
        quiet = dict(user_loudness=1500)
        own = analyze.way_report(scene("speaker_own", 0.45, 80, **quiet))
        plain = analyze.way_report(scene("speaker_builtin", 0.45, 80, **quiet))
        self.assertEqual((own["perceived"], own["passes"]), (12, True))
        self.assertLess(plain["perceived"], analyze.NEED_PERCEIVED)

    def test_a_way_that_does_not_cancel_leaves_her_voice_and_the_owner_is_not_heard_when_quieter_than_it(self):
        r = analyze.way_report(scene("speaker_builtin", 0.45, 80, user_loudness=900))
        self.assertLess(r["perceived"], analyze.NEED_PERCEIVED)
        self.assertFalse(r["passes"])

    def test_the_owner_over_a_light_leftover_is_heard_without_any_cancelling(self):
        r = analyze.way_report(scene("speaker_builtin", 0.04, 80))
        self.assertEqual((r["perceived"], r["false_alarms"], r["passes"]), (12, 0, True))

    def test_two_sounds_in_the_minute_with_only_her_fail_the_way_even_if_every_line_is_heard(self):
        r = analyze.way_report(scene("headphones", 0.0, 60, door_bangs=2))
        self.assertEqual((r["perceived"], r["false_alarms"], r["passes"]), (12, 2, False))

    def test_one_sound_is_allowed_and_ten_lines_are_not_enough(self):
        self.assertTrue(analyze.way_report(scene("headphones", 0.0, 60, door_bangs=1))["passes"])

    def test_a_way_with_lines_missing_is_incomplete_and_never_a_failure(self):
        self.assertIsNone(analyze.way_report(scene("headphones", 0.0, 60, lines=10)))

    def test_eleven_of_twelve_is_the_least_that_passes(self):
        clips = copy.deepcopy(scene("headphones", 0.0, 60))
        silent = next(c for c in clips if c["part"] == "phrase")
        silent["mic"] = quiet_room(len(silent["mic"]), 99)
        r = analyze.way_report(clips)
        self.assertEqual((r["perceived"], r["passes"]), (11, True))
        second = [c for c in clips if c["part"] == "phrase"][1]
        second["mic"] = quiet_room(len(second["mic"]), 98)
        r = analyze.way_report(clips)
        self.assertEqual((r["perceived"], r["passes"]), (10, False))

    def test_a_sound_before_the_moment_the_line_was_asked_is_not_a_line(self):
        clips = copy.deepcopy(scene("headphones", 0.0, 60))
        early = next(c for c in clips if c["part"] == "phrase")
        m = len(early["mic"])
        early["mic"] = mix(quiet_room(m, 5), burst(m, 0.0, 0.35, 9000, 1))
        self.assertEqual(analyze.way_report(clips)["perceived"], 11)

    def test_without_the_alone_stretch_there_is_no_report(self):
        self.assertIsNone(analyze.way_report([c for c in scene("headphones", 0.0, 60) if c["part"] != "alone"]))


def sample(clip, group, when, ref_gain=1):
    def wav(samples):
        data = struct.pack(f"<{len(samples)}h", *samples)
        return base64.b64encode(b"RIFF" + struct.pack("<i", 36 + len(data)) + b"WAVEfmt " + struct.pack("<ihhiihh", 16, 1, 1, RATE, 2 * RATE, 2, 16) + b"data" + struct.pack("<i", len(data)) + data).decode()
    body = {"origin": "echo_test", "echoWay": clip["way"], "echoPart": clip["part"], "groupId": group, "activatedAt": when,
            "wav": wav(clip["mic"]), "referenceWav": wav(clip["ref"]), "momentMs": clip["momentMs"] or None, "phrase": None}
    return json.dumps(body)


class Report(unittest.TestCase):
    def folder(self, scenes):
        d = tempfile.TemporaryDirectory()
        self.addCleanup(d.cleanup)
        n = 0
        for (way, group, when), clips in scenes.items():
            for clip in clips:
                n += 1
                (Path(d.name) / f"{n:04d}.json").write_text(sample(clip, group, when))
        (Path(d.name) / "other.json").write_text(json.dumps({"origin": "wake_word"}))
        (Path(d.name) / "broken.json").write_text("{not json")
        return d.name

    def run_main(self, folder):
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = analyze.main([folder])
        return code, out.getvalue(), err.getvalue()

    def test_the_speaker_passing_is_said_in_plain_words_and_only_echo_samples_are_read(self):
        folder = self.folder({("speaker_builtin", "g1", "2027-01-02T10:00:00Z"): scene("speaker_builtin", 0.04, 80),
                              ("speaker_own", "g2", "2027-01-02T10:05:00Z"): scene("speaker_own", 0.45, 80, user_loudness=0),
                              ("headphones", "g3", "2027-01-02T10:10:00Z"): scene("headphones", 0.0, 60, door_bangs=2)})
        code, out, _ = self.run_main(folder)
        self.assertEqual(code, 0)
        self.assertIn("Alto-falante, cancelador do celular: 12 de 12 frases percebidas, 0 alarme(s) falso(s)", out)
        self.assertIn("-> PASSA", out.splitlines()[1])
        self.assertIn("NÃO PASSA", out.splitlines()[2]); self.assertIn("NÃO PASSA", out.splitlines()[3])
        self.assertTrue(out.splitlines()[-1].startswith("O alto-falante passa"))

    def test_only_the_headphones_passing_and_nothing_passing_are_told_apart(self):
        good = {("headphones", "g3", "2027-01-02T10:10:00Z"): scene("headphones", 0.0, 60)}
        bad = {("speaker_builtin", "g1", "2027-01-02T10:00:00Z"): scene("speaker_builtin", 0.45, 80, user_loudness=900),
               ("speaker_own", "g2", "2027-01-02T10:05:00Z"): scene("speaker_own", 0.45, 80, user_loudness=5)}
        _, out, _ = self.run_main(self.folder({**good, **bad}))
        self.assertTrue(out.splitlines()[-1].startswith("Só o fone passa"), out)
        bad[("headphones", "g3", "2027-01-02T10:10:00Z")] = scene("headphones", 0.0, 60, user_loudness=5)
        _, out, _ = self.run_main(self.folder(bad))
        self.assertTrue(out.splitlines()[-1].startswith("Nem o fone passa"), out)

    def test_a_way_with_lines_missing_is_never_told_as_a_failure(self):
        folder = self.folder({("headphones", "g", "2027-01-02T10:00:00Z"): scene("headphones", 0.0, 60, lines=10)})
        _, out, _ = self.run_main(folder)
        self.assertNotIn("Nem o fone passa", out)
        self.assertTrue(out.splitlines()[-1].startswith("Faltam gravações completas"))

    def test_a_missing_way_is_named_and_an_empty_folder_is_an_error(self):
        _, out, _ = self.run_main(self.folder({("headphones", "g3", "2027-01-02T10:10:00Z"): scene("headphones", 0.0, 60)}))
        self.assertIn("- Alto-falante, cancelador do celular: gravação incompleta ou ausente.", out)
        self.assertTrue(out.splitlines()[-1].startswith("Faltam gravações completas"))
        code, _, err = self.run_main(tempfile.mkdtemp())
        self.assertEqual(code, 1); self.assertIn("Nenhuma gravação", err)

    def test_the_latest_session_of_a_way_is_the_one_judged(self):
        old = scene("headphones", 0.0, 60, user_loudness=5)
        new = scene("headphones", 0.0, 60)
        found = analyze.load(self.folder({("headphones", "old", "2027-01-01T10:00:00Z"): old, ("headphones", "new", "2027-01-02T10:00:00Z"): new}))
        self.assertTrue(analyze.way_report(found["headphones"])["passes"])


if __name__ == "__main__":
    unittest.main()
