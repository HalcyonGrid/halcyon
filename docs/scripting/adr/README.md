# Scripting: architecture decision records

The behaviour of the LSL API that scripts see (`InWorldz/InWorldz.Phlox.Engine`, the Halcyon.Scripting assembly). The compiler and virtual machine have their own series, [phlox](../../phlox/adr/README.md). Decisions that bind Halcyon as a whole are in the root series, [docs/adr](../../adr/README.md); the rules for writing a record are in [ADR 0000](../../adr/0000-record-architecture-decisions.md).

Numbers are local to this series, which has no gaps. Cite a record from anywhere else as `ADR scripting/NNNN`.

| # | Decision | Status | Decided |
| --- | --- | --- | --- |
| 0001 | [System.Text.Json replaces LitJson for the LSL JSON functions, and the odd results go with it](0001-system-text-json-for-lsl-json.md) | Accepted | 2026-11-14 |
| 0002 | [`iwStringCodec` AES becomes authenticated encryption; old ciphertext stays readable](0002-authenticated-encryption-for-iwstringcodec-aes.md) | Implemented 2026-11-16, amended the same day (version marker is the suffix `:HAL2`) | 2026-11-16 |
| 0003 | [Linkset data: a store per linkset, kept with its root in one compact format, travelling with the object](0003-linkset-data.md) | Accepted (and implemented: built and reviewed 2026-11-29; MySQL integration tests green) | 2026-11-29 |
| 0004 | [Rez origin: the rezzer's key and the start string, kept with the group](0004-rez-origin.md) | Accepted 2026-11-29 (owner: the runtime-only item id is accepted for 10.0); implemented and reviewed; the MySQL integration tests are run on the release candidate | 2026-11-29 |
| 0005 | [Inventory acquire time: the moment an item came to its prim, kept in a nullable column of `primitems`, in Thoosa and in the object XML](0005-inventory-acquire-time.md) | Accepted 2026-12-07 by the owner (a column, not a table; no time answers an empty string) | 2026-12-07 |
| 0006 | [Giving an object away needs its owner's consent, asked by the region in a dialog every viewer shows](0006-transfer-ownership-consent.md) | Accepted (not yet built: item B3 builds it) | 2026-12-07 |
| 0007 | [Reflection probes: the viewer's own extra parameter 0x90, kept with the other extra parameters, in an object XML element of its own, and carried through Thoosa and the region database](0007-reflection-probe-extra-parameter.md) | Accepted (2026-12-07, handoff brief 123 item B5) | 2026-12-07 |
| 0008 | [Sit flags and scripted sitting: the flags kept in the prim's existing server flags, and `llSitOnLink` under the viewers' own "force your avatar to sit" permission, granted by the avatar](0008-sit-flags-and-scripted-sitting.md) | Accepted (handoff brief 123 item B7) | 2026-12-08 |
| 0009 | [Game-controller input: the viewer's `GameControlData` over UDP, decoded by the region, delivered as `game_control` to the scripts the avatar granted `PERMISSION_GAME_CONTROL`](0009-game-controller-input.md) | Accepted (handoff brief 123 item B8; revised after the owner's review: input follows the keys through a crossing and a hold, the mode functions are in, proof viewer is a Firestorm `master` build) | 2026-12-08 |
| 0010 | [Damage and health: Second Life's damage system as documented; damage waits a moment for the target's own scripts, health belongs to the avatar and crosses with it, and damage is on where Second Life says it is](0010-damage-and-health.md) | Accepted (2026-12-08) | 2026-12-08 |
| 0011 | [The end of a one-shot keyframed motion: a stopped motion, stored as such, and a position outside the keyframes repaired in one place](0011-the-end-of-a-one-shot-keyframed-motion.md) | Accepted (2026-12-23) | 2026-12-23 |
