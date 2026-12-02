-- Core upgrade 9: the instant-message bridge's identity links (handoff brief 41, ADR messaging/0001).
--
-- One row links an avatar to the phone account a resident was invited to make for it on the XMPP server (docs/in-world-messaging.md section 7). One new table,
-- utf8mb4 with utf8mb4_unicode_520_ci from the start (ADR 0035; it holds an id and a generated handle, not a resident's text):
--
--   avatarId         the avatar's UUID. The primary key: one row per avatar, so a second link for the same avatar replaces or is refused, never a second row.
--   account          the local part of the phone account's address, lowercase (`a-` and eight base32 characters, chosen by the bridge, with no relation to the avatar's
--                    name). Unique: a phone account belongs to one avatar.
--   state            0 pending (an invite was made and has not been redeemed), 1 active, 2 revoked (an operator removed it, or the avatar's account was blocked).
--   createdAt        seconds since the epoch, from the database's UNIX_TIMESTAMP(): every copy of the bridge reads one clock.
--   activatedAt      when the invite was redeemed and the link became active; null while pending.
--   lastUsedAt       the last IM that crossed the bridge for this link; null until one has.
--   inviteExpiresAt  when the invite stops being redeemable. A pending row past it (and two minutes) is swept; 0 on a row that is not pending.
--
-- The bridge reads and writes only this table, reads `mutelist` and `users`, and never stores a message body. The website toolkit does not know the table.
-- Nothing existing is read, changed or removed, and no row is written. Safe to run twice (CREATE TABLE IF NOT EXISTS).

CREATE TABLE IF NOT EXISTS `im_links` (
  `avatarId` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `account` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `state` tinyint NOT NULL DEFAULT 0,
  `createdAt` int unsigned NOT NULL,
  `activatedAt` int unsigned DEFAULT NULL,
  `lastUsedAt` int unsigned DEFAULT NULL,
  `inviteExpiresAt` int unsigned NOT NULL DEFAULT 0,
  PRIMARY KEY (`avatarId`),
  UNIQUE KEY `UQ_account` (`account`),
  KEY `IDX_state_expires` (`state`,`inviteExpiresAt`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
