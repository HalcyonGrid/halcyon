-- Core upgrade 25: the second factor of a login (ADR 0051 decisions 12 and 15; docs/getting-in.md "Two-factor login").
--
-- Three new tables, utf8mb4 with utf8mb4_unicode_520_ci written out from the start; nothing existing is changed (the website toolkit does not know them: an account it makes has no row, and so no second factor).
--
--   account_two_factor   one row per account that has begun the second factor.
--       user_id         the account's id (a UUID, lower case with dashes, as `users`.`UUID` has it).
--       secret_cipher   the code key sealed with AES-256-GCM (the ciphertext followed by the 16 byte tag), under the key of the user server's key file; the account's id is the associated data, so a row copied
--                       to another account cannot be read. The key itself is never stored.
--       secret_nonce    the 12 random bytes of the seal.
--       key_id          which key file sealed it (8 hex characters derived from the key, never the key): the user server holds the current key file and, while a key is being changed, the previous one.
--       created         when it was begun, seconds since the epoch, by the database's own clock (UNIX_TIMESTAMP()).
--       confirmed       when a code of the key first proved it, or 0 while it is only begun. A row that is not confirmed asks nothing at login.
--       last_step       the last step of the 30 second clock a code was accepted for: a step is accepted once, by one conditional UPDATE.
--       lock_level      how many times the guess limits locked the second factor since a code last went right (the lock doubles with each, from 15 minutes to a day).
--       locked_until    when the lock in force ends, seconds since the epoch; 0 or past: not locked.
--
--   account_recovery_codes   the ten recovery codes of an account, kept as keyed hashes (HMAC-SHA-256 under a key derived from the key file); the code itself is never stored.
--       user_id, code_hash   the key.
--       created, used       when made; when used (0: not yet). A code is used once, by one conditional UPDATE.
--
--   account_remembered_computers   the computers a resident asked the grid to remember for a few days, so that a login from one is not asked for a code again.
--       id              the row's own id, what the account page and the operator name it by.
--       user_id         the account.
--       token_hash      the SHA-256 of the device value the viewer keeps (the value is never stored); unique.
--       machine_hash    a keyed hash of the viewer's machine value; empty when the viewer sent none or an all-zero one (it binds nothing).
--       viewer          the viewer's name, as the viewer said it, up to 128 characters.
--       created, expires, last_used   seconds since the epoch.
--
-- Turning the second factor off or an operator's reset removes the three tables' rows of the account together. Safe to run twice (CREATE TABLE IF NOT EXISTS).

CREATE TABLE IF NOT EXISTS `account_two_factor` (
  `user_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `secret_cipher` varbinary(64) NOT NULL,
  `secret_nonce` varbinary(12) NOT NULL,
  `key_id` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `created` bigint NOT NULL,
  `confirmed` bigint NOT NULL DEFAULT 0,
  `last_step` bigint NOT NULL DEFAULT 0,
  `lock_level` int unsigned NOT NULL DEFAULT 0,
  `locked_until` bigint NOT NULL DEFAULT 0,
  PRIMARY KEY (`user_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;

CREATE TABLE IF NOT EXISTS `account_recovery_codes` (
  `user_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `code_hash` char(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `created` bigint NOT NULL,
  `used` bigint NOT NULL DEFAULT 0,
  PRIMARY KEY (`user_id`, `code_hash`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;

CREATE TABLE IF NOT EXISTS `account_remembered_computers` (
  `id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `user_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `token_hash` char(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `machine_hash` char(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '',
  `viewer` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '',
  `created` bigint NOT NULL,
  `expires` bigint NOT NULL,
  `last_used` bigint NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `token_hash` (`token_hash`),
  KEY `user_id` (`user_id`, `created`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
