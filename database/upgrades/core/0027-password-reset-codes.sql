-- Core upgrade 27: the code an operator makes for a resident who cannot log in (ADR 0051 decision 9 and 15; docs/getting-in.md "Password reset").
--
-- One new table, utf8mb4 with utf8mb4_unicode_520_ci written out from the start; nothing existing is changed (the website toolkit does not know it).
--
--   password_reset_codes   at most one row per account: the operator's code for a resident who forgot the password. Making another replaces the row; using it, cancelling it, or its end removes it.
--       user_id        the account's id (a UUID, lower case with dashes, as `users`.`UUID` has it); the key, so there is one row per account.
--       code_hash      the SHA-256 of the code in its normal form, 64 lower case hex characters; the code itself is never stored.
--       created        when it was made, seconds since the epoch, by the database's own clock (UNIX_TIMESTAMP()).
--       expires        when it ends, seconds since the epoch; a code is used by one conditional DELETE that also asks "expires > UNIX_TIMESTAMP()", so two copies of the user server cannot both win and a lapsed code cannot win.
--       created_by     the account of the operator who made it; all zeros when a service token did. Never shown to a resident. It is what the redeem runs the take-over check for again, in its own transaction: the issuer's
--                      account must still exist, not be blocked, hold auth:login and users:write, and hold every scope the account being reset holds now (an issuer who fails it has the code deleted and the redeem refused).
--       issuer_scopes  the scopes the issuer held when it made the code, space separated, sorted; used for that check only when created_by is all zeros (a service token has no account to read again), and kept
--                      for an account too as the record of what it held. At most 1024 characters, which every scope a token may hold fits in.
--
-- The user server sweeps the rows that ended (hourly, with the invitation codes). Safe to run twice (CREATE TABLE IF NOT EXISTS).

CREATE TABLE IF NOT EXISTS `password_reset_codes` (
  `user_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `code_hash` char(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `created` bigint NOT NULL,
  `expires` bigint NOT NULL,
  `created_by` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `issuer_scopes` varchar(1024) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '',
  PRIMARY KEY (`user_id`),
  KEY `IDX_expires` (`expires`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
