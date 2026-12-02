-- Region database upgrade 1: resident text is utf8mb4 (brief 42; 10 columns in 4 tables).
--
-- A resident's text is kept whole: the columns that hold it change from MySQL's three-byte utf8 (utf8mb3) to utf8mb4, so an
-- emoji or any other character outside the Basic Multilingual Plane (four bytes) is stored instead of being cut at the first
-- one or replaced by a question mark. Collation utf8mb4_unicode_520_ci, which keeps today's rules (case and accent
-- insensitive, trailing spaces ignored) and, unlike utf8mb4_general_ci, tells two emoji apart (a key made of an outfit name
-- would otherwise hold only one) and, unlike MySQL 8's utf8mb4_0900_ai_ci, ignores trailing spaces. It also treats some more
-- characters as one (kana of either type, full-width forms, o with a stroke and o, l with a stroke and l, the sharp s and ss, and
-- others: docs/database.md, Character sets).
--
-- MySQL 8.4 is the database this is tested on. MariaDB is not supported: its information_schema returns a column's default as SQL
-- text ('None' with its quotes, the string NULL for no default), which the statements below would restate wrong. The first
-- statements stop the script, with an error that names the reason, on a server that says it is MariaDB, and on a session whose
-- sql_mode has NO_BACKSLASH_ESCAPES (QUOTE() would double a backslash in a default). A by-hand run on MariaDB is unsupported, and a
-- client that carries on after an error (mysql --force, a tool set to ignore errors) is not a way around the guard: run this with
-- hc-database --upgrade, which stops at the first error.
--
-- What it does to existing data: no value changes. The script reads and writes none; and each column keeps its type, length,
-- nullability, default and comment: the statement for a column restates its own from information_schema. A utf8mb3 value is valid
-- utf8mb4 and keeps its bytes. A column that is latin1 (a database that descends from the website toolkit's own schema has most of
-- these tables latin1) is re-encoded: the same characters, other bytes (0xE9 becomes 0xC3 0xA9), and a table is copied to do it. Only text
-- a resident can type is converted; names of accounts and regions, UUIDs, hashes, URLs and keys keep their character set, and so
-- does every table's default.
--
-- Cost: MySQL copies a table when a column's storage changes: for a latin1 column, for a varchar of 64 to 85 characters (its length
-- prefix grows from one byte to two) and for a column in an index. Here that is inventoryitems.inventoryName, inventoryfolders.folderName,
-- estate_settings.EstateName, botappearance.OutfitName, botattachments.outfitName and osgroup.Name in a database made by Halcyon, and
-- every converted table of a database that has latin1 ones (prims and primitems among them). Reads continue, writes wait until the copy
-- is done, and a second copy of the table needs disk space. Every other converted column changes its definition without a copy. One ALTER
-- per table converts all of that table's columns together. Run it with the grid stopped and a backup taken. A table whose columns
-- are already converted is not altered.
--
-- Safe to run more than once, and by hand with the mysql client: a column already utf8mb4 with this collation is left alone
-- and the table is then not altered. If two stored values become equal under the new collation (for example Strasse and
-- Strasse with a sharp s in one key), the ALTER stops with MySQL's "Duplicate entry" and leaves that table as it was; the
-- tables before it are converted, and a second run finishes the rest once the values are made different (hc-database prints the
-- queries that find them). A table or a listed column that is missing makes the ALTER fail, naming it (a database with no such table
-- is not a region database), so the upgrade stops and is not recorded.
--
-- group_concat_max_len is raised for this session only: its default (1024) would cut a long ALTER.

SET SESSION group_concat_max_len = 65536;

SET @halcyon_guard := IF(@@version LIKE '%MariaDB%' OR @@version_comment LIKE '%MariaDB%', 'SELECT 1 FROM `halcyon_upgrade_supports_only_MySQL_not_MariaDB`',
    IF(@@sql_mode LIKE '%NO_BACKSLASH_ESCAPES%', 'SELECT 1 FROM `halcyon_upgrade_needs_backslash_escapes_not_NO_BACKSLASH_ESCAPES`', 'DO 0'));
PREPARE halcyon_stmt FROM @halcyon_guard;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_missing := (SELECT GROUP_CONCAT(w.c) FROM (SELECT 'Name' AS c UNION ALL SELECT 'Description') AS w
  WHERE w.c NOT IN (SELECT column_name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'land'));
SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default))),
    IF(column_comment = '', '', CONCAT(' COMMENT ', QUOTE(column_comment)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'land' AND column_name IN ('Name', 'Description')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_missing IS NOT NULL, CONCAT('ALTER TABLE `land` MODIFY COLUMN `', SUBSTRING_INDEX(@halcyon_missing, ',', 1), '` text'),
    IF(@halcyon_cols IS NULL, 'DO 0', CONCAT('ALTER TABLE `land` ', @halcyon_cols)));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_missing := (SELECT GROUP_CONCAT(w.c) FROM (SELECT 'name' AS c UNION ALL SELECT 'description') AS w
  WHERE w.c NOT IN (SELECT column_name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'primitems'));
SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default))),
    IF(column_comment = '', '', CONCAT(' COMMENT ', QUOTE(column_comment)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'primitems' AND column_name IN ('name', 'description')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_missing IS NOT NULL, CONCAT('ALTER TABLE `primitems` MODIFY COLUMN `', SUBSTRING_INDEX(@halcyon_missing, ',', 1), '` text'),
    IF(@halcyon_cols IS NULL, 'DO 0', CONCAT('ALTER TABLE `primitems` ', @halcyon_cols)));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_missing := (SELECT GROUP_CONCAT(w.c) FROM (SELECT 'Name' AS c UNION ALL SELECT 'Text' UNION ALL SELECT 'Description' UNION ALL SELECT 'SitName' UNION ALL SELECT 'TouchName') AS w
  WHERE w.c NOT IN (SELECT column_name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'prims'));
SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default))),
    IF(column_comment = '', '', CONCAT(' COMMENT ', QUOTE(column_comment)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'prims' AND column_name IN ('Name', 'Text', 'Description', 'SitName', 'TouchName')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_missing IS NOT NULL, CONCAT('ALTER TABLE `prims` MODIFY COLUMN `', SUBSTRING_INDEX(@halcyon_missing, ',', 1), '` text'),
    IF(@halcyon_cols IS NULL, 'DO 0', CONCAT('ALTER TABLE `prims` ', @halcyon_cols)));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_missing := (SELECT GROUP_CONCAT(w.c) FROM (SELECT 'llsd_text' AS c) AS w
  WHERE w.c NOT IN (SELECT column_name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'regionenvironment'));
SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default))),
    IF(column_comment = '', '', CONCAT(' COMMENT ', QUOTE(column_comment)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'regionenvironment' AND column_name IN ('llsd_text')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_missing IS NOT NULL, CONCAT('ALTER TABLE `regionenvironment` MODIFY COLUMN `', SUBSTRING_INDEX(@halcyon_missing, ',', 1), '` text'),
    IF(@halcyon_cols IS NULL, 'DO 0', CONCAT('ALTER TABLE `regionenvironment` ', @halcyon_cols)));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;
