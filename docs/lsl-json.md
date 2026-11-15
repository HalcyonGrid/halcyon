# The LSL JSON functions: what changed for script authors

For people who write LSL. Halcyon's `llJson2List`, `llList2Json`, `llJsonGetValue`, `llJsonSetValue` and `llJsonValueType` were rebuilt on a standard JSON reader (ADR scripting/0001). This is a breaking release, so a few results changed; most of them were bugs. The full list, with the old and new answer for 600-odd inputs, is `tests/Halcyon.Scripting.Tests/Fixtures/lsl-json-differences.txt`.

## Input must be real JSON now

Text that is not valid JSON (RFC 8259) is `JSON_INVALID`, where the old reader forgave some of it:

| Used to work | Now |
| --- | --- |
| `{'a':1}` (single quotes) | write `{\"a\":1}` |
| a raw newline or tab inside a string: `["a<newline>b"]` | write `\n` / `\t` inside the string |
| `/* comments */` and `// comments` | remove them |
| text after the document: `[1,2]]`, `{} x` | remove it |
| `[1,2,]` and `01`, `+1`, `.5`, `5.`, `1e+` | already invalid; `1e+` used to read as 0 |
| a vertical tab, form feed or non-breaking space as white space | use space, tab, newline or carriage return |
| `\ud83d` (half of a surrogate pair) | write the whole character |
| nesting deeper than 1000 levels | not supported |

## Values

- `llJsonGetValue("1", [])` is `"1"`; a bare `true`, `false`, `null` or `"string"` is a valid document too. Before, a bare number gave `"undef"` and the others `JSON_INVALID`.
- A `null` is `JSON_NULL`, not the text `"undef"`. An empty string is an empty string, not null.
- A quoted string is unescaped wherever it is read: `\u00e9` is the character é.
- Integers that do not fit an LSL integer (above 2147483647) are floats. Before they were a byte array, 0, or an error.
- `llJsonSetValue("", ["a"], "x")` gives `{"a":"x"}`; with `[0]` it gives `["x"]`. Setting `JSON_NULL` sets a null.

## What comes out

- `llList2Json` and `llJsonGetValue` keep members whose value is `FALSE`, `0`, `0.0` or `""`: `llList2Json(JSON_OBJECT, ["a", 0])` is `{"a":0}`, not `{}`.
- Floats are no longer clamped (`llList2Json(JSON_ARRAY, [100000.0])` was `[21474.83647]`); they are written to six decimals, and always with a `.0` or an exponent. NaN and infinity are `null`.
- Non-ASCII characters are written as they are, not as `\uXXXX`; quotes are `\"` everywhere; a string inside an array or object returned by `llJson2List` is escaped properly.
- Invalid JSON in a list element, or a bad specifier, is `JSON_INVALID`. A repeated key in an object list keeps the last value.
- Object keys stay in the order they were written; a repeated key in a document keeps its first position and its last value.
