-- Core upgrade 21: reserved name patterns for a name that begins with a staff word (handoff brief 62, part B review; docs/unicode.md "The reserved name patterns").
--
-- Reserved patterns are matched against the canonical user name of an account, `first.last` (or `first` alone for a single-name account). Core upgrade 20 seeded the whole-name words
-- (`admin`, `staff`, ...), which stop the single-name account "Admin" but not "Admin Smith", whose canonical name is `admin.smith`: the first-name impersonation of staff. This upgrade seeds the
-- same words followed by `.*`, which stop a first name that is the word, with any last name. The whole-name words stay (a single-name account has no dot). The patterns are plain text with `*`
-- for any run of characters; nothing here is a regular expression. Region, group and estate names are matched against the same list, so a region or group whose name
-- begins "Admin." is stopped as well.
--
-- Data only: no table or column is created or changed and no existing row is read or changed. INSERT IGNORE against the unique key `pattern`, so the script is safe to run twice, and the
-- list limit (200 rows) is far away. An operator who has removed one of these rows gets it back only if this script is run a second time by hand: the upgrade tool runs a script once.
--
-- Not reserved by this upgrade, on purpose: `*linden*` (core upgrade 20) refuses the real surname Linden and Lindenberg, and the grid's own name (`[GridInfo] gridname`) is reserved as `*<name>*`
-- from the configuration, so a short grid name refuses every name that contains it. Both are on purpose and documented in docs/unicode.md; an operator who does not want `*linden*` removes it
-- with `halcyon-admin names reserved-remove`.

INSERT IGNORE INTO `reserved_name_patterns` (`pattern`, `created`) VALUES
  ('admin.*', UNIX_TIMESTAMP()),
  ('administrator.*', UNIX_TIMESTAMP()),
  ('staff.*', UNIX_TIMESTAMP()),
  ('operator.*', UNIX_TIMESTAMP()),
  ('moderator.*', UNIX_TIMESTAMP()),
  ('system.*', UNIX_TIMESTAMP()),
  ('support.*', UNIX_TIMESTAMP());
