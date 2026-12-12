# 0050. A standing rider crosses a border with its ride: entry is one question asked of the region that owns the ground, answered across a border from an in-memory copy of the neighbour's access data, and an avatar's own velocity crosses with it

- Status: Accepted (2026-12-08; questions answered by the owner the same day: the recommendations, for now)
- Date: 2026-12-08
- Decided by: the owner, on acceptance (handoff brief 63d stage B, brief 123 item A5; the owner's decisions of 2026-11-27 and 2026-11-28 below are binding, the design is the worker's)
- Refines: 0045 (point 5, what crosses with an object; point 2, where a provisional root may be; the context's reading of the viewer's one second), 0048 (point 11, which left riding standing to this record; point 12, for a standing rider whose viewer is late), ADR physics/0008 ("What a crossing needs": the fields and the seed it named are decided here)
- Read with: 0047 (a minor only adds: every field and the one new route below have a fallback), 0049 (a position past the edge takes the edge cell's zone), ADR physics/0005 (the terrain runs 2 m past every edge), 0022 (the target viewers)

## Context

### What 10.1 does today

An avatar that **sits** on a physical object crosses a border with it: the object's root position triggers the crossing, the sitters go right after the object, and the region entered seats them again ([ADR 0045](0045-region-crossings-move-authority-with-the-crossing.md) point 5, [ADR 0048](0048-a-slow-rider-never-holds-a-vehicle.md)). An avatar that **stands** on the same object does not. It is a separate body that crosses by its own position, two frames ahead of where it is (`ScenePresence.CheckForBorderCrossing`), and the object crosses by its root's position (`SceneObjectGroup.TestForAndBeginCrossing`). The two crossings are not tied together.

Measured on the harness (stage A of brief 63d, [crossings.md](../crossings.md#riding-a-platform-across-a-border-handoff-brief-63d-stage-a), a 2 m box moved by `llMoveToTarget` at 2 m/s):

- **Seated:** 12 of 12 crossings clean. The owner's "short jerk" is a dip of the platform's speed while its script is stopped for the crossing: the move target, which the script sets ten times a second, stands still for 2 to 162 ms and the platform's motor pulls towards a target that no longer moves. The last update from the region left can also carry a velocity taken at the suspend that is not the platform's.
- **Standing:** 2 of 6 crossings clean. In the others the avatar was left at the line, fell, or crossed on its own ahead of the platform. Whichever body crosses first arrives without the other: an avatar that arrives first has no deck in the region entered, and a deck that leaves first takes the floor from under the avatar.
- **Stops dead.** The region entered starts an arriving avatar's character with its whole velocity as the walk command (`JoltCharacter`'s constructor: `_vTarget = initialVelocity`). The first move the controls give replaces it. So everything that was not the command ends at the line: a push, a fall's speed, a jump's rise, the speed of a deck. ADR physics/0008 named the seed that would keep it ("What a crossing needs") and left the wire to this record; the seed is not built.

### The owner's decisions (2026-11-27 and 2026-11-28, binding)

1. **Entry rules come first.** No design may let an avatar into a region or a parcel it may not enter.
2. **A refused rider is left behind.** A rider whom the neighbour would refuse, by a region rule or a parcel rule, does not ride along. Its own position rule applies and it is bounced at the line, as a walker is today. The ride goes on without it. One standing rider never refuses the whole ride.
3. **The neighbour is asked from a copy.** Each region keeps, in memory, a copy of the access data of its eight neighbours, the diagonal ones included: a full snapshot at boot and whenever a neighbour comes up, a push on every change. The region left decides from the copy, with no round trip at the line.
4. **The copy is advisory.** The region entered stays the gate. A stale copy can never let anyone in.
5. **The copy is never stored.** The lists name people.
6. **Seated riders keep today's rules.**
7. The owner's provisional answer to "should a standing rider cross with its ride, as a sitter does?" was: "I think I agree with you but I wonder if that introduces more odd edge cases." This record settles the edge cases.

Also binding: regions are 256 m and are all run by the grid's owner, so a region is trusted and the grid key is enough between them; physics follows real SI; no part of a design may assume one region per process, or that a region and its simulation are the same thing; the avatar as a fully dynamic body (handoff brief 108) is held for a later release.

### What the entry checks read today (read in the code, not run)

Every input of `Scene.AuthorizeUserInRegion`, `Scene.AuthorizeUserInParcel`, `Scene.TestBelowHeightLimit` and `LandObject.DenyParcelAccess`, and where the copy of point 4 gets it:

| Input | Read by | In the copy |
| --- | --- | --- |
| `[Startup] StrictAccessControl` (off: every region check passes) | `AuthorizeUserInRegion` | Copied |
| The avatar's god level (`Permissions.IsGod`, `IsGodUser`, a presence's `GodLevel`) | `AuthorizeUserInRegion`, `LandObject.AllowAccessEstatewide` | Not used. It depends on the owning region's own permission settings, so the copy never allows on it; the estate's owner and managers and the master avatar are copied and allowed by name |
| The count of root avatars against the simulator's limit and the region's agent limit | `AuthorizeUserInRegion` | Not copied: it changes every second. The gate decides; a refusal is remembered (point 7) |
| The region's blacklist (`IsBlacklistedUser`) | `AuthorizeUserInRegion` | Copied (ids) |
| The estate's ban list (`EstateSettings.IsBanned`) | `AuthorizeUserInRegion` | Copied (ids) |
| The login check of the modules (`TriggerOnAuthorizeUser`) | `AuthorizeUserInRegion`, only at a login | Not copied: no crossing runs it |
| The region's product access (`ProductAccess`, `ProductAccessAllowed`) | `AuthorizeUserInRegion` | Copied |
| The avatar's account class (the profile's `CustomType`, `UserHasProductAccess`) | `AuthorizeUserInRegion` | The avatar's own fact: the holder reads the same profile |
| `EstateSettings.PublicAccess` | `AuthorizeUserInRegion` | Copied |
| The estate's owner, managers and access list (`EstateSettings.HasAccess`) | `AuthorizeUserInRegion`, `AllowAccessEstatewide` | Copied (ids) |
| The estate's groups (`EstateGroups`) | `AuthorizeUserInRegion` | Copied (ids) |
| The avatar's groups (`FastConfirmGroupMember`) | `AuthorizeUserInRegion`, `LandObject.isRestrictedFromLand` | The avatar's own fact: the holder has its client's groups and the same groups service |
| The master avatar (`MasterAvatarAssignedUUID`) | `AllowAccessEstatewide` | Copied |
| The estate owner's partner (`IsEstateOwnerPartner`, from the owner's profile) | `AllowAccessEstatewide` | Copied as one id, read when the snapshot is made |
| The permission module's bypass (`BypassPermissions`) | `isBannedFromLand`, `isRestrictedFromLand`, `AllowAccessEstatewide` | Copied |
| Which parcel owns the 4 m cell | `LandManagementModule.GetLandObject` | Copied, for the band of point 4 |
| The parcel's owner, its group, whether it is group-owned | `isBannedFromLand`, `isRestrictedFromLand` | Copied |
| The parcel's flags `UseAccessList` and `UseAccessGroup` | `isRestrictedFromLand` | Copied. No other flag is read: `UseBanList`, `UsePassList`, `DenyAnonymous` and `DenyAgeUnverified` are stored and never tested (see "Found in passing") |
| The parcel's access entries and ban entries | `isBannedFromLand`, `isRestrictedFromLand` | Copied as ids, with no times: an entry's time is not read by either check, and the store keeps none |
| Whether the avatar is a bot, and its owner (both are tested) | `DenyParcelAccess` | The avatar's own fact. A bot does not ride along (point 2) |
| The ground height at the position (`Heightmap.CalculateHeightAt`) | `TestBelowHeightLimit` | Copied as the highest ground of each cell of the band, so the copy refuses a little more than the owner near a slope and never less |
| The ban heights (5000 m above the ground for a ban, 50 m for an access list) | `TestBelowHeightLimit` through `LandChannel.GetBanHeight` | Not copied: constants of the build |

Two facts about today's gate (`Scene.IncomingChildAgentDataUpdate2`) that this record changes:

- The parcel check is made at the arriving position, and `GetLandObject(float, float)` returns no parcel for a position outside 0 to 256. `AuthorizeUserInParcel` with no parcel allows. An avatar sent across at x = -0.5 enters with no parcel check.
- A seated arrival gets no parcel check at the gate. With `StrictAccessControl` on (the default) the object's own check (`AuthorizeUserObject`) has tested every sitter at the object's position before; with it off only the region check applies. This stays (decision 6).

### What the viewer does with an avatar outside its region (Documented: read in Firestorm's source, `indra/newview/`, 2026-12-08; nothing copied, nothing run; other viewers not read)

- **The region.** The viewer's agent belongs to the region the simulator last told it (`LLAgent`); nothing moves it to another region because its position left 0 to 256. `LLAgent::setPositionAgent` tests only that the position is finite.
- **The motion past the edge.** `LLViewerObject::interpolateLinearMotion` in `llviewerobject.cpp` has a "predicted region crossing" path for any object, the viewer's own avatar included (`LLVOAvatar::idleUpdate` calls the same update). Past the edge it goes on extrapolating where `LLWorld::clipToVisibleRegions` finds a region the viewer knows, and stops the motion where there is none. The one-second limit on that path applies only with the preference "Stop when error gets too large" (`FSExperimentalRegionCrossingMovementFix` = 1); the default is 0, "Unlimited". Firestorm also restarts that clock at every update of the object. Its own tighter limit (`fsregioncross.cpp`) is for a moving object with a sitter only.
- **The updates.** The 16-bit position forms of an object update span from half a region before the origin to half a region past the far edge, so a position 4 m outside is carried exactly.
- **The camera** follows the agent's global position (`llagentcamera.cpp`) and is limited by distance from it, not by the region.
- **The minimap** draws the viewer's own dot from the agent's global position (`llnetmap.cpp`), and other avatars from their objects' global positions first and from each region's coarse locations second (`LLWorld::getAvatars`). A coarse location is one byte an axis.

So Firestorm shows its own avatar up to some metres outside its region, on a deck, without a rule of its own getting in the way. This is the same state a sitter on a long vehicle is in today.

### What Second Life does (levels as marked)

- **Documented** ([Region crossing](https://wiki.secondlife.com/wiki/Region_crossing) on the Second Life wiki): "For avatars on vehicles, the center point of the root prim of the vehicle triggers the crossing", once it is one metre past the boundary; several avatars on one vehicle are "not well understood at this time" and tend "to be unreliable".
- **Not documented, so not known:** what Second Life does with an avatar that stands on a moving object at a border, with a ban line at a crossing, or with an avatar's velocity at a crossing. No claim is made here about any of them.

## Decision

A standing rider crosses with its ride. The points below say what a ride is, who may ride along, how the neighbour is asked, what happens to everyone who may not, and what crosses with any avatar. Entry is point 3 and comes before the mechanism because every later point uses it.

### 1. A standing rider crosses with its ride

While an avatar rides a physical object, its own position does not cross it. The ride's crossing does: right after the object, as a sitter goes, keeping its place on the deck. The region entered starts it standing on the ride at once, with its momentum. When the ride ends, the avatar's own position rule applies again at once.

The two other ways were weighed and are not taken (see "Alternatives"): each body crossing on its own with more state carried, and a copy of the ridden object in the neighbour.

### 2. What riding is, for a crossing

- **The ride is physics's ride** (ADR physics/0008): the avatar's floor is a physical, non-phantom prim large enough to carry it. For a crossing the ride is the **link set** of that prim. A rider on a child prim rides the link set.
- **One level.** A ride on a ride: the avatar's ride is the object its feet are on. That object crosses by its own root, as any object does; an object standing on another object does not cross with it. This stays as it is (a named limit: cargo on a deck crosses on its own).
- **A jump on deck does not end the ride.** An avatar in the air that last stood on the ride still rides it, for up to 1.5 s (`RideAlong.AirGrace`), while it is over the ride's bounding box and has touched nothing else. Without this a jump near the line would send the jumper into a region where its deck is not. Off the side of the deck, the ride ends at once.
- **The end.** The ride ends when the avatar stands on anything else, sits, flies, is no longer over the ride, or the ride stops being physical or is deleted. From that step the avatar crosses by its own position.
- **Bots** do not ride along. A bot never crosses on foot today (`CheckForBorderCrossing` returns for one), and this record does not add it.
- **Not one process, not one simulation.** The ride-along is a relation between an avatar and a body of the same physics scene, whichever host runs it. Every question about another region's ground goes through point 3 by the region's handle. No region reads another region's land or scene directly, even when both are in one process.

### 3. One question for every access decision: may avatar X occupy global position P?

One function answers it (`MayOccupy`), and every check this record adds or repairs calls it. It never asks "which parcel is at my local position", which finds nothing past the edge.

- **P is in this region:** today's checks, with their authority: the region's rules where the avatar is entering, the parcel's rules and the ban height at P.
- **P is in a neighbour, and this region holds a current copy of that neighbour** (point 4): the same rules evaluated on the copy: the region's rules, the rules of the parcel that owns P's cell, the ban height from the cell's ground. The answer is advisory.
- **Anything else** (no region there, a region that sends no copy, a copy that has expired, P deeper into the neighbour than the copy's band): refused.

**The gate is repaired.** At `IncomingChildAgentDataUpdate2` the parcel check of an arriving avatar on foot is made at its position **clamped into the region**, the edge parcel, for every crossing whether it rides or walks. An avatar banned from the edge parcel is refused there. An arriving rider whose position is behind the line (it stands on the stern, still over the region left) is also asked of the copy of that region; it was just allowed there, so this refuses only when the two disagree. The region check is unchanged.

**What is not covered, stated plainly.** For the strip a rider occupies past the edge before its ride's crossing, the copy is the only check, and the copy is advisory. This is bounded three ways: by the reach of point 5 (4 m), by how stale a copy may be (point 4: a lost push is recovered within 10 s), and by the gate, which the rider passes within seconds when the ride's root crosses. (That third bound held only for a ride that crosses; the note of 2026-12-11, "the bound in time", gives the bound the code now keeps.) A seated rider ahead of its vehicle's root is over the same strip today with no check at all; that is question 2 for the owner.

### 4. The copy of a neighbour's access data

**What it holds.** Each region makes, for each of its eight neighbours, a snapshot of the **band** that faces that neighbour: the cells within the reach of the shared edge (a strip one cell deep and 64 long for a side neighbour, one cell for a diagonal one, at a reach of 4 m). The snapshot holds exactly the rows marked "Copied" in the table above:

- for the region: `StrictAccessControl`, the permission bypass, the product access, `PublicAccess`, the estate's owner, managers, access list, groups and ban list, the estate owner's partner, the master avatar, the region's blacklist;
- for each cell of the band: the parcel that owns it and the highest ground in it;
- for each parcel that owns a cell of the band: its owner, its group, whether it is group-owned, the two flags, its access ids and its ban ids.

A parcel that touches no cell of the band is not in the snapshot. A neighbour gets the lists of the parcels on its side of the region and no others.

**When it moves.**

- **A push of the whole snapshot** to the neighbours it concerns: when the region comes up, when a neighbour comes up or comes back (`SurroundingRegionManager.OnNeighborStateChange`), and on every change of anything in it: a parcel created, joined, split, sold, deeded or reclaimed in the band; its flags, group, access or ban list changed; the estate's lists or settings changed; the blacklist changed; the highest ground of a band cell changed. Changes are gathered for at most one second, so terraforming sends one push a second, not one a stroke. A push is the whole snapshot, never a difference: it is small, and nothing can be applied twice or out of step.
- **A version check by the holder** every 10 s (`AccessCopy.CheckSeconds`): it sends the version it has; the owner answers "the same" with no body, or the current snapshot. This recovers a lost push and tells the holder its copy is current.
- **Expiry.** A copy not confirmed for 30 s (`AccessCopy.ExpirySeconds`), or whose region is reported down, is dropped. With no copy the answer is "refused", so nobody rides along towards that region; entry itself is never decided by the copy, so nothing is let in or kept out by an expiry.

**The version.** A snapshot carries the time its region started and a sequence number that only rises. A push older than the copy held is dropped. A push from a later start replaces the copy. The answer to the holder's own version check is always taken: it is the owner's state at that moment by construction.

**How stale it may be, and what each direction does.**

| The copy says | The gate says | What happens | For how long |
| --- | --- | --- | --- |
| Allowed | Refused | The rider goes with the ride and is refused at the gate: it is left behind, put back inside the region left, and the ride goes on (point 7) | Until the push arrives; at most 10 s if it was lost |
| Refused | Would allow | No ride-along. The rider's own position rule applies; the gate lets it in on foot | The same |
| No copy | Either | No ride-along. Each crosses by its own position, as in 10.0 | Until the next snapshot |

Both directions are tested: a ban added in the neighbour with the push held back, and a ban lifted with the push held back.

**The channel.** The existing grid-key channel between regions, one new route beside the neighbour routes (`/region2/access`: a `PUT` for the push, a `GET` for the version check), a protobuf body (`AccessCopyMessage`), and the checks every such route has: the grid key in the headers, the body read under a named bound (`InterregionBounds.AccessCopyBytes`, 1 MiB), the sender resolved through `RegisteredRegions` and required to be one of the eight neighbours, the rate limited. A snapshot over the bound is not sent and is logged; that neighbour then has no copy. The worst case is about 0.6 MiB: 64 parcels of 600 ids each and the estate's lists.

**Held in memory, never stored** (decision 5). It is not written to the database, to the shared store or to a log; a region that restarts asks again.

**What else may read the copy.** Nothing in this record. Uses seen and not built: showing a walker the neighbour's ban line before the line; refusing an object's crossing before it is sent; policing a seated rider past the line (question 2).

### 5. The reach: 4 m

A riding avatar may be up to **4 m outside the region that holds it** (`RideAlong.Reach`, one land cell). The copy's band is as deep as the reach.

- **Ahead of the root:** a rider up to 4 m past the line, on a ride whose root is still inside, rides along if `MayOccupy` allows its position.
- **Behind the root:** when the ride's root crosses, a rider within 4 m behind the line goes with it and is up to 4 m outside the region entered until the deck has carried it in.

**Why 4 m and not the whole ride.** Everything that asks "who is on this land" goes by the region that holds the avatar: a parcel owner's eject and freeze, the neighbour's sensors and `llGetAgentList`, the parcel's settings and its privacy zone, the coarse locations. For as long as a rider is past the edge, the land under it cannot reach it by any of these; only its entry was asked. One cell is the grain land already has, so the error is no larger than a ban line's. The viewer does not set the number (Firestorm would show far more), and neither does the terrain margin (below). Widening the reach later is one constant and a deeper band, and is something a minor may do; narrowing it would take a behaviour away. So the first release takes the narrow one. This is question 1.

**What a long ship does.** It crosses, as today, when its root does. Its seated riders cross with it whatever its length. Its standing riders within 4 m either side of the line through the root at that moment cross with it. A standing rider further fore reaches the line before the root: its own position crosses it, on foot, into a region where the deck is not yet, as today. A standing rider further aft is left when the deck goes, as today. A platform up to 8 m long with its root at its middle carries everyone on it.

**The 2 m terrain margin.** The margin of ADR physics/0005 is the region's own edge heights repeated outward, not the neighbour's ground, and there is nothing beyond 2 m. It does not bound the reach: a rider past the edge stands on the deck, not on terrain. A rider that steps off the deck out there stops riding in that step (point 2), is outside the region by its own position, and crosses at once; every refusal puts it back inside (point 7). It never walks on the margin.

### 6. The crossing

**In the region left, when the ride's crossing begins** (`Scene.CrossPrimGroupIntoNewRegion`, after its checks pass):

1. The riders are found: every avatar that rides this link set (point 2).
2. A rider goes along when all of this holds: it is within the reach of the line; `MayOccupy` allows its position; the copy of the region entered allows it into that region at the edge cell it will come in over; it is not a bot; it can leave now (it is not in a transit of its own, `CanExitRegion`, its connections established). A rider for whom any of it fails is **not taken**; the ride never waits for it and is never refused for it.
3. Each rider taken has its place recorded in the ride root's frame, and its velocities (point 9), **before** anything is suspended. Then it is suspended in the same physics step that takes the ride out of the scene. Nobody stands for a moment on a deck that is gone, and nothing walks on a ride that is suspended.
4. Each rider taken gets a transit of its own that waits for the object's result, as a sitter's does, and then sends the avatar: an ordinary avatar crossing (the authority epoch, the forwarded controls and the commit rule of ADR 0045 apply unchanged) with four more fields (point 11). It is not seated: `SatOnGroup` stays empty.

**In the region entered:**

1. The gate: the region check, and the parcel check of point 3. A refused rider is answered as any refused avatar.
2. The avatar becomes a provisional root (ADR 0045 point 2) **on its ride**: at the ride's pose now, times the recorded place. The place must lie within the ride's bounding box grown by 2 m; one that does not is ignored and the avatar arrives as a walker. Its character starts with its own velocity relative to the deck (point 9) and rides from its first step.
3. A provisional root is kept inside the region today so that it starts no second crossing. A riding one is kept **on its ride within the reach** instead: the clamps of `BeginProvisionalRoot`, of the heartbeat for a provisional avatar and of `MakeRootAgent`'s takeover are not applied to its X and Y while it rides. `MakeRootAgent`'s emergency position (128, 128, 128) stays for a position that is not a number or is beyond the reach.
4. **The ride is not there** (deleted, no longer physical, already gone on): the avatar arrives as a walker does, at its own position moved on by the time since the message, clamped into the region, with its whole velocity. It falls from where the deck was.

### 7. Refusals: who is left where

| What is refused | What happens |
| --- | --- |
| **The ride**, before it is sent (the precheck, no neighbour, the edge of the world, return at the edge, a sitter who cannot leave) | Nothing was suspended. The ride is put back inside and its standing riders are moved by the same displacement in the same step: they stay on deck. No rider's crossing starts |
| **The ride**, by the region entered (the object refused, a banned parcel for the object, a seated rider without access under `StrictAccessControl`) | No rider's message is sent: each waits for the object's result. The ride and the riders are resumed and put back as in the row above |
| **A rider, by the copy** (before the ride's crossing, or at it) | It does not ride along. Its own position rule applies from that step: once its own position is past the line it attempts the crossing as a walker and the gate answers. Refused, it is bounced back inside as a walker is today, and the deck moves on from under it |
| **A rider, by the gate**, after the ride has gone | It is left behind: resumed, put inside the edge of the region left at the point nearest to where it stood, its own velocity dropped (point 9). The region left remembers the refusal for that avatar and that neighbour for 10 s (`AccessCopy.RefusalMemorySeconds`) or until the copy's next version, and gives it no ride-along meanwhile. This covers what the copy cannot hold, the agent limits above all |
| **A rider that cannot leave** (in a transit, connections not established) | Not taken. It stays a root where it is; the deck leaves |
| **A rider past the edge when its permission ends** (a ban pushed, the copy expired, the neighbour gone down) | The ride-along ends in that step. Its own position is outside: it attempts the crossing as a walker. Refused, or with no region there, it is put back inside as today |

A rider left behind inside the region left keeps its own world velocity when the deck leaves from under it, as a body does; a rider put back from outside loses it, because the move back is not a motion.

### 8. Mixed riders, and the lock

- **Several standing, several seated.** Seated riders are unchanged: they cross with the object, a sitter without access refuses the object under `StrictAccessControl`, and a sitter who cannot leave holds the ride back with everyone on it. Standing riders are decided one by one and never refuse or hold the ride.
- **One rider in its own crossing when the ride crosses.** An avatar has one transit at a time (`AvatarTransitController.TryBeginTransit`); that lock decides, and the first wins. A rider already crossing on its own is not taken. Its message carries the ride fields all the same (they are filled whenever it rides), so if the ride is in the region entered when it arrives it is put on it; if not, it is a walker (point 6). A ride-along that holds the lock makes the avatar's own border check return, as any transit does.
- **Under the ride-along, the avatar's own border check does not fire.** That is the whole change to `CheckForBorderCrossing`: a root whose predicted position is outside starts no crossing while it rides, is within the reach, and `MayOccupy` allows the predicted position.

### 9. What a crossing carries for any avatar: its own velocity

This is for every avatar that crosses on foot, flying, falling or riding, not only for riders.

- **Carried.** Besides the velocity it carries today (field 6, unchanged, the whole velocity), the avatar's message carries its **own velocity** in the world frame: everything that is not the command of the controls, which is the push, the fall, the jump's rise, the carried run and the speed of the floor it rides. It also carries the **floor's velocity**: the share of the own velocity that belongs to a riding floor, whether the avatar stands on it or took it into the air at a take-off.
- **Seeded.** The region entered starts the character with the command as the whole velocity less the own velocity, and with the own velocity as its own: the horizontal and upward part as the carried velocity, the downward part as the fall. On its ride, the own velocity is seeded less the floor's, because the deck gives that part each step. Off a ride, the whole own velocity is seeded and the floor's share is remembered as taken from a floor, so that landing on a riding floor does not count it twice. `JoltScene.AddAvatar` gains the two arguments. The command, its ramp, flying, always-run, a constant force and a ground sit cross already.
- **Absent.** With neither field the seed is today's: the command is the whole velocity and the own velocity is nothing. A zero and an absent field mean the same.
- **A refused crossing drops the own velocity.** The rollback of a refused crossing on foot moves the avatar back from the line; it is a relocation, and a kept velocity would run it into the same refusal each second. It is dropped there, as the bounce at the edge of the world drops it today. ADR physics/0008 left this to this record.
- **Measured before and after** in the crossing harness: a pushed avatar, a falling one and a jumping one across the line.

### 10. A rider outside 0 to 256: every place that reads its position

| Place | Today, outside | Decided |
| --- | --- | --- |
| The avatar's own border check | Starts a crossing | Does not, under the ride-along (point 8) |
| The per-move parcel and ban check (`ScenePresence`'s position path) and `SetAgentPositionInfo` | No parcel found, no check | `MayOccupy` at the real position. Refused: the ride-along ends (point 7) |
| The gate's parcel check | No parcel found, allowed | The edge parcel (point 3) |
| The provisional root's clamps, `MakeRootAgent`, `ForceAgentPositionInRegion` | Forced inside; (128, 128, 128) in an emergency | Not applied in X and Y to an avatar riding within the reach (point 6) |
| Parcel entry, the parcel's properties and its ban lines for the viewer | None for the neighbour's parcel | The edge parcel of the region that holds it, as its privacy zone already is ([ADR 0049](0049-a-closed-parcel-hides-its-avatars-and-the-avatar-sound-options-are-obeyed.md) point 1). The neighbour's parcel sends no entry event for it. A named limit |
| The privacy zone | The edge cell's | Unchanged |
| `llGetPos` in an attachment, `llDetectedPos`, `OBJECT_POS`, sensors | Outside values for a sitter on a long vehicle only | Up to 4 m outside for a standing rider too. Script-visible: a compatibility row. `llGetRegionCorner` plus the position is still the true global position |
| Land queries of a script from a position outside (`llGround`, `llGetParcelDetails`, `llOverMyLand`) | Not read for this record | The edge cell of the region that holds the avatar. Stage C reads each and tests it |
| Sensors, `llGetAgentList`, eject and freeze | By the region that holds the avatar | Unchanged. The neighbour's do not find the rider until it has crossed: the reason for the reach (point 5) |
| Chat | By distance, relayed across the border | Unchanged |
| The coarse location for the minimap | A byte cast without a clamp: it wraps to the far side | Clamped to 0 to 255 |
| The terrain | The region's own edge heights to 2 m out, then nothing | Never stood on (point 5) |
| A logout while outside | Not read for this record | The stored position is clamped into the region that held it |
| A teleport while outside | Leaves from where it is | Unchanged; the ride-along ends when the transit takes the lock |
| The holding region restarts | Its roots are sent away | Unchanged; any position stored is clamped |
| The neighbour restarts or goes down | Does not arise | The copy is dropped at once; the ride-along ends (point 7) |
| The viewer | Shows it (see the context) | Stage C measures the gap between a rider's updates while it is outside. If a viewer with "Stop when error gets too large" shows it stopping on a moving deck, the region sends a riding avatar outside its region an update at least ten times a second |

### 11. The wire, and a grid with regions of both minors (ADR 0047)

Optional fields of the avatar's message (`AgentPutMessage`, highest today 44):

| Field | Name | Holds |
| --- | --- | --- |
| 45 | `StandingOnGroup` | The id of the link set the avatar rides; empty when it rides nothing |
| 46 | `StandingOffset` | Its place in the frame of the ride's root |
| 47 | `OwnVelocity` | Its own velocity, world frame (point 9) |
| 48 | `FloorVelocity` | The riding floor's share of it, world frame |

The object's message and the held rider's entry get no new field: a held standing rider's ride fields are in the avatar state the entry already carries (point 12). One new route, `/region2/access`, with its message and its bound (point 4).

| | What happens |
| --- | --- |
| **10.1 next to 10.1** | Everything above |
| **A 10.1 region, a 10.0.x neighbour** | The neighbour has no `/region2/access` and answers 404: the 10.1 region holds no copy of it, sends it none until it comes up again, and gives no ride-along towards it. Ride and rider cross by their own positions, as in 10.0. Fields 45 to 48 are sent and ignored: the avatar's own velocity ends at the line, as in 10.0 |
| **A 10.0.x region, a 10.1 neighbour** | Its avatars arrive with no new field: today's seed. Its standing riders arrive on their own, as in 10.0. The repaired gate applies to them |

The fields and the route are additions with a fallback each, which a minor may make. The changed behaviours need rows in [compatibility.md](../compatibility.md), each cited in the upgrade guide. Seen from here they are the next seven, **provisional until stage C writes them** (the highest today is 208):

| Row | What |
| --- | --- |
| 209 | A standing avatar crosses a border with the physical object it stands on; one that may not enter is left behind |
| 210 | A standing rider may be up to 4 m outside its region: positions a script reads, and the minimap's clamp |
| 211 | An avatar's own velocity crosses a border; a refused crossing drops it |
| 212 | Wire: `AgentPutMessage` fields 45 to 48 |
| 213 | Wire: the route `/region2/access`, its message and its bound |
| 214 | Entry: an avatar arriving at a position outside 0 to 256 is checked against the edge parcel (it was not checked) |
| 215 | `llMoveToTarget`: the target is carried on through the script's stop at a crossing (point 13; only if it is kept) |

### 12. A rider whose viewer is late (ADR 0048 points 11 and 12)

ADR 0048 keeps an avatar whose viewer has not arrived as a provisional root or a held avatar, and its point 12 passes such an avatar on foot on to the next region. For one that stands on a ride:

- **Its ride crosses on, and its crossing is committed:** it goes with the ride by point 12's own call, sent right after the object, with fields 45 to 48 in the avatar state that call already carries. The region entered places it on the ride by point 6 and holds it as point 12 says. The checks of point 6 item 2 apply to it; the gate applies to it.
- **Not committed:** it stays, kept inside as today, and the deck leaves.
- **Refused:** it stays where ADR 0048 leaves a held avatar that is not taken. The ride is never refused or held for it.

This is the last stage of the build and can be left out of a release without changing anything above.

### 13. The seated jerk

It is explained (see the context), and stage C tries the two repairs:

- The last update of the object from the region left is not sent with the velocity read at the suspend.
- From the object's suspend until its script's first call in the region entered, and for at most 0.5 s, a move target is carried on at the rate it was last moving at (from the script's last two calls, when they were under 0.3 s apart). The script's next call ends it. Nothing changes outside a crossing.

The second changes what an LSL function does and is question 3. It is kept only if the measured dip of the platform's speed at the border falls; if it does not, the jerk stays explained, not hidden: no guard is loosened for it.

### 14. The geometry

- **A corner.** The ride goes to the region its root enters, as today. A rider near the corner may be over a third region; `MayOccupy` is answered from the copy of whichever region owns that position, and every region holds all eight.
- **A child prim.** The ride is the link set (point 2); the place is recorded in the root's frame.
- **A ride on a ride.** One level (point 2).
- **The ride turns while it crosses.** The place is in the ride's frame, so it follows the turn: the avatar arrives where it stood on the deck. The avatar's facing stays its viewer's. The own velocity is carried in the world frame and seeded relative to the deck's velocity at the avatar's feet when it arrives, spin included.

### 15. Under a fully dynamic avatar body (handoff brief 108, held)

Nothing here depends on it. With it, the own velocity would be the body's own state and fields 47 and 48 would carry it without the split into command and momentum; the ride would be friction on a deck, not a rule, so "what the avatar rides" would be read from the contact. The place on the deck, the reach, `MayOccupy`, the copy and the refusals would stay as they are.

**Note, 2026-12-08 (stage C1 built; rows 218 and 219).** Own velocity is carried in optional fields 47 and 48, omitted when zero. No presence bit is needed: the reported velocity (field 6) already includes a riding floor's speed (measured on a 5 m/s deck), so the receiver's command is field 6 less own. In the air with a key held, what the key gave is sent as the key's. Not yet changed: `SendAvatarState.ArmRollback` and `MakeRootAgent` after a rollback still seed the whole velocity as the command.

**Note, 2026-12-09 (stage C2 built; row 222).** The copy is plain data and is evaluated by one pure function that mirrors the owner's checks in the owner's order; it is never more permissive than the owner. Three places where it differs on purpose: the permission bypass, copied, also passes the region check, as the owner's god test does under a bypass (a god level read from an account is never used); a band cell with no parcel is refused, where the owner reads "no parcel" as allowed; and a null-key owner's partner is never allowed. The arrival gate now checks an avatar on foot at its position clamped into the region, so a parcel at the edge keeps out an avatar that arrives just past the line. Nothing outside the tests calls `MayOccupy` yet; the copy does not move between regions until stage C3.

**Note, 2026-12-09 (stage C3 built; rows 223 to 226).** Ids travel as 16-byte blocks with one expiry time per entry; the worst case (64 parcels, 300 timed passes and 300 bans each) measures 810,279 bytes, not 0.6 MiB, still under the 1 MiB bound; an edge of one parcel is 378 bytes. A 404 to either the push or the check marks the neighbour as having no route, and nothing more is sent to it until its up message. The sequence is the region's, not one per neighbour. The first change is pushed at once, then at most one push a second. A god's force-owner of a parcel used to change it in place without storing or announcing it; it now goes through the land module's normal update like every other edit, so the neighbours' copies hear of it.

**Note, 2026-12-09 (stage C4 built; rows 233 to 236).** The ride is the root of the link set the character's last move rode (`RideRootUuid`), kept 1.5 s in the air while over the deck's x/y box. A rider put on its ride is carried from its second physics step, not its first: on a deck at 8 m/s it settles 0.12 to 0.24 m behind its place and stays there; carrying it from the first step would change the riding model, which is not this ADR's. `llGetParcelDetails` clamps x and y into the region at any distance, as the Second Life wiki page for the function states ("Both x and y components of pos are clamped to the range [0.0, 256.0]"); `llOverMyLand` uses the edge parcel for an object within 4 m outside. The ban line is looked up about the position clamped into the region, the coarse location is clamped, and the position stored at a logout is clamped. A rider outside that is refused (a ban, no copy, beyond the reach) has its ride-along ended and is brought inside by today's rules.

**Note, 2026-12-09 (stage C5 built; rows 246 to 248).** Riders are recorded when the ride's crossing starts, not when the object is built for its message, because the suspend is one physics command with the ride's. A rider the gate refuses while outside the region is moved to a clamp of 1 to 255. The refusal memory is keyed by the avatar and the neighbour and cleared by the copy's next version. A rider's transit is an ordinary avatar transit that waits for the object's result. Not yet met: in the viewer harness the standing rider leaves the deck at the platform's start, 30 m or more before the border (48 of 48 crossings at 2, 10 and 20 m/s; 7 of 10 on the build before this stage), so no clean baseline exists and the standing guards stay explicit until the rider stays on its deck.

**Note, 2026-12-09 (item A5, the rider that left the deck).** The harness's rider that left the deck at the platform's start was standing on the platform of an earlier session (left at the home), or never got onto the deck; the ride model carries a standing avatar on a script-driven deck at 2, 10 and 20 m/s from the first move. With the fixture corrected the rider stays on the deck to the border at all three speeds and crosses with its ride at 2 m/s. At 10 and 20 m/s it arrives 0.1 m above the deck with no velocity and the deck, resumed, is gone before it lands: that is the arrival's clearance (point 10), open. See docs/crossings.md, "Why the standing rider was left behind".

**Note, 2026-12-09 (the arrival; row 234 corrected).** The arrival is put in contact with the deck (the least lift that clears the overlap, 0.5 mm margin, not the character's 0.1 m push) and is given its ride when it is made, so its first move already carries it; the riding rule is unchanged. The immediate velocity match in that first move is a measure for the kinematic avatar: the owner (2026-12-09) notes it will not be the expected behaviour once the avatar is a physical body, where contact with the deck is to carry it; it is kept in one named block. The acceptance is met at 2 m/s (15 of 15 within 0.14 m of its place). At 10 and 20 m/s it is not: the ride model carries a character on the deck's velocity as of its last move, and the deck stops about 0.1 s at the border and restarts at full speed, so the rider ends 0.5 to 0.7 m behind its place (10 m/s) or falls off (20 m/s, 7 of 16 clean). No arrival change can fix that; the 10 and 20 m/s standing guards stay explicit until one of: carrying by the deck's displacement between moves, reading the deck's velocity at the rider's move, a shorter hold of the ride's script at the border, or the avatar as a dynamic body.

**Note, 2026-12-10 (the carry; a workaround; rows 234 and 235 corrected).** A standing rider is carried by the deck's displacement between two of its moves, not by the deck's velocity at its last move: a workaround that departs from ADR physics/0008 (its amendment of 2026-12-10), kept narrow (a character on a ride, the deck's motion only, along the ground, at most 2 m beyond what the ground velocity gives, never following a deck that was placed) and removable (one block in `JoltCharacter.cs`). The owner (2026-12-10): "Violating 79d for this situation is a workaround. But one that might be needed for it." It replaces the arrival's velocity match of the note of 2026-12-09 (kept only as a fallback with no record) and goes when the avatar becomes a dynamic body. Measured, 16 east crossings each: 2 m/s all clean, place at most 0.06 m; 10 m/s all clean, at most 0.44 m (acceptance met); 20 m/s all clean but five riders 0.58 to 0.67 m from their place and one update out of order in 4 crossings (not met; what is left is the ride's script hold at the border, for stage C6: carry the move target across). The ride's script hold was not shortened: no safe shortening was found. A rider walking on the deck towards or along the line arrives where its walk took it; one walking away arrives up to about 1 m outside the edge, and in about half the sessions its first border check finds no ride and it is bounced by a failed crossing of its own: a known limit, to fix.

**Note, 2026-12-11 (stage C6 and two arrival fixes; rows 284 and 285; rows 234 and 235 corrected).** An avatar made on its ride reports that ride from its first step, so an arrival up to 1 m outside the edge (point 5) keeps its ride and no longer starts a crossing of its own back; walking and running away from the border on the deck now arrive where the walk took them at 2, 10 and 20 m/s (24 of 24). An owner lookup that failed is no longer remembered as an unknown owner: only the user service's definite "no such account" is (row 284). A body held by a move target is reported at its pace at a suspend, the displacement over the 0.1 s before its last step, not the reading of one step (row 285); the harness still shows a wrong last update in about one crossing of twenty (the platform at the line with speed near zero), cause not found. Carrying the move target across the border (point 13, answered "at most 0.5 s, kept only if the dip falls") was built, measured and not kept: the platform's dip is the trough of its own 10 Hz pace, the script's next call comes 27 to 30 ms after the stop, and neither the dip nor the standing rider's place improved. The 20 m/s standing acceptance is still not met (place within 0.5 m in 12 of 16; one update out of order); its guard stays explicit with no limit changed.

**Note, 2026-12-11 (stage C7 built; rows 293 and 294).** Point 12 is built as written, with these differences found in building it. A rider whose viewer is late is recorded when the ride's crossing starts, as any rider is (`StandingRider.Late`, with its provisional state), and passed on only after the object's answer (the entry names a ride the region entered must already hold), by the held avatar's call and the ride's fields 45 to 48 in its state; a held standing avatar now runs the ride rule (`UpdateRide` reads "seated" from the parent only), and the region entered puts it on the ride and keeps it inside up to the reach with the neighbour's copy, as for any rider. A provisional root whose crossing is not committed stays kept inside. The corner of point 14 needed no code: four tests (`RideAlongCornerTests`) show each ban answered from the region that owns the rider's place. The wrong last update (a pose at x 256.00 with a speed near zero in about one crossing of 20) was **not found**: it occurred once in 88 instrumented east crossings, and what was ruled out is in [crossings.md](../crossings.md#a-rider-whose-viewer-is-late-goes-with-its-ride-2026-12-11-handoff-brief-123-item-a5-stage-c7) (no writer of the pose in the region's code, not the suspend or the pace, not a late suspend, no edge wall, not the arrival). **A different fault was found and fixed** (row 294): a move target a script sets after the suspend for a crossing was sent in the frame of the region left, and the region entered pulled the platform 256 m off at the engine's clamp, throwing it and its rider in the second step after the arrival; this was the rider "left behind" in 1 to 2 crossings of 16 at 20 m/s in every earlier measurement (24 of 24 clean after the fix, east, under load). The standing place at 20 m/s is **still not within 0.5 m in 16 of 24** east crossings: the region's own placement is one step of the deck (0.28 m at 20 m/s) behind the middle, because the place is recorded from the character's position as the scene last read it, one step before the deck's, and the harness's viewer-side reading adds up to as much again. The candidate fix reads the place from the character's follow point on the deck, which lies in the displacement carry's block (ADR physics/0008, amendment 2026-12-10) that stage C7 was told to leave as it is; it is the first thing to do when that block is revisited. Point 13's second item (the move-target carry) stays not built.

**Note, 2026-12-11 (stage C8, the rider's place on the deck; no row).** Stage C7's note above found the standing place at 20 m/s behind by one step of the deck. The cause: a ride's crossing begins in the physics step's sync of the ride's body, before the same step's sync of the characters, so the place was worked out from this step's deck and the step before's character. The place is now read from the record the deck-displacement carry already keeps (`JoltCharacter.TryGetPlaceOnDeck`: the character against the deck's pose at one step), a read inside the carry's block that changes nothing the carry does; with no record it is worked out from the two poses as before. Measured afterwards on the build with the review's fixes (docs/crossings.md): every east crossing clean at 2, 10 and 20 m/s, and the place within 0.5 m at 2 and 10 m/s; **at 20 m/s it is within 0.5 m in 38 of 40 crossings (0.52 and 0.61 m in the other two), so the acceptance is met in about 95% of crossings at 20 m/s, not all.** The 20 m/s guard is `[Explicit]` for that reason; the 2 and 10 m/s guards are on. The cause of the remaining 5% is not shown.

**Note, 2026-12-11 (the bound in time, after the fresh review of the riding work; rows 330 to 334).** Point 3 said the strip a rider occupies past the edge is bounded "by the gate, which the rider passes within seconds when the ride's root crosses". That held only for a ride that crosses. A ride that parks with its far end 1 to 4 m over the line, or that moves along the line and never crosses it, kept its rider outside the region for as long as it stayed: the copy was the only check for all that time, and the rules only the gate or the holding region applies (the agent limit and the region-full check, which are not copied; the neighbour parcel's eject, freeze and sensors) never reached it. The bound is now kept in the code and is the owner's rule of point 5 in time: a rider that a ride keeps outside the line (`ScenePresence.MayStayOutside`) is **let go** when it has been outside **5 seconds** (`RideAlong.OutsideLimit`), or when its ride has been **stopped for 1 second** (the root's speed under 0.25 m/s, `RideAlong.StoppedFor` and `StoppedSpeed`) with the rider outside, whichever comes first. From then the rider's own border check treats it as any avatar, in that heartbeat: it crosses through the gate of the region entered, with the region entered's own rules and limits, or, if there is no such region or it refuses, is kept inside as today. The count starts when the rider is first outside on that ride and is forgotten when it is inside again or rides something else. Why those numbers: a ride that crosses stops about a tenth of a second at the border (its script is held there), and the root of a ride moving at 1 m/s with a rider 4 m past it crosses in 4 s, so 1 s and 5 s let every crossing the code is built for pass and end a parked or sliding ride within a few seconds; a ride slower than 0.8 m/s with a rider at the full reach is let go before its root crosses, which is then a rider that crosses by its own position, as before this work. The copy is still advisory and the region entered still the gate. This also corrects the Consequences: "up to 4 m outside it for seconds" is seconds, not for as long as the ride stays.

**Note, 2026-12-11 (the gate and the copy of the region left; rows 330 to 334).** Point 3 said an arriving rider whose position is behind the line (on the stern, still over the region left) "is also asked of the copy of that region". This was **not built**, and was not recorded as dropped. The gate (`IncomingChildAgentDataUpdate2`) asks the parcel check of every arriving avatar at the position it is put at, clamped into the region entered, and the rest is the region entered's own business. The reasons it is not built: the region left is authoritative for its own land and has just allowed the rider there (it was standing there under its own check, or the copy of the region entered let it be), so a question put to a copy of it can only refuse where two copies of the same data disagree; and the rider's stay in the strip over the region left is asked of that copy by the per-move check (`MayStayOutside`) from the moment it has arrived, so the strip is covered a heartbeat later without a second question at the gate. Nothing else changes.

**Note, 2026-12-11 (what the review of the riding work also changed; rows 330 to 334).** The crossing's start runs on the physics thread, so it no longer waits on a service: what the evaluation of a copy needs of an avatar that only a service knows (its account class, for a region that restricts entry to Plus accounts) is read on the scene thread by the rider's heartbeat when it rides, and again every 10 s, and a fact that is not held answers "not taken" and calls nothing (group membership is read from the avatar's own connection or the region's cache of its groups, never from the groups service there). A rider that is not recorded (its own transit began, the copy refused it, it is further forward than the reach) names in its message the place its character follows on the deck, or, when it follows none (a suspended character renews none, and one record is trusted for 500 ms) and is suspended, names no ride and arrives as a walker, instead of a place worked out from two caches the physics writes at different moments, which for a suspended character are metres apart; a character in the air (a jump keeps its ride for the air grace) follows no point and has the place worked out from the two poses as before, a step of the deck apart at most. The gate honours the ride fields only on a crossing, not on a teleport. A move target the suspend wrapped into the region entered's frame is put back as the script gave it when the crossing is refused and the object resumes in the region left (it kept the wrapped one until the script's next call, and pulled the object 256 m across the region for as long). A rider that was recorded and is then let go (its transit is another's, or none can begin) is resumed once, and not at all by the ride when another transit holds the character.

## Alternatives considered and not taken

- **Each body crosses on its own, with the ride's state carried.** It needs no access design. But whichever crosses first is without the other for the length of a crossing: the avatar falls through where the deck will be, or the deck is gone from under it. Stage A measured exactly this in 4 of 6 runs. No state carried in a message repairs it.
- **A kinematic copy of the ridden object in the neighbour while a rider is near the edge.** ADR 0045 rejected shadow simulation in general at about 25 KB/s and 32 requests a second for each body and each neighbour. Bounding it to ridden objects near an edge makes it fewer bodies, not a different thing: the same stream at the physics rate over the same channel, a copy that must be hidden from the neighbour's viewers and scripts and must collide with one avatar only, a swap of the copy for the real object when it arrives, and the avatar's crossing still a separate event to line up with that swap. It would let a rider belong to the region whose land is under it, which is its one real merit. It is to be reopened only on a measured problem this design cannot solve.
- **Ask the neighbour at the line, with a request.** A round trip for each rider at each crossing, on the path ADR 0045 made short. The owner chose the copy (decision 3).
- **A standing rider joins the object's own access check**, as a sitter does. One passenger could then refuse a whole ferry. The owner decided against it (decision 2).
- **The reach as the whole ride.** See point 5 and question 1.

## Consequences

- A platform, a lift, a tram or a small boat carries the avatars that stand on it across a border. A long ship carries those near its root; the rest are as today.
- A pushed, falling or jumping avatar, and a flier with momentum, keep their velocity through a crossing between 10.1 regions.
- Each region holds, in memory, the entry rules of the edge parcels of its eight neighbours, lists of ids included. It is personal data in memory of a process run by the same operator; [security.md](../security.md) gains the route, its bound and this statement.
- Eight version checks every 10 s for each region, and a push of at most 1 MiB to at most eight neighbours on a change, at most once a second.
- One avatar in two places at the border is not possible: a rider belongs to the region that holds its ride's root, and is up to 4 m outside it for seconds.
- A parcel at a border cannot eject, freeze or sense a standing rider on a deck over its first 4 m until the ride's root has crossed. Its ban and its access list do reach it, through the copy.
- The gate now refuses an avatar on foot that arrives outside 0 to 256 over a parcel that bans it. Before, it was let in and removed by the next move.

### How it is tested

Test-first, in stages (the build brief has them): unit tests of the copy's rules against the owning region's own answer for the same avatar and position, for every row of the table; scene tests of the version, the expiry, the two directions of staleness, the bound and the neighbour check; scene tests of every row of point 7 and point 10 with a banned rider; the crossing harness with the ride platform, where the standing characterisations of stage A become guards at 2, 10 and 20 m/s from a new quiet baseline, the seated ones stay guards, and every existing crossing guard still passes; a mixed pair of regions in both directions; the owner's checks in Firestorm.

### Does it fit a minor

Yes. It adds four optional fields and one route with a fallback, removes nothing and renames nothing. The gate's repair refuses what the rules already said to refuse.

## Questions for the owner

**Answered by the owner (2026-12-08): follow the recommendations, for now.** So:

1. The reach is **4 m** for 10.1.
2. **A seated rider past the line is not policed from the copy in 10.1**: seated riders keep today's rules. It stays recorded as the copy's next use.
3. **`llMoveToTarget` carries its target on through the script's stop**, for at most 0.5 s, kept only if the measurement shows the dip falls.

The owner's direction behind these: a region's edge and a parcel's edge should behave alike for the resident. Question 2 is where they still differ, and it is the first to revisit.

The questions as put:

1. **The reach: 4 m, or wider?** Recommended: **4 m for 10.1.** It carries everyone on a platform up to 8 m long and keeps the time a rider is over land that cannot eject, freeze or sense it to one cell. The other choice is a wider reach, for example 32 m, which carries a ferry's whole deck at the cost of that gap over eight cells, a deeper band of copied lists, and nothing else: the design does not change, only `RideAlong.Reach`. A seated rider on a long vehicle has the wider gap today.
2. **Should a seated rider past the line be policed from the copy too?** Today a sitter ahead of its vehicle's root is over the neighbour's first metres, or many metres on a long vehicle, with no check until the root crosses. The copy could answer for it, and the answer to a refusal would have to be decided (unseat it, or stop the vehicle). Recommended: **not in 10.1**, because you decided seated riders keep today's rules and a wrong answer here stops vehicles that work. It is recorded as the copy's next use.
3. **May `llMoveToTarget` carry its target on through the script's stop at a crossing** (point 13)? Recommended: **yes, if the measurement shows the dip falls**, for at most 0.5 s and only between an object's suspend and its script's next call. It changes what a script's target is for a fraction of a second, on purpose, with a compatibility row.

## Found in passing (by reading; none run, none changed)

- **The brief says the copy holds lists "with their expiry times". There are none in effect.** `LandObject.isBannedFromLand` and `isRestrictedFromLand` (`src/Halcyon.Region/CoreModules/World/Land/LandObject.cs` lines 509 to 560) look an entry up with `Contains` on an entry whose time is `new DateTime()`, and no code path removes an entry when a time passes.
- **Probably a bug: a timed entry from a script may never match.** `llAddToLandPassList` and `llAddToLandBanList` (`src/Halcyon.Scripting/LSLSystemAPI.cs` lines 9069 to 9086 and 14450 to 14466) add an entry with `Time = DateTime.Now.AddHours(hours)`. If the entry type compares all its fields, the lookups above do not find it until the parcel is reloaded with the time reset, after which it never expires. `llAddToLandBanList` also tests the power `LandManageAllowed`, not the one for bans. To be reproduced before anything is changed.
- **Parcel flags that are stored and never tested:** `UseBanList` (a ban list applies whether the flag is set or not), `UsePassList`, `DenyAnonymous`, `DenyAgeUnverified`.
- **The minimap wraps.** `src/Halcyon.Region/ClientStack/LindenUDP/LLClientView.cs` lines 3291 and 3292 cast a coarse location to a byte with no clamp. A sitter on a long vehicle outside 0 to 255 is drawn on the far side of the region today. Point 10 clamps it.
- **A physical object below 50 m.** In `SceneObjectGroup`'s position setter (`src/Halcyon.Region/Framework/Scenes/SceneObjectGroup.cs` line 814) the parcel test compares the object's absolute height with `GetBanHeight(false)`, 50 m, not its height above the ground. Not verified as a defect.
- **A start position outside 0 to 256** skips the gate's parcel check (the null parcel), and `MakeRootAgent` then substitutes (128, 128, 128). The gate's repair covers a crossing; a login's path was not read to its end.
- **ADR physics/0008's seed is not built:** `src/Halcyon.Physics/JoltCharacter.cs` line 383, `_vTarget = initialVelocity`. Point 9 builds it.
- **ADR 0045's context says a viewer extrapolates at most one second past a border.** In Firestorm that holds only with the preference "Stop when error gets too large"; the default is unlimited (see the context here). The decisions of ADR 0045 do not rest on it.
- **Stage A's thrown platform** (first updates from the region entered at 497 and 128 m/s, with the avatar still walking on it in the region left) is not explained by reading. Under point 6 nothing stands or walks on a suspended ride. Stage C measures whether it is gone and says so either way.

## Evidence

- **The measurements:** [crossings.md](../crossings.md#riding-a-platform-across-a-border-handoff-brief-63d-stage-a), stages A and A2 of handoff brief 63d (2026-11-28 and 2026-11-29).
- **Read in the code** (2026-12-08, at the merge of the game-controller input): `Scene.AuthorizeUserInRegion`, `AuthorizeUserInParcel`, `AuthorizeUserObject`, `TestBelowHeightLimit`, `IncomingChildAgentDataUpdate2`, `CrossPrimGroupIntoNewRegion`; `LandObject`, `LandManagementModule`, `LandChannel`; `ScenePresence` (`CheckForBorderCrossing`, `MakeRootAgent`, `BeginProvisionalRoot`, the position path); `SceneObjectGroup` (the position setter, `TestForAndBeginCrossing`, `BeginCrossSittingAvatars`); `AvatarTransitController`, `TransitBeginState`, `SendAvatarState`; `JoltCharacter` and `JoltScene.AddAvatar`; `SurroundingRegionManager`, `ChatRelayEndpoint`, `InterregionBounds`; `AgentPutMessage`, `ObjectPostMessage`, `HeldRiderMessage`.
- **Read in Firestorm** (`indra/newview/`, a checkout of 2026-11-23): `llviewerobject.cpp` (`LLViewerObject::idleUpdate`, `interpolateLinearMotion`, the update handler, `getPositionGlobal`), `fsregioncross.cpp`, `llvoavatar.cpp` (`LLVOAvatar::idleUpdate`), `llagent.cpp` (`LLAgent::getPositionGlobal`, `setPositionAgent`), `llagentcamera.cpp`, `llnetmap.cpp`, `llworld.cpp` (`clipToVisibleRegions`, `getAvatars`), and the settings `FSExperimentalRegionCrossingMovementFix` and `RegionCrossingInterpolationTime`.
- **Second Life:** the wiki page [Region crossing](https://wiki.secondlife.com/wiki/Region_crossing), read 2026-12-08.
- **Not measured, not run:** everything in "Decision". The numbers (4 m, 1.5 s, 10 s, 30 s, 1 MiB, 0.5 s) are chosen, and stage C may move any of them on a measurement, with the reason written here as a dated note.
