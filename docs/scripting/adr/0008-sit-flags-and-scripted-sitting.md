# 0008. Sit flags and scripted sitting: the flags kept in the prim's existing server flags, and `llSitOnLink` under the viewers' own "force your avatar to sit" permission, granted by the avatar

- Status: Accepted (2026-12-08, by the owner, with the recommended answer to every question)
- Date: 2026-12-08
- Decided by: the owner, on acceptance (the 10.1 release's sit item, handoff brief 123 item B7; the design is the worker's)
- Builds on: [ADR 0047](../../adr/0047-rolling-upgrades-within-a-major.md) (a minor only adds: points 3 and 4), scripting/0006 (a consent the viewer shows itself, and when the region may stand in for it)
- Read with: [lsl-coverage.md](../../lsl-coverage.md) (batch S2-3, and "What an experience service would need"), [ADR 0022](../../adr/0022-viewer-support-target.md) (the target viewers)

## Context

Second Life gives each prim's sit target a set of flags, and lets a script seat an avatar (**Documented**: the Second Life wiki's pages for `llSetLinkSitFlags`, `llGetLinkSitFlags`, `llSitOnLink`, `llSetPrimitiveParams`, `PRIM_ALLOW_UNSIT` and `PRIM_SCRIPTED_SIT_ONLY`, read 2026-12-08):

- `llSetLinkSitFlags(integer link, integer flags)` sets the flags of the link's sit target, and `integer llGetLinkSitFlags(integer link)` reads them. Neither has a delay. `PRIM_SIT_FLAGS` (50) is the same as a prim parameter.
- The flags are `SIT_FLAG_SIT_TARGET` (0x1, read-only: the link has a sit target), `SIT_FLAG_ALLOW_UNSIT` (0x2: an avatar seated **by a script** may stand by itself), `SIT_FLAG_SCRIPTED_ONLY` (0x4: only scripted sits), `SIT_FLAG_NO_COLLIDE` (0x10: the seated avatar has no collision volume, applied at the moment of sitting) and `SIT_FLAG_NO_DAMAGE` (0x20: damage is not passed on to the avatar on this target). "Sit flags only apply when a sit target is present in the link." No page gives a new prim's flags.
- `integer llSitOnLink(key agent_id, integer link)` seats the avatar on the link's sit target or, if that one is taken, on another free one in the link set. It answers `SIT_OK` (1), `SIT_NO_SIT_TARGET` (-3), `SIT_INVALID_AGENT` (-4), `SIT_INVALID_LINK` (-5, also for a `LINK_*` constant that names more than one prim), `SIT_NO_ACCESS` (-6, the avatar may not enter the parcel of the script's prim) or `SIT_INVALID_OBJECT` (-7, such as an attachment). The other two codes are experience refusals: `SIT_NOT_EXPERIENCE` (-1) and `SIT_NO_EXPERIENCE_PERMISSION` (-2).
- **In Second Life `llSitOnLink` is an experience function.** The script must run in an experience that the land allows, and the avatar must have accepted the experience. The page names no runtime permission. `PRIM_ALLOW_UNSIT` adds that the stand restriction holds only for an avatar seated that way, and ends when: the flag is turned on, `llUnSit` or another `llSitOnLink` moves the avatar, the avatar teleports, signs off or leaves the experience, the prim is destroyed, or the avatar is unseated for any other reason.
- `PRIM_ALLOW_UNSIT` (39) and `PRIM_SCRIPTED_SIT_ONLY` (40) are the older form of the two first flags, as booleans. The published summary of Second Life's simulator user group meeting of 2024-02-13, which announced the sit flags, says they stay.

What Halcyon has today (read 2026-12-08, on this branch and at `v10.0.2`):

- A prim's sit target and whether it is active, kept in `SceneObjectPart.ServerFlags`, a `uint` of the region's own: bit 0x1 `SitTargetActive` and bit 0x2 `SitTargetStateSaved`, the only two defined. It is stored whole in three places: the region database's `prims.ServerFlags` column, the Thoosa part snapshot (member 64) and the object XML (the part's `ServerFlags` element, a number). A copy of the part copies it whole. Every path assigns the whole number, and only the two sit target bits are ever set or cleared one at a time. **So a region of 10.0.x already keeps a bit it does not know.**
- `PRIM_ALLOW_UNSIT` and `PRIM_SCRIPTED_SIT_ONLY` exist as names with Second Life's values, and do nothing: neither the set nor the get of prim parameters has a case for them.
- A seated avatar has **no physics body**: sitting removes it, and it is added again only on standing. So a seated avatar collides with nothing today.
- Halcyon has **no damage** yet (its design is another item of 10.1) and **no experiences** (Delayed: [lsl-coverage.md](../../lsl-coverage.md#what-an-experience-service-would-need)).
- A sit is served by the region: the viewer asks (`AgentRequestSit`), the region chooses the target (`FindNextAvailableSitTarget`: the clicked prim's target if free, then the others in link order), seats the avatar and sends `AvatarSitResponse` with autopilot off. A stand is the viewer's stand-up control flag, a new sit request, or the stand that follows the viewer's "release keys". Bots sit through the same request.
- **The viewers already know a permission for this.** The permission table of the reference viewer and of Firestorm (`indra/newview/llscriptruntimeperms.h`, read 2026-12-08) has twenty entries. Bit 17 (`0x20000`) is `ForceSitAvatar`, shown as "Force your avatar to sit", and is not a caution permission. Firestorm's `process_script_question` shows every known bit that a `ScriptQuestion` asks for, whether or not an experience is named. Second Life uses the bit inside experiences and has no LSL name for it.

## Decision

1. **The set**: the three functions `llSetLinkSitFlags`, `llGetLinkSitFlags` and `llSitOnLink`, and the twelve constants `PRIM_SIT_FLAGS` (50), `SIT_FLAG_SIT_TARGET` (0x1), `SIT_FLAG_ALLOW_UNSIT` (0x2), `SIT_FLAG_SCRIPTED_ONLY` (0x4), `SIT_FLAG_NO_COLLIDE` (0x10), `SIT_FLAG_NO_DAMAGE` (0x20), `SIT_OK` (1), `SIT_NO_SIT_TARGET` (-3), `SIT_INVALID_AGENT` (-4), `SIT_INVALID_LINK` (-5), `SIT_NO_ACCESS` (-6) and `SIT_INVALID_OBJECT` (-7), each with Second Life's value.
   - Halcyon adds two names of its own: `HAL_PERMISSION_FORCE_SIT` (0x20000, point 7) and `HAL_SIT_NO_PERMISSION` (-2, Second Life's value for "the agent has not granted permission").
   - `PRIM_ALLOW_UNSIT` and `PRIM_SCRIPTED_SIT_ONLY` are made to work (point 4).
   - `SIT_NOT_EXPERIENCE` and `SIT_NO_EXPERIENCE_PERMISSION` stay **Delayed with experiences**. No call answers -1.
2. **`llSetLinkSitFlags(link, flags)`** replaces the flags of every prim the link names, read as every link function reads a link (the `LINK_*` constants included). A seated avatar's link, and a number that is no prim, do nothing and say nothing.
   - **Forgiving input**: `SIT_FLAG_SIT_TARGET` and any bit Second Life has not defined are ignored, never stored. A later Second Life flag then starts clear on every prim, rather than with whatever an old script once passed.
   - A prim with no sit target keeps its flags. They take effect when it gets one, and removing a sit target leaves them as they are.
3. **`llGetLinkSitFlags(link)`** answers the flags of one prim: `LINK_THIS`, `LINK_ROOT` or a prim's number. `SIT_FLAG_SIT_TARGET` is set when the prim's sit target is active. **Strict output**: a constant that names more than one prim, a seated avatar's link and a number that is no prim answer 0. The stored flags are answered whether or not the prim has a sit target, so a script can read what it set.
4. **Prim parameters**:
   - `[PRIM_SIT_FLAGS, integer flags]` sets as `llSetLinkSitFlags` does, and its get answers `[integer flags]` as `llGetLinkSitFlags` does. An incomplete rule sets nothing, as for every rule.
   - `[PRIM_ALLOW_UNSIT, integer allow]` and `[PRIM_SCRIPTED_SIT_ONLY, integer only]` set or clear one flag each. Any non-zero value is on. Their gets answer that flag as 1 or 0.
   - Until now the two older rules did nothing, and their set did not consume its value. This is a compatibility row of 10.1.
5. **What each flag does in the region**:
   - **`SIT_FLAG_ALLOW_UNSIT` is on for every prim unless a script turns it off** (question 1). When it is off, an avatar **that `llSitOnLink` seated** on that prim's sit target cannot leave it **by its own viewer's request**: the stand-up control, a sit request on another target or object, and the stand after "release keys" (the controls are still released). The flag is read when the avatar tries, so turning it on frees the avatar at once. Nothing else is held back: `llUnSit`, another `llSitOnLink`, **a teleport of any kind (the viewer's own too, so the avatar always has a way out)**, signing off, the object being removed, taken, returned or deleted, an ejection or ban from the parcel, and every stand the region makes itself. An avatar that sat by its own request is never held.
   - **`SIT_FLAG_SCRIPTED_ONLY`**: a sit the viewer asks for, and a bot's sit, choose among the free sit targets **without** the flag, in today's order. If none is free and the object has a sit target with the flag (free or taken), the sit is refused with an alert (question 5). An object with no sit target with the flag sits as today. `llSitOnLink` may use any free target.
   - **`SIT_FLAG_NO_COLLIDE`** is kept and read. It has **no effect today**, because a seated avatar in Halcyon has no collision body at all, so every seated avatar already behaves as if the flag were set. A later design that gives seated avatars a body reads the flag at the moment of sitting, as the wiki's caveat says.
   - **`SIT_FLAG_NO_DAMAGE`** is kept and read. It has no effect until Halcyon has damage. The damage design must not pass damage on to an avatar seated on a target with this flag.
6. **`llSitOnLink(agent_id, link)`** is checked in this order, and the first failure is the answer. Nothing happens to the avatar on any failure:
   1. **The link**: `LINK_SET`, `LINK_ALL_OTHERS`, `LINK_ALL_CHILDREN`, a seated avatar's link or a number that is no prim give `SIT_INVALID_LINK`. `LINK_THIS`, `LINK_ROOT` and a prim's number are read as for the other link functions.
   2. **The object**: an attachment (a HUD too), or an object being deleted, taken or crossing, gives `SIT_INVALID_OBJECT`.
   3. **The avatar**: not a key, not a root avatar of this region, or in transit gives `SIT_INVALID_AGENT`.
   4. **The permission** (point 7): if the script does not hold `HAL_PERMISSION_FORCE_SIT` granted by `agent_id`, the answer is `HAL_SIT_NO_PERMISSION`. The script also shouts once per run on the debug channel, naming the permission, so that a scripter porting from Second Life learns why.
   5. **The parcel**: an avatar banned from the parcel of the script's prim, or not allowed into it, gives `SIT_NO_ACCESS`.
   6. **The target**: the named prim's sit target if it is active and free, then every other active and free target in link order (today's order for a viewer's sit). Targets with `SIT_FLAG_SCRIPTED_ONLY` count. A target the avatar already occupies counts as free. None gives `SIT_NO_SIT_TARGET`.
   - **On success** the avatar stands from wherever it is (the ground, another object, or a seat that holds it under point 5, because the avatar granted this script the permission too) and is seated as a viewer's request is seated: the target, the prim's sit animation, the camera and `changed(CHANGED_LINK)`. It is then **marked as seated by a script** until it stands, and the answer is `SIT_OK`. An avatar already on the chosen target stays and is marked. There is no delay: the wiki gives none.
7. **The permission rule.** Halcyon has no experiences, so Second Life's rule (an experience the land allows and the avatar accepted) cannot be built. The experience stands in for the avatar's consent. The honest equivalent is that the avatar gives that consent directly, through the permission that a Second Life experience grant contains:
   - `HAL_PERMISSION_FORCE_SIT` is **0x20000**, the bit that every target viewer already shows as "Force your avatar to sit". A script asks for it with `llRequestPermissions(agent, ...)`, alone or with other permissions. The region sends an ordinary `ScriptQuestion` and the viewer writes the dialog. No region-made dialog is used, so ADR scripting/0006's "Scope" section is not involved.
   - **Only the avatar to be seated can grant it**, and any avatar in the region may be asked (as `PERMISSION_TRIGGER_ANIMATION`), never a group. It is **never implicit**: not for an attachment's wearer, not for an avatar already seated on the object, not for the object's owner. A bot has no viewer to answer the question, so it is never seated this way.
   - It is held, kept and lost exactly as every runtime permission is: one granter per script; cleared by a reset, a change of owner, a new request and asking for 0; and, on the MySQL region store, not kept over a region restart (only debit is).
   - Second Life has no land condition apart from its experience land. The parcel access check of point 6 stays.
   - If Second Life ever names the bit itself, Halcyon adds that name with the same value, beside the `hal` one.
8. **Storage: four new bits of the prim's existing server flags, and nothing else.** `ServerPrimFlags` gains `SitDenyUnsit` (0x200), `SitScriptedOnly` (0x400), `SitNoCollide` (0x1000) and `SitNoDamage` (0x2000). Each is its Second Life flag shifted left by 8. `SitDenyUnsit` is the **inverse** of `SIT_FLAG_ALLOW_UNSIT`, so that the clear bit of every existing and every new prim means "allowed" (question 1).
   - **No column, table, Thoosa member, XML element or database upgrade** is added. The bits ride in `prims.ServerFlags` (`int`, written with every prim by a writer that names its columns), in Thoosa member 64 and in the XML element.
   - **A region of 10.0.x keeps them** when it saves, copies, takes or crosses the object (Context, read at `v10.0.2`). protobuf-net passes an enum value it does not define through unchanged (the reader checks of ADR 0047 point 3). Nothing is lost under ADR 0047 point 4: the flags survive the mixed window.
   - The build adds a test: a part with all four bits set goes through the database row, Thoosa and the XML and comes back with the same flags.
9. **Crossing and travel.**
   - **The flags** travel with the object in its server flags: in a crossing (`/object2/`, Thoosa), a take and rez, a copy and an archive.
   - **The avatar's "seated by a script" mark** travels when the avatar crosses seated (a vehicle). It goes as bit 2 (`SeatedByScript`) of the agent's existing presence flags (`AgentPutMessage` member 37, `PresenceFlags`). The region entered restores the mark when it seats the arriving avatar again.
   - A region of 10.0.x tests only bits 0 and 1 of that field and rebuilds it from zero when it writes it (read at `v10.0.2`). So it ignores the mark and drops it when the avatar crosses on. That is ADR 0047 point 3's condition for a new value of an existing field: every older reader's handling was checked and is safe.
   - A teleport ends the seat, so it carries nothing.
10. **The viewer sees** what it sees for any sit, and **no target viewer needs a message change**:
    - A scripted sit is the region's normal `AvatarSitResponse` (autopilot off), followed by the object update that gives the avatar its parent. Firestorm's handler needs no pending request. With autopilot off it sets the sit camera and does not walk.
    - The permission is a `ScriptQuestion` bit that the viewer knows.
    - A refused stand is a control flag the region does not act on, and the viewer stays seated until an update says otherwise (Firestorm's `LLAgent::standUp` only sets the flag).
    - The flags themselves are never sent to a viewer. "Sit Here" stays in the menu, and the region refuses what point 5 refuses.
    - The viewer check of the build confirms this with the owner's daily viewer: the question's line, the unsolicited sit and a refused stand.
11. **Mixed versions (ADR 0047)**. This fits a minor: no format changes, and what an older region does not do harms nothing but the feature itself.
    - **Names**: on a region of 10.0.x, a script that uses the three functions, `PRIM_SIT_FLAGS`, the `SIT_*` constants or the two `HAL_` names does not compile. `PRIM_ALLOW_UNSIT` and `PRIM_SCRIPTED_SIT_ONLY` compile there and do nothing, as before.
    - **Flags**: flags set on 10.1 are kept by a 10.0.x region but **not obeyed** there. A viewer can sit on a scripted-only target, and an avatar seated by a script can stand. Back on 10.1 they are obeyed again.
    - **The mark**: an avatar that crosses seated through a 10.0.x region loses its mark, and can then stand.
    - **The permission**: a script holding `HAL_PERMISSION_FORCE_SIT` keeps the bit in its item's permission mask through a 10.0.x region, which does nothing with it.
    - The release notes list this under "While regions of the previous minor still run".

## Consequences

- Second Life's sit flags and scripted sitting are built, the owner's goal for scripting. The one difference is that the avatar grants a permission instead of accepting an experience. A ported script adds one `llRequestPermissions` line, and the debug-channel shout says so.
- A script seats one avatar per grant, because a script holds one granter at a time. A seat that serves many avatars asks each one before seating them, which is also what the avatar should see.
- A held avatar can always leave by teleporting. No script and no flag can trap a resident.
- Nothing is migrated and nothing is lost in a rollback: the flags are in data that 10.0.x already keeps.
- **The build touches `ScenePresence`** in a few places: the viewer's sit request and the target search, the stand-up control, the stand after "release keys", the copy of the presence flags in and out of a crossing, and the crossing's sit-again path. It adds one entry point for a scripted sit that reuses the sit response. It does not touch `SceneView`.

## Alternatives considered and not taken

- **Build Second Life's rule as written**: every call would answer `SIT_NOT_EXPERIENCE`, because there are no experiences. That is a function that always says no.
- **Delay `llSitOnLink` with experiences**, as the two per-avatar environment functions were (`lsl-coverage.md`). Those had no consent a viewer could show outside an experience. This one has a permission every target viewer shows in its own words, so there is no reason to wait.
- **Owner-only, as `llTeleportAgent` is without an experience**: this keeps the consent, but it stops the uses the function exists for (a seat or game that seats a visitor who agreed). The avatar is the one moved, and the viewer's line says exactly what it grants (question 4).
- **A high Halcyon bit** (as `HAL_PERMISSION_TRANSFER_OWNERSHIP`'s `0x40000000`): no target viewer can show it (ADR scripting/0006, Context). The viewers' own bit can be shown.
- **A column, or a table of its own, for the flags**: a 10.0.x region would lose them, and the existing server flags already travel everywhere a prim goes.
- **Store `SIT_FLAG_ALLOW_UNSIT` as set** (a bit that means "allowed"): every existing prim would read as "not allowed" without a back-fill, which a minor's script may not do (ADR 0047 point 2).
- **A new optional `AgentPutMessage` member for the mark**: this works too. The existing presence flags already carry per-avatar bits between regions, and their older reader was checked.

## Questions for the owner

1. **Answered 2026-12-08 (the owner): as recommended.** **A new prim, and every existing one, allows standing (`SIT_FLAG_ALLOW_UNSIT` reads as set until a script clears it)?** The wiki gives no default. Recommended: yes. An avatar is never held unless a script asks for it, and existing objects need no back-fill.
2. **Answered 2026-12-08 (the owner): as recommended.** **The permission's name and value: `HAL_PERMISSION_FORCE_SIT`, 0x20000, the viewers' own "Force your avatar to sit" bit?** Recommended: yes. Halcyon invents the LSL name, so it takes the `HAL_` prefix. The bit is the viewers', and it is the only one they can show for this.
3. **Answered 2026-12-08 (the owner): as recommended.** **The answer without the permission: `HAL_SIT_NO_PERMISSION` (-2), and `SIT_NO_EXPERIENCE_PERMISSION` stays Delayed?** Recommended: yes. The value is Second Life's code for "has not granted permission", so a script that compares numbers works. Defining the experience name instead would let more ported scripts compile, but its name says something Halcyon does not have.
4. **Answered 2026-12-08 (the owner): as recommended.** **Any avatar may grant the permission, not only the object's owner?** Recommended: yes, as point 7 says.
5. **Answered 2026-12-08 (the owner): as recommended.** **Alerts**: a refused manual sit on a scripted-only object gets "Only a script can seat you on this object.", and a refused stand gets "This seat holds you until its object lets you go. You can still teleport.", at most once per seating. Second Life's texts are not documented. Recommended: yes, and change the wording freely.
6. **Answered 2026-12-08 (the owner): as recommended.** **Make `PRIM_ALLOW_UNSIT` and `PRIM_SCRIPTED_SIT_ONLY` work in the same build**, as views of the same two flags? Recommended: yes. They are Second Life names that Halcyon already lists, they do nothing today, and Second Life keeps them beside the flags.
