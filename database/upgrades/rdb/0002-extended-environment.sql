-- Region upgrade 2: extended environments (EEP) for regions and parcels (handoff brief 16 item 2).
--
-- Two new tables, utf8mb4 with utf8mb4_unicode_520_ci from the start. They hold what a viewer sets through the ExtEnvironment capability:
--
--   region_environment   one row per region (region_id, the primary key): the region's day cycle (the settings LLSD of a sky, water and day cycle track set, as
--                        LLSD notation: at most 512 KiB, validated before it is stored), the day length and offset in seconds, the three altitudes where the
--                        sky tracks change, the flags the viewer sent, whether parcels may override the region's environment (allow_parcel_override) and where the
--                        row came from (source: 1 a viewer set it, 2 converted from the region's legacy Windlight row in regionenvironment, once). day_cycle NULL
--                        means "the shipped default day cycle"; env_version rises with every change and never falls.
--   parcel_environment   one row per parcel that has ever had an environment (parcel_id is the land UUID, the same as land.UUID): the same columns without the
--                        altitudes and the override flag. day_cycle NULL means "no environment of its own": the region's applies. A row is deleted with its parcel.
--
-- day_name and day_cycle are text a resident wrote (the name of a day cycle, and the names of its frames), so they are utf8mb4. Nothing existing is changed: the
-- legacy regionenvironment table is read by the conversion and left as it is (the legacy EnvironmentSettings capability still answers from it until brief 19
-- retires it). No row is written by this script. Safe to run twice (CREATE TABLE IF NOT EXISTS). A region whose database has not had this upgrade logs
-- an error that says to run hc-database --upgrade --type rdb and answers the capability with an error.

CREATE TABLE IF NOT EXISTS `region_environment` (
  `region_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `env_version` int NOT NULL DEFAULT 1,
  `day_cycle` mediumtext CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NULL,
  `day_asset_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
  `day_name` varchar(63) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '',
  `day_length` int NOT NULL DEFAULT 14400,
  `day_offset` int NOT NULL DEFAULT 57600,
  `track_alt1` double NOT NULL DEFAULT 1000,
  `track_alt2` double NOT NULL DEFAULT 2000,
  `track_alt3` double NOT NULL DEFAULT 3000,
  `flags` int unsigned NOT NULL DEFAULT 0,
  `allow_parcel_override` tinyint(1) NOT NULL DEFAULT 1,
  `source` tinyint unsigned NOT NULL DEFAULT 1,
  `updated` int unsigned NOT NULL DEFAULT 0,
  PRIMARY KEY (`region_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;

CREATE TABLE IF NOT EXISTS `parcel_environment` (
  `parcel_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `region_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `env_version` int NOT NULL DEFAULT 1,
  `day_cycle` mediumtext CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NULL,
  `day_asset_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
  `day_name` varchar(63) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '',
  `day_length` int NOT NULL DEFAULT 14400,
  `day_offset` int NOT NULL DEFAULT 57600,
  `flags` int unsigned NOT NULL DEFAULT 0,
  `updated` int unsigned NOT NULL DEFAULT 0,
  PRIMARY KEY (`parcel_id`),
  KEY `parcel_environment_region` (`region_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
