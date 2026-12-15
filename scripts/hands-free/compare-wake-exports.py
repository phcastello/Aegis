#!/usr/bin/env python3
"""Offline comparison of hands-free latency exports (desktop and Android, schema 2).

Usage: python3 -I scripts/hands-free/compare-wake-exports.py FILE... [--json]
       python3 -I scripts/hands-free/compare-wake-exports.py --before FILE... --after FILE... [--json]
No network and no live modules. Offsets are relative to the decision origin and may be negative;
durations are differences of two marks of the same record, checked against the pipeline order.
"""
import argparse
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
OUTCOMES = {SUCCESS, "coordinator_unavailable", "timed_out", "suppressed", "cancelled", "rejected"}
CUE_RESULTS = {"completed", "cancelled", "failed"}
DELIVERED_TURNS = {"played"}
DESKTOP_PLATFORMS = {"linux", "windows"}
TOKEN = re.compile(r"[A-Za-z0-9._+-]{1,80}")
NAME = re.compile(r"[a-z][a-z0-9_]{0,80}")
OFFSET_MARKS = ["primary_candidate_observed", "cue_enqueued", "cue_finished"]
# (name, start mark, end mark) in pipeline order; a negative difference is impossible and never clamped
DURATIONS = [
    ("candidate_to_claim_started", "primary_candidate_observed", "claim_started"),
    ("claim", "claim_started", "claim_finished"),
    ("verification", "verification_finished", "verification_and_claim_finished"),
    ("candidate_to_cue_enqueued", "primary_candidate_observed", "cue_enqueued"),
    ("cue_output_open", "cue_enqueued", "cue_output_opened"),
    ("cue_pcm_submit", "cue_output_opened", "cue_pcm_submitted"),
    ("cue_enqueued_to_finished", "cue_enqueued", "cue_finished"),
]
COORDINATOR = ["serverElectionMs", "outsideServerElectionMs", "serverAuthenticationMs"]
TURN_METRICS = ["vad_frame_to_first_useful_pcm_delivered_estimate", "endpoint_to_first_useful_pcm_delivered"]
CROSS_DEVICE = [
    ("offset:cue_enqueued", "decision to cue request/enqueue"),
    ("duration:candidate_to_cue_enqueued", "candidate observed to cue request/enqueue"),
    ("coordinator:serverElectionMs", "coordinator server election time"),
]
KNOWN_MARKS = set(OFFSET_MARKS) | {m for _, a, b in DURATIONS for m in (a, b)} | {
    "activation_authorized", "candidate_read_started", "candidate_read_returned", "detector_started",
    "capture_state_published", "media_focus_requested", "media_focus_returned", "panel_requested",
    "panel_dispatched", "panel_first_draw", "result_observed", "verification_preparation_started",
    "verification_worker_started", "cue_worker_started", "cue_play_returned", "cue_first_head_observed"}


class ExportError(Exception):
    pass


def _int(v):
    return v if type(v) is int else None


def _dict(v):
    return v if isinstance(v, dict) else {}


def _enum(v, allowed):
    return v if isinstance(v, str) and v in allowed else None


def _token(v):
    return v if isinstance(v, str) and TOKEN.fullmatch(v) else None


def _version(v):
    return str(v) if type(v) is int else _token(v)


def _ints(d):
    # missing or non-integer values are skipped, never turned into 0
    return {k: v for k, v in _dict(d).items() if isinstance(k, str) and NAME.fullmatch(k) and _int(v) is not None}


def _turn(t):
    outcome = _token(t.get("outcome")) or "unrecognized"
    return {"outcome": outcome, "durationsMs": {k: v for k, v in _ints(t.get("durationsMs")).items() if v >= 0}}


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
    records, skipped = [], 0
    for raw in data["wakeActivations"]:
        if not isinstance(raw, dict):
            skipped += 1
            continue
        offsets = _ints(raw.get("offsetsMs"))
        skipped += len(_dict(raw.get("offsetsMs"))) - len(offsets)
        coord = {k: _int(_dict(raw.get("coordinator")).get(k)) for k in COORDINATOR}
        observed = raw.get("candidateObservedAt")
        records.append({
            "platform": platform,
            "observedAt": observed if isinstance(observed, str) and len(observed) <= 40 else None,
            "outcome": _enum(raw.get("outcome"), OUTCOMES) or "unrecognized",
            "cueResult": _enum(raw.get("cueResult"), CUE_RESULTS),
            "appVersion": _version(raw.get("appVersion")) or file_version,
            "build": _version(raw.get("build")) or file_build,
            "offsetBasis": _token(raw.get("offsetBasis")),
            "offsetsMs": offsets,
            "coordinator": {k: v for k, v in coord.items() if v is not None} or None,
        })
    if platform == "android":
        events = data.get("events") if isinstance(data.get("events"), list) else []
        raw_turns = [_dict(e.get("details")) for e in events if isinstance(e, dict) and e.get("name") == "turn_latency"]
    else:
        raw_turns = data.get("turnActivations") if isinstance(data.get("turnActivations"), list) else None
    days = []
    if isinstance(data.get("days"), dict):
        days = [_stages(d) for d in data["days"].values() if isinstance(d, dict)]
    return {"platform": platform, "appVersion": file_version, "build": file_build, "records": records,
            "skipped": skipped, "turns": None if raw_turns is None else [_turn(t) for t in raw_turns if isinstance(t, dict)],
            "days": days}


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
    n, total, lo, hi = s["count"], s["sum"], s["min"], s["max"]
    if n is None or n < 1 or total is None:
        return None
    if n == 1:
        return ("exact", [total])
    if n == 2 and lo is not None and hi is not None and lo + hi == total:
        return ("exact", [lo, hi])
    return ("summary", {"n": n, "mean": round(total / n, 1), "min": lo, "max": hi})


def analyse(exports):
    seen, agg, impossible = set(), defaultdict(lambda: defaultdict(list)), Counter()
    outcomes, unknown, basis = defaultdict(Counter), Counter(), defaultdict(set)
    counts = Counter()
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
            if rec["outcome"] != SUCCESS or rec["cueResult"] != CUE_OK:
                outcomes[g][rec["outcome"] if rec["outcome"] != SUCCESS else "cue_" + (rec["cueResult"] or "result_missing")] += 1
                continue
            outcomes[g]["success"] += 1
            offs, obs = rec["offsetsMs"], agg[g]
            for m in OFFSET_MARKS:
                if m in offs:
                    obs["offset:" + m].append(offs[m])
            for name, a, b in DURATIONS:
                if a in offs and b in offs:
                    if offs[b] - offs[a] < 0:
                        impossible[(g, "duration:" + name)] += 1
                    else:
                        obs["duration:" + name].append(offs[b] - offs[a])
            for k, v in (rec["coordinator"] or {}).items():
                obs["coordinator:" + k].append(v)
    days, day_seen = [], set()
    for ex in exports:
        for stages in ex["days"]:
            k = json.dumps(stages, sort_keys=True)
            if k in day_seen:
                counts["days_duplicates_dropped"] += 1
                continue
            day_seen.add(k)
            days.append(stages)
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
    return {"agg": agg, "impossible": impossible, "outcomes": outcomes, "unknown": unknown, "basis": basis,
            "counts": counts, "days": days, "turn_groups": turn_groups, "inputs": len(exports)}


def _groups(a):
    keys = set(a["agg"]) | set(a["outcomes"]) | set(a["turn_groups"])
    return sorted(keys, key=lambda g: tuple("" if x is None else x for x in g))


def _row(platform, version, build, metric, vals, imp, pooled):
    row = {"platform": platform, "appVersion": version, "build": build, "metric": metric,
           "pooled_mixed_versions": pooled, "impossible": imp}
    row.update(summarize(vals))
    return row


def metric_rows(a):
    rows, groups = [], _groups(a)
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
    exact, summary = defaultdict(list), defaultdict(list)
    for stages in days:
        for stage, s in stages.items():
            r = _reconstruct(s)
            if r is not None and r[0] == "exact":
                exact[stage].extend(r[1])
            elif r is not None:
                summary[stage].append(r[1])
    out = []
    for stage in sorted(set(exact) | set(summary)):
        out.append({"stage": stage, **summarize(exact[stage]), "exact_values": sorted(exact[stage]),
                    "summary_days": summary[stage]})
    return out


def turn_rows(a):
    out = []
    for g in sorted(a["turn_groups"], key=lambda g: tuple("" if x is None else x for x in g)):
        tg = a["turn_groups"][g]
        entry = {"platform": g[0], "appVersion": g[1], "build": g[2]}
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
    groups = _groups(a)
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
            x, y = rb[q], ra[q]
            row[q + "_delta_ms"] = None if x is None or y is None else round(y - x, 2)
            row[q + "_delta_pct"] = None if x is None or y is None or x == 0 else round((y - x) / x * 100, 1)
        rows.append(row)
    return {"rows": rows, "not_compared_mixed_versions": sorted(bm | am)}


def build_report(a):
    return {
        "method": METHOD, "caveat": CAVEAT, "inputs": a["inputs"], "records": dict(a["counts"]),
        "groups": [{"platform": g[0], "appVersion": g[1], "build": g[2], "outcomes": dict(a["outcomes"].get(g, {}))}
                   for g in _groups(a)],
        "metrics": metric_rows(a), "unknown_marks": dict(sorted(a["unknown"].items())),
        "day_aggregates": {"note": "android day aggregates are not split by version",
                           "stages": day_rows(a["days"])},
        "turns": turn_rows(a), "offset_basis": {p: sorted(v) for p, v in sorted(a["basis"].items())},
        "cross_device": cross_rows(a),
    }


def _s(x, none="-"):
    return none if x is None else str(x)


def _f(x):
    return "-" if x is None else (f"{x:.1f}" if isinstance(x, float) else str(x))


def render(rep):
    L = [rep["method"], f"inputs: {rep['inputs']} file(s)"]
    c = rep["records"]
    L.append(f"records: read {c.get('read', 0)}, duplicates dropped {c.get('duplicates_dropped', 0)}, "
             f"kept {c.get('kept', 0)}, skipped fields {c.get('skipped_fields', 0)}, "
             f"day duplicates dropped {c.get('days_duplicates_dropped', 0)}")
    L += ["", "== outcomes (non-success and failures are never in percentiles) =="]
    for g in rep["groups"]:
        L.append(f"{_s(g['platform'])} {_s(g['appVersion'], '(missing)')} build={_s(g['build'])}: "
                 + (", ".join(f"{k}={v}" for k, v in sorted(g["outcomes"].items())) or "no records"))
    L += ["", "== latency, successful observations only (ms) ==",
          "platform version build metric n p50 p95 max impossible"]
    for r in rep["metrics"]:
        p95 = _f(r["p95"]) + ("" if r["p95_label"] == "ok" else f" ({r['p95_label']})")
        L.append(f"{r['platform']} {_s(r['appVersion'], '(missing)')} {_s(r['build'])} {r['metric']} "
                 f"n={r['n']} p50={_f(r['p50'])} p95={p95} max={_f(r['max'])} impossible={r['impossible']}")
    L += ["", "== day aggregates (android; side by side with per-attempt rows above, not added to them) =="]
    for s in rep["day_aggregates"]["stages"]:
        L.append(f"{s['stage']}: exact n={s['n']} p50={_f(s['p50'])} p95={_f(s['p95'])} values={s['exact_values']}")
        for d in s["summary_days"]:
            L.append(f"  non-exact day: n={d['n']} mean={_f(d['mean'])} min={_f(d['min'])} max={_f(d['max'])} (no median or percentile)")
    L += ["", "== B, response latency (turns) =="]
    for t in rep["turns"]:
        head = f"{t['platform']} {_s(t['appVersion'], '(missing)')} build={_s(t['build'])}"
        if t["status"] == "B not exported":
            L.append(f"{head}: B not exported")
            continue
        L.append(f"{head}: turns={len(t['turns'])} delivered={t['delivered_turns']} not_delivered={t['not_delivered']}")
        for i, turn in enumerate(t["turns"], 1):
            L.append(f"  turn {i}: outcome={turn['outcome']} " + " ".join(f"{k}={v}" for k, v in sorted(turn["durationsMs"].items())))
        L.append("  B: no valid sample" if t["b"] == "no valid sample" else
                 "  B: " + "; ".join(f"{m} n={v['n']} p50={_f(v['p50'])}" for m, v in t["b"].items()))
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


def main(argv=None, out=None, err=None):
    out = out or sys.stdout
    err = err or sys.stderr
    ap = argparse.ArgumentParser(description="Compare hands-free latency exports offline.")
    ap.add_argument("files", nargs="*", metavar="FILE")
    ap.add_argument("--before", nargs="+", metavar="FILE")
    ap.add_argument("--after", nargs="+", metavar="FILE")
    ap.add_argument("--json", action="store_true", help="print machine output with stable keys")
    args = ap.parse_args(argv)
    if (args.before is None) != (args.after is None):
        ap.error("--before and --after must be given together")
    if args.before is None and not args.files:
        ap.error("give FILE... or --before FILE... --after FILE...")
    if args.before is not None and args.files:
        ap.error("FILE... cannot be combined with --before/--after")
    try:
        if args.before is not None:
            cmp = compare(analyse(load(args.before)), analyse(load(args.after)))
            if args.json:
                out.write(json.dumps({"method": METHOD, "caveat": CAVEAT, **cmp}, indent=2) + "\n")
            else:
                out.write("\n".join(render_compare(cmp)) + "\n")
            return 0
        rep = build_report(analyse(load(args.files)))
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
