# Physics: architecture decision records

The physics engines: the old PhysX plugin, Jolt Physics, the removal of basic physics, and the collapse of the physics abstractions (`InWorldz/Halcyon.Physics`). Decisions that bind Halcyon as a whole are in the root series, [docs/adr](../../adr/README.md); the rules for writing a record are in [ADR 0000](../../adr/0000-record-architecture-decisions.md).

Numbers are local to this series, which has no gaps. Cite a record from anywhere else as `ADR physics/NNNN`.

| # | Decision | Status | Decided |
| --- | --- | --- | --- |
| 0001 | [PhysX is the physics engine; BasicPhysics is the fallback](0001-physx-physics-engine.md) | Superseded by physics/0002 as to the engine (2026-11-12) and by physics/0003 as to the fallback (2026-11-13). | before 2015-09-11 (exact date not recorded); fallback role recorded 2015-09-28 |
| 0002 | [Jolt Physics replaces PhysX](0002-jolt-physics-replaces-physx.md) | Accepted (engine chosen and proven by a spike; the port finished on 2026-11-14); keeping basic physics superseded by physics/0003 | 2026-11-12 |
| 0003 | [Jolt is the only physics engine; basic physics goes](0003-jolt-is-the-only-physics-engine.md) | Accepted; the exception it left for `PhysicsScene`/`PhysicsActor` is closed by physics/0004 | 2026-11-13 |
| 0004 | [The physics abstractions collapse; the region references the engine](0004-physics-abstractions-collapsed.md) | Accepted | 2026-11-14 |
| 0005 | [The PhysX behaviours the port kept are fixed](0005-physx-behaviours-kept-are-fixed.md) | Accepted; `llSetPos` on a free physical object amended 2026-11-23 | 2026-11-18 |
| 0006 | [Parameters beyond Second Life's range: kept, with two bounds in the physics path](0006-parameters-beyond-second-lifes-range.md) | Accepted | 2026-11-23 |
| 0007 | [Realistic physics: real SI numbers instead of caps](0007-realistic-physics.md) | Accepted 2026-11-24; supersedes parts of physics/0005; amended 2026-11-25 (what the world's implementation found) | 2026-11-24 (accepted) |
| 0008 | [The avatar is a body in the world](0008-the-avatar-is-a-body-in-the-world.md) | Accepted; supersedes physics/0005's immovable avatar and amends physics/0007 item 9 | 2026-11-27 (proposed), 2026-11-28 (accepted) |
| 0009 | [A jump at a ledge climbs it](0009-a-jump-at-a-ledge-climbs-it.md) | Accepted and built (sessions 1 to 3 as built are in its amendment; the climb ends with Landing, LAND held 0.45 s: the owner's amendment of 2026-11-30 replaced STANDUP) | 2026-11-29 (proposed and accepted) |
| 0010 | [A world owns its job system and its temporary allocator (JoltPhysicsSharp 2.30)](0010-the-world-owns-its-job-system-and-temp-allocator.md) | Accepted and built | 2026-12-06 |
| 0011 | [The ground is solid](0011-the-ground-is-solid.md) | Accepted and built | 2026-12-29 |
