# Aperture: architecture decision records

Aperture (`src/Halcyon.Aperture/`), the process that sends textures, meshes and the other assets viewers fetch by id. Its operator guide is [docs/aperture/README.md](../README.md) and its contract [docs/aperture/api.md](../api.md). Decisions that bind Halcyon as a whole are in the root series, [docs/adr](../../adr/README.md) (ADR 0027 brings Aperture into Halcyon); the rules for writing a record are in [ADR 0000](../../adr/0000-record-architecture-decisions.md).

Numbers are local to this series, which has no gaps. Cite a record from anywhere else as `ADR aperture/NNNN`.

| # | Decision | Status | Decided |
| --- | --- | --- | --- |
| 0001 | [Downloads share one optional limit per Aperture process, not the viewer's bandwidth setting](0001-downloads-share-one-limit-per-process-not-the-viewers-setting.md) | Accepted; replaces ADR 0027 point 4 | 2026-12-22 |
