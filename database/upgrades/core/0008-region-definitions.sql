-- Core upgrade 8: region definitions (handoff brief 11 stage 2, ADR 0020 point 2).
--
-- A region definition is what a region process needs to start a region: its id, name, place on the map, addresses, ports, owner and limits, the
-- attributes of the `<Regions><Root><Config .../>` document the website toolkit serves (docs/compatibility.md, row 3). The admin API's
-- `/v1/regions` routes create, read, update and delete them, and a region process started with `region_info_source = "adminapi"` reads its own.
--
-- One new table, utf8mb4 with utf8mb4_unicode_520_ci from the start (ADR 0035; it holds names and addresses, not a resident's text):
--
--   id                    the region's UUID (sim_UUID). A client may choose it, so an existing region keeps the id its stored objects are filed under.
--   name                  sim_name; at most 32 characters, the width of `regions`.`regionName`. Unique (the collation ignores case and accents).
--   locX, locY            sim_location_x and sim_location_y, in regions. Unique as a pair: two regions cannot share a place.
--   internalAddress       internal_ip_address, the address the UDP socket binds. internalPort is internal_ip_port (UDP).
--   externalHost          external_host_name. (externalHost, internalPort) is unique: two regions of one host cannot share a UDP port.
--   httpPort              the process's http_listener_port. It names the process the definition belongs to, so a second region of the same
--                         process is a row, not a redesign; a region process finds its definitions by it.
--   ownerId               master_avatar_uuid.
--   nonphysicalPrimMax, physicalPrimMax, clampPrimSize, objectCapacity, product, access, outsideIp, allowAlternatePorts
--                         the same-named XML attributes (nonphysical_prim_max, ...).
--   enabled               a process starts only its enabled definitions; a region taken offline stays offline across a restart. There is no
--                         separate status column: this is all it would have been for.
--   created, updated      UTC.
--
-- Nothing existing is read, changed or removed, and no row is written. Safe to run twice (CREATE TABLE IF NOT EXISTS).

CREATE TABLE IF NOT EXISTS `region_definitions` (
  `id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `name` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `locX` int unsigned NOT NULL,
  `locY` int unsigned NOT NULL,
  `internalAddress` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '0.0.0.0',
  `internalPort` int unsigned NOT NULL,
  `externalHost` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `httpPort` int unsigned NOT NULL,
  `allowAlternatePorts` tinyint(1) NOT NULL DEFAULT 0,
  `ownerId` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
  `nonphysicalPrimMax` int unsigned NOT NULL DEFAULT 0,
  `physicalPrimMax` int unsigned NOT NULL DEFAULT 0,
  `clampPrimSize` tinyint(1) NOT NULL DEFAULT 0,
  `objectCapacity` int unsigned NOT NULL DEFAULT 0,
  `product` tinyint unsigned NOT NULL DEFAULT 0,
  `access` tinyint unsigned NOT NULL DEFAULT 0,
  `outsideIp` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '',
  `enabled` tinyint(1) NOT NULL DEFAULT 1,
  `created` datetime NOT NULL,
  `updated` datetime NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `UQ_name` (`name`),
  UNIQUE KEY `UQ_location` (`locX`,`locY`),
  UNIQUE KEY `UQ_endpoint` (`externalHost`,`internalPort`),
  KEY `IDX_httpPort` (`httpPort`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;
