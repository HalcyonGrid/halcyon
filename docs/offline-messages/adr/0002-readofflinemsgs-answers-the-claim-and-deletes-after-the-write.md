# 0002. `ReadOfflineMsgs` answers from a claim and deletes what it carried only after the answer was written

- Status: Accepted by the worker of handoff brief 20 session B (2026-11-20), for the owner's review; nothing in it is a decision about a process or a stored format that ADR 0033 had not already made.
- Date: 2026-11-20
- Decided by: the worker of brief 20 session B; the owner's direction was that `ReadOfflineMsgs` uses the claim and acknowledge protocol through the region module, never the `offlines` table, and does nothing harmful on a grid that
  runs the IM bridge or `OfflineMessageURL`.
- Refines: 0001 (the claim and acknowledge protocol), ADR 0033 point 3; messaging/0001 Amendment 5 (the bridge and the built-in service are exclusive)

## Context

The current viewers read a resident's offline messages with the capability `ReadOfflineMsgs` (`GET`, answers `{ messages: [...] }`) when the region also offers `AcceptFriendship` and `AcceptGroupInvite`, and the viewer
**never acknowledges** what it was given (Firestorm `LLIMProcessing::requestOfflineMessagesCoro`). The service deletes only what a region acknowledges as delivered (0001), so something in the region has to decide when a
message the answer carried counts as delivered.

## Decision

1. **The capability is the region's second reader of the claim and acknowledge protocol.** It claims through `OfflineMessageModule`'s service client and acknowledges through it; it reads no table and adds no second client. It is offered **only in the module's `service` mode**: with `OfflineMessageURL` (the website toolkit's page) or the IM bridge (which cannot be combined with the service) it is not offered, and the
   viewer sends the old `RetrieveInstantMessages`, which those answer. "Not offered" is the answer that harms nothing and needs no case for each way a grid can be configured.
2. **A message is deleted only after the answer that carried it was written.** The HTTP server tells a handler whether its answer went out (`OSHttpResponse.Completed`, called once from the write's completion); the
   carried messages are acknowledged `delivered` then, and `failed` (released, to be claimed again) if it did not. An answer that the server could not write is given back and loses nothing. **The honest limit:**
   "written" is the last byte handed to the network stack, not that the viewer read it, so a message whose answer was handed over and then lost with the connection (the viewer's request timed out
   at the same moment, the connection dropped, the viewer died before showing it) can be lost; the UDP path has the same property. The window is small and bounded: the claims of one read share a budget
   (`[Messaging] OfflineMessageReadBudgetSeconds`, 8 s, 2 to 30) well under the viewer's own 30 s request timeout, an answer that would come later than that is given back unsent, and the viewer
   never acknowledges, so it has no way to ask for a message again: its fallback to the UDP request (after a failed request only) finds nothing that was already deleted. Which statuses the viewer
   retries is in [viewer-capability.md](../viewer-capability.md).
3. **The answer carries only the messages that need no module**: an ordinary message, a message from an object, a friendship offer and its decline, a group invitation. The rest (a group notice, a friendship acceptance, the
   inventory offers and their answers) are handed to the scene exactly as the UDP path hands them, because a module does work when each arrives (a calling card, the notice's pending item, a transfer) and a copy of that
   work in the capability would drift. They are acknowledged as the UDP path acknowledges them, after the scene took them.
4. **A friendship offer and a group invitation carry no `transaction-id`**, which is how the viewer decides to answer them with `AcceptFriendship` and `AcceptGroupInvite`; those capabilities find the offer by who made it.
5. **Bounds.** At most five claims (until one returns nothing); the rest, if the bound is reached, goes the UDP way; one read for an agent at a time (the guard the UDP request uses); six reads a minute; the agent must be a
   root agent here (`503` otherwise, and the viewer falls back to the UDP request, which waits for the agent to arrive).

## Consequences

- A grid on the built-in service gets one HTTP request instead of a burst of UDP instant messages for the common messages, and a viewer that uses the capability exercises the two answering capabilities.
- Two circuits deliver one login's messages (the answer and instant messages) when a mailbox holds a notice or an inventory offer. The viewer reads both with the same code.
- A lost acknowledgement means a message may be shown twice, never lost: the same property as 0001.
- A change to which dialogs are carried is one method (`OfflineMessageLlsd.IsCarried`) and a test.

## Alternatives considered

- **Answer empty and deliver everything by UDP.** Simplest, and it works with every viewer; it makes the capability a no-op that exists only so the viewer takes the path, and gives up the property that a viewer which
  drops mid-delivery loses nothing (the UDP hand-over acknowledges when the scene took the message, not when the viewer got it).
- **Carry everything.** Needs the group module's notice rendering and the friendship and inventory modules' side effects as interfaces the capability calls. A larger change with a risk of drift; not done, and the way to it is
  open.
- **Acknowledge before the write.** A viewer that drops loses the messages.
