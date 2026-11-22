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
