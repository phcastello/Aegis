#!/usr/bin/env python3
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""List and download openly licensed audio from Wikimedia Commons categories.

Writes audio to --out and a licence table to --out/licences.json. Only CC0,
public domain, CC-BY and CC-BY-SA files are kept. No credentials involved.
"""
import argparse, json, re, sys, time, urllib.parse, urllib.request
from pathlib import Path

API = "https://commons.wikimedia.org/w/api.php"
OK = re.compile(r"^(CC0|Public domain|PD|CC[ -]BY(?:[ -]SA)?[ -]\d)", re.I)
UA = {"User-Agent": "wake-music-bench/1.0 (research bench)"}


def call(**p):
    p["format"] = "json"
    req = urllib.request.Request(API + "?" + urllib.parse.urlencode(p), headers=UA)
    return json.load(urllib.request.urlopen(req, timeout=60))


def members(cat, limit):
    out, cont = [], {}
    while len(out) < limit:
        r = call(action="query", generator="categorymembers", gcmtitle=cat, gcmtype="file", gcmlimit=50,
                 prop="imageinfo", iiprop="url|size|extmetadata|mime", **cont)
        for page in r.get("query", {}).get("pages", {}).values():
            ii = (page.get("imageinfo") or [{}])[0]
            md = ii.get("extmetadata", {})
            lic = md.get("LicenseShortName", {}).get("value", "")
            if ii.get("mime", "").split("/")[0] in ("audio", "application") and OK.match(lic) and urllib.parse.urlsplit(ii.get("url", "")).path.lower().endswith((".ogg", ".oga", ".flac", ".mp3", ".wav", ".opus")):
                out.append({"title": page["title"], "url": ii["url"], "bytes": ii["size"], "license": lic,
                            "artist": re.sub("<[^>]+>", "", md.get("Artist", {}).get("value", ""))[:80]})
        if "continue" not in r:
            break
        cont = r["continue"]
    return out


def main():
    a = argparse.ArgumentParser()
    a.add_argument("--category", action="append", required=True)
    a.add_argument("--out", type=Path, required=True)
    a.add_argument("--count", type=int, default=8)
    a.add_argument("--max-bytes", type=int, default=15_000_000)
    a.add_argument("--min-bytes", type=int, default=1_500_000)
    a = a.parse_args()
    a.out.mkdir(parents=True, exist_ok=True)
    table, seen = [], set()
    for cat in a.category:
        for m in members(cat, 400):
            if len(table) >= a.count:
                break
            if m["url"] in seen or not a.min_bytes <= m["bytes"] <= a.max_bytes:
                continue
            seen.add(m["url"])
            name = f"{len(table):02d}_" + re.sub(r"\W+", "_", m["title"][5:])[:50] + Path(urllib.parse.urlsplit(m["url"]).path).suffix.lower()
            req = urllib.request.Request(m["url"], headers=UA)
            try:
                (a.out / name).write_bytes(urllib.request.urlopen(req, timeout=120).read())
            except Exception as e:
                print("skip", m["title"], e, file=sys.stderr); time.sleep(2); continue
            m.update(file=name, category=cat); table.append(m); time.sleep(6)
    (a.out / "licences.json").write_text(json.dumps(table, indent=1, ensure_ascii=False))
    print(len(table), "files")


if __name__ == "__main__":
    main()
