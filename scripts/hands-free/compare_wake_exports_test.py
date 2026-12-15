"""Synthetic fixtures only: prove the offline comparator's population, duration and schema rules."""
import contextlib
import importlib.util
import io
import json
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location("compare_wake_exports", Path(__file__).with_name("compare-wake-exports.py"))
cmp_mod = importlib.util.module_from_spec(spec)
spec.loader.exec_module(cmp_mod)
VERSION = "0.0.1-synthetic"


def record(at, offsets, outcome="activation_requested", cue="completed", version=None, build=None):
    raw = {"candidateObservedAt": at, "offsetBasis": "synthetic_basis", "offsetsMs": offsets, "outcome": outcome}
    if cue is not None:
        raw["cueResult"] = cue
    if version is not None:
        raw["appVersion"] = version
    if build is not None:
        raw["build"] = build
    return raw


def completed(i, cue_enqueued=300, primary=-20):
    return record(f"2026-01-01T00:00:{i:02d}Z", {"primary_candidate_observed": primary, "claim_started": 0,
                                                 "claim_finished": 400, "cue_enqueued": cue_enqueued,
                                                 "cue_finished": cue_enqueued + 40})


def desktop(records, version=VERSION, platform="linux"):
    return {"schema": 2, "platform": platform, "appVersion": version, "detector": "synthetic",
            "captureSampleRate": 16000, "wakeActivations": records}


def android(records=(), day=None, events=(), version=VERSION, build="1"):
    return {"schema": 2, "appVersion": version, "build": build, "timezone": "UTC", "wakeActivations": list(records),
            "days": {"d1": day or {}}, "events": list(events)}


def raw_day(stage, count, total, lo, hi):
    # the export's own key names: <stage>Ms, <stage>Count, <stage>MinMs, <stage>MaxMs
    return {stage + "Ms": total, stage + "Count": count, stage + "MinMs": lo, stage + "MaxMs": hi}


def analyse_one(data):
    return cmp_mod.analyse([cmp_mod.parse_export(data)])


def run_cli(argv):
    out, err = io.StringIO(), io.StringIO()
    code = cmp_mod.main(argv, out=out, err=err)
    return code, out.getvalue(), err.getvalue()


def metric(a, platform, name, version=VERSION, build=None):
    for r in cmp_mod.metric_rows(a):
        if (r["platform"], r["metric"], r["appVersion"], r["build"]) == (platform, name, version, build):
            return r
    return None


class CompareWakeExportsTests(unittest.TestCase):
    def test_duplicates_within_and_across_files_are_dropped_and_counted(self):
        same = completed(1)
        a = cmp_mod.analyse([cmp_mod.parse_export(desktop([same, same, completed(2)])),
                             cmp_mod.parse_export(desktop([same, completed(2)]))])
        self.assertEqual((a["counts"]["read"], a["counts"]["kept"], a["counts"]["duplicates_dropped"]), (5, 2, 3))

    def test_same_timestamp_with_different_offsets_or_outcome_is_not_a_duplicate(self):
        at = completed(1)["candidateObservedAt"]
        a = analyse_one(desktop([completed(1), completed(1, cue_enqueued=301), record(at, {}, outcome="suppressed", cue=None)]))
        self.assertEqual(a["counts"]["duplicates_dropped"], 0)

    def test_missing_optional_fields_never_crash_or_become_zero(self):
        broken = record("2026-01-01T00:00:09Z", {"cue_enqueued": "300", "primary_candidate_observed": True}, cue=None)
        del broken["offsetBasis"]
        data = {"schema": 2, "platform": "linux", "detector": "x", "wakeActivations": [broken, "junk", completed(3)]}
        a = analyse_one(data)
        self.assertEqual(a["counts"]["kept"], 2)
        self.assertEqual(metric(a, "linux", "offset:cue_enqueued", version=None)["n"], 1)
        self.assertEqual(a["outcomes"][("linux", None, None)]["cue_result_missing"], 1)
        self.assertEqual(a["counts"]["skipped_fields"], 3)

    def test_mixed_versions_are_listed_per_version_and_pooled_only_with_label(self):
        a = cmp_mod.analyse([cmp_mod.parse_export(desktop([completed(1)], version="1.0.0")),
                             cmp_mod.parse_export(desktop([completed(2)], version="1.1.0"))])
        rows = cmp_mod.metric_rows(a)
        per_version = sorted(r["appVersion"] for r in rows if r["metric"] == "offset:cue_enqueued" and not r["pooled_mixed_versions"])
        self.assertEqual(per_version, ["1.0.0", "1.1.0"])
        pooled = [r for r in rows if r["pooled_mixed_versions"]]
        self.assertTrue(pooled)
        self.assertTrue(all(r["appVersion"] == "mixed versions" for r in pooled))

    def test_day_aggregate_reconstruction_for_count_one_two_mismatch_and_three(self):
        day = {}
        day.update(raw_day("s_one", 1, 500, 500, 500))
        day.update(raw_day("s_two", 2, 300, 100, 200))
        day.update(raw_day("s_bad", 2, 300, 100, 150))
        day.update(raw_day("s_three", 3, 900, 100, 500))
        rows = {r["stage"]: r for r in cmp_mod.day_rows(analyse_one(android(day=day))["days"])}
        self.assertEqual(rows["s_one"]["exact_values"], [500])
        self.assertEqual(rows["s_two"]["exact_values"], [100, 200])
        self.assertEqual(rows["s_bad"]["summary_days"], [{"n": 2, "mean": 150.0, "min": 100, "max": 150}])
        self.assertEqual(rows["s_bad"]["n"], 0)
        self.assertEqual(rows["s_three"]["summary_days"], [{"n": 3, "mean": 300.0, "min": 100, "max": 500}])
        self.assertEqual(rows["s_three"]["n"], 0)
        self.assertNotIn("p50", rows["s_three"]["summary_days"][0])

    def test_failures_stay_out_of_percentiles_and_are_counted_per_category(self):
        ok = [completed(i, cue_enqueued=100 + i) for i in range(5)]
        fails = [record("f1", {"cue_enqueued": 1}, outcome="coordinator_unavailable", cue=None),
                 record("f2", {"cue_enqueued": 2}, outcome="timed_out", cue=None),
                 record("f3", {"cue_enqueued": 3}, cue="failed"),
                 record("f4", {"cue_enqueued": 4}, cue="cancelled")]
        a = analyse_one(desktop(ok + fails))
        self.assertEqual(metric(a, "linux", "offset:cue_enqueued")["n"], 5)
        self.assertEqual(metric(a, "linux", "offset:cue_enqueued")["max"], 104)
        counts = a["outcomes"][("linux", VERSION, None)]
        self.assertEqual(counts["coordinator_unavailable"], 1)
        self.assertEqual(counts["timed_out"], 1)
        self.assertEqual(counts["cue_failed"], 1)
        self.assertEqual(counts["cue_cancelled"], 1)

    def test_negative_offsets_are_kept_as_valid_relative_times(self):
        a = analyse_one(desktop([completed(1, primary=-30), completed(2, primary=-10)]))
        row = metric(a, "linux", "offset:primary_candidate_observed")
        self.assertEqual((row["n"], row["p50"], row["max"]), (2, -20, -10))

    def test_reversed_pair_is_impossible_counted_and_never_clamped(self):
        reversed_pair = record("rev", {"primary_candidate_observed": 50, "claim_started": 10, "claim_finished": 40})
        a = analyse_one(desktop([completed(1), reversed_pair]))
        row = metric(a, "linux", "duration:candidate_to_claim_started")
        self.assertEqual((row["n"], row["impossible"], row["max"]), (1, 1, 20))
        self.assertEqual(metric(a, "linux", "duration:claim")["n"], 2)

    def test_unknown_extra_marks_are_listed_not_rejected(self):
        extra = record("x1", {"cue_enqueued": 10, "future_new_mark": 5})
        a = analyse_one(desktop([extra]))
        self.assertEqual(a["unknown"], {"future_new_mark": 1})
        self.assertEqual(metric(a, "linux", "offset:cue_enqueued")["n"], 1)

    def test_no_synthetic_turn_and_absent_turn_data_is_not_zero(self):
        events = [{"name": "turn_latency", "details": {"outcome": o, "durationsMs": {"vad_frame_to_first_useful_pcm_delivered_estimate": 900}}}
                  for o in ("cancelled", "interrupted")]
        a = analyse_one(android(events=events))
        rows = cmp_mod.turn_rows(a)
        self.assertEqual(rows[0]["platform"], "android")
        self.assertEqual(rows[0]["b"], "no valid sample")
        self.assertEqual(rows[0]["not_delivered"], {"cancelled": 1, "interrupted": 1})
        desktop_rows = cmp_mod.turn_rows(analyse_one(desktop([completed(1)])))
        self.assertEqual(desktop_rows[0]["status"], "B not exported")

    def test_same_export_loaded_twice_does_not_double_count(self):
        data = desktop([completed(i) for i in range(3)])
        once = analyse_one(data)
        twice = cmp_mod.analyse([cmp_mod.parse_export(data), cmp_mod.parse_export(data)])
        self.assertEqual(metric(once, "linux", "offset:cue_enqueued")["n"], 3)
        self.assertEqual(metric(twice, "linux", "offset:cue_enqueued")["n"], 3)
        self.assertEqual(twice["counts"]["duplicates_dropped"], 3)

    def test_p95_label_and_nearest_rank_method(self):
        small = cmp_mod.summarize(list(range(1, 20)))
        self.assertEqual(small["p95_label"], "insufficient sample")
        full = cmp_mod.summarize(list(range(1, 21)))
        self.assertEqual((full["p95"], full["p50"], full["max"], full["p95_label"]), (19, 10.5, 20, "ok"))

    def test_before_after_delta_in_ms_and_percent(self):
        before = cmp_mod.analyse([cmp_mod.parse_export(desktop([completed(i, cue_enqueued=200) for i in range(20)], "1.0.0"))])
        after = cmp_mod.analyse([cmp_mod.parse_export(desktop([completed(i, cue_enqueued=300) for i in range(20)], "1.1.0"))])
        result = cmp_mod.compare(before, after)
        row = next(r for r in result["rows"] if r["metric"] == "offset:cue_enqueued")
        self.assertEqual((row["p50_delta_ms"], row["p50_delta_pct"]), (100, 50.0))
        self.assertEqual((row["before"]["appVersion"], row["after"]["appVersion"]), ("1.0.0", "1.1.0"))

    def test_unknown_schema_and_unreadable_file_exit_two(self):
        with tempfile.TemporaryDirectory() as tmp:
            future = Path(tmp) / "future.json"
            future.write_text(json.dumps({"schema": 3, "platform": "linux", "detector": "x", "wakeActivations": []}))
            code, _, err = run_cli([str(future)])
            self.assertEqual(code, 2)
            self.assertIn("unknown export schema", err)
            broken = Path(tmp) / "broken.json"
            broken.write_text("{not json")
            code, _, err = run_cli([str(broken)])
            self.assertEqual(code, 2)
            self.assertIn("cannot read", err)

    def test_cli_json_has_stable_keys_and_text_has_caveat(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "linux.json"
            path.write_text(json.dumps(desktop([completed(i) for i in range(4)])))
            code, out, _ = run_cli(["--json", str(path)])
            self.assertEqual(code, 0)
            self.assertEqual(sorted(json.loads(out)), sorted(["caveat", "cross_device", "day_aggregates", "groups",
                                                              "inputs", "method", "metrics", "offset_basis",
                                                              "records", "turns", "unknown_marks"]))
            code, text, _ = run_cli([str(path)])
            self.assertEqual(code, 0)
            self.assertIn(cmp_mod.CAVEAT, text)
            self.assertIn("B not exported", text)


if __name__ == "__main__":
    unittest.main()
