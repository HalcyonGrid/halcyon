-- Core upgrade 4: adminapi_pending_revocations (review F4 of brief 10 stage 3; ADR 0019 point 3).
--
-- A permission change (a god-level change, an estate manager added or removed, a password reset) revokes the account's admin
-- API tokens by writing a marker to the token store. When the store cannot be reached the change is already made, so the
-- revocation is recorded here and applied once the store answers, and again at the next start of a process that hosts the API.
-- One row per account: the time of the change (milliseconds since the Unix epoch, by the clock of the process that made it)
-- and when it was recorded. No name, token or hash is stored.
--
-- An addition only: no existing table, column or row is touched. CREATE TABLE IF NOT EXISTS makes it safe to run more than
-- once, and by hand with the mysql client. A grid that does not host the admin API never writes to it.

CREATE TABLE IF NOT EXISTS `adminapi_pending_revocations` (
  `userId` char(36) NOT NULL,
  `notBefore` bigint(20) NOT NULL,
  `recorded` datetime NOT NULL,
  PRIMARY KEY (`userId`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8;
