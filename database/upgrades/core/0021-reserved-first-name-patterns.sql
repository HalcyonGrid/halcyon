-- Core upgrade 21, part 1: reserved name patterns for a name that begins with a staff word (handoff brief 62, part B review; docs/unicode.md "The reserved name patterns"). Part 2, below, is the economy tables.
--
-- Reserved patterns are matched against the canonical user name of an account, `first.last` (or `first` alone for a single-name account). Core upgrade 20 seeded the whole-name words
-- (`admin`, `staff`, ...), which stop the single-name account "Admin" but not "Admin Smith", whose canonical name is `admin.smith`: the first-name impersonation of staff. This upgrade seeds the
-- same words followed by `.*`, which stop a first name that is the word, with any last name. The whole-name words stay (a single-name account has no dot). The patterns are plain text with `*`
-- for any run of characters; nothing here is a regular expression. Region, group and estate names are matched against the same list, so a region or group whose name
-- begins "Admin." is stopped as well.
--
-- Data only: no table or column is created or changed and no existing row is read or changed. INSERT IGNORE against the unique key `pattern`, so the script is safe to run twice, and the
-- list limit (200 rows) is far away. An operator who has removed one of these rows gets it back only if this script is run a second time by hand: the upgrade tool runs a script once.
--
-- Not reserved by this upgrade, on purpose: `*linden*` (core upgrade 20) refuses the real surname Linden and Lindenberg, and the grid's own name (`[GridInfo] gridname`) is reserved as `*<name>*`
-- from the configuration, so a short grid name refuses every name that contains it. Both are on purpose and documented in docs/unicode.md; an operator who does not want `*linden*` removes it
-- with `halcyon-admin names reserved-remove`.

INSERT IGNORE INTO `reserved_name_patterns` (`pattern`, `created`) VALUES
  ('admin.*', UNIX_TIMESTAMP()),
  ('administrator.*', UNIX_TIMESTAMP()),
  ('staff.*', UNIX_TIMESTAMP()),
  ('operator.*', UNIX_TIMESTAMP()),
  ('moderator.*', UNIX_TIMESTAMP()),
  ('system.*', UNIX_TIMESTAMP()),
  ('support.*', UNIX_TIMESTAMP());

-- Part 2 of core upgrade 21: the economy tables (handoff brief 117 stage 4, owner decision of 2026-11-30: money is more important than the website toolkit's canary). It is in this script and not in
-- a 22nd because nothing here was released (AGENTS.md rule 16: a version number rises only for released code); a database that already applied 21 is reset, a database from a release gets all of it.
--
-- This part REBUILDS economy_transaction (the first statement) and runs with the grid stopped. Three things change, in this order, and every one is safe to run again:
--
--   1. economy_transaction.id and timeOccurred become BIGINT. The id was a 32-bit counter and the time a 32-bit Unix time that ends in January 2038. MySQL cannot widen a column in place: it copies the
--      whole table, and writes to it wait until it is done (reads do not), so it takes as long as the table is large. While it runs, SHOW FULL PROCESSLIST on the server shows the ALTER
--      TABLE statement (hc-database waits for it), and the data directory holds a temporary table (a file named #sql-...ibd in the schema's folder) that grows towards the size of the table: compare
--      it with data_length + index_length of economy_transaction in information_schema.tables. Do not stop the statement: it is rolled back, which takes as long again. The existing ids and
--      times are kept as they are; the AUTO_INCREMENT counter continues from where it was.
--   2. The trigger that keeps economy_totals becomes an upsert. The old trigger counted the account's totals rows and then inserted the SUM of its transactions or added to the row, so two first
--      credits to an account with no row could both see none and one of them was lost from the cached total. The new one is a single statement: INSERT the credit, ON DUPLICATE KEY UPDATE add it.
--      A credit from any writer (a toolkit's single INSERT included) then makes the row or adds to it, correctly, and two at once both count.
--   3. Every account that has transactions and no totals row gets one, made from the sum of its credits (INSERT IGNORE: a row that exists is never touched, right or wrong). The tool then reports,
--      and never changes, every account whose cached total differs from the sum of its transactions (hc-database prints it after this script is applied). A new code path may treat a missing
--      row as a balance of zero because of this step.
--
-- The trigger is dropped and made again with the grid stopped: a credit written between the two statements would not be added to its total. A running grid is not supported for this script.

SET @halcyon_narrow := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'economy_transaction' AND column_name IN ('id', 'timeOccurred') AND data_type <> 'bigint');
SET @halcyon_sql := IF(@halcyon_narrow = 0, 'DO 0', 'ALTER TABLE `economy_transaction` MODIFY COLUMN `id` bigint NOT NULL AUTO_INCREMENT, MODIFY COLUMN `timeOccurred` bigint NOT NULL');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

DROP TRIGGER IF EXISTS `upd_total_on_new_trans`;

CREATE TRIGGER `upd_total_on_new_trans` AFTER INSERT ON `economy_transaction` FOR EACH ROW
  INSERT INTO `economy_totals` (`user_id`, `total`) VALUES (NEW.`destAvatarID`, NEW.`transactionAmount`)
    ON DUPLICATE KEY UPDATE `total` = `total` + NEW.`transactionAmount`;

INSERT IGNORE INTO `economy_totals` (`user_id`, `total`)
  SELECT `destAvatarID`, SUM(`transactionAmount`) FROM `economy_transaction` GROUP BY `destAvatarID`;
