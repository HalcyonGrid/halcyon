# 0049. A closed parcel hides its avatars: each avatar has one privacy zone, every message about an avatar passes one check of two zones, and the avatar sound options are obeyed for each listener

- Status: Proposed (2026-12-07; the owner accepts), not accepted.
- Date: 2026-12-07
- Decided by: the owner, on acceptance (handoff brief 123 item P2; the design is the worker's)
- Refines: the parcel privacy settings of compatibility row 172 (handoff brief 123 item P1): what "Avatars on other parcels can see and chat with avatars on this parcel" also covers, and how the two avatar sound options are obeyed
- Read with: 0047 (a minor only adds: one optional field, below), 0045 (crossings and the child agents of neighbouring regions), 0048 (the held avatar is shown to other viewers: through the same check), 0022 (the target viewers)

## Context

### What 10.1 has (read at `d45256de`)

- **The settings are stored and sent.** Each parcel has `SeeAVs`, `AnyAVSounds` and `GroupAVSounds` (`LandData`), stored in the region database's `parcel_privacy` table (region upgrade 6), sent in `ParcelProperties` and accepted from `ParcelPropertiesUpdate` under the land options power ([compatibility.md](../compatibility.md) row 172).
- **Chat obeys `SeeAVs`.** `ChatModule.AvatarChatIsKeptApart` keeps an avatar's whisper, say and shout from an avatar on another parcel when either parcel has the option off, in one region and across a region border: the sending region relays nothing from a closed parcel, the receiving region does not deliver to an avatar on a closed parcel, and no field was added to the relayed message ([crossings.md](../crossings.md#what-the-land-holder-decides-handoff-brief-123-item-p1)). The parcel is looked up from the position (`ParcelAt`: `GetLandObject`), with no height rule.
- **Nothing else obeys them.** Every viewer is sent every avatar, and every avatar sound reaches every viewer.
- **What a viewer is told about an avatar**, by path:
  - the avatar object: `SceneView` (one per presence, `CoreModules/Agent/SceneView/SceneView.cs`) is the per-viewer funnel for avatars: `SendPresenceToUs` (full update, appearance, animations and attachments of one avatar to this viewer), `SendFullUpdateToOtherClient`, `SendAvatarTerseUpdate` (every terse update of an avatar goes through the observer's `SceneView`: `ScenePresence.SendTerseUpdateToClient`), and `CheckForDistantAvatarsToShow`, which shows an avatar within draw distance of the observer's avatar **or its camera**. It never kills an avatar that leaves draw distance; it only adds;
  - attachments: queued per viewer (`QueuePartForUpdate`, `SendPartUpdate`, `SendGroupUpdate`), plus the direct sends that bypass the queue (`SceneObjectGroup.SendGroupFullUpdate`, `SendGroupTerseUpdate`, `SendFullUpdateToAllClientsImmediate`), the object animation and PBR override queues (`ObjectAnimationService`, `GltfMaterialService`), and the answers to a viewer's own requests for a prim (`Scene.RequestPrim`, `RequestObjectPropertiesFamily`);
  - broadcasts that do not go through `SceneView`: `ScenePresence.SendAnimPack` and `SendAppearanceToAllOtherAgents` (every viewer), `Scene.HandleViewerEffect` (look-at, point-at, beams), `Scene.UpdateCoarseLocations` (one list of every avatar, sent to every presence, children included), and the world map's green dots (`WorldMapModule`, item type 6);
  - sounds: `SoundModule.TriggerSound` (every presence, children included), `PlayAttachedSound`, `TriggerSoundLimited`; `SceneObjectPart.AdjustSoundGain` and `PreloadSound` (every root); a looping sound travels in the object update's sound fields (`LLClientView.GenerateObjectBlock`). A viewer's `SoundTrigger` (a gesture, a sound played from inventory, the snapshot sound) is passed on **with the owner and object ids the viewer wrote** (`LLClientView` to `SoundModule.TriggerSound`).
- **`ParcelFlags.SoundLocal`** ("Restrict gesture and object sounds to this parcel") is only a bit of the parcel overlay (`LandManagementModule`, the overlay builder): **the server filters nothing by it**; the viewer does (below).
- **Where an avatar is.** `ScenePresence.currentParcelUUID` follows the parcel on every significant movement (0.5 m, `CheckForSignificantMovement`, run each frame for a root; the position of a seated avatar is its seat's world position); the implicit ban line is the ground under the point plus 50 m (`Scene.TestBelowHeightLimit`, `LandChannel.NON_PUBLIC_SAFETY_HEIGHT`).
- **Neighbours.** A viewer sees the avatars of a neighbouring region through its child agent there (`[Startup] see_into_this_sim_from_neighbor`, on by default). Its root region tells the neighbour where it is in `AgentPosition` (`/agent/` PUT, LLSD read by key: tolerant, ADR 0047 point 3), on each 4 m of movement and at establishment.

### What Second Life documents

Each claim is labelled. The Knowledge Base refuses automated fetches (`403`), so its article "Hiding avatars and restricting avatar sounds" (<https://community.secondlife.com/knowledgebase/english/hiding-avatars-and-restricting-avatar-sounds-r333/>) was read through a search engine's excerpts on 2026-12-07; its words are quoted as the excerpts gave them, and a claim the excerpts cut short says so.

| Claim | Level and source |
| --- | --- |
| With the option off, avatars outside the parcel cannot see avatars on it, and the reverse; nearby text chat is blocked both ways; group chat is not | *Documented*: the Knowledge Base article ("Parcel owners can hide avatars and their conversations from people outside a parcel, and the reverse") |
| **Above 50 m, avatars are visible regardless of the parcel setting** | *Documented*: the Knowledge Base article; the wiki's [Limits](https://wiki.secondlife.com/wiki/Limits): "Maximum height that avatars will be hidden ... 50m above the ground (see 'Ban line height')", and the ban line height "is the parcel's ground elevation plus 50 meters" |
| Hiding avatars does not affect voice chat, nor gesture and object sounds | *Documented*: the Knowledge Base article ("Hiding avatars on a parcel does not affect voice chat, nor does it affect gesture and object sounds") |
| **LSL sensors work normally and detect avatars on such a parcel** | *Documented*: the Knowledge Base article ("LSL sensors function normally, and detect the presence of avatars on parcels with this setting enabled") |
| A parcel affects everyone on it, whatever viewer they use | *Documented*: the Knowledge Base article |
| **Avatars inside a private parcel do not see avatars in other regions**: Second Life fixed, as a bug, that they could see avatars two regions away | *Documented*: [server release notes 13.11.19.284082](https://wiki.secondlife.com/wiki/Release_Notes/Second_Life_Server/13) (BUG-4356) |
| Avatar sounds: the parcel lets sounds "be played by" everyone (the default), group members only, or no one; they include sounds played from inventory and scripts on attachments (the excerpt is cut there); the option "mutes" sounds (prevents them from playing), unlike "Restrict gesture and object sounds to this parcel", which keeps them inside the parcel | *Documented*: the Knowledge Base article; the wiki's [About Land - Sound](https://wiki.secondlife.com/wiki/Viewerhelp:2.8.0/About_Land_-_Sound) ("By default, avatar sounds are not restricted, and the Everyone checkbox is selected"; "No one: Clear both the Everyone and Group checkboxes"; "Group members only: Clear the Everyone checkbox, leaving Group selected") |
| The avatar sound option decides whether sounds from avatars (attachments and gestures) are heard in the parcel | *Documented* by Firestorm's own wiki (its About Land sound tab page, through a search excerpt), not by Second Life |
| Nobody can cam into such a parcel from outside, nor out of it | *Reported* by a resident in Second Life's forum (seen through a search excerpt), not documented; the wiki's [talk page](https://wiki.secondlife.com/wiki/Talk:Hiding_avatars_and_restricting_avatar_sounds) asked in 2011 whether the camera matters, and nobody answered |
| On one closed parcel, an avatar above the 50 m line and one below it do not see each other | *Reported* in Second Life's forum ([avatar visibility](https://community.secondlife.com/forums/topic/127819-avatar-visibility/), through a search excerpt: a bug closed as expected behaviour), not documented |

**Where the documentation is silent**: the minimap and the people list; attachment sounds of a hidden avatar (the article names gesture sounds only); whose sounds the avatar sound option filters (sounds made on the parcel, as "emitted on a parcel" and "played by" say, or sounds heard on it, as Firestorm's page says); whether "group" means membership or the active group; whether the parcel's owner, an estate manager or a god is exempt; whether the 50 m line is measured from the ground under the avatar or the parcel's, and whether it applies to chat and sounds; a rider whose vehicle crosses the parcel line; viewer effects; the world map's green dots; a friend's location on the map. These are the owner's questions below.

### What the viewer does (*Documented*: read in Firestorm's source, `indra/`, 2026-12-07; nothing copied, nothing run)

- **It filters none of this itself.** `AnyAVSounds` and `GroupAVSounds` are read only by the About Land controls (`llpanellandaudio.cpp`: the Group box shows on while Everyone is on, and is enabled only when Everyone is off); `SeeAVs` only by About Land and the status bar icon (`lllocationinputctrl.cpp`, tooltip `LocationCtrlSeeAVsTooltip`: "Avatars inside this parcel cannot be seen or heard by avatars outside this parcel"; notification `SeeAvatars`: "You can't see other residents outside the parcel, and those outside are not able to see you. Regular text chat on channel 0 is also blocked."). The server enforces everything.
- **`SoundLocal` is the viewer's** (`LLViewerParcelMgr::canHearSound`, called by `process_sound_trigger` and the attached-sound source): a sound from another parcel is dropped when either parcel has the bit. This record does not touch it.
- **A viewer sends a gesture's or inventory sound with null owner and object ids** (`send_sound_trigger` in `llviewermessage.cpp`: "Client untrusted, ids set on sim"), and recognises a gesture sound by the object id equal to the owner id (the `EnableGestureSounds` check in `process_sound_trigger`). Halcyon passes the nulls on.
- **A kill for a local id it does not know is ignored** (`process_kill_object`: "Unknown kill"). **Killing an avatar kills its attachments** (its children that are not avatars, `LLViewerObject::markDead`) and stands up the avatars seated on it. An attached sound for an object it does not know is ignored (`process_attached_sound`).
- **The people list and the radar** are the avatar objects plus the `CoarseLocationUpdate` entries of each region (`LLWorld::getAvatars`); the minimap draws the coarse entries. Hiding an avatar from both lists means filtering both.

## Decision

### 1. Each avatar has one privacy zone

**The zone of a root avatar** in a region is **the global id of its parcel when that parcel has `SeeAVs` off and the avatar is below the line, and the open zone (`UUID.Zero`) otherwise.** The line is the implicit ban line Halcyon already draws: the ground under the avatar plus 50 m (`TestBelowHeightLimit`'s `groundZ + NonPublicHeight`). The avatar's position is its own (a seated avatar's is its seat's world position), never its camera's.

**The rule is one comparison: two avatars see each other exactly when their zones are equal.** Both open: equal. Both on the same closed parcel below the line: equal. One on a closed parcel and one anywhere else (another parcel, open or closed, above the line, another region): different. This is the Knowledge Base's rule ("and the reverse"), the 50 m line of the Limits page, and the forum's report that a skybox and the ground of one closed parcel do not see each other, in one value per avatar.

**A child agent's zone** (a viewer whose avatar is in a neighbouring region) is **the zone its root region reports** (point 6); with none reported, open. A reported closed zone is a parcel of another region, so it equals no zone here: such a viewer sees none of this region's avatars, which is the reverse direction across a border that Second Life fixed as BUG-4356.

**Where it is kept.** Each presence holds one small immutable record, replaced whole when it changes: the zone, and for the sound rule (point 7) the id of the parcel it is on, that parcel's `AnyAVSounds`, `GroupAVSounds` and group id. A reader takes one reference; no lock.

**When it is computed:**

- each frame, in the presence's update, from the position (the 4 m land cell and the line: two divisions and a comparison; the full lookup only when the cell or the side of the line changed). This covers walking, flying, falling and a seated avatar carried by its vehicle;
- **before any send of the avatar's own position** (`SendTerseUpdateToAllClients`, `SendPhysicsTerseUpdate`, a full update): the same cheap check, so that no update ever leaves with a position whose zone was not looked at. A teleport within the region, a sit, a stand and a position set by a script all pass through it before their update;
- when an avatar becomes a root (a login, a teleport or crossing arrival, a held avatar of ADR 0048 at its acceptance), before its first full update is sent anywhere;
- for every root in the region, when the land changes: a parcel's `SeeAVs`, `AnyAVSounds`, `GroupAVSounds` or group changed, a join, a subdivision, a sale, an abandon or reclaim, the land loaded, or the terrain changed (the line moves with the ground).

**Chat uses the same zone.** `AvatarChatIsKeptApart` becomes the zone comparison (a speaker and a listener of the same region), and the relay's two checks (the sender's "speaker on a closed parcel", the receiver's "listener on a closed parcel") read the zone instead of the parcel. Behaviour changes in one respect only: above the line, an avatar on a closed parcel is open for chat as for seeing (question 5). P1 is unreleased, so this changes it in place (AGENTS.md rule 16); its tests move with it.

### 2. Where the check sits: the scene's senders, not the packet layer

**The check is made where the scene decides to tell a viewer about an avatar**, in the senders listed in "What 10.1 has", each asking `ParcelPrivacy.MaySee(observer, subject)` (equal zones; an avatar always sees itself). The predicate is a pure static function beside the zone's computation, testable without a scene.

**Not in `LLClientView`.** The client view sees local ids and packets; to filter there it would look up the object behind every block of every update, and it does not know parcels. The scene already has a per-viewer funnel for avatars (`SceneView`) and a handful of broadcasts; the check belongs there. `LLClientView` changes in two places only: the kill that hides an avatar also drops the updates of its local ids still waiting in the client's queues (point 4), and the object update of an attachment can be sent without its looping sound (point 7). Item A1 (merged) changed the same file's pause and flush, and its pass over the queued avatar terse updates; point 4's drop works on the same queues under the same lock (`m_primUpdatesLock`), so the build reads A1's change first, but nothing of A1's is altered.

**The senders, each with its check** (the build writes this list into a guard test, as `PublicUrlGuardTests` does for public URLs: a new call to one of the client methods below outside the listed sites fails the build):

| Sender | What it sends about an avatar | Check |
| --- | --- | --- |
| `SceneView.SendPresenceToUs`, `SendFullUpdateToOtherClient`, `SendAvatarTerseUpdate` | the avatar object, its appearance, animations and attachments | `MaySee`; a refused show does not add the avatar to the view's set |
| `SceneView.CheckForDistantAvatarsToShow` | the decision to show an avatar within draw distance of the avatar or the camera | `MaySee` **and** the distance test; the camera keeps its role in distance culling and gains none in privacy |
| `SceneView.SendPartUpdate` (and `SendGroupUpdate`, `SendFullUpdateForAttachments`), the object animation and PBR override queues | an attachment's prims, animations, overrides | `MaySee(observer, wearer)` for a part of an attachment; nothing is recorded as sent when refused |
| `SceneObjectGroup.SendGroupFullUpdate`, `SendGroupTerseUpdate`, `SendFullUpdateToAllClientsImmediate` | an attachment, bypassing the queue | as above, per observer |
| `Scene.RequestPrim`, `SceneGraph.RequestObjectPropertiesFamily`, the object select path | an attachment the viewer asked for by local id or id | as above: a hidden avatar's attachment is answered as an unknown object |
| `ScenePresence.SendAnimPack`, `SendAnimPackToClient`, `SendAppearanceToAllOtherAgents`, `SendAppearanceToOtherAgent` | animations, appearance | `MaySee` |
| `Scene.HandleViewerEffect` | look-at, point-at, beams | `MaySee(observer, the effect's agent)` |
| `Scene.UpdateCoarseLocations` | the minimap and the people list | a list per observer, without the avatars it may not see; the observer's own entry stays (the `You` index is computed on the filtered list). When every presence of the region is open, the one shared list is sent as today |
| `WorldMapModule` (green dots, item type 6) | anonymous positions on the world map | a local request: `MaySee(asker, avatar)`; a request from another region: the dots of avatars in a closed zone are left out (the asker is outside every parcel here) |
| `SoundModule`, `SceneObjectPart.AdjustSoundGain`, `PreloadSound`, the object update's sound fields | avatar sounds | point 7 |
| `ChatModule` | chat | point 1 (P1's rule, on the zone) |

**Kills are not filtered.** An avatar leaving the region or logging out is killed to every viewer, as today; a viewer that never knew it ignores a kill for an unknown local id (Firestorm, above), and a local id is not an identity.

**What is not affected, and why:**

- **Objects**: never hidden, whatever the parcel, as Second Life documents nothing else (the option is about avatars; its own notification says "residents"). An object an avatar sits on stays visible; only the avatar on it is hidden. Animated objects are objects.
- **Scripts**: `llSensor`, `llGetAgentList`, `llGetObjectDetails`, `llGetAgentInfo`, `llDetected*`, `llRequestAgentData`, `llGetRegionAgentCount` and the bot functions see a hidden avatar as before. *Documented* for sensors (the Knowledge Base); `llGetAgentList` is not named there, and is decided the same way: the option governs what viewers are shown, land security systems depend on detecting the avatars on the land, and a different answer from a sensor and from `llGetAgentList` for the same avatar would be a contradiction a script could not explain. LSL behaviour is a contract (AGENTS.md rule 6): nothing changes for scripts.
- **Physics**: a hidden avatar still collides.
- **Instant messages, group chat, profiles, friends' online status and a friend's location shown on the map by a granted right**: not location seen in the world; unchanged. Voice is not touched (Second Life documents it unaffected).
- **Nobody is exempt**: not the parcel's owner standing outside it, not an estate manager, not a god (question 4).

**Bots** (Halcyon's own avatars driven by scripts) are avatars as subjects, and have no viewer as observers.

### 3. The cost per update

In steady state, **one reference read on each side and one 16-byte comparison per message about an avatar**, against building and queueing a packet of 50 to several hundred bytes. No lookup is made per update: the land lookup happens only when an avatar's cell or side of the line changes. The coarse location list becomes one list per observer when some presence of the region is not open: N observers by N avatars comparisons a tick (64 by 64 is 4,096 comparisons a second). A sound costs one comparison and at most one group lookup per listener (point 7). The build measures each (Consequences).

### 4. When visibility changes: a kill, or the whole avatar again

**A change of an avatar's zone** (walking across the line, a vehicle carrying a rider across it, crossing the 50 m line, a teleport within the region, the option toggled, a join, a subdivision, a terrain edit) is applied **before the update that revealed it is sent**, for every other presence with a viewer, by comparing old and new visibility. Visibility is symmetric, so both directions change together:

- **Hidden now**: each viewer is sent one `KillObject` with the other avatar's local id and the local ids of its attachments' prims (the viewer kills attachments with their avatar, but an explicit kill also clears its object cache entries), and each `SceneView` forgets the other: the avatar leaves the view's set, its attachments' parts leave the sent-parts table, and their updates queued in the view are dropped. Forgetting them is what makes the next show complete. **The kill is the non-permanent one** (`SendNonPermanentKillObjects`): the permanent `SendKillObjects` records the ids as deleted and refuses their updates for a while, which would keep the avatar from being shown again. **It also drops the updates of those ids already waiting in the client's queues** (the prim full and terse updates and the avatar terse updates of `LLClientView`), so nothing checked before the kill leaves after it: a queued attachment update arriving after its avatar's kill would sit in the viewer as an orphan, with its owner's id.
- **Visible now**: `SendPresenceToUs` both ways, when the distance test passes (otherwise culling shows it when it does), so each viewer gets the full update, appearance, animations and attachments, as at a first meeting.
- **A child agent's reported zone changed** (point 6): the same, for that one observer against this region's roots.
- **The check and the queueing are one step per observer.** The build holds the observer's view lock across the check and the enqueueing (not the network send), so an update checked before a kill cannot be queued after it, and the drop above removes what was queued before. A full avatar update and a kill share the client's task queue, which keeps their order; an avatar update sent "immediately" (`SendAvatarData` with `immediate`, used at crossings) goes on the unthrottled queue and could pass a kill, so it gets the same check and the build tests its order.

**The order of a walk into a closed parcel**, as a viewer outside sees it: the last terse update with a position outside the parcel, then the kill. It never receives a position inside. **A teleport into a closed parcel**: the kill, and no update at the destination. **A toggle by the land holder**: every pair across the parcel's edge is killed or shown at once.

**Seated avatars and vehicles.** A rider is where its seat is. When a vehicle crosses into a closed parcel, each rider's zone changes as its seat crosses the line, within a frame, and the riders vanish for the viewers outside while the vehicle goes on, visible. A vehicle that straddles the line can have its driver hidden from a passenger (each by its own seat): accepted, as the rule is the position's, and an SL check may show otherwise (question 7). A vehicle crossing a region border with riders: each rider becomes a root, or a held avatar, in the region entered and has its zone computed there before it is shown (point 1).

**The held rider of ADR 0048** is a root, seated: its zone is computed from its seat when it becomes held, before the full update ADR 0048 point 3 sends to other viewers, and that update goes through the same check. Its stand-in client receives nothing, so it is never an observer. At the takeover nothing changes for other viewers (its zone is its seat's, before and after), and what its viewer is then sent goes through the checks. ADR 0048 is not edited; its point 10 row "other viewers: shown" reads, with this record, "shown, unless a closed parcel hides it".

### 5. The avatar's own camera

**Only the avatar's position matters**; a camera never reveals or hides anything for privacy. A viewer outside that cams into a closed parcel sees no avatar there, and one inside that cams out sees none outside. This is the community report of Second Life (not documented), and the only reading under which the option protects anything: a camera is free to go anywhere, an avatar's position is what the land holder governs. The camera keeps its role in draw-distance culling, which still decides how far a viewer is sent things it may see.

### 6. Across a region border

**What a region shows to a neighbour's viewer is decided by the region that holds the avatar**, against the viewer's child agent's zone:

- **A viewer next door, looking at a closed parcel**: its child agent's zone is open or another region's parcel; it equals no closed zone here, so the avatars on the closed parcel are not sent to it, nor their coarse entries, attachments, animations or sounds, and P1 already keeps their chat. **This needs nothing on the wire**: it holds against a neighbour of 10.0.x too.
- **A viewer on a closed parcel, looking next door**: the neighbour must know the viewer is in a closed zone. **One optional field is added to `AgentPosition`**, the child agent update a root region already sends to its neighbours: a map `parcel_privacy` with `zone` (the closed parcel's global id, or absent when open) and, for the sound rule, `parcel` (the id of the parcel the avatar is on), `any_av_sounds`, `group_av_sounds` and `group` (that parcel's settings and group id). The root region sends an `AgentPosition` **at once when any of these change**, as well as on its usual 4 m of movement, and at establishment as today. An absent field is the open zone with every avatar sound allowed: today's behaviour.
- **Chat at a border** is P1's, now on zones (point 1): the sender relays nothing from a closed zone, the receiver delivers nothing to a closed zone. Seeing and chat therefore meet at a border with the same rule on both sides: a pair is kept apart when their zones differ, whichever region each is in.
- **How a viewer in the next region sees an avatar on a closed parcel**: not at all. No object, no name tag, no minimap dot, no entry in the people list, no chat, no viewer effect, and (if question 1 is accepted) no sound. When the avatar leaves the closed parcel it appears with its attachments, as at a first meeting.

### 7. Avatar sounds

**What an avatar sound is**: a sound whose source is an avatar, in Second Life's words "sounds played from inventory and scripts on attachments" and gestures:

- a viewer's own `SoundTrigger` (a gesture, a sound played from inventory, the snapshot sound): **the region sets its owner and object ids to the sending agent**, as the viewer expects ("ids set on sim"), instead of passing on what the viewer wrote. The speaker is the sending agent, never an id in the packet. This also makes a viewer's mute by owner and its gesture-sound switch work for these sounds, which today see null ids;
- a sound from a prim of an attachment: `llPlaySound`, `llLoopSound` and its kin (the attached sound message and the looping sound in the object update), `llTriggerSound`, `llTriggerSoundLimited`, `llCollisionSound`, `llAdjustSoundVolume`, `llPreloadSound`; the speaker is the wearer. A HUD's sounds already reach only its wearer.

A sound from an object that is not attached (including one an avatar sits on) is an object sound, and is not affected, as Second Life documents.

**The rule, for a listener L and an avatar sound from speaker S**: a parcel P **allows** S when P's `AnyAVSounds` is on, or its `GroupAVSounds` is on, it has a group, and S is a member of that group. **L hears S's sound only when both the parcel S is on and the parcel L is on allow S**:

- the speaker's parcel is Second Life's "allow sounds to be played by" and its "mutes": on a parcel that allows group members only, a non-member's gestures and attachment sounds play for no one;
- the listener's parcel is Firestorm's "heard in the parcel": a non-member's sounds from outside do not play for those on the parcel;
- "no one" (both boxes off) mutes every avatar's sounds there, the land owner's included (question 4).

Both readings are in Second Life's and Firestorm's documentation and neither says the other is wrong; requiring both is never weaker than either, and an SL check can narrow it (question 2). The listener's parcel is its avatar's, never its camera's. **No height line applies to the sound options**: they are the parcel's, at every height, and Second Life documents no line for them.

**"The group"** is the parcel's group (`LandData.GroupID`; for group-owned land, the owning group), and **membership** is the speaker's membership in it, any membership and not only its active group tag: the same test as the parcel's group access (`Scene.FastConfirmGroupMember`, the client's cached list, refreshed by the groups module) (question 3).

**`SeeAVs` and sounds**: a hidden avatar's sounds are **not delivered to a listener it is hidden from** (question 1). Second Life documents that hiding avatars does not affect gesture sounds, so this is stronger than Second Life, allowed by the owner's rule (never weaker on privacy). The reason: a gesture or an attachment's sound plays at the avatar's position, so it tells the listener that someone is there and where, which is what the land holder hid. If the owner declines, the sound options of this point still apply and `SeeAVs` leaves sounds alone.

**`SoundLocal` is unchanged**: it stays the viewer's (the overlay bit), and applies on top of this.

**Where it is enforced:**

- `SoundModule.TriggerSound`, `PlayAttachedSound`, `TriggerSoundLimited`, and `SceneObjectPart.AdjustSoundGain` and `PreloadSound`: when the source is an avatar or an attachment, each listener is checked (the speaker's allowance is computed once per sound; the listener's per distinct listener parcel, cached for the sound). A child agent listener is checked against the parcel its root region reports (point 6); with none reported, its parcel allows everyone.
- **A looping sound on an attachment**: the object update sent to a listener who may not hear the wearer carries no sound (sound id zero, the way an update with no sound is already written), and no attached sound message goes to it. **When a listener's hearing of a wearer changes** (either moves to another parcel, a setting or group changes, a membership is seen to change), the wearer's attachments that have a looping sound are sent again to that listener with or without it. This is the one change to `LLClientView`: the prim update carries a per-viewer "without its sound" flag, set by the scene; no new client method.
- `llStopSound` goes to the listeners who may hear (a listener that was not sent the loop has nothing to stop).

### 8. A grid with regions of both minors (ADR 0047)

- **The wire**: one optional map in `AgentPosition`, read by key; a 10.0.x region ignores it, and a 10.1 region reading an `AgentPosition` without it treats the viewer as open with every avatar sound allowed. **Nothing new is sent to viewers**: the kills, full updates, coarse lists and sound messages are the ones viewers already get, sent to fewer of them. No table, column, setting or stored format. The upgrade position: no schema script, one wire addition with its fallback, one mixed-window row.
- **What holds in the mixed window**: a 10.1 region keeps its own closed parcels' avatars hidden from every viewer, including those of a 10.0.x neighbour (point 6 needs nothing from the neighbour), and P1 already keeps their chat.
- **What a mixed window loses** (listed in the release notes' "While regions of the previous minor still run"): **an avatar on a closed parcel at a border with a region of 10.0.x still sees that region's avatars and hears their sounds**, because the 10.0.x region does not read the field; the closed parcel's own avatars stay hidden from it. A parcel on a 10.0.x region is open, as P1 already lists.
- **The rolling test** (`mise run test:containers:rolling`) needs no new step: its crossings and child agents between a 10.1 and a 10.0.x region carry the new field through the old reader. A unit test feeds 10.1's `AgentPosition` with the field to the reader (unchanged from 10.0.x) and the reverse.

### 9. Security

Regions are trusted (ADR 0045 point 8). The new field arrives on the existing grid-key channel, inside a body already bounded; it adds two ids and two booleans. A region that sends a wrong zone can only make a viewer see less of its neighbour, never more of a closed parcel, because the region that holds an avatar decides alone whether it is sent. A viewer cannot choose its zone: it is the server's reading of the avatar's position. A viewer that asks for a hidden avatar's attachment by local id is answered as for an unknown object (point 2). `docs/security.md` lists the field.

## Alternatives considered and not taken

- **Filtering in `LLClientView`**, at the packet: it sees local ids, not parcels, and would look up the object behind every block of every update, on the hot path; the scene already has a per-viewer funnel. Rejected.
- **A per-pair visibility table** (N by N bits, updated on change): faster than nothing only in theory; one comparison of two zones costs less than reading a bit in a shared table, and the zone has no state to keep consistent across pairs.
- **Using the camera position as well** (hide when either the avatar or the camera is on the other side): it would let a camera inside a closed parcel see out but not in, which matches nothing documented, and makes visibility flicker with camera moves. Rejected.
- **Asking the neighbour region for a parcel's settings** instead of carrying the observer's zone in `AgentPosition`: a round trip per viewer per change, and a new endpoint with a fallback, to learn what the root region can simply say. Rejected.
- **No wire field, and accept that a viewer on a closed parcel at a border sees next door**: Second Life fixed that very leak as a bug (BUG-4356). Rejected; it remains the mixed-window loss only.
- **Leaving the coarse locations unfiltered** (some Second Life residents report hidden avatars on the minimap): a minimap dot and the people list's name say exactly who is there, and this record's standard is that a hidden avatar leaks nothing to the viewers it is hidden from. Filtered (question 6).
- **Hiding scripts' view of hidden avatars** (sensors, `llGetAgentList`): against Second Life's documentation and a script contract. Rejected.

## Consequences

- **New in the region**: the zone record on each presence and its computation (point 1); `ParcelPrivacy.MaySee`; the checks in the senders of point 2, with a guard test of the list; the transitions of point 4, with the client's drop of queued updates for the ids it kills; the `parcel_privacy` map of `AgentPosition` and the child agent's reported zone; the sound rule (point 7) in `SoundModule` and the attachment sound paths; the per-viewer "without its sound" flag on a prim update; `SoundTrigger`'s ids set on the region; `ChatModule` on zones.
- **Nothing new on the wire to viewers**; one optional field between regions; no table, column, setting or stored format; no new metric (nothing here is a quantity an operator acts on; the measurements below are taken once, by tests).
- **Docs**: `docs/crossings.md` "What the land holder decides" gains seeing, the line, sounds and the border; compatibility row 172 (unreleased) loses "nothing filters a sound by them in this release", and a new row says what is now hidden and filtered, what is not (objects, scripts, physics), and the stronger-than-SL choices; `docs/upgrading.md` (the 10.1 part) and the release notes, including the mixed-window line; `docs/security.md` (the field); `docs/viewer-validation.md` (the owner's checks below).
- **What residents see**: avatars on a closed parcel vanish for everyone outside it and reappear when they leave, with their attachments; from inside, nothing outside is seen; above 50 m everyone is visible; a closed parcel's avatars are on no outside minimap or people list; a gesture or attachment sound obeys the parcel's avatar sound options for everyone.

### The build (Sonnet), stage by stage, tests first

Each stage starts with its tests, red, then the code that makes them pass. Region tests use `tests/Halcyon.Region.Tests` with `MockClientAPI` recording what each viewer is sent; chat tests stay in `ChatParcelPrivacyTests`.

1. **The zone and the rule.** `ParcelPrivacy.ZoneOf` (no land, an open parcel, a closed parcel below and above the line, the edge cell, a ground that rises under the avatar) and `MaySee` (both open, the same closed parcel, closed and open, two closed parcels, above and below the line on one closed parcel, a child agent with and without a reported zone, itself). The presence's record, computed each frame and before a position send. `ChatModule` on zones; its tests gain the line (an avatar above 50 m on a closed parcel chats with outsiders, question 5).
2. **The senders.** For each row of point 2's table, a test that an observer outside a closed parcel is sent nothing about an avatar inside (no avatar data, terse update, appearance, animation, attachment prim, object animation, override, viewer effect, coarse entry, map dot; `RequestPrim` for an attachment answered as unknown), the reverse, and that the same parcel and both open are as today. A camera inside the parcel reveals nothing. The guard test of the send sites.
3. **The transitions.** Walk in: the observer outside receives the last outside terse update, then one kill with the avatar's and its attachments' ids, and never a position inside (an ordering test that records the client's queue). Walk out: full update, appearance, animations and every attachment, once, even straight after walking in (the kill was not a permanent one). An attachment update queued in the client before the kill never leaves after it (`LLClientView` tests beside `PauseUpdatesAndFlushTests`). Toggle off and on with avatars on both sides. Teleport within the region into a closed parcel: a kill and no update. A rider whose vehicle crosses the line: the rider killed, the vehicle not. A rider crossing a region border onto a closed parcel: never shown outside. Crossing the 50 m line. A terrain edit that moves the line. A join and a subdivision. The held avatar of ADR 0048, if that is merged by then: hidden on a closed parcel from the acceptance, and the takeover changes nothing for an outside viewer.
4. **The border.** `AgentPosition` with and without `parcel_privacy` (a golden of the packed map); a child agent's reported zone hides a region's avatars from that viewer and is applied at once when it changes; an update sent at once when the root's zone changes; two scenes in one process, and a fake neighbour on the endpoint; a neighbour of 10.0.x (no field) reads as open.
5. **Sounds.** `SoundTrigger`'s ids set to the sender; the rule's table (everyone; group only with a member and a non-member, speaker inside and outside; no one, the land owner included; the speaker's parcel restricting; the listener's; both; a child agent listener with a reported parcel); an attachment's looping sound absent from the update to a listener who may not hear, and sent again when it may; `SeeAVs` hiding sounds (question 1); object sounds untouched; `SoundLocal` untouched.
6. **Docs** (Consequences) and the viewer checks.

**The measurements** (explicit tests that print, as `ChatRelayRateMeasurement` does; numbers into `docs/crossings.md`): the time of 64 observers' terse updates of one avatar with and without the check (expected within noise); the transition of one avatar wearing 10 attachments against 63 others (the fan-out, once); the coarse location tick with 64 avatars, half on a closed parcel (per-observer lists); one attachment sound to 64 listeners on four parcels with the group test.

**A fresh-context review** after the last stage, which checks this record's standard: a hidden avatar leaks nothing to the viewers it is hidden from (no update, sound or chat), checked against the guard test's list.

### The owner's checks in a real viewer (for `docs/viewer-validation.md`)

Firestorm's OpenSim build and Cool VL Viewer, two accounts (Test User and Test Friend), a parcel of Test User's with "Avatars on other parcels can see and chat with avatars on this parcel" off:

1. Test Friend outside watches Test User walk in: Test User and every attachment vanish at the line, no ghost attachment is left, the name tag goes, the minimap dot and the people list entry go. Walking out: Test User reappears complete, animating, with attachments in place.
2. From inside, Test User sees no one outside, on screen, minimap or people list; camming out shows no one; Test Friend camming in shows no one.
3. Toggling the option with both present: each vanishes and reappears for the other at once.
4. A teleport into the parcel: no flash of the arriving avatar for the viewer outside.
5. Flying above 50 m over the parcel: visible to both; dropping below: hidden.
6. A vehicle with Test User seated driven across the line: the rider vanishes, the vehicle goes on.
7. The same at a region border (the parcel's edge on the border): both directions.
8. Avatar sounds with Everyone off and Group on: a gesture sound and an attachment's looping sound from the non-member are not heard on the parcel, and the member's are; with both off, none.

### Does it fit a minor, and its size

Yes, by ADR 0047: one optional field between regions with the fallback of 10.0.x's behaviour, nothing new to viewers, nothing stored. The script-visible behaviour is unchanged. The viewer-visible changes (hidden avatars, filtered sounds, a gesture's sound ids set by the region) are a new privacy feature of 10.1 and get compatibility rows.

**Estimate: three Sonnet sessions**: (1) the zone, the rule, chat on zones, the senders and their guard test (stages 1 and 2); (2) the transitions, the client's queue drop and the border field (stages 3 and 4); (3) sounds, the measurements and the docs (stages 5 and 6); then **a fresh-context review** and **the owner's walk in a real viewer**. The SL session of question 7, if the owner runs it, can go beside the build; what it contradicts is fixed in the decide step before the tag.

**Order with the held avatar (ADR 0048).** Both change `SceneView.cs`, `ScenePresence.cs` and `Scene.cs`. The held avatar's stage 1 is in review on its own branch; the build of this record starts on the integration branch **after that stage is merged**, so that its checks cover the acceptance and the takeover from the first commit and stage 3's held-avatar test can run. If it starts before, it rebases onto the merge and adds that test then. The semantic risk is small: the held avatar is shown and taken over through the senders this record checks, and its zone is its seat's.

## Questions for the owner

1. **Hidden avatars' sounds are not delivered to those they are hidden from** (point 7), although Second Life documents that hiding does not affect gesture sounds. Recommendation: yes. A sound at an avatar's position says someone is there; the land holder who hid the avatars expects that kept, and this record's standard is that a hidden avatar leaks nothing to the viewers it is hidden from.
2. **An avatar sound plays for a listener only when both the speaker's parcel and the listener's parcel allow the speaker** (point 7), until an SL check settles which of the two Second Life uses. Recommendation: yes; it meets both documented readings and is never weaker than either.
3. **"The group" is the parcel's group, and a speaker counts as a member whatever its active group** (point 7), as the parcel's group access already decides. Recommendation: yes.
4. **No one is exempt**: not the parcel's owner standing outside, not an estate manager, not a god, from the hiding or from "no one" in the sound options. Recommendation: yes; a land holder who wants to see in steps in, and an operator has the admin API.
5. **The 50 m line applies to chat as to seeing** (one zone; P1's chat rule changed in place before release), and not to the sound options. Recommendation: yes; Second Life documents the line for visibility, its option couples seeing and chat in one label, and two rules for one checkbox would let two avatars that see each other not hear each other.
6. **The minimap, the people list and the world map's green dots leave out hidden avatars** (point 2). Recommendation: yes; it is what "cannot be seen" means to a resident, and it is never weaker than Second Life whatever it does.
7. **Run check 110b's parcel parts (C and D) in Second Life** for the points the documentation leaves silent? Recommendation: yes, one short session by the owner on parcels the owner holds, while the build proceeds on this record's reading; the decide step narrows what it contradicts. In order of value: (a) whose avatar sounds "Everyone off" mutes (a non-member on the parcel heard from outside? one outside heard on the parcel?); (b) "no one" and the land owner's own sounds; (c) "group" with the group not active; (d) a hidden avatar's attachment and gesture sounds with only the see option off; (e) the minimap and the people list from outside; (f) whether the 50 m line holds for chat, and is measured from the ground under the avatar; (g) a rider on a vehicle crossing the line, and a driver and a passenger straddling it; (h) the camera camming in and out; (i) the world map's dots, look-at beams, and a friend with map rights. The reverse across a region border needs no check (BUG-4356 documents it).

## Evidence

- Halcyon at `d45256de`: `src/Halcyon.Region/CoreModules/Agent/SceneView/SceneView.cs` (`CheckForDistantAvatarsToShow`, `ShowEntityToClient`, `SendAvatarTerseUpdate`, `SendFullUpdateToOtherClient`, `SendInitialFullUpdateToAllClients`, `SendPresenceToUs`, `SendPartUpdate`, `CheckWhetherAttachmentShouldBeSent`, `ClearAllTracking`, `SendKillObjects`); `src/Halcyon.Region/Framework/Scenes/ScenePresence.cs` (`currentParcelUUID`, `_GetPosition`, `AbsolutePosition`, `Update`, `CheckForSignificantMovement`, `SendChildAgentUpdate`, `ChildAgentPositionUpdate`, `SendTerseUpdateToAllClients`, `SendTerseUpdateToClient`, `SendPhysicsTerseUpdate`, `CollectCoarseLocations`, `SendAvatarData`, `SendAppearanceToAllOtherAgents`, `SendAnimPack`, `SendFullUpdateForAttachments`); `Scene.cs` (`UpdateCoarseLocations`, `Broadcast`, `HandleViewerEffect`, `TestBelowHeightLimit`, `FastConfirmGroupMember`, `SendOutChildAgentUpdates`); `Scene.PacketHandlers.cs` (`RequestPrim`); `SceneObjectGroup.cs` (`SendGroupFullUpdate`, `SendGroupTerseUpdate`, `SendFullUpdateToAllClientsImmediate`); `SceneObjectPart.cs` (`AddFullUpdateToAllAvatars`, `AdjustSoundGain`, `PreloadSound`, `TrySendSound`, `SendSoundLimited`); `ObjectAnimationService.cs`, `GltfMaterialService.cs` (their flush per presence and part); `CoreModules/World/Sound/SoundModule.cs`; `CoreModules/World/Land/LandManagementModule.cs` (`SendAvatarLandUpdate`, `RefreshParcelInfo`, the overlay's `SoundLocal` bit), `LandChannel.cs` (`NON_PUBLIC_SAFETY_HEIGHT`); `CoreModules/World/WorldMap/WorldMapModule.cs` (item type 6); `CoreModules/Avatar/Chat/ChatModule.cs` (`ParcelAt`, `IsClosedParcel`, `AvatarChatIsKeptApart`); `ClientStack/LindenUDP/LLClientView.cs` (`SendCoarseLocationUpdate`, `GenerateObjectBlock`'s sound fields, `SendPlayAttachedSound`, `SendTriggeredSound`, the `SoundTrigger` handler); `src/Halcyon.Framework/ChildAgentDataUpdate.cs` (`AgentPosition.Pack`, `Unpack`); `src/Halcyon.Framework/LandData.cs` (`SeeAVs`, `AnyAVSounds`, `GroupAVSounds`); `database/upgrades/rdb/0006-parcel-privacy.sql`.
- The held avatar's work in progress (ADR 0048 stage 1, not yet on the integration branch when this was written) adds early returns for a held presence to `SceneView.CheckForDistantEntitiesToShow` and `SendPrimUpdates`, and calls `SendInitialFullUpdateToAllClients` and `SendPresenceToUs` at the acceptance and the takeover: the checks of point 2 cover those calls; the textual overlap is in `SceneView.cs`, `ScenePresence.cs` and `Scene.cs`.
- Firestorm (*Documented*, read 2026-12-07 at its checkout of 2026-11-23): `indra/llinventory/llparcel.cpp` (`unpackMessage`, `packMessage`); `indra/newview/llpanellandaudio.cpp`; `llfloaterland.cpp`; `lllocationinputctrl.cpp`; `llviewerparcelmgr.cpp` (`canHearSound`); `llviewermessage.cpp` (`send_sound_trigger`, `process_sound_trigger`, `process_attached_sound`, `process_kill_object`); `llviewerobject.cpp` (`markDead`); `llworld.cpp` (`getAvatars`); `skins/default/xui/en/strings.xml` (`LocationCtrlSeeAVsTooltip`), `notifications.xml` (`SeeAvatars`), `floater_about_land.xml` (the see-avatars tooltip, the avatar sound boxes).
- Second Life: the Knowledge Base article and wiki pages linked in "What Second Life documents"; check 110b's parcel parts have not been run.
