# SPDX-License-Identifier: AGPL-3.0-only
# Copyright (C) 2026 Pedro Hasson Castello
# See ADDITIONAL_TERMS.md for the attribution term.

"""Synthetic signals only: prove the word-end classes, lags, gap filling and per-case error handling."""
import array
import contextlib
import importlib.util
import io
import math
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location("wake_end_to_decision", Path(__file__).with_name("wake-end-to-decision.py"))
mod = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mod)


def noise(n):
    out = array.array("h")
    x = 1
    for _ in range(n):
        x = (1103515245 * x + 12345) & 0x7FFFFFFF
        out.append(((x >> 16) % 41) - 20)
    return out


def window(n, bursts):
    samples = noise(n)
    for start, end in bursts:
        for i in range(start, end):
            samples[i] = int(round(8000 * math.sin(2 * math.pi * i / 16)))
    return samples


def classify(samples, decision, margin=9):
    return mod.classify(mod.frame_levels(samples), decision, margin)


class WakeEndToDecisionTest(unittest.TestCase):
    def test_burst_ending_before_decision_gives_its_lag(self):
        cls, lag = classify(window(40000, [(8000, 30400)]), 32000)  # ends 100 ms before D
        self.assertEqual("ends_before_decision", cls)
        self.assertLessEqual(abs(lag - 100), 10)

    def test_burst_ending_inside_lookahead_gives_negative_lag(self):
        cls, lag = classify(window(34560, [(8000, 32800)]), 32000)  # ends 50 ms after D, window ends at D + 2560
        self.assertEqual("ends_after_decision", cls)
        self.assertLess(lag, 0)
        self.assertLessEqual(abs(lag + 50), 10)

    def test_burst_running_to_the_end_is_not_observable(self):
        cls, lag = classify(window(40000, [(8000, 40000)]), 32000)
        self.assertEqual(("active_at_window_end", None), (cls, lag))

    def test_noise_only_is_no_speech(self):
        self.assertEqual(("no_speech", None), classify(window(40000, []), 32000))

    def test_twenty_ms_gap_inside_the_word_is_filled(self):
        # The 30 ms tail after the 20 ms gap is only 3 frames: it is a speech run only if the gap is filled.
        cls, lag = classify(window(40000, [(8000, 16000), (16320, 16800)]), 32000)
        self.assertEqual("ends_before_decision", cls)
        self.assertAlmostEqual(950.0, lag, delta=1.0)  # unfilled gap would give 1000 ms

    def test_thirty_ms_click_after_the_word_is_not_the_word(self):
        cls, lag = classify(window(40000, [(8000, 16000), (25000, 25480)]), 32000)
        self.assertEqual("ends_before_decision", cls)
        self.assertAlmostEqual(1000.0, lag, delta=1.0)  # a taken click would give 407.5 ms

    def test_last_run_starting_before_decision_is_the_word(self):
        cls, lag = classify(window(40000, [(8000, 16000), (36000, 38000)]), 32000)  # later speech is ignored
        self.assertEqual("ends_before_decision", cls)
        self.assertAlmostEqual(1000.0, lag, delta=1.0)

    def test_nearest_rank_percentile(self):
        self.assertEqual(15, mod.nearest_rank([50, 15, 40, 20, 35], 10))
        self.assertEqual(35, mod.nearest_rank([50, 15, 40, 20, 35], 50))
        self.assertEqual(50, mod.nearest_rank([50, 15, 40, 20, 35], 90))
        self.assertEqual(1, mod.nearest_rank(list(range(1, 11)), 10))
        self.assertEqual(9, mod.nearest_rank(list(range(1, 11)), 90))

    def test_bad_cases_are_error_rows_not_a_crash(self):
        def pcm_bytes(samples):
            return samples.tobytes()

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            good = window(40000, [(8000, 30400)])
            (root / "case-good.pcm").write_bytes(pcm_bytes(good))
            (root / "case-good.properties").write_text("candidateSample=32000\ncount=40000\nlabel=correct\n")
            (root / "case-odd.pcm").write_bytes(b"\x00\x01\x02")
            (root / "case-odd.properties").write_text("candidateSample=1\ncount=1\nlabel=false_positive\n")
            (root / "case-short.pcm").write_bytes(pcm_bytes(window(1000, [])))
            (root / "case-short.properties").write_text("candidateSample=100\ncount=1000\nlabel=false_positive\n")
            out = root / "out"
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(0, mod.main([str(root), "--out-dir", str(out)]))
            lines = (out / "per-case.tsv").read_text().splitlines()
            self.assertEqual(4, len(lines))
            rows = {line.split("\t")[0]: line.split("\t") for line in lines[1:]}
            self.assertEqual("ends_before_decision", rows["case-good"][mod.TSV_HEADER.index("class_m9")])
            self.assertEqual("error", rows["case-odd"][mod.TSV_HEADER.index("class_m9")])
            self.assertIn("odd", rows["case-odd"][-1])
            self.assertIn("shorter than the lookahead", rows["case-short"][-1])
            self.assertIn("error", (out / "summary.txt").read_text())


if __name__ == "__main__":
    unittest.main()
