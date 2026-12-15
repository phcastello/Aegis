#!/usr/bin/env python3
"""Offline comparison of hands-free latency exports (desktop and Android, schema 2).

Usage: python3 -I scripts/hands-free/compare-wake-exports.py FILE... [--days-since D] [--days-until D] [--json]
       python3 -I scripts/hands-free/compare-wake-exports.py --before FILE... --after FILE... [--json]
           [--before-days-since D] [--before-days-until D] [--after-days-since D] [--after-days-until D]
No network and no live modules. Offsets are relative to the decision origin and may be negative;
durations are differences of two marks of the same record, checked against the pipeline order.
Day windows (D = YYYY-MM-DD, inclusive) filter day aggregates only, never the per-attempt records.
"""
import argparse
import datetime
import json
import math
import re
import statistics
import sys
from collections import Counter, defaultdict

SCHEMA = 2
P95_MIN_N = 20
METHOD = ("p50 = statistics.median over individual successful observations; p95 = nearest rank "
          "(ceil(0.95*n)-th smallest, integer arithmetic); no outlier is dropped")
CAVEAT = "Caveat: origins and detectors differ between platforms (see offset_basis); compare trends, not absolute values."
SUCCESS = "activation_requested"
CUE_OK = "completed"
DELIVERED_TURNS = {"played"}
DESKTOP_PLATFORMS = {"linux", "windows"}
TOKEN = re.compile(r"[A-Za-z0-9._+-]{1,80}")
NAME = re.compile(r"[a-z][a-z0-9_]{0,80}")
DATE = re.compile(r"[0-9]{4}-[0-9]{2}-[0-9]{2}")
DAY_NOTE = "android day aggregates are not split by version"
DAY_WINDOW_NOTE = "inclusive; filters day aggregates only, per-attempt records carry their own version and are not filtered"
SPAN_NOTE = ("duration:* = ordered pipeline span (a reversed pair is counted as impossible, never clamped); "
             "signed_difference:* = two marks without a fixed order (negative is valid, never impossible)")
OFFSET_MARKS = ["primary_candidate_observed", "cue_enqueued", "cue_finished"]
# (name, start mark, end mark[, ordered]) in pipeline order; a negative difference is impossible and never clamped,
# except in a row flagged ordered=False: its two marks have no fixed order, so it is reported as a signed difference
DURATIONS = [
    ("candidate_to_verification_started", "primary_candidate_observed", "verification_worker_started"),
    ("local_verification", "verification_worker_started", "verification_finished"),
    ("claim_after_verification", "verification_finished", "verification_and_claim_finished"),
    ("candidate_to_claim_started", "primary_candidate_observed", "claim_started"),
    ("claim", "claim_started", "claim_finished"),
    ("claim_identity_check", "claim_started", "claim_identity_checked"),
    ("claim_identity_lock_wait", "claim_started", "claim_identity_lock_acquired"),
    ("claim_request_to_headers", "claim_request_started", "claim_headers_received"),
    ("claim_body", "claim_headers_received", "claim_body_read"),
    ("claim_identity_recheck", "claim_body_read", "claim_identity_rechecked"),
    ("result_to_grant", "result_observed", "activation_authorized"),
    ("grant_to_capture_state_published", "activation_authorized", "capture_state_published", False),
    ("grant_to_cue_enqueued", "activation_authorized", "cue_enqueued"),
    ("media_focus", "media_focus_requested", "media_focus_returned"),
    ("candidate_to_cue_enqueued", "primary_candidate_observed", "cue_enqueued"),
    ("cue_output_open", "cue_enqueued", "cue_output_opened"),
    ("cue_pcm_submit", "cue_output_opened", "cue_pcm_submitted"),
    ("cue_enqueued_to_play_returned", "cue_enqueued", "cue_play_returned"),
    ("cue_enqueued_to_first_head", "cue_enqueued", "cue_first_head_observed"),
    ("cue_pcm_submitted_to_finished", "cue_pcm_submitted", "cue_finished"),
    ("cue_enqueued_to_finished", "cue_enqueued", "cue_finished"),
]
COORDINATOR = ["serverElectionMs", "outsideServerElectionMs", "serverAuthenticationMs"]
TURN_METRICS = ["vad_frame_to_first_useful_pcm_delivered_estimate", "endpoint_to_first_useful_pcm_delivered"]
# closed token lists of the producers (NodeHandsFreeMetrics.kt, desktop_wake_report.rs); other values count as "other"
TURN_KINDS = ("after_cue", "continuation", "assistant_activation", "barge_in", "unknown")
TURN_ROUTES = ("realtime", "batch_direct", "batch_recovery", "interrupted", "prepared_interruption", "not_requested")
TURN_REASONS = ("speech_floor", "capture_unavailable", "prepared_interruption", "pending_overflow", "audio_limit",
                "empty_capture", "commit_failed", "server_error", "protocol_error", "socket_failure", "socket_closed",
                "final_timeout", "not_committed", "closed", "identity_unavailable", "cancelled", "not_transcribed", "other")
PROVIDER_ROUTES = ("primary", "fallback", "unknown")
PROTOCOLS = ("http/1.1", "h2", "other")
STAGES = ("stt", "chat", "tts")
TURN_INTS = ("queuedBlocksAtCue", "blocksBeforeSpeechEstimate", "endpointSilenceFrames", "capturedBlocks",
             "firstUsefulPcmFrame")
EMPTY_KEYS = ("emptyAfterCue", "emptyContinuation")
MISSING = "(missing)"
CROSS_DEVICE = [
    ("offset:cue_enqueued", "decision to cue request/enqueue"),
    ("duration:candidate_to_cue_enqueued", "candidate observed to cue request/enqueue"),
    ("coordinator:serverElectionMs", "coordinator server election time"),
]
KNOWN_MARKS = set(OFFSET_MARKS) | {m for row in DURATIONS for m in row[1:3]} | {
    "activation_authorized", "candidate_read_started", "candidate_read_returned", "detector_started",
    "capture_state_published", "media_focus_requested", "media_focus_returned", "panel_requested",
    "panel_dispatched", "panel_first_draw", "result_observed", "verification_preparation_started",
    "verification_worker_started", "cue_worker_started", "cue_play_returned", "cue_first_head_observed",
    "detector_released", "conversation_event_emitted", "cue_track_built", "cue_pcm_written",
    "verification_prefix_started", "verification_prefix_finished", "claim_identity_recheck_lock_acquired",
    "cue_first_frame_presented_estimate"}
CAPTURE_FRAMES_PER_MS = 16  # 16000 Hz capture


class ExportError(Exception):
    pass


def _int(v):
    return v if type(v) is int else None


def _dict(v):
    return v if isinstance(v, dict) else {}


def _token(v):
    return v if isinstance(v, str) and TOKEN.fullmatch(v) else None


def _version(v):
    return str(v) if type(v) is int else _token(v)


def _ints(d):
    # missing or non-integer values are skipped, never turned into 0
    return {k: v for k, v in _dict(d).items() if isinstance(k, str) and NAME.fullmatch(k) and _int(v) is not None}


def _enum(allowed):
    return lambda v: None if v is None else (v if isinstance(v, str) and v in allowed else "other")


def _flag(v):
    return None if v is None else (v if type(v) is bool else "other")


# (telemetry key, source keys in order, normaliser); a source key absent from the turn leaves the field missing
TURN_FIELDS = [
    ("kind", ("turnKind", "kind"), _enum(TURN_KINDS)),
    ("sttRoute", ("sttRoute",), _enum(TURN_ROUTES)),
    ("sttRouteReason", ("sttRouteReason",), _enum(TURN_REASONS)),
    ("sttProviderRoute", ("sttProviderRoute",), _enum(PROVIDER_ROUTES)),
    ("outputEarlyOpened", ("outputEarlyOpened",), _flag),
    *[(f"{s}ConnectionReused", (f"{s}ConnectionReused",), _flag) for s in STAGES],
    *[(f"{s}Protocol", (f"{s}Protocol",), _enum(PROTOCOLS)) for s in STAGES],
    *[(n, (n,), _int) for n in TURN_INTS],
]


def _telemetry(t):
    tel = {}
    for field, names, norm in TURN_FIELDS:
        for name in names:
            if name in t:
                tel[field] = norm(t[name])
                break
    return tel


def _turn(t):
    outcome = _token(t.get("outcome")) or "unrecognized"
    turn = {"outcome": outcome, "durationsMs": {k: v for k, v in _ints(t.get("durationsMs")).items() if v >= 0}}
    tel = _telemetry(t)
    if tel:  # kept out of old exports so their records and output stay as they were
        turn["telemetry"] = tel
    return turn


def _stages(day):
    # reconstruction happens later; only '<stage>Ms', '<stage>Count', '<stage>MinMs', '<stage>MaxMs' are read
    stages = {}
    for key in day:
        if not isinstance(key, str) or not key.endswith("Ms") or key.endswith(("MinMs", "MaxMs")):
            continue
        stage = key[:-2]
        if NAME.fullmatch(stage):
            stages[stage] = {"sum": _int(day[key]), "count": _int(day.get(stage + "Count")),
                             "min": _int(day.get(stage + "MinMs")), "max": _int(day.get(stage + "MaxMs"))}
    return stages


def parse_export(data):
    if not isinstance(data, dict) or data.get("schema") != SCHEMA or not isinstance(data.get("wakeActivations"), list):
        raise ExportError("unknown export schema")
    if isinstance(data.get("days"), dict) and "build" in data:
        platform = "android"
    elif "detector" in data and data.get("platform") in DESKTOP_PLATFORMS:
        platform = data["platform"]
    else:
        raise ExportError("unknown export schema")
    file_version, file_build = _version(data.get("appVersion")), _version(data.get("build"))
    # a desktop export is the in-memory ring of the exporting process, so its records may inherit the file version;
    # android records outlive app updates: one without its own version stays in the '(missing)' group
    inherited = (None, None) if platform == "android" else (file_version, file_build)
    records, skipped = [], 0
    for raw in data["wakeActivations"]:
        if not isinstance(raw, dict):
            skipped += 1
            continue
        offsets = _ints(raw.get("offsetsMs"))
        skipped += len(_dict(raw.get("offsetsMs"))) - len(offsets)
        coord = {k: _int(_dict(raw.get("coordinator")).get(k)) for k in COORDINATOR}
        capture = None
        if "capture" in raw:
            fields = _dict(raw.get("capture"))
            age, ahead = _int(fields.get("timestampAgeAtReadReturnMs")), _int(fields.get("framesAheadOfRead"))
            # malformed capture fields are skipped like malformed offsets, never turned into 0
            skipped += (2 - ((age is not None) + (ahead is not None))) if isinstance(raw["capture"], dict) else 1
            capture = None if age is None or ahead is None else {"ageMs": age, "framesAhead": ahead}
        observed = raw.get("candidateObservedAt")
        outcome, cue = _token(raw.get("outcome")) or "unrecognized", raw.get("cueResult")
        records.append({
            "platform": platform,
            "observedAt": observed if isinstance(observed, str) and len(observed) <= 40 else None,
            # exported names are kept so a new failure category stays visible; only 'success' is reserved for
            # this report's own count and may not be shadowed by an exported outcome
            "outcome": "exported_success" if outcome == "success" else outcome,
            "cueResult": None if cue is None else _token(cue) or "unrecognized",
            "appVersion": _version(raw.get("appVersion")) or inherited[0],
            "build": _version(raw.get("build")) or inherited[1],
            "offsetBasis": _token(raw.get("offsetBasis")),
            "offsetsMs": offsets,
            "coordinator": {k: v for k, v in coord.items() if v is not None} or None,
            "capture": capture,
        })
    if platform == "android":
        events = data.get("events") if isinstance(data.get("events"), list) else []
        raw_turns = [_dict(e.get("details")) for e in events if isinstance(e, dict) and e.get("name") == "turn_latency"]
    else:
        raw_turns = data.get("turnActivations") if isinstance(data.get("turnActivations"), list) else None
    raw_days = _dict(data.get("days"))
    days = {k: _stages(d) for k, d in raw_days.items() if isinstance(k, str) and DATE.fullmatch(k) and isinstance(d, dict)}
    skipped += len(raw_days) - len(days)
    counters = _dict(data.get("turnCounters"))
    empty = {k: _int(counters.get(k)) for k in EMPTY_KEYS if _int(counters.get(k)) is not None}
    return {"platform": platform, "appVersion": file_version, "build": file_build, "records": records,
            "skipped": skipped, "turns": None if raw_turns is None else [_turn(t) for t in raw_turns if isinstance(t, dict)],
            "days": days, "empty": empty or None}


def _rank(n, pct):
    return (pct * n + 99) // 100


def summarize(values):
    values = sorted(values)
    n = len(values)
    if n == 0:
        return {"n": 0, "p50": None, "p95": None, "max": None, "p95_label": "no sample"}
    return {"n": n, "p50": statistics.median(values), "p95": values[_rank(n, 95) - 1], "max": values[-1],
            "p95_label": "ok" if n >= P95_MIN_N else "insufficient sample"}


def _reconstruct(s):
    # exact_values only when the day's sums force them: one event, or two events whose min + max equal the sum
    n, total, lo, hi = s["count"], s["sum"], s["min"], s["max"]
    if n is None or n < 1 or total is None:
        return None
    exact = None
    if n == 1:
        exact, lo, hi = [total], total, total
    elif n == 2 and lo is not None and hi is not None and lo + hi == total:
        exact = [lo, hi]
    return {"n": n, "sum": total, "mean": round(total / n, 1), "min": lo, "max": hi, "exact_values": exact}


def _day_events(stages):
    return sum(s["count"] or 0 for s in stages.values())


def analyse(exports, days_since=None, days_until=None):
    seen, agg, impossible = set(), defaultdict(lambda: defaultdict(list)), Counter()
    outcomes, unknown, basis = defaultdict(Counter), Counter(), defaultdict(set)
    capture = defaultdict(lambda: {"ages": [], "frames": [], "impossible": 0})
    counts = Counter(dict.fromkeys(("read", "duplicates_dropped", "kept", "skipped_fields", "days_kept",
                                    "days_superseded", "days_outside_window"), 0))
    for ex in exports:
        counts["skipped_fields"] += ex["skipped"]
        for rec in ex["records"]:
            counts["read"] += 1
            key = (rec["platform"], rec["observedAt"], tuple(sorted(rec["offsetsMs"].items())), rec["outcome"])
            if key in seen:
                counts["duplicates_dropped"] += 1
                continue
            seen.add(key)
            counts["kept"] += 1
            g = (rec["platform"], rec["appVersion"], rec["build"])
            if rec["offsetBasis"]:
                basis[rec["platform"]].add(rec["offsetBasis"])
            unknown.update(m for m in rec["offsetsMs"] if m not in KNOWN_MARKS)
            if rec["capture"]:
                cap, ahead = capture[g], rec["capture"]["framesAhead"]
                cap["frames"].append(ahead)
                age_ms = rec["capture"]["ageMs"] + ahead / CAPTURE_FRAMES_PER_MS
                # a frame cannot be read before it is captured: a negative age is counted, not plotted
                if age_ms < 0:
                    cap["impossible"] += 1
                else:
                    cap["ages"].append(age_ms)
            if rec["outcome"] != SUCCESS or rec["cueResult"] != CUE_OK:
                outcomes[g][rec["outcome"] if rec["outcome"] != SUCCESS else "cue_" + (rec["cueResult"] or "result_missing")] += 1
                continue
            outcomes[g]["success"] += 1
            offs, obs = rec["offsetsMs"], agg[g]
            for m in OFFSET_MARKS:
                if m in offs:
                    obs["offset:" + m].append(offs[m])
            for name, a, b, *ordered in DURATIONS:
                if a in offs and b in offs:
                    if ordered == [False]:
                        obs["signed_difference:" + name].append(offs[b] - offs[a])
                    elif offs[b] - offs[a] < 0:
                        impossible[(g, "duration:" + name)] += 1
                    else:
                        obs["duration:" + name].append(offs[b] - offs[a])
            for k, v in (rec["coordinator"] or {}).items():
                obs["coordinator:" + k].append(v)
    # shortcut: one device per platform is assumed for day aggregates, key by a device id when a second device of the same platform exports
    days = {}
    for ex in exports:
        for date, stages in ex["days"].items():
            key = (ex["platform"], date)
            if (days_since and date < days_since) or (days_until and date > days_until):
                counts["days_outside_window"] += 1
            elif key not in days:
                days[key] = stages
            else:
                # aggregates only grow during a day: the snapshot with the most events wins, a tie keeps the first
                counts["days_superseded"] += 1
                if _day_events(stages) > _day_events(days[key]):
                    days[key] = stages
    counts["days_kept"] = len(days)
    turn_groups, turn_seen = defaultdict(lambda: {"exported": False, "turns": []}), set()
    for ex in exports:
        tg = turn_groups[(ex["platform"], ex["appVersion"], ex["build"])]
        if ex["turns"] is None:
            continue
        tg["exported"] = True
        for t in ex["turns"]:
            k = json.dumps(t, sort_keys=True)
            if k not in turn_seen:
                turn_seen.add(k)
                tg["turns"].append(t)
    # cumulative per process: one row per file, never summed (a process's export batches overlap)
    empty = [{"input": i, "platform": ex["platform"], "appVersion": ex["appVersion"], "build": ex["build"], **ex["empty"]}
             for i, ex in enumerate(exports, 1) if ex["empty"]]
    return {"agg": agg, "impossible": impossible, "outcomes": outcomes, "unknown": unknown, "basis": basis,
            "capture": capture, "counts": counts, "days": days, "days_window": {"since": days_since, "until": days_until},
            "turn_groups": turn_groups, "inputs": len(exports), "empty": empty}


def _groups(a, records_only=False):
    # records_only: a group that only holds turns (keyed by the file version) must not make a platform look mixed
    keys = set(a["outcomes"]) if records_only else set(a["agg"]) | set(a["outcomes"]) | set(a["turn_groups"])
    return sorted(keys, key=lambda g: tuple("" if x is None else x for x in g))


def _row(platform, version, build, metric, vals, imp, pooled):
    row = {"platform": platform, "appVersion": version, "build": build, "metric": metric,
           "pooled_mixed_versions": pooled, "impossible": imp}
    row.update(summarize(vals))
    return row


def metric_rows(a):
    rows, groups = [], _groups(a, records_only=True)
    for g in groups:
        names = set(a["agg"].get(g, {})) | {m for (gg, m) in a["impossible"] if gg == g}
        for m in sorted(names):
            vals, imp = a["agg"].get(g, {}).get(m, []), a["impossible"][(g, m)]
            if vals or imp:
                rows.append(_row(g[0], g[1], g[2], m, vals, imp, False))
    for p in sorted({g[0] for g in groups}):
        pg = [g for g in groups if g[0] == p]
        if len(pg) < 2:
            continue
        names = {m for g in pg for m in a["agg"].get(g, {})} | {m for (gg, m) in a["impossible"] if gg in pg}
        for m in sorted(names):
            vals = [v for g in pg for v in a["agg"].get(g, {}).get(m, [])]
            imp = sum(a["impossible"][(g, m)] for g in pg)
            rows.append(_row(p, "mixed versions", "-", m, vals, imp, True))
    return rows


def day_rows(days):
    per = defaultdict(list)
    for (platform, date), stages in sorted(days.items()):
        for stage, s in stages.items():
            r = _reconstruct(s)
            if r is not None:
                per[(platform, stage)].append({"date": date, **r})
    out = []
    for (platform, stage), ds in sorted(per.items()):
        values = sorted(v for d in ds for v in (d["exact_values"] or []))
        events, total = sum(d["n"] for d in ds), sum(d["sum"] for d in ds)
        # the mean of all events is exact (sums and counts add up); a median exists only for reconstructed values
        out.append({"platform": platform, "stage": stage, "events": events, "sum": total, "mean": round(total / events, 1),
                    "min": min((d["min"] for d in ds if d["min"] is not None), default=None),
                    "max": max((d["max"] for d in ds if d["max"] is not None), default=None),
                    "all_events_reconstructed": len(values) == events,
                    "reconstructed": {**summarize(values), "values": values, "scope": "all events" if len(values) == events
                                      else "subset only, not the median of all events"},
                    "days": ds})
    return out


def turn_rows(a):
    out = []
    for g in sorted(a["turn_groups"], key=lambda g: tuple("" if x is None else x for x in g)):
        tg = a["turn_groups"][g]
        entry = {"platform": g[0], "appVersion": g[1], "build": g[2], "version_source": "version of the export file"
                 + ("; turn events carry no version" if g[0] == "android" else "")}
        if not tg["exported"]:
            entry["status"] = "B not exported"
            out.append(entry)
            continue
        ok = [t for t in tg["turns"] if t["outcome"] in DELIVERED_TURNS]
        entry.update(status="exported", turns=tg["turns"], delivered_turns=len(ok),
                     not_delivered=dict(Counter(t["outcome"] for t in tg["turns"] if t["outcome"] not in DELIVERED_TURNS)))
        entry["b"] = "no valid sample" if not ok else {
            m: summarize([t["durationsMs"][m] for t in ok if m in t["durationsMs"]]) for m in TURN_METRICS}
        out.append(entry)
    return out


def _single_rows(a):
    groups = _groups(a, records_only=True)
    single = {}
    for r in metric_rows(a):
        if not r["pooled_mixed_versions"] and sum(1 for g in groups if g[0] == r["platform"]) == 1:
            single[(r["platform"], r["metric"])] = r
    mixed = {g[0] for g in groups if sum(1 for h in groups if h[0] == g[0]) > 1}
    return single, mixed


def cross_rows(a):
    single, mixed = _single_rows(a)
    platforms = sorted({g[0] for g in _groups(a)})
    out = []
    for metric, label in CROSS_DEVICE:
        per = {}
        for p in platforms:
            if p in mixed:
                per[p] = {"status": "mixed versions: not compared"}
                continue
            groups = [g for g in _groups(a) if g[0] == p]
            vals = [v for g in groups for v in a["agg"].get(g, {}).get(metric, [])]
            s = summarize(vals)
            per[p] = {"n": s["n"], "p50": s["p50"]}
        diffs = []
        ready = [p for p in platforms if per[p].get("p50") is not None]
        for i, p in enumerate(ready):
            for q in ready[i + 1:]:
                diffs.append({"a": p, "b": q, "abs_median_diff": round(abs(per[p]["p50"] - per[q]["p50"]), 2)})
        out.append({"metric": metric, "label": label, "platforms": per, "diffs": diffs})
    return out


def _delta(row, name, x, y, digits=2):
    row[name + "_delta_ms"] = None if x is None or y is None else round(y - x, digits)
    row[name + "_delta_pct"] = None if x is None or y is None or x == 0 else round((y - x) / x * 100, 1)


def compare_days(before, after):
    b, a = ({(r["platform"], r["stage"]): r for r in day_rows(x["days"])} for x in (before, after))
    rows = []
    for key in sorted(set(b) & set(a)):
        rb, ra = b[key], a[key]
        # a median is only determined when every event of both sides is reconstructed
        both = rb["all_events_reconstructed"] and ra["all_events_reconstructed"]
        row = {"platform": key[0], "stage": key[1], "median_determined": both}
        for side, r in (("before", rb), ("after", ra)):
            row[side] = {"events": r["events"], "mean": r["mean"], "p50": r["reconstructed"]["p50"] if both else None}
        _delta(row, "mean", rb["sum"] / rb["events"], ra["sum"] / ra["events"], digits=1)
        _delta(row, "p50", row["before"]["p50"], row["after"]["p50"])
        rows.append(row)
    return rows


def compare(before, after):
    bs, bm = _single_rows(before)
    as_, am = _single_rows(after)
    rows = []
    for key in sorted(set(bs) & set(as_)):
        rb, ra = bs[key], as_[key]
        row = {"platform": key[0], "metric": key[1],
               "before": {k: rb[k] for k in ("appVersion", "build", "n", "p50", "p95", "p95_label")},
               "after": {k: ra[k] for k in ("appVersion", "build", "n", "p50", "p95", "p95_label")}}
        for q in ("p50", "p95"):
            _delta(row, q, rb[q], ra[q])
        rows.append(row)
    return {"rows": rows, "not_compared_mixed_versions": sorted(bm | am),
            "day_aggregates": {"note": DAY_NOTE, "window_note": DAY_WINDOW_NOTE, "before_window": before["days_window"],
                               "after_window": after["days_window"], "rows": compare_days(before, after)}}


def _sort_key(g):
    return tuple("" if x is None else str(x) for x in g)


def _tel(t, field):
    return t.get("telemetry", {}).get(field)


def _label(v):
    if v is None:
        return MISSING
    if type(v) is bool:
        return "true" if v else "false"
    return str(v)


def _dist(turns, field):
    return dict(sorted(Counter(_label(_tel(t, field)) for t in turns).items()))


def telemetry_rows(a):
    # group = platform, version, build, turn kind, stt route: never pooled; only delivered turns feed percentiles
    per, any_tel = defaultdict(list), False
    for g, tg in a["turn_groups"].items():
        for t in tg["turns"]:
            any_tel = any_tel or "telemetry" in t
            per[(g[0], g[1], g[2], _tel(t, "kind") or MISSING, _tel(t, "sttRoute") or MISSING)].append(t)
    if not any_tel and not a["empty"]:
        return None
    groups = []
    for key in sorted(per, key=_sort_key):
        ts = per[key]
        delivered = [t for t in ts if t["outcome"] in DELIVERED_TURNS]
        first = [t for t in ts if _tel(t, "queuedBlocksAtCue") is not None]
        with_estimate = [t for t in first if _tel(t, "blocksBeforeSpeechEstimate") is not None]
        groups.append({
            "platform": key[0], "appVersion": key[1], "build": key[2], "kind": key[3], "sttRoute": key[4],
            "turns": len(ts), "delivered": len(delivered),
            "outcomes": dict(sorted(Counter(t["outcome"] for t in ts).items())),
            "durations_ms": {m: summarize([t["durationsMs"][m] for t in delivered if m in t["durationsMs"]])
                             for m in sorted({m for t in delivered for m in t["durationsMs"]})},
            "numeric": {f: summarize([_tel(t, f) for t in delivered if _tel(t, f) is not None])
                        for f in ("endpointSilenceFrames", "capturedBlocks", "firstUsefulPcmFrame")},
            "sttRouteReason": _dist(ts, "sttRouteReason"),
            "sttProviderRoute": _dist(ts, "sttProviderRoute"),
            "connection_reused": {s: _dist(ts, f"{s}ConnectionReused") for s in STAGES},
            "protocol": {s: _dist(ts, f"{s}Protocol") for s in STAGES},
            "outputEarlyOpened": _dist(ts, "outputEarlyOpened"),
            # Linux only: the first turn of a wake carries queuedBlocksAtCue (queued blocks have indexes 0 to it minus 1);
            # an estimate (0-based index of the first voiced block) strictly below it means speech began inside the queue
            "first_turns": {"n": len(first), "with_speech_estimate": len(with_estimate),
                            "glued_to_wake_word_estimate": sum(1 for t in with_estimate
                                                               if _tel(t, "blocksBeforeSpeechEstimate")
                                                               < _tel(t, "queuedBlocksAtCue"))},
        })
    empties = [{"input": e["input"], "platform": e["platform"], "appVersion": e["appVersion"], "build": e["build"],
                **{k: e.get(k) for k in EMPTY_KEYS}} for e in a["empty"]]
    return {"groups": groups, "empty_captures": empties}


def capture_rows(a):
    # only groups whose wake records carry a 'capture' object; framesAheadOfRead covers every such record
    rows = []
    for g in _groups(a, records_only=True):
        c = a["capture"].get(g)
        if not c or not c["frames"]:
            continue
        ages = c["ages"]
        rows.append({"platform": g[0], "appVersion": g[1], "build": g[2], "n": len(c["frames"]),
                     "captureAgeMs": {**summarize(ages), "min": min(ages) if ages else None},
                     "impossible": c["impossible"],
                     "framesAheadOfRead": {"min": min(c["frames"]), "max": max(c["frames"])}})
    return rows


def build_report(a):
    rep = {
        "method": METHOD, "caveat": CAVEAT, "inputs": a["inputs"], "records": dict(a["counts"]),
        "groups": [{"platform": g[0], "appVersion": g[1], "build": g[2], "outcomes": dict(a["outcomes"].get(g, {}))}
                   for g in _groups(a)],
        "metrics": metric_rows(a), "unknown_marks": dict(sorted(a["unknown"].items())),
        "day_aggregates": {"note": DAY_NOTE, "window": a["days_window"], "window_note": DAY_WINDOW_NOTE,
                           "mean_note": "mean (exact, from sums) = sum of day sums / sum of day counts",
                           "stages": day_rows(a["days"])},
        "turns": turn_rows(a), "offset_basis": {p: sorted(v) for p, v in sorted(a["basis"].items())},
        "cross_device": cross_rows(a),
    }
    tel = telemetry_rows(a)
    if tel is not None:
        rep["turn_telemetry"] = tel
    cap = capture_rows(a)
    if cap:
        rep["capture"] = cap
    return rep


def _s(x, none="-"):
    return none if x is None else str(x)


def _kv(d):
    return ", ".join(f"{k}={v}" for k, v in d.items()) or "none"


def _f(x):
    return "-" if x is None else (f"{x:.1f}" if isinstance(x, float) else str(x))


def _p95(r):
    return _f(r["p95"]) + ("" if r["p95_label"] == "ok" else f" ({r['p95_label']})")


def _window(w):
    return f"{w['since'] or 'first day'}..{w['until'] or 'last day'}"


def render(rep):
    L = [rep["method"], f"inputs: {rep['inputs']} file(s)"]
    c = rep["records"]
    L.append(f"records: read {c.get('read', 0)}, duplicates dropped {c.get('duplicates_dropped', 0)}, "
             f"kept {c.get('kept', 0)}, skipped fields {c.get('skipped_fields', 0)}; "
             f"day snapshots: kept {c.get('days_kept', 0)}, superseded {c.get('days_superseded', 0)}, "
             f"outside window {c.get('days_outside_window', 0)}")
    L += ["", "== outcomes (non-success and failures are never in percentiles) =="]
    for g in rep["groups"]:
        L.append(f"{_s(g['platform'])} {_s(g['appVersion'], '(missing)')} build={_s(g['build'])}: "
                 + (", ".join(f"{k}={v}" for k, v in sorted(g["outcomes"].items())) or "no records"))
    L += ["", "== latency, successful observations only (ms) ==", SPAN_NOTE,
          "platform version build metric n p50 p95 max impossible"]
    for r in rep["metrics"]:
        L.append(f"{r['platform']} {_s(r['appVersion'], '(missing)')} {_s(r['build'])} {r['metric']} "
                 f"n={r['n']} p50={_f(r['p50'])} p95={_p95(r)} max={_f(r['max'])} impossible={r['impossible']}")
    if rep.get("capture"):
        L += ["", "== capture age at read (wake records with a capture object; ms; captureAgeMs = timestampAgeAtReadReturnMs "
              "+ framesAheadOfRead / 16; negative = impossible, counted and excluded from the percentiles) =="]
        for r in rep["capture"]:
            c, f = r["captureAgeMs"], r["framesAheadOfRead"]
            L.append(f"{r['platform']} {_s(r['appVersion'], '(missing)')} build={_s(r['build'])} n={r['n']} "
                     f"captureAgeMs min={_f(c['min'])} p50={_f(c['p50'])} p95={_p95(c)} max={_f(c['max'])} "
                     f"impossible={r['impossible']} framesAheadOfRead min={f['min']} max={f['max']}")
    da = rep["day_aggregates"]
    L += ["", "== day aggregates (android; side by side with per-attempt rows above, not added to them) ==",
          f"day window: {_window(da['window'])} ({da['window_note']})",
          f"per stage over all kept days: events = sum of day counts; {da['mean_note']}; "
          "min/max only from days that export them"]
    for s in da["stages"]:
        rec = s["reconstructed"]
        if s["all_events_reconstructed"]:
            tail = f"all events reconstructed: n={rec['n']} p50={_f(rec['p50'])} p95={_p95(rec)}"
        else:
            tail = f"reconstructed subset n={rec['n']} of {s['events']} events: p50={_f(rec['p50'])} ({rec['scope']})"
        L.append(f"{s['platform']} {s['stage']}: events={s['events']} mean (exact, from sums)={_f(s['mean'])} "
                 f"min={_f(s['min'])} max={_f(s['max'])} | {tail} values={rec['values']}")
        for d in s["days"]:
            L.append(f"  {s['stage']} {d['date']}: " + (f"exact {d['exact_values']}" if d["exact_values"] is not None else
                     f"n={d['n']} mean={_f(d['mean'])} min={_f(d['min'])} max={_f(d['max'])} (not reconstructable)"))
    L += ["", "== B, response latency (turns) =="]
    for t in rep["turns"]:
        head = f"{t['platform']} {_s(t['appVersion'], '(missing)')} build={_s(t['build'])} ({t['version_source']})"
        if t["status"] == "B not exported":
            L.append(f"{head}: B not exported")
            continue
        L.append(f"{head}: turns={len(t['turns'])} delivered={t['delivered_turns']} not_delivered={t['not_delivered']}")
        for i, turn in enumerate(t["turns"], 1):
            L.append(f"  turn {i}: outcome={turn['outcome']} " + " ".join(f"{k}={v}" for k, v in sorted(turn["durationsMs"].items())))
        L.append("  B: no valid sample" if t["b"] == "no valid sample" else
                 "  B: " + "; ".join(f"{m} n={v['n']} p50={_f(v['p50'])}" for m, v in t["b"].items()))
    tt = rep.get("turn_telemetry")
    if tt:
        L += ["", "== turn telemetry (delivered turns feed percentiles; platform, version, kind and route never pooled) =="]
        for r in tt["groups"]:
            L.append(f"{r['platform']} {_s(r['appVersion'], '(missing)')} build={_s(r['build'])} kind={r['kind']} "
                     f"route={r['sttRoute']}: turns={r['turns']} delivered={r['delivered']} outcomes={_kv(r['outcomes'])}")
            for m, s in r["durations_ms"].items():
                L.append(f"  {m} (ms): n={s['n']} p50={_f(s['p50'])} p95={_p95(s)} max={_f(s['max'])}")
            for m, s in r["numeric"].items():
                if s["n"]:
                    L.append(f"  {m} (delivered): n={s['n']} p50={_f(s['p50'])} p95={_p95(s)} max={_f(s['max'])}")
            L.append(f"  sttRouteReason: {_kv(r['sttRouteReason'])}")
            L.append(f"  sttProviderRoute: {_kv(r['sttProviderRoute'])}")
            for s in STAGES:
                L.append(f"  {s} connection reused: {_kv(r['connection_reused'][s])} | protocol: {_kv(r['protocol'][s])}")
            L.append(f"  outputEarlyOpened: {_kv(r['outputEarlyOpened'])}")
            ft = r["first_turns"]
            if ft["n"]:
                L.append(f"  first turns (queuedBlocksAtCue present): n={ft['n']}, with blocksBeforeSpeechEstimate="
                         f"{ft['with_speech_estimate']}, estimate of requests glued to the wake word "
                         f"(blocksBeforeSpeechEstimate < queuedBlocksAtCue): {ft['glued_to_wake_word_estimate']}")
        L += ["", "== empty-capture counters (desktop turnCounters: cumulative since the app started, per process; "
              "NOT summed: the last export of a process run holds the total of that run; one row per file) =="]
        for e in tt["empty_captures"]:
            L.append(f"input {e['input']}: {e['platform']} {_s(e['appVersion'], '(missing)')} build={_s(e['build'])}: "
                     + " ".join(f"{k}={_s(e.get(k), MISSING)}" for k in EMPTY_KEYS))
        if not tt["empty_captures"]:
            L.append("none")
    L += ["", "== unknown mark names (accepted, not rejected) =="]
    L.append(", ".join(f"{k}={v}" for k, v in rep["unknown_marks"].items()) or "none")
    L += ["", "== cross-device (metrics present on both platforms) =="]
    L.append("offset_basis: " + "; ".join(f"{p}: {', '.join(b) or 'not exported'}" for p, b in rep["offset_basis"].items()))
    for row in rep["cross_device"]:
        parts = [f"{p} " + (f"n={d['n']} p50={_f(d['p50'])}" if "n" in d else d["status"])
                 for p, d in row["platforms"].items()]
        diff = "; ".join(f"|{d['a']} - {d['b']}| of medians = {d['abs_median_diff']}" for d in row["diffs"]) or "one platform only"
        L.append(f"{row['label']} [{row['metric']}]: " + " | ".join(parts) + " | " + diff)
    L.append(CAVEAT)
    return L


def render_compare(cmp):
    L = ["before/after: delta = after - before (same version groups only; mixed versions not compared)"]
    for r in cmp["rows"]:
        b, a = r["before"], r["after"]
        L.append(f"{r['platform']} {r['metric']}: before {_s(b['appVersion'])} n={b['n']} p50={_f(b['p50'])} p95={_f(b['p95'])}"
                 f" | after {_s(a['appVersion'])} n={a['n']} p50={_f(a['p50'])} p95={_f(a['p95'])}"
                 f" | p50 delta {_f(r['p50_delta_ms'])} ms ({_f(r['p50_delta_pct'])}%)"
                 f" | p95 delta {_f(r['p95_delta_ms'])} ms ({_f(r['p95_delta_pct'])}%)")
    if cmp["not_compared_mixed_versions"]:
        L.append("not compared (mixed versions): " + ", ".join(cmp["not_compared_mixed_versions"]))
    d = cmp["day_aggregates"]
    L.append(f"day aggregates ({d['note']}): before days {_window(d['before_window'])}, "
             f"after days {_window(d['after_window'])} ({d['window_note']})")
    for r in d["rows"]:
        b, a = r["before"], r["after"]
        median = "median not determined" if not r["median_determined"] else (
            f"p50 before={_f(b['p50'])} after={_f(a['p50'])} delta {_f(r['p50_delta_ms'])} ms ({_f(r['p50_delta_pct'])}%)")
        L.append(f"{r['platform']} day:{r['stage']}: before events={b['events']} mean={_f(b['mean'])}"
                 f" | after events={a['events']} mean={_f(a['mean'])}"
                 f" | mean (exact, from sums) delta {_f(r['mean_delta_ms'])} ms ({_f(r['mean_delta_pct'])}%) | {median}")
    L.append(CAVEAT)
    return L


def load(paths):
    exports = []
    for path in paths:
        try:
            with open(path, encoding="utf-8") as f:
                data = json.load(f)
        except (OSError, ValueError):
            raise ExportError(f"cannot read {path}")
        try:
            exports.append(parse_export(data))
        except ExportError as e:
            raise ExportError(f"{path}: {e}")
    return exports


def iso_date(v):
    if not DATE.fullmatch(v):
        raise ValueError(v)
    return datetime.date.fromisoformat(v).isoformat()


def main(argv=None, out=None, err=None):
    out = out or sys.stdout
    err = err or sys.stderr
    ap = argparse.ArgumentParser(description="Compare hands-free latency exports offline.")
    ap.add_argument("files", nargs="*", metavar="FILE")
    ap.add_argument("--before", nargs="+", metavar="FILE")
    ap.add_argument("--after", nargs="+", metavar="FILE")
    ap.add_argument("--json", action="store_true", help="print machine output with stable keys")
    for side in ("", "before-", "after-"):
        for bound in ("since", "until"):
            ap.add_argument(f"--{side}days-{bound}", type=iso_date, metavar="YYYY-MM-DD",
                            help="inclusive bound of the day-aggregate window; per-attempt records are not filtered")
    args = ap.parse_args(argv)
    if (args.before is None) != (args.after is None):
        ap.error("--before and --after must be given together")
    if args.before is None and not args.files:
        ap.error("give FILE... or --before FILE... --after FILE...")
    if args.before is not None and args.files:
        ap.error("FILE... cannot be combined with --before/--after")
    windows = {side: (getattr(args, side + "days_since"), getattr(args, side + "days_until"))
               for side in ("", "before_", "after_")}
    if args.before is None and any(windows["before_"] + windows["after_"]):
        ap.error("--before-days-*/--after-days-* need --before/--after")
    if args.before is not None and any(windows[""]):
        ap.error("with --before/--after use --before-days-*/--after-days-*")
    for since, until in windows.values():
        if since and until and since > until:
            ap.error(f"day window starts after it ends: {since} > {until}")
    try:
        if args.before is not None:
            cmp = compare(analyse(load(args.before), *windows["before_"]), analyse(load(args.after), *windows["after_"]))
            if args.json:
                out.write(json.dumps({"method": METHOD, "caveat": CAVEAT, **cmp}, indent=2) + "\n")
            else:
                out.write("\n".join(render_compare(cmp)) + "\n")
            return 0
        rep = build_report(analyse(load(args.files), *windows[""]))
    except ExportError as e:
        err.write(f"compare-wake-exports: {e}\n")
        return 2
    if args.json:
        out.write(json.dumps(rep, indent=2) + "\n")
    else:
        out.write("\n".join(render(rep)) + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
