# 0000. Record architecture decisions

- Status: Accepted
- Date: 2026-11-10

## Context

Halcyon has been developed by several groups over many years. It started as a copy of OpenSimulator inside the InWorldz grid's private SVN, was published on GitHub in September 2015 with its history dropped, and was then maintained by a changing set of contributors. Many of the choices that shape the code (which script engine, which physics engine, how assets and inventory are stored) were made before the public history begins. The commit messages that do exist are usually short, and the project wiki is partly stale.

A maintainer or coding agent who opens the repository today sees the result of those choices without the reasons. That makes it hard to tell a load-bearing decision from an accident, and easy to undo something that was done on purpose.

## Decision

Architecture decisions are recorded as Architecture Decision Records (ADRs) in `docs/adr/`, using the MADR layout.

- One file per decision, named `NNNN-kebab-case-title.md`, with a four-digit number allocated in order.
- Each file has a title, a Status (`Accepted`, `Superseded by NNNN`, or `Reversed (date)`), a Date, and the sections Context, Decision, Consequences and Evidence. Records written after the fact also carry a `Recorded:` line.
- The Date is the date the decision was made, not the date it was written down.
- Records are immutable once accepted. If the project changes its mind, a new record is written that supersedes the old one, and the old one gets only its Status line updated to point at the new one.
- Evidence lists commits, files and documents so a reader can check the claim. Where a rationale is reasoning added by the record's author rather than something found in a source, the record says so in words ("this is inferred"). Where no rationale could be found, it says "The reason is not recorded."
- Records 0001 to 0007 are backfilled from git history, from design documents that live in the repository, and from the project wiki and the READMEs of the sibling projects. Records from 0008 onward document the 2026 modernization and were written as the work was done.

## Consequences

- The rationale for decisions made before the September 2015 import into git is largely not recorded anywhere that was available. Backfilled records for those decisions state what exists and since when it is visible, and mark any "why" as inferred. A reader should not treat an inferred sentence as the original team's reasoning.
- Backfilled records are only as good as their evidence. A claim that cannot be traced to a commit or document is left out.
- Adding a record is a small, reviewable change, so it can be done in the same pull request as the decision it describes.
- A series is numbered without gaps, and a number is never reused for a different decision. A record that moves to a project series is renumbered there and the later records in this series close the gap; the index lists the old numbers.

## Evidence

- Michael Nygard, "Documenting Architecture Decisions" (2011), and the MADR template, for the format.
- `git log` of this repository: the first commit (707eac87, 2015-09-07) and the SVN import (65b5afe4, 2015-09-11) show that no earlier history is available.
- `README.md` states "forked in 2010", which is the only statement of origin the project itself makes.
