# 0010. Damage and health: Second Life's damage system as documented; damage waits a moment for the target's own scripts, health belongs to the avatar and crosses with it, and damage is on where Second Life says it is

- Status: Accepted (2026-12-08, every recommended answer); amended 2026-12-08 (A1 to A9: see "Amendments").
- Date: 2026-12-08
- Decided by: the owner, on acceptance (the 10.1 release's damage item, handoff brief 123 item B6, batch S2-2 of the LSL parity work; the design is the worker's)
- Builds on: [ADR 0047](../../adr/0047-rolling-upgrades-within-a-major.md) (a minor only adds: points 2, 3 and 4), [ADR 0045](../../adr/0045-region-crossings-move-authority-with-the-crossing.md) (one region holds an avatar's authority), [ADR 0048](../../adr/0048-a-slow-rider-never-holds-a-vehicle.md) (a held avatar cannot be hurt), [ADR 0049](../../adr/0049-a-closed-parcel-hides-its-avatars-and-the-avatar-sound-options-are-obeyed.md) (point 8: a hidden avatar is absent to scripts), ADR physics/0008 (the avatar is a body, and a hit already pushes it), scripting/0008 (point 5: `SIT_FLAG_NO_DAMAGE` waits for this record), scripting/0004 (the rezzer, and how a new prim value is stored)
- Read with: [lsl-coverage.md](../../lsl-coverage.md) (batch S2-2, and the rez flags that wait for it), [ADR 0022](../../adr/0022-viewer-support-target.md) (the target viewers), [ADR 0019](../../adr/0019-one-admin-api-opaque-tokens.md) (the admin API)

## Context

Every Second Life claim below carries its level. **Documented** means the page or file named says so and nobody ran it. **Recalled** means someone believes it. Nothing here is Measured. A decision rests only on Documented claims. Where the documents are silent or disagree, the text says so and gives Halcyon's own choice with its reason.

### The names (Documented: Linden Lab's `lsl_definitions.yaml`, read 2026-12-08)

- **Five functions**: `llSetDamage(float damage)` (id 157, range -100 to 100), `float llGetHealth(key id)` (552), `list llDetectedDamage(integer number)` (554), `llAdjustDamage(integer number, float new_damage)` (555) and `llDamage(key target, float damage, integer damage_type)` (671). None has a delay.
- **Three events**: `on_death()`, `on_damage(integer num_detected)` and `final_damage(integer num_detected)`.
- **Twenty-six constants**:
  - `COMBAT_CHANNEL` (2147483646, which is 0x7FFFFFFE) and `COMBAT_LOG_ID` (the key `45e0fcfa-2268-4490-a51c-3e51bdfe80d1`);
  - `DAMAGEABLE` (0x20), a detected type and a sensor filter;
  - sixteen damage types: `DAMAGE_TYPE_IMPACT` (-1), `DAMAGE_TYPE_GENERIC` (0), `DAMAGE_TYPE_ACID` (1), `DAMAGE_TYPE_BLUDGEONING` (2), `DAMAGE_TYPE_COLD` (3), `DAMAGE_TYPE_ELECTRIC` (4), `DAMAGE_TYPE_FIRE` (5), `DAMAGE_TYPE_FORCE` (6), `DAMAGE_TYPE_NECROTIC` (7), `DAMAGE_TYPE_PIERCING` (8), `DAMAGE_TYPE_POISON` (9), `DAMAGE_TYPE_PSYCHIC` (10), `DAMAGE_TYPE_RADIANT` (11), `DAMAGE_TYPE_SLASHING` (12), `DAMAGE_TYPE_SONIC` (13) and `DAMAGE_TYPE_EMOTIONAL` (14);
  - `OBJECT_HEALTH` (50), `OBJECT_DAMAGE` (51) and `OBJECT_DAMAGE_TYPE` (52) for `llGetObjectDetails`;
  - `PRIM_DAMAGE` (51, a float and an integer) and `PRIM_HEALTH` (52, a float) as prim parameters;
  - `REZ_DAMAGE` (8, a float) and `REZ_DAMAGE_TYPE` (12, an integer) for `llRezObjectWithParams`.
- Names Halcyon already has that this system gives a meaning: `PARCEL_FLAG_ALLOW_DAMAGE` (0x20), `REGION_FLAG_ALLOW_DAMAGE` (0x1, "the region is entirely damage-enabled"), `SIT_FLAG_NO_DAMAGE` (0x20), and the rez flags `REZ_FLAG_DIE_ON_COLLIDE` (0x8), `REZ_FLAG_NO_COLLIDE_OWNER` (0x20) and `REZ_FLAG_NO_COLLIDE_FAMILY` (0x40).

### What Second Life does (Documented: the Second Life wiki, read 2026-12-08; the page is named with each claim)

**Where damage is on.**

- A parcel set to "Damage" or "Not Safe" lets residents be harmed there (`Damage`). `PARCEL_FLAG_ALLOW_DAMAGE` says a parcel allows damage (`llGetParcelFlags`). `REGION_FLAG_ALLOW_DAMAGE` says the region is **entirely** damage-enabled (`llGetRegionFlags`).
- A sensor with `DAMAGEABLE` must not find avatars or objects on land without damage (the simulator release notes of 2024-11-12, a fix).

**Health.**

- An avatar has health shown as a percentage. At 0 it is teleported home. Nothing is lost and death is not permanent (`Death`, `Damage`).
- A collision damage of 100 or more kills a fully healthy avatar, and a negative damage heals (`llSetDamage`). So an avatar's health runs from 0 to 100.
- Health regenerates at a rate the region sets (`health_regen_rate`, "hitpoints per second", on `llGetEnv`). The page gives the default as "1/6s", which reads as one point every six seconds.
- An object has a health value, `PRIM_HEALTH`, which starts at 0. Only `llSetPrimitiveParams` and `llSetLinkPrimitiveParams` change it. Damage to an object never changes it: the object's scripts keep it themselves. An object has no death event and gets no death line in the combat log (`PRIM_HEALTH`, the category page `LSL Combat2`, `Combat Log`).
- `llGetHealth(id)` answers the health of an avatar or an object in the region. A resident's note on the page says it seems to answer for avatars in neighbouring regions too.

**Sources of damage.**

- **A collision.** `llSetDamage`, `PRIM_DAMAGE` and `REZ_DAMAGE` set the damage a prim delivers when it hits. It is a prim property and applies even with no running script. It is limited to 100 (`llSetDamage`, `PRIM_DAMAGE`).
  - The prim must not be phantom or volume-detect. The avatar must be on land where damage is on. The object "does not need to be on or even partially over damage enabled land".
  - When the damage is delivered, "the object will die without calling the collision events".
  - If the object hits a physical object that avatars sit on, "damage will be distributed to all seated avatars".
- **A script.** `llDamage` "delivers damage to tasks and agent in the same region", and may exceed 100 (`llDamage`).
  - "The prim containing the script and the prim receiving the damage must both be in damage enable parcels."
  - "Targeting a seated avatar will redirect damage to the object the avatar is sitting on."
  - Calls are throttled to "≤10/30sec per recipient". Going over shouts an error on the debug channel and the script runs on. There is no throttle when the recipient wears the attachment, when the recipient sits on the object, when the damage is negative, and when "the source is an object owned by a parcel owner or land group". The page was last edited on 2024-08-05.
- **The simulator.** `DAMAGE_TYPE_IMPACT` is "system damage generated by impact with land, terrain, or a prim" (the definitions file, `Damage Types`). No page gives its rule or its numbers.
- **Damage types** are a number carried with the amount. The sixteen are "a convenience and a suggestion", and a script may use any other number (`Damage Types`).

**Who may change incoming damage.**

- `on_damage(num_detected)` runs in the target, "an object, vehicle, or attachment", after damage is inflicted and before it is applied. The `llDetected*` functions describe the source. `llDetectedDamage(n)` answers `[damage, type, original damage]`, and `llAdjustDamage(n, new_damage)` changes the amount (`on_damage`, `llDetectedDamage`, `llAdjustDamage`, the category page).
- `on_damage` runs only if the region allows damage adjustment (`llAdjustDamage`, `on_damage`).
- `on_damage` does not run when the source is an attachment on the avatar itself, or the object the avatar sits on. `final_damage` still does (`llDamage`).
- `llAdjustDamage` outside `on_damage` shouts an error. A negative index is not supported, and an index out of range fails silently (`llAdjustDamage`).
- `final_damage(num_detected)` runs "after all on_damage events in all scripts and attachments have processed", when the damage has been applied to the avatar or distributed to the seated avatars (`final_damage`).
- `on_death()` runs in every attachment of an avatar whose health reaches 0 (`on_death`).

**The combat log** (`Combat Log`, `COMBAT_CHANNEL`, `COMBAT_LOG_ID`).

- The region says what happened on `COMBAT_CHANNEL`, region-wide, with `COMBAT_LOG_ID` as the speaker's key. A message is a JSON array of events, and the region may hold a message up to one second to batch it.
- A `DAMAGE` event has `damage`, `initial`, `type`, `source`, `target`, `owner`, `rezzer` and `modifications`. A modification has `task_id` and `events`, each with `new_damage` and `script` (the script's name).
- A `DEATH` event has `type`, `source`, `source_pos`, `target`, `target_pos`, `owner` and `rezzer`.
- Scripts may write to the channel with `llRegionSay` unless the region restricts it. `OBJECT_DEATH` is a convention among scripters, not a system event.

**Region settings** (`llGetEnv`, the category page). Region owners and estate managers set them in the viewer's region debug console, and a script reads them with `llGetEnv`:

| Name | Meaning | Default |
| --- | --- | --- |
| `allow_damage_adjust` | scripts may adjust damage | allowed |
| `restrict_combat_log` | scripts may not write to the combat log | not restricted |
| `restore_health` | health goes back to 100 on death | on |
| `invulnerability_time` | seconds after a death in which the avatar can neither deal nor receive damage | 0.0 |
| `damage_throttle` | the most damage one source may do to one target in one second | 0.0 (none) |
| `health_regen_rate` | points per second | "1/6s" |
| `death_action` | 0 teleport home, 1 the parcel's landing point, 2 the region's telehub, 3 nothing | 0 |
| `damage_limit` | the most damage one event may do; 0 is no limit | not given |

**Where the documents are silent or disagree.**

- **Silent**: whether health follows an avatar through a crossing, a teleport or a login; whether health regenerates off damage land; the order in which several scripts' adjustments count; what happens when an `on_damage` handler is slow; whether "distributed to all seated avatars" means each gets the whole amount or a share; whether a damage prim dies when it hits a damageable object; what `llGetHealth` answers for a key that is not there; whether a prim's damage and health survive a take and a rez; the speaker's name on the combat log; and the rule and numbers of impact damage.
- **Disagree**:
  - The `llDamage` page gives the throttle as 10 calls in 30 seconds. Linden Lab's release notes of 2024-11-12 and 2024-11-25 list "llDamage throttle is way too aggressive" as resolved, and do not give the new rule.
  - The wiki and the definitions file limit collision damage to 100. The same release notes list a request to remove that limit from `REZ_DAMAGE` as resolved, and do not say how.
  - The `llDetectedDamage` page says it works only in `on_damage`. The `final_damage` page, the definitions file and the wiki's own object-health example use it in `final_damage`.
- **Recalled, and used for nothing**: that Second Life's old system hurt an avatar that fell far, and that every avatar on a hit vehicle took the whole damage.

### What the target viewers show (Documented: the viewer's source, read 2026-12-08)

- The viewer shows the damage icon and the health percentage when **the region's flag or the parcel's flag** is set (`LLViewerParcelMgr::allowAgentDamage` in `indra/newview/llviewerparcelmgr.cpp`).
- Health arrives in `HealthMessage`, one float, shown as a whole percentage. A drop plays a sound (`process_health_message` in `indra/newview/llviewermessage.cpp`, `LLStatusBar::setHealth`).
- The viewer counts a death when an alert has exactly the text "You died and have been teleported to your home location" (`process_special_alert_messages`).
- The estate window's region tab has one checkbox, "Allow Damage", read from and written to the region's flag (`indra/newview/llfloaterregioninfo.cpp`).
- A viewer shows nobody else's health. There is no message for it.

### What Halcyon has today (read 2026-12-08, on this branch)

- **A parcel flag and a region switch, combined with AND.** An avatar can be hurt only on a parcel with the damage flag **and** in a region whose `allow_damage` setting is on (`LandManagementModule.SendAvatarLandUpdate`, `LandObject`). The region setting is **on by default**. The result is kept on the avatar as `Invulnerable`, refreshed when the avatar changes parcel or the parcel is edited.
- **The viewer is told the region is entirely damage-enabled** wherever the region switch is on, which is nearly everywhere. So the viewer shows the damage icon and "100%" on land where nothing can hurt, and `llGetRegionFlags` sets `REGION_FLAG_ALLOW_DAMAGE` there.
- **One source of damage, and no script has a say in it.** A prim that touches a vulnerable avatar costs it its speed times its mass, as a share of 3000 (`ScenePresence.CalculateDamage`: 3000 kg·m/s is death; under one point is nothing). Nothing else hurts: there is no damage set by a script, no fall damage and no healing. Health never regenerates.
- **Death** is the `CombatModule`: an alert ("You died!", "You got killed by ...", "You fragged ..." to the other avatar), health back to 100, and a teleport home. A bot that is teleported home is removed from the region.
- `llSetDamage` is a stub that shouts "not implemented". The parity work's own note said Halcyon had "the damage flag and its `llSetDamage` push" to reuse: there is no such code. What exists is the collision rule above.
- **Avatars that cannot be hurt**: one whose crossing is not finished (provisional) and one held for a late viewer (`ScenePresence.CanBeDamaged`, ADR 0045 point 2, ADR 0048).
- **A seated avatar has no body.** A hit lands on what it sits on (scripting/0008, Context). `SIT_FLAG_NO_DAMAGE` is stored and does nothing yet.
- **A hit already pushes an avatar** by the two-body impulse of ADR physics/0008. Damage is not part of it.
- **Scripts.** A queued event carries its detected-object data (`DetectVariables`, protobuf members 1 to 27) in the script's saved state. A new event is a row added to Phlox's event table, and a script's current handlers reach its prim as an event mask (`SetScriptEventFlags`). A script's queue holds 64 events. Script events run on the script engine's own thread, never on the physics thread or the region's frame.
- **The rez flags** `REZ_FLAG_DIE_ON_COLLIDE`, `REZ_FLAG_NO_COLLIDE_OWNER` and `REZ_FLAG_NO_COLLIDE_FAMILY` are accepted and do nothing, and `REZ_DAMAGE` and `REZ_DAMAGE_TYPE` refuse the call, all "until the damage batch" (`lsl-coverage.md`).
- **The viewer's region console** answers `help` and nothing else, by decision: there is no remote console. An operator changes a running region through the admin API.
- **Region settings** are one row of `regionsettings`. A region of 10.0.x writes that row whole, so it would reset a column it does not know. ADR 0047 says new state that two versions rewrite goes in a table of its own.

## Decision

1. **The set**: the five functions, three events and twenty-six constants above, each with Second Life's value. `llSetDamage` stops being a stub. **Halcyon adds no name of its own.** The eight region settings are read with `llGetEnv` under Second Life's names. `SIT_FLAG_NO_DAMAGE`, the three rez flags, `REZ_DAMAGE` and `REZ_DAMAGE_TYPE` start to act.

2. **Where damage is on: Second Life's rule.** Damage is on at a place when **the region is entirely damage-enabled, or the parcel there allows damage** (question 1). One function answers it for a position, read at the moment of the hit. The cached `Invulnerable` flag goes.
   - **The region's "entirely damage-enabled" switch is new, and starts off.** It is what the estate window's "Allow Damage" checkbox reads and sets, what the viewer is sent as the region's flag, and what `REGION_FLAG_ALLOW_DAMAGE` answers. So after the upgrade the viewer shows the damage icon only where damage is on.
   - **Today's `allow_damage` setting keeps one job, so that no land becomes dangerous by upgrading.** A region where it is **off** stays without any damage, whatever its parcels say. That state ends the first time an estate manager ticks "Allow Damage" (which turns it on along with the new switch). Unticking afterwards clears the new switch only. A region where it is on, which is nearly all of them, follows the rule above. Damage there is on exactly where it is today: on parcels with the flag.
   - A parcel's flag applies at every height.
   - **There is no estate setting for damage**, in Second Life's documents or in Halcyon. The estate window's checkbox is the region's.
   - **A no-damage parcel beside a damage parcel**: the target's position decides, as one point. An avatar on the safe side cannot be hurt by anything. An avatar on the damage side can be hit by a damage prim that came from the safe side (Second Life documents that the prim's own land does not matter), and not by `llDamage` from the safe side (point 8).

3. **An avatar's health** is a number from 0 to 100 that belongs to the avatar's presence in the region that holds its authority.
   - **It is kept in memory and never stored.** A login starts at 100.
   - **It follows the avatar** through a crossing and a teleport, as two optional fields of the avatar's message (point 17). Without that, a step over a border or a teleport out and back would heal. The documents are silent, and question 4 asks.
   - **It regenerates everywhere**, at the rate of the region the avatar is in (`health_regen_rate`, default one point every six seconds, 0 for never). The region computes it from the time passed when health is read or changed. No timer runs for a healthy avatar.
   - **The viewer is told** with `HealthMessage` when the whole-number value changes, at most four times a second, and when the avatar arrives with less than 100. Only the avatar's own viewer is told.
   - An avatar that is provisional, held or in a teleport takes no damage, as today.

4. **A prim's damage and health are prim properties.**
   - **Damage**: an amount from -100 to 100 and a type, both 0 on a new prim. `llSetDamage(d)` sets the amount on the script's prim and leaves the type. `[PRIM_DAMAGE, float, integer]` sets both on the prims named. `REZ_DAMAGE` and `REZ_DAMAGE_TYPE` set them on every prim of the rezzed object. An amount outside the range is clamped (Second Life documents the limit). A number that is not finite is taken as 0.
   - **Health**: any finite float, 0 on a new prim, set by `[PRIM_HEALTH, float]`. **The region never changes it and never acts on it.** An object "dies" only when its own script says so. This is Second Life's documented design.
   - **Reads**: `llGetHealth(id)` answers an avatar's health, or the health of the prim with that key. `OBJECT_HEALTH` answers the same. `OBJECT_DAMAGE` and `OBJECT_DAMAGE_TYPE` answer a prim's values, and 0 for an avatar. The gets of the two prim parameters answer what was set. **A key that is not in the region, and an avatar the script may not see (point 14), answer 0.0** (the documents are silent).
   - **Stored wherever a prim is stored, and only when not 0** (point 17), so a damage prim works with no script, as Second Life documents, and an object keeps its health over a restart.

5. **A damage event** is one record: the target, the amount, the type, the original amount, and the source as the `llDetected*` functions describe it (key, name, owner, group, position, rotation, velocity, type and rezzer). There are three sources:
   - **A collision** with a prim whose damage is not 0 (point 9). The source is that prim.
   - **`llDamage`** (point 8). The source is the calling script's prim.
   - **Impact** (point 15): the region's own damage, type `DAMAGE_TYPE_IMPACT`. The source is the prim that hit.

6. **Who can be a target, and where the damage goes.**
   - **An avatar on its feet** (or flying, or sitting on the ground) where damage is on: the damage is the avatar's.
   - **An avatar seated on an object** has no body. A collision reaches its object, and `llDamage` aimed at it is **redirected to the object** (Documented).
   - **An object** takes a damage event when it has a running script whose current state handles `on_damage` or `final_damage`, or when avatars sit on it. Any other object takes none, and the hit is an ordinary collision. Whether damage is on is read at the object's root position, for the object and for everyone seated on it.
   - **Damage that reaches an object with seated avatars is delivered to each of them, in full**, after the object's own scripts have had their say (point 7). An avatar on a sit target with `SIT_FLAG_NO_DAMAGE` is left out. The documents say "distributed" and no more. Each in full is the reading that does not make a full vehicle into armour, and the SL check asks.
   - **An invulnerable avatar** (`invulnerability_time` after a death, 0 by default) receives nothing, and damage whose source it owns is dropped.

7. **Damage waits one moment for the target's own scripts.** Second Life applies damage only after every `on_damage` handler has finished. Halcyon's scripts run on their own thread, so the region holds the damage until they are done, within a bound:
   1. Damage events for one target are gathered for one region frame into a **batch** of at most 64 events. Later events wait for the next batch.
   2. If the region allows adjustment, `on_damage(n)` is posted to every script **in the target** that handles it: the avatar's attachments, or the object's own prims. Nobody else's script ever has a say. An event whose source is the avatar's own attachment, or the object the avatar sits on, skips this step (Documented).
   3. In the handler, `llDetectedDamage(i)` answers `[current amount, type, original amount]` and `llAdjustDamage(i, new)` replaces the current amount with any finite number. A later script sees an earlier script's change, and the last change stands. The order between scripts is not defined, as for every event. Each change is recorded for the combat log.
   4. **The batch settles** when every script it was posted to has finished its handler, **or 0.25 seconds after the post, whichever comes first** (question 5). A script that is slow, asleep, or has a full queue loses its say. After the settling, `llAdjustDamage` for that batch does nothing.
   5. The region's limits are applied to the settled amounts (point 13). Then the damage is **applied**: an avatar's health changes and its viewer is told. An object's riders each take it. An object's own health is not touched.
   6. `final_damage(n)` is posted to the target's scripts that handle it, and to the attachments of each rider who took the damage. `llDetectedDamage` works there too. The combat log gets its lines (point 11). An avatar whose health reached 0 dies (point 10).
   - A target with no handler, and a region that does not allow adjustment, skip steps 2 to 4. The damage is applied in the next frame.
   - **Damage is applied on the region's frame only**, never on the physics thread or a script's.
   - A target that leaves the region, dies or is removed drops its open batch. Nothing is applied by a region that no longer holds the target.
   - `llAdjustDamage` outside `on_damage` shouts on the debug channel. A negative index or one out of range does nothing (Documented). `llDetectedDamage` outside the two events answers an empty list.

8. **`llDamage(target, damage, type)`** delivers a damage event when all of these hold. Otherwise it does nothing and says nothing, except for the throttle:
   - The target is a root avatar of this region that the script may see (point 14), or an object here. **A script can never damage anything in another region** (Documented: "in the same region").
   - **Damage is on at the script's prim and at the target** (Documented). An attachment is where its wearer is.
   - The amount is finite. It may exceed 100, and a negative amount heals. The type is any integer.
   - **The throttle.** The two Linden documents disagree and the newer one withholds its number, so Halcyon chooses its own: for each calling object and each recipient, **20 calls at once, refilled at 10 a second**. That is a fast automatic weapon, and no load for a region. Over it, the call is dropped and the script is told on the debug channel, at most once a second, and runs on. The documented exemptions hold: the recipient wears the attachment, the recipient sits on the object, the damage is negative, or the object belongs to the parcel's owner or is owned by or set to the parcel's group.

9. **Collisions.**
   - A prim with a damage that is not 0, not phantom and not volume-detect, **delivers it when it touches** an avatar where damage is on, or an object that takes damage events (point 6). Where the prim itself stands does not matter (Documented). The touching prim's own value is used.
   - **The object is then deleted at once, whole, and its scripts get no collision event for that touch** (Documented for an avatar; taken to hold for an object target too). It delivers once: a second touch in the same frame delivers nothing.
   - A touch that delivers nothing is an ordinary collision, and the object lives: an avatar on safe land, an invulnerable avatar, an object that takes no damage events, terrain.
   - A prim with damage, and an object with an `on_damage` or `final_damage` handler, are told of their collisions even when no script asked for collision events.
   - **The rez flags start to act**, kept as three new bits of the root prim's server flags (point 17): `REZ_FLAG_DIE_ON_COLLIDE` deletes the object at its first collision of any kind. `REZ_FLAG_NO_COLLIDE_OWNER` and `REZ_FLAG_NO_COLLIDE_FAMILY` give no collision event and no damage with the object's owner, or with objects of the same rezzer. The bodies still collide (Documented).
   - **A damage prim that crosses a border keeps its damage**, which travels with the prim (point 17), and delivers under the rules of the region it is in when it touches. An avatar is hurt only by the region that holds it. A prim still in the region behind cannot hurt an avatar that has crossed, and an avatar in the middle of a crossing takes nothing.
   - An attachment never delivers collision damage: it has no body.

10. **Death.** An avatar dies when its health goes from above 0 to 0. In this order:
    1. The combat log gets a `DEATH` event, sent at once.
    2. `on_death()` is posted to every script in the avatar's attachments that handles it. Nothing else happens to the attachments or their scripts: they stay worn and go where the avatar goes.
    3. Health goes back to 100 if `restore_health` is on (the default).
    4. `invulnerability_time` starts, if it is not 0.
    5. **The region's `death_action`** (question 6):
       - **0, the default: home**, as Second Life documents. The avatar is sent the alert "You died and have been teleported to your home location", the exact text the viewers count, and is teleported home as by the viewer's own "teleport home".
       - **1**: the landing point of the parcel the avatar is on. **2**: the region's telehub. A parcel with no landing point, and a region with no telehub, fall back to home.
       - **3**: nothing. The avatar stays, and a script may move or heal it (a scripted respawn).
    - A home that cannot be found leaves the avatar where it is, with its health restored, as a failed teleport home does today.
    - **Who is told**: the avatar (the alert and its health), its attachments (`on_death`), and whoever listens to the combat log. **Today's other alerts go**: "You fragged ...", "You got killed by ...", "You committed suicide!" and "You impaled yourself on ...". Second Life has one line, and the combat log now names the source for any script that wants to announce it.
    - **A bot** dies as an avatar does. Under action 0 it is removed from the region, which is what sending a bot home does today.

11. **The combat log.** The region says each settled damage event and each death on `COMBAT_CHANNEL`, to every listen in the region, with `COMBAT_LOG_ID` as the speaker's key and an empty name.
    - A message is a JSON array of events with exactly the documented fields. Each message is at most 1023 bytes. A long batch is split.
    - Messages are sent at most four times a second for a region. A `DEATH` is sent at once.
    - **Nobody else can speak with that key.** Chat on `COMBAT_CHANNEL` whose speaker's key is `COMBAT_LOG_ID` is dropped unless the region's damage code made it, so an object loaded from an archive with that key cannot forge the log.
    - **Scripts may write** to the channel with any chat function. When the region restricts the log, a script's chat on that channel is dropped silently.
    - A `DAMAGE` event is logged for an object target too. `DEATH` is for avatars only (Documented).
    - **A hidden avatar is not announced to those it is hidden from** (point 14).
    - The region does no JSON work for a frame in which nothing listens on the channel.

12. **`DAMAGEABLE`.** A thing is damageable when damage is on where it is, and it is an avatar that can be hurt or an object with a running script whose current state handles `on_damage` or `final_damage`. `llDetectedType` sets the bit for such a thing. In a sensor's type mask the bit **narrows** the search to damageable things among those the other bits match. Alone it finds nothing (Documented).

13. **The region's eight settings** are Second Life's, with its defaults, kept per region in a new table (point 17). A region with no row has the defaults.
    - `llGetEnv` answers each as text, as Second Life does.
    - **Ranges**: the three switches are 0 or 1; `invulnerability_time` is 0 to 60 seconds; `damage_throttle` and `damage_limit` are 0 or more; `health_regen_rate` is 0 to 100 points a second; `death_action` is 0 to 3. A value outside its range is refused, and nothing is changed.
    - `damage_limit` caps each event's amount before `on_damage` and again after it. `damage_throttle` caps what one source does to one target in any one second. Both are off at 0, the default. Healing is not capped.
    - **They are set through the admin API**: `GET /v1/running-regions/{id}/combat` (scope `diagnostics:read`) and `PUT` (scope `regions:control`), with a `halcyon-admin` command. The same route shows and sets the region's two damage switches of point 2. The viewer's region console is not used (question 3).
    - A change takes effect at once and is stored.

14. **A hidden avatar is absent** (ADR 0049 point 8).
    - `llDamage`, `llGetHealth`, `OBJECT_HEALTH` and a `DAMAGEABLE` sensor look an avatar up through the same filter as every other sensing read. For an avatar the script may not see, each answers as for a key that is not in the region, with the same timing. The guard test that lists every avatar lookup gains these.
    - **A physical hit is not a lookup.** A damage prim that touches a hidden avatar on damage land delivers its damage.
    - **The target learns its source.** `on_damage` and `final_damage` describe the source to the target's own scripts even when the source is the attachment of an avatar hidden from the target. Hitting someone is the avatar's own act, one of ADR 0049's exemptions.
    - **The combat log is filtered for each listener.** An event that names an avatar the listening script may not see (the target, or the wearer of a source attachment) is not delivered to that listen. Such an event is sent as a message of its own.

15. **Physics.** Damage moves nobody, and a push hurts nobody. The exception is impact damage.
    - A hit still pushes an avatar by ADR physics/0008's impulse, whether or not the prim carries damage.
    - **Impact damage: today's rule is kept unchanged in 10.1, and is the only unscripted damage** (question 2). A prim with no damage of its own that touches an avatar where damage is on costs it the prim's speed times its mass as a share of 3000 kg·m/s, and nothing under one point. It now goes through point 7 as a damage event of type `DAMAGE_TYPE_IMPACT`, so the avatar's own scripts may adjust it and the log records it.
    - **There is no fall damage in 10.1.** Second Life documents that impact damage exists, for terrain and for prims, and gives no rule. A rule in real units (the impulse an avatar takes, a fall's landing speed) is the owner's physics principle. It belongs in a physics record of its own, with its own numbers and tests.

16. **Abuse, and what bounds it.**
    - **Nobody is hurt on land that did not turn damage on**: every source is gated on the target's position (points 2, 8 and 9). The upgrade turns damage on nowhere (point 2).
    - **Nobody but the target changes the target's damage**: only scripts in its own attachments or its own object are asked (point 7).
    - **No script makes its wearer immortal by stalling**: the batch settles at 0.25 seconds without it (point 7).
    - **A flood costs the region a bounded amount**: one batch of at most 64 events per target per frame, at most one `on_damage` outstanding per target, at most 256 events waiting for one target (more are dropped and counted), and the `llDamage` throttle. A damage prim dies with its first hit.
    - **The log cannot be forged or used to find a hidden avatar** (points 11 and 14).
    - **No region acts on another region's avatar** (point 8). Health arrives with the avatar from a region the grid trusts.
    - On damage land, anyone's script may hurt anyone. That is what the land's owner turned on. The owner's tools are the parcel flag, the ban list, the parcel's script options and the region's limits.

17. **Storage and wire. Everything is an addition a 10.0.x reader skips.**
    - **The avatar's message** (`AgentPutMessage`): field 49, the health **missing from 100** as a float, so absent means full health. Field 50, the milliseconds of invulnerability left. (Fields 45 to 48 are ADR 0050's.)
    - **A prim**: three nullable columns added last to `prims` (`Damage`, `DamageType`, `Health`: region database upgrade 7), Thoosa part members 65 to 67, and three optional elements of the object XML. Each is written only when not 0.
    - **The rez flags**: bits 0x10000 (`DieOnCollide`), 0x20000 (`NoCollideOwner`) and 0x40000 (`NoCollideFamily`) of the root prim's server flags, which already travel everywhere (scripting/0008 point 8).
    - **The region's settings**: a new table `regioncombat` in the same upgrade, one row per region: the "entirely damage-enabled" switch and the eight settings. `regionsettings` is not touched.
    - **A queued event's detected data** (`DetectVariables`): members 28 to 30, the amount, the type and the original amount. Phlox's event table gains rows 39 to 41 and the function table rows 641 to 644.
    - **Provisional compatibility rows 216 to 225** (209 to 215 are ADR 0050's): the new names; where damage is on, and what the viewer and `REGION_FLAG_ALLOW_DAMAGE` now say; health regenerates and follows the avatar; death (the alert, the actions, the alerts removed); impact damage through the events; the rez flags and the two rez parameters; the prim storage; the `regioncombat` table; the two message fields and the three detected members; the admin API route and its command.
    - **`docs/upgrading.md` and the release notes** gain: what the "Allow Damage" checkbox now means and why it shows unticked after the upgrade; that the damage icon leaves safe land; health regenerating; the death alert and the alerts removed; the new script names; the combat settings and their route; and the mixed-version notes of point 18.

18. **Mixed versions (ADR 0047).**
    - **Names**: on a region of 10.0.x a script that uses a new name does not compile.
    - **An avatar that enters a 10.0.x region** has full health there, and that region's own rules: the AND of the two old settings, the old collision rule and the old alerts. Coming back, it has full health.
    - **An object that a 10.0.x region saves or sends on** keeps its rez flag bits and loses its damage, damage type and health, which read as 0 back on 10.1. A scripted object that treats 0 health as dead should not be driven through an old region.
    - **The new table** is not read by a 10.0.x region. A region rolled back behaves as it did.
    - Nothing a 10.1 region does reaches into a neighbour: batches, health, the log and the settings are each region's own.

19. **The viewer sees** only what it already knows: the damage icon and the percentage where damage is on, `HealthMessage`, the death alert, and the estate checkbox with Second Life's meaning. **No target viewer needs a message change.**

## Amendments (owner, 2026-12-08, after a review of residents' complaints about Second Life's damage systems)

These change the decisions above. Where a point above says otherwise, this section wins. The build applies them in the stage that owns the point.

- **A4. A ban stops damage, both ways** (points 2, 8, 9, 16). An avatar banned from a parcel can neither take damage there nor deal it to anyone there. This covers a collision, `llDamage`, and a damage prim it owns. **This differs from Second Life on purpose.** In Second Life a banned avatar can still hurt people on the parcel from next door. Residents have asked for this to change, and no additive form closes the abuse.
- **A3. A damage prim rezzed on land without damage carries no damage** (points 2, 9). A weapon fired from a safe zone into damage land does not hurt.
- **A2. `llDamage` from a rider's own seat, or from the rider's own attachment, goes to that rider** and is not redirected to the seat (points 6, 8). This is how a vehicle passes damage on to the people in it.
- **A9. Sitting ends the invulnerability after a death** (points 6, 10).
- **A5. Two region settings bound what scripts may do to incoming damage:** `hal_damage_adjust_floor` and `hal_damage_adjust_ceiling` (points 7, 13). Both are unset by default, which is Second Life's behaviour. When set, a script's `llAdjustDamage` is clamped to the range.
- **A6. A region setting bounds healing:** `hal_heal_throttle` (point 13). Unset by default.
- **A7. A region setting turns impact damage off:** `hal_impact_damage`, on by default (points 15, 13). Impact damage never comes from a seat, and never in the first second after a crossing, so a vehicle crossing into damage land does not kill its riders.
- **A8. A damage prim that touches several things in one frame** delivers its damage to one that can take damage, not to the first contact (point 9).
- **A1. Damage lands where the hit lands** (owner, 2026-12-08; replaces point 6's "delivered to each of them, in full"). A hit on an avatar counts against that avatar. A hit on a vehicle counts against the vehicle, so armour plating does not hurt the people inside.
  - **A collision with an object that avatars sit on is a hit on that object only.** Its scripts' `on_damage` and `final_damage` run as for any object, and the riders take none of it. A vehicle passes damage on to its riders with `llDamage` from its seat, which A2 delivers to them.
  - **`llDamage` aimed at a seated avatar reaches that avatar**, and is not redirected to the seat. On a sit target with `SIT_FLAG_NO_DAMAGE`, the seated avatar takes none: the flag protects the person on that seat.
  - **No hit test against a seated avatar's body in 10.1.** In Second Life a seated avatar keeps its capsule in the physics, so a shot can strike the rider rather than the seat. Halcyon's seated avatar has no body (point 6). The owner put collision boundaries for seated avatars into the physics-based avatar work, so a collision can then land on a rider too. Until that work lands, 10.1 has no stand-in such as a bounding-box test.
  - **This differs from Second Life on purpose.** Second Life redirects damage aimed at a seated avatar to its seat, and gives every rider the damage done to what they sit on. A vehicle script written for Second Life therefore sees no damage events for hits aimed at its riders, and its riders take nothing from hits on the hull unless the script passes the damage on.

The full findings and sources are in the review the owner read. The new region settings join the combat settings table and its admin route.

## Notes after the build (2026-12-11, handoff brief 123 item B6, five stages)

What the build did differently from the text above, in the order of the points. Where a note and a point differ, the note is what the code does. Nothing here changes the shape of the decision.

**Point 2 and the viewer.** The region flag the viewers and `llGetRegionFlags` are told is set only when the switch **and** the old `allow_damage` setting are on (the old setting is on by default in `RegionSettings`, so a region that showed the box ticked now shows it unticked until a manager ticks it). The rule is `DamageRules.IsOnAt`; the cached `Invulnerable` flag and its two writers are gone.

**Point 3, health.** Health is a value and the clock time it was set on the presence, regenerating by the clock when read. The viewer is told with `HealthMessage` on the region's frame, at most four times a second. A heal is also gated by "damage on here" (a heal on safe land does nothing, as damage does not).

**Point 5, point 9 and the throttle.** A throttled event whose amount is capped to 0 is dropped under a reason of its own, `throttled` (not in the ADR), beside `inbox_full`, `waiting_full`, `target_left` and (stage 5) `log_full`. `damage_limit` caps a positive amount before `on_damage` and leaves the original amount as the source's; the cap is applied again at the settle. A heal is never capped by it.

**Point 6, the invulnerable avatar.** Damage whose source the invulnerable avatar owns is dropped for `llDamage` and for a collision (the stage that built the pipeline left it out and the collision stage added it, in `PassesGates`, `TryApply`, `llDamage` and the collision path).

**Point 7, the pipeline.** A batch that holds an event taking the health to 0 **ends there**: the events after it in the batch are for the life that ended and are dropped, and the death routine runs after `final_damage` is posted. `DAMAGEABLE` reads the **handler mask** of the prim group (a prim that handles `on_damage` or `final_damage` in its current state), not a check that a script is running. A script whose `on_damage` event was queued and crossed with its script answers `llDetectedDamage` from the record saved with it and `llAdjustDamage` in it does nothing.

**Point 8, `llDamage`.** The provisional and held avatar gates of `llDamage` are covered through `ScenePresence.CanBeDamaged` and not by a test of their own. `SIT_FLAG_NO_DAMAGE` is enforced in the pipeline (the settle) for every source, collisions included.

**Point 9, collisions (A8).** The physics thread cannot ask the frame, so an object **claims its one delivery at the first contact that can take damage** and posts to the module's inbox; the frame asks every gate again. A gate that fails then (the avatar crossed, a ban was added) releases the claim and the object lives, but its script has missed that one touch: a small difference from the strict order the ADR writes. `NO_COLLIDE_OWNER` covers the **owner avatar** only (not the owner's other objects); `NO_COLLIDE_FAMILY` also covers the rezzer itself (the rezzing object, or the avatar that rezzed it); the flags only add bits and never clear one a template carried. `REZ_FLAG_DIE_ON_NOENTRY` is accepted and does nothing. **A3 was built as a clearing at the rez only; the review of 2026-12-12 replaced that by a bar for the object's life** (see the notes after the review): a script in the rezzed object could set damage afterwards, which let a weapon fired from a safe zone hurt on damage land. Impact damage skips an object that has **any** prim with damage, and a pair a no-collide flag keeps apart.

**Point 10, death.** The alert "You died and have been teleported to your home location" is sent only on the paths that go home (action 0 and the fallbacks of 1 and 2); the landing point and the telehub send none. A bot is always sent the home path under actions 1 and 2 (it is removed, as before). **A9 ends invulnerability at an object sit only** (`AddSeatedAvatar`), not at a ground sit and not at the re-seat of a crossing. A telehub's spawn points are offsets from the telehub (`EstateManagementModule` stores the part's position minus the telehub's) and the death action adds the telehub's place; `Scene.RequestTeleportToLocation`, which takes a spawn point as absolute, does not, so a visitor sent to a telehub spawn point by another path lands near the region's corner (found, not changed here).

**Point 11, the combat log.** The ADR says messages are sent "at most four times a second for a region", and the build reads this as **the region's saying**: the waiting lines are said at most every 250 ms (the first at once; a death forces a saying), and a saying of more than 1023 bytes is several messages said together. Reading it as a limit on the number of messages would lose lines or hold them for seconds. **At most 256 lines wait** (`DamageRules.CombatLogMaxPending`); a line over that is dropped and counted (`log_full`), and a death evicts the oldest line rather than be lost. The JSON has a key `code` (`DAMAGE` or `DEATH`) that the wiki does not give, and the positions are arrays of three numbers; the wiki gives no sample, so both are **Recalled, not Documented**, and a modification list is trimmed (the last entries first), at most 32 changes recorded for an entry, a script's name cut to 63 UTF-16 units. A listen hears the log when it is on the channel with no name filter and no key filter or the key `COMBAT_LOG_ID` (its text filter is honoured). **Forging and restriction** are checked where script chat reaches the listens (`WorldCommModule.DeliverMessage`); the region's lines go through `DeliverCombatLog`. (Corrected 2026-12-12, finding L1: this note said an avatar's own chat is held to them too; it is not. `restrict_combat_log` stops **scripts** writing to the log, as the point says, and an avatar's own chat and the reply to a dialog on the channel are not restricted: they carry the avatar's key, so the log's key still cannot be forged.)

**Point 13, the settings.** The ranges are those of the point and the route refuses a value outside them; `hal_damage_adjust_floor` must not exceed `hal_damage_adjust_ceiling` as they stand after the change; the three unset-able bounds are unset with `unset` in the body. The route sets the region's **two** damage switches independently (the estate checkbox sets both, as before); `llGetEnv` text is `"1"`/`"0"` for a switch, a round-trip number with `.0` for a whole number, an integer for `death_action` and `""` for an unset bound.

**Point 14, a hidden avatar in the log.** The ADR writes that an event naming an avatar a listener may not see "is sent as a message of its own". The build keeps the guarantee and not the form: **each listener gets one packed message of the lines it may see**, a line that names an avatar absent from the region at the saying counts as not seen, and an avatar that left gets nothing.

**Point 17, storage.** The table `regioncombat` and the three `prims` columns are in **region upgrade 8**, not 7 (upgrade 7 is the parcel pass and ban list's `Expires` column, which landed first). The table has all fourteen columns from the start, so that no later change adds one. The rez-flag bits (0x10000, 0x20000, 0x40000 of `ServerFlags`) need no column, member or element. **The compatibility rows are 335 to 355** (355 added by the review), not 216 to 225 (other work took those numbers); they are still provisional and the numbering is the coordinator's.

**Point 18, mixed versions.** A 10.0.x reader skips what it does not know: the XML elements, the Thoosa members, the two members of `AgentPutMessage` and the three of `DetectVariables`. The 10.0-shaped reader is a contract class in the tests, not a golden file. The script event mask had to become a `long` (`on_damage` is bit 32 and `final_damage` bit 33, and `at_rot_target` is written `1L << 31`, as the old `1 << 31` was negative): the mask lives only in memory.

**The Amendments.** A1 and A2 as written; A3 as a bar for the object's life (the notes after the review); A4 in `DamageRules.BansStopDamage`, one function for every source; A5 and A6 as settings of the pipeline; A7 `hal_impact_damage` and its exclusions (a seated avatar, the first second after a crossing, an object with damage); A8 as the first contact that can take damage; A9 at an object sit.

**Tests and tools.** Stage 3's test that expected silence from `llAdjustDamage` outside `on_damage` expects one shout now (the ADR says it shouts). The WireGoldens of `PostedEvent`, `RuntimeState`, `DetectVariables` and the contracts, and two Thoosa protobuf goldens, were recorded again for the new members (only the recorded `ServerFlags` value changed). `LslParityVerdicts.Planned` was empty at the end of the build, so the parity guard's Planned state, its list and its explicit test `NothingIsPlannedAnyMore` are deleted (a name is implemented, Delayed or Excluded).

## Notes after the review (2026-12-12, handoff brief 123 item B6, the fixes)

A fresh-context review of the build found problems that the owner's coordinator decided to fix. Where a note here and an earlier note or a point differ, this note is what the code does.

**A3 and the damage bar (review finding H1; corrects A3 and the note on point 9).** Clearing the damage at the rez was not enough: a script in the rezzed object set damage again, so a weapon fired from a safe zone hurt on damage land, which is what A3 says must not happen. A3 is now **a bar that lasts the object's life**. When damage is off at the place an object is rezzed, **or at the place of whoever rezzed it** (the rezzing object's root, or the avatar that rezzed it from inventory, made a copy or dropped an attachment where damage is off), the root prim gets the bit `ServerPrimFlags.DamageBarred` (`0x80000`, stored with the other server flags: no column, element or member is new, rows 349 and 355) and the damage of every prim is 0. A barred object's `llSetDamage`, `PRIM_DAMAGE` and `REZ_DAMAGE` do nothing, whichever prim of the object runs them, and a collision, an impact and an `llDamage` source from it deliver nothing on any land; a stored damage on a barred object is never delivered. The bar is never lifted. An attachment that is worn is not barred (it never deals damage, point 9), and one dropped to the ground where damage is off is.

**Flooding and the target's own events (review finding H2; changes the sentence on point 16 that says 256 may wait).** A target that wears a handler that stalls (so every batch with an enemy's event stays open the quarter second) and another attachment that calls `llDamage` on its wearer in a loop (a source that is exempt from `on_damage`) could fill the 256 waiting slots with its own events, so the enemy's events were dropped `waiting_full` and the region's `hal_damage_adjust_floor` never counted. Three changes. **An event of 0 is dropped when it is posted** (it changes nothing, and nobody is asked). **An event whose source is the target's own attachment or the object it sits on is applied the frame it comes, outside the queue** (as a batch of one that no script is asked about: `final_damage` and the combat log are as for any applied event; the throttles and `damage_limit` still apply). **Each source holds at most `DamageRules.MaxWaitingPerSource` (32) of a target's 256 waiting slots**; one more from it is dropped under the same reason `waiting_full`. The share is the source's root prim, as for the throttles, and is freed as its events leave the queue. What is left: eight sources or more can still fill the 256 together, a cost the region has always bounded at a few hundred events for a target; the region's floor is not meant to hold against that many hostile objects, and the queue stays bounded.

**Healing is bounded for the target (review finding M2; changes A6).** `hal_heal_throttle` was counted for each source and target, so a target healed by many sources, which the setting is for, healed as fast as the number of sources allowed. The bound is now the target's: the healing of all sources together in any sliding second. A damage throttle is still for each source and target.

**An avatar in transit takes nothing (review finding M1; point 3).** A crossing or a teleport carries the health once, from the moment it starts (`FillHealth`); damage applied after that is lost to the destination, and a death in it starts a second teleport on top of the first. `ScenePresence.CanBeDamaged` now includes `!IsInTransit`, so every place that asks it does: the gates at entry, `PassesGates` at the forming of a batch and at the settle (`TryApply`), `llDamage`, a collision's `CanHit` and impact (`HandleImpact`). A batch that is open when a transit starts is dropped, as for a target that left (`TargetIsHere` is false for an avatar in transit; each event counts `target_left`), and an event that arrives for an avatar in transit is dropped without a count, as for a target with no place here. What is dropped is not delivered if the transit is cancelled: the avatar is in the position of one that was never hit.

**One death for a life (review finding L6; point 10).** A death is health from above 0 to 0, and that was already the rule; but with `restore_health` on the avatar is at 100 again at once, so a second lethal hit before the teleport begins was a second death, a second `on_death`, a second alert and a second teleport. The coordinator's wording, "an avatar dies again only after its health was above 0", is true of the code already and does not stop that, so the built rule is the closest safe one: after a death whose action sends the avatar away (0, 1 or 2) the avatar takes no damage (`ScenePresence.IsInDeathAction`, part of `CanBeDamaged`) until `DamageRules.DeathActionGraceMilliseconds` (5 seconds of the damage clock) have passed (an avatar that has gone is no longer a presence here, and a transit already gives it nothing). **What differs:** an avatar a failed teleport leaves where it was is unhurtable for up to 5 seconds. Action 3 sends nothing and has no such time: each time health reaches 0 is a death there, and a script that respawns the avatar owns the rest.

**Impact is never from the ride, and is relative (review finding M3; a dated note correcting the wording of A7, 2026-12-12).** A7 skips impact for a seated avatar, the first second after a crossing, an object with damage and a pair a no-collide flag keeps apart. That left the object an avatar **stands on** (a boat's deck, an elevator, a flatbed): its speed times its mass, 2,000 kg at 5 m/s is 333 points, killed the riders it carried the moment a physical vehicle moved. A7's wording is corrected: **impact damage never comes from the object an avatar is seated on or stands on** (any prim of its link set, found by the ride ADR 0050 records on the presence: `ScenePresence.RidingGroupId` or the character's `RideRootUuid`; no new mechanism). And the speed is **the prim's speed relative to the avatar**, `|v(prim) - v(avatar)|`, not its speed through the region: a prim that moves with the avatar costs nothing, and one that comes at it costs what its closing speed says. Another object touching a rider still costs it, as before.

**An attachment is not a target of `llDamage` (review finding L3; point 8).** `llDamage` aimed at the key of an object that is worn delivers nothing, and looks like a missing key (no answer, no shout, the same path and time as a key that names nothing, so it does not say that the key names an attachment either). The worn object is not a damage target: its wearer is, and a hit on armour plating that does not reach the wearer, which the owner wants, cuts the other way from redirecting the hit to the wearer. A script that wants to hurt the wearer aims at the wearer.

**A forwarded collision is not the object's touch (review finding L2; point 9).** An avatar hands its collisions on to its attachments and, for a bot, to the objects registered for them (`botRegisterForCollisionEvents`): the scripts hear them, but they are the avatar's touches. `SceneObjectPart.PhysicsCollisionForwarded` delivers them without `CollisionRules.Intercept`, so a forwarded collision is never a damage delivery and never triggers die-on-collide: a worn object that dies on a collision is not deleted while it is worn, and a controller object registered for a bot's collisions does not deal its damage at a distance. An object's own touch is as before.

**The physics thread asks no ban list (review finding L4; point 9 and A4).** `CollisionRules.Intercept` ran `BansStopDamage` on the physics thread (a ban can take a call to the user service). It does not now: the physics thread claims a delivery at the first touch that can take damage by the gates it can read (on its feet, damage is on there, not invulnerable), and the frame asks the ban list in `DeliverCollision`, releasing the claim when a ban stops it. **What differs:** a touch of a banned avatar is claimed on the physics thread and the prim's script does not hear that one touch (the same small difference as A8's: the object lives, its claim is given back, and its next touch is heard).

**The estate window's Apply (review finding L5; point 2).** The window sends every setting of its tab each time it is applied, so a change of "Block Fly" also sent "Allow Damage" as the box stood, and the old code made the switch equal to it: an operator who had set the switch on through the route while the old setting is off (the viewer shows the box unticked) lost the switch to any other change of the tab. The box now changes the damage settings only when its value differs from what the viewer was shown (`AllowDamage` of the old setting **and** the switch): ticked where it was shown unticked sets both on; unticked where it was shown ticked clears the switch only. The capability's own default, for an `allow_damage` the viewer leaves out, is the same shown value. A switch that cannot be stored is logged as a warning and changes nothing, the old setting included.

**Notes of the review that were small and clearly right (N1, N2, N8).** N1: `DamageRules.IsDamageable` (the `DAMAGEABLE` bit of a detected type and the sensor's narrowing) no longer counts an avatar that is invulnerable, in transit or in the grace after a death's action; a ban that protects an avatar depends on the source's owner, which a sensor has not got, and is not asked. N2: a stale comment in `LSLSystemAPI.ObjectDetails.cs` is corrected. N8: the header of region upgrade 8 says which path keeps the three columns (an existing row a 10.0.x region saves) and which loses them (a prim saved anew, a crossing). **Not done:** N3 (the throttle's exemption for an object set to the parcel's group is what point 8 says), N4 (`SIT_FLAG_NO_DAMAGE` honoured without a sit target errs towards no damage), N5 (a bot-owned object left behind after the bot is gone is not stopped by a ban of the bot's owner), N6 (a static lock that only serialises PUTs) and N7 (`ApplyHealth` does not bound a neighbour's invulnerability by this region's limit; regions are trusted) need no change.

## Consequences

- Second Life's damage scripts run: weapons that set damage or call `llDamage`, armour and shields in `on_damage`, health meters, damageable objects that keep their own health, kill feeds on the combat log, and scripted respawn with `death_action` 3.
- **A resident sees three changes without any script**: the damage icon and "100%" leave land where nothing could hurt; health comes back by itself after a hit; the kill alerts are one line. The estate window's "Allow Damage" shows unticked after the upgrade, and ticking it now makes the whole region dangerous, as in Second Life.
- A hit on a target that wears an `on_damage` script lands up to a quarter of a second late. A target with none is hit in the next frame.
- The region does new work only where damage is on: a batch for each target that is hit, and a log line when something listens.
- **The build touches**: a new region module for damage (it replaces `CombatModule`), `ScenePresence` (health, the collision handler, the crossing fields), `SceneObjectPart` (the three values, the collision subscription, the server flag bits), the land and estate modules (the rule, the checkbox), the script engine (three events, a report when a handler finishes, the event mask), the LSL API, the three prim stores, the admin API and its client.
- Metrics (AGENTS.md rule 14): damage events by source, deaths, and events dropped by reason, each per region.
- The SL check `damage-health` measures what the documents leave open. Its results may change the throttle's numbers, the regeneration rate and what crosses. None of them changes the shape.

## Alternatives considered and not taken

- **Keep today's AND of the region switch and the parcel flag.** It needs no data handling. But the viewer ORs the two flags, so it either goes on showing the damage icon where nothing hurts or loses a working estate checkbox, and `REGION_FLAG_ALLOW_DAMAGE` goes on saying something untrue. Second Life documents its rule.
- **Take the stored `allow_damage` as Second Life's "entire region" flag.** Nearly every region has it on, so the upgrade would make nearly every region dangerous.
- **Run `on_damage` inside the hit** (the region's frame or the physics thread waits for the scripts). A script could then stall a region.
- **Apply at once and let `on_damage` correct afterwards.** An avatar would die from damage its armour was about to remove, and the viewer would show health that jumps back.
- **No deadline.** A sleeping `on_damage` handler would make its wearer immortal.
- **Store health with the account**, so that a login keeps it. It would put a write on every fight for a value that regenerates in ten minutes.
- **A health timer for each avatar.** The time-based reading costs nothing for a healthy avatar.
- **The region keeps an object's health and deletes the object at 0.** Second Life documents that it does neither, and scripts written for it keep their own.
- **New columns in `regionsettings`.** A 10.0.x region rewrites that row whole and would reset them (ADR 0047).
- **Set the combat settings in the viewer's region console**, as Second Life does. The console was closed by decision, and the admin API has the scopes, the audit line and the rate limit.
- **Second Life's documented throttle of 10 calls in 30 seconds.** Linden Lab's own release notes call it too aggressive and fixed.
- **Remove the old collision rule now**, or **build fall damage now.** The first takes away something combat land has today. The second is a physics design with numbers nobody has chosen yet.
- **Halcyon names of its own** (a damage mode, a health maximum). Nothing here needs one.

## Found in passing (not changed by this record)

- `src/Halcyon.Region/Framework/Scenes/ScriptEvents.cs` lines 71 and 72: `bot_update = 1 << 32` and `transaction_result = 1 << 33` in an `int` enum. C# masks the shift count, so they equal `attach` (1) and `state_exit` (2). A script with a `bot_update` handler reports the `attach` bit to its prim. Bits 25 to 27 are free.
- `src/Halcyon.Region/CoreModules/World/Estate/EstateManagementModule.cs` lines 129 to 132: changing the region's damage setting does not refresh `Invulnerable` on the avatars present. They keep the old answer until they change parcel.
- `src/Halcyon.Framework/RegionSettings.cs` line 86 with `EstateManagementModule.GetRegionFlags` (line 1568): the viewer and `llGetRegionFlags` are told "entirely damage-enabled" on every region with the default setting, while `LandManagementModule.cs` line 537 also needs the parcel's flag.
- `src/Halcyon.Region/Framework/Scenes/ScenePresence.cs` lines 5740 to 5790: health is changed on the physics thread with no lock and is never clamped. `CalculateDamage` calls momentum a force and reads the prim's speed after the solver has changed it.
- `src/Halcyon.Region/CoreModules/Avatar/Combat/CombatModule.cs` line 140: health is set to 100 at a death and the viewer is not told. The module also keeps a table of scenes that nothing reads.
- The parity work's note that Halcyon has an "`llSetDamage` push" to reuse is wrong: `LSLSystemAPI.cs` line 6115 is a stub.

## Questions for the owner

**Answered by the owner (2026-12-08): every recommendation, and the record accepted.** The Second Life check of question 8 is kept for later and is not a gate for the build: damage is low on the owner's list.

1. **Where damage is on: Second Life's rule (the whole region, or the parcel), with the new region switch starting off and a region whose old setting is off staying safe until its manager uses the checkbox (point 2)?** Recommended: yes. It is what Second Life documents and what the viewers already draw, and no land changes by upgrading. The other choice keeps today's AND and leaves the viewer and `REGION_FLAG_ALLOW_DAMAGE` wrong.
2. **Impact damage: keep today's prim-hit rule as it is in 10.1, with no fall damage, and write a physics record for a rule in real units afterwards (point 15)?** Recommended: yes. Second Life documents that such damage exists and gives no numbers, so the numbers are Halcyon's to choose, and they deserve their own design. The other choices: remove the old rule now, or hold this build for the physics design.
3. **The combat settings are set through the admin API and its command only, not the viewer's region console (point 13)?** Recommended: yes for 10.1. If estate managers who are not operators should run combat regions, a later record can open the console for these eight settings alone.
4. **Health follows the avatar through crossings and teleports, starts full at a login, and regenerates everywhere (point 3)?** Recommended: yes. The documents are silent, and the SL check measures it.
5. **`on_damage` gets a quarter of a second (point 7)?** Recommended: yes. It is long for a script on a healthy region and short for a fight. The number is one constant.
6. **Death sends the avatar home by default, as Second Life documents, with the three other actions as a region setting (point 10)?** Recommended: yes.
7. **Halcyon's own `llDamage` throttle (20 at once, 10 a second, for each object and recipient) instead of the wiki's 10 in 30 seconds (point 8)?** Recommended: yes, until the SL check shows what Second Life does now.
8. **Run the SL check `damage-health` on the beta grid**, on land where damage is on? Recommended: yes, one visit of about forty minutes while the build proceeds on this record's reading.
