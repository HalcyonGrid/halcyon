# WHIP client: architecture decision records

The WHIP .NET client (`InWorldz/Halcyon.Whip.Client`), imported into Halcyon with its history and these records (ADR 0026). Decisions that bind Halcyon as a whole are in the root series, [docs/adr](../../adr/README.md). Numbers are local to this series; cite a record from anywhere else as `ADR whip-client/NNNN`. Paths in the records' evidence (`Source/whip-dotnet-client/...`) are the paths before the move.

These records distinguish historical implementation evidence from decisions made
now. Historical dates are bounded by Git imports when the original decision is
unknown; inferred rationale is labeled. Written on 2026-11-12.

| Record | Decision | State |
| --- | --- | --- |
| [0000](0000-record-architecture-decisions.md) | Record architecture decisions | Accepted |
| [0001](0001-preserve-whip-wire-contract.md) | Speak the existing WHIP wire protocol | Historical, implemented |
| [0002](0002-serialize-requests-and-share-pending-gets.md) | Order requests and share pending GETs | Historical, implemented |
| [0003](0003-close-sockets-for-mono-shutdown.md) | Shut down and close sockets on Mono | Historical, implemented |
| [0004](0004-align-request-opcodes-with-server.md) | Include GET_DONTCACHE in request codes | Historical, implemented |
| [0005](0005-use-nuget-and-framework-461.md) | Restore dependencies and distribute a NuGet library | Historical, implemented |
| [0006](0006-appveyor-builds-and-tagged-artifacts.md) | Use AppVeyor for builds and tagged artifacts | Historical; replacement directed, pending |
| [0007](0007-halcyon-identity-and-source-layout.md) | Adopt Halcyon identity, Source layout and x64 builds | Historical, implemented |
| [0008](0008-pair-answers-by-request-and-reset-on-doubt.md) | Accept an answer only for the request it answers, and reset the connection on any doubt | Accepted; written, built and tested |

The baseline is HalcyonGrid/whip-dotnet-client commit
`5afae26f937afa2e21348fcee5149cca279a35da`. The original working copy was at
`ff508ef`; do not infer the current layout or framework from that older tree.

New records use the next number, context, decision, consequences, status, date,
and links to evidence. Keep superseded records and point to their replacement.
Record protocol, lifecycle, packaging identity and ownership changes before
depending on them. A plan does not establish that its implementation is complete.
