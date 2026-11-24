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

## Amendment, 2026-11-23: a forgiving reader and a strict writer, aligned with what Second Life measured (handoff brief 68)

This section changes the decisions above where it says so; the text above is kept as the record of what was decided on 2026-11-14.

### What was measured

The Consequences above expected Second Life to reject the same sloppy text, and the Evidence says the changes toward Second Life were not verified there. On 2026-11-23 the cases of the two fixture files, plus 292 more, 925 in all, were run on the Second Life beta grid (region server channel Luau, version 2026-11-10.42914476267), attended, and each answer recorded. Of the 925 cases, 424 were answered as the 2026-11-14 Halcyon answered them and 501 were not (ten of them print the constants and are tested by value). The expectation was wrong: Second Life's reader is not strict. It is a lenient scanner that keeps text as it was written: single-quoted strings, raw control characters in a string, `.5`, `5.`, `1.e5`, integers beyond 32 bits, a number that overflows a float, `\v` and `\f` as white space are all read. Its results for `llJsonGetValue` with no specifiers, a nested container and a bracketed string given to `llList2Json` are the text as written, and `llJsonSetValue` repairs a document of the wrong kind by replacing the node. It is also broken in places: a `\uXXXX` escape is left as the text `u00e9`, half a surrogate pair is read as the text `ud83d`, an unknown escape loses its backslash, and text that is not JSON is read in part or put into the result unchecked.

The owner's decision: **be forgiving of input and strict in output; do not inherit brokenness.**

### Decision

1. **Reading is forgiving where the meaning is clear.** Accepted: single-quoted strings (with `\'`), raw control characters inside a string, `.5`, `5.`, `1.e5`, an integer of any size (an LSL integer is 32 bits: `llJson2List` gives the nearest one and the text is kept for everything else), a number that overflows a float (an infinity in a list), a vertical tab and form feed as white space, and a string of digits as the specifier of an array's element. `llJson2List` of blank text is the empty list, and of a bare `true` or `false` is `JSON_TRUE` or `JSON_FALSE`. Not accepted, because the reading would be a guess (no heuristic conversion): comments, text after the document, a comma too many or too few, a missing value or colon, an unquoted key, `1e+`, `01`, `+1`, `NaN`, `0x10`, `True`, an escape with no meaning (`\q`, `\x41`, `\u12`), and half of a surrogate pair. A `\uXXXX` is decoded; Second Life's leaving it as text is a bug and is not copied.
2. **Writing is strict.** Whatever the input, text Halcyon builds (`llList2Json`, `llJsonSetValue`, a container or number from `llJsonGetValue`) is well-formed JSON with proper escaping: a form read forgivingly is written back strictly (`['a']` as `["a"]`, `.5` as `0.5`, a raw newline as `\n`); NaN and the infinities are `null` where Second Life writes `nan` and `inf`; a bracketed string given to `llList2Json` that is not JSON makes the result `JSON_INVALID` where Second Life writes it in unchecked; a repeated key is written once.
3. **What LSL returns to a script is aligned with Second Life's measured answers, because scripts compare it.** A number comes back as it was written (`1e5`, `1.50`, `-0`, `9223372036854775808`); `llJsonGetValue` with no specifiers, and a container inside a document, come back as written (strict JSON as written, otherwise strictly rewritten); a bracketed string given to `llList2Json` is embedded as given; floats in `llList2Json` are the six-decimal text LSL prints (the float's exact value, rounded half to even), vectors and rotations are six-decimal strings, and a slash is written `\/`; `llJsonSetValue` writes a value with the text it was given; a repeated key in `llJson2List` is listed twice; the integer limit and constants are as above.
4. **`llJsonSetValue` repairs a document of the wrong kind as Second Life does:** a key on an array, an index or append on an object, a scalar document or a scalar on the way are replaced by the container the path needs (what was there is lost); an empty specifier list replaces the document with the value; an index past the end, `JSON_DELETE` of nothing and `JSON_DELETE` at the append position are `JSON_INVALID`. Text that cannot be read is **not** repaired (Second Life starts a new document and the old text is lost): it is `JSON_INVALID`.
5. **The reader is our own, no longer `Utf8JsonReader`.** Its options cannot express the forgiving reads, and the tree it was filling (`OSD`) cannot hold the text a number or container was written with. `LslJson` (`src/Halcyon.Scripting/LslJson.cs`) reads into `JsonNode`s that remember where they were written when that text is itself strict JSON, and writes by hand; the five functions are in `LSLSystemAPI.Json.cs`. Depth is still limited to 1000.

### What did not change on purpose

The cases where Halcyon differs from Second Life on purpose (the `\u` bug, half a surrogate, an unknown escape, text that is not JSON, `llJsonSetValue` on text it cannot read, a bracketed string that is not JSON, strict re-writing of forgiving reads, `nan`/`inf`, `JSON_INVALID` in a list, a repeated key in `llList2Json`, control characters, the text `"true"`, key order, and a document with a `""` key) are each a line of `tests/Halcyon.Scripting.Tests/Fixtures/lsl-json-on-purpose.txt` with its reason; [../../lsl-json.md](../../lsl-json.md) lists them with what Second Life does. Unchanged from before: BOM stripping, `llJson2List` of text that is not JSON returning the text, the constants, `JSON_APPEND` in a get not being found, the order of an object's keys.

### Evidence

`LslJsonSecondLifeTests` replays 915 measured cases: `lsl-json-secondlife.txt` (675, Halcyon answers as Second Life) and `lsl-json-on-purpose.txt` (240, with the reason; each test fails if Halcyon starts answering as Second Life does without the line being moved). A further test checks that every answer written by `llList2Json`, `llJsonSetValue` and `llJsonGetValue` of a container, over all the fixture inputs, is well-formed JSON for `System.Text.Json`. The two fixture files of 2026-11-14 changed where behaviour changed: 332 lines moved from `lsl-json.txt` to `lsl-json-differences.txt`, 190 there were updated and 63 came back to LitJson's answer; the old answers are still in the notes. Measured on the beta grid only; the main grid is not expected to differ.

### Consequences

- A script written for Second Life that passes lenient JSON now gets the answers it gets there (single quotes, raw newlines, `.5`, big integers, numbers as written, `llJsonSetValue` on a document of the wrong kind), where the 2026-11-14 version answered `JSON_INVALID` or something else. A script that depended on the 2026-11-14 behaviour of those inputs is affected: `docs/upgrading.md`, "LSL behaviour changes: the JSON functions".
- `llJsonGetValue` of a number is its text as written (`1.50`), not `1.5`; floats in `llList2Json` have six decimals (`1.500000`), not their shortest digits; a bare `true` to `llJson2List` is `JSON_TRUE`; `llJsonSetValue` on a wrong-kind document replaces a node, where it left the document alone.
