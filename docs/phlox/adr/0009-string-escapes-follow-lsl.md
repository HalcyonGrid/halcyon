# 0009. String escapes follow LSL; `\r` is a carriage return

- Status: Accepted
- Date: 2026-11-12

## Context

A string literal containing `\r` did not compile (InWorldz/phlox issue #23, 2018-02-27).
The ANTLR 3 and ANTLR 4 grammars accepted only `\t`, `\n`, `\"` and `\\` after a backslash,
and so did the hand-written assembler, while the code that turns escapes into characters
(`BytecodeGenerator.UnescapeStringChars`) already handled `\r` as a carriage return and copied
any other escape through unchanged. The golden corpus recorded the failure for `\r` and `\q`
in `invalid/`.

Second Life's documentation (the wiki's String page) says LSL has four escape codes, `\t`
(four spaces), `\n`, `\"` and `\\`, that there is no `\r`, and that for any other character
after a backslash the compiler removes the backslash, so `"\r"` is `"r"` there.

## Decision

1. Any character may follow a backslash in a string literal, in the grammar (`ESC_SEQ` in
   `grammar/Lsl.g4`) and in the assembler (`Assembler.StringEnd`).
2. `\t` is four spaces, `\n` a line feed, `\"` a quote and `\\` a backslash, as in LSL.
3. `\r` is a carriage return. This departs from SL, where it is `r`; it is what Phlox's
   translation code already meant, and it lets scripts write `"\r\n"` (HTTP bodies, for
   instance) instead of `llUnescapeURL("%0D%0A")`. A script written for SL that uses `\r`
   gets a carriage return here where SL gives `r`; such scripts were almost certainly
   written expecting the carriage return.
4. For every other character the backslash is dropped, as in SL: `"\q"` is `"q"`; there are
   no unicode or hex escapes.

## Consequences

- Scripts that did not compile before now compile. No script that compiled before changes:
  every golden in the corpus except the two moved ones is unchanged.
- The two corpus scripts moved from `invalid/` to `grammar/`
  (`escape-carriage-return.lsl`, `escape-unknown-drops-backslash.lsl`) with new goldens, and
  `FullTests/ModernCompiler.StringEscapesCompileToTheirLslMeaning` pins each case.
- The second complaint in issue #23, that a failed compile leaves the previous version of
  the script running, is a separate engine defect (handoff brief 23).

## Evidence

- InWorldz/phlox issue #23; the SL wiki's String page ("Escape codes"), read 2026-11-12.
- The commit that made this change, and the corpus and test files named above.
