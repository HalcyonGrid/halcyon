# 0000. Record architecture decisions

- Status: Accepted
- Decided: 2026-11-12

## Context

The repository spans an SVN import, changes to socket shutdown, protocol request
codes, package restore, CI, and a Halcyon rename. The original working copy lags
origin/master, and maintainers cannot recover all the rationale from memory.
A modernization may change public API and repository ownership.

## Decision

Keep numbered Markdown architecture decision records in `docs/adr/`, starting
with this decision. Backfill substantial historical choices from Git and source.
State when a date is only an upper bound and when rationale is inferred; never
claim an implementation observation proves an undocumented intention.

Each future structural change records its context, decision, consequences,
status and evidence. Plans remain separate from accepted and implemented
decisions. Preserve historical records when superseding them.

## Consequences

Reviewers can distinguish wire compatibility from accidental behavior, and
accepted decisions from unimplemented proposals. Small bug fixes need tests and
clear commit messages; they need an ADR only when changing a structural contract.

## Evidence

The owner explicitly requested ADR backfill on 2026-11-12 and specified that
record zero be the decision to use ADRs. Historical evidence is linked by the
remaining records and their index.
