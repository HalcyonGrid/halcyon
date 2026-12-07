-- Region upgrade 5: the time an item came to a prim (handoff brief 123 item B1b, ADR scripting/0005). The first script of a minor (10.1): it only adds.
--
-- One new table, utf8mb4 with utf8mb4_unicode_520_ci from the start:
--
--   primitem_acquired   one row per item of a prim's inventory that has a recorded time, keyed by the item's id (itemID, the primary key, the same id as primitems.itemID):
--                       the id of the prim that holds it (primID, indexed, so that deleting a prim removes its rows) and the time the item came to that prim, in seconds
--                       since 1970 UTC (acquired; llGetInventoryAcquireTime). It is a table of its own because primitems is written a whole row at a time, so a column there
--                       would be lost by every region of 10.0.x that saves an object.
--
-- No row means no time was recorded (an item stored before 10.1, or last saved by a region of 10.0.x), and a script then reads the item's creation date. No row is written, read
-- or removed by this script. A region of 10.0.x does not know the table: it never reads it and never writes it, and the rows of an item it deletes are removed by a 10.1 region
-- when it loads the region. Safe to run twice (CREATE TABLE IF NOT EXISTS).

CREATE TABLE IF NOT EXISTS `primitem_acquired` (
  `itemID` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `primID` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `acquired` bigint NOT NULL DEFAULT 0,
  PRIMARY KEY (`itemID`),
  KEY `primitem_acquired_primid` (`primID`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
