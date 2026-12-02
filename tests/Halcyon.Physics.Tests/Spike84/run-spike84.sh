#!/usr/bin/env bash
# Runs one Spike84 test once per size, kind and physicality, each in its own test process, so that a native
# crash (or a hang) of one size is recorded and does not hide the others.
#
#   run-spike84.sh <fixture> <test> "<sizes>" "<kinds>" "<phys>"
#   e.g.  run-spike84.sh Item1Build BuildCost "32 128 1000" "box hollow" "0 1"
#
# Run it from the repository root, after a Release build of the test project:
#   mise exec -- dotnet build tests/Halcyon.Physics.Tests -c Release
# Environment: SPIKE84_CONFIG (Release by default; timings are only meaningful in Release), SPIKE84_OUT (result file, appended; default /tmp/spike84.txt), SPIKE84_TIMEOUT (seconds per process,
# default 1800), SPIKE84_LOGS (directory for each process's console output), and anything else a test reads
# (SPIKE84_REPS, SPIKE84_VARIANTS, ...).
set -u
fixture=$1; test=$2; sizes=$3; kinds=$4; phys=$5
out=${SPIKE84_OUT:-/tmp/spike84.txt}
logs=${SPIKE84_LOGS:-/tmp/spike84-logs}
timeout_s=${SPIKE84_TIMEOUT:-1800}
config=${SPIKE84_CONFIG:-Release}
mkdir -p "$logs"
# Fully optimised managed code from the first call: with tiered compilation a short process can spend a whole measurement
# in the unoptimised tier (the same loop timed 4 times slower in one process than another).
export DOTNET_TieredCompilation=0
export SPIKE84_OUT="$out"
for kind in $kinds; do
  for p in $phys; do
    for n in $sizes; do
      log="$logs/$fixture-$test-$kind-p$p-n$n.log"
      SPIKE84_N=$n SPIKE84_KIND=$kind SPIKE84_PHYS=$p \
        timeout --signal=KILL "$timeout_s" mise exec -- dotnet test tests/Halcyon.Physics.Tests/Halcyon.Physics.Tests.csproj -c "$config" --no-build \
        --filter "FullyQualifiedName~Spike84.$fixture&Name=$test&Category=Spike84" > "$log" 2>&1
      code=$?
      echo "EXIT code=$code fixture=$fixture test=$test n=$n kind=$kind phys=$p log=$log" | tee -a "$out"
    done
  done
done
