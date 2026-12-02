-- Core upgrade 11: agents.agentIP and LoginHistory.session_ip become varchar(45) (handoff brief 35 stage 2, ADR 0032).
--
-- The column was varchar(16), which holds an IPv4 address and nothing longer. Behind a load balancer the user server stores the client's address, read from
-- X-Forwarded-For ([UserServer] trusted_proxies), and a viewer on IPv6 has an address of up to 39 characters (45 with the dotted form of an IPv4-mapped one). On a
-- server in strict mode that insert failed and the login stored no session; on one that is not (the grids run with sql_mode empty) the address was cut to 16 characters.
--
-- A widening only: no row is read, rewritten or removed, and no other column or table changes. The statement restates the column's character set and collation
-- (utf8mb3 / utf8mb3_general_ci, an identifier column that core upgrade 5 never converts; tests/Halcyon.IntegrationTests/TextColumns.tsv). The website toolkit
-- writes the address of a login into this column too and goes on working: it never writes more than 16 characters, and a wider column holds them.
--
-- The column is altered only when it is narrower than 45 (a grid that widened it by hand to more is kept). A database made from the current base dump already has
-- varchar(45), and this script then does nothing. It is safe to run more than once, and by hand with the mysql client. MySQL has no ALTER ... IF, so the column is
-- looked up in information_schema first. A database with no agents table or no such column is not a core database: the ALTER is run and fails (as scripts 1 and 2
-- do), so the upgrade stops and is not recorded.

-- LoginHistory.session_ip, the same address in the history of each login (MySQLUserData.UpdateLoginHistory writes agent.AgentIP into it), widens the same way
-- (brief 35 review F3): it was varchar(16), so on a strict server an IPv6 client lost its history row and elsewhere the address was cut. Its statement
-- restates that column's own character set and collation (utf8mb3 / utf8mb3_unicode_ci: an identifier column of `id-unicode` in TextColumns.tsv).

SET @halcyon_len := (SELECT character_maximum_length FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'agents' AND column_name = 'agentIP');
SET @halcyon_sql := IF(@halcyon_len >= 45, 'DO 0', 'ALTER TABLE `agents` MODIFY COLUMN `agentIP` varchar(45) CHARACTER SET utf8mb3 COLLATE utf8mb3_general_ci NOT NULL');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;

SET @halcyon_len := (SELECT character_maximum_length FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'LoginHistory' AND column_name = 'session_ip');
SET @halcyon_sql := IF(@halcyon_len >= 45, 'DO 0', 'ALTER TABLE `LoginHistory` MODIFY COLUMN `session_ip` varchar(45) CHARACTER SET utf8mb3 COLLATE utf8mb3_unicode_ci NOT NULL');
PREPARE halcyon_stmt FROM @halcyon_sql;
EXECUTE halcyon_stmt;
DEALLOCATE PREPARE halcyon_stmt;
