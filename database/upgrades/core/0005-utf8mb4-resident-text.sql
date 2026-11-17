-- Core upgrade 5: resident text is utf8mb4 (brief 42; 39 columns in 20 tables).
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
-- with no such table is not a core database: the ALTER is run and fails, so the upgrade stops and is not recorded.
--
-- group_concat_max_len is raised for this session only: its default (1024) would cut a long ALTER.

SET SESSION group_concat_max_len = 65536;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'botappearance' AND column_name IN ('OutfitName')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'botappearance') = 0,
    'ALTER TABLE `botappearance` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `botappearance` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'botattachments' AND column_name IN ('outfitName', 'name')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'botattachments') = 0,
    'ALTER TABLE `botattachments` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `botattachments` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'classifieds' AND column_name IN ('name', 'description', 'parcelname')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'classifieds') = 0,
    'ALTER TABLE `classifieds` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `classifieds` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'economy_transaction' AND column_name IN ('transactionDescription')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'economy_transaction') = 0,
    'ALTER TABLE `economy_transaction` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `economy_transaction` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'emailmessages' AND column_name IN ('subject', 'body')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'emailmessages') = 0,
    'ALTER TABLE `emailmessages` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `emailmessages` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'estate_settings' AND column_name IN ('EstateName')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'estate_settings') = 0,
    'ALTER TABLE `estate_settings` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `estate_settings` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'events' AND column_name IN ('name', 'description')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'events') = 0,
    'ALTER TABLE `events` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `events` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'inventoryfolders' AND column_name IN ('folderName')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'inventoryfolders') = 0,
    'ALTER TABLE `inventoryfolders` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `inventoryfolders` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'inventoryitems' AND column_name IN ('inventoryName', 'inventoryDescription')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'inventoryitems') = 0,
    'ALTER TABLE `inventoryitems` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `inventoryitems` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'mutelist' AND column_name IN ('MuteName')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'mutelist') = 0,
    'ALTER TABLE `mutelist` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `mutelist` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'objects' AND column_name IN ('name', 'description')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'objects') = 0,
    'ALTER TABLE `objects` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `objects` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'offlines' AND column_name IN ('fromAgentName', 'offlineMessage')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'offlines') = 0,
    'ALTER TABLE `offlines` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `offlines` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'osgroup' AND column_name IN ('Name', 'Charter')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'osgroup') = 0,
    'ALTER TABLE `osgroup` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `osgroup` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'osgroupnotice' AND column_name IN ('FromName', 'Subject', 'Message')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'osgroupnotice') = 0,
    'ALTER TABLE `osgroupnotice` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `osgroupnotice` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'osrole' AND column_name IN ('Name', 'Description', 'Title')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'osrole') = 0,
    'ALTER TABLE `osrole` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `osrole` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'parcelsales' AND column_name IN ('parcelname')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'parcelsales') = 0,
    'ALTER TABLE `parcelsales` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `parcelsales` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'telehubs' AND column_name IN ('Name')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'telehubs') = 0,
    'ALTER TABLE `telehubs` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `telehubs` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'usernotes' AND column_name IN ('notes')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'usernotes') = 0,
    'ALTER TABLE `usernotes` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `usernotes` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'userpicks' AND column_name IN ('name', 'description', 'originalname')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'userpicks') = 0,
    'ALTER TABLE `userpicks` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `userpicks` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_cols := (SELECT GROUP_CONCAT(CONCAT('MODIFY COLUMN `', column_name, '` ', column_type, ' CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci',
    IF(is_nullable = 'NO', ' NOT NULL', ' NULL'), IF(column_default IS NULL, '', CONCAT(' DEFAULT ', QUOTE(column_default)))) ORDER BY ordinal_position SEPARATOR ', ')
  FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'users' AND column_name IN ('profileAboutText', 'profileFirstText', 'skillsText', 'wantToText', 'languagesText')
    AND (character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'));
SET @halcyon_sql := IF(@halcyon_cols IS NULL, IF((SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'users') = 0,
    'ALTER TABLE `users` ENGINE=InnoDB', 'DO 0'), CONCAT('ALTER TABLE `users` ', @halcyon_cols));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;
