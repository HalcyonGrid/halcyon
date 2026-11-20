-- Core upgrade 18: group ban lists (handoff brief 20 session B item 5, docs/groups.md "The ban list").
--
-- One new table, utf8mb4 with utf8mb4_unicode_520_ci from the start. The viewer's group floater has a "Banned Residents" tab (Firestorm `LLPanelGroupBanListSubTab`, the power `GP_GROUP_BAN_ACCESS`):
-- a ban keeps an account from joining the group, by an invitation or by open enrollment, until it is lifted. The viewer reads and changes the list through the capability `GroupAPIv1`.
--
-- Columns:
--
--   group_id    the group (`osgroup`.`GroupID`). Part of the primary key.
--   agent_id    the banned account (`users`.`UUID`). Part of the primary key: an account is banned from a group once.
--   banned_at   when the ban was made, seconds since the epoch from the database's UNIX_TIMESTAMP(): every region reads one clock. The viewer shows it as the ban date.
--   banned_by   the account that made the ban (a member whose role has the group's ban power); kept for the group's own records and never sent to a viewer.
--
-- A group holds at most 500 bans (the viewer's own limit, `GB_MAX_BANNED_AGENTS`); a ban is added in one conditional statement that counts and inserts together. A ban does not remove a member (the
-- viewer ejects separately), it stops a join. The website toolkit does not know the table. No row is written and nothing existing is changed. Safe to run twice (CREATE TABLE IF NOT EXISTS).

CREATE TABLE IF NOT EXISTS `group_bans` (
  `group_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `agent_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `banned_at` int unsigned NOT NULL,
  `banned_by` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  PRIMARY KEY (`group_id`, `agent_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
