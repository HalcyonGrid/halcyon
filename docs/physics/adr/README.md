# Physics: architecture decision records

The physics engines: the old PhysX plugin and Jolt Physics (`InWorldz/Halcyon.Physics`). Decisions that bind Halcyon as a whole are in the root series, [docs/adr](../../adr/README.md); the rules for writing a record are in [ADR 0000](../../adr/0000-record-architecture-decisions.md).

Numbers are local to this series, which has no gaps. Cite a record from anywhere else as `ADR physics/NNNN`.

| # | Decision | Status | Decided |
| --- | --- | --- | --- |
| 0001 | [PhysX is the physics engine; BasicPhysics is the fallback](0001-physx-physics-engine.md) | Superseded by physics/0002 as to the engine (2026-11-12). Basic physics remains the fallback. | before 2015-09-11 (exact date not recorded); fallback role recorded 2015-09-28 |
| 0002 | [Jolt Physics replaces PhysX](0002-jolt-physics-replaces-physx.md) | Accepted (engine chosen and proven by a spike; the port itself is in progress) | 2026-11-12 |
