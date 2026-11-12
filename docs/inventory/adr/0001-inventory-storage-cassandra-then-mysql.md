# 0001. Inventory storage: Cassandra with MySQL fallback, then MySQL only

- Status: Reversed (2018-10-18; configuration and binaries removed by 2018-12-04)
- Date: before 2015-09-11 (Cassandra adoption, exact date not recorded); 2018-10-12 to 2018-12-04 (reversal)
- Recorded: 2026-11-11, retrospectively from git history

## Context

OpenSimulator 0.6.5 had a standalone InventoryServer. It is absent from the first Halcyon commit (65b5afe4, 2015-09-11). The inventory storage in that commit is the Cassandra plug-in described below.

## Decision

### Phase 1 (visible at import): Cassandra, with a MySQL fallback for unmigrated users

`InWorldz/InWorldz.Data.Inventory.Cassandra` was the inventory plug-in at import. `Halcyon.sample.ini` set `inventory_plugin = "InWorldz.Data.Inventory.Cassandra.dll"`, `inventory_cluster`, `legacy_inventory_source` (a MySQL connection string) and `migration_active = true`.

The code shows how the two stores coexisted. `CassandraMigrationProviderSelector.GetProvider(userId)` returns Cassandra storage for users recorded as migrated, MySQL storage for users not yet migrated, and throws while a user's migration is in progress. Each lookup of an unmigrated user's status queried the database. Migration therefore ran per user while the grid was live.

Design documents survive in the history: `cassandra_datamodel.txt` (keyspace `IWInventory` with replication factor 3; column families `Folders`, `UserFolders`, `FolderVersions` as counters, `ItemParents`, `UserActiveGestures`), `migration_notes.txt`, and `cassandra_server_config.txt` (operational setup). Class and integration diagrams are `.vsd` files in the same directory. The documents describe the data model and procedures, not why Cassandra was chosen over MySQL. That reason is not recorded. It is an inference, not documented, that the choice served the scale and availability of the InWorldz grid; the replication factor and distributed counters in the data model are consistent with that.

### Phase 2 (2018): disable, then replace

- 0c9bbbef (2018-10-12, Paul Whittemore) added a configuration option to disable Cassandra completely. Stated reason: it "saves a DB query on every inventory operation if MySQL inventory is used and not migrated to Cassandra. (Normal case outside IW.)" This is the clearest statement in git of who used Cassandra: only InWorldz.
- 2bc1aee3 (2018-10-18) replaced the Cassandra plug-in with `Halcyon.Data.Inventory.MySQL`, a MySQL-only checked inventory provider, deleting the Cassandra storage, migration selector and delayed-mutation manager (about 3,000 lines in `InventoryStorage.cs` alone). The config keys `inventory_cluster`, `legacy_inventory_only` and `migration_active` were dropped; `inventory_source` replaced `legacy_inventory_source`.
- 19a822f6 (2018-10-21) deleted the Aquiles and Cassandra client DLLs from `bin/`.
- a7054ede (2018-12-04, merged as PR #33, c47b44d5) removed leftover Cassandra configuration from the `.config` files.
- The ChatLog application plug-in also had a Cassandra backend. It was removed in de0b439d (2018-11-18); the rest of that plug-in was kept (a first attempt to remove the whole plug-in, 4c6336db, was reverted by edd19758).

At 3125cc15 the sample ini says the MySQL plug-in is "currently the only option".

## Consequences

- Inventory now lives in MySQL only. Data held only in Cassandra would have to be exported by other means; no tool for migrating from Cassandra back to MySQL was found in the repository.
- The MySQL provider is the Cassandra plug-in's former legacy-MySQL storage, renamed (`LegacyMysqlInventoryStorage.cs` became `MysqlInventoryStorage.cs`, 92% unchanged, in 2bc1aee3). The Cassandra design documents were moved unchanged to `Halcyon/Halcyon.Data.Inventory.MySQL/docs/` (no content changes). Why they were kept is not recorded.
- Code in `OpenSim/Data` still has the `IInventoryProviderSelector` abstraction that the migration design introduced.
- A grid that kept Cassandra inventory after 2018 would have to maintain its own fork.

## Evidence

- 65b5afe4: `InWorldz/InWorldz.Data.Inventory.Cassandra/**` (especially `CassandraInventoryPlugin.cs`, `CassandraMigrationProviderSelector.cs`, `docs/*.txt`), `bin/Halcyon.sample.ini` `[Inventory]`.
- 7bbc5621 (2015-10-08, "Legacy inventory resides as a submodule underneath the Cassandra inventory implementation").
- 0c9bbbef, 2bc1aee3, 19a822f6, a7054ede, c47b44d5, de0b439d, 4c6336db, edd19758.
- `bin/Halcyon.sample.ini` at 3125cc15.
