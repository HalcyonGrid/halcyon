#!/bin/sh
# The map lab's last step (handoff brief 107, stage 3; deploy/compose/maplab/README.md, "Offline and crashed"): after the grid is up and every service has
# reported ready, put the block's two last regions in the states their names say, so that their neighbours meet an offline and a crashed neighbour.
#
#   region-lab-09  Map Lab Offline   stopped cleanly:  SIGTERM, the process closes its region (the grid forgets it) and exits 0
#   region-lab-0a  Map Lab Crashed   killed:           SIGKILL, so the process closes nothing (the grid still has its row) and exits 137
#
# Usage:  take-down.sh COMPOSE...    COMPOSE is the whole `docker compose` command line of the grid, project and files included, as plain words (no spaces or quotes inside a word):
#
#   sh deploy/compose/maplab/take-down.sh docker compose -f deploy/compose/compose.yaml                           (mise run grid:up, grid:lab:offline)
#   sh deploy/compose/maplab/take-down.sh dotnet run --project tools/Halcyon.DevGrid -- compose                   (mise run grid:dev, grid:dev:lab:offline)
#
# Rules it keeps:
#   * It runs AFTER `up --wait`. A stopped service would make `up --wait` fail, so the readiness check includes both regions (they start, seed and become ready like the rest) and nothing
#     waits for them afterwards. Both have `restart: "no"` in compose.yaml: a killed container with `unless-stopped` would be started again by Docker at once.
#   * It is idempotent. A region that is not running is left as it is (its state is printed); one that is running is taken down. Running `up --wait` again starts both, seeds nothing twice
#     (the marker under /data/seed), and this takes them down again.
#   * It never changes a database: it only reads (the lines it prints, before and after, are the measured states). A query that fails is reported and skipped; the step's own exit status is
#     about the two containers only (0: both are down; 1: one is still running after its stop or kill; 2: usage).
#
# Environment: HALCYON_LAB_STOP_TIMEOUT (seconds a clean stop may take before Docker kills the process, default 60: the grid's own stop_grace_period),
#              MYSQL_ROOT_PASSWORD (default: the test grid's throwaway one). POSIX sh.

OFFLINE=region-lab-09
OFFLINE_ID=5d8a2c10-0000-4000-8000-0000000c0009
CRASHED=region-lab-0a
CRASHED_ID=5d8a2c10-0000-4000-8000-0000000c000a
GRACE=${HALCYON_LAB_STOP_TIMEOUT:-60}

if [ $# -lt 1 ]; then
  echo "usage: take-down.sh COMPOSE...   (the docker compose command line of the grid, e.g. docker compose -f deploy/compose/compose.yaml)" >&2
  exit 2
fi
COMPOSE="$*"

# One row of numbers per region, read from the core registry and the region database: registry rows (table regions), prims, terrain rows, region settings rows, land rows.
probe_sql() {
  printf "SELECT '%s', (SELECT COUNT(*) FROM halcyon.regions WHERE uuid = '%s'), (SELECT COUNT(*) FROM halcyon_rdb.prims WHERE RegionUUID = '%s'), (SELECT COUNT(*) FROM halcyon_rdb.terrain WHERE RegionUUID = '%s'), (SELECT COUNT(*) FROM halcyon_rdb.regionsettings WHERE regionUUID = '%s'), (SELECT COUNT(*) FROM halcyon_rdb.land WHERE RegionUUID = '%s')" "$1" "$2" "$2" "$2" "$2" "$2"
}

# probe LABEL: the rows of both regions, tab separated: label, registry rows, prims, terrain, regionsettings, land.
probe() {
  echo "  $1 (registry rows, prims, terrain, regionsettings, land rows):"
  # shellcheck disable=SC2086
  rows=$($COMPOSE exec -T -e "MYSQL_PWD=${MYSQL_ROOT_PASSWORD:-halcyon-test-root}" mysql mysql -uroot -N -e "$(probe_sql "$OFFLINE" "$OFFLINE_ID") UNION ALL $(probe_sql "$CRASHED" "$CRASHED_ID")" 2>/dev/null) || rows=
  if [ -z "$rows" ]; then
    echo "    (the database could not be read)"
  else
    echo "$rows" | sed 's/^/    /'
  fi
}

# state SERVICE: what Docker says of the service's container: "exited, exit code 137", "running", or "no container".
state() {
  # shellcheck disable=SC2086
  s=$($COMPOSE ps -a --format '{{.State}}, exit code {{.ExitCode}}' "$1" 2>/dev/null | head -n 1)
  if [ -z "$s" ]; then
    echo "no container"
  else
    echo "$s"
  fi
}

# running SERVICE: success when the service has a running container.
running() {
  # shellcheck disable=SC2086
  [ -n "$($COMPOSE ps -q --status running "$1" 2>/dev/null)" ]
}

echo "The map lab's two regions that are taken down after the grid is ready:"
echo "Before:"
echo "  $OFFLINE: $(state $OFFLINE)"
echo "  $CRASHED: $(state $CRASHED)"
probe "database rows before"

status=0

if running $OFFLINE; then
  echo "Stopping $OFFLINE cleanly (SIGTERM, up to ${GRACE} s): the process closes its region, deregisters it from the grid and exits."
  # shellcheck disable=SC2086
  $COMPOSE stop --timeout "$GRACE" $OFFLINE || true
else
  echo "$OFFLINE is not running: left as it is."
fi

if running $CRASHED; then
  echo "Killing $CRASHED (SIGKILL): the process gets no chance to close anything."
  # shellcheck disable=SC2086
  $COMPOSE kill -s SIGKILL $CRASHED || true
else
  echo "$CRASHED is not running: left as it is."
fi

echo "After:"
echo "  $OFFLINE: $(state $OFFLINE)   (a clean stop exits 0)"
echo "  $CRASHED: $(state $CRASHED)   (a SIGKILL exits 137)"
probe "database rows after"

for service in $OFFLINE $CRASHED; do
  if running $service; then
    echo "$service is still running." >&2
    status=1
  fi
done

if [ $status -eq 0 ]; then
  echo "$OFFLINE is offline and $CRASHED is crashed. Bring them back with: $COMPOSE up -d --wait $OFFLINE $CRASHED"
fi

exit $status
