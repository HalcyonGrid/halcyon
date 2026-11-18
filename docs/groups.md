# Groups

How groups work in Halcyon: where they run, what is stored where, who may do what, what is held per process and for how long, what
group chat costs, what a resident sees when the database is away, and what is not done. A grid gets all of this with **no group
setting and no website toolkit** (ADR 0033 point 2.4: a baseline feature works with no URL set). This page describes the code as it is
after brief 38; [compatibility.md](compatibility.md) lists each behaviour change as a change.

## Where groups run

Groups are **in the simulator**: the FlexiGroups region module (`src/Halcyon.Region/OptionalModules/Avatar/FlexiGroups/`) with its data in
MySQL, the way a viewer's mute list and profile are (ADR 0033 point 4: what a viewer asks over UDP is answered by a region module with
its data in the database). Every simulator process runs the module and reads and writes the group tables directly, so any number of
regions agree on a group's data, and no grid service is added. The simulators are exempt from the horizontal-scaling principle (ADR 0032:
a region is not a service behind a balancer); the shared state is the core database.

| Table | Holds |
| --- | --- |
| `osgroup` | the group: name, charter, founder, insignia, and its options (open enrollment, fee, listed, mature, published) |
| `osrole`, `osgrouprolemembership` | the roles (Everyone and Owners exist from creation) and who holds which |
| `osgroupmembership` | the members: group, agent, selected role, contribution, list-in-profile, accept-notices |
| `osgroupinvite` | pending invitations (with `TMStamp`) |
| `osgroupnotice` | the notices, with the sender, subject, text and the item a notice carries |
| `offlines` | a notice for an offline member is stored as its notice id only, and rebuilt from `osgroupnotice` when it is replayed |

The website toolkit writes `osgroupmembership` and `osgrouprolemembership` too; no column changed in brief 38, so it keeps working.

## Settings and defaults

[configuration.md](configuration.md#groups) has the table. The point: **nothing is needed**. No `[Groups]` section means groups on, the
FlexiGroups module, the `Native` provider and the core database (`[Startup] core_connection_string`, the string the region already needs).
`Enabled = false` turns groups off. `InviteTtlDays` (90) and `NoticeTtlDays` (0, keep) are the only limits a grid may want to change.

A group database that cannot be opened **when the region starts** stops the region with one line that names the setting and the exception's
type and never prints the connection string; a `Provider` or `NativeProviderDBType` that is not valid stops it too and names the valid
values. (The alternative, a loud log and groups off, is the owner's to prefer.)

## What a resident sees when the database is away

After start-up, a database that goes away is logged at Error, once a minute for each cause (type and MySQL error number, never the
string), and the five actions that have a reply path say so: creating a group, inviting, accepting an invitation, joining, and sending a
notice answer "Groups are temporarily unavailable. Please try again later." **A read that gets nothing back shows nothing**: the viewer's
group list, a roster or a notice list is empty, with no alert. A write that failed stores nothing; a group that cannot have its founder added is rolled back, and deleting a role removes its members' selections and
pending invitations in one transaction.

## Who may do what (the audit, as built)

26 handlers were audited against the viewer's own meaning of each power (the viewer's source, `roles_constants.h`: *Documented*). Result
after brief 38 stage 3 and its review fixes: **26 complete, 0 partial, 0 missing**. The checks are made in the module and, for anything that
changes data, again in the provider (`NativeGroupDataProvider.TestForPower`), so a packet, a capability and an instant message meet the same
rule. Each has a test (`GroupLifecycleTests`, `GroupNoticeTests`, `GroupTests` in the viewer harness, `tests/Halcyon.Region.Tests/Groups/`).

| What the viewer asks | Module method | The check |
| --- | --- | --- |
| Activate a group | `ActivateGroup` | membership (or no group): `Scene.MayActivateGroup`, in the UDP handler and in `ScenePresence` |
| Roles the agent holds (titles) | `GroupTitlesRequest` | the agent's own roles only |
| A group's profile | `GroupProfileRequest` | none: public, as the viewer's group search shows it |
| The member list (`GroupMembersRequest`, and the `GroupMemberData` capability) | `GroupMembersRequest` | a member (or a god) sees the list; anyone else sees the owners only |
| Role data, role members | `GroupRoleDataRequest`, `GroupRoleMembersRequest` | a member or a god; nobody else (before brief 38: anyone, any group id) |
| Create a group | `CreateGroup` | a unique name; the fee when `[Economy] PriceGroupCreate` is above 0; making groups is not otherwise limited, by number or rate |
| Change a group's identity and options | `UpdateGroupInfo` | `ChangeIdentity` for the charter, insignia, list, publish and mature flags; `ChangeOptions` for open enrollment and the fee; the part a sender may not change is left as it was and the rest applies |
| Accept notices, set a title | `SetGroupAcceptNotices`, `GroupTitleUpdate` | the agent's own membership row; a role the agent holds |
| The notice list | `GroupNoticesListRequest` | a member whose roles have `ReceiveNotices`, or a god |
| One notice | `GroupNoticeRequest` | the same |
| Create, change, delete a role | `GroupRoleUpdate` | `CreateRole`, `RoleProperties` (name, title, description), `ChangeActions` (the powers), `DeleteRole`; a role keeps only powers its maker holds; the Everyone and Owners roles cannot be deleted; the Owners role's powers are the owners' to change |
| Give or take a role | `GroupRoleChanges` | `AssignMember`, `AssignMemberLimited`, `RemoveMember`; the role's powers must all be held by the sender; the Owners role only by an owner; the receiver must be a member |
| Join | `JoinGroupRequest` | open enrollment, or a pending invitation that has not expired; the 100-group limit |
| Leave | `LeaveGroupRequest` | the agent's own membership |
| Eject | `EjectGroupMemberRequest` | `Eject` |
| Invite | `InviteGroupRequest` | `Invite`, and the role rule above: the Owners role is never given by an invitation (the row does not record who sent it, so it cannot be checked again at accept) |
| Accept or decline an invitation (instant message) | `OnInstantMessage` | the invitation was sent to the agent; not expired ("This invitation has expired."); the role still exists |
| Send a notice (instant message) | `OnInstantMessage` | `SendNotices`; the sender is stored as the authenticated name, not the name in the message; a message with no client behind it sends none |
| Take or decline a notice's item | `OnInstantMessage` | the notice IM's session id answers only to the member it was sent to, once; membership and `ReceiveNotices` are checked again at the accept |
| Group chat: start, send, drop | `XmlRpcGroupsMessaging` | `JoinChat`; muters are skipped |
| Group search | the provider's `FindGroups` | only groups shown in the list, at least 3 characters, the text as text (`%` and `_` are themselves), at most 100 results |
| A group's name from its id | `UUIDGroupNameRequest` | none: names are public |
| Deed land to a group | `LandManagementModule` | `LandDeed`, in the land module, and the object permission rules |
| Group accounts and proposals | stubs | not built (no group money) |

The text a resident types (names, role names, titles, descriptions, notice subjects, the sender's name) is stored as one line without
control, format, unpaired-surrogate, private-use or unassigned characters; a notice's body and a charter keep their newlines. **The one format
character kept is the zero width joiner**, only between two ordinary characters of which one is a pictograph, a variation selector or a combining mark
(so an emoji sequence or an Indic conjunct survives, and "Adm" + joiner + "ins" is just "Admins"), and at most ten in a string. Limits: 50 roles and 500 pending
invitations for a group and 200 notices (the oldest is deleted when the 201st is added); a refused role or invitation says why.

### The powers

`GroupPowers` has 51 members; Halcyon checks **37** of them (the group's own, the land powers in the land module, the object powers in
the permissions module, `AllowSetHome`, `ActiveGroup`, `JoinChat`, `ReceiveNotices`, `SendNotices` and the role and membership powers above).
**Fourteen are not checked**, listed for the owner and not fixed because each belongs to a feature Halcyon does not have or is a design
choice:

- `ModerateChat` (the group chat moderator), `MemberVisible` (member shown in the directory) and `AllowVoiceChat` (voice is not built);
- eleven for features Halcyon lacks: `LandEdit`, `AllowFly`, `LandGardening`, `ObjectSetForSale`, `Accountable`, `HostEvent`,
  `StartProposal`, `VoteOnProposal`, `ExperienceAdmin`, `ExperienceCreator`, `GroupBanAccess`.

The Everyone role of a new group has `AllowSetHome`, `JoinChat`, `AllowVoiceChat` and `ReceiveNotices` (the viewer's own defaults, less
`Accountable`); the Owners role has every bit.

## What is per process, and the bounds

Group data is in MySQL and is read by every process; a few things are held in a process's memory, and each is bounded:

| State | Where | Bound |
| --- | --- | --- |
| A client's map of its groups and their powers (what the permission side reads: land powers, object and item group checks, `FastConfirmGroupMember`) | the region process the agent is in | refreshed by a group data update **in that process**: at login, at a region crossing, and when a role change is announced in that process. A member who loses a role, a power or the group in another process keeps the old powers in this one **until they relog or cross a region**: longer than the 30 seconds of the scene's own membership cache. The group module's own actions (notices, role edits, invitations, ejection, the lists) read the database every time. |
| The push after a role or power change | the process where the change was made | every online member **in that process** is sent their group data again; the first change in a second goes at once and the rest as one push a second later. Members in other processes learn at their next group data update (login, crossing). A cross-process push is a later design and would use the shared store of ADR 0034 or the optional broker of ADR 0029 |
| Pending notice items (`PendingNoticeAttachments`) | each process | 1,000 entries, 24 hours, 20 for each member, oldest first; an entry answers only to the member the notice was sent to, once. An accept after the member moved to another process says "The notice is no longer pending; open it again from the group's notice list." and re-opening the notice from the list refills it. A notice sent to more than 1,000 local members at once can push the oldest out |
| Group chat sessions (`m_agentsInGroupSession`, `m_agentsDroppedSession`) | each process | for the life of the process, one entry for each member in a session; nothing in them is needed for delivery |
| Invitations and notices | MySQL | `InviteTtlDays` (90) and `NoticeTtlDays` (0: kept). Ages are the **database's clock** (`NOW()`, `UNIX_TIMESTAMP()`), so a region with a wrong clock can neither hide nor purge a row. Every region deletes expired rows at start-up and then daily, 500 rows at a time; the statement is idempotent and never touches a row that is still good, so any number of regions may run it. A purged notice's item stays in the group's inventory. |

## Group chat across processes, and what it costs

Group chat was run with members in **two simulator processes** (`tests/Halcyon.ViewerTests/GroupTests.cs`): it delivers both ways, a member
who dropped the session stops receiving, a member whose roles lack `JoinChat` is not sent it, an offline member is not tried and nothing is
stored for them. The sender's region fans a message out: a member in the same process is handled directly; **every other online member costs
one instant message through the message transfer module** (a user server lookup, a grid server lookup and one XML-RPC `grid_instant_message`
call, per member per message). Measured with one member in the other process: **3 to 8 milliseconds** from the sender's call to the message at
the member (a first message in a run 14 to 23). The receiving process invites a member it has not seen into the session and tracks it itself.
Not tested: the participant list with members in several processes, and a member who changes process being invited again (by reading, they
are). Nothing found needs state shared between regions; if it did, that would be a design change (decision 1 of brief 38), not a fix.

A group chat message is **never stored**: an offline member does not get it (a group invitation and a group notice are stored; see
[in-world-messaging.md](in-world-messaging.md) and [offline-messages/](offline-messages/)).

## Items shared to a group: the inventory service

A viewer sets an item's group, and the group-owned flag, only to a group the agent is in. The region asks the agent's own client. **The
inventory service (AISv3) asks the database**: `GroupMembership` reads `osgroupmembership` with one primary key lookup `(GroupID, AgentID)` as
the agent of the capability, only when an update sets a group other than the stored one or sets the flag. `EXPLAIN` says `type=const,
key=PRIMARY, rows=1`, so no index was added; it is **never cached** (the staleness bound is none: a member who leaves is refused by the next
call on every copy), it does not use the shared store (the database is the truth), and a lookup that cannot be made answers `503` and sets
nothing (fail safe: never a yes on a guess). **Leaving a group does not unshare**: an item already shared to a group stays shared with it after the owner
leaves (or is ejected); the check is on setting a group, so the owner can still clear it, and cannot re-set it. That is the real exposure of this check; the gap
between the check and the write is negligible beside it. The service's `core_connection_string` must reach `osgroupmembership`; see
[inventory/scaling.md](inventory/scaling.md) and [compatibility.md](compatibility.md).

## Not done, and the owner's questions

- **Group money** (`grid-features.md` row 17): no group ledger; contributions do nothing; buying group-owned land above 0 is blocked.
- **A default group for a new account** (brief 4 of the grid-features list, after the account service).
- **`GroupAPIv1` and the invitation capabilities** (brief 20), group voice.
- **Cross-process role push** and **cross-process chat session state** (above): by design not done; delivery works without them.
- **The notices' limits and life in Second Life** (how long a subject and a message may be, how many the list shows, whether a departed member still
  sees them) have not been measured; no Second Life number is used in code or in these docs until it is. Halcyon keeps notices for ever,
  caps them at 200 a group and stores a subject up to 255 characters.
- **Removed or kept by the owner:** the `XmlRpc` provider is kept (the owner may delete it); the stub groups module is gone.
- **An inviter column** (core upgrade, a new column in `osgroupinvite`) would let an owner be invited to the Owners role; today the invitee joins
  as a member and an owner gives the role.
