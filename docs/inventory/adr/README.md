# Inventory: architecture decision records

Inventory storage (`InWorldz/InWorldz.Data.Inventory.Cassandra` and its MySQL replacement) and the inventory service (`Halcyon.InventoryServer`, AISv3). Decisions that bind Halcyon as a whole are in the root series, [docs/adr](../../adr/README.md); the rules for writing a record are in [ADR 0000](../../adr/0000-record-architecture-decisions.md).

Numbers are local to this series, which has no gaps. Cite a record from anywhere else as `ADR inventory/NNNN`.

| # | Decision | Status | Decided |
| --- | --- | --- | --- |
| 0001 | [Inventory storage: Cassandra with MySQL fallback, then MySQL only](0001-inventory-storage-cassandra-then-mysql.md) | Reversed (2018-10-18; configuration and binaries removed by 2018-12-04) | before 2015-09-11 (Cassandra adoption, exact date not recorded); 2018-10-12 to 2018-12-04 (reversal) |
| 0002 | [The inventory service: a grid process that serves AISv3 and the inventory fetch capabilities](0002-inventory-service-aisv3.md) | Accepted | 2026-11-15 |
| 0003 | [The inventory service runs as several copies behind a balancer](0003-inventory-service-scales-horizontally.md) | Accepted; decisions 1 to 3 amended 2026-11-16 (ADR 0034) | 2026-11-16 |
| 0004 | [Items embedded in notecards: a record made when the notecard is saved, read when an item is copied out](0004-notecard-embedded-items.md) | Accepted (the owner, 2026-11-17) | 2026-11-17 |
| 0005 | [The library's owner is Second Life's library owner](0005-library-owner-is-second-lifes.md) | Accepted (2026-11-19, the owner) | 2026-11-19 |
