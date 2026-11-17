-- Core upgrade 13: the grid's settings that an operator changes while it runs (handoff brief 35 stage 4, ADR 0032 point 4).
--
-- One new table, utf8mb4 with utf8mb4_unicode_520_ci from the start. Today it holds two rows, written by the user server and read by every copy of it:
--
--   login_level   the minimum god level an account needs to log in to a viewer (`login level`, `login reset`, XML-RPC `set_login_params`), a whole number from 0
--   login_motd    the message of the day a viewer shows at login (`login text`, `set_login_params`), up to 2048 characters
--
-- Columns:
--
--   name     the setting's name. The primary key: one row per setting, so a second write replaces the value and never adds a row.
--   value    its text. A number is its decimal digits.
--   updated  when it was written, seconds since the epoch from the database's UNIX_TIMESTAMP(): every copy of the user server reads one clock.
--
-- The settings are in MySQL and not in the shared store on purpose: a closed grid must stay closed when the store restarts empty (a lost level would reopen it), and a grid
-- with one copy of everything has no store. No row means the value in the user server's configuration (`default_loginLevel` of UserServer_Config.xml and the start-up message),
-- so this script writes none, and an upgrade never reopens a grid that was closed. The website toolkit does not know the table.
-- Nothing existing is read, changed or removed. Safe to run twice (CREATE TABLE IF NOT EXISTS).

CREATE TABLE IF NOT EXISTS `gridsettings` (
  `name` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `value` text CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `updated` int unsigned NOT NULL DEFAULT 0,
  PRIMARY KEY (`name`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
