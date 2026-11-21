-- Core upgrade 20: the look-alike name tables (handoff brief 62, part B; docs/unicode.md "Look-alike names").
--
-- Account names are Unicode and group, region and estate names may be too, so a name can be made to look like another by mixing look-alike characters ("B0b" beside "Bob", Cyrillic "a"
-- for Latin "a", a hyphen and a Unicode hyphen). Names that are unique (accounts, groups, regions, estates) are therefore unique by their confusable skeleton (Unicode Technical
-- Standard 39), each within its own set, and an operator keeps a list of reserved name patterns. Two new tables, both utf8mb4 with utf8mb4_unicode_520_ci written out from the start;
-- nothing existing is changed (the website toolkit's schema canaries guard `users`: its columns are untouched, which is why the skeletons are kept here and not in a `users` column).
--
--   name_skeletons         the skeleton keys of the account names (name_set 1) and the group names (name_set 2), one row per key.
--       name_set        1 = accounts, 2 = groups (regions and estates are few and are compared in memory). Part of the primary key.
--       skeleton_hash   the lower-case hexadecimal SHA-256 of a skeleton key (64 characters): a fixed width key however long a skeleton is, and no name is stored here. Part of the primary key.
--       owner_id        the account's or group's id. A name has up to two keys (the skeleton of the text as written, and of the lower-cased text); both are held by the one owner.
--       recorded        when the row was written, seconds since the epoch from the database's UNIX_TIMESTAMP().
--     The primary key is the backstop for a race: two look-alike names created at once cannot both be recorded (the server also checks explicitly, and reports an existing conflict rather than
--     relying on the key). The table is filled for accounts and groups that exist already by the user server at start-up and by `halcyon-admin names backfill` (bounded, in pages, safe to
--     repeat; an existing name whose key another owner holds is a conflict and is reported, never changed).
--
--   reserved_name_patterns the operator's list of reserved name patterns: plain text with `*` for any run of characters (not a regular expression), matched against the case folded, skeletonised
--     name with its combining marks removed; read and edited through `halcyon-admin names reserved-list`, `reserved-add` and `reserved-remove` and the /v1/names/reserved routes. At most 200 rows (the server enforces it).
--       id, pattern (at most 64 characters; the unique key ignores case and trailing spaces), created (seconds since the epoch), created_by (the operator's account id, or the nil id for a seeded row).
--     Seeded with the grid-neutral defaults below (INSERT IGNORE: running the script twice adds nothing that is there already; the upgrade tool runs a script once, so a row an operator removed
--     stays removed, unless somebody runs this script by hand a second time, which puts back every seeded row that is missing).
--     The grid's own name is reserved too, but from the configuration ([GridInfo] gridname), not from a row.
--
-- No existing row is read or changed. Safe to run twice (CREATE TABLE IF NOT EXISTS, INSERT IGNORE).

CREATE TABLE IF NOT EXISTS `name_skeletons` (
  `name_set` tinyint unsigned NOT NULL,
  `skeleton_hash` char(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `owner_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `recorded` int unsigned NOT NULL,
  PRIMARY KEY (`name_set`, `skeleton_hash`),
  KEY `owner` (`name_set`, `owner_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;

CREATE TABLE IF NOT EXISTS `reserved_name_patterns` (
  `id` int unsigned NOT NULL AUTO_INCREMENT,
  `pattern` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `created` int unsigned NOT NULL,
  `created_by` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
  PRIMARY KEY (`id`),
  UNIQUE KEY `pattern` (`pattern`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;

INSERT IGNORE INTO `reserved_name_patterns` (`pattern`, `created`) VALUES
  ('*halcyon*', UNIX_TIMESTAMP()),
  ('*linden*', UNIX_TIMESTAMP()),
  ('admin', UNIX_TIMESTAMP()),
  ('administrator', UNIX_TIMESTAMP()),
  ('staff', UNIX_TIMESTAMP()),
  ('operator', UNIX_TIMESTAMP()),
  ('moderator', UNIX_TIMESTAMP()),
  ('system', UNIX_TIMESTAMP()),
  ('support', UNIX_TIMESTAMP());
