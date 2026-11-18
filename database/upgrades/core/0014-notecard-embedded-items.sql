-- Core upgrade 14: the record of the items embedded in notecards (handoff brief 48, ADR inventory/0004 decision 2).
--
-- Two new tables, utf8mb4 with utf8mb4_unicode_520_ci from the start. A notecard is text a viewer wrote, and the permissions and creator in its embedded block are the
-- viewer's own, so the region does not copy an item out of the bytes: when a notecard is saved it checks each embedded item against the inventory of the one who saved it and
-- writes what it stands behind here, keyed by the notecard's asset ID; a copy reads this record and never the bytes.
--
--   notecard_checked    one row per notecard asset that was checked when it was saved, even if nothing in it was accepted. Its absence means a notecard saved before this
--                       upgrade (the region then checks the first copy of one of its items once, against the notecard item's creator, and writes a source = 2 row).
--                       notecard_asset (primary key), saver_id, checked_at (seconds, the database's UNIX_TIMESTAMP()), embedded_count and accepted_count (what the save saw).
--   notecard_embedded   one row per accepted item: notecard_asset and item_id (the primary key), then the item as the saver's inventory held it: asset_id, asset_type, inv_type,
--                       flags, name, description, creator_id, saver_id and the three masks (base_mask, current_mask, next_mask: all with modify, copy and transfer for an accepted
--                       item). source is 1 (accepted when the notecard was saved) or 2 (bridged from a notecard saved before this upgrade), created is seconds.
--
-- The rows are written once and never updated: a notecard asset is immutable and its ID is new for every save, so a row is true for as long as the asset exists. Nothing is
-- ever deleted (assets are not either). name and description are the item's text and are utf8mb4 so that an emoji is stored whole; nothing else here is text a resident chose.
-- The tables belong in the inventory database ([Inventory] inventory_connection_string; the core database unless it was set otherwise): the region reads the items it checks
-- against there. The website toolkit does not know them. No row is written and nothing existing is changed. Safe to run twice (CREATE TABLE IF NOT EXISTS).

CREATE TABLE IF NOT EXISTS `notecard_checked` (
  `notecard_asset` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `saver_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `checked_at` int unsigned NOT NULL DEFAULT 0,
  `embedded_count` smallint unsigned NOT NULL DEFAULT 0,
  `accepted_count` smallint unsigned NOT NULL DEFAULT 0,
  PRIMARY KEY (`notecard_asset`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;

CREATE TABLE IF NOT EXISTS `notecard_embedded` (
  `notecard_asset` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `item_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `asset_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `asset_type` int NOT NULL,
  `inv_type` int NOT NULL,
  `flags` int unsigned NOT NULL DEFAULT 0,
  `name` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `description` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `creator_id` varchar(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `saver_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `base_mask` int unsigned NOT NULL,
  `current_mask` int unsigned NOT NULL,
  `next_mask` int unsigned NOT NULL,
  `source` tinyint unsigned NOT NULL,
  `created` int unsigned NOT NULL DEFAULT 0,
  PRIMARY KEY (`notecard_asset`, `item_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
