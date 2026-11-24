# Animated mesh (animesh)

Halcyon serves Second Life's animated mesh to the target viewers ([ADR 0022](adr/0022-viewer-support-target.md), handoff brief 15, session 2): a linkset of rigged mesh that a resident marks as an
animated object, a script in it that starts animations (`llStartObjectAnimation`), and every viewer that sees it draws it moving. A pet, a creature, a rigged vehicle part: the object is not an
avatar and has no avatar's cost, but it has a skeleton that animations drive.

This page is the protocol as read from the viewers' source, what Halcyon stores, the rules it applies and why, and what it leaves open. Every claim about Second Life or a viewer carries a level:
**Documented** (read in the viewer's source with the file and function, or on the LSL wiki), **Recalled** (not read; nothing here rests on one for a behaviour) or **Measured** (run in Second Life).
**None is Measured yet**: the check request for the functions is written and waits for the owner's visit to Second Life (request `15-animesh`); the viewer read is
Firestorm's `master` (the OpenSim build), on 2026-11-20.

## What a viewer does

**Documented** (Firestorm: `llprimitive.h`, `LLNetworkData` and `LLExtendedMeshParams`; `llprimitive.cpp`, `LLExtendedMeshParams::pack` and `LLNetworkData::isValid`; `llvovolume.cpp`, `LLVOVolume::setExtendedMeshFlags`,
`isAnimatedObject` and `canBeAnimatedObject`; `llpanelvolume.cpp`, `LLPanelVolume::onCommitAnimatedMeshCheckbox` and its `refresh`; `llviewerobject.cpp`, `LLViewerObject::parameterChanged`, `unpackParameterEntry`,
`updateControlAvatar`, `getAnimatedObjectMaxTris`; `llviewermessage.cpp`, `process_object_animation`; `llcontrolavatar.cpp`, `LLControlAvatar::updateAnimations`; `llagentbenefits.cpp`,
`LLAgentBenefits::getAnimatedObjectLimit`; `llviewerregion.cpp`, the capability names it asks for):

- **The mark is an extra parameter.** An object update carries an "extra parameters" blob: a count, then for each parameter its type (16 bits), its size (32 bits) and its data, all little-endian. Animated mesh is the
  **extended mesh** parameter, **type `0x70`**, **four bytes**: one 32-bit flag word whose one defined bit (`ANIMATED_MESH_ENABLED_FLAG`, the value 1) marks the object animated. The viewer rejects a parameter of this type
  whose size is not 4 (`isValid`). Only the **root prim's** parameter means anything: `isAnimatedObject` reads the root's.
- **The Animated Mesh checkbox** (Edit > Features) sets the flag word and sends an `ObjectExtraParams` message (`ObjectLocalID`, `ParamType` `0x70`, `ParamInUse`, `ParamSize` 4, `ParamData`), always with
  the parameter *in use*: un-ticking it sends the word with the bit clear, not "not in use". The checkbox is enabled only for the root of a linkset the viewer may edit whose estimated triangles are within the
  region's budget, and, for an attachment, only when the avatar wears fewer animated objects than the region allows.
- **The region reads back the mark** in the extra parameters of every object update (a viewer marks every parameter not present as unused first, `LLViewerObject::processUpdateMessage`), so a viewer that is sent
  the object after the change, or that is sent it for the first time, sees it as it is. A viewer gives the object a **control avatar** (the skeleton the animations drive) when the root is marked animated **and** some mesh
  of the linkset is rigged (`updateControlAvatar`).
- **Animations are an `ObjectAnimation` message** (a UDP message, template flavour): the sender is a **prim's id**, followed by that prim's animation list (an animation id and a sequence number for each; a variable block for
  physical avatar events, not used here). The list is the prim's **whole** list: an empty one means none run. The viewer keeps one list per prim and joins the lists of the linkset (`LLControlAvatar::updateAnimations`; the same
  animation in two prims plays once, with the larger sequence number). It acts on a message only for a prim it knows that belongs to an animated object; the lists are kept by id, so a message that arrives **before** the object
  update is not lost: the control avatar reads the list when it is made.
- **SimulatorFeatures.** `AnimatedObjects` is a map: `AnimatedObjectMaxTris` (the triangle budget, read by the checkbox) and `MaxAgentAnimatedObjectAttachments` (how many an avatar may wear). In the OpenSim build
  they are read only from this map (Second Life's own regions use the agent's benefits).
- **The `ObjectAnimation` capability is asked for and never used.** The viewer lists the name among the capabilities it requests from a region (`llviewerregion.cpp`), and nothing in Firestorm's source gets or calls it. Halcyon
  registers no such capability; `capability-names.txt` is unchanged.

## What Halcyon does

**Lean towards Second Life.** The protocol is the viewers', so on the wire there is no choice. Where the wiki leaves a case open (below) Halcyon takes the plain reading and says so; the check request will say whether Second Life
agrees.

- **Marking an object animated.** The region takes `ObjectExtraParams` of type `0x70` only from someone who may edit the object (`CanEditObject` with the modify right, as every extra parameter), only for the **root** prim of a
  linkset, only as **exactly four bytes**, and keeps only the defined bit (any other bit is dropped, so a client cannot store a word the viewers do not define). Turning it on is also checked against the region's limits (below)
  and requires the root to be a **mesh** (below); a refused request changes nothing, is logged at Debug, and **only the viewer that asked** is sent the object as it is, which puts its checkbox back (a viewer that repeats a
  refused request costs the region one update to itself, and nobody else in view is sent anything). Un-ticking, and ticking an object that is already on, need no check. A child prim's request, and a malformed one, change
  nothing. Un-ticking an object **stops every animation it runs** and tells the viewers; so does a root that stops being a mesh (the build tool turning it into a plain shape).
- **Only a mesh can be marked.** The root prim must be a mesh (`SculptType` mesh with the sculpt parameter in use) **whose vertex count is known** (the region keeps it from the mesh's data at upload and when it reads the mesh
  asset on a rez; a mesh object stored before it was kept, or one whose mesh data could not be read, has none). **Documented** (Firestorm: `llvovolume.cpp`, `LLVOVolume::canBeAnimatedObject` and `getEstTrianglesMax`; `llpanelvolume.cpp`, `LLPanelVolume::refresh`): the
  viewer's checkbox counts triangles only for a mesh (a plain prim estimates as 0) and does not otherwise ask for one, so it would be enabled for a plain prim, which would be an animated object that gets round the triangle budget
  for free. The region refuses it (the checkbox is put back, as for any refusal). That a Second Life region refuses a non-mesh is **Recalled**, not read or measured; the rule is Halcyon's, taking the plain reading of "animated *mesh*".
  A mesh whose vertex count is not known cannot be checked against the budget, so it is refused too, until the region has read its data.
- **Running animations.** Each prim keeps its own list of running animations (animation id and a sequence number that rises with each start), as Second Life does ("started, stopped and tracked independently in each
  prim", the wiki) and as the viewer reads it. Starting one that is already running changes nothing: it is not a restart, and its sequence number does not change (the wiki: a non-looping animation stays in the list until
  stopped, and cannot be started again before). The list is not stored: it starts empty after a region restart, for a copy of the object, and for an object taken into inventory and rezzed (see "Owner decisions").
- **Telling the viewers.** A change marks its prim. At most once every **250 ms** (`UpdateIntervalMs`, from the region's frame loop) each marked prim is put in the queue of every viewer that has been sent that prim, and each
  viewer is sent the prims at the head of its queue, **no more than `MaxMessagesPerViewerPerInterval` (32) in one interval**: each prim's whole current list, as one `ObjectAnimation`, **as it is when its turn comes**. Changes
  inside the interval are merged, so what a viewer is told is the state at the end of the interval, and a prim that changes again while it waits keeps its place and is sent once, with its newest state. The queue is first in,
  first out (a prim that changes every interval cannot keep the others waiting), holds each prim once per viewer (so it is never longer than the prims that viewer has been sent), and is dropped with the viewer; a prim that is deleted
  or no longer in the viewer's view while it waits is skipped and costs no message. A viewer that is sent a prim for the first time (it arrives, or the prim comes into its draw distance, or a worn attachment is shown) is also
  told its list at that moment, right after the object update is queued (the update leaves in the client's update queue, so the list may reach the viewer first, and it is kept by id as above); that message is one for each prim the viewer is sent anyway and is not part of the budget. The message is reliable (it is a state, not a stream: a lost one would leave
  the viewer wrong). A prim that is not in a viewer's view is not sent to it.
- **The functions.** `llStartObjectAnimation(string)`, `llStopObjectAnimation(string)` and `llGetObjectAnimationNames()` act on the prim the script is in (function table 540 to 542):
  - `llStartObjectAnimation` takes the **name** of an animation in the prim's own inventory (**Documented**, the wiki), else a **built-in** animation's name (**Documented**, the viewer's keyword file, not the wiki), case
    insensitively as `llStartAnimation` does. **Never a key**: an animation is started by an item the object's owner put in it, not by an id a script was handed. A name that is not found is an error on the debug channel (**Documented**, the wiki). An item with that name that is not an animation is
    skipped, as if it were not there: a later item of that name that is an animation, or else the built-in animation of that name, is used. On an object that is not animated mesh it does nothing and says nothing (**Recalled**).
  - `llStopObjectAnimation` takes a name (as above) or an animation key (**Documented**, the wiki and the keyword file); stopping one that is not running, or on an object that is not animated, does nothing and says nothing
    (**Recalled**).
  - `llGetObjectAnimationNames` returns the animations running on this prim in the order they started (the wiki does not specify an order): the inventory item's name if the animation is in the prim's inventory,
    else the key as a string (**Documented**, the wiki; **Measured** on the Second Life beta grid for a built-in animation: its key, whatever the case of the name that started it). Empty on an object that is not animated mesh (**Recalled**).
  - No delay, 10 energy, as on the wiki; the energy is not charged (Halcyon has no energy).
- **No capability.** See above.

### Limits, and where they are set

`[AnimatedObjects]` in `Halcyon.toml` ([configuration.md](configuration.md)); the same settings are read by the region and by `SimulatorFeatures`, so a viewer is told what the region holds it to.

| Setting | Default | What |
| --- | --- | --- |
| `Enabled` | `true` | A region that does none omits `AnimatedObjects` from `SimulatorFeatures`, refuses the mark and runs no animation. |
| `MaxTriangles` | `100000` | Announced as `AnimatedObjectMaxTris` (the viewer's checkbox greys out above it). The region refuses an object that is **certainly** over it: it keeps each mesh's vertex count (stored at rez) and not its triangle count, and a mesh has at least a third as many triangles as vertices, so it refuses when the linkset's meshes have more than three times the budget in vertices (`AnimatedObjectRules.MinimumTriangles`). The viewer counts the real triangles, so a well-behaved viewer never asks for what this refuses and the exact limit is the viewer's. **Recalled** for Second Life: 100000 in the first release. |
| `MaxAgentAttachments` | `2` | Announced as `MaxAgentAnimatedObjectAttachments`. Enforced when an object that is worn is marked (the wearer's other marked attachments are counted), and when a worn object starts an animation: the wearer's marked attachments are within the limit in the order they were attached, so one **attached after the limit was reached is refused its animation** (an error on the debug channel), and taking an earlier one off makes room. **Recalled** for Second Life (1 in the first release). Attaching an object that is already marked is **not refused**: it is worn, and does not animate. An attachment whose wearer is not in the region cannot start an animation (there is nothing to count its limit against). |
| `MaxRunningObjects` | `100` | How many animated objects may have an animation running at once in the region (a linkset is one object). Starting one more is refused, with an error on the debug channel. |
| `MaxAnimationsPerPrim` | `16` | How many animations may run on one prim. |
| `UpdateIntervalMs` | `250` | The shortest time between two `ObjectAnimation` messages for one prim. |
| `MaxMessagesPerViewerPerInterval` | `32` | The most `ObjectAnimation` messages one viewer is sent in one interval (1 to 1000); the rest wait their turn in the following intervals. Mine, not Second Life's. |

**The flood limit.** A script that starts and stops animations in a loop changes a prim's list as fast as it runs; every observer would be sent a message for each change. Changes are coalesced instead (above), so
the cost to each observer is one message per prim per interval however fast the script runs (`ChangesInsideTheIntervalAreOneMessageWithTheStateAtTheEnd`: 2000 changes become one message; the harness counts the messages a
second viewer receives from a 1000-iteration loop), and `MaxRunningObjects` and `MaxAnimationsPerPrim` bound how many objects there can be and how long a list is. That bound is **per prim, not per object**: one animated linkset of 255
prims with a script in each could be 255 messages to each observer in one interval, so each viewer also has a **send budget** (`MaxMessagesPerViewerPerInterval`, above): a viewer is sent at most that many in an interval and the
others wait their turn, in order, instead of being dropped, so the viewer converges on the right state (`ALinksetOf255PrimsWithAScriptInEachCostsAViewerNoMoreThanTheBudgetAnIntervalAndEveryPrimIsToldInTheEnd`,
`AViewerEndsUpWithTheRightStateWhateverTheScriptsDidWhileItWaited`) and nothing queues without bound. At the default a 255-prim linkset that changes all at once is told over eight intervals (two seconds); lower the number and it is
slower and cheaper, raise it and it is quicker and dearer. An animated object is only sent to viewers that have it.

## What is stored

The mark is **one flag word on the root prim's shape**, `PrimitiveBaseShape.ExtendedMeshFlags` (only the animated bit is ever set):

- **The region database and the Thoosa snapshot** store the shape's extra parameters as a byte blob (`ExtraParams`) as they always did; the extended mesh parameter is written into that blob (type `0x70`, four bytes,
  the same layout the viewers use) **only when the word is not zero**, after the parameters that were always there. The snapshot has **no new field**, so an object that is not animated is stored byte for byte as before
  and the Thoosa byte-compatibility fixtures are unchanged; an object that is animated reads back animated. (The reader of the blob is now bounds-checked and moves past **every** parameter by the length it declares, whatever its type, instead of by the size
  its type is expected to have: a parameter of a type it does not keep is skipped, one of the extended mesh type whose size is not four is ignored without losing the ones after it, one of a known type shorter than that type needs
  is ignored, and one that claims more bytes than are left, or a blob that is cut short, ignores that parameter and everything after it and keeps what was read before it. A stored blob, hostile or damaged, never throws and
  never makes an object unloadable.) A region of an earlier version reads an animated object's blob without harm, since the new parameter is the last and it ignores a type it does not
  know: the object is simply not animated there, and is saved without the mark.
- **Object XML** (region archives, the viewers' export, inventory copies) gets an `<ExtendedMeshFlags>` element **only when the word is not zero**, so an object that is not animated has the same XML it always had; an
  archive that carries the element reads on a Halcyon that knows it, and on an older one the element is an unknown element and is ignored (the object is then not animated). **Only bit 0 is read**, whatever the
  element holds (`4294967294` reads as no mark, `4294967295` as the mark), and **a prim that is not a root loses the word** when its group is assembled from XML, Thoosa, the region database or a mesh upload (and when it is linked
  into another object), so a junk bit or a stray mark on a child never reaches a viewer or the next save.
- **No table, no column, no upgrade script.** `docs/compatibility.md` row 23 and `docs/upgrading.md` say so for operators.
- **The running animations are not stored** (see "Owner decisions").

## Security

- **Who may mark an object.** Anyone who may edit it, no one else: the request goes through the scene's edit permission, and the prim must be in the same linkset as the one the permission was asked about, so a viewer
  cannot make another agent's object animated by naming its prim (`SomeoneWhoMayNotEditTheObjectCannotMarkItAnimated`, and the harness `SomeoneElseCannotMarkTheOwnersObjectAnimated`).
- **What the viewer supplies is bounded.** Four bytes and one defined bit; a request for a child prim, a short or long parameter, a missing one, are refused; the stored word can only be 0 or 1. A request that would exceed
  a limit, or for a prim that is not a mesh, changes nothing and is answered by re-sending the object to the viewer that asked, and only to it.
- **The permission is the real module's** (`AnimatedObjectPermissionTests`, against the permissions module the simulator loads): the owner who may modify, a friend who was given the edit right (not for an avatar's attachment, which nobody but the wearer
  edits), a god where the grid allows them, and nobody else; an object that is no-modify to its owner cannot be marked by anyone but a god.
- **What runs is the owner's.** An animation is started by the name of an item in the prim's inventory (an item its owner holds), or a built-in. A script cannot start an animation by an asset key it was told, so it
  cannot make viewers load an animation asset the owner does not hold an item for.
- **Cost is bounded** by the settings above: the animations a prim runs, the animated objects that run, the messages each observer is sent, and the worn animated objects an avatar runs.
- **Observers.** A prim's animations are sent only to viewers that have been sent the prim, so a viewer is not told about, and cannot probe, objects outside its view (a hidden attachment of another avatar, a
  HUD, is never sent to it, and so neither is its list).

## Known limits

- **The running animations are lost** on a region restart, for a copy and for a take-and-rez (see below).
- **The triangle budget is checked only as a floor** (see the table).
- **Attaching an already animated object is not refused** when the wearer is at the limit: the limit is checked when the mark is set, and when an animation starts (an object attached after the limit was reached is told so on
  the debug channel and does not animate; one that was already running animations when it was attached keeps running them until they are stopped).
- **Linking and unlinking stop what no longer belongs to an animated object.** A prim that stops being part of an animated linkset (a child unlinked, an animated object linked under a root that is not animated, the mark taken
  off, the root no longer a mesh) has its animations stopped and its viewers are told its list is empty; it no longer counts against `MaxRunningObjects`. A child carries no mark (a root linked under another loses its own), so
  unlinking it later gives a plain object, not an animated one. A deleted object stops counting at once. (`AChildUnlinkedFromAnAnimatedLinksetNoLongerCountsAgainstTheLimit` unlinks a hundred and the limit is not
  filled; `TheCountOfRunningObjectsFollowsWhateverHappensToThem` checks the count against a count by looking, after a random mix of starts, stops, links, unlinks, unmarks and deletes.)
- **A mesh with no known vertex count cannot be marked** (see above).
- **The built-in animation names** come from `data/avataranimations.xml`, the same list `llStartAnimation` uses.
- **Physical avatar events** (the other block of the message) are not sent.
- **Real-viewer checks are the owner's** ([viewer-validation.md](viewer-validation.md), "Brief 15 session 2"). The harness cannot draw, and it has no rigged mesh.

## Tests

`AnimatedMeshParameterTests` (region tests: the blob's layout, short, truncated, over-long and hostile blobs for each parameter type, an unknown parameter before ours, the flag bit and its junk bits, a child that carries the
word, object XML with and without the element, the Thoosa round trip and its unchanged size), `AnimatedObjectServiceTests` (region: who may mark (with a permission lambda), what is refused, a mesh and only a mesh, the
animations and their limits, link and unlink, the attachment limit, what viewers are sent, the coalescing, the per-viewer budget, the 250 ms gate, the arriving viewer, a deleted object), `AnimatedObjectPermissionTests`
(region: the real permissions module: owner, owner without modify, stranger, an attachment, a god, a friend with and without edit),
`AnimatedObjectFunctionTests` (scripting: the three functions through the compiler and VM), `SimulatorFeaturesModuleTests` and the harness's `SimulatorFeaturesTests` (the keys), and `AnimatedMeshTests` in the headless viewer
harness (`tests/Halcyon.ViewerTests`: the checkbox's packet as the viewer sends it and what a second viewer's updates carry, the owner against someone else, a script's animation to a second viewer and to one that arrives
later, a stop, and the loop that must not flood). A harness viewer cannot make a mesh (the region will not turn a prim into one, and the mesh upload needs a money module the harness does not have), so the tests write a mesh object with the region's serializer as the object asset a take stores, point an inventory item at it, and rez it.

## Owner decisions

1. **Running animations are not stored.** A pet whose script started its animation in `state_entry` is animated again after a restart only if the script runs `state_entry` again (script state persists, so it does not). Storing
   them is possible (a list on the prim, in the blob or a new field), but whether Second Life keeps them across a restart, a take and a rez is not known (procedure step 7 asks it), so Halcyon does not guess.
   Recommended: wait for the check; scripts that must have an animation running should start it in `on_rez` and `changed(CHANGED_REGION_START)`.
2. **The defaults of the limits** (100000 triangles, 2 worn, 100 running objects, 16 animations a prim, 250 ms) are Recalled (the first two) or mine (the others); they are settings, not decisions of the code.
3. **The key for start.** `llStartObjectAnimation` refuses a key, as `llStartAnimation` does. The wiki says a name only; the check asks what Second Life does.
4. **Only a mesh can be marked.** The viewer would let a plain prim through its checkbox for free (see above); Halcyon refuses it. Whether Second Life does is **Recalled**. Recommended: keep it; it costs a real animesh
   object nothing.
