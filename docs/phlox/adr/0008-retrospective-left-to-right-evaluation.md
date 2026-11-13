# 0008. Retrospective: evaluate operands left to right, not in LSL's order

- Status: Accepted
- Date: 2018-12-09
- Recorded: 2026-11-12, from the discussion in HalcyonGrid/phlox issue #5

## Context

Second Life's LSL compilers (LSO and Mono) evaluate the operands of a binary operator
right to left. A scripter porting a common SL library found that `(a = 23) + a` gives 46 in
Phlox where SL gives 13, 23 or 33 depending on `a`, and that `left() && right()` calls
`left()` last in SL but first in Phlox. The issue was opened on 2018-12-03 against
HalcyonGrid/phlox.

## Decision

Phlox keeps evaluating operands left to right. In the words of the closing comment
(2018-12-09), after discussion with Phlox's original developer: left to right "makes more
sense", SL's own order has obscure quirks where it is sometimes right to left and sometimes
not, and consistency with common languages was chosen over full SL compatibility. Only
scripts that rely on implementation-specific evaluation order, written by people who
hyper-optimise against one engine, are affected.

## Consequences

- Scripts that depend on SL's evaluation order (side effects in both operands of one
  operator, or a specific call order in `&&` and `||`, which LSL does not short-circuit)
  behave differently in Phlox. The workaround is to split the expression into statements.
- Changing this now would change the bytecode of existing scripts, which the compiler's
  golden corpus forbids except as a deliberate, recorded decision (ADR 0025).

## Evidence

- HalcyonGrid/phlox issue #5, "Parser reads operators left-to-right vs SL's right-to-left",
  opened 2018-12-03, closed 2018-12-09, with the test values above and the closing comment.
