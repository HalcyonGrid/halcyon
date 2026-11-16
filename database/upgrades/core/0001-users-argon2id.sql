-- Core upgrade 1: Argon2id password storage (ADR 0021, brief 13).
--
-- Adds three nullable columns to `users`. No existing column changes. `hc-database --upgrade` runs this on a
-- database made before it existed and records it in `schema_version`; a database made from the current base
-- dump already has the columns, and this script then does nothing. It is safe to run more than once, and by hand
-- with the mysql client. MySQL has no ADD COLUMN IF NOT EXISTS, so each column is looked up in information_schema first.
--
--   passwordHash2   the Argon2id PHC string
--   passwordScheme  1 = Argon2id over md5(password); room for a later scheme
--   passwordMarker  the random 32-hex placeholder written to passwordHash, to tell an upgraded row from one a
--                   website has since reset (passwordHash differs from the marker)

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'users' AND column_name = 'passwordHash2');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `users` ADD COLUMN `passwordHash2` varchar(255) DEFAULT NULL', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'users' AND column_name = 'passwordScheme');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `users` ADD COLUMN `passwordScheme` tinyint(4) DEFAULT NULL', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'users' AND column_name = 'passwordMarker');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `users` ADD COLUMN `passwordMarker` char(32) DEFAULT NULL', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;
