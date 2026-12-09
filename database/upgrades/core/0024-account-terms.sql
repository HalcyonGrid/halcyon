-- Core upgrade 24: the record of the terms an account accepted (ADR 0051 decisions 8 and 15, handoff brief 123 item C2; docs/getting-in.md "Terms").
--
-- A grid that asks for the terms (`[Terms] require` holds "signup", "login" or both) keeps what each account accepted. One new table, utf8mb4 with utf8mb4_unicode_520_ci written out from the start; nothing existing
-- is changed (the website toolkit does not know it, so an account it makes has no row and, with "login" asked, is asked at its next login).
--
--   account_terms   one row per account and version of the terms.
--       user_id    the account's id (a UUID, lower case with dashes, as `users`.`UUID` has it).
--       version    the label the operator gave the terms when the page changed: up to 32 characters of letters, digits, dot, dash and underscore (the row `terms_version` of `gridsettings`).
--       accepted   when, seconds since the epoch, by the database's own clock (UNIX_TIMESTAMP(), so that copies of the user server with clocks that differ agree).
--       via        how: 1 sign-up, 2 login, 3 the account page.
--
-- A row is written with INSERT IGNORE on the key (user_id, version), so accepting twice keeps the first time and the first way, however many callers race. An earlier version's row is kept: it is the account's
-- history. A row stays when its account is deleted (an account's row is only ever marked deleted; nothing here is read for a name). Safe to run twice (CREATE TABLE IF NOT EXISTS).

CREATE TABLE IF NOT EXISTS `account_terms` (
  `user_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `version` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `accepted` bigint NOT NULL,
  `via` tinyint unsigned NOT NULL,
  PRIMARY KEY (`user_id`, `version`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
