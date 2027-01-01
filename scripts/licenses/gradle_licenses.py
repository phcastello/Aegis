#!/usr/bin/env python3
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""License of each Android runtime dependency, read from the POM in the Gradle cache.
Usage: gradle_licenses.py DEPS.txt (output of `gradlew :app:dependencies --configuration universalDebugRuntimeClasspath`)."""
import glob, os, re, sys, xml.etree.ElementTree as ET

deps = set()
for l in open(sys.argv[1]):
    m = re.search(r'([\w.\-]+):([\w.\-]+):([\w.\-]+)(?: -> ([\w.\-]+))?', l)
    if m and not l.startswith('project'): deps.add((m[1], m[2], m[4] or m[3]))
caches = glob.glob(os.path.expanduser('~/.gradle/caches/modules-2/files-2.1')) + glob.glob('/var/tmp/*/gradle-home/caches/modules-2/files-2.1')
for g, a, v in sorted(deps):
    names = []
    for c in caches:
        for pom in glob.glob(f'{c}/{g}/{a}/{v}/*/*.pom'):
            root = ET.parse(pom).getroot()
            lic = [n for n in root.iter() if n.tag.rsplit('}', 1)[-1] == 'licenses']
            got = [e.text.strip() for L in lic for e in L.iter() if e.tag.rsplit('}', 1)[-1] == 'name' and e.text]
            names = got or names
    print(f'{g}:{a}:{v}\t{"; ".join(names) or "UNKNOWN (no license in POM)"}')
