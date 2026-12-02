# 0000. Record architecture decisions

- Status: Accepted
- Date: 2026-11-12

## Context

Significant design choices are currently spread across source code, commit messages, and the README. Their context can be difficult to recover when the implementation changes.

## Decision

Record consequential architectural decisions as numbered Markdown ADRs in `docs/adr`. Each record describes its context, decision, consequences, status, date, and supporting evidence when available. Keep accepted records as a historical account; record a later change in a new ADR and mark the earlier record superseded when appropriate.

The initial backfill is retrospective. Its dates identify the relevant historical change, not when the ADR was written. Commit references and current code are evidence; where the original reasoning is unavailable, the records say so rather than inventing alternatives or intent. Records reflect the repository at commit `40a9c99` and are not proof of behavior in later revisions.

## Consequences

Future changes have a discoverable decision history, at the cost of maintaining records alongside significant changes. Retrospective records are necessarily incomplete and may be corrected when better evidence appears.

## Evidence

- This ADR was requested as part of the history backfill.
