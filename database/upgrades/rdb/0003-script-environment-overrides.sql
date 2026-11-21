-- Region upgrade 3: what scripts set with llSetEnvironment (handoff brief 16, the owner's general approval of 2026-11-20 for Second Life LSL functions).
--
-- Adds one column to each of the two extended-environment tables of region upgrade 2:
--
--   script_overrides   the keys scripts set on the sky and the water, layered on the day cycle when it is shown (LLSD notation, a few kilobytes at the
--                      most: it holds keys and numbers, never a document; it is checked again when it is read). NULL means none. A change a person makes
--                      to the environment (a viewer, a legacy viewer, a reset) removes it. The day cycle in day_cycle is never rewritten by a script.
--
-- utf8mb4 with utf8mb4_unicode_520_ci, written out, like the table. Every existing row keeps its meaning (NULL: nothing has been set by a script), and no row is
-- read, rewritten or removed.
--
-- A database made from the current base dump already has both columns, and this script then does nothing. It is safe to run more than once, and by hand with the
-- mysql client. MySQL has no ADD COLUMN IF NOT EXISTS, so each column is looked up in information_schema first.

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'region_environment' AND column_name = 'script_overrides');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `region_environment` ADD COLUMN `script_overrides` mediumtext CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NULL', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'parcel_environment' AND column_name = 'script_overrides');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `parcel_environment` ADD COLUMN `script_overrides` mediumtext CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NULL', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;
