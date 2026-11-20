# `ReadOfflineMsgs`: the viewer reads its offline messages

Handoff brief 20 session B item 4. A region that uses the built-in offline message service ([api.md](api.md)) offers the capability `ReadOfflineMsgs`, which the current viewers use at login instead of the UDP request
`RetrieveInstantMessages`. It is **the region's second reader of the service's claim and acknowledge protocol**, never a reader of the `offlines` table: the capability claims through the region module's
`OfflineMessageService` client (`OfflineMessageModule.ReadAsync` and `FinishReadAsync`) and acknowledges what it delivered, and the UDP path is untouched.

Levels as elsewhere: **Documented** (the viewer's source, file and function), **Recalled**, **Measured**; **none is Measured**. The viewer read is Firestorm's `master`, 2026-11-20. The check request
`20-invitations-offline-groups` asks what only Second Life can answer.

## What the viewer does

**Documented** (Firestorm: `llimprocessing.cpp`, `LLIMProcessing::requestOfflineMessages`, `requestOfflineMessagesCoro`, `requestOfflineMessagesLegacy`, `processNewMessage`; `llviewermessage.cpp`,
`friendship_offer_callback`, `send_join_group_response`; setting `FSUseReadOfflineMsgsCap`, on by default):

- Once per login, when the avatar is valid, the region's capabilities have arrived and the mute list is loaded, the viewer asks `GET {ReadOfflineMsgs}`. It uses the capability only if **`AcceptFriendship`
  and `AcceptGroupInvite` are offered too**; otherwise it sends the UDP `RetrieveInstantMessages`.
- **A failed request** (any status that is not a success) **makes the viewer fall back to the UDP request**, once ("Falling back to legacy method"). That is how this region says "not now".
- The answer is an LLSD map `{ messages: [...] }` (or an array whose first element is the array; the map is what is sent). A message is a map: `from_agent_id`, `to_agent_id`, `from_group` (integer or the
  string `Y`), `offline`, `dialog`, `transaction-id` (the hyphen is the viewer's spelling), `timestamp`, `from_agent_name`, `message`, `parent_estate_id`, `region_id`, `position` (an array of three reals, or `local_x`,
  `local_y`, `local_z`), `binary_bucket` (binary), and optionally `asset_id` and `metadata`. Each goes through the same `processNewMessage` an instant message does.
- The viewer **never acknowledges anything**: it has no way to. What is done with a message after the answer is the region's.
- **A friendship offer and a group invitation with no `transaction-id`** are answered by the capabilities `AcceptFriendship` and `AcceptGroupInvite` ([../invitations.md](../invitations.md)); with one, by the UDP
  messages (`use_offline_cap = session_id.isNull() && offline == IM_OFFLINE` for a group invitation; for a friendship offer `online = (offline == IM_ONLINE)`).

## What Halcyon does

| | |
| --- | --- |
| Offered when | The region's offline messages run on **`[Messaging] OfflineMessageService`** (the built-in service). **With `OfflineMessageURL` (the website toolkit's page), with the IM bridge, or with no offline store it is not offered**: the viewer then sends `RetrieveInstantMessages`, which those answer as they always did. (A grid runs the built-in service **or** the bridge, never both: ADR messaging/0001 Amendment 5. This is why a bridge grid is not a case to handle: the capability simply is not there.) |
| The caller | The capability's agent, and nothing in the request names anybody: **an agent can claim only its own messages**, and the acknowledgement names the agent and the claim the service made, so it can delete only what that claim leased to that agent. |
| Where | The agent must be a **root agent in this region** (nothing is leased to an agent who is not here). Otherwise `503`, and the viewer's UDP request waits for the avatar to arrive as it always did. |
| One at a time | A second read for an agent while one is in flight is `429` (the guard the UDP request uses too), and an agent may read `6` times a minute (`429`). |
| The claims | Up to `5` claims, until one returns nothing (a claim is up to 100 messages and a mailbox holds 200 by default, so two are normal); if the bound is reached with more waiting, the rest is delivered the UDP way when the answer has gone out. No claim for an agent who has gone. |
| What the answer carries | The messages that need no module: an ordinary message, a message from an object, a friendship offer and its decline, a group invitation. `offline` is 1 for all of them (read from the store, whatever the sender put in the byte), and **a friendship offer and a group invitation carry no `transaction-id`**, so that the viewer answers them by capability. |
| What is handed over as before | The messages whose delivery is a module's work are handed to the scene as the UDP path hands them: a **group notice** (rebuilt from the group's records; its item is held for the member), a **friendship acceptance** (calling card and presence), the **inventory offers** and their answers (a transfer). They reach the viewer as instant messages and are acknowledged **at once**, as the UDP path does; they are not in the answer. |
| What is checked again | What the service hands out is checked again, as on the UDP path: nothing for **another agent**, nothing off the service's list of dialogs is shown to anyone (it is deleted, by its id; the log has the id and the dialog and never the text), and a message that cannot be read is released. |
| **When a message is deleted** | **Only after the answer that carries it was written.** The handler asks the server to tell it whether the answer went out (`OSHttpResponse.Completed`): written without an error, the messages the answer carried are acknowledged `delivered` and the service deletes them; not written (the viewer was gone before the answer, the connection broke), they are acknowledged `failed` and released, to be claimed again (each claim counts one attempt, three at most). **A viewer that drops mid-delivery loses nothing.** "Written" means the last byte was handed to the connection, not that the viewer read it: a viewer that dies after receiving the answer and before showing it loses the messages, which is the UDP path's property too. |
| A lost claim | A claim whose answer never came has leased rows and counted an attempt; the rows come back when the lease lapses (120 s). A claim lost after others succeeded still answers with what was gathered; one lost first is `503` (the viewer asks the old way, which retries at the lease). |
| A lost acknowledgement | The rows keep their lease and come back at the next login: **a message may be shown twice, never lost** (the same honest repeat as the UDP path). |
| The answer's size | At most 500 messages, each at most about 2 KB of text and 2 KB of bucket (the service's limits): about a megabyte at the very most. |
| Logs | The agent's id, counts, a message's id and dialog, the exception's type. **Never a body, a name, the service's address or its token.** |

LLSD is XML, so a carriage return in a message comes back as a line feed (an XML parser, the viewer's too, reads CR LF as LF); every other character is unchanged.

## Why a group notice and a friendship acceptance are not in the answer

They could be: the answer could carry a notice rebuilt with its item bookkeeping, and the acceptance's calling card could be made from the capability. Each is a copy of what a module does when the message arrives, and a copy
can drift. The viewer reads both ways identically (`processNewMessage`), so the only difference is the circuit they arrive on. If the owner wants one path for everything, it is a larger change with the group module's
notice rendering as an interface, and it is not done here.

## Tests

`OfflineReadCapabilityTests` (the region's side with a stub service: the answer's fields and types, no transaction id for an offer and an invitation, what is carried and what is handed over, what is acknowledged when
the answer was written and when it was not, nothing for another agent, an unreadable message released, a lost claim, the bounds, one at a time, not offered with the toolkit's page), `ResponseCompletedTests` (the
server tells a handler whether the answer went out, including a client that went away), `ReadOfflineMessagesCapabilityTests` (a headless viewer on a real region and the built-in service: a message stored for an absent
resident read once and deleted after the answer, a friendship offer read and answered by `AcceptFriendship`, a group invitation read and answered by `AcceptGroupInvite`, a group notice handed over, one agent reading only
its own, a flood).
