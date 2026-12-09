-- Core upgrade 23: the approval queue of sign-up (ADR 0051 decisions 6 and 15, handoff brief 123 item C1 stage 4; docs/getting-in.md "Approval").
--
-- A grid that lets people in by an operator's word keeps a queue: a stranger gives a name and a note, is shown a code once, and comes back to learn the answer. An application is NOT an account: it stores no password, no
-- email address and no network address, and makes no `users` row. When an operator approves it, the user server turns the application's code into an invitation for that one name (a row of `signup_invites`, core
-- upgrade 22); the applicant comes back with the code, sets a password, and the account is made then, by the one function that makes an account. One new table, utf8mb4 with utf8mb4_unicode_520_ci written out from
-- the start; nothing existing is changed (the website toolkit does not know it).
--
--   signup_applications   one row per application.
--       id          the application's id (a UUID), which an operator names it by; it is also the id of the invitation approval makes, so that finishing the account can find and delete the application.
--       code_hash   the lower-case hexadecimal SHA-256 of the 20 characters of the application code (64 characters, unique); the code itself is never stored, so a copy of the table cannot be used to sign up, and no
--                   list, log or audit line can show a code. The same hash becomes the invitation's `code_hash` on approval.
--       first_name, last_name   the name asked for, as an account would be stored (composed; a first name alone has the last name `Resident`).
--       key_a, key_b   the SHA-256 of the name's two confusable-skeleton keys (the same keys `name_skeletons` holds for an account; one key twice when the name has only one). Each is unique, so that two live
--                   applications cannot hold the same name or a look-alike of it; the user server also checks across the two columns before it writes, and the keys are the backstop for two applications at once.
--       note        the applicant's note for the operator, cut at 500 characters and stored as typed. It is a stranger's text: it is never logged and is cleaned before the command line prints it.
--       applied     when it was made, seconds since the epoch, by the database's clock.
--       expires     when the row lapses: `application_days` after it was made while waiting; after approval, `application_days` after the decision (an approved application may be finished for as long again); a rejected
--                   one is kept 7 days. A read ignores a lapsed row, and an application for the name of a lapsed one replaces it, so nothing depends on the sweep that deletes them every hour.
--       state       1 waiting, 2 approved, 3 rejected. A decision is ONE conditional UPDATE (`state = 1`, not lapsed), so two operators cannot decide the same application two ways.
--       decided, decided_by   when and by which account (an operator's id), or 0 and NULL while waiting (a CHAR(36) column is read as a UUID, so "none" is NULL and never an empty text).
--
-- An application is deleted when it is finished (the account is made), when it lapses, and when the name it was approved for is taken before it is finished. No existing row is read or changed. Safe to run twice
-- (CREATE TABLE IF NOT EXISTS).

CREATE TABLE IF NOT EXISTS `signup_applications` (
  `id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `code_hash` char(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `first_name` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `last_name` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `key_a` char(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `key_b` char(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `note` text CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `applied` bigint NOT NULL,
  `expires` bigint NOT NULL,
  `state` tinyint unsigned NOT NULL DEFAULT 1,
  `decided` bigint NOT NULL DEFAULT 0,
  `decided_by` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci DEFAULT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `code_hash` (`code_hash`),
  UNIQUE KEY `key_a` (`key_a`),
  UNIQUE KEY `key_b` (`key_b`),
  KEY `state_applied` (`state`, `applied`),
  KEY `expires` (`expires`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
