-- Core upgrade 3: where a saved bot outfit's attachment comes from, and its name (brief 23 item 6; HalcyonGrid/phlox#9).
--
-- Adds two columns to `botattachments`, both with a default, so every existing row keeps its meaning:
--
--   source  0 = the object is an item of the owner's inventory (what every row so far is), 1 = the object is rezzed from
--           the stored asset, because it was added from a prim's inventory (botOutfitAdd), where there is no inventory
--           item to look up
--   name    the item's name, which botOutfitRemove matches; '' for a row saved without one
--
-- A database made from the current base dump already has both columns, and this script then does nothing. It is safe to
-- run more than once, and by hand with the mysql client. MySQL has no ADD COLUMN IF NOT EXISTS, so each column is looked
-- up in information_schema first (the empty default is written with CHAR(39) so that no quote has to be escaped). Nothing is
-- read, rewritten or removed.

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'botattachments' AND column_name = 'source');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `botattachments` ADD COLUMN `source` tinyint(4) NOT NULL DEFAULT 0', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'botattachments' AND column_name = 'name');
SET @halcyon_sql := IF(@halcyon_exists = 0, CONCAT('ALTER TABLE `botattachments` ADD COLUMN `name` varchar(255) NOT NULL DEFAULT ', CHAR(39), CHAR(39)), 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;
