#!/bin/bash
# Runs once, when MySQL creates its data directory (docker-entrypoint-initdb.d).
# Creates the account Halcyon runs as: it reads and writes the two databases and nothing else
# (docs/database.md). The databases are created by the db-init steps, as root, because creating the
# core schema's trigger needs SUPER; a GRANT on a database that does not exist yet is fine.
set -eu
mysql --protocol=socket -uroot -p"${MYSQL_ROOT_PASSWORD}" <<SQL
CREATE USER IF NOT EXISTS 'halcyon'@'%' IDENTIFIED BY '${HALCYON_DB_PASSWORD}';
GRANT SELECT, INSERT, UPDATE, DELETE ON \`halcyon\`.* TO 'halcyon'@'%';
GRANT SELECT, INSERT, UPDATE, DELETE ON \`halcyon\\_rdb\`.* TO 'halcyon'@'%';
SQL
