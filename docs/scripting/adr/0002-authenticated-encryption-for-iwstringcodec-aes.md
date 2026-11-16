# 0002. `iwStringCodec` AES becomes authenticated encryption; old ciphertext stays readable

- Status: Implemented 2026-11-16 (commits 37f36456, 04fffee4, 5865a9f2 and the documentation commit after them; accepted the same day with the owner's answers below). **Amended 2026-11-16 by the owner: the version marker is the suffix `:HAL2`, not the prefix `HAL2:`** (see "Amendment 1" below, which supersedes every mention of the prefix in the text above it). The fresh-context security review of test plan item 7 was done the same day; its findings and what was done about them are under "Review of the implementation"
- Date: 2026-11-16
- Issue: HalcyonGrid/halcyon#105 ("Insecure AES in iwStringCodec")
- Relies on: root 0018 (breaking changes are allowed in this release, announced and documented)

## Context

`iwStringCodec(string str, string codec, integer operation, list extraParams)` is an InWorldz extension (table index 488 in `InWorldz/Halcyon.Phlox/Types/Defaults.cs`, `Shim_iwStringCodec` in `Glue/SyscallShim.cs`, the body in `InWorldz/InWorldz.Phlox.Engine/LSLSystemAPI.cs`). Second Life has no such function, so there is no Second Life behaviour to match and no Second Life check is needed for anything in this record. `operation` is 0 to decode (decrypt), 1 to encode (encrypt), 2 to validate. Two of its codecs concern encryption:

- **`"aes"`** reads `extraParams` as key/value pairs: `"key"` (required), `"vector"` (required, 32 hexadecimal characters after dashes are removed, so a UUID is accepted), `"key codec"` (default `base16`), `"output codec"` (default `base4096`), and the general `"input codec"`, which decodes `str` to bytes first. Encrypting gives `codec(AES-CBC-PKCS7(key, vector, UTF-16LE(str)))`; decrypting reverses it and returns the bytes read as UTF-16LE. An empty `str` is returned unchanged by both.
- **`"aes-key"`** turns a password into a key: PBKDF2-HMAC-SHA1 over the password, with the UTF-8 `"salt"`, `"rounds"` iterations (default 8, at most 1024), 32 bytes out, returned in `"output codec"` (default `base16`). The script then sleeps `max(100, rounds)` ms.

The only text for script authors is the function's description in the 2018 branch `phlox/hal_prefixes` (`grammar/funcs.xml`): "Returns a null string if the operation failed." Nothing in `docs/`, `tests/` or the Phlox corpus mentions it. I checked the behaviour below by copying `CodecUtil` verbatim into a throw-away program (not kept) and by reading the code; "measured" means that program, on this branch, on .NET 11.

### What is wrong

1. **The IV is the caller's constant.** `AesEncrypt` uses `DecodeBase16(vector)` as the CBC IV. Nothing random enters: the same key, vector and text always give the same ciphertext (measured), and the IV is not in the output, so scripts hard-code it next to the key. Equal plaintexts are visible as equal ciphertexts, and two plaintexts that share their first 8 characters (16 bytes of UTF-16) share their first ciphertext block (measured).
2. **No authentication.** CBC without a MAC is malleable: flipping a bit in ciphertext block *i* flips the same bit of plaintext block *i*+1 and garbles block *i*, and the decryptor reports nothing (measured: the third block's first character changed from `C` to `B`). Blocks can be cut, reordered and spliced from other ciphertexts made with the same key and vector.
3. **A padding oracle, where padding is checked.** A wrong padding makes `AesDecrypt` return `""`; a correct one returns text. A script that decrypts input it receives (chat, `llHTTPRequest` responses, HTTP-in) and behaves differently on `""` lets anyone who can send it messages decrypt any captured ciphertext and forge new ones without the key, in about 128 tries per byte. On this branch padding is only checked for one-block ciphertexts (item 5); on the released .NET Framework builds it was checked for every length (inferred, item 5).
4. **Key derivation is weak and fragile.** `aes-key` is PBKDF2-HMAC-SHA1 at 8 iterations by default and 1024 at most, which is a few microseconds per guess offline (1024 iterations measured at 1 ms). With no `"salt"` it throws `ArgumentNullException` and the script is stopped (measured). The `"key"` must decode to 16, 24 or 32 bytes (AES-128/192/256); any other length, or a key or vector that is not hexadecimal, throws `ArgumentException` or `FormatException` on encrypt, which stops the script ("encountered a problem and was stopped", `ExecutionScheduler.TerminateScriptWithError`). On decrypt a bad key length is caught and gives `""`, but a non-hexadecimal vector still stops the script; in `aes-key` so does a non-number in `"rounds"` (`Convert.ToInt32`, read from the code). Decrypting text that is not `base4096` with the default codec also stops it (measured).
5. **Decryption truncates on this branch.** `AesDecrypt` makes one `CryptoStream.Read` call and keeps what it returns. Since .NET 6 `Read` may return less than asked for (Microsoft lists this as a .NET 6 breaking change), and it does: the last block is held back. Measured over plaintexts of 1 to 2,000 characters, 1,743 fail to round-trip: every length above 8 that is not a multiple of 8 loses its last `length mod 8` characters (`"ABCDEFGHI"` decrypts to `"ABCDEFGH"`), and because the final block is never processed, padding is never checked (0 of 256 padding tamperings and 0 of 200 wrong-key decryptions gave `""` for multi-block messages; 499 of 500 wrong keys gave `""` for one-block messages). Encryption is unaffected: its output is byte for byte `Aes.EncryptCbc(..., PaddingMode.PKCS7)` (measured). The .NET Framework 4.7.1 builds (before root ADR 0008) filled the buffer, so released Halcyon and InWorldz decrypted correctly (inferred from Microsoft's description of the change; not run here). This regression arrived with the move to .NET 11 and has not been in a release; commit `ba89f684` changed `AesManaged` to `Aes.Create()` and `new Rfc2898DeriveBytes` to the static `Pbkdf2`, which did not change any output.

### Threat model for a script author

What encryption in LSL can protect is a secret a script holds (a key in its source or derived at run time) against people who see or handle the ciphertext but not the script:

- **Who can see ciphertext.** Anyone with an object listening on the channel, for `llSay`/`llRegionSay`/`llRegionSayTo` (chat channels are public within range or the region); whoever runs or intercepts the other end of `llHTTPRequest`, HTTP-in and `llEmail`; anyone who can read where it is stored: object name, description and hover text (visible to everyone), notecards (anyone the permissions allow), and the grid operator, who can read everything, script state, source and key included.
- **Who can tamper or inject.** Anyone can speak on a channel or call a known HTTP-in URL. The owner of a copy of a product can edit its notecards and description. The classic case is a product that stores a balance, licence or setting encrypted in its own description or notecard: with CBC and a known layout, the customer flips bits of the previous block and changes the value, garbling 16 bytes they do not care about. Cross-prim and cross-region messages and anything stored are therefore the cases that need authentication; `llMessageLinked` within one object is not reachable by other people's scripts.
- **Out of scope.** The grid operator, anyone holding the script's source (full-permission scripts) and anyone who can guess the password behind an `aes-key` key. Replay is not stopped by authentication: a valid ciphertext sent again is still valid. Authors who need freshness put a counter or `llGetUnixTime()` in the plaintext, and can bind a ciphertext to a purpose with the new `"context"` parameter (below).

### Constraints

- Only primitives in the .NET base library (`System.Security.Cryptography`): no new package, in line with root 0010 and the rule against dead libraries. `AesGcm`, `ChaCha20Poly1305`, `HKDF`, `Rfc2898DeriveBytes.Pbkdf2` and `RandomNumberGenerator` are all there.
- LSL strings are UTF-16 in Phlox and travel as UTF-8; Second Life's LSL cannot hold a NUL in a string, so scripts and tools avoid it, and a lone surrogate does not survive UTF-8. The output must use characters that survive both. `base4096` uses U+1C30 to U+EFFF and `=` (measured over 2,000 random inputs: no NUL, no surrogate); `base64` and `base16` are ASCII.
- Rule 6 of `AGENTS.md`: LSL behaviour changes only on purpose, with a test. Old ciphertext is stored data in objects, notecards and outside databases (root 0018 allows breaking it, and the owner has said stored-data changes are acceptable on this branch, but the record must say what breaks).
- `iwStringCodec` runs synchronously on the region's script scheduler thread. Anything slow in it (a strong password hash) stalls every script in the region, not just the caller; `ScriptSleep` afterwards only rate-limits the caller.

### Options considered

| Option | For | Against |
| --- | --- | --- |
| **A. AES-256-GCM, random 12-byte nonce, the script's key used directly** | Simplest; every language has it (PHP `openssl_encrypt('aes-256-gcm')`, Python `cryptography`, Node `crypto`) | A random 96-bit nonce is safe for about 2^32 messages per key (NIST SP 800-38D, section 8.3); a repeated nonce exposes the XOR of the two plaintexts and lets an attacker forge messages. LSL keys are long-lived, built into products sold many times, and the author cannot count messages. The same raw key would also be used with the old CBC path during the transition, two modes under one key that nobody has analysed together |
| **B. AES-256-GCM with a 24-byte random value through HKDF-SHA256 to a per-message key and nonce** (recommended) | No practical message limit (192 random bits); every message has its own key, separate from anything the legacy CBC path does with the same key bytes; `AesGcm` is supported on Linux and Windows, the platforms Halcyon is built for; about 9 µs per 200-byte message including HKDF (measured) | 12 bytes more than A (40 bytes of overhead in all); an outside implementer needs HKDF as well (PHP `hash_hkdf`, Python `cryptography`, Node `crypto.hkdfSync`, .NET `HKDF`) |
| **C. ChaCha20-Poly1305** | Constant-time without AES hardware | .NET has only the 12-byte nonce variant (no XChaCha20), so the same limit as A unless wrapped as in B; `ChaCha20Poly1305.IsSupported` depends on the operating system's crypto library (on Windows a recent build is needed, which Windows Server 2019 is not, to my understanding of Microsoft's documentation; true on this Linux machine, measured); x64 servers all have AES instructions, so its advantage does not apply |
| **D. AES-CBC with HMAC-SHA256 (encrypt-then-MAC)** | Closest to the old code | Two keys, more construction to get right and longer output, for nothing GCM does not already give |
| **E. Deprecate: old function decrypt-only, encryption refused** | Least new code | Every encrypting script breaks with no replacement |
| **F. Keep CBC for existing calls, new mode by opt-in** | Nothing breaks | Every existing script stays insecure without knowing it; the defect stays the default |

For password-derived keys there is no option in the base library better than PBKDF2 (Argon2 is not in it). PBKDF2-HMAC-SHA256 at the 600,000 iterations OWASP recommends took 95 ms here; on the scheduler thread that is unacceptable, so a stronger `aes-key` is only possible as a long-running syscall (the pattern `Shim_llRezObject` uses: the script is set to `Status.Syscall` and the work runs on the async pool).

## Decision

1. **New ciphertext format, version 2.** Encryption with `"aes"` produces:

   `"HAL2:" + codec(N ‖ C ‖ T)`

   - `K` = the `"key"` decoded with `"key codec"`; it must be 16, 24 or 32 bytes, as today.
   - `N` = 24 bytes from `RandomNumberGenerator`.
   - `OKM` = HKDF-SHA256(IKM = `K`, salt = `N`, info = ASCII `"Halcyon iwStringCodec aes v2"`, length 44); the message key is `OKM[0..32)`, the GCM nonce `OKM[32..44)`.
   - `P` = UTF-8 of `str` (lone surrogates become U+FFFD, as in the JSON functions, ADR scripting/0001), or the bytes `"input codec"` decodes `str` to.
   - `C`, `T` = AES-256-GCM of `P` under the message key and nonce, with associated data the UTF-8 of the new optional `"context"` parameter (empty when absent), and a 16-byte tag `T`.
   - `codec` is `"output codec"`, default `base4096` as today.

   The prefix tells new from old without guessing: `:` is in none of the old codecs' alphabets (`base16`, `uuid`, `base64`, `base64-safe`, `base4096`), so no old ciphertext can begin with `HAL2:`; a version byte inside the binary could not do this, since old ciphertext is random bytes. `HAL` followed by a digit and `:` is reserved for later versions. A script author's view of the format, with a worked example, goes into a new `docs/lsl-string-codec.md` so a web service can implement it.

2. **Existing calls produce version 2.** A script that encrypts with a `"vector"` keeps working and gets version 2 output; the vector is still validated but not used for encryption. No call produces CBC any more.

3. **Decryption reads both.** Input that starts with `HAL2:` is decrypted as version 2. Input without the prefix is decrypted as the old format only if the call gives a `"vector"`, with `Aes.DecryptCbc` (whole buffer, padding checked, UTF-16LE out), which fixes the truncation of item 5 and reads everything the released builds wrote. Without a vector, unprefixed input fails. So a script that drops `"vector"` from its parameters turns the old path, and its padding oracle, off for itself; that is the migration step for authors (decrypt old data once, encrypt it again, then remove the vector).

4. **The old decryption is kept for this major release** and removed only by a later record. When it succeeds, the region logs the script's asset and item ID at most once an hour per script (never the key, vector, plaintext or ciphertext), so an operator can find the scripts that still depend on it.

5. **Failure is `""`, and the script keeps running.**
   - Data that fails (tampered, truncated, wrong key, wrong `"context"`, wrong codec, characters outside the codec, an unknown version, text that is not a ciphertext) returns `""` with no message: the input is often an attacker's, and a message on the debug channel would be both noise and a signal.
   - Mistakes in the call (no key, a key of the wrong length or not in its key codec, an unknown codec name, a malformed vector, a non-number in `"rounds"`, no salt) give an `LSLError` on the debug channel and `""`. None of them stops the script any more.
   - `""` is never a successful result of decrypting a non-empty ciphertext, because an empty plaintext encrypts to `""` (as today: empty in, empty out). A script tests `if (plain == "")`.

6. **`aes-key` keeps its output.** Keys derived at run time must come out the same, or old data could not be decrypted, so PBKDF2-HMAC-SHA1 with the given salt and rounds stays as it is. Its failures follow point 5 (a missing salt is an error message, not a stopped script). A stronger derivation (`"kdf", "pbkdf2-sha256"` with 600,000 iterations by default, as a long-running syscall) is a separate step that the owner decides on (question 6); without it, `docs/lsl-string-codec.md` says that a key from `aes-key` is only as strong as its password and recommends a random 32-byte key.

7. **No new function.** The change is inside `iwStringCodec`, so `halStringCodec`, the compiler alias of brief 23 point 5 (same table index), behaves the same way with no further work. No Second Life parity question arises.

### Compatibility statement for `docs/compatibility.md` (to be added with the implementation)

> - **`iwStringCodec` (`halStringCodec`) `"aes"` encrypts with AES-256-GCM** (HalcyonGrid/halcyon#105, ADR scripting/0002). Output now starts with `HAL2:` and is different every time; the `"vector"` is no longer used to encrypt, and text is encrypted as UTF-8, not UTF-16. The length changes: 40 bytes of nonce and tag are added and the padding goes, so short messages get longer and long ASCII text shorter (before encoding, 5 characters go from 16 to 45 bytes, 100 characters from 208 to 140). Ciphertext made by earlier versions still decrypts when the script passes its `"vector"`, for this major release. What breaks: scripts that compare ciphertexts or use them as keys or hashes (use a `sha256` hash with a nonce instead); web services and other software that decrypt the old AES-CBC output (they must implement version 2, described in `docs/lsl-string-codec.md`); regions on older builds, which cannot read version 2 (and, with the default `base4096` codec, stop the script that tries), so a grid upgrades all its regions before relying on it; fields sized for the old length. Errors in the parameters no longer stop the script; they report on the debug channel and return `""`. `"aes-key"` derives the same keys as before.

## Consequences

- Stored and transmitted ciphertext made by new builds is confidential against everyone the threat model names and cannot be changed without detection; a customer can no longer edit an encrypted value in their copy of a product. They can still put back an older ciphertext they saw before (a rollback, which is a replay); only a counter in the plaintext, checked by the script, stops that.
- Scripts that keep passing `"vector"` keep the old decryption, and with it the padding oracle for unprefixed input that someone else supplies. The oracle disappears for a script when its author removes the vector, and for everyone when the old path is removed.
- Outbound interoperability with outside AES-CBC decryptors breaks; inbound still works (an outside CBC encryptor's output decrypts when the script gives the vector). If the owner wants a transition, question 1 offers a per-call opt-in instead of a region setting.
- During a rolling upgrade, objects that carry version 2 ciphertext into a region on an older build cannot decrypt it there.
- A plaintext with an unpaired surrogate (a string cut in the middle of a non-BMP character) comes back with U+FFFD in its place.

### Test plan

All in `tests/Halcyon.Scripting.Tests`, through the `iwStringCodec` API surface as `LslJsonBehaviourTests` does for JSON, in the order given:

1. **Capture the old format first**, in a commit before any change: a fixture file (`Fixtures/iwstringcodec-aes-v1.txt`) of plaintext, key, key codec, vector (plain and with dashes), output codec, input codec and the ciphertext the current code produces. Cover ASCII lengths 1 to 40 (7, 8, 9, 15, 16 and 17 in particular) and 2,000; non-BMP text; a lone surrogate; each output codec; 16-, 24- and 32-byte keys; and `aes-key` results for several passwords, salts, round counts and codecs. Each line is checked when it is written against an independent `Aes.EncryptCbc` and `Rfc2898DeriveBytes.Pbkdf2`. The expected decryption of each line is its original plaintext, not what this branch's decryption returns, which truncates (item 5): the test against the current code is red for those lines, which records the bug.
2. **Version 2 known answers.** The encryption takes `N` from a single internal method so a test can give it fixed bytes (an internal overload, not an interface). The expected strings are computed by an independent implementation (a short Python script using `cryptography`; its version recorded with the fixture), not by the code under test. The worked example in `docs/lsl-string-codec.md` is one of these lines.
3. **Round trips**: lengths 1 to 2,000, non-BMP text, each output codec, each key length, with and without `"context"`, with `"input codec"`; two encryptions of the same text differ.
4. **Tampering, each returning `""`, with no debug-channel message and the script still running**: every bit of a short message's `N`, `C` and `T` flipped in turn; the body truncated by every length and extended; the prefix changed (`HAL3:`, `hal2:`) or removed (without a vector: `""`; with a vector: the old path, `""` or unrelated text, which the test records); the wrong key; the wrong `"context"`; the wrong output codec; an empty body; characters outside the codec.
5. **Old data**: every fixture line of step 1 decrypts to its plaintext at every length, and a wrong padding gives `""`.
6. **Errors**: each mistake of point 5 gives an `LSLError` and `""`, and the script is not stopped (several of them stop it today, so those tests are red before the change).
7. **Review**: a fresh-context security review of the diff before it is merged, as the triage row asks.

## Owner's answers (2026-11-16)

The owner accepted the recommendation and answered the questions below as follows. Where an answer was short, the reading taken is
stated, and the implementation follows it until the owner corrects it.

1. **Play it safe.** Existing encrypt calls change to version 2, and the per-call opt-in `"mode", "cbc"` is added (documented as
   insecure, off by default, no region setting) so that outside software that still decrypts CBC output has a way through. The owner
   knows of no such software.
2. The old decryption stays for this major release (as recommended).
3. UTF-8 plaintext.
4. `HAL2:` is the prefix.
5. The optional `"context"` parameter is added.
6. A stronger `aes-key`: later, a separate change; not in this one.
7. The notice when the old decryption is used goes **only to the owner of the script** (rate-limited, in the form of the other
   script warnings that reach an owner), not to the region log. Reading taken: "only to owners" means the object's owner; the
   region log stays quiet.
8. No dedicated functions.
9. Yes: the upgrade notes say to upgrade all regions before scripts rely on version 2.

## Questions for the owner (as asked)

1. Do you accept that existing encrypt calls change to version 2 (point 2)? Do you know of web services or other software that decrypt `iwStringCodec` output and would need the old CBC output for a while? If so, I would add a per-call opt-in (`"mode", "cbc"`, documented as insecure) rather than a region setting.
2. How long does the old decryption stay: this major release (recommended), or for good?
3. UTF-8 for the plaintext (recommended: half the size for ASCII; lone surrogates become U+FFFD), or UTF-16 (exact, twice the size)?
4. Is `HAL2:` an acceptable prefix?
5. Add the optional `"context"` parameter (associated data)? Recommended.
6. A stronger `aes-key` (`"kdf", "pbkdf2-sha256"`, 600,000 iterations, off the scheduler thread): in this change, later, or not at all?
7. Do you want the hourly log line when the old decryption is used (point 4)?
8. Is a dedicated pair of functions (`halEncrypt`/`halDecrypt`) wanted in place of parameters on `halStringCodec`? Recommended no: one place, and the alias needs nothing.
9. Mixed-version grids: is it enough that the upgrade notes tell grids to upgrade all regions before scripts rely on version 2?

## Implementation notes (2026-11-16)

The design above was implemented as written. Where the record was silent the code chose as follows; each is a detail of the same design, and the owner can overrule any of them.

- **Where.** `InWorldz/InWorldz.Phlox.Engine/IwAesV2.cs` (the version 2 construction, with the one internal overload that takes `N`), `IwAesCbc.cs` (the old format), `LSLSystemAPI.IwStringCodecAes` and the `CodecUtil` helpers in `LSLSystemAPI.cs`. No Phlox table or glue changed (the function is the same, so `halStringCodec` of brief 23 needs nothing). The tests are `IwStringCodecAesV1Tests`, `IwStringCodecAesV2Tests` and `IwStringCodecAesLegacyTests` in `tests/Halcyon.Scripting.Tests`, with fixtures `iwstringcodec-aes-v1.txt` (recorded from the unmodified code first, commit 37f36456) and `iwstringcodec-aes-v2.txt` (computed by `make-iwstringcodec-aes-v2.py` with Python `cryptography` 46.0.5).
- **One spelling.** A version 2 body is accepted only in the exact text the codec writes for its bytes, letter for letter (so `base16` and `uuid` in lower case only, as the codec writes them; an earlier version of this change accepted either case, which gave one ciphertext two valid texts, fixed after the review). The old decoders drop a trailing odd digit, skip whitespace, ignore dashes and read base4096 loosely, so without this an authenticated message could be extended or reshaped in its encoding. The old-format path keeps the old decoders' leniency.
- **Reserved prefixes.** (Superseded by Amendment 1: the same rule now applies to a suffix.) Text that starts with `HAL`, digits and a colon, other than `HAL2:`, gives `""` and never reaches the old path, even when the call passes a vector (no old ciphertext has a colon). `hal2:`, `Hal2:` and the like are not prefixes: they are unprefixed text, read as the old format if there is a vector and failing there.
- **`"vector"` is optional** for version 2, both ways; given, it must be 32 hexadecimal characters after the dashes. `"input codec"` is ignored when decrypting a `HAL2:` text (it applies to old-format ciphertext, as before).
- **Empty plaintext.** An `"input codec"` that reads `str` to zero bytes encrypts to `""`, so `""` is still never a successful result.
- **A key** is decoded as before (the old decoders' leniency kept, so existing keys work) and must then be 16, 24 or 32 bytes.
- **`"mode"`** accepts only `"cbc"` (any case); any other value is a call mistake. `"mode", "cbc"` needs a `"vector"`. It changes encryption only; decryption of unprefixed text with a vector is the same with or without it.
- **`aes-key`**: a password with an unpaired surrogate is a call mistake (it stopped the script before; `Pbkdf2` refuses to encode it) rather than being written with U+FFFD.
- **The notice** goes through `ScriptShoutError`, the way the other script warnings reach an owner (the debug channel, sent to the object's owner only), at most once an hour per script (per `LSLSystemAPI` instance, so a script reset starts the hour over). It names the script and what to do and shows no key, vector, text or ciphertext.

- **A call with a `"vector"` does not get the integrity guarantee for text that lacks the marker.** An edited ciphertext decrypts to `""` unless the call passes a `"vector"`: then text without the `HAL2:` marker (a marker that was removed or changed, other than a reserved `HAL<digits>:` one) is read as the old, unauthenticated format, and for a length of a whole number of 16-byte blocks about 1 in 256 such texts has valid-looking padding and is returned as random text instead of `""` (measured by the reviewer: 92 of 20,000). A text that keeps its `HAL2:` marker always gives `""` when changed, with or without a vector. This is the "Consequences" point above stated for the people who read `docs/lsl-string-codec.md`, which now says it in its "In short" list.

The test plan was followed in its order. Item 7, the fresh-context review, was done afterwards; see "Review of the implementation".

## Amendment 1 (owner, 2026-11-16): the version marker is a suffix, `:HAL2`

**Decision of the owner.** The marker that tells a version 2 text from an old one moves from the front of the text to the back. This supersedes the prefix `HAL2:` of Decision point 1 and the owner's answer 4 above, and everything else in this record that says "prefix" or `HAL2:` (the Decision, the compatibility statement, the test plan wording, the implementation notes) is to be read with the suffix.

**Why.** The `base4096` alphabet (U+1C30 to U+EFFF) contains combining marks, which attach to the character before them. With the marker in front, a body that starts with a mark attaches that mark to the `:` of `HAL2:`, and a culture-sensitive comparison no longer sees the marker: on this branch's runtime (.NET 11 with ICU), `("HAL2:" + "\u1DC0" + "abc").StartsWith("HAL2:")` is `false` with the default culture-sensitive comparison and `true` with `StringComparison.Ordinal` (the same for U+0301; measured). Halcyon's own check was already ordinal and never failed on this, but outside implementers, and any later code that forgets the argument, would have a text that fails for the bodies that begin with such a mark, depending on the random bytes. Marks only attach backwards, so a trailing marker cannot be disturbed: nothing follows it.

**What changed.**

- The version 2 text is `codec(N || C || T) + ":HAL2"`: the body in the chosen output codec, then the literal ASCII `:HAL2`. The bytes, the construction, the known answers in `iwstringcodec-aes-v2.txt` and the strict-spelling rule for the body do not change; only where the marker sits.
- "Is this version 2 text" is an ordinal `EndsWith(":HAL2")`. The body is what comes before it.
- The reserved range is the suffix `:HAL` followed by ASCII digits, other than `:HAL2` (`:HAL3`, `:HAL1`, `:HAL02`, `:HAL22`...). It returns `""` and never reaches the old path, with a `"vector"` too. A text that begins with `HAL2:` is no marker; it is unmarked text (read as the old format only with a `"vector"`, where it fails).
- The decryption of unmarked text with a `"vector"` is as before: the old format.
- `docs/lsl-string-codec.md` (the format, the worked example and the Python for outside implementers), `docs/compatibility.md`, the fixture header and the script docstring say the suffix. The compatibility statement above reads: "Output now **ends with** `:HAL2`...".
- The notice to the owner says the result "ends in :HAL2".

**Check that no old output can end in `:HAL2` by accident.** The old encoders write only these characters: `base16` 0-9 a-f; `uuid` 0-9 a-f and `-`; `base64` A-Z a-z 0-9 `+` `/` `=`; `base64-safe` A-Z a-z 0-9 `-` `_` `=`; `base4096` U+1C30 to U+EFFF and `=` (the encoder builds each character from three UTF-8 bytes `E?`, `8?` to `B?`, `B?`, so none is ASCII). The colon (U+003A) is in none of them, so no old output contains one, let alone ends in `:HAL2`. Found, not only argued: `IwStringCodecAesLegacyTests.NoOldFormatOutputContainsAColonSoNoneEndsInTheVersionMarker` checks every recorded old ciphertext (the 101 fixture lines of `iwstringcodec-aes-v1.txt`) and every encoder over buffers of every length to 70, all 256 repeated single-byte values and 300 random buffers, and the old format's own writer (`"mode", "cbc"`) in every codec: none has a colon. The one way a colon can appear next to old ciphertext is a script that appends text itself (for example `ciphertext + ":HAL2"`), which is not output of this function. The prefix form existed only on the unmerged branch, so no data was written with it and nothing needs migrating from it.

## Review of the implementation (fresh-context Sonnet, 2026-11-16) and its follow-up

The review (test plan item 7; written up in the handoff status log) approved the construction and the data-failure rules and made six findings, all small. What was done:

1. `aes-key` with an `"input codec"` parameter threw the codec's decoder into the script. Fixed: `aes-key` takes a password, so no input codec applies to it; the parameter is ignored (as it was for a password that happened to be valid in the codec) and a codec that does not exist is still a mistake in the call. Test: `AnInputCodecMeansNothingToAesKeyAndNeverStopsTheScript`.
2. A test failed one run in about 220 (the old path accepts valid-looking padding for about 1 in 256 whole-block texts). Fixed by using a length that is never whole blocks, with the comment corrected.
3. "One spelling" accepted `base16` and `uuid` in either case. Fixed: the writer writes lower case and the reader accepts only that (code comment, `docs/lsl-string-codec.md` and the implementation note corrected). Test: `TheTextOfACiphertextHasOneSpelling`.
4. Culture-sensitive `ToLower()` and `EndsWith` in the new code (a `tr-TR` region lowercased `"UUID"` to a name with a dotless i). Fixed: `ToLowerInvariant()` for every codec and parameter name in `iwStringCodec` and `CodecUtil` (the older calls too, since the same path uses them), and an ordinal `EndsWith` in `DecodeBase4k`. Tests: `ACulturalSettingOfTheRegionDoesNotChangeWhatNamesMean`, `Base4096PaddingIsReadAsTheCharacterEqualsSignAndNothingCultureDependent`.
5. Coverage: base4096 had no known answer that the code under test did not write. The Python script now writes its own implementation of the base4096 definition into the fixture (an independent implementation of the codec as `EncodeBase4k` defines it; there is no independent source for the codec, and the script says so). The bit-flip, truncation and extension tests run in base64, base64-safe, base16, uuid and base4096.
6. The "In short" list of `docs/lsl-string-codec.md` promised `""` for any edited ciphertext. It now says: unless the call passes a `"vector"`, and what happens then (see the last implementation note).

Not changed, and left to the owner: finding 7 of the review (keys are decoded with the old decoders' leniency, so a key with a stray trailing hex digit is silently shorter; a stricter key check would break old scripts with sloppy keys).

## Evidence

- `InWorldz/InWorldz.Phlox.Engine/LSLSystemAPI.cs`: `CodecUtil.AesEncrypt` and `AesDecrypt` (lines 16336 to 16409 at the time of writing), the `"aes-key"` and `"aes"` cases of `iwStringCodec` (16691 to 16830), `LSLError` (14502: `ScriptShoutError`); `ExecutionScheduler.cs` 1360 to 1367 and `TerminateScriptWithError` (an exception from a function stops the script).
- History: the code is unchanged in effect since the SVN import (`65b5afe4`); `adb5d737` made codec names case-insensitive; `ba89f684` (2026-11-15) replaced `AesManaged` and the `Rfc2898DeriveBytes` constructor. The `hal_prefixes` branch (`42b57508`, 2018) and `HalcyonGrid/iw_to_hal_scripting` have the same AES code under the `hal` name.
- The throw-away probe (verbatim `CodecUtil`, .NET 11.0.100, not kept), whose results are quoted above as "measured". One old-format known answer from it: key `000102…1e1f` (32 bytes, base16), vector `a0a1…aeaf`, plaintext `Hello, world! Same plaintext.`, output codec `base64` gives `BJuUER8Waytjj04+kqEvfgcPiH1HyARmpcKsR/0rKavF5AeyiRsa6qd5aLBmsgCcViH/Jv9YmCLfZqTgNel/mQ==`; `aes-key` of `password` with salt `saltsalt` and 8 rounds gives `465a78ac43f54af013fbb9a7f6bd150a402367233e65d4df971ffbf93a4bd125`.
- Microsoft, ".NET 6 breaking change: partial and zero-byte reads in DeflateStream, GZipStream and CryptoStream" (the cause of item 5; the claim about .NET Framework rests on it).
- NIST SP 800-38D (GCM), section 8.3, for the limit on random 96-bit nonces; RFC 5869 (HKDF); OWASP Password Storage Cheat Sheet for 600,000 PBKDF2-HMAC-SHA256 iterations.
- `docs/issue-triage.md`, row 105; handoff brief 23 point 5 (the `hal*` aliases).
