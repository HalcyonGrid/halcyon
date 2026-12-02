-- Region upgrade 4: the region's terrain PBR materials (handoff brief 61, ADR 0043 point 1).
--
-- One new table, utf8mb4 with utf8mb4_unicode_520_ci from the start:
--
--   region_terrain_materials   one row per region that ever had a terrain material set or a material override (region_id, the primary key): the four material
--                              ids of the region's four terrain slots (material_1 to material_4; the null id means "none", and a row with any null id is read as
--                              no material set), the overrides of the four slots (a protobuf list of the same override record ADR 0042 stores for a face, the
--                              slot as its face, at most four, none empty; NULL means none) and the time of the last change (updated, in seconds).
--
-- No row means "textures, as before". The legacy terrain columns of regionsettings (terrain_texture_1 to terrain_texture_4 and the elevation ranges) are not
-- touched by this script and are never overwritten by a material id: they are what an older region binary and the website toolkit keep reading. No row is
-- written by this script. Safe to run twice (CREATE TABLE IF NOT EXISTS). A region whose database has not had this upgrade logs one error that says to run
-- hc-database --upgrade --type rdb, serves no ModifyRegion capability and announces neither terrain PBR key; everything else is as before.
--
-- The last statements belong to two changes that are not terrain materials. This script and every other region upgrade of 10.0 are unreleased, so their columns are added here in place and no
-- step of their own was made (AGENTS.md rule 16). Each adds nullable columns to prims, last in the table, looked up in information_schema first, so the script is safe to run twice and a database made
-- from the base dump already has them; no value is written by this script, and a region of an earlier build writes prims by a named column list and leaves them as they were:
--
--   LinksetData   (handoff brief 105 batch S2-1, ADR scripting/0003 point 10) the encoded store of a linkset (Halcyon's byte layout, version 1; at most 262,145 bytes), on the row of the linkset's
--                 root prim only (the row whose UUID equals its SceneGroupID) and NULL on every other row. NULL means an empty store. A region reads it from the root's row only and checks every
--                 byte; a value that fails a check is dropped whole, with one log line, and the object loads with an empty store.
--
--   RezzerKey     (handoff brief 105 batch S1-4) binary(16): the key of the object or avatar that rezzed the object (llDetectedRezzer, OBJECT_REZZER_KEY), the 16 bytes of the UUID, on the
--   StartString   root's row only. StartString is varbinary(1024): the UTF-8 bytes of the string the object was rezzed with (REZ_PARAM_STRING, llGetStartString), at most 1024, on the root's
--                 row only. NULL means none for each. Both are bytes, not text: no collation applies. A region reads each from the root's row only; a key that is not 16 bytes, or a string that
--                 is over the limit or not UTF-8, is dropped alone, with one log line that names no text.

CREATE TABLE IF NOT EXISTS `region_terrain_materials` (
  `region_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `material_1` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
  `material_2` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
  `material_3` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
  `material_4` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
  `overrides` blob NULL,
  `updated` int unsigned NOT NULL DEFAULT 0,
  PRIMARY KEY (`region_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'prims' AND column_name = 'LinksetData');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `prims` ADD COLUMN `LinksetData` mediumblob NULL, ALGORITHM=INSTANT', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'prims' AND column_name = 'RezzerKey');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `prims` ADD COLUMN `RezzerKey` binary(16) NULL, ALGORITHM=INSTANT', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'prims' AND column_name = 'StartString');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `prims` ADD COLUMN `StartString` varbinary(1024) NULL, ALGORITHM=INSTANT', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;
