#!/usr/bin/env python3
"""Generate operator x type corpus scripts, using the current compiler as the oracle.

usage: matrix.py ORACLE WORKDIR OUTDIR
"""
import re
import subprocess
import sys
from pathlib import Path

oracle, work, outdir = sys.argv[1], Path(sys.argv[2]), Path(sys.argv[3])
work.mkdir(parents=True, exist_ok=True)
outdir.mkdir(parents=True, exist_ok=True)

TYPES = ['integer', 'float', 'string', 'key', 'vector', 'rotation', 'list']
SAMPLE = {
    'integer': '3', 'float': '2.5', 'string': '"s"', 'key': '"00000000-0000-0000-0000-000000000001"',
    'vector': '<1.0, 2.0, 3.0>', 'rotation': '<0.0, 0.0, 0.0, 1.0>', 'list': '[1, 2.0, "x"]',
}
BINARY = {
    'add': '+', 'sub': '-', 'mul': '*', 'div': '/', 'mod': '%', 'shl': '<<', 'shr': '>>',
    'eq': '==', 'ne': '!=', 'lt': '<', 'gt': '>', 'le': '<=', 'ge': '>=',
    'and': '&&', 'or': '||', 'bitor': '|', 'bitand': '&', 'bitxor': '^',
}
ASSIGN = {
    'assign': '=', 'addassign': '+=', 'subassign': '-=', 'mulassign': '*=', 'divassign': '/=',
    'modassign': '%=', 'shlassign': '<<=', 'shrassign': '>>=',
}
UNARY = {'neg': '-{}', 'not': '!{}', 'bitnot': '~{}'}
INCDEC = {'preinc': '++{}', 'predec': '--{}', 'postinc': '{}++', 'postdec': '{}--'}


def script(globals_, body):
    return f'{globals_}default\n{{\n    state_entry()\n    {{\n{body}    }}\n}}\n'


def cases():
    """(group, label, globals, body) for one operation each."""
    for name, op in BINARY.items():
        for a in TYPES:
            for b in TYPES:
                yield (f'binary-{name}', f'{a} {op} {b}', '',
                       f'        {a} a = {SAMPLE[a]};\n        {b} b = {SAMPLE[b]};\n'
                       f'        llOwnerSay((string)(a {op} b));\n')
                # global operands load with gload
                yield (f'binary-{name}-globals', f'{a} {op} {b}',
                       f'{a} ga{TYPES.index(a)}{TYPES.index(b)} = {SAMPLE[a]};\n{b} gb{TYPES.index(a)}{TYPES.index(b)} = {SAMPLE[b]};\n',
                       f'        llOwnerSay((string)(ga{TYPES.index(a)}{TYPES.index(b)} {op} gb{TYPES.index(a)}{TYPES.index(b)}));\n')
    for name, op in ASSIGN.items():
        for a in TYPES:
            for b in TYPES:
                decl = f'        {a} a = {SAMPLE[a]};\n        {b} b = {SAMPLE[b]};\n'
                yield (f'assign-{name}-statement', f'{a} {op} {b}', '', decl + f'        a {op} b;\n')
                yield (f'assign-{name}-expression', f'{a} {op} {b}', '', decl + f'        llOwnerSay((string)(a {op} b));\n')
                yield (f'assign-{name}-global', f'{a} {op} {b}',
                       f'{a} g{TYPES.index(a)}{TYPES.index(b)} = {SAMPLE[a]};\n',
                       f'        {b} b = {SAMPLE[b]};\n        g{TYPES.index(a)}{TYPES.index(b)} {op} b;\n'
                       f'        llOwnerSay((string)(g{TYPES.index(a)}{TYPES.index(b)} {op} b));\n')
        for sub in 'xyzs':
            for owner in ('vector', 'rotation'):
                for b in TYPES:
                    yield (f'assign-{name}-subscript', f'{owner}.{sub} {op} {b}', '',
                           f'        {owner} a = {SAMPLE[owner]};\n        {b} b = {SAMPLE[b]};\n'
                           f'        a.{sub} {op} b;\n        llOwnerSay((string)(a.{sub} {op} b));\n')
    for name, form in UNARY.items():
        for a in TYPES:
            yield (f'unary-{name}', f'{form.format(a)}', '',
                   f'        {a} a = {SAMPLE[a]};\n        llOwnerSay((string)({form.format("a")}));\n')
    for name, form in INCDEC.items():
        for a in TYPES:
            yield (f'incdec-{name}', form.format(a), '',
                   f'        {a} a = {SAMPLE[a]};\n        {form.format("a")};\n        llOwnerSay((string)({form.format("a")}));\n')
            yield (f'incdec-{name}-global', form.format(a), f'{a} g{TYPES.index(a)} = {SAMPLE[a]};\n',
                   f'        {form.format(f"g{TYPES.index(a)}")};\n        llOwnerSay((string)({form.format(f"g{TYPES.index(a)}")}));\n')
        for owner in ('vector', 'rotation'):
            for sub in 'xyzs':
                yield (f'incdec-{name}-subscript', form.format(f'{owner}.{sub}'), f'{owner} g{owner[0]} = {SAMPLE[owner]};\n',
                       f'        {owner} a = {SAMPLE[owner]};\n        {form.format("a." + sub)};\n'
                       f'        llOwnerSay((string)({form.format("a." + sub)}));\n'
                       f'        {form.format(f"g{owner[0]}." + sub)};\n'
                       f'        llOwnerSay((string)({form.format(f"g{owner[0]}." + sub)}));\n')
    for a in TYPES:
        for b in TYPES:
            yield ('cast', f'({b}) {a}', '',
                   f'        {a} a = {SAMPLE[a]};\n        {b} b = ({b})a;\n        llOwnerSay((string)b);\n')
            yield ('cast-literal', f'({b}) {a} literal', '',
                   f'        {b} b = ({b}){SAMPLE[a]};\n        llOwnerSay((string)b);\n')
            yield ('declare', f'{a} = {b}', '',
                   f'        {b} b = {SAMPLE[b]};\n        {a} a = b;\n        llOwnerSay((string)a);\n')
            yield ('declare-global', f'{a} = {b} literal', f'{a} g{TYPES.index(a)}{TYPES.index(b)} = {SAMPLE[b]};\n',
                   f'        llOwnerSay((string)g{TYPES.index(a)}{TYPES.index(b)});\n')


all_cases = list(cases())
paths = []
for i, (group, label, g, body) in enumerate(all_cases):
    p = work / f'c{i:05d}.lsl'
    p.write_text(script(g, body))
    paths.append(str(p))

ok = {}
result = subprocess.run([oracle] + paths, capture_output=True, text=True, check=True).stdout
for m in re.finditer(r'^## (\S+): (OK|FAIL)$', result, re.M):
    ok[m.group(1)] = m.group(2) == 'OK'

groups = {}
for i, case in enumerate(all_cases):
    groups.setdefault(case[0], ([], []))[0 if ok[paths[i]] else 1].append(case)

counts = []
for group, (good, bad) in groups.items():
    for kind, items in (('ok', good), ('bad', bad)):
        if not items:
            continue
        # one script per group and verdict, each combination in its own function so
        # locals stay small and the diagnostics of a rejected one can be traced to it
        if kind == 'ok':
            gl = ''.join(dict.fromkeys(c[2] for c in items))
            funcs = []
            calls = []
            for n, (_, label, _, body) in enumerate(items):
                funcs.append(f'// {label}\nf{n}()\n{{\n{body}}}\n')
                calls.append(f'        f{n}();\n')
            text = f'// Generated: {group}, every combination the compiler accepts.\n' + gl + '\n'.join(funcs) + \
                '\ndefault\n{\n    state_entry()\n    {\n' + ''.join(calls) + '    }\n}\n'
            (outdir / f'{group}.lsl').write_text(text)
        else:
            gl = ''.join(dict.fromkeys(c[2] for c in items))
            funcs = [f'// {label}\nf{n}()\n{{\n{body}}}\n' for n, (_, label, _, body) in enumerate(items)]
            text = f'// Generated: {group}, every combination the compiler rejects.\n' + gl + '\n'.join(funcs) + \
                '\ndefault\n{\n    state_entry()\n    {\n    }\n}\n'
            (outdir / f'{group}-invalid.lsl').write_text(text)
    counts.append(f'{group}: {len(good)} ok, {len(bad)} rejected')
print('\n'.join(counts))
