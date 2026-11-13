#!/usr/bin/env python3
"""Regenerate Phlox's ANTLR 3 and ANTLR 4 C# artifacts with pinned, verified cross-platform tools."""
import argparse
import hashlib
from pathlib import Path
import re
import subprocess
import tempfile
import urllib.request
import zipfile

GRAMMAR = Path(__file__).resolve().parent
LIBRARY = GRAMMAR.parent
ROOT = LIBRARY.parents[1]  # repository root
URL = 'https://www.antlr3.org/download/antlr-3.5.3-complete.jar'
SHA256 = 'e781de9b3e2cc1297dfdaf656da946a1fd22f449bd9e0ce1e12d488976887f83'
# ANTLR 4: the tool release that matches the Antlr4.Runtime.Standard package (ADR phlox/0007).
URL4 = 'https://repo1.maven.org/maven2/org/antlr/antlr4/4.13.1/antlr4-4.13.1-complete.jar'
SHA256_4 = 'bc13a9c57a8dd7d5196888211e5ede657cb64a3ce968608697e4f668251a8487'
OUTPUTS4 = {
    'InWorldz/Halcyon.Phlox/Compiler/Parsing': ['LslLexer', 'LslParser', 'LslVisitor', 'LslBaseVisitor'],
}
OUTPUTS = {
    'InWorldz/Halcyon.Phlox/Compiler': ['LSLLexer', 'LSLParser', 'Def', 'Types', 'Gen', 'Analyze'],
    'InWorldz/Halcyon.Phlox/ByteCompiler': ['AssemblerLexer', 'AssemblerParser'],
    'tools/Halcyon.Phlox.Tools': ['FuncProtoToShimLexer', 'FuncProtoToShimParser'],
}


def download(url, sha256, name):
    cache = ROOT / 'artifacts' / 'antlr'
    cache.mkdir(parents=True, exist_ok=True)
    jar = cache / name
    if not jar.exists():
        with urllib.request.urlopen(url, timeout=60) as response:
            data = response.read()
        if hashlib.sha256(data).hexdigest() != sha256:
            raise RuntimeError('ANTLR download checksum mismatch: ' + url)
        jar.write_bytes(data)
    if hashlib.sha256(jar.read_bytes()).hexdigest() != sha256:
        raise RuntimeError('Cached ANTLR checksum mismatch; remove artifacts/antlr and retry')
    return jar


def generator():
    cache = ROOT / 'artifacts' / 'antlr'
    cache.mkdir(parents=True, exist_ok=True)
    original = cache / 'antlr-3.5.3-complete.jar'
    if not original.exists():
        with urllib.request.urlopen(URL, timeout=60) as response:
            data = response.read()
        if hashlib.sha256(data).hexdigest() != SHA256:
            raise RuntimeError('ANTLR download checksum mismatch')
        original.write_bytes(data)
    if hashlib.sha256(original.read_bytes()).hexdigest() != SHA256:
        raise RuntimeError('Cached ANTLR checksum mismatch; remove artifacts/antlr and retry')
    # The Java release bundles stale CSharp3 templates. Correct their null
    # guards, removed Java-model property, and template-list element type.
    # Patches apply to the generator, never hand-edit generated C#.
    patched = cache / 'antlr-3.5.3-phlox.jar'
    with zipfile.ZipFile(original) as src, zipfile.ZipFile(patched, 'w') as dst:
        for entry in src.infolist():
            data = src.read(entry.filename)
            if entry.filename == 'org/antlr/codegen/templates/CSharp3/CSharp3.stg':
                text = data.decode('utf-8')
                text = text.replace('<if(ruleDescriptor.returnScope.attributes)>this<endif>', '<if(ruleDescriptor.returnScope)><if(ruleDescriptor.returnScope.attributes)>this<endif><endif>')
                old = '<if(ruleDescriptor.returnScope.attributes && ruleDescriptor.hasMultipleReturnValues)>\n\t<ruleDescriptor.grammar.recognizerName>.<ruleDescriptor:returnStructName()>\n<elseif(ruleDescriptor.hasMultipleReturnValues)>\n\t<ruleReturnBaseType()>'
                new = '<if(ruleDescriptor.hasMultipleReturnValues)>\n<if(ruleDescriptor.returnScope)>\n<if(ruleDescriptor.returnScope.attributes)>\n<ruleDescriptor.grammar.recognizerName>.<ruleDescriptor:returnStructName()>\n<else><ruleReturnBaseType()><endif>\n<else><ruleReturnBaseType()><endif>'
                assert old in text, 'Upstream returnType template changed'
                text = text.replace(old, new)
                text = text.replace('returnScope(scope) ::= <<\n<if(scope.attributes', 'returnScope(scope) ::= <<\n<if(scope)>\n<if(scope.attributes')
                text = text.replace('\nruleReturnBaseType() ::= <%', '\nruleReturnBaseType() ::= <%')
                marker = '\n<endif>\n>>\n\nruleReturnBaseType()'
                assert marker in text, 'Upstream returnScope template changed'
                text = text.replace(marker, '\n<endif><endif>\n>>\n\nruleReturnBaseType()')
                text = text.replace('ruleDescriptor.charListLabels,', '')
                text = re.sub(r'<ruleDescriptor.charListLabels:\{it\|.*?\n>', '', text, flags=re.S)
                text = text.replace('List\\<<ASTLabelType>\\> list_', 'List\\<<if(buildTemplate)>StringTemplate<else><ASTLabelType><endif>\\> list_')
                data = text.encode('utf-8')
            dst.writestr(entry, data)
    return patched


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--check', action='store_true', help='Fail if checked-in generated code is stale')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='phlox-grammar-') as directory:
        subprocess.run(['java', '-jar', str(generator()), '-o', directory,
                        'LSL.g', 'Def.g', 'Types.g', 'Gen.g', 'Analyze.g',
                        'Assembler.g', 'FuncProtoToShim.g'], cwd=GRAMMAR, check=True)
        out4 = Path(directory) / 'antlr4'
        subprocess.run(['java', '-jar', str(download(URL4, SHA256_4, 'antlr4-4.13.1-complete.jar')),
                        '-Dlanguage=CSharp', '-package', 'Halcyon.Phlox.Compiler.Parsing', '-visitor', '-no-listener',
                        '-Xexact-output-dir', '-o', str(out4), 'Lsl.g4'], cwd=GRAMMAR, check=True)
        stale = []
        for target, names in OUTPUTS4.items():
            for name in names:
                text = (out4 / (name + '.cs')).read_text()
                path = ROOT / target / (name + '.cs')
                if args.check:
                    if not path.exists() or path.read_text() != text:
                        stale.append(str(path.relative_to(ROOT)))
                else:
                    path.write_text(text, newline='\n')
        for target, names in OUTPUTS.items():
            for name in names:
                text = (Path(directory) / (name + '.cs')).read_text()
                text = re.sub(r'^(// \$ANTLR 3\.5\.3 .*?\.g) .*$', r'\1 (reproducible generation)', text, flags=re.M)
                text = '\n'.join(line.rstrip() for line in text.splitlines()) + '\n'
                path = ROOT / target / (name + '.cs')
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
