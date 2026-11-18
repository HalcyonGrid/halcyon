# PhysX-era design notes

These two files come from the PhysX engine this project was ported from
(`InWorldz/InWorldz.PhysxPhysics`, removed in brief 01 phase 8). They describe that
design, not the current one: read them for the reasoning behind the command queue, the
simulation thread and the meshing workarounds, which the port kept, and check anything
about PhysX itself (cooking, HACD, the controller manager) against the code and
`docs/physics/adr/`.

- `Overview.txt`: the engine's overview and design considerations.
- `Meshing Workarounds.txt`: shapes that broke PhysX's convex decomposition (HACD) and
  how the mesher avoided them. HACD is gone; the managed Ratcliff decomposer does that work
  now (ADR physics/0002).
