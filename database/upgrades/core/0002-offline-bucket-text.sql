-- Core upgrade 2: offlines.binaryBucket becomes text (brief 33; HalcyonGrid/halcyon issues #77, #107, #108).
--
-- The column was varchar(45) in the first release's dump (varchar(80) in the website toolkit's own schema). An offline
-- message's bucket is stored as base64 text, and the bucket of every group notice is 40 bytes or more, which is 56
-- characters or more: the insert failed ("Data too long for column 'binaryBucket'") on a server in strict mode and
-- silently kept the first 45 characters on one that is not. text holds any bucket an instant message can carry.
--
-- A widening only: no row is read, rewritten or removed, and no other column or table changes. The column is altered
-- only when it is not already text, mediumtext or longtext (a grid that widened it by hand to varchar(128) is converted,
-- with its rows). A database made from the current base dump already has text, and this script then does nothing. It is
-- safe to run more than once, and by hand with the mysql client. MySQL has no ALTER ... IF, so the column is looked
-- up in information_schema first. A database with no offlines table or no such column is not a core database: the
-- ALTER is run and fails (as script 1 does on a missing users table), so the upgrade stops and is not recorded.

SET @halcyon_type := (SELECT DATA_TYPE FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'offlines' AND column_name = 'binaryBucket');
SET @halcyon_sql := IF(@halcyon_type IN ('text', 'mediumtext', 'longtext'), 'DO 0', 'ALTER TABLE `offlines` MODIFY COLUMN `binaryBucket` text NOT NULL');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;
