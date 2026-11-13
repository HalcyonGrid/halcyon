#!/usr/bin/env python3
"""Regenerate Phlox's ANTLR 4 lexer and parser from grammar/Lsl.g4 with the pinned, verified tool (ADR phlox/0007)."""
import argparse
import hashlib
from pathlib import Path
import subprocess
import tempfile
import urllib.request

GRAMMAR = Path(__file__).resolve().parent
ROOT = GRAMMAR.parents[2]  # repository root
# The tool release that matches the Antlr4.Runtime.Standard package; move both together.
URL = 'https://repo1.maven.org/maven2/org/antlr/antlr4/4.13.1/antlr4-4.13.1-complete.jar'
SHA256 = 'bc13a9c57a8dd7d5196888211e5ede657cb64a3ce968608697e4f668251a8487'
TARGET = ROOT / 'InWorldz' / 'Halcyon.Phlox' / 'Compiler' / 'Parsing'
OUTPUTS = ['LslLexer', 'LslParser', 'LslVisitor', 'LslBaseVisitor']


def tool():
    cache = ROOT / 'artifacts' / 'antlr'
    cache.mkdir(parents=True, exist_ok=True)
    jar = cache / 'antlr4-4.13.1-complete.jar'
    if not jar.exists():
        with urllib.request.urlopen(URL, timeout=60) as response:
            data = response.read()
        if hashlib.sha256(data).hexdigest() != SHA256:
            raise RuntimeError('ANTLR download checksum mismatch: ' + URL)
        jar.write_bytes(data)
    if hashlib.sha256(jar.read_bytes()).hexdigest() != SHA256:
        raise RuntimeError('Cached ANTLR checksum mismatch; remove artifacts/antlr and retry')
    return jar


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--check', action='store_true', help='Fail if checked-in generated code is stale')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='phlox-grammar-') as directory:
        subprocess.run(['java', '-jar', str(tool()), '-Dlanguage=CSharp', '-package', 'Halcyon.Phlox.Compiler.Parsing',
                        '-visitor', '-no-listener', '-Xexact-output-dir', '-o', directory, 'Lsl.g4'],
                       cwd=GRAMMAR, check=True)
        stale = []
        for name in OUTPUTS:
            text = (Path(directory) / (name + '.cs')).read_text()
            path = TARGET / (name + '.cs')
            if args.check:
                if not path.exists() or path.read_text() != text:
                    stale.append(str(path.relative_to(ROOT)))
            else:
                path.write_text(text, newline='\n')
        if stale:
            parser.exit(1, 'Generated grammar files are stale; run mise run phlox:grammar:\n' + '\n'.join(stale) + '\n')
        print('Grammar artifacts verified.' if args.check else 'Grammar artifacts regenerated.')


if __name__ == '__main__':
    main()
