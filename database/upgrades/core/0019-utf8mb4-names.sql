-- Core upgrade 19: the names a person reads become utf8mb4 (handoff brief 62, part A; docs/unicode.md).
--
-- Account names and region names were three-byte utf8 (utf8mb3, utf8mb3_general_ci) on purpose when resident text moved (core upgrade 5, ADR 0035): the login lookup and the unique
-- key on the name columns depended on their collation. The owner has decided that Halcyon takes any Unicode text wherever a person communicates, account names included, and that the
-- server, not today's viewers, sets what a name may be. So the columns that hold a name a person chooses or reads change to utf8mb4 with utf8mb4_unicode_520_ci, written out:
--
--   users.username, users.lastname      the account's first and last name (the unique key `usernames` stays: at four bytes the two varchar(32) columns are 256 bytes)
--   regions.regionName                  the grid server's copy of a region's name (index `regionName`: 128 bytes)
--   classifieds.simname, events.simname, userpicks.simname      the region name a classified, an event and a pick were made at (no index)
--
-- Their collation changes from utf8mb3_general_ci to utf8mb4_unicode_520_ci, which is what the rest of a resident's text has used since core upgrade 5. For the ASCII letters and digits
-- the old rule allowed, the two compare alike (case blind, trailing spaces ignored). For other text the new one folds more: an accent is ignored ("Jose" and "Jose with an acute accent" are the
-- same name, as they were), and so are the sharp s ("Strasse"), the o with a stroke, kana of either type and full-width forms, which the old collation told apart. Two accounts that differ only
-- in a way the new collation ignores cannot both have the same last name: that is stricter than the confusable-name check of a later brief, and acceptable.
--
-- What it does to existing data: no value changes. A utf8mb3 value is valid utf8mb4 and keeps its bytes; the script reads and writes none. Each column keeps its type, length, nullability, default
-- and comment (restated from information_schema, as core upgrade 5 does). A column that is latin1 (a database that descends from the website toolkit's own schema) is re-encoded: the same
-- characters, other bytes. The website toolkit reads and writes these columns with ASCII names and goes on working: the schema contract lists a column's type (varchar(32)), which does not change.
--
-- Cost: MySQL copies a table when a column in an index changes its storage: `users` and `regions` are copied (reads continue, writes wait), and the other three tables change a column of
-- no index. Run it with the grid stopped and a backup taken, as for core upgrade 5. If two stored names become equal under the new collation (a database that was latin1 with names that differ
-- only by what unicode_520_ci ignores) the ALTER stops with MySQL's "Duplicate entry" and leaves that table as it was; a second run finishes the rest once the names differ.
--
-- Safe to run more than once, and by hand with the mysql client: a column already utf8mb4 with this collation is left alone. MySQL 8.4 only (the MariaDB guard of core upgrade 5: its
-- information_schema returns defaults as SQL text, which these statements would restate wrong); run with hc-database --upgrade, which stops at the first error. A missing table or column
-- makes the ALTER fail, naming it (a database with no such table is not a core database), so the upgrade stops and is not recorded.

SET SESSION group_concat_max_len = 65536;

SET @halcyon_guard := IF(@@version LIKE '%MariaDB%' OR @@version_comment LIKE '%MariaDB%', 'SELECT 1 FROM `halcyon_upgrade_supports_only_MySQL_not_MariaDB`',
    IF(@@sql_mode LIKE '%NO_BACKSLASH_ESCAPES%', 'SELECT 1 FROM `halcyon_upgrade_needs_backslash_escapes_not_NO_BACKSLASH_ESCAPES`', 'DO 0'));
PREPARE halcyon_stmt FROM @halcyon_guard;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_missing := (SELECT GROUP_CONCAT(w.c) FROM (SELECT 'simname' AS c) AS w
  WHERE w.c NOT IN (SELECT column_name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'classifieds'));
SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default))),
    IF(column_comment = '', '', CONCAT(' COMMENT ', QUOTE(column_comment)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'classifieds' AND column_name IN ('simname')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_missing IS NOT NULL, CONCAT('ALTER TABLE `classifieds` MODIFY COLUMN `', SUBSTRING_INDEX(@halcyon_missing, ',', 1), '` text'),
    IF(@halcyon_cols IS NULL, 'DO 0', CONCAT('ALTER TABLE `classifieds` ', @halcyon_cols)));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_missing := (SELECT GROUP_CONCAT(w.c) FROM (SELECT 'simname' AS c) AS w
  WHERE w.c NOT IN (SELECT column_name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'events'));
SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default))),
    IF(column_comment = '', '', CONCAT(' COMMENT ', QUOTE(column_comment)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'events' AND column_name IN ('simname')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_missing IS NOT NULL, CONCAT('ALTER TABLE `events` MODIFY COLUMN `', SUBSTRING_INDEX(@halcyon_missing, ',', 1), '` text'),
    IF(@halcyon_cols IS NULL, 'DO 0', CONCAT('ALTER TABLE `events` ', @halcyon_cols)));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_missing := (SELECT GROUP_CONCAT(w.c) FROM (SELECT 'regionName' AS c) AS w
  WHERE w.c NOT IN (SELECT column_name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'regions'));
SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default))),
    IF(column_comment = '', '', CONCAT(' COMMENT ', QUOTE(column_comment)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'regions' AND column_name IN ('regionName')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_missing IS NOT NULL, CONCAT('ALTER TABLE `regions` MODIFY COLUMN `', SUBSTRING_INDEX(@halcyon_missing, ',', 1), '` text'),
    IF(@halcyon_cols IS NULL, 'DO 0', CONCAT('ALTER TABLE `regions` ', @halcyon_cols)));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_missing := (SELECT GROUP_CONCAT(w.c) FROM (SELECT 'simname' AS c) AS w
  WHERE w.c NOT IN (SELECT column_name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'userpicks'));
SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default))),
    IF(column_comment = '', '', CONCAT(' COMMENT ', QUOTE(column_comment)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'userpicks' AND column_name IN ('simname')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_missing IS NOT NULL, CONCAT('ALTER TABLE `userpicks` MODIFY COLUMN `', SUBSTRING_INDEX(@halcyon_missing, ',', 1), '` text'),
    IF(@halcyon_cols IS NULL, 'DO 0', CONCAT('ALTER TABLE `userpicks` ', @halcyon_cols)));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_missing := (SELECT GROUP_CONCAT(w.c) FROM (SELECT 'username' AS c UNION ALL SELECT 'lastname') AS w
  WHERE w.c NOT IN (SELECT column_name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'users'));
SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default))),
    IF(column_comment = '', '', CONCAT(' COMMENT ', QUOTE(column_comment)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'users' AND column_name IN ('username', 'lastname')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_missing IS NOT NULL, CONCAT('ALTER TABLE `users` MODIFY COLUMN `', SUBSTRING_INDEX(@halcyon_missing, ',', 1), '` text'),
    IF(@halcyon_cols IS NULL, 'DO 0', CONCAT('ALTER TABLE `users` ', @halcyon_cols)));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;
