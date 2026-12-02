# Friendship offers and group invitations by capability

Halcyon answers a friendship offer or a group invitation that a viewer was given **while it was offline** the way the current viewers ask ([ADR 0022](adr/0022-viewer-support-target.md), handoff brief 20 session B item 3):
`AcceptFriendship` and `DeclineFriendship` for a friendship, `AcceptGroupInvite` and `DeclineGroupInvite` for a group. The UDP messages that always did this are kept, and **both paths go through the same
code**, so a viewer that answers by either is held to the same rule. Reading the offline messages themselves is `ReadOfflineMsgs` ([offline-messages/viewer-capability.md](offline-messages/viewer-capability.md)).

Every claim about Second Life or a viewer carries a level: **Documented** (read in the viewer's source, with the file and function), **Recalled** (believed, not read) or **Measured** (run in Second Life). **None is
Measured.** The viewer read is Firestorm's `master` (the OpenSim build), on 2026-11-20. The check request `20-invitations-offline-groups` lists what only Second Life can answer.

## What a viewer does

**Documented** (Firestorm: `llviewermessage.cpp`, `friendship_offer_callback`, `accept_friendship_coro`, `decline_friendship_coro`, `response_group_invitation_coro`, `send_join_group_response`;
`llimprocessing.cpp`, `LLIMProcessing::processNewMessage` (the cases `IM_FRIENDSHIP_OFFERED` and `IM_GROUP_INVITATION`), `requestOfflineMessages`; `llviewerregion.cpp`, the capability names):

- **A friendship offer** is answered by `POST {AcceptFriendship}?from={offering account}&agent_name="..."` (an empty LLSD body) or `DELETE {DeclineFriendship}?from={offering account}`, **when the offer reached the viewer
  as an offline message** (the IM's `offline` byte is not "online") and the region offers the capability; otherwise by the UDP `AcceptFriendship` or `DeclineFriendship` with the offer's transaction id. The viewer reads
  `{ success: true }`, and on success tells the resident "friendship accepted" or "declined". Firestorm has a setting for the capabilities, `FSUseReadOfflineMsgsCap` (on by default).
- **A group invitation** is answered by `POST {AcceptGroupInvite}` or `{DeclineGroupInvite}` with the LLSD `{ group: <group id> }` **when the invitation has no transaction id and is an offline message**
  (`use_offline_cap`); the group id is the invitation's sender (`from_group ? from_id : aux_id`). Otherwise the viewer answers by the instant message `GroupInvitationAccept` or `GroupInvitationDecline` with the
  invitation's session id. On `{ success: true }` the viewer asks for its agent data again and drops what it knew of the group.
- **All three capabilities must be offered** for the viewer to use `ReadOfflineMsgs` at all (`requestOfflineMessages`: "Offline messages capability provides no session/transaction ids for message AcceptFriendship and
  IM_GROUP_INVITATION to work"). A region that offers `ReadOfflineMsgs` and not the other two is read the old way.

## Friendship offers

**Before this change an offer left no trace in the grid**: the offer's instant message carried the offering agent's id as its transaction id, "so we can be stateless" (the code's own comment), and the UDP
`AcceptFriendship` made the two accounts friends for whatever id it named, **whether or not an offer had ever been made**. Any logged-in agent could befriend any account (and so see when it is online). It was a bug,
and the capabilities would have been the same bug with another name, so the fix is the design:

| | |
| --- | --- |
| The record | The core table `friend_offers` (core upgrade 17): one row for (recipient, offering account) and the time. Written **before** an offer is sent (a repeat only renews it); if it cannot be written the offer is not sent and the sender is told. |
| Answering | One statement, `DELETE ... WHERE to_agent_id = <the answering agent> AND from_agent_id = <from> AND offered_at > <now - life>`; **the row count is the answer**. An offer is answered **once**, by **the account it was made to**, and not after `[Friends] OfferTtlDays` (30), whichever region it was made in and whichever answers it, however many answers race. |
| Who answers | The capability's agent, always: the caller of a capability is the agent it was made for, and the request names only `from`. What the request says of the invitee (`agent_name`) is never read. The UDP message is answered for the client's own agent, not the agent id its packet carries. |
| Whose offer | The invitation id is the pair (invitee, offering account), and the invitee is the caller's. There is no id to guess and no id of another account's to be given: `from` an account that offered the caller nothing, an offer made to somebody else, an offer already answered and an offer past its life all find **no row** and get **the same answer** (`200 { success: false }`), so a probe learns nothing about other accounts' offers. |
| Rights an accept grants | The default: each side may **see the other's online status** (`CanSeeOnline`, bit 1) and nothing else; the viewer's friends list changes them later. |
| Already friends | An accept of an offer from an account that is already a friend uses the offer up and changes nothing (success). |
| A decline | Ends the offer and tells the one who made it ("declined"), as the UDP path always did; **and now only when there was an offer**: a decline of an offer that was never made sends nobody anything (it could be used to put a "declined" notice in any account's viewer). |
| Bounds | A recipient holds at most `[Friends] MaxOffersPerAgent` (200) offers and an account has at most as many outstanding: the oldest goes when a new one arrives (so an account cannot leave a row for any number of random recipients, and a crowd cannot bury one's offers beyond the cap). An agent may call the capabilities `[Friends] RequestsPerMinute` (60) times a minute (`429`); the body is read to 4 KiB (`413`). |
| How fast offers are made | An agent may make `[Friends] OffersPerMinute` (10, 1 to 600) offers a minute: the next is neither recorded nor sent, and the sender is told ("You are offering friendship too quickly"). The count is kept per region process, in memory (`FriendOfferRules`). Offers are made only by the instant message (there is no capability for making one), so that is the path it is on; the answering capabilities have their own `RequestsPerMinute`. |
| Only to an account | An offer is recorded only when the recipient is an account (the user service knows it): an offer to an id nobody holds is dropped with a log line, and no row is written for it. An offer to a random id still counts against the sender's minute, so a probe for accounts is bounded as well. |
| Taken and not honoured | An accept takes the offer first (that is what makes it once), then makes the friendship. **If the friendship's own writes then fail, the offer is put back** (renewed, so its life starts again), the resident is told it is unavailable and the answer is `503`; before, the offer was used up and nothing was made. A failure to put it back is logged, and the offering account offers again. |
| Muted | An offer from an account the recipient has muted is not made at all (the offer is dropped before it is recorded), as before. |
| What a grid sees | A region whose core database lacks the table logs one error when it loads and **refuses friendship offers and their answers** with an alert to the resident (a friendship nobody can check is not made); run `hc-database --upgrade --type core`. A database that is down is "temporarily unavailable". |

An offer made before the upgrade has no row, so it cannot be accepted: the offering account offers again (that is the cost of the fix, and is in [upgrading.md](upgrading.md)).

**Not changed, and worth knowing.** A friendship's calling cards are made for the accepter when they accept and for the offering account when "accepted" reaches them (`FriendsModule.OnGridInstantMessage`, which still
trusts a grid instant message: the region's `grid_instant_message` handler needs the grid key but trusts what a holder of it sends, ADR messaging/0001). That message makes a calling card and a presence update, never a friendship, so it cannot be used to make one.

**A limit that stays, said plainly.** The recipient's cap (`MaxOffersPerAgent`, 200) drops the **oldest** offer when a new one arrives, so an attacker with 200 accounts, each making an offer, can push a victim's real, older offers out of the 200 places. The rate limit makes that slow (10 offers a minute for each account) but not impossible, and there is no cheap sound rule to tell a real offer from an attacker's: an offer from an existing friend is already worthless (accepting it changes nothing), but an attacker is not a friend, so "never evict a friend's offer" protects nothing that matters. The answer is the operator's: raise `MaxOffersPerAgent` (to 1000) where it is a concern, and block the accounts (`halcyon-admin`).

## Group invitations

`AcceptGroupInvite` and `DeclineGroupInvite` find **the invitation that was sent to the caller for that group** (a group holds one invitation for an agent at a time; a new one replaces it) and answer it with
`FlexiGroupsModule.AnswerInvitation`, **the same method the UDP instant message uses**, so the rules cannot drift apart:

- The invitation must be **the caller's** (the id on the invitation, never one the request carries). An invitation sent to somebody else is not found, not read, not removed and not told of: the answer is the
  same `{ success: false }`. The request names a *group*, so there is no invitation id to guess; an invitation's own id given as the group is no group.
- **Not past its life** (`[Groups] InviteTtlDays`, 90): an expired invitation makes no member, is removed, and the accepter is told ("This invitation has expired."). Accepting twice, accepting after a decline and
  declining twice are all "no invitation": the invitation is removed by every answer.
- **The role it names must still exist** (a role deleted since is "no longer valid", and the invitation goes), and an invitation to the **Owners role makes the invitee a member**: the invitation does not record who
  sent it, so that they are still an owner cannot be checked, and an owner gives the role (docs/groups.md). The invite-time checks (`Invite` power, `AssignMember` and the rest for a role) are made when the invitation
  is **sent** and are not repeated at the accept: **an inviter demoted in the meantime has still invited** (an inviter column in a later core upgrade would let the accept check it again).
- **The number of groups an agent may be in** (100) stops the join, with the same alert; there is no member limit on a group, so "a group at its member cap" has no meaning here.
- **An invitation is answered once, whatever races for it.** The answer takes the invitation first with one conditional delete (`TakeAgentToGroupInvite`, the row count is the answer), then adds the member; of any number of answers made at the same moment exactly one adds the member and sends "You have been added to the group", the others find nothing (`success: false`). **If the join then fails** (the 100-group limit, the database) **the invitation is put back** (`RestoreAgentToGroupInvite`: its life starts again, and never over a newer invitation of the same agent to the same group), as an invitation that could not be honoured always stayed. The `XmlRpc` provider cannot delete conditionally (its service removes an invitation by id and does not say whether it did), so there the invitation is removed after the join, as it always was.
- **Already a member**: the invitation is used up, nothing is added twice.
- A **banned** account cannot be invited and cannot join, by this or any other path ([groups.md](groups.md#the-ban-list)); a ban that was made after the invitation makes the accept fail and removes it. The inviter is told **"That resident cannot be invited to the group."**, which does not say why: an inviter who holds the `Invite` power and not the ban power must not learn that a ban exists (the viewer shows the text, as an alert).
- The answers are the same `{ success }`; an agent may call them `60` times a minute (`429`), the body is read to 4 KiB (`413`); the groups being away is `503`. Nothing is logged but the agent's id and the exception's type.
- Not offered when groups are off, and **not answered by the `XmlRpc` provider** (the remote service finds an invitation only by its id): there the answer is "no invitation".

## Security notes (for the reviewer)

The gates are `FriendOfferStore` (the one conditional statement), `FriendsModule.AcceptOffer` and `DeclineOffer` (the one place a friendship is made), `FriendshipCaps`, `FlexiGroupsModule.AnswerInvitation` and
`GroupInvitationCaps`. **Replay**: every answer removes what it answers in the statement that checks it. **IDOR**: no id of another's is ever accepted, the caller is the capability's agent. **Enumeration**: one answer for
every reason. **Races**: the database decides (`FriendOfferStoreTests.SixteenAnswersAtTheSameMomentHaveExactlyOneWinner`). **Logs**: ids and exception types, never a name, a message or an address.

## Tests

`FriendOfferStoreTests` (MySQL: once, only the invitee, expired, renewed, 16 racing answers, the caps, no self-offer), `FriendOfferRulesTests` (the offer rate, only to an account, an offer put back when the friendship fails), `GroupInvitationProviderTests` (MySQL: 16 racing answers have one winner, an invitation put back and never over a newer one), `FriendshipCapsTests`, `GroupInvitationCapsTests` (the requests), `FriendshipCapabilityTests` and
`GroupInvitationCapabilityTests` (a headless viewer on a real region: accept, decline, replay, another account, expiry, an offer for an absent resident, the UDP messages held to the same rule, the Owners role, a deleted role,
the number of groups, a malformed request and a flood), `SchemaUpgraderTests` and the database tool tests for core upgrade 17.

## What a viewer should show (the human pass)

[viewer-validation.md](viewer-validation.md), the block "Brief 20 session B": with Firestorm's OpenSim build and Cool VL Viewer, offer a friendship to an offline friend, log in as them, accept and decline; the same for a group
invitation.
