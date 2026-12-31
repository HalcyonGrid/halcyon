-- Core upgrade 26: which key file made a recovery code (ADR 0051 decision 12, the C5 review's fixes).
--
-- One new column, the last of account_recovery_codes, not null, empty by default:
--
--   key_id   which key file the code's hash was made under (8 hex characters derived from the key, never the key), as account_two_factor.key_id has it. The account page uses it to tell a recovery code that is only unused
--            from one that no key the user server holds can check any more (made under a key that was changed away from and removed): the second is said to be lost, not counted as left. Empty means made before this
--            column: such a code is not known to be lost and is counted as before.
--
-- Nothing is rewritten: codes made before this release keep an empty id until the resident makes new ones. A user server of 10.0.x has no two-factor tables to read this from, so a mixed window loses nothing.
-- Looked up in information_schema first, so the script is safe to run twice and a database made from the base dump already has the column.

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'account_recovery_codes' AND column_name = 'key_id');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `account_recovery_codes` ADD COLUMN `key_id` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '''', ALGORITHM=INSTANT', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;
