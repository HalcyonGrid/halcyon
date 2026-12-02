# 0000. Record architecture decisions

- Status: Accepted
- Date: 2026-11-12

## Context

Important technical choices are currently visible mainly in project files and
the Git history. Modernization changes the project format, runtime target,
dependencies, and build pipeline, so later maintainers need a concise record of
the reason for those choices and the compatibility limits they carry.

## Decision

Record significant, lasting technical decisions as numbered Markdown ADRs in
`docs/adr/`. Use the next four-digit sequence number. An ADR should state its
status, date, context, decision, consequences, and relevant evidence. Mark
historical backfills as retrospective; do not invent rationale absent from the
source record.

## Consequences

The ADR directory begins with this process decision and includes retrospective
records for selected choices evidenced by the existing source and commit
history. New modernization decisions are recorded prospectively. Update or
supersede an ADR when a later choice changes its direction; preserve the old
record for context.

