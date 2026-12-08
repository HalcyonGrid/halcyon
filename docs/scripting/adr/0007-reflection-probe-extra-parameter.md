# 0007. Reflection probes: the viewer's own extra parameter 0x90, kept with the other extra parameters, in an object XML element of its own, and carried through Thoosa and the region database in the extra parameters data

- Status: Accepted (2026-12-07, by the owner; handoff brief 123 item B5)
- Date: 2026-12-07
- Decided by: the owner, accepted 2026-12-07 (the design is the worker's)
- Builds on: 0047 (rolling upgrades within a major: a minor only adds, and an older region reads a new stored feature without harm and saves the object without it), the animated mesh mark (extra parameter 0x70) and the PBR materials (0x80), which already meet that rule
- Read with: [lsl-coverage.md](../../lsl-coverage.md), [upgrading.md](../../upgrading.md) (the 10.1 steps), [viewer-support.md](../../viewer-support.md)

## Context

A viewer that draws PBR materials has reflection probes: a prim becomes one when the build tool turns on its reflection probe setting, and the viewer then sends the prim's extra parameter **0x90** (`PARAMS_REFLECTION_PROBE` in the reference viewer, read at `indra/llprimitive/llprimitive.h` and `.cpp`): nine bytes, an ambiance and a clip distance as little-endian 32-bit floats, then one flag byte (1 a box volume, 2 draw dynamic objects such as avatars, 4 a mirror). A region that keeps no such parameter ignores the edit, so a probe a resident makes is gone at the next update and the build tool shows it off. Second Life's LSL has `PRIM_REFLECTION_PROBE` and three flag constants for the same thing (**Documented**: `[PRIM_REFLECTION_PROBE, integer enable, float ambiance, float clip_distance, integer flags]`, ambiance 0 to 100, clip distance 0 to 1024, a get answers the same four).

The region keeps a prim's other viewer parameters (flexible, light, sculpt, projection, the animated mesh mark, a face's PBR material) in the shape: written as the **extra parameters data** (a count byte, then for each parameter a 2-byte type, a 4-byte size and its data; at most 255 bytes whole), which the region database stores in the prim's `ExtraParams` column and the Thoosa snapshot carries as `ExtraParams` (member 3), and, for object XML, which has no such data, as elements of the shape. That data is what a viewer is sent in an object update.

## Decision

1. **A probe is kept as the viewer packs it**: the shape holds whether the prim is a probe, the ambiance, the clip distance and the flag byte; the extra parameters data gets the parameter 0x90 with its nine bytes **between the animated mesh mark and the PBR materials**, written **only when the prim is a probe**. A prim that is not one is stored and sent byte for byte as before. No database column, table or Thoosa member is added: the region database and Thoosa already carry the extra parameters data whole.
2. **Object XML** gets one element, `<ReflectionProbe>` with `Ambiance`, `ClipDistance` and `Flags`, written **after every other element** and only for a probe, so every existing element keeps its place. An element that is there, even empty, is a probe.
3. **Numbers are brought into the viewer's range from every source**: ambiance 0 to 100, clip distance 0 to 1024, and only the three flag bits kept; a number that is not a number is 0. A stored parameter longer than nine bytes is read from its first nine, a shorter one is no probe and is skipped by its own size, so the parameters after it are still read.
4. **A viewer's edit** (`ObjectExtraParams` of type 0x90) sets the probe, or takes it off when the parameter is not in use; a parameter in use with fewer than nine bytes changes nothing. It is accepted from whoever may edit the object, as every extra parameter is.
5. **Off keeps nothing**: a probe taken off has no numbers, because what is stored has none (the parameter is absent). A script's `FALSE` or a viewer's "not in use" is the same, so what a script reads after one is the same before and after a save.
6. **The 255 bytes**: a probe takes 15 of them (2 + 4 + 9). It is written before the materials, so when a prim carries every other parameter and many materials, the materials are cut from the highest face down as they already are, and a probe is never cut. A prim that carries every other parameter holds one PBR material fewer.
7. **LSL**: `PRIM_REFLECTION_PROBE` (44) with `PRIM_REFLECTION_PROBE_BOX` (1), `_DYNAMIC` (2) and `_MIRROR` (4), set on a prim or a link set and read as the four values; an avatar and a prim that is no probe answer off and zeros. **Any non-zero enable is on** (forgiving input), values are clamped as in point 3, and an incomplete rule sets nothing.
8. **Mixed versions** (ADR 0047 point 4): a region of 10.0.x reads the parameter without harm, as one it does not keep (its reader skips an unknown type by the size it declares, `ReadInExtraParamsBytes`, unchanged since 10.0.0), and **saves the object without it**, in the database, in the Thoosa stream and when it takes the object; the viewers on that region are not sent it. An archive's object XML with the new element loads in a 10.0.x region, which ignores an element it does not know. A viewer of the older region cannot make a probe there. The loss is listed in the release notes under "While regions of the previous minor still run". A script that uses the constants does not compile on a 10.0.x region.

## Consequences

- A probe a resident makes with the build tool, or a script makes, survives a restart, a crossing, a take and a copy, and every viewer in the region draws it.
- The stored form is the viewer's own wire form, in the data the region already stores: there is nothing to migrate and nothing to back-fill, and rolling back one minor loses the probes made on the newer one and nothing else.
- Second Life's `PRIM_REFLECTION_PROBE` parity is built, which is the owner's stated goal for scripting.

## Alternatives not taken

- **Delay the four constants** because an older region drops a probe it saves: not taken, because ADR 0047 point 4 decides that loss is accepted and listed for every new stored feature, and the same is true of the animated mesh mark and PBR materials.
- **A column or table of its own for the probe**: not taken; the extra parameters data already is the stored form of every viewer parameter, and a new column would make a region of 10.0.x lose it for no gain.
- **Keep the numbers of a probe that is off** (a script's `[PRIM_REFLECTION_PROBE, FALSE, 5.0, ...]` read back as 5.0): not taken, because the stored form could not hold them and a value that changes at the next save is worse than one that is zero from the start.
