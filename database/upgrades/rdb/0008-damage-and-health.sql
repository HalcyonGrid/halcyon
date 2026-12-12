-- Region upgrade 8: the damage a prim does, its type, the health it has, and the region's combat settings (handoff brief 123 item B6, ADR scripting/0010 points 2, 4 and 13, ADR 0047).
--
-- Three new columns, the last of prims, each nullable with no default:
--
--   Damage      double: what a hit by the prim takes off, -100 to 100 (llSetDamage, PRIM_DAMAGE, REZ_DAMAGE). Negative heals.
--   DamageType  int: the type of that damage (DAMAGE_TYPE_*, or any integer a script sets: the type is a label).
--   Health      double: the prim's own health (PRIM_HEALTH), any finite number.
--
-- NULL means 0 for each: a prim that does no damage, has no type and has no health of its own. That is every prim stored before 10.1, every prim a region of 10.0.x writes, and every prim a region of this
-- release writes while the value is 0 (the region writes NULL for 0, so an object without any of them is stored as it was). Each prim has its own values, on its own row. All three are numbers, so no
-- collation applies and the text-column audit has no entry.
--
-- A region of 10.0.x writes prims by naming its columns (INSERT ... ON DUPLICATE KEY UPDATE), so the three columns of a row that already exists are left as they were by its save (an update that
-- does not name them) and it reads the table by name, ignoring them; but a prim it saves anew, and a prim that crosses to it and out again, is written without them: a mixed window loses the values of
-- those prims. (Which of the two happens depends on the path: an existing row is kept, a crossing or a new save loses them.) Each statement looks the column up in information_schema first, so the script is safe to run twice and a database made from the base dump already has the columns;
-- no value is written by this script.
--
-- And one new table, utf8mb4 with utf8mb4_unicode_520_ci from the start (the last statement, after the three columns):
--
--   regioncombat   one row per region whose combat settings were ever changed, keyed by the region's id (region_id, the primary key). Its columns are the region's "entirely damage-enabled" switch (entire_region_damage,
--                  what the estate window's "Allow Damage" checkbox sets; 1 on, 0 off), Second Life's eight settings (allow_damage_adjust, restrict_combat_log, restore_health, invulnerability_time, damage_throttle,
--                  health_regen_rate, death_action, damage_limit) and Halcyon's four (hal_damage_adjust_floor, hal_damage_adjust_ceiling, hal_heal_throttle: each NULL when unset, and hal_impact_damage: the region's own damage
--                  from a prim that hits an avatar, 1 on, 0 off), and the time of the last change (updated, in seconds). The defaults are Second Life's, and the switch is off.
--
-- A region with no row has every default and the switch off, which is how every region of 10.0.x behaves in this respect: no row is written by this script, and a region writes its row when a setting changes.
-- A region of 10.0.x does not know the table and leaves every row as it was. The old region setting (regionsettings.allow_damage) is not touched by this table: damage is on in a region only where it is on
-- there and the switch or a parcel's flag turns it on. Safe to run twice (CREATE TABLE IF NOT EXISTS). A region of this release on a database without it does not start (the schema gate; run hc-database --upgrade --type rdb).

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'prims' AND column_name = 'Damage');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `prims` ADD COLUMN `Damage` double NULL, ALGORITHM=INSTANT', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'prims' AND column_name = 'DamageType');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `prims` ADD COLUMN `DamageType` int NULL, ALGORITHM=INSTANT', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'prims' AND column_name = 'Health');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `prims` ADD COLUMN `Health` double NULL, ALGORITHM=INSTANT', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

CREATE TABLE IF NOT EXISTS `regioncombat` (
  `region_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `entire_region_damage` tinyint(1) NOT NULL DEFAULT 0,
  `allow_damage_adjust` tinyint(1) NOT NULL DEFAULT 1,
  `restrict_combat_log` tinyint(1) NOT NULL DEFAULT 0,
  `restore_health` tinyint(1) NOT NULL DEFAULT 1,
  `invulnerability_time` double NOT NULL DEFAULT 0,
  `damage_throttle` double NOT NULL DEFAULT 0,
  `health_regen_rate` double NOT NULL DEFAULT 0.1666666666666667,
  `death_action` int NOT NULL DEFAULT 0,
  `damage_limit` double NOT NULL DEFAULT 0,
  `hal_damage_adjust_floor` double DEFAULT NULL,
  `hal_damage_adjust_ceiling` double DEFAULT NULL,
  `hal_heal_throttle` double DEFAULT NULL,
  `hal_impact_damage` tinyint(1) NOT NULL DEFAULT 1,
  `updated` int unsigned NOT NULL DEFAULT 0,
  PRIMARY KEY (`region_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
