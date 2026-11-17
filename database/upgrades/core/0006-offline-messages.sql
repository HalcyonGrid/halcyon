-- Core upgrade 6: the offline message service's columns and its rate counter (handoff brief 37 stage 2, ADR offline-messages/0001).
--
-- The built-in offline message service and the website toolkit's offline page share the table `offlines`, so a grid can move
-- from one to the other and back. The service needs a row identity, an expiry and a lease, so the table gains five columns and
-- a primary key, and a new table counts what each sender has stored in the hour. Every existing column keeps its name, its
-- type and its position: the toolkit's page names the fifteen columns it uses in every statement, and its count, insert,
-- select and delete go on working unchanged (a canary, OfflineMessagesTests, runs the four statements verbatim).
--
--   id           bigint unsigned NOT NULL AUTO_INCREMENT, the primary key, added after the last existing column. The table had no
--                primary key. Rows the toolkit wrote get their ids in an unspecified order here, so "in the order stored" holds for
--                rows the service writes, not for rows it finds.
--   expiresAt    int unsigned NULL, the time the message expires (seconds since the epoch, by the database's own clock), with an
--                index. NULL on a row the toolkit wrote: the service then expires it at messageTimestamp plus its system time to live.
--   claimId      char(36) NULL and claimUntil int unsigned NULL, the lease a region holds on a row while it hands the message over.
--   attempts     tinyint unsigned NOT NULL DEFAULT 0, how many times a hand-over was reported failed.
--
-- fromAgentName widens from varchar(36) to varchar(64): an avatar's display name is longer than the 36 characters a legacy
-- name needed, and the service refuses nothing for length (it cuts at 64). The statement restates the character set and the
-- collation (utf8mb4 and utf8mb4_unicode_520_ci since core upgrade 5): a bare MODIFY would put the column back to the table's
-- three-byte utf8. The new text columns, and the new table, are utf8mb4 with that collation from the start.
--
-- What it does to existing data: nothing is read, rewritten or removed. MySQL rebuilds `offlines` once to add the key and the
-- columns, and writes to it wait while it does (reads continue): the table is small, a few thousand rows at most on a grid that
-- uses it, so the wait is seconds. Run it with the grid stopped. The new table starts empty.
--
-- Safe to run more than once, and by hand with the mysql client: each part is looked up in information_schema and only what is
-- missing is added, in one ALTER. A column the table already has with a wider fromAgentName is kept at its width. A database with no
-- offlines table is not a core database: the ALTER is run and fails, so the upgrade stops and is not recorded (as script 2 does).

SET @halcyon_alter := CONCAT_WS(', ',
  IF(EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'offlines' AND column_name = 'id'),
    NULL, 'ADD COLUMN `id` bigint unsigned NOT NULL AUTO_INCREMENT AFTER `offlineVal`, ADD PRIMARY KEY (`id`)'),
  IF(EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'offlines' AND column_name = 'expiresAt'),
    NULL, 'ADD COLUMN `expiresAt` int unsigned NULL DEFAULT NULL AFTER `id`'),
  IF(EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'offlines' AND column_name = 'claimId'),
    NULL, 'ADD COLUMN `claimId` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NULL DEFAULT NULL AFTER `expiresAt`'),
  IF(EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'offlines' AND column_name = 'claimUntil'),
    NULL, 'ADD COLUMN `claimUntil` int unsigned NULL DEFAULT NULL AFTER `claimId`'),
  IF(EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'offlines' AND column_name = 'attempts'),
    NULL, 'ADD COLUMN `attempts` tinyint unsigned NOT NULL DEFAULT 0 AFTER `claimUntil`'),
  IF(EXISTS (SELECT 1 FROM information_schema.statistics WHERE table_schema = DATABASE() AND table_name = 'offlines' AND index_name = 'IDX_expiresAt'),
    NULL, 'ADD KEY `IDX_expiresAt` (`expiresAt`)'),
  (SELECT CONCAT('MODIFY COLUMN `fromAgentName` varchar(', GREATEST(IFNULL(character_maximum_length, 0), 64), ') CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL')
    FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'offlines' AND column_name = 'fromAgentName'
      AND (character_maximum_length < 64 OR character_set_name <> 'utf8mb4' OR collation_name <> 'utf8mb4_unicode_520_ci'))
);

SET @halcyon_sql := IF(@halcyon_alter = '', 'DO 0', CONCAT('ALTER TABLE `offlines` ', @halcyon_alter));
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

-- The per-sender rate counter: one row per sender per hour (hourBucket is UNIX_TIMESTAMP() DIV 3600), upserted by the service
-- and purged after two hours. A count of rows in `offlines` would forget a sender who sends, is delivered, and sends again.

CREATE TABLE IF NOT EXISTS `offlinesenderrate` (
  `fromAgentId` char(36) NOT NULL,
  `hourBucket` int unsigned NOT NULL,
  `attempts` int unsigned NOT NULL DEFAULT 0,
  PRIMARY KEY (`fromAgentId`, `hourBucket`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
