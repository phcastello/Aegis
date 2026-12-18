# SPDX-License-Identifier: AGPL-3.0-only
# Copyright (C) 2026 Pedro Hasson Castello
# See ADDITIONAL_TERMS.md for the attribution term.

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


def android(records=(), day=None, events=(), version=VERSION, build="1", days=None):
    return {"schema": 2, "appVersion": version, "build": build, "timezone": "UTC", "wakeActivations": list(records),
            "days": {"2026-01-01": day or {}} if days is None else days, "events": list(events)}


def raw_day(stage, count, total, lo, hi):
    # the export's own key names: <stage>Ms, <stage>Count, <stage>MinMs, <stage>MaxMs
    return {stage + "Ms": total, stage + "Count": count, stage + "MinMs": lo, stage + "MaxMs": hi}


# stage 's': one non-exact day, one exact pair, two single events; 7 events, sum 260
FOUR_DAYS = {"2026-01-01": raw_day("s", 3, 90, 20, 40), "2026-01-02": raw_day("s", 2, 30, 10, 20),
             "2026-01-03": raw_day("s", 1, 60, 60, 60), "2026-01-04": raw_day("s", 1, 80, 80, 80)}


def analyse_one(data, **window):
    return cmp_mod.analyse([cmp_mod.parse_export(data)], **window)


def day_row(a, stage="s"):
    return next(r for r in cmp_mod.day_rows(a["days"]) if r["stage"] == stage)


def text_of(a):
    return "\n".join(cmp_mod.render(cmp_mod.build_report(a)))


def run_cli(argv):
    out, err = io.StringIO(), io.StringIO()
    code = cmp_mod.main(argv, out=out, err=err)
    return code, out.getvalue(), err.getvalue()


def metric(a, platform, name, version=VERSION, build=None):
    for r in cmp_mod.metric_rows(a):
        if (r["platform"], r["metric"], r["appVersion"], r["build"]) == (platform, name, version, build):
            return r
    return None


def with_capture(i, capture):
    raw = completed(i)
    raw["capture"] = capture
    return raw


class CaptureSectionTests(unittest.TestCase):
    def test_present_capture_reports_percentiles_frames_and_counts_impossible_values(self):
        records = [with_capture(1, {"timestampAgeAtReadReturnMs": 38, "framesAheadOfRead": 320}),
                   with_capture(2, {"timestampAgeAtReadReturnMs": 10, "framesAheadOfRead": 0}),
                   with_capture(3, {"timestampAgeAtReadReturnMs": -30, "framesAheadOfRead": -160})]
        a = analyse_one(android(records=records))
        rep = cmp_mod.build_report(a)
        (row,) = rep["capture"]
        self.assertEqual(row["n"], 3)
        self.assertEqual(row["impossible"], 1)
        self.assertEqual(row["captureAgeMs"]["n"], 2)
        self.assertEqual(row["captureAgeMs"]["min"], 10)
        self.assertEqual(row["captureAgeMs"]["max"], 58)
        self.assertEqual(row["captureAgeMs"]["p50"], 34)
        self.assertEqual(row["framesAheadOfRead"], {"min": -160, "max": 320})
        self.assertIn("n=3 captureAgeMs min=10.0 p50=34.0", text_of(a))
        self.assertIn("impossible=1 framesAheadOfRead min=-160 max=320", text_of(a))

    def test_only_impossible_values_leave_empty_percentiles_and_still_count(self):
        a = analyse_one(android(records=[with_capture(1, {"timestampAgeAtReadReturnMs": -5, "framesAheadOfRead": 0})]))
        (row,) = cmp_mod.capture_rows(a)
        self.assertEqual((row["captureAgeMs"]["n"], row["captureAgeMs"]["p50"], row["impossible"]), (0, None, 1))

    def test_absent_capture_leaves_the_report_without_the_section(self):
        a = analyse_one(android(records=[completed(1)]))
        rep = cmp_mod.build_report(a)
        self.assertNotIn("capture", rep)
        self.assertNotIn("capture age", "\n".join(cmp_mod.render(rep)))

    def test_malformed_capture_fields_are_skipped_and_counted_never_zeroed(self):
        cases = [({"timestampAgeAtReadReturnMs": "5", "framesAheadOfRead": 16}, 1),
                 ("bad", 1),
                 ({"timestampAgeAtReadReturnMs": True, "framesAheadOfRead": 1.5}, 2)]
        for capture, skipped in cases:
            a = analyse_one(android(records=[with_capture(1, capture)]))
            self.assertEqual(cmp_mod.capture_rows(a), [], capture)
            self.assertEqual(a["counts"]["skipped_fields"], skipped, capture)

    def test_cue_first_frame_presented_estimate_is_a_known_mark(self):
        a = analyse_one(desktop([record("x1", {"cue_enqueued": 10, "cue_first_frame_presented_estimate": 40})]))
        self.assertEqual(a["unknown"], {})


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
        self.assertEqual(rows["s_one"]["reconstructed"]["values"], [500])
        self.assertEqual(rows["s_two"]["reconstructed"]["values"], [100, 200])
        self.assertEqual(rows["s_bad"]["days"], [{"date": "2026-01-01", "n": 2, "sum": 300, "mean": 150.0, "min": 100,
                                                  "max": 150, "exact_values": None}])
        self.assertEqual(rows["s_bad"]["reconstructed"]["n"], 0)
        self.assertEqual(rows["s_three"]["days"], [{"date": "2026-01-01", "n": 3, "sum": 900, "mean": 300.0, "min": 100,
                                                    "max": 500, "exact_values": None}])
        self.assertEqual(rows["s_three"]["reconstructed"]["n"], 0)
        self.assertNotIn("p50", rows["s_three"]["days"][0])

    def test_same_date_in_two_exports_keeps_one_snapshot_with_the_most_events(self):
        early = android(days={"2026-01-02": raw_day("s", 1, 10, 10, 10)})
        late = android(days={"2026-01-02": raw_day("s", 2, 30, 10, 20)})
        for order in ((early, late), (late, early)):
            a = cmp_mod.analyse([cmp_mod.parse_export(x) for x in order])
            self.assertEqual((day_row(a)["events"], day_row(a)["reconstructed"]["values"]), (2, [10, 20]))
            self.assertEqual((a["counts"]["days_superseded"], a["counts"]["days_kept"]), (1, 1))
        tie = android(days={"2026-01-02": raw_day("s", 1, 99, 99, 99)})
        first_wins = cmp_mod.analyse([cmp_mod.parse_export(early), cmp_mod.parse_export(tie)])
        self.assertEqual(day_row(first_wins)["reconstructed"]["values"], [10])

    def test_different_dates_with_identical_content_are_both_kept_and_non_dates_skipped(self):
        same = raw_day("s", 1, 10, 10, 10)
        a = analyse_one(android(days={"2026-01-02": same, "2026-01-03": dict(same), "d1": dict(same)}))
        self.assertEqual([d["date"] for d in day_row(a)["days"]], ["2026-01-02", "2026-01-03"])
        self.assertEqual((day_row(a)["events"], a["counts"]["days_superseded"], a["counts"]["skipped_fields"]), (2, 0, 1))

    def test_day_mean_is_exact_over_all_days_and_partial_reconstruction_is_labelled_subset(self):
        a = analyse_one(android(days=FOUR_DAYS))
        row = day_row(a)
        self.assertEqual((row["events"], row["sum"], row["mean"], row["min"], row["max"]), (7, 260, 37.1, 10, 80))
        self.assertEqual((row["all_events_reconstructed"], row["reconstructed"]["values"]), (False, [10, 20, 60, 80]))
        text = text_of(a)
        self.assertIn("android s: events=7 mean (exact, from sums)=37.1 min=10 max=80 | reconstructed subset n=4 of 7 "
                      "events: p50=40.0 (subset only, not the median of all events) values=[10, 20, 60, 80]", text)
        self.assertIn("s 2026-01-01: n=3 mean=30.0 min=20 max=40 (not reconstructable)", text)
        self.assertIn("s 2026-01-02: exact [10, 20]", text)
        self.assertIn("day window: first day..last day (inclusive; filters day aggregates only", text)

    def test_day_window_bounds_are_inclusive_and_never_filter_records(self):
        data = android([completed(1)], days=FOUR_DAYS)
        a = analyse_one(data, days_since="2026-01-02", days_until="2026-01-03")
        row = day_row(a)
        self.assertEqual(([d["date"] for d in row["days"]], row["events"], row["mean"]), (["2026-01-02", "2026-01-03"], 3, 30.0))
        self.assertEqual((a["counts"]["days_outside_window"], a["counts"]["kept"]), (2, 1))
        text = text_of(a)
        self.assertIn("day window: 2026-01-02..2026-01-03 (inclusive; filters day aggregates only", text)
        self.assertIn("| all events reconstructed: n=3 p50=20 ", text)
        self.assertEqual(day_row(analyse_one(data, days_until="2026-01-01"))["events"], 3)

    def test_before_after_compares_day_aggregate_events_and_exact_mean(self):
        data = android(days=FOUR_DAYS)
        before, after = analyse_one(data, days_until="2026-01-02"), analyse_one(data, days_since="2026-01-03")
        row = cmp_mod.compare(before, after)["day_aggregates"]["rows"][0]
        self.assertEqual((row["before"], row["after"]), ({"events": 5, "mean": 24.0, "p50": None},
                                                         {"events": 2, "mean": 70.0, "p50": None}))
        self.assertEqual((row["mean_delta_ms"], row["mean_delta_pct"], row["median_determined"]), (46.0, 191.7, False))
        exact = cmp_mod.compare(analyse_one(data, days_since="2026-01-02", days_until="2026-01-02"), after)["day_aggregates"]["rows"][0]
        self.assertEqual((exact["median_determined"], exact["before"]["p50"], exact["after"]["p50"], exact["p50_delta_ms"]),
                         (True, 15.0, 70.0, 55.0))

    def test_cli_splits_one_file_on_both_sides_by_day_window(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "android.json"
            path.write_text(json.dumps(android(days=FOUR_DAYS)))
            split = ["--before", str(path), "--after", str(path), "--before-days-until", "2026-01-02", "--after-days-since", "2026-01-03"]
            code, out, _ = run_cli(split)
            self.assertEqual(code, 0)
            self.assertIn("android day:s: before events=5 mean=24.0 | after events=2 mean=70.0 | mean (exact, from sums) "
                          "delta 46.0 ms (191.7%) | median not determined", out)
            days = json.loads(run_cli(split + ["--json"])[1])["day_aggregates"]
            self.assertEqual((days["before_window"], days["after_window"], days["rows"][0]["after"]["events"]),
                             ({"since": None, "until": "2026-01-02"}, {"since": "2026-01-03", "until": None}, 2))
            for bad in (["--days-since", "2026-13-01", str(path)], ["--days-until", "01/02/2026", str(path)],
                        ["--days-since", "2026-01-03", "--days-until", "2026-01-02", str(path)],
                        ["--before-days-until", "2026-01-02", str(path)], split + ["--days-since", "2026-01-01"]):
                with self.assertRaises(SystemExit) as raised, contextlib.redirect_stderr(io.StringIO()):
                    run_cli(bad)
                self.assertEqual(raised.exception.code, 2)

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

    def test_new_outcome_and_cue_result_names_are_their_own_failure_categories(self):
        a = analyse_one(desktop([record("n1", {}, outcome="identity_changed", cue=None), record("n2", {}, cue="interrupted"),
                                 record("n3", {}, outcome="not a token!", cue=None), record("n4", {}, cue=7),
                                 record("n5", {"cue_enqueued": 5}, outcome="success")]))
        self.assertEqual(dict(a["outcomes"][("linux", VERSION, None)]),
                         {"identity_changed": 1, "cue_interrupted": 1, "unrecognized": 1, "cue_unrecognized": 1,
                          "exported_success": 1})
        self.assertIn("identity_changed=1", text_of(a))
        self.assertEqual(cmp_mod.metric_rows(a), [])

    def test_only_desktop_records_inherit_the_export_file_version(self):
        turn = {"name": "turn_latency", "details": {"outcome": "played", "durationsMs": {}}}
        a = analyse_one(android([completed(1), record("own", {}, version="9.9.9", build="9")], events=[turn]))
        self.assertEqual(sorted(a["outcomes"], key=str), [("android", "9.9.9", "9"), ("android", None, None)])
        self.assertEqual(metric(a, "android", "offset:cue_enqueued", version=None)["n"], 1)
        self.assertIsNone(metric(a, "android", "offset:cue_enqueued", build="1"))
        self.assertIn("android (missing) build=-: success=1", text_of(a))
        self.assertEqual(cmp_mod.turn_rows(a)[0]["version_source"], "version of the export file; turn events carry no version")
        self.assertIn(f"android {VERSION} build=1 (version of the export file; turn events carry no version): turns=1", text_of(a))
        alone = analyse_one(android([completed(1)], events=[turn]))
        self.assertFalse(any(r["pooled_mixed_versions"] for r in cmp_mod.metric_rows(alone)))
        self.assertEqual(list(analyse_one(desktop([completed(1)]))["outcomes"]), [("linux", VERSION, None)])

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

    def test_local_verification_and_the_claim_after_it_are_separate_spans(self):
        marks = {"primary_candidate_observed": 5, "verification_worker_started": 10, "verification_finished": 50,
                 "verification_and_claim_finished": 80, "result_observed": 85, "activation_authorized": 90,
                 "media_focus_requested": 91, "media_focus_returned": 94, "cue_enqueued": 100, "cue_play_returned": 130,
                 "cue_first_head_observed": 140, "cue_pcm_submitted": 150, "cue_finished": 170}
        a = analyse_one(android([record("v1", marks, version=VERSION, build="1")]))
        got = {r["metric"][9:]: r["p50"] for r in cmp_mod.metric_rows(a) if r["metric"].startswith("duration:")}
        self.assertEqual(got, {"candidate_to_verification_started": 5, "local_verification": 40, "claim_after_verification": 30,
                               "result_to_grant": 5, "media_focus": 3, "grant_to_cue_enqueued": 10,
                               "candidate_to_cue_enqueued": 95, "cue_enqueued_to_play_returned": 30,
                               "cue_enqueued_to_first_head": 40, "cue_pcm_submitted_to_finished": 20,
                               "cue_enqueued_to_finished": 70})
        self.assertEqual(a["unknown"], {})

    def test_desktop_claim_steps_are_spans_and_the_unordered_pair_is_a_signed_difference(self):
        marks = {"claim_started": 0, "claim_identity_checked": 2, "claim_identity_lock_acquired": 3, "claim_request_started": 4,
                 "claim_headers_received": 24, "claim_body_read": 25, "claim_identity_rechecked": 27, "claim_finished": 30,
                 "activation_authorized": 40, "cue_enqueued": 35, "capture_state_published": 33,
                 "detector_released": 31, "conversation_event_emitted": 32, "cue_track_built": 36, "cue_pcm_written": 37,
                 "verification_prefix_started": 1, "verification_prefix_finished": 2, "claim_identity_recheck_lock_acquired": 26}
        a = analyse_one(desktop([record("c1", marks)]))
        got = {r["metric"]: (r["p50"], r["impossible"]) for r in cmp_mod.metric_rows(a) if not r["metric"].startswith("offset:")}
        self.assertEqual(got, {"duration:claim_identity_check": (2, 0), "duration:claim_identity_lock_wait": (3, 0),
                               "duration:claim_request_to_headers": (20, 0), "duration:claim_body": (1, 0),
                               "duration:claim_identity_recheck": (2, 0), "duration:claim": (30, 0),
                               "duration:grant_to_cue_enqueued": (None, 1),
                               "signed_difference:grant_to_capture_state_published": (-7, 0)})
        self.assertEqual(a["unknown"], {})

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


def turn(outcome="played", durations=None, **fields):
    return {"outcome": outcome, "durationsMs": durations or {}, **fields}


def android_turns(*turns, version=VERSION):
    return android(events=[{"name": "turn_latency", "details": t} for t in turns], version=version)


def linux_turns(*turns, counters=None, version=VERSION):
    data = desktop([], version=version)
    data["turnActivations"] = list(turns)
    if counters is not None:
        data["turnCounters"] = counters
    return data


def report(*exports):
    return cmp_mod.build_report(cmp_mod.analyse([cmp_mod.parse_export(e) for e in exports]))


def group(rep, platform, kind, route, version=VERSION):
    return next(g for g in rep["turn_telemetry"]["groups"]
                if (g["platform"], g["appVersion"], g["kind"], g["sttRoute"]) == (platform, version, kind, route))


class TurnTelemetryTests(unittest.TestCase):
    def test_old_exports_have_no_telemetry_section(self):
        old = android_turns(turn(durations={"stt_upload": 40}))
        self.assertNotIn("turn_telemetry", report(old))
        self.assertNotIn("turn telemetry", text_of(analyse_one(old)))
        self.assertNotIn("turn_telemetry", report(linux_turns(turn(durations={"stt_request_to_response": 600}))))

    def test_grouping_by_kind_and_route(self):
        rep = report(android_turns(
            turn("played", {"a": 1}, turnKind="after_cue", sttRoute="realtime"),
            turn("played", {"a": 2}, turnKind="after_cue", sttRoute="realtime"),
            turn("cancelled", {"a": 3}, turnKind="after_cue", sttRoute="realtime"),
            turn("played", {"a": 4}, turnKind="continuation", sttRoute="batch_direct")))
        g = group(rep, "android", "after_cue", "realtime")
        self.assertEqual((g["turns"], g["delivered"], g["outcomes"]), (3, 2, {"cancelled": 1, "played": 2}))
        self.assertEqual(group(rep, "android", "continuation", "batch_direct")["delivered"], 1)
        self.assertEqual(len(rep["turn_telemetry"]["groups"]), 2)

    def test_missing_fields_and_unknown_tokens(self):
        rep = report(android_turns(
            turn("played", {"a": 1}),  # old-style turn without telemetry
            turn("played", {"a": 2}, turnKind="weird-token-XYZ", sttRoute="other-route-QQ",
                 sttRouteReason="raw cause with secret text", sttProviderRoute="spoofed")))
        self.assertEqual(group(rep, "android", "(missing)", "(missing)")["turns"], 1)
        g = group(rep, "android", "other", "other")
        self.assertEqual(g["sttRouteReason"], {"other": 1})
        self.assertEqual(g["sttProviderRoute"], {"other": 1})
        text = json.dumps(rep) + "\n".join(cmp_mod.render(rep))
        for raw in ("XYZ", "QQ", "secret", "spoofed"):
            self.assertNotIn(raw, text)

    def test_distributions_reuse_and_new_duration_keys(self):
        rep = report(android_turns(
            turn("played", {"playback_handover": 30, "playback_ready_to_play": 5}, turnKind="after_cue",
                 sttRoute="realtime", sttRouteReason=None, sttProviderRoute="primary", sttConnectionReused=True,
                 chatConnectionReused=False, sttProtocol="h2", chatProtocol="http/1.1", ttsProtocol="other"),
            turn("played", {}, turnKind="after_cue", sttRoute="realtime", sttRouteReason="server_error",
                 sttProviderRoute="fallback", sttConnectionReused=False, sttProtocol=None)))
        g = group(rep, "android", "after_cue", "realtime")
        self.assertEqual(g["sttRouteReason"], {"(missing)": 1, "server_error": 1})
        self.assertEqual(g["sttProviderRoute"], {"primary": 1, "fallback": 1})
        self.assertEqual(g["connection_reused"]["stt"], {"true": 1, "false": 1})
        self.assertEqual(g["connection_reused"]["chat"], {"false": 1, "(missing)": 1})
        self.assertEqual(g["protocol"]["stt"], {"h2": 1, "(missing)": 1})
        self.assertEqual(g["protocol"]["tts"], {"other": 1, "(missing)": 1})
        self.assertEqual(g["durations_ms"]["playback_handover"]["p50"], 30)
        self.assertEqual(g["durations_ms"]["playback_ready_to_play"]["max"], 5)

    def test_percentiles_nearest_rank_and_sample_rule(self):
        turns = [turn("played", {"stt_upload": i}, turnKind="after_cue", sttRoute="realtime") for i in range(1, 21)]
        rep = report(android_turns(*turns, turn("cancelled", {"stt_upload": 9999}, turnKind="after_cue",
                                                sttRoute="realtime")))
        s = group(rep, "android", "after_cue", "realtime")["durations_ms"]["stt_upload"]
        self.assertEqual((s["n"], s["p95"], s["max"], s["p95_label"]), (20, 19, 20, "ok"))
        small = report(android_turns(*turns[:19]))
        small_s = group(small, "android", "after_cue", "realtime")["durations_ms"]
        self.assertEqual(small_s["stt_upload"]["p95_label"], "insufficient sample")

    def test_mixed_versions_stay_separate(self):
        rep = report(android_turns(turn("played", {"stt_upload": 100}, turnKind="after_cue", sttRoute="realtime"),
                                   version="1.0.0"),
                     android_turns(turn("played", {"stt_upload": 200}, turnKind="after_cue", sttRoute="realtime"),
                                   version="1.1.0"))
        rows = [(g["appVersion"], g["turns"], g["durations_ms"]["stt_upload"]["p50"])
                for g in rep["turn_telemetry"]["groups"]]
        self.assertEqual(rows, [("1.0.0", 1, 100), ("1.1.0", 1, 200)])

    def test_linux_glued_estimate_only_for_first_turns(self):
        rep = report(linux_turns(
            turn("played", {"stt_request_to_response": 600}, kind="after_cue", sttRoute="batch_direct",
                 sttProviderRoute="primary", outputEarlyOpened=True, queuedBlocksAtCue=4,
                 blocksBeforeSpeechEstimate=3, endpointSilenceFrames=70, capturedBlocks=90, firstUsefulPcmFrame=4800),
            turn("played", {"stt_request_to_response": 610}, kind="after_cue", sttRoute="batch_direct",
                 outputEarlyOpened=False, queuedBlocksAtCue=4, blocksBeforeSpeechEstimate=250),
            turn("played", {"stt_request_to_response": 300}, kind="continuation", sttRoute="batch_direct",
                 outputEarlyOpened=False, blocksBeforeSpeechEstimate=7)))
        g = group(rep, "linux", "after_cue", "batch_direct")
        self.assertEqual(g["first_turns"], {"n": 2, "with_speech_estimate": 2, "glued_to_wake_word_estimate": 1})
        self.assertEqual(g["outputEarlyOpened"], {"false": 1, "true": 1})
        self.assertEqual(g["sttProviderRoute"], {"(missing)": 1, "primary": 1})
        self.assertEqual(g["numeric"]["capturedBlocks"]["max"], 90)
        self.assertEqual(group(rep, "linux", "continuation", "batch_direct")["first_turns"]["n"], 0)

    def test_turn_counters_one_row_per_file_never_summed(self):
        rep = report(linux_turns(counters={"emptyAfterCue": 2, "emptyContinuation": 1}),
                     linux_turns(counters={"emptyAfterCue": 3, "emptyContinuation": 0}))
        self.assertEqual(rep["turn_telemetry"]["empty_captures"],
                         [{"input": 1, "platform": "linux", "appVersion": VERSION, "build": None,
                           "emptyAfterCue": 2, "emptyContinuation": 1},
                          {"input": 2, "platform": "linux", "appVersion": VERSION, "build": None,
                           "emptyAfterCue": 3, "emptyContinuation": 0}])
        text = "\n".join(cmp_mod.render(rep))
        self.assertIn("input 1: linux", text)
        self.assertIn("input 2: linux", text)
        self.assertNotIn("emptyAfterCue=5", text)
        self.assertIn("NOT summed", text)

    def test_same_export_given_twice_gives_two_equal_rows_not_a_sum(self):
        export = linux_turns(counters={"emptyAfterCue": 4, "emptyContinuation": 2})
        rep = report(export, export)
        rows = rep["turn_telemetry"]["empty_captures"]
        self.assertEqual([(r["input"], r["emptyAfterCue"], r["emptyContinuation"]) for r in rows],
                         [(1, 4, 2), (2, 4, 2)])

    def test_file_without_counters_has_no_row(self):
        rep = report(linux_turns(turn(durations={"stt_request_to_response": 600}, turnKind="after_cue",
                                      sttRoute="batch_direct")),
                     linux_turns(counters={"emptyAfterCue": 1, "emptyContinuation": 0}))
        self.assertEqual([r["input"] for r in rep["turn_telemetry"]["empty_captures"]], [2])

    def test_glued_estimate_boundary_is_strictly_below_queued(self):
        # estimate = 0-based index of the first voiced block; queued blocks have indexes 0 to queued - 1
        cases = [(4, 4, 0), (4, 3, 1), (1, 0, 1), (4, 0, 1), (0, 0, 0), (0, 5, 0)]
        for queued, estimate, glued in cases:
            with self.subTest(queued=queued, estimate=estimate):
                rep = report(linux_turns(turn("played", {"stt_request_to_response": 600}, turnKind="after_cue",
                                              sttRoute="batch_direct", queuedBlocksAtCue=queued,
                                              blocksBeforeSpeechEstimate=estimate)))
                self.assertEqual(group(rep, "linux", "after_cue", "batch_direct")["first_turns"],
                                 {"n": 1, "with_speech_estimate": 1, "glued_to_wake_word_estimate": glued})


def preview_wake(i, offsets_ms, *, outcome="activation_requested", cue="completed", **fields):
    raw = record(f"2026-02-01T00:00:{i:02d}Z", offsets_ms, outcome=outcome, cue=cue)
    raw.update(fields)
    return raw


def offsets(cue=300, primary=-20, **marks):
    # candidate to cue request = cue - primary: 320 for the defaults
    base = {"primary_candidate_observed": primary}
    if cue is not None:
        base["cue_enqueued"] = cue
    return {**base, **marks}


def coord(token):
    raw = {"serverElectionMs": 5}
    if token is not None:
        raw["claimTransport"] = token
    return raw


class PreviewSectionTests(unittest.TestCase):
    def test_claim_transport_per_file_and_token_hand_computed(self):
        # candidate to cue request, ms: direct 320, 420, 520 (valid); 350 failed cue (reached only);
        # -10 reversed (impossible); ready 120; waited suppressed before the cue; no key = absent 320
        records = [preview_wake(1, offsets(300), coordinator=coord("direct")),
                   preview_wake(2, offsets(400), coordinator=coord("direct")),
                   preview_wake(3, offsets(500), coordinator=coord("direct")),
                   preview_wake(4, offsets(350), cue="failed", coordinator=coord("direct")),
                   preview_wake(5, offsets(-30), coordinator=coord("direct")),
                   preview_wake(6, offsets(100), coordinator=coord("preconnected_ready")),
                   preview_wake(7, offsets(None), outcome="suppressed", cue=None, coordinator=coord("preconnected_waited")),
                   preview_wake(8, offsets(300))]
        rep = report(android(records=records))
        rows = {r["claimTransport"]: r for r in rep["claim_transport"]}
        self.assertEqual(sorted(rows), ["absent", "direct", "preconnected_ready", "preconnected_waited"])
        d = rows["direct"]
        self.assertEqual((d["records"], d["reached"], d["impossible"], d["n"], d["p50"], d["p95"]), (5, 5, 1, 3, 420, 520))
        self.assertEqual((rows["preconnected_ready"]["n"], rows["preconnected_ready"]["p50"]), (1, 120))
        w = rows["preconnected_waited"]
        self.assertEqual((w["records"], w["reached"], w["n"], w["p50"]), (1, 0, 0, None))
        self.assertEqual((rows["absent"]["n"], rows["absent"]["p50"]), (1, 320))
        self.assertIn("claimTransport=direct records=5 reached=5 impossible=1 n=3 p50=420", "\n".join(cmp_mod.render(rep)))

    def test_claim_transport_mixed_old_and_new_files_stay_per_file(self):
        new = android(records=[preview_wake(1, offsets(300), coordinator=coord("direct"))])
        newer = android(records=[preview_wake(2, offsets(500), coordinator=coord("direct"))])
        old = android(records=[completed(3)])
        rep = report(new, newer, old)
        self.assertEqual([(r["input"], r["claimTransport"], r["n"], r["p50"]) for r in rep["claim_transport"]],
                         [(1, "direct", 1, 320), (2, "direct", 1, 520), (3, "absent", 1, 320)])

    def test_claim_duration_per_token_hand_computed(self):
        # verification_and_claim_finished - verification_finished, ms, all outcomes:
        # direct 300 (granted), 320 (rejected), 340 (coordinator_unavailable), -10 impossible, no verification left out;
        # preconnected_ready 90 (rejected), 100 (rejected), 110 (suppressed)
        records = [preview_wake(1, offsets(300, verification_finished=100, verification_and_claim_finished=400),
                                coordinator=coord("direct")),
                   preview_wake(2, offsets(None, verification_finished=100, verification_and_claim_finished=420),
                                outcome="rejected", cue=None, coordinator=coord("direct")),
                   preview_wake(3, offsets(None, verification_finished=100, verification_and_claim_finished=440),
                                outcome="coordinator_unavailable", cue=None, coordinator=coord("direct")),
                   preview_wake(4, offsets(None, verification_finished=200, verification_and_claim_finished=190),
                                outcome="rejected", cue=None, coordinator=coord("direct")),
                   preview_wake(5, offsets(None, verification_and_claim_finished=500),
                                outcome="rejected", cue=None, coordinator=coord("direct")),
                   preview_wake(6, offsets(None, verification_finished=50, verification_and_claim_finished=140),
                                outcome="rejected", cue=None, coordinator=coord("preconnected_ready")),
                   preview_wake(7, offsets(None, verification_finished=50, verification_and_claim_finished=150),
                                outcome="rejected", cue=None, coordinator=coord("preconnected_ready")),
                   preview_wake(8, offsets(None, verification_finished=50, verification_and_claim_finished=160),
                                outcome="suppressed", cue=None, coordinator=coord("preconnected_ready"))]
        rep = report(android(records=records))
        rows = {r["claimTransport"]: r for r in rep["claim_transport"]}
        d = rows["direct"]
        # old columns of the same fixture: only record 1 is a valid candidate to cue observation (320)
        self.assertEqual((d["records"], d["reached"], d["impossible"], d["n"], d["p50"], d["p95"]), (5, 1, 0, 1, 320, 320))
        self.assertEqual((d["claim_n"], d["claim_p50"], d["claim_p95"], d["claim_max"], d["claim_impossible"]),
                         (3, 320, 340, 340, 1))
        r = rows["preconnected_ready"]
        self.assertEqual((r["records"], r["n"], r["p50"]), (3, 0, None))
        self.assertEqual((r["claim_n"], r["claim_p50"], r["claim_p95"], r["claim_max"], r["claim_impossible"]),
                         (3, 100, 110, 110, 0))
        text = "\n".join(cmp_mod.render(rep))
        self.assertIn("claimTransport=direct records=5 reached=1 impossible=0 n=1 p50=320 p95=320 (insufficient sample) "
                      "max=320 | claim duration (ms, all outcomes): n=3 p50=320 p95=340 (insufficient sample) max=340 "
                      "claim_impossible=1", text)
        self.assertIn("claim duration (ms, all outcomes): n=3 p50=100 p95=110 (insufficient sample) max=110 "
                      "claim_impossible=0", text)

    def test_early_connection_hand_computed(self):
        # every record with both marks, whatever its outcome: connected - started = 20, 30, 55, 20 valid
        # (outcomes activation_requested, rejected, coordinator_unavailable), -10 impossible; one started only
        records = [preview_wake(1, offsets(300, claim_preconnect_started=-50, claim_preconnect_connected=-30)),
                   preview_wake(2, offsets(None, claim_preconnect_started=-40, claim_preconnect_connected=-10),
                                outcome="rejected", cue=None),
                   preview_wake(3, offsets(None, claim_preconnect_started=-60, claim_preconnect_connected=-5),
                                outcome="coordinator_unavailable", cue=None),
                   preview_wake(4, offsets(None, claim_preconnect_started=-45), outcome="suppressed", cue=None),
                   preview_wake(5, offsets(300, claim_preconnect_started=-50, claim_preconnect_connected=-30), cue="failed"),
                   preview_wake(6, offsets(300)),
                   preview_wake(7, offsets(None, claim_preconnect_started=-10, claim_preconnect_connected=-20),
                                outcome="rejected", cue=None)]
        rep = report(android(records=records))
        (row,) = rep["early_connection"]
        self.assertEqual((row["records_with_both"], row["both_reached_cue"]), (5, 2))
        self.assertEqual((row["started_without_connected"], row["impossible"]), (1, 1))
        self.assertEqual((row["n"], row["p50"], row["p95"], row["max"]), (4, 25, 55, 55))
        text = "\n".join(cmp_mod.render(rep))
        self.assertIn("records_with_both=5 both_reached_cue=2 started_without_connected=1 impossible=1", text)

    def test_turn_wake_join_by_wake_id_only(self):
        wakes = [preview_wake(1, offsets(300), wakeId="aa"), preview_wake(2, offsets(300), wakeId="bb"),
                 preview_wake(3, offsets(300), wakeId="bb"), preview_wake(4, offsets(300)),
                 preview_wake(5, offsets(300), wakeId="dd"), preview_wake(6, offsets(300), wakeId="ee")]
        turns = [turn("played", {}, wakeId="aa", wakeDecisionToEndpointMs=500),   # joins wake aa
                 turn("played", {}, wakeId="bb", wakeDecisionToEndpointMs=700),   # two wake records: not joined
                 turn("played", {}, wakeId="cc"),                                  # no wake record: not joined
                 turn("played", {}),                                               # no wakeId: not joined
                 turn("cancelled", {}, wakeId="dd", wakeDecisionToEndpointMs=900), # joins, not delivered
                 turn("played", {}, wakeId="ee", wakeDecisionToEndpointMs=600)]   # joins
        rep = report(android(records=wakes), android_turns(*turns))
        j = rep["turn_wake_join"]
        self.assertEqual((j["turns"], j["joined"], j["not_joined"], j["wake_records_with_wakeId"]), (6, 3, 3, 5))
        self.assertEqual((j["wakeDecisionToEndpointMs"]["n"], j["wakeDecisionToEndpointMs"]["p50"],
                          j["wakeDecisionToEndpointMs"]["p95"]), (2, 550, 600))

    def test_server_stages_per_stage_and_malformed(self):
        ok = [{"stage": "stt", "endMs": 100, "totalMs": 80, "n": 1},
              {"stage": "chat", "endMs": 400, "totalMs": 250, "n": 2, "count": 2}]
        # distinct durations: turns identical after normalisation are duplicates under the existing rule
        turns = [turn("played", {"a": 1}, serverStages=ok),
                 turn("played", {"a": 2}, serverStages=[{"stage": "stt", "endMs": 120, "totalMs": 90, "n": 1}]),
                 turn("cancelled", {"a": 3}, serverStages=[{"stage": "stt", "endMs": 999, "totalMs": 999, "n": 1}]),
                 turn("played", {"a": 4}, serverStages="bad"),
                 turn("played", {"a": 5}, serverStages=[{"stage": "stt", "endMs": 1, "totalMs": 1}]),
                 turn("played", {"a": 6}, serverStages=[{"stage": "tts", "endMs": 1, "totalMs": 1, "n": 1},
                                                         {"stage": "tts", "endMs": 2, "totalMs": 2, "n": 1}]),
                 turn("played", {"a": 7}, serverStages=[{"stage": "stt", "endMs": 200, "totalMs": 100, "n": 1}, "x"])]
        ss = report(android_turns(*turns))["server_stages"]
        self.assertEqual(ss["malformed"], 4)
        stages = {s["stage"]: s for s in ss["stages"]}
        self.assertEqual(sorted(stages), ["chat", "stt"])
        self.assertEqual(stages["stt"]["turns"], 3)
        self.assertEqual((stages["stt"]["totalMs"]["p50"], stages["stt"]["totalMs"]["p95"]), (85.0, 90))
        self.assertEqual((stages["stt"]["endMs"]["p50"], stages["stt"]["endMs"]["p95"]), (110.0, 120))
        self.assertEqual((stages["chat"]["turns"], stages["chat"]["totalMs"]["p50"]), (1, 250))

    def test_marks_dropped_counts_valid_turns_and_sums(self):
        # distinct durations: turns identical after normalisation are duplicates under the existing rule
        turns = [turn("played", {"a": 1}, marksDropped=3), turn("played", {"a": 2}, marksDropped=0),
                 turn("played", {"a": 3}, marksDropped="3"), turn("played", {"a": 4}, marksDropped=-1),
                 turn("played", {"a": 5})]
        self.assertEqual(report(android_turns(*turns))["marks_dropped"], {"turns": 2, "sum": 3, "malformed": 2})

    def test_device_state_counts_only(self):
        wakes = [preview_wake(1, offsets(300), device={"locked": True, "network": "wifi"}),
                 preview_wake(2, offsets(300), device={"locked": False, "network": "cellular"}),
                 preview_wake(3, offsets(300), device={"network": "carrier-pigeon"}),
                 preview_wake(4, offsets(300)),
                 preview_wake(5, offsets(300), device="bad")]
        rep = report(android(records=wakes))
        self.assertEqual(rep["device_state"], {"wake_records": 5, "with_device": 4,
                                               "locked": {"absent": 3, "false": 1, "true": 1},
                                               "network": {"absent": 2, "cellular": 1, "other": 1, "wifi": 1}})

    def test_malformed_preview_values_never_raise(self):
        wake = preview_wake(1, offsets(300), wakeId={"x": 1}, coordinator={"claimTransport": 5}, device=[1, 2])
        turns = [turn("played", {}, wakeId=["x"], wakeDecisionToEndpointMs="5", marksDropped=None, serverStages=None),
                 turn("played", {}, serverStages=[{"stage": "Bad Stage!", "endMs": 1, "totalMs": 1, "n": 1}])]
        rep = report(android(records=[wake]), android_turns(*turns))
        self.assertEqual(rep["turn_wake_join"]["joined"], 0)
        self.assertEqual(rep["server_stages"]["malformed"], 2)
        self.assertEqual(rep["marks_dropped"]["malformed"], 1)
        self.assertEqual(rep["claim_transport"][0]["claimTransport"], "other")
        self.assertEqual(rep["device_state"]["with_device"], 1)
        "\n".join(cmp_mod.render(rep))

    def test_old_shape_output_is_unchanged_when_preview_keys_are_removed(self):
        wakes = [preview_wake(1, offsets(300, claim_preconnect_started=-50, claim_preconnect_connected=-30),
                              wakeId="aa", coordinator=coord("direct"), device={"locked": True, "network": "wifi"}),
                 preview_wake(2, offsets(400), coordinator=coord("preconnected_ready"))]
        turns = [turn("played", {"stt_upload": 40}, turnKind="after_cue", sttRoute="realtime",
                      wakeId="aa", wakeDecisionToEndpointMs=500, marksDropped=2, serverStages=[
                          {"stage": "stt", "endMs": 100, "totalMs": 80, "n": 1}])]
        new = android(records=wakes, events=[{"name": "turn_latency", "details": t} for t in turns])
        old = json.loads(json.dumps(new))
        for raw in old["wakeActivations"]:
            for key in ("wakeId", "device"):
                raw.pop(key, None)
            raw.get("coordinator", {}).pop("claimTransport", None)
            for mark in cmp_mod.PRECONNECT_MARKS:
                raw["offsetsMs"].pop(mark, None)
        for event in old["events"]:
            for key in ("wakeId", "wakeDecisionToEndpointMs", "marksDropped", "serverStages"):
                event["details"].pop(key, None)
        new_rep, old_rep = report(new), report(old)
        self.assertEqual(set(new_rep) - set(old_rep), {"claim_transport", "early_connection", "turn_wake_join",
                                                       "server_stages", "marks_dropped", "device_state"})
        for key in old_rep:
            self.assertEqual(new_rep[key], old_rep[key], key)
        new_lines, old_lines = cmp_mod.render(new_rep), cmp_mod.render(old_rep)
        self.assertEqual(new_lines[:len(old_lines) - 1], old_lines[:-1])
        self.assertEqual(new_lines[-1], old_lines[-1])
        self.assertEqual(old_lines[-1], cmp_mod.CAVEAT)
        self.assertGreater(len(new_lines), len(old_lines))


if __name__ == "__main__":
    unittest.main()
