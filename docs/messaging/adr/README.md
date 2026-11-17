# Messaging: architecture decision records

Instant messages between avatars and a resident's phone (`Halcyon.ImBridge`, built: brief 41 stages 1 and 2, stage 3 (group IM) is the owner's decision; operator guide and design in [docs/in-world-messaging.md](../../in-world-messaging.md)). Decisions that bind Halcyon as a whole are in the root series, [docs/adr](../../adr/README.md); the rules for writing a record are in [ADR 0000](../../adr/0000-record-architecture-decisions.md).

Numbers are local to this series, which has no gaps. Cite a record from anywhere else as `ADR messaging/NNNN`.

| # | Decision | Status | Decided |
| --- | --- | --- | --- |
| 0001 | [In-world IMs reach a resident's phone through a stock XMPP server and a Halcyon bridge](0001-instant-messages-through-an-xmpp-server-and-a-halcyon-bridge.md) | Accepted | 2026-11-16 |
