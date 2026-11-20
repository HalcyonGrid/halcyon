-- Core upgrade 16: display names (handoff brief 20 item 1, docs/display-names.md).
--
-- One new table, utf8mb4 with utf8mb4_unicode_520_ci from the start. A display name is text a resident writes and every viewer in a region draws beside the account's name, so it is stored
-- whole (an emoji too). The `users` table is not changed: the account's first and last name stay its identity everywhere, and a display name is a label held beside them.
--
-- Columns:
--
--   agent_id         the account's UUID (`users`.`UUID`). The primary key: one row per account that has ever changed its display name.
--   display_name     the display name the resident set, at most 31 characters (the viewer's limit; the column holds 64). Empty: no display name, the account's name shows. A reset empties it and
--                    keeps the row, so that the wait below survives the reset.
--   changed_at       when the name was last changed, seconds since the epoch from the database's UNIX_TIMESTAMP(): every region reads one clock. 0: never.
--   next_change_at   the earliest moment the next change is allowed (the same clock): changed_at plus `[DisplayNames] ChangeIntervalDays` of the region that made the change. 0: no wait. 4294967295
--                    (the largest value) means an operator blocked this account's changes: the viewer reads a date more than a year away as "blocked".
--
-- No row means the account never set one: the legacy name shows, with no wait. A grid that has not had this upgrade has no display names (the regions log it and do not offer the capabilities).
-- An operator resets a name with `UPDATE display_names SET display_name = '', next_change_at = 0 WHERE agent_id = '<uuid>'` and blocks an account's changes by setting next_change_at to 4294967295.
-- The website toolkit does not know the table. No row is written and nothing existing is changed. Safe to run twice (CREATE TABLE IF NOT EXISTS).

CREATE TABLE IF NOT EXISTS `display_names` (
  `agent_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `display_name` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '',
  `changed_at` int unsigned NOT NULL DEFAULT 0,
  `next_change_at` int unsigned NOT NULL DEFAULT 0,
  PRIMARY KEY (`agent_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
