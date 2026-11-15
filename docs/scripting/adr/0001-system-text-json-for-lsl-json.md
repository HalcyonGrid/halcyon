# 0001. System.Text.Json replaces LitJson for the LSL JSON functions, and the odd results go with it

- Status: Accepted (implemented; handoff brief 08)
- Date: 2026-11-14
- Refines: root 0010 (LitJson was the one dependency kept "because the LSL JSON functions depend on its exact behaviour")

## Context

`llJson2List`, `llList2Json`, `llJsonGetValue`, `llJsonSetValue` and `llJsonValueType` were defined by LitJson 0.19 (last release 2023): LibreMetaverse 1.x parsed and wrote JSON with it, and when Halcyon moved to LibreMetaverse 3 the conversion was kept in `LitJsonOSD.cs` (root ADR 0011). The owner decided on 2026-11-12 to replace it.

Before replacing anything, 2,386 observable results were recorded from the LitJson-based code over a corpus built to hit the quirks (numbers of every shape, literals, strings with escapes and non-BMP characters, containers, whitespace, comments, trailing text, invalid input, nested paths, setting at a missing path, `JSON_DELETE`, appending). The owner then said that where LitJson and Second Life differ, the replacement should lean towards Second Life, and that cleaner, more obvious behaviour wins, because this is a breaking release (root ADR 0018).

This record lives in the scripting series because it concerns the behaviour of the LSL API only; the one cross-project consequence (the package leaves the repository) is carried by root 0010.

## Decision

1. **`System.Text.Json`'s `Utf8JsonReader` reads, a hand-written writer writes** (`InWorldz/InWorldz.Phlox.Engine/LslJson.cs`). The reader is used as RFC 8259 defines it, with a depth limit of 1000 (LitJson recursed without limit). The writer is by hand because `Utf8JsonWriter` cannot write a quote as `\"` or an integral double as `1.0`. The OSD tree stays the intermediate form, so the path logic of the five functions did not change.
2. **Where LitJson was wrong or unlike Second Life, the answer changed** (list below). Every changed result is a line in `tests/Halcyon.Scripting.Tests/Fixtures/lsl-json-differences.txt` with the old answer beside it; the results that did not change are in `lsl-json.txt`. `LslJsonBehaviourTests` replays both. The script-author view is `docs/lsl-json.md`.
3. **LitJson stays referenced by `Halcyon.Framework`** only for `JWToken` and `JWTAuthenticator`, which brief 10 deletes (root ADR 0019). `Halcyon.Scripting` and Phlox do not use it; Phlox never did.

### What changed

Parsing is strict:

- No comments, no `'single-quoted'` strings, no raw control characters (a newline, a tab) inside a string, no trailing commas, no text after the document (LitJson ignored most of it), no lone-surrogate escape (`"\ud83d"`), and no `01`, `+1`, `.5`, `5.`, `1.e5` or `1e+` (LitJson read the last as 0).
- White space is the four JSON characters. LitJson also took `\v` and `\f`, and `llJson2List` and `llJsonValueType` additionally trimmed Unicode white space such as a non-breaking space before reading, so the five functions did not agree with each other; they do now.
- Nesting deeper than 1000 levels is `JSON_INVALID`.
- Numbers: an integer that fits an LSL integer is an integer; anything else is a float (LitJson made `2147483648` a byte array that most functions then rejected, `-9223372036854775809` a 0, and `9223372036854775808` an exception). A number no float can hold (`1e400`) is invalid.

Values:

- A lone number, `true`, `false`, `null` or string is a valid document. `llJsonGetValue("1", [])` was `"undef"` (and `JSON_INVALID` for `true`, `null` or a string), depending on whether the text ended right after the value; `llJsonSetValue("5", ...)` treated the number as an empty document. A quoted string is unescaped everywhere: `llJson2List("\"a\\u00e9\"")` returned the six characters `a\u00e9`, and `llList2Json` given such a string stripped the quotes and left the escape. A quoted string that is not valid JSON is kept as plain text, quotes included.
- `null` is `JSON_NULL`. `llJsonGetValue` returned `"undef"` for a null inside a container (it appears to come from `OSD.ToString()` in LibreMetaverse 3, which no longer returns an empty string for null; not confirmed against 1.x). An empty string is an empty string, not null. `JSON_NULL` given to `llJsonSetValue` sets a null; it used to set a string holding the constant.
- `llJsonSetValue` on an empty or blank document starts an object when the first specifier is a key, and an array when it is an index (it started an array either way and then did nothing for a key).

Writing:

- Every member is written. LitJson's conversion dropped members whose value was `false`, `0`, `0.0` or `""` from objects, so `llList2Json(JSON_OBJECT, ["a", 0])` was `{}`.
- Floats keep their value: they were converted through an `int` that clamped everything above 21474.8 to `21474.83647`. A float is written with its own shortest digits rounded to six decimals (`3.141593`, `123456.79`); NaN and infinities are `null`.
- Non-ASCII is written as it is, not as `\uXXXX`; a quote is `\"` everywhere (`llJsonGetValue` of a container had used `\u0022`); a string nested in a container returned by `llJson2List` is escaped correctly (it used to produce `["a"b"]`). Containers returned by `llJsonGetValue` and `llJson2List` use the same writer as `llList2Json`, so a double in them keeps its `.0`.
- A surrogate with no partner (half of a non-BMP character, which a script can make by cutting a string in the middle) is written as U+FFFD. The reader refuses lone surrogates, so writing them out would produce JSON the functions themselves reject; U+FFFD is also what the UTF-8 form on the wire would have made of them. LitJson wrote them as an escape.
- `llList2Json` given a bracketed string that is not JSON returns `JSON_INVALID`, not LitJson's exception text (`Invalid character 'x' in input string`). Any other failure is `JSON_INVALID` too; a repeated key in an object list used to return the .NET message "An item with the same key has already been added", and now keeps the last value, as the reader does for a repeated key in a document.

Unchanged on purpose: the `JSON_TRUE`/`JSON_FALSE`/`JSON_NULL` mapping of list elements, a bracketed string in `llList2Json` being embedded as JSON, `llJson2List` of non-JSON text returning that text, the order of object keys (insertion order; a repeated key keeps its first place and its last value), BOM stripping, and `JSON_APPEND` and `JSON_DELETE`.

## Consequences

- A script that passes sloppy JSON (single quotes, a raw newline inside a string, a comment, trailing text) now gets `JSON_INVALID` where it used to get a result. I expect Second Life to reject the same text, which would make scripts written for it unaffected, but that is unverified; a script written only against LitJson's leniency is affected.
- A script that read `llList2Json` objects and found members missing now finds them; one that counted on `{}` for an object of zero values would notice.
- `llJsonValueType` no longer throws into the script engine for out-of-range integers: those inputs used to raise `OverflowException` or `InvalidCastException`.
- One fewer dependency once brief 10 removes the JWT code (then `LitJson` leaves `Directory.Packages.props` and `Halcyon.Framework`).

## Evidence

- The two fixture files, `tests/Halcyon.Scripting.Tests/Fixtures/lsl-json.txt` and `lsl-json-differences.txt`, together hold the recording: 2,386 recorded inputs, each with the new answer, and for the ones that changed, the LitJson answer after `# LitJson:`. One line of the second file (a quoted string given to `llList2Json`) was added by hand and is marked as not recorded. The three tests of brief 02 (`JsonTests`) pass unchanged. A further test shows documents nested 900 levels still work and 1001 or more are refused, not fatal.
- The LitJson answers were taken from the LitJson-based code; commit `3d196847` holds the complete recording as a test that passes on LitJson, and the two fixture files above are the same recording after the change. The throw-away generator that built the corpus is not kept, because it needs LitJson to run.
- Not verified against Second Life itself: no test here runs there. The changes that lean to Second Life rest on its documented behaviour and on what is plainly broken in the old results (`undef`, clamped floats, dropped members), not on measurement.
