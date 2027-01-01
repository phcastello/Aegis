#!/usr/bin/env python3
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""Collect what the installers ship (Rust crates per target, npm production packages)
and the license texts found next to each component. Usage: collect.py OUT.json
Needs: cargo (offline, Cargo.lock honoured) and apps/aegis-node/node_modules (npm ci).
Android (Gradle), NuGet and image packages are collected by the other scripts here."""
import glob, json, os, subprocess, sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
TAURI = os.path.join(ROOT, 'apps/aegis-node/src-tauri')
TARGETS = {'windows': 'x86_64-pc-windows-msvc', 'fedora': 'x86_64-unknown-linux-gnu', 'android': 'aarch64-linux-android'}
NAMES = ('LICEN', 'COPYING', 'NOTICE', 'UNLICENSE', 'PATENTS')


def texts(directory):
    out = {}
    for f in sorted(glob.glob(os.path.join(directory, '*'))):
        b = os.path.basename(f)
        if os.path.isfile(f) and b.upper().startswith(NAMES) and os.path.getsize(f) < 200_000:
            out[b] = open(f, encoding='utf-8', errors='replace').read().strip()
    return out


def rust(target):
    meta = json.loads(subprocess.check_output(
        ['cargo', 'metadata', '--locked', '--offline', '--format-version', '1', '--filter-platform', target], cwd=TAURI))
    pk = {p['id']: p for p in meta['packages']}
    nodes = {n['id']: n for n in meta['resolve']['nodes']}
    seen, todo = set(), [meta['resolve']['root']]
    while todo:
        i = todo.pop()
        if i in seen: continue
        seen.add(i)
        for d in nodes[i]['deps']:
            # shipped code = normal dependencies; build scripts and dev tools are not in the installer
            if any(k['kind'] is None for k in d['dep_kinds']): todo.append(d['pkg'])
    res = []
    for i in sorted(seen, key=lambda i: (pk[i]['name'], pk[i]['version'])):
        p = pk[i]
        res.append({'name': p['name'], 'version': p['version'], 'license': p['license'] or p.get('license_file') or 'UNKNOWN',
                    'source': 'registry' if (p['source'] or '').startswith('registry') else ('git' if p['source'] else 'local'),
                    'repository': p.get('repository'), 'authors': p.get('authors') or [],
                    'texts': texts(os.path.dirname(p['manifest_path']))})
    return res


def npm():
    base = os.path.join(ROOT, 'apps/aegis-node')
    lock = json.load(open(os.path.join(base, 'package-lock.json')))['packages']
    res = []
    for k, v in sorted(lock.items()):
        if not k.startswith('node_modules/') or v.get('dev') or v.get('link'): continue
        name = k.split('node_modules/')[-1]
        d = os.path.join(base, k)
        if not os.path.isdir(d):  # workspace link target
            d = os.path.join(base, v.get('resolved', ''))
        res.append({'name': name, 'version': v.get('version'), 'license': v.get('license') or 'UNKNOWN',
                    'source': 'npm', 'repository': None, 'authors': [], 'texts': texts(d)})
    return res


out = {'rust': {t: rust(x) for t, x in TARGETS.items()}, 'npm': npm()}
json.dump(out, open(sys.argv[1], 'w'), indent=1)
print({t: len(v) for t, v in out['rust'].items()}, len(out['npm']))
