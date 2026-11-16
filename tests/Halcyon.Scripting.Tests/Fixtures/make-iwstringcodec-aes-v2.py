#!/usr/bin/env python3
"""Writes iwstringcodec-aes-v2.txt: known answers for the version 2 ciphertext of iwStringCodec "aes"
(ADR scripting/0002), computed with the Python `cryptography` package and nothing from Halcyon.

    python3 -I make-iwstringcodec-aes-v2.py > iwstringcodec-aes-v2.txt

The construction, from the ADR: K is the key (16, 24 or 32 bytes); N is 24 bytes; HKDF-SHA256(IKM=K, salt=N,
info="Halcyon iwStringCodec aes v2", length=44) gives the message key (first 32 bytes) and the GCM nonce
(last 12); the sealed bytes are N || ciphertext || 16-byte tag, AES-256-GCM with the UTF-8 context as
associated data. The text form is "HAL2:" + codec(sealed bytes).
"""
import base64
import importlib.metadata
import sys

from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from cryptography.hazmat.primitives.kdf.hkdf import HKDF

INFO = b"Halcyon iwStringCodec aes v2"


def seal(key: bytes, nonce: bytes, context: str, plaintext: bytes) -> bytes:
    assert len(nonce) == 24 and len(key) in (16, 24, 32)
    okm = HKDF(algorithm=hashes.SHA256(), length=44, salt=nonce, info=INFO).derive(key)
    return nonce + AESGCM(okm[:32]).encrypt(okm[32:], plaintext, context.encode("utf-8"))


def escape(text: str) -> str:
    # the fixture format of IwStringCodecFixtureFile: ASCII 0x20..0x7E except the backslash as is, every other
    # UTF-16 code unit as \uXXXX
    units = text.encode("utf-16-le")
    out = []
    for i in range(0, len(units), 2):
        c = units[i] | (units[i + 1] << 8)
        out.append(chr(c) if 0x20 <= c <= 0x7E and c != 0x5C else "\\u%04x" % c)
    return "".join(out)


def seq(start: int, length: int) -> bytes:
    return bytes((start + i) & 0xFF for i in range(length))


KEY32, KEY24, KEY16 = seq(0x00, 32), seq(0x10, 24), seq(0x20, 16)
NONCE_A, NONCE_B, NONCE_C = seq(0x40, 24), seq(0xC0, 24), bytes(24)

CASES = [
    # id, key, nonce, context, plaintext
    ("worked-example", KEY32, NONCE_A, "", "Hello, world! Same plaintext.".encode()),
    ("one-char", KEY32, NONCE_A, "", b"A"),
    ("block-15", KEY32, NONCE_A, "", b"0123456789abcde"),
    ("block-16", KEY32, NONCE_A, "", b"0123456789abcdef"),
    ("block-17", KEY32, NONCE_A, "", b"0123456789abcdefg"),
    ("key-16-bytes", KEY16, NONCE_B, "", "sixteen byte key".encode()),
    ("key-24-bytes", KEY24, NONCE_B, "", "twenty-four byte key".encode()),
    ("context-purse", KEY32, NONCE_A, "purse", "Hello, world! Same plaintext.".encode()),
    ("context-nonascii", KEY32, NONCE_C, "café ☃ \U0001F600", "balance=100".encode()),
    ("utf8-text", KEY32, NONCE_B, "", "Grüße, café ☃ € 中文 \U0001F600 \U00020000".encode("utf-8")),
    ("binary-all-bytes", KEY32, NONCE_C, "", bytes(range(256))),
    ("long-ascii-100", KEY24, NONCE_A, "", ("The quick brown fox jumps over the lazy dog. 0123456789 " * 2)[:100].encode()),
]

print("# iwStringCodec \"aes\", version 2 ciphertext (ADR scripting/0002): known answers computed by")
print("# make-iwstringcodec-aes-v2.py with the Python `cryptography` package, version %s, Python %s." % (
    importlib.metadata.version("cryptography"), ".".join(map(str, sys.version_info[:3]))))
print("# Regenerate only when the format changes on purpose (that is a new version, HAL3:).")
print("#")
print("# v2  id  key(hex)  nonce(hex)  context  plaintext(UTF-8 hex)  sealed(hex)  base64")
print("#   sealed is nonce || ciphertext || tag; base64 is the text after the HAL2: prefix with the base64 codec.")
print("#   context is written as in IwStringCodecFixtureFile (ASCII, \\uXXXX for everything else).")
for case_id, key, nonce, context, plaintext in CASES:
    sealed = seal(key, nonce, context, plaintext)
    print("\t".join(["v2", case_id, key.hex(), nonce.hex(), escape(context), plaintext.hex(), sealed.hex(),
                     base64.b64encode(sealed).decode()]))
