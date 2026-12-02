-- Core upgrade 7: admin API access by granted scopes and role templates (handoff brief 44, ADR 0036).
--
-- Until now an account's god level decided what an admin API login could do. From this release an account holds the scopes it was
-- granted, and god level plays no part in the admin API. Three tables are added, all in utf8mb4 with utf8mb4_unicode_520_ci from the
-- start (ADR 0035), and the accounts that could administer the grid yesterday keep that access today:
--
--   adminapi_account_scopes        the scopes each account was granted: user id, scope, when, by whom (the nil UUID for this script and for
--                                  the tool run on the server), and `via`, the role template that granted it (informational: no check reads it).
--   adminapi_role_templates        custom role templates: a name and a description. The two built-in templates, `administrator` and
--                                  `observer`, are in the code and have no rows. A template is a list that is COPIED onto an account when it is
--                                  applied: editing or deleting one changes no account.
--   adminapi_role_template_scopes  the scopes of each custom template.
--
-- What it does to existing data: nothing is changed or removed. It GRANTS the scopes below, `via = 'administrator'`, to every account with a
-- god level of 250 or more, so an existing grid's administrators keep their API access on the day this lands (the default
-- `admin_min_god_level` was 250). The list is the literal list of every scope that exists at this release, and it includes `console:execute` and
-- `console:read`, ONCE: the website toolkit's grid manager still reaches the console through the API until the typed routes of handoff brief 43
-- exist, and that brief's last stage deletes both scopes and their grants. The built-in `administrator` template does not include them.
-- An account in a lower band that an operator let in with `admin_min_god_level` gets nothing here (the script cannot know that setting):
-- apply `observer` to it with `hc-database --access-apply observer --user "First Last"` (docs/upgrading.md).
--
-- Safe to run more than once, and by hand with the mysql client: CREATE TABLE IF NOT EXISTS, and INSERT IGNORE on the primary key, so a
-- second run grants nothing that is already held (and does not undo a removal made since: the tool records a script as applied, so it does
-- not run again by itself).

CREATE TABLE IF NOT EXISTS `adminapi_account_scopes` (
  `userId` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `scope` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `granted` datetime NOT NULL,
  `grantedBy` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `via` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci DEFAULT NULL,
  PRIMARY KEY (`userId`,`scope`),
  KEY `IDX_scope` (`scope`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;

CREATE TABLE IF NOT EXISTS `adminapi_role_templates` (
  `name` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `description` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '',
  `created` datetime NOT NULL,
  `updated` datetime NOT NULL,
  PRIMARY KEY (`name`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;

CREATE TABLE IF NOT EXISTS `adminapi_role_template_scopes` (
  `template` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `scope` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  PRIMARY KEY (`template`,`scope`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;

INSERT IGNORE INTO `adminapi_account_scopes` (`userId`, `scope`, `granted`, `grantedBy`, `via`)
SELECT u.`UUID`, s.`scope`, UTC_TIMESTAMP(), '00000000-0000-0000-0000-000000000000', 'administrator'
FROM `users` u
JOIN (
  SELECT 'auth:login' AS `scope`
  UNION ALL SELECT 'console:execute'
  UNION ALL SELECT 'console:read'
  UNION ALL SELECT 'regions:read'
  UNION ALL SELECT 'regions:write'
  UNION ALL SELECT 'users:read'
  UNION ALL SELECT 'users:write'
  UNION ALL SELECT 'tokens:admin'
  UNION ALL SELECT 'access:read'
  UNION ALL SELECT 'access:write'
) s
WHERE u.`godLevel` >= 250;
