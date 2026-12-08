-- Region upgrade 5: the time an item came to a prim (handoff brief 123 item B1b, ADR scripting/0005). The first script of a minor (10.1): it only adds.
--
-- One new column, the last of primitems, nullable, no default:
--
--   acquiredDate   bigint: the time the item came to the prim that holds it, in seconds since 1970 UTC (llGetInventoryAcquireTime). It is named and typed as its neighbour creationDate is
--                  (camelCase, bigint). NULL means no time was recorded (an item stored before 10.1, or last saved by a region of 10.0.x): it is never filled in, and a script that asks gets
--                  an empty string. It is a number, not text, so no collation applies.
--
-- A region of 10.0.x writes primitems by a named column list (INSERT ... ON DUPLICATE KEY UPDATE of the twenty columns the table had; it never replaces a row), so it leaves this column as it was
-- and an item it adds has none. The item's id is the primary key, so a row removed with its item takes its value with it and nothing is left over. Looked up in information_schema first, so the
-- script is safe to run twice and a database made from the base dump already has the column; no value is written by this script. A region of 10.0.x does not know the column.

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'primitems' AND column_name = 'acquiredDate');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `primitems` ADD COLUMN `acquiredDate` bigint NULL, ALGORITHM=INSTANT', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;
