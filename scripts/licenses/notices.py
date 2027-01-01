#!/usr/bin/env python3
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""Build THIRD-PARTY-NOTICES.md: who wrote what we ship and under which license, with each license text once.
Usage: notices.py COLLECT.json GRADLE.tsv OUT.md   (COLLECT.json from collect.py, GRADLE.tsv from gradle_licenses.py)
Rule for "A OR B": comply with the first listed in PREFER (their texts are the lightest); "A AND B": both."""
import collections, json, re, sys

PREFER = ['MIT', 'ISC', 'Zlib', 'BSD-2-Clause', 'BSD-3-Clause', 'Unlicense', '0BSD', 'Unicode-3.0', 'Apache-2.0', 'MPL-2.0', 'BSL-1.0', 'CC0-1.0', 'MIT-0']
COPY = re.compile(r'^\s*(?:copyright\s*(?:\(c\)|©)?|\(c\)|©)\s*(?:19|20)\d\d.*', re.I)


def needed(expr):
    alts = [[x.strip() for x in re.split(r'\s+AND\s+', a)] for a in re.split(r'\s+OR\s+|\s*/\s*', expr.strip('() '))]
    def clean(x): return re.sub(r'\s+WITH\s+.*|[()]', '', x).strip()
    alts = [[clean(x) for x in a] for a in alts]
    return min(alts, key=lambda a: min(PREFER.index(x) if x in PREFER else 99 for x in a))


def copyrights(texts):
    out = []
    for t in texts.values():
        for l in t.splitlines():
            if COPY.match(l) and len(l) < 200 and l.strip() not in out and 'holder' not in l.lower() and 'notice' not in l.lower(): out.append(l.strip())
    return out[:3]


def body(text): return '\n'.join(l for l in text.splitlines() if not COPY.match(l)).strip()


collect = json.load(open(sys.argv[1]))
comps = {}
for t, lst in collect['rust'].items():
    for p in lst: comps[('crate', p['name'], p['version'])] = p
for p in collect['npm']: comps[('npm', p['name'], p['version'])] = p
comps.pop(('crate', 'aegis-node', '0.10.0'), None)  # our own code

samples = collections.defaultdict(collections.Counter)
for p in comps.values():
    ids = needed(p['license'])
    if len(ids) == 1:
        for fn, tx in p['texts'].items():
            if len(tx) < 40000: samples[ids[0]][body(tx)] += 1
canon = {i: c.most_common(1)[0][0] for i, c in samples.items() if len(c.most_common(1)[0][0]) > 200}

by_lic = collections.defaultdict(list)
for (kind, n, v), p in sorted(comps.items()):
    for i in needed(p['license']): by_lic[i].append((kind, n, v, copyrights(p['texts']), p.get('repository')))

gradle = []
for l in open(sys.argv[2]):
    coord, lic = l.rstrip('\n').split('\t')
    g = coord.split(':')[0]
    if g.startswith(('com.google.firebase', 'com.google.android.gms', 'com.google.android.datatransport')): lic = 'Google'
    elif 'onnxruntime' in g: lic = 'MIT'
    else: lic = 'Apache-2.0'  # androidx, Material, OkHttp, Okio, Kotlin, kotlinx, Jackson, Guava, Error Prone, JetBrains annotations, javax.inject, JSpecify
    gradle.append((coord, lic))

o = ['# Avisos de terceiros / Third-party notices', '',
     'Gerado por `scripts/licenses/notices.py`. Lista o que entra nos instaladores (crates Rust por destino, pacotes npm de produção, bibliotecas Android) e a licença de cada um; o texto de cada licença vem uma vez, no fim. Material de terceiros mantém os direitos e as licenças de seus titulares. / Generated list of third-party components shipped in the installers, with each license text once at the end.', '']
for lic in sorted(by_lic):
    o += [f'## {lic}', '']
    for kind, n, v, cr, repo in by_lic[lic]:
        o.append(f'- {n} {v}' + (f' ({"; ".join(cr)})' if cr else (f' <{repo}>' if repo else '')))
    o.append('')
o += ['## Android (Gradle)', '',
      'Apache-2.0: AndroidX, Material Components, OkHttp, Okio, Kotlin, kotlinx, Jackson, Guava (listenablefuture), Error Prone annotations, JetBrains annotations, javax.inject, JSpecify. MIT: ONNX Runtime. Google Play Services, Firebase e Data Transport: termos próprios do Google. / Google Play Services, Firebase and Data Transport: Google\'s own terms.', '']
o += [f'- {c} ({l})' for c, l in gradle]
o += ['', '# Textos das licenças / License texts', '']
seen = set()
for lic in sorted(by_lic):
    if lic in seen: continue
    seen.add(lic)
    o += [f'## {lic}', '', 'Os avisos de copyright de cada componente estão listados acima. / Each component\'s copyright notice is listed above.', '', '```', canon.get(lic) or f'Full text: https://spdx.org/licenses/{lic}.html', '```', '']
if any(l == 'Apache-2.0' for _, l in gradle) and 'Apache-2.0' not in by_lic: o += ['## Apache-2.0', '', 'https://www.apache.org/licenses/LICENSE-2.0.txt', '']
open(sys.argv[3], 'w', encoding='utf-8').write('\n'.join(o))
print(len(comps), 'components;', len(gradle), 'android;', sorted(by_lic), 'no canonical text:', sorted(set(by_lic) - set(canon)))
