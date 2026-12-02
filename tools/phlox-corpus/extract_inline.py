#!/usr/bin/env python3
"""Extract LSL scripts embedded as C# string literals in test sources into a corpus folder.

usage: extract_inline.py OUTDIR PREFIX FILE...
Each verbatim (@"...") or regular literal that looks like an LSL script becomes
OUTDIR/PREFIX-<file>-<n>.lsl. Duplicates (same text) are written once.
"""
import re
import sys
from pathlib import Path

out = Path(sys.argv[1])
prefix = sys.argv[2]
out.mkdir(parents=True, exist_ok=True)
seen = set()


def literals(text):
    i = 0
    n = len(text)
    while i < n:
        c = text[i]
        if text.startswith('//', i):
            i = text.find('\n', i)
            if i < 0:
                return
            continue
        if text.startswith('/*', i):
            i = text.find('*/', i) + 2
            continue
        if c == '@' and i + 1 < n and text[i + 1] == '"':
            j = i + 2
            buf = []
            while j < n:
                if text[j] == '"':
                    if j + 1 < n and text[j + 1] == '"':
                        buf.append('"')
                        j += 2
                        continue
                    break
                buf.append(text[j])
                j += 1
            yield text[i:j + 1], ''.join(buf)
            i = j + 1
            continue
        if c == '"':
            j = i + 1
            buf = []
            while j < n and text[j] != '"':
                if text[j] == '\\':
                    e = text[j + 1]
                    buf.append({'n': '\n', 't': '\t', 'r': '\r', '"': '"', '\\': '\\', '0': '\0'}.get(e, '\\' + e))
                    j += 2
                    continue
                buf.append(text[j])
                j += 1
            yield text[i:j + 1], ''.join(buf)
            i = j + 1
            continue
        if c == "'":
            i = text.find("'", i + 2) + 1 if text[i + 1] == '\\' else i + 3
            continue
        i += 1


for name in sys.argv[3:]:
    path = Path(name)
    text = path.read_text(encoding='utf-8-sig')
    count = 0
    for raw, value in literals(text):
        if '{' not in value or '}' not in value:
            continue
        if not re.search(r'\b(default|state)\b', value) and not re.search(r'\w+\s*\([^)]*\)\s*\{', value):
            continue
        if value in seen:
            continue
        seen.add(value)
        count += 1
        target = out / f'{prefix}-{path.stem}-{count:02d}.lsl'
        target.write_text(value, encoding='utf-8', newline='')
    print(f'{path}: {count}')
