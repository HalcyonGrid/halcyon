# 0011. The ground is solid

- Status: Accepted and built
- Date: 2026-12-29

## Context

The terrain is a heightmap, and Jolt collides with it as a height field: a surface of two flat triangles for each 1 m cell, with nothing behind it. A triangle that overlaps a body pushes it out by the shortest way. For a body whose edge is about half its thickness deep in the surface, the shortest way out is by its top, so one triangle pushes it up while the next pushes it down, and a thin body is pushed through. Once it is wholly under the surface nothing meets it, and it falls until the region returns it to its owner. A 20 mm plate that slides down a gentle slope sinks an edge that far now and then (between one slide in fifteen and one in thirty, over tens of metres); so can the corner of any body that lands spinning, because Jolt's swept collision follows a body's movement and not its turning.

## Decision

**Below the terrain's surface is inside the ground, at any depth, and no body that collides with the ground is left there.** After each step the region looks at every awake physical object (`JoltPrim.KeepOutOfTheGround`), and one that is in the ground is put back on the surface.

- **The surface is the height field's own** (`TerrainSurface`): its triangles, with the heights as Jolt stored them. A height read between the heightmap's points in any other way is off by centimetres on a slope and would move bodies that are where they should be.
- **What counts as in the ground**: deeper than 0.75 of the body's inner radius (half the thickness of its thinnest part), measured along the ground's normal. That is the share of it Jolt lets a body move in one step without sweeping its shape ahead of it, so resting, rolling, sliding and landing are the contact solver's alone, and it is less than the whole, where a contact turns round. A body with any piece wholly under the surface is in the ground at any thickness.
- **The look is cheap, the test exact.** The body's box is held against the planes of the triangles under it, which gives a depth no point of the body exceeds. Only a body that may be too deep by that has its shape tested against the terrain.
- **It is put back by the least move** that leaves it 2 mm in contact, up or along the normal of the ground it is in, so it does not drop. Its velocity loses the part that goes into the ground and keeps the rest, and its spin is not changed: a plate goes on sliding.
- **What it does not touch**: objects that are not physical, volume detect objects (they do not collide with the ground), suspended and selected ones, and whatever is past the end of the terrain, 2 m outside the region. Those fall out of the world and are returned as before. A physical phantom does collide with the ground and is kept out of it.
- **An object that arrives from a neighbour is held to the same rule and nothing more**: in contact with the ground, as it was on the other side, it goes on from the pose it arrived with, and in the ground it is put on it. An object that is rezzed, loaded, made physical, reshaped or linked while it touches the ground still starts 0.1 m over it.
- Land that is raised over a physical object carries it up: the object is in the ground, and is put on it.

**A triangle of the terrain gives a contact only if it pushes the body off that triangle** (`JoltScene.PushesOffTheGround`): one whose direction is more than 84 degrees from the triangle's normal is refused. Such a contact pushes a plate down by its top, or back from the edge of the next triangle on the same slope, which stops it. Nothing real is lost: at an edge or a corner the direction out of the ground lies between the normals of the triangles that meet there, so one of them has it near its own normal and gives the contact. This takes away most of what the guarantee would have to repair; the guarantee does not rest on it.

**Two triangles that meet in one plane are one surface** (Jolt's `EnhancedInternalEdgeRemoval`, on the terrain's body). A body on one triangle also comes near the edges of its neighbours, and a contact with such an edge is not one with the ground's surface: it leans to the side, or stands under the front of a ball, where the ball's own turning runs down into it and is thrown back up. All the cells are cut along the same diagonal, so the pushes add up to one side. Jolt leaves out a contact with an edge or a corner of a triangle when the triangle beside it has given a contact already. Balls, boxes and cars then move on the terrain as they do on a flat prim.

## Consequences

- A physical object cannot be pushed, thrown or dropped into the ground, nor moved into it by a script's force or target.
- The look costs a step 0.2 to 1.0 ms for 1000 awake bodies, and 2 ms on steep short hills where some are being put back (`TheCostOfTheGroundAndOfTheSeasLift`, explicit; a first figure, from a busy machine). Sleeping bodies cost nothing. The rule for contacts costs up to 0.4 ms for as many bodies on a slope.
- A body that lands so hard, turning, that a corner is deeper than the limit is put back at once, and does not bounce from that corner.
- An avatar has its own rule (`JoltCharacter.CheckAvatarNotBelowGround`): every third frame, one whose middle is under the land's height is put over it.
- A thin plate with next to no friction (0.05) that comes to lie across a short, steep hollow can go on trembling there by some millimetres and stay awake: its corner touches two triangles that face each other, and Jolt takes now the one and now the other for the seam. With the friction of any of the stock materials it comes to rest.
