-- Core upgrade 22: the invitation codes of sign-up (ADR 0051 decisions 5 and 15, handoff brief 123 item C1 stage 3; docs/getting-in.md "Invitation codes").
--
-- A grid that lets people in by invitation hands out codes: an operator makes them with `halcyon-admin sign-up invite` (or POST /v1/sign-up/invites), a resident may make some where the operator allows it,
-- and a code is typed into the sign-up form. Two new tables, both utf8mb4 with utf8mb4_unicode_520_ci written out from the start; nothing existing is changed (the website toolkit does not know them).
--
--   signup_invites       one row per code. The code itself is never stored: `code_hash` is the lower-case hexadecimal SHA-256 of the 20 characters of the code (64 characters, unique), so a copy of the
--                        table cannot be used to sign up, and no list, log or audit line can show a code. A code has 100 random bits, so a fast hash is enough: there is nothing to guess.
--       id            the code's id (a UUID), which is what an operator names a code by (the list shows labels, counts and ids, never a code).
--       code_hash     see above.
--       created_by    the account that made it: an operator's or a resident's.
--       created       when it was made, seconds since the epoch.
--       expires       when it stops working, seconds since the epoch, or 0 for never (an owner's choice per code: from one hour up with no limit, or none).
--       max_uses      how many accounts it may make; NULL is unlimited (a group invite). Any positive count is allowed.
--       uses          how many it has made. A use is taken by ONE conditional UPDATE (`uses < max_uses` or `max_uses IS NULL`, not revoked, not expired), so however many sign-ups race for the last
--                     use exactly one has it; a use whose account could not be made is given back.
--       revoked       when an operator or the maker stopped it, seconds since the epoch, or 0.
--       label         a note for the maker, up to 64 characters (a code is told apart in a list by it, never by the code).
--       for_first, for_last   the account name the code is for, or empty for any: only that name can be made with it (a first name alone is a single-name account, last name `Resident`).
--     A code's state is the first that applies of revoked, used up, expired, partly used, live; the user server reads the database's own clock (UNIX_TIMESTAMP()) so that copies of it agree.
--
--   signup_invite_uses   one row per account a code made: the code, the account and when. Deleted with its code.
--
-- Ended codes and their uses are swept away by the user server after `[SignUp] invite_history_days` (default 90), and an operator clears them sooner with `halcyon-admin sign-up clear-invites`.
-- No existing row is read or changed. Safe to run twice (CREATE TABLE IF NOT EXISTS).

CREATE TABLE IF NOT EXISTS `signup_invites` (
  `id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `code_hash` char(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `created_by` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `created` bigint NOT NULL,
  `expires` bigint NOT NULL DEFAULT 0,
  `max_uses` int unsigned DEFAULT NULL,
  `uses` int unsigned NOT NULL DEFAULT 0,
  `revoked` bigint NOT NULL DEFAULT 0,
  `label` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '',
  `for_first` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '',
  `for_last` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '',
  PRIMARY KEY (`id`),
  UNIQUE KEY `code_hash` (`code_hash`),
  KEY `created_by` (`created_by`, `created`),
  KEY `created` (`created`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;

CREATE TABLE IF NOT EXISTS `signup_invite_uses` (
  `invite_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `user_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `used` bigint NOT NULL,
  PRIMARY KEY (`invite_id`, `user_id`),
  KEY `user_id` (`user_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
