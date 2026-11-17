# `iwStringCodec` encryption: what script authors and web services need to know

For people who write LSL, and for people who write software that talks to LSL. `iwStringCodec(string str, string codec, integer operation, list extraParams)` (also called `halStringCodec`: same function) is an extension of Second Life's functions; Second Life has no such function. This page covers the two codecs about encryption, `"aes"` and `"aes-key"`. `operation` is `0` to decode (decrypt), `1` to encode (encrypt) and `2` to validate. The reasoning behind the design is [ADR scripting/0002](scripting/adr/0002-authenticated-encryption-for-iwstringcodec-aes.md); what changed for existing scripts is in [compatibility.md](compatibility.md).

## In short

```lsl
string KEY = "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f"; // 32 random bytes, in hex

string sealed = iwStringCodec("balance=100", "aes", 1, ["key", KEY, "context", "purse"]);
// sealed is text followed by ":HAL2", and different every time

string plain = iwStringCodec(sealed, "aes", 0, ["key", KEY, "context", "purse"]);
if (plain == "") { /* tampered, wrong key or context, or not a ciphertext: do not use it */ }
```

- Encrypting gives **AES-256-GCM**, which hides the text and also **detects any change**: a ciphertext that someone edited, cut, extended or made with another key or `"context"` decrypts to `""` **unless the call passes a `"vector"`**. A call with a `"vector"` still reads the old, unauthenticated format (below), and an edited text whose `:HAL2` marker was removed or changed is read as that format: for a length of a whole number of 16-byte blocks about 1 in 256 such texts has valid-looking padding and comes back as random text, not `""`. A text that keeps its `:HAL2` marker always gives `""` when changed. Scripts that no longer need the old format should drop `"vector"` from their calls.
- The result ends with `:HAL2` (the version marker) and is different every time, because every message gets its own random 24-byte value. You do not choose an IV.
- The text is encrypted as **UTF-8**.
- `""` means failure. A successful decryption of a non-empty ciphertext is never `""`, because an empty text encrypts to `""` (empty in, empty out). Test with `if (plain == "")`.
- Use 32 random bytes as the key and keep them in the script, not text a person could guess. A key that has to come from a password is made with `aes-key` (below), and is only as strong as that password.

## The parameters of `"aes"`

`extraParams` is a list of name and value pairs. Names are not case sensitive.

| Name | Meaning | Default |
| --- | --- | --- |
| `"key"` | The key, in `"key codec"`. Required. It must decode to 16, 24 or 32 bytes; that many bytes of secret is what the message is protected by (the cipher itself is always AES-256, under a key derived for each message). | |
| `"key codec"` | How the key is written: `base16`, `uuid`, `base64`, `base64-safe`, `base4096`. | `base16` |
| `"output codec"` | How the ciphertext is written before `:HAL2` (and the codec of the ciphertext when decrypting). | `base4096` |
| `"context"` | Text that is authenticated but not stored. The decryption fails unless it is given the same text. Use it to bind a ciphertext to its purpose (`"purse"`, an object's key, a field name), so that a ciphertext made for one use cannot be pasted into another. It is not a secret. | none |
| `"input codec"` | When encrypting, `str` is read as bytes in this codec and those bytes are encrypted instead of the text's UTF-8. (When decrypting a `:HAL2` text it has no effect; it applies to old-format ciphertext, below.) | none |
| `"vector"` | Not used to encrypt. If given it must still be 32 hexadecimal characters (dashes are removed, so a UUID is accepted). **When decrypting, giving it switches on the reading of old-format ciphertext** (below). | none |
| `"mode"` | `"cbc"` writes the old, insecure format (below). | none |

A decryption returns text: the decrypted bytes read as UTF-8. If you encrypted other bytes with `"input codec"`, those that are not valid UTF-8 come back as U+FFFD, so for binary data encode it as text first (for example with the `base64` codec) and encrypt that.

The `base4096` output uses characters from U+1C30 to U+EFFF and `=`, which survive being sent as UTF-8 and contain no NUL. Use `base64`, `base64-safe` or `base16` when anything outside Halcyon reads the text.

### Characters that do not survive

A string cut in the middle of a non-BMP character (an unpaired surrogate) cannot be written as UTF-8. It is encrypted as U+FFFD, so it comes back as U+FFFD.

### Sizes

The ciphertext is the 24-byte random value, the text as UTF-8 and a 16-byte tag, then encoded: 40 bytes more than the UTF-8 of the text and no padding. Five ASCII characters become 45 bytes (the old format made 16), 100 become 140 (the old 208). Encoding then multiplies the size: `base16` by 2, `base64` by 4/3, `base4096` by about 2/3 in characters.

## Errors: what is silent and what is not

- **Data that fails returns `""` and says nothing**: a ciphertext that was changed, cut or extended, the wrong key, the wrong `"context"`, the wrong codec, characters that are not in the codec, an unknown version, text that is not a ciphertext, and an `"input codec"` that does not match `str`. The input is often somebody else's, so a message would be noise and a signal.
- **A mistake in the call returns `""` and shows an error on the debug channel to the owner of the object**: no key, a key of the wrong length or not in its key codec, an unknown codec, a vector that is not 32 hexadecimal characters, an unknown `"mode"`, in `"aes-key"` no salt, rounds that are not a number, a password with an unpaired surrogate. **None of them stops the script any more.** (Before, several did.)
- An empty `str` is returned as it is, before anything else is checked.

## What authentication does and does not give you

It protects a secret that a script holds (a key in its source, or derived at run time) against people who see or handle the ciphertext but not the script:

- **Who sees ciphertext**: anyone listening on a chat channel in range, whoever runs the other end of `llHTTPRequest`, HTTP-in and `llEmail`, and anyone who can read where it is stored (an object's name, description or hover text; a notecard); the grid operator sees everything, including script source and keys.
- **Who can change it**: anyone can speak on a channel or call a known HTTP-in URL, and the owner of a copy of a product can edit its notecards and description. With the old CBC format a customer could change an encrypted value they had stored by flipping bits of the block before it. With `:HAL2` any such change makes the decryption fail.
- **Not covered**: the grid operator; anyone who has your script's source (a full-permission script); anyone who can guess the password behind an `aes-key` key. **Replay is not stopped**: a ciphertext that was valid is valid again, so a customer can put back an older value they saw (a rollback). Put a counter or `llGetUnixTime()` in the text and check it in the script when freshness matters.

## The format, version 2

A web service or another program can read and write it with these steps. A worked example follows.

1. Let `K` be the key (16, 24 or 32 bytes) and `P` the plaintext bytes: the text as UTF-8, or the bytes of the `"input codec"`.
2. `N` = 24 random bytes.
3. `OKM` = HKDF-SHA256 (RFC 5869) with input keying material `K`, salt `N`, info the ASCII string `Halcyon iwStringCodec aes v2`, 44 bytes of output. The **message key** is the first 32 bytes of `OKM`; the **GCM nonce** is the last 12.
4. `C || T` = AES-256-GCM of `P` under the message key and nonce, with associated data the UTF-8 of the `"context"` (empty if there is none) and a 16-byte tag `T`.
5. The text is the `"output codec"` encoding of `N || C || T`, followed by the literal ASCII `":HAL2"`. The marker is a **suffix** and is found with an ordinal (code unit by code unit) comparison of the end of the text.

A reader checks the suffix, decodes what comes before it, rejects anything shorter than 40 bytes, takes `N` from the front, derives the same two values, and opens the rest with the tag at the end. Halcyon accepts a codec text only in the exact spelling it writes, letter for letter (`base16` and `uuid` in lower case, as it writes them; upper case is refused); an extra digit, whitespace or dash, or a changed letter case, makes the decryption fail. So one ciphertext has one valid text, and a script that remembers the texts it has seen (as protection against replay) is not fooled by a respelling.

A suffix `:HAL` followed by digits, other than `:HAL2`, is reserved for later versions. A reader that finds one it does not know returns `""` (Halcyon does so before it tries anything else, with a `"vector"` too).

Why the marker is at the back: the `base4096` alphabet contains combining marks, which attach to the character before them. A marker in front of the body could be hidden by a mark that begins the body, for a comparison that goes by characters as people read them (a culture-sensitive `StartsWith`); nothing follows a trailing marker, so nothing can attach to it. Where a library offers both, compare ordinally.

**Worked example.** Key (hex) `000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f`, `N` (hex) `404142434445464748494a4b4c4d4e4f5051525354555657`, text `Hello, world! Same plaintext.`, no context, output codec `base64`:

| Step | Value (hex unless said) |
| --- | --- |
| message key | `15f8efd44a5db6c4cc88bb09b5397627983296b297879e33cd06e602a8b7bdc5` |
| GCM nonce | `df563dea8cb4032954c81f9a` |
| `N \|\| C \|\| T` | `404142434445464748494a4b4c4d4e4f5051525354555657f296d1d6ce03f61cecbb8ccec91f4b4b286cb3d820c62ee9bcbe6450e1fbd770455c6ea16f52365c0fbca91f99` |
| the text | `QEFCQ0RFRkdISUpLTE1OT1BRUlNUVVZX8pbR1s4D9hzsu4zOyR9LSyhss9ggxi7pvL5kUOH713BFXG6hb1I2XA+8qR+Z:HAL2` |

In Python with the `cryptography` package (the other known answers, which Halcyon's tests check, were computed with this construction: `tests/Halcyon.Scripting.Tests/Fixtures/make-iwstringcodec-aes-v2.py`):

```python
import base64
from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from cryptography.hazmat.primitives.kdf.hkdf import HKDF

INFO = b"Halcyon iwStringCodec aes v2"

def derive(key: bytes, nonce: bytes):
    okm = HKDF(algorithm=hashes.SHA256(), length=44, salt=nonce, info=INFO).derive(key)
    return okm[:32], okm[32:]

def encrypt(text: str, key: bytes, nonce: bytes, context: str = "") -> str:   # nonce: os.urandom(24)
    message_key, gcm_nonce = derive(key, nonce)
    sealed = AESGCM(message_key).encrypt(gcm_nonce, text.encode("utf-8"), context.encode("utf-8"))
    return base64.b64encode(nonce + sealed).decode("ascii") + ":HAL2"

def decrypt(text: str, key: bytes, context: str = ""):
    if not text.endswith(":HAL2"):
        return None
    body = text[:-5]
    try:
        raw = base64.b64decode(body, validate=True)
    except ValueError:
        return None
    if base64.b64encode(raw).decode("ascii") != body:   # one spelling only, as Halcyon reads it
        return None
    if len(raw) < 24 + 16:
        return None
    message_key, gcm_nonce = derive(key, raw[:24])
    try:
        return AESGCM(message_key).decrypt(gcm_nonce, raw[24:], context.encode("utf-8")).decode("utf-8")
    except Exception:
        return None
```

PHP has `hash_hkdf` and `openssl_encrypt('aes-256-gcm')`; Node has `crypto.hkdfSync` and `aes-256-gcm`; .NET has `HKDF` and `AesGcm`.

## Old ciphertext, and moving to version 2

Earlier versions wrote **AES-CBC with PKCS7 padding**, with the caller's `"vector"` as the IV, the text as UTF-16LE, and nothing to detect changes. That format is not safe (the same key and vector give the same ciphertext, a bit flipped in a block flips the same bit in the next, and a script that behaves differently on a bad padding can be used as a padding oracle). It stays readable for this major release and then goes, in a later release.

- **Reading.** Text that does not end with `:HAL2` is read as the old format **only if the call passes `"vector"`**, and the whole message is decrypted with the padding checked. (The first build on .NET 11 lost the end of the message in some lengths; that is fixed.) Without a `"vector"`, text that does not end with `:HAL2` gives `""`. So a script that drops `"vector"` from its parameters turns the old reading, and its padding oracle, off for itself.
- **A notice.** When a script reads old-format text, its owner (only the owner, not the region log) is told once an hour per script, on the debug channel: *Script '...' decrypted old-format AES-CBC text with iwStringCodec* and what to do. It never shows the key, vector or text.
- **Writing.** Every encrypting call now writes the `:HAL2` form, including a call that still passes `"vector"` (it is validated and not used).
- **Opt-in to the old output.** `"mode", "cbc"` (with a `"vector"`) writes the old format again, byte for byte. **It is insecure.** It exists so that software outside Halcyon that only reads CBC can keep working until it is changed; nothing else should use it, there is no region setting for it, and it will go with the old reading.

To migrate a script: decrypt each stored value once with `"vector"`, encrypt it again without `"mode"` (you get a text ending in `:HAL2`), store that, and then remove `"vector"` from the script's calls.

```lsl
// one-off conversion of a value stored in the object's description
string old = llGetObjectDesc();
string plain = iwStringCodec(old, "aes", 0, ["key", KEY, "vector", VECTOR]);
if (plain != "") llSetObjectDesc(iwStringCodec(plain, "aes", 1, ["key", KEY]));
```

## `"aes-key"`: a key from a password

`iwStringCodec(password, "aes-key", 1, ["salt", salt, "rounds", 8, "output codec", "base16"])` returns a key: PBKDF2-HMAC-SHA1 over the password (UTF-8) with the salt (UTF-8), `"rounds"` iterations (default 8, from 1 to 1024) and 32 bytes of output, in `"output codec"` (default `base16`). The call then makes the script sleep `max(100, rounds)` ms. **Its output did not change**, so keys made earlier still come out the same.

A salt is required (a missing or empty one is an error message, not a stopped script).

**A key from `aes-key` is only as strong as the password.** At most 1024 rounds of SHA-1 is a few microseconds per guess for someone who has a ciphertext and is trying passwords. Use a long random passphrase, or better skip the password and use 32 random bytes as the key. A stronger derivation is a separate change that has not been made.

## Updating a grid

Regions on older builds cannot read `:HAL2` text (and with the default `base4096` codec, the old build stops the script that tries). **Upgrade every region before scripts rely on version 2**, or a value written on a new region cannot be read when its object crosses to an old one.
