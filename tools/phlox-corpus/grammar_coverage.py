#!/usr/bin/env python3
"""Grammar-element coverage from a Cobertura report over ANTLR 3 generated C#.

usage: grammar_coverage.py COV.xml GENERATED.cs... [--uncovered]

ANTLR 3 writes a `// Grammar.g:LINE:COL: element` comment before the code for every
grammar element. An element counts as covered when the first executable line after one
of its comments ran outside a syntactic-predicate fragment (backtracking runs those
speculatively). Alternatives are the elements directly under a `case N:` of a rule's
alternative switch.
"""
import re
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict

args = [a for a in sys.argv[1:] if not a.startswith('--')]
show = '--uncovered' in sys.argv
cov = args[0]
files = args[1:]

hits = defaultdict(dict)
for _, el in ET.iterparse(cov):
    if el.tag == 'class':
        name = el.get('filename')
        lines = hits[name]
        for line in el.iter('line'):
            n = int(line.get('number'))
            lines[n] = max(lines.get(n, 0), int(line.get('hits')))
        el.clear()

point = re.compile(r'//\s*(\w+\.g):(\d+):(\d+):\s*(.*)$')
method = re.compile(r'^\t(?:public|private|protected|internal)[^;=]*\b(\w+)\s*\(')
for path in files:
    lines = hits.get(path) or next((v for k, v in hits.items() if k.endswith(path)), {})
    src = open(path, encoding='utf-8').read().split('\n')
    points = {}
    alt = set()
    current = ''
    for i, text in enumerate(src, 1):
        m = method.match(text)
        if m:
            current = m.group(1)
        m = point.search(text)
        if not m or 'synpred' in current or 'fragment' in current:
            continue
        key = (m.group(1), int(m.group(2)), int(m.group(3)))
        desc = m.group(4).strip()
        j = i + 1
        while j <= len(src) and j not in lines:
            if point.search(src[j - 1]):
                break
            j += 1
        h = lines.get(j, 0)
        prev = points.get(key)
        points[key] = (max(prev[0], h) if prev else h, desc)
        k = i - 1
        while k > 0 and (src[k - 1].strip() in ('', '{') or src[k - 1].strip().startswith('DebugEnterAlt')):
            k -= 1
        if re.match(r'\s*case \d+\s*:', src[k - 1]):
            alt.add(key)
    total = len(points)
    covered = sum(1 for v in points.values() if v[0] > 0)
    atotal = len(alt)
    acovered = sum(1 for k in alt if points[k][0] > 0)
    name = path.split('/')[-1]
    print(f'{name}: elements {covered}/{total}, alternatives {acovered}/{atotal}')
    if show:
        for key in sorted(points):
            if points[key][0] == 0:
                print(f'   {"ALT " if key in alt else "    "}{key[0]}:{key[1]}:{key[2]}  {points[key][1][:110]}')
