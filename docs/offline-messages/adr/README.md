# Offline messages: architecture decision records

The offline message service (`Halcyon.OfflineMessages`, `src/Halcyon.OfflineMessages/`): the instant messages kept for agents who are not logged in. Its contract is [docs/offline-messages/api.md](../api.md). Decisions that bind Halcyon as a whole are in the root series, [docs/adr](../../adr/README.md) (ADR 0033 decides that the service exists); the rules for writing a record are in [ADR 0000](../../adr/0000-record-architecture-decisions.md).

Numbers are local to this series, which has no gaps. Cite a record from anywhere else as `ADR offline-messages/NNNN`.

| # | Decision | Status | Decided |
| --- | --- | --- | --- |
| 0001 | [The offline message service shares the `offlines` table, and a message is claimed, then acknowledged](0001-offline-messages-service-and-storage.md) | Accepted | 2026-11-16 |
| 0002 | [`ReadOfflineMsgs` answers from a claim and deletes what it carried only after the answer was written](0002-readofflinemsgs-answers-the-claim-and-deletes-after-the-write.md) | Accepted (by the worker, for the owner's review) | 2026-11-20 |
