-- Region upgrade 6: a parcel's privacy settings (handoff brief 123 item P1, ADR 0047).
--
-- One new table, utf8mb4 with utf8mb4_unicode_520_ci from the start:
--
--   parcel_privacy   one row per parcel that has a setting turned off, keyed by the parcel's id (parcel_id, the primary key; the parcel's global id, the UUID of its land row), with the id of its
--                    region (region_id, indexed: the region reads and sweeps its own rows), the settings the parcel's holder chooses in About Land, each 1 for on and 0 for off, on by default:
--
--                      see_avs           "Avatars on other parcels can see and chat with avatars on this parcel": with it off, avatars on the parcel and avatars on other parcels do not hear
--                                        each other's chat (whisper, say and shout), in one region and across a region border
--                      any_av_sounds     "Allow avatar sounds: everyone": off, sounds that avatars outside the parcel make (attachments, gestures) do not play for avatars on it
--                      group_av_sounds   the same for members of the parcel's group
--
--                    and the time of the last change (updated, in seconds).
--
-- A parcel with no row has all three on, which is how every parcel has always behaved: nothing is written by this script, and a region writes a row only for a parcel with a setting that is off and
-- removes it when all three are on again, and with the parcel (a join, or a clear of the land, where the slave parcel's row is deleted and the master's stays; a subdivision makes a new parcel, with a new id and a row of its own, copied from the parcel it was cut from). land is written a whole row at a time (replace into land) and so gains no column
-- (ADR 0047 point 2); this table is written by named columns. The name is the parcel's privacy and not chat: the settings of one parcel belong together.
--
-- A region of 10.0.x does not know the table. What it does to a parcel with a row: when it joins parcels the slave's land row is deleted and its row stays (an orphan); when it divides a parcel the new
-- parcel has a new id and no row, so it is open (the parcel it was cut from keeps its row); when it changes the parcel it rewrites land and leaves the row as it was. A region of this release reads only
-- the rows of parcels it has, and sweeps the rows of its region that no parcel has when it loads its land, so an orphan does no harm and does not stay. Safe to run twice (CREATE TABLE IF NOT EXISTS).
-- A region of this release whose database has not had this upgrade is refused at start by the schema gate (run hc-database --upgrade --type rdb).

CREATE TABLE IF NOT EXISTS `parcel_privacy` (
  `parcel_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `region_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `see_avs` tinyint(1) NOT NULL DEFAULT 1,
  `any_av_sounds` tinyint(1) NOT NULL DEFAULT 1,
  `group_av_sounds` tinyint(1) NOT NULL DEFAULT 1,
  `updated` int unsigned NOT NULL DEFAULT 0,
  PRIMARY KEY (`parcel_id`),
  KEY `parcel_privacy_region` (`region_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
