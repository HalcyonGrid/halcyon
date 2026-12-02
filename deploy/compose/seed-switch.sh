# Sourced (". deploy/compose/seed-switch.sh") by the mise tasks that start the Compose test grid: decides whether the grid comes with the seed world.
#
#   HALCYON_SEED=0 (or false, no, off)  an empty grid: nothing is built and the variable is left unset
#   anything else, or not set           the seed world: `mise run seed:build` runs, HALCYON_SEED is set to 1 and HALCYON_SEED_DIR to artifacts/seed
#
# compose.yaml gives each region `[Startup] seed_oar` only when HALCYON_SEED is set and not empty, so `docker compose up` run by hand starts an empty grid.

case "${HALCYON_SEED:-1}" in
  0|false|no|off)
    unset HALCYON_SEED HALCYON_SEED_DIR
    echo "Starting an empty grid: no seed world (HALCYON_SEED is off)."
    ;;
  *)
    mise run seed:build || exit 1
    export HALCYON_SEED=1
    export HALCYON_SEED_DIR="$PWD/artifacts/seed"
    ;;
esac
