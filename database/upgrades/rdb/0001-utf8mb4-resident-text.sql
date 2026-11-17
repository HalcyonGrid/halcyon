-- Region database upgrade 1: resident text is utf8mb4 (brief 42; 10 columns in 4 tables).
--
-- A resident's text is kept whole: the columns that hold it change from MySQL's three-byte utf8 (utf8mb3) to utf8mb4, so an
-- emoji or any other character outside the Basic Multilingual Plane (four bytes) is stored instead of being cut at the first
-- one or replaced by a question mark. Collation utf8mb4_unicode_520_ci, which keeps today's rules (case and accent
-- insensitive, trailing spaces ignored) and, unlike utf8mb4_general_ci, tells two emoji apart (a key made of an outfit name
-- would otherwise hold only one) and, unlike MySQL 8's utf8mb4_0900_ai_ci, ignores trailing spaces and exists in MariaDB.
--
-- What it does to existing data: no value changes. The script reads and writes none; every value is byte for byte the same in both
-- character sets (an utf8mb3 value is valid utf8mb4), and each column keeps its type, length, nullability and default: the statement
-- for a column restates its own type from information_schema. Only text a resident can type is converted; names of accounts
-- and regions, UUIDs, hashes, URLs and keys keep their character set, and so does every table's default.
--
-- Cost: MySQL copies a table when a column's storage changes, which it does for a varchar of 64 to 85 characters (its length
-- prefix grows from one byte to two): inventoryitems, inventoryfolders and estate_settings here. Reads continue, writes wait until
-- the copy is done, and a second copy of the table needs disk space. Every other converted column changes its definition without
-- a copy. One ALTER per table converts all of that table's columns together. Run it with the grid stopped. A table whose columns
-- are already converted is not altered.
--
-- Safe to run more than once, and by hand with the mysql client: a column already utf8mb4 with this collation is left alone
-- and the table is then not altered. If two stored values become equal under the new collation (for example Strasse and
-- Strasse with a sharp s in one key), the ALTER stops with MySQL's "Duplicate entry" and leaves that table as it was; the
-- tables before it are converted, and a second run finishes the rest once the values are made different. A database
-- with no such table is not a region database: the ALTER is run and fails, so the upgrade stops and is not recorded.
--
-- group_concat_max_len is raised for this session only: its default (1024) would cut a long ALTER.

SET SESSION group_concat_max_len = 65536;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'land' AND column_name IN ('Name', 'Description')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'land') = 0,
    'ALTER TABLE `land` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `land` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'primitems' AND column_name IN ('name', 'description')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'primitems') = 0,
    'ALTER TABLE `primitems` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `primitems` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'prims' AND column_name IN ('Name', 'Text', 'Description', 'SitName', 'TouchName')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'prims') = 0,
    'ALTER TABLE `prims` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `prims` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'regionenvironment' AND column_name IN ('llsd_text')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'regionenvironment') = 0,
    'ALTER TABLE `regionenvironment` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `regionenvironment` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;
