# 0006. Giving an object away needs its owner's consent, asked by the region in a dialog every viewer shows

- Status: Accepted 2026-12-07, with the recommended answers to questions 1 to 3 and the wording of point 3 as written; the owner's concern about reusing viewer UI is answered in "Scope: this is not a convention"
- Date: 2026-12-07
- Decided by: the owner, on acceptance (handoff brief 123 item B3; the design is the coordinator's)
- Builds on: scripting/0004 and the permission table of item B3 (who may call what)
- Read with: [lsl-coverage.md](../../lsl-coverage.md#brief-123-item-b3-giving-ownership-and-teleport-batch-s1-6) (every rule of `llTransferOwnership` and the permission table), [ADR 0022](../../adr/0022-viewer-support-target.md) (the target viewers)

## Context

`llTransferOwnership(key agent, integer flags, list options)` puts an object into an avatar's inventory: a copy with `TRANSFER_FLAG_COPY`, or the object itself with `TRANSFER_FLAG_TAKE`, which then leaves the world. Second Life's wiki asks for **no runtime permission**. What stops a script is only what the wiki lists: the object and everything it holds must be transferable, the avatar must be in the region, and an attachment, a group's object and the throttle refuse.

That leaves a script able to give away an object it did not make, without asking its owner:

- **A script by someone else inside a resident's own build** (a free resizer, a vendor or door script put into a full-permission build) can send a copy of the whole build to its author with `COPY`. `llGiveInventory` could only ever give the items in a prim's contents, never the object itself. Under `TAKE` the resident loses the build as well.
- **A transferable object a resident bought** can send itself back to its seller, or on to a third person, with `TAKE`.

A script can already destroy its object (`llDie`). What is new is that someone else gets it. Giving to the object's **own owner** is a take, and needs no consent.

The B3 report recommended a permission bit of Halcyon's that only the owner can grant, asked with `llRequestPermissions` as `PERMISSION_DEBIT` is. **That cannot work with the target viewers** (read in Firestorm 7.3's `process_script_question`):

- The viewer compares the bits a `ScriptQuestion` asks for with its own fixed table of twenty known permissions, and builds its dialog from the known bits only.
- An unknown bit is logged as "Permission is unknown and can't be granted" and dropped from the answer.
- A request made only of unknown bits shows no dialog at all, and the region never gets an answer.

So a new bit can never be granted, by any target viewer, and no region-side change alters what the viewer shows for a permission.

What a target viewer does show, whatever the region asks, is a **script dialog** (`ScriptDialog`, the message `llDialog` sends). The region writes the text and the buttons and chooses the chat channel. The viewer's answer (`ScriptDialogReply`) comes back on the resident's own circuit, carrying the object, the channel and the button pressed. That needs no external service, no web page and no viewer change.

## Decision

1. **A Halcyon permission, `HAL_PERMISSION_TRANSFER_OWNERSHIP`** (a high bit, `0x40000000`, far from Second Life's range, which ends at `0x100000` today), is needed for `llTransferOwnership` to give to **anyone but the object's owner**, with either flag. Giving to the owner needs nothing, as now.
   - Without the permission, the call answers `TRANSFER_NO_PERMS`. It shouts once on the debug channel per script run, naming the permission, so that a scripter porting from Second Life learns why. A refusal uses no turn of the throttle.
   - The permission is held, kept and lost exactly as every runtime permission: in the script item's granter and mask, cleared by a script reset, by a change of owner, by a new `llRequestPermissions` call (which replaces the mask, as always) and by asking for 0.
2. **Only the object's owner can grant it, and never a group**, the rule of `PERMISSION_DEBIT` and `PERMISSION_PRIVILEGED_LAND_ACCESS` (`MayGrantDebit`). A request naming another avatar shouts and asks for nothing.
3. **It is asked with `llRequestPermissions(owner, HAL_PERMISSION_TRANSFER_OWNERSHIP)`, alone.** A request that combines it with other bits shouts and asks for nothing (question 2). The region **does not send a `ScriptQuestion`**: it sends the owner a `ScriptDialog` from the object:
   - **Text** (written by the region, within the dialog's length limit): "This object wants to give itself, or copies of itself, to other residents, at any time and without asking again. Allow it only if you trust whoever made its scripts." The viewer adds the object's name and its owner's name above it, as for any dialog.
   - **Buttons**: `Allow` and `Deny`.
   - **Channel**: a random negative channel drawn for this request, never 0 and never `DEBUG_CHANNEL`.
4. **The answer is taken from the dialog reply packet, before it becomes chat.** The client handler of `ScriptDialogReply` checks for a pending consent with that object, channel and agent, ahead of turning the reply into chat:
   - A match is consumed. No script ever hears it, and no chat is sent.
   - `Allow` from the owner grants the bit and posts `run_time_permissions` with the mask. `Deny`, or any other label, grants nothing and posts `run_time_permissions(0)`, as a refused question does.
   - Chat typed on that channel is ordinary chat and never grants. A reply from anyone else, for another object, or after the request was replaced is dropped.
   - **A pending consent** is replaced by the script's next `llRequestPermissions`, and is lost with the script's reset, the object's removal, the owner leaving the region and a region restart. A viewer's `Ignore` sends no reply, so nothing is granted.
5. **No stored or wire format changes.**
   - The bit lives in the existing permission mask of the script item, which is stored and carried as an integer already.
   - A region of 10.0.x that receives a script holding it in a crossing keeps the bit and does nothing with it, because it has no `llTransferOwnership`.
   - The dialog and its reply are messages every target viewer already handles.
6. **Script-visible**: a new constant and a rule of a function new in 10.1, so no existing script changes. A script written for Second Life that calls `llTransferOwnership` without asking gets `TRANSFER_NO_PERMS` here. This is a compatibility row and an item in the 10.1 upgrade guide's script section.

## Alternatives considered and not taken

- **No permission, as the wiki has it.** This is parity with Second Life, and it leaves the build-copying case of the Context open. The owner's decision of 2026-11-24 is "no inherited bugs" ([compatibility.md](../../compatibility.md)), and a script by someone else should not be able to send a resident's build away.
- **A new bit asked with `ScriptQuestion`**, the B3 report's recommendation. No target viewer can show or grant it (Context), so a script that asks gets no dialog and no answer.
- **Reusing a bit the viewers know but Second Life never implemented**, `PERMISSION_RELEASE_OWNERSHIP` (`0x40`). It works in every viewer, and the region would read a grant of `0x40` as this permission. But the viewer's text is "Release ownership and become public": nothing becomes public, and a resident deciding whether to let an object give itself away would be told something else. It also gives meaning to a Second Life constant that Second Life might still define.
- **Reusing `PERMISSION_DEBIT`'s strong warning dialog.** Its text is about Linden dollars. Same objection, worse.
- **A page on the grid's website where the owner consents.** This needs an external call and a sign-in, and the grid pages hold no per-object state. The owner asked for none.
- **A viewer change** (a new known permission in Firestorm). This is possible as an upstream contribution, but it helps only the residents who run that viewer version, and the region still needs the dialog for everyone else. It may come later beside this decision, not instead of it.

## Consequences

- An owner sees one plain dialog, once, from a script that means to give things away, and can refuse. Until they allow it, the object can only give itself to them.
- A script written for Second Life needs one added line (ask for the permission in `state_entry` or on attach), and the debug-channel shout says so.
- A script can show a dialog that looks the same with `llDialog`, but cannot grant itself anything that way. Only the region's own reply, on the channel it drew, matched to the owner, the object and the pending request, grants the permission.
- The client stack gains one check before a dialog reply becomes chat. Its cost is a dictionary lookup per reply.

## Scope: this is not a convention

The owner's concern on review: a region that answers a script dialog itself is existing viewer UI put to a new use, and it should not become the way every new feature gets a user interface. The limits are:

- **A script dialog is used here for what it was made for**: an object asks its owner a question in words, and the owner presses a button. What is new is only who reads the answer: the region instead of a script. No viewer control is given a meaning its own label does not state. That is why reusing `PERMISSION_RELEASE_OWNERSHIP` was rejected above, and the same test applies to any later case.
- **The region answers a dialog itself only for a security consent** that a target viewer has no UI for, where going without the consent would leave a resident's property or account exposed. Convenience, settings and features are not reasons.
- **Each further use needs its own decision record**, which states why no existing viewer UI fits, why the consent cannot wait for a viewer change, and what the dialog's text tells the resident.
- **It is a stopgap.** Where a target viewer gains real UI for a consent, Halcyon uses that UI for the viewers that have it. The dialog stays only for the viewers that do not.

## Questions for the owner

1. **Is the consent wanted at all, against Second Life parity?** Recommended: yes, as above.
2. **Alone, or combined with other permissions in one request?** Recommended: alone. Combining would need a `ScriptQuestion` and a dialog answered separately, and one `run_time_permissions` built from both answers, for little gain.
3. **Should a script that the object's owner wrote get the permission without asking?** Here "wrote" means that the script item's creator is the object's owner, like the implicit grants an attachment's owner gets. Recommended: no. It is simpler, the dialog is one click, and a creator field says who made a script, not what its owner trusts.
4. **The wording of the dialog** in point 3: change it freely.

## The owner's answers (2026-12-07)

1. **Yes**, with a concern that this establishes a convention of reusing existing UI for new purposes. That concern is answered in "Scope: this is not a convention".
2. **Alone.**
3. **No.**
4. **The wording stands.**

## Notes

- **2026-12-07, after the security review of the build** (the decision above stands). (1) Point 1 says a new `llRequestPermissions` call "replaces the mask, as always": for this permission, as for a question answered with `ScriptQuestion`, the held mask changes when the owner answers (`Allow` or `Deny`), not when the request is made; asking for 0 clears it at once. (2) A request sleeps the script a second, as `llDialog` does, and no more than 16 questions wait on one owner, the oldest dropped first. (3) A change of owner cancels the pending questions of the object's scripts, and the former owner's later answer is dropped. (4) The consent is looked at again with every look at the object while the transfer runs, so a sale or a script reset in the middle of it stops the gift. (5) The dialog is named for the root prim, as the viewer's own permission question is; its object id is the prim the script is in.
