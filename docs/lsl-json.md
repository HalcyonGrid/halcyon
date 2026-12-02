# The LSL JSON functions: what scripts see

For people who write LSL. Halcyon's `llJson2List`, `llList2Json`, `llJsonGetValue`, `llJsonSetValue` and `llJsonValueType` were rebuilt on a reader and a writer of our own (ADR scripting/0001 and its amendment of 2026-11-23). The rule is **forgiving of input, strict in output**: a script that works in Second Life gets the answers it gets there wherever those answers are sound, and everything Halcyon writes is well-formed JSON, whatever was given. This is a breaking release, so some results changed from the old (LitJson) ones; most of them were bugs. The cases that changed against the old behaviour, with the old and new answer, are `tests/Halcyon.Scripting.Tests/Fixtures/lsl-json-differences.txt`; what Second Life answers (measured on its beta grid, 915 cases) is in `lsl-json-secondlife.txt` (the cases Halcyon answers the same way) and `lsl-json-on-purpose.txt` (the ones it does not, each with the reason below).

## What the functions read

Everything RFC 8259 allows, and, because Second Life reads it and the meaning is clear, also:

| Accepted | Reads as |
| --- | --- |
| `{'a':'b'}`, `['it\'s']` (single quotes) | the strings `a`, `b`, `it's` |
| a raw newline, tab or other control character inside a string | that character |
| a vertical tab or form feed between tokens | white space |
| `.5`, `5.`, `1.e5`, `-.5` | the numbers 0.5, 5.0, 100000.0, -0.5 |
| an integer of any size: `2147483648`, `9223372036854775808`, `-99999999999999999999` | a number; as an LSL integer (`llJson2List`) it is the nearest one, 2147483647 or -2147483648 (an LSL integer has 32 bits); its text is kept as written |
| a number too big for a float: `1e400` | a number; as an LSL float (`llJson2List`) it is Infinity |
| a string of digits used as the specifier of an array's element: `llJsonGetValue("[10,20]", ["1"])` | the element at that position, 20 |
| a blank text given to `llJson2List` | the empty list |
| text with spaces around a bracketed string in an `llList2Json` list | the bracketed string |

Still not JSON, because the reading would be a guess; each is `JSON_INVALID` (and `llJson2List` hands back the text itself, as it always did for text that is not JSON):

- comments (`/* */`, `//`), and any text after the document (`[1]]`, `{} x`, `[1][2]`);
- a comma too many or too few (`[1,]`, `[,1]`, `[1,,2]`), a missing value or colon (`{"a":}`, `{"a" 1}`), an unquoted key (`{a:1}`), an unclosed bracket or string;
- `1e+`, `01`, `+1`, `NaN`, `Infinity`, `0x10`, `True`, `NULL` and every other word that is not `true`, `false` or `null`;
- an escape that has no meaning: `\q`, `\x41`, `\u12`, `\u12zz`;
- half of a surrogate pair, `"\ud83d"` alone: there is no character to decode it to;
- nesting deeper than 1000 levels.

`\uXXXX` is **decoded**: `llJson2List("[\"\\u00e9\"]")` is the one-element list with the character é. (Second Life leaves the text `u00e9` there; see "Where Halcyon differs on purpose".)

## What comes back

- `llJsonGetValue` and `llJson2List`:
  - A number comes back **as it was written**: `llJsonGetValue("[1.50,1e5,-0]", [1])` is `1e5`, and `llJsonGetValue("{\"a\":1.50}", ["a"])` is `1.50`, not `1.5`. A number written `.5` comes back `0.5`, because `.5` is not JSON (see below).
  - With no specifiers the document comes back **as written**, spaces and all: `llJsonGetValue("{ \"a\": [ 1, 2 ] }", [])` is the same text. A container inside a document comes back as written too. Text that was read forgivingly (single quotes, a raw newline, a vertical tab) comes back as strict JSON instead, so what you pass on to another script or a web service is always valid JSON.
  - `true`, `false` and `null` come back as `JSON_TRUE`, `JSON_FALSE` and `JSON_NULL`, in a list too; a bare `true` or `false` given to `llJson2List` is that constant (it used to be the text `true`). A string comes back unescaped.
  - `llJson2List("{\"a\":1,\"a\":2}")` lists both pairs, in order; `llJsonGetValue` of that key finds the last, 2.
- `llList2Json`:
  - A float is written with six decimals, the way LSL prints it: `llList2Json(JSON_ARRAY, [1.5, 0.1])` is `[1.500000,0.100000]`, `0.0000001` is `0.000000` and `1e20` is `100000002004087734272.000000` (the float's own exact value, rounded half to even). NaN and infinities are `null`.
  - A vector or rotation is a string of six-decimal components, `"<1.000000, 2.000000, 3.000000>"`.
  - Every member is written: `llList2Json(JSON_OBJECT, ["a", 0])` is `{"a":0}`, not `{}`.
  - A bracketed string is JSON embedded **as given**: `[ 1.50 ]` stays `[ 1.50 ]` inside the result, `[1e5]` stays `[1e5]`, and `["\u00e9"]` stays as typed. Text read forgivingly is written strictly (`['a']` is `["a"]`). A bracketed string that is not JSON (`[01]`, `[1e+]`, `[NaN]`, `["unterminated]`) makes the whole result `JSON_INVALID`.
  - A string that is a quoted JSON string (`"a\u00e9"`, quotes included) is that string, written as typed; if it is not valid JSON it is just text that happens to hold quotes. A repeated key in an object list is written once, with the last value.
  - A quote is `\"`, a slash is `\/`, a control character is `\uXXXX`, non-ASCII is written as it is, never as `\uXXXX`.
- `llJsonSetValue`:
  - A value is read as JSON when it is JSON, and keeps the text it was written with: setting `1e2` writes `1e2`, `3.50` writes `3.50`, `-0` writes `-0`; `JSON_TRUE`, `JSON_FALSE` and `JSON_NULL` write `true`, `false` and `null`; anything else is a string.
  - The result is compact JSON. Keys keep the order they were written in. A repeated key is written once (first place, last value).
  - `llJsonSetValue("", ["a"], "x")` is `{"a":"x"}`; with `[0]` it is `["x"]`; with no specifiers the whole document is replaced by the value: `llJsonSetValue("[1]", [], "5")` is `5` and `llJsonSetValue("", [], "x")` is `"x"`.
  - **A document the path does not fit is repaired**, as Second Life does, by replacing the node of the wrong kind with the container the path needs. What it held is lost:

    | Call | Result |
    | --- | --- |
    | `llJsonSetValue("[1,2]", ["a"], "x")` (a key on an array) | `{"a":"x"}` |
    | `llJsonSetValue("{\"a\":1}", [0], "x")` (an index on an object) | `["x"]` |
    | `llJsonSetValue("{\"a\":1}", [JSON_APPEND], "3")` | `[3]` |
    | `llJsonSetValue("5", ["a"], "x")` (a number is not a container) | `{"a":"x"}` |
    | `llJsonSetValue("{\"a\":1}", ["a", "b"], "x")` (a number on the way) | `{"a":{"b":"x"}}` |
    | `llJsonSetValue("[0,[1]]", [1, "k"], "x")` | `[0,{"k":"x"}]` |

  - An index past the end of the array, or past the end of an array that is being made (`llJsonSetValue("", ["a", 1], "x")`), is `JSON_INVALID`, as is `JSON_DELETE` of something that is not there or at the append position. A specifier that is neither a string nor an integer (a float, a vector) leaves the document as it is.
  - Text that cannot be read at all is **not** repaired: `llJsonSetValue("[1]]", ["a"], "x")` is `JSON_INVALID` and the script keeps its text (see below).
- `llJsonValueType` reads the same way, so `'single quotes'`, `.5` and a number of any size are strings and numbers.
- The constants are Second Life's: `JSON_INVALID` U+FDD0, `JSON_OBJECT` U+FDD1, `JSON_ARRAY` U+FDD2, `JSON_NUMBER` U+FDD3, `JSON_STRING` U+FDD4, `JSON_NULL` U+FDD5, `JSON_TRUE` U+FDD6, `JSON_FALSE` U+FDD7, `JSON_DELETE` U+FDD8, `JSON_APPEND` -1.

## Where Halcyon differs on purpose

Measured on Second Life's beta grid on 2026-11-23 (region server channel Luau): of 915 cases, 675 answer alike and 240 do not, and every one of the 240 is a line of `lsl-json-on-purpose.txt` with one of these reasons. The reasons are decisions, not omissions: where Second Life is plainly broken, or an answer would be a guess, Halcyon does not copy it.

| Reason | What Second Life does | What Halcyon does | Cases |
| --- | --- | --- | --- |
| `escape-bug` | A `\uXXXX` escape in a string is left as the text `u00e9` (the backslash is dropped): `llJson2List("[\"\\u00e9\"]")` is `u00e9`, and `llJsonGetValue` of a string member that holds an escape (`\n`, `\"`) is `JSON_INVALID`. | Decodes every escape: the list holds `é`. | 28 |
| `half-surrogate` | `"\ud83d"` or `"\ude00"` alone is read as the text `ud83d`. | `JSON_INVALID`: half a character has no decoding. | 25 |
| `bad-escape` | `\q`, `\x41`, `\u12` and `\u12zz` read as `q`, `x41`, `u12`, `u12zz`. | `JSON_INVALID`: an escape with no meaning is not guessed at. | 15 |
| `not-json` | Text that is not one JSON value is read in part, or kept as it stands: `[1]]` is `1]` to `llJson2List` and is the text `[1]]` to `llJsonGetValue`; `[1,]` is `1` and an empty string; `[1e+]` is `1.0`; `[1, /* c */ 2]` is `1` and the text `/* c */ 2`; `[` and `{` alone are `JSON_INVALID`. | `JSON_INVALID`; `llJson2List` hands back the text itself, as for any text that is not JSON. | 42 |
| `set-unreadable-document` | `llJsonSetValue` on text it cannot read starts a new document: `[1]]` with `["zz"]`, `"v"` is `{"zz":"v"}`, and the script's text is gone. | `JSON_INVALID`; nothing of the script's data is thrown away because of a typing mistake. | 38 |
| `unreadable-bracketed-element` | `llList2Json` puts a bracketed string into the list unchecked: `llList2Json(JSON_ARRAY, ["[01]"])` is `[[01]]`, not JSON. | `JSON_INVALID`: the output is always JSON. | 31 |
| `strict-output` | A forgiving read comes back as typed: `llJsonGetValue("['single']", [])` is `['single']`, a raw newline in a string stays raw, `.5` stays `.5`. | The same text as strict JSON: `["single"]`, `\n`, `0.5`. | 21 |
| `single-quote-text` | `llJson2List("['a']")` is `'a'`, with the quotes; `{'a':1}` is `JSON_INVALID`. | Reads the string: `a`; `{'a':1}` is the pair `a`, 1. | 10 |
| `nan-and-infinity` | `llList2Json` writes a float NaN or infinity as `nan`, `inf`, `-inf`. | `null`: `nan`, `inf` and `-inf` are not JSON, so they are never written. (Cases `l2j-0098`, `l2j-0099`, `l2j-0100`, `l2j-0127`, `l2j-0128`, `l2j-0129`.) | 6 |
| `invalid-constant-in-list` | `JSON_INVALID` inside an `llList2Json` list is left out, which leaves `[a,,b]` or `{"d":}`. | Written as the string it is. | 5 |
| `empty-key-document` | A document that holds a `""` key answers `JSON_INVALID` to every path, even a plain key. | Finds the key. | 14 |
| `repeated-key` | `llList2Json(JSON_OBJECT, ["a",1,"a",2])` is `{"a":1,"a":2}`. | `{"a":2}`: one key, the last value. | 2 |
| `control-characters` | `llList2Json` writes a control character raw (and drops some). | Escapes it: `\u0001`, `\b`, `\f`, `\r`. | 1 |
| `literal-text-stays-string` | The strings `"true"` and `"null"` in an `llList2Json` list are written as `true` and `null`. | They stay strings; use `JSON_TRUE` and `JSON_NULL`. (A heuristic conversion of text is not wanted.) | 1 |
| `key-order` | `llJsonSetValue` writes the keys sorted: `{"b":1,"a":2}` plus `c` is `{"a":2,"b":1,"c":3}`. | Keeps the order written: JSON objects are unordered, and nothing is gained by re-ordering a script's text. | 1 |

Not measured, so not copied or claimed: Second Life's main grid (region server code may differ between the beta grid and the main grid); a real U+FEFF at the start of a document (Halcyon strips the Latin-1 text `ÿþ`, `þÿ`, `ï»¿` where it means a byte order mark, as before); and Unicode white space other than the six characters above (a non-breaking space before a document is not white space in either).
