-- Region upgrade 7: the time an entry of a parcel's pass or ban list stops counting (handoff brief 123 item L1, ADR 0047).
--
-- One new column, the last of landaccesslist, nullable, no default:
--
--   Expires   bigint: the moment the entry expires, in seconds since 1970 UTC. llAddToLandPassList and llAddToLandBanList add an entry for a number of hours, and the entry keeps its time across a restart
--             with this. NULL means no time: the entry does not expire. That is every entry a viewer sets, every entry a script adds for zero hours, every entry stored before 10.1 and every entry a region of
--             10.0.x writes. It is a number, so no collation applies.
--
-- A region of 10.0.x writes the table by deleting a parcel's rows and inserting (LandUUID, AccessUUID, Flags), the three columns the table had, so it leaves this column NULL, which a region of this release reads
-- as for good: an entry that had a time and is saved by a region of 10.0.x becomes one that does not expire (the one thing a mixed window loses). A region of 10.0.x reads the table by name and ignores the column.
-- A region of this release does not write an entry that has expired and does not load one. Looked up in information_schema first, so the script is safe to run twice and a database made from the base dump already
-- has the column; no value is written by this script.

SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'landaccesslist' AND column_name = 'Expires');
SET @halcyon_sql := IF(@halcyon_exists = 0, 'ALTER TABLE `landaccesslist` ADD COLUMN `Expires` bigint NULL, ALGORITHM=INSTANT', 'DO 0');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;
