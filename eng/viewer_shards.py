#!/usr/bin/env python3
"""Run the headless viewer tests (tests/Halcyon.ViewerTests) as several dotnet test processes at once.

Each shard is its own `dotnet test --no-build` process with a share of the fixtures: its own MySQL container, its own grid and
regions, every port picked free at run time, so the shards cannot disturb one another (docs/developing.md, "The headless viewer
tests, in shards"). The runner

  * lists the tests (`dotnet test --list-tests`) so that a fixture added later is never left out,
  * divides the fixtures by the committed weights (tests/Halcyon.ViewerTests/shard-weights.json: seconds per fixture; a fixture that
    is not in the file gets the median weight),
  * starts the shards, each with its own results directory and its own timing report,
  * and FAILS when the tests the shards ran do not add up to the tests that were listed (per fixture), or when any shard failed.

    mise run test:viewer                       # HALCYON_VIEWER_SHARDS shards, default min(4, cores / 8)
    HALCYON_VIEWER_SHARDS=1 mise run test:viewer   # one process, the whole assembly: today's serial run
    python3 eng/viewer_shards.py --update-weights artifacts/viewer-tests/<run>   # refresh the weights from a finished run

Standard library only.
"""

import argparse
import json
import os
import re
import statistics
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PROJECT = os.path.join("tests", "Halcyon.ViewerTests", "Halcyon.ViewerTests.csproj")
WEIGHTS_FILE = os.path.join(ROOT, "tests", "Halcyon.ViewerTests", "shard-weights.json")

# Fixtures that must run in the same shard, by class name without the namespace. The TLS fixtures start Caddy on the host network, whose
# admin address is one per host: two of them at once would collide.
PINNED_TOGETHER = [("TlsViewerTests", "TlsLoadMeasurementTests")]

# [Explicit] tests, by fixture class name: listed, but never run by a filter (TlsLoadMeasurementTests: a measurement of minutes). When one
# is added, add it here: until then the totals check fails for its fixture with "N tests listed, N - 1 ran".
EXPLICIT_TESTS = {"TlsLoadMeasurementTests": 1, "CrossingSmoothnessFlightTests": 1, "CrossingSmoothnessTargetsTests": 3, "CrossingPlatformTests": 26, "CrossingSmoothnessStandingTests": 1,
                  "CrossingHeldBackViewerTests": 2, "CrossingOwnVelocityTests": 3}

# Fixtures that are a release gate of their own and are not run by `mise run test:viewer` unless named with --only: the crossing
# harness against regions of earlier releases (category CrossingPrevious, docs/crossings.md) fetches those releases from GitHub and
# measures, so it runs on a quiet machine with `dotnet test tests/Halcyon.ViewerTests --filter Category=CrossingPrevious`.
SEPARATE_FIXTURES = ("CrossingPreviousWestTests", "CrossingPreviousNorthTests", "CrossingPreviousSouthTests")


def without_separate(fixtures):
    """The listed fixtures less the ones that are a gate of their own (SEPARATE_FIXTURES)."""
    return {f: count for f, count in fixtures.items() if short_name(f) not in SEPARATE_FIXTURES}

TRX_NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
TIMING_LINE = re.compile(r"^\s+(\S+)\s+(\d+)\s+(\d+\.\d)\s+(\d+\.\d)\s*$")


def default_shards(cores):
    """min(4, cores / 8), and at least 1: the shards' timing tests need CPU headroom."""
    return max(1, min(4, (cores or 1) // 8))


def short_name(fixture):
    return fixture.rsplit(".", 1)[-1]


def fixture_of(test_name):
    """The fixture class of a listed full test name: 'Ns.Class.Method(args)' gives 'Ns.Class'."""
    return test_name.split("(", 1)[0].rsplit(".", 1)[0]


def parse_listing(text):
    """The tests `dotnet test --list-tests -- NUnit.DisplayName=FullName` prints, as {fixture: number of tests}."""
    counts = {}
    for line in text.splitlines():
        if line.startswith("    ") and line.strip() and "." in line:
            fixture = fixture_of(line.strip())
            counts[fixture] = counts.get(fixture, 0) + 1
    return counts


def load_weights(path=WEIGHTS_FILE):
    """{short fixture name: seconds (set-up plus bodies)}; an empty dictionary when the file is not there."""
    try:
        with open(path, encoding="utf-8") as handle:
            data = json.load(handle)
    except FileNotFoundError:
        return {}
    return {name: float(entry["setup"]) + float(entry["body"]) for name, entry in data["seconds"].items()}


def plan(fixtures, weights, shards):
    """Divide the fixtures between the shards: the heaviest item first into the lightest shard.

    `fixtures` is {fixture: test count}. A fixture without a weight gets the median of the others' (1 when none has one).
    Pinned fixtures are one item. Returns a list of `shards` lists of fixture names (some may be empty when there are fewer items than
    shards); the order inside a shard is the name order, so a plan is repeatable.
    """
    known = [weights[short_name(f)] for f in fixtures if short_name(f) in weights]
    fallback = statistics.median(known) if known else 1.0

    def weight_of(fixture):
        return weights.get(short_name(fixture), fallback)

    items = []
    placed = set()
    for group in PINNED_TOGETHER:
        members = [f for f in fixtures if short_name(f) in group]
        if members:
            items.append((sum(weight_of(m) for m in members), sorted(members)))
            placed.update(members)
    for fixture in fixtures:
        if fixture not in placed:
            items.append((weight_of(fixture), [fixture]))

    items.sort(key=lambda item: (-item[0], item[1][0]))
    loads = [0.0] * shards
    result = [[] for _ in range(shards)]
    for weight, members in items:
        lightest = min(range(shards), key=lambda i: (loads[i], i))
        loads[lightest] += weight
        result[lightest].extend(members)
    return [sorted(members) for members in result]


def build_filter(fixtures):
    """A VSTest filter for a list of fixtures: the trailing dot makes `GroupTests` not also select `BigGroupTests...`."""
    return "|".join("FullyQualifiedName~" + fixture + "." for fixture in fixtures)


def parse_trx(path):
    """What a results file says: ({fixture: number of tests}, total, failed names, {fixture: seconds of bodies})."""
    root = ET.parse(path).getroot()
    classes = {}
    for unit in root.findall(".//t:TestDefinitions/t:UnitTest", TRX_NS):
        method = unit.find("t:TestMethod", TRX_NS)
        if method is not None:
            classes[unit.get("id")] = method.get("className")

    counts = {}
    seconds = {}
    failed = []
    for result in root.findall(".//t:Results/t:UnitTestResult", TRX_NS):
        fixture = classes.get(result.get("testId"), "?")
        counts[fixture] = counts.get(fixture, 0) + 1
        seconds[fixture] = seconds.get(fixture, 0.0) + _duration(result.get("duration"))
        if result.get("outcome") == "Failed":
            failed.append(result.get("testName"))

    counters = root.find(".//t:ResultSummary/t:Counters", TRX_NS)
    total = int(counters.get("total")) if counters is not None else sum(counts.values())
    return counts, total, failed, seconds


def _duration(text):
    if not text:
        return 0.0
    hours, minutes, seconds = text.split(":")
    return int(hours) * 3600 + int(minutes) * 60 + float(seconds)


def check_totals(expected, ran):
    """The problems, as text, between the tests that were listed for the shards and the tests they ran ({fixture: count} each).

    `expected` is the listing of every shard added together (or of one shard); an empty result means they match.
    """
    problems = []
    for fixture in sorted(set(expected) | set(ran)):
        want = expected.get(fixture, 0)
        got = ran.get(fixture, 0)
        if want != got:
            problems.append("%s: %d tests listed, %d ran" % (short_name(fixture), want, got))
    wanted_total = sum(expected.values())
    ran_total = sum(ran.values())
    if wanted_total != ran_total:
        problems.append("in all: %d tests listed, %d ran" % (wanted_total, ran_total))
    return problems


def read_timing_setups(path):
    """{short fixture name: set-up seconds} from a timing report (tests/Halcyon.ViewerTests/TestTimings.cs)."""
    setups = {}
    try:
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                match = TIMING_LINE.match(line)
                if match:
                    setups[match.group(1)] = float(match.group(3))
    except FileNotFoundError:
        pass
    return setups


def update_weights(results_dir, path=WEIGHTS_FILE):
    """Rewrite the weights file from a finished run's results directory (every shard's trx and timing report in it)."""
    bodies = {}
    setups = {}
    for folder, _, files in os.walk(results_dir):
        for name in files:
            full = os.path.join(folder, name)
            if name.endswith(".trx"):
                for fixture, seconds in parse_trx(full)[3].items():
                    bodies[short_name(fixture)] = bodies.get(short_name(fixture), 0.0) + seconds
            elif name == "timings.txt":
                setups.update(read_timing_setups(full))
    if not bodies:
        raise SystemExit("no results (*.trx) under " + results_dir)

    data = {"seconds": {name: {"setup": round(setups.get(name, 0.0), 1), "body": round(bodies[name], 1)} for name in sorted(bodies)}}
    with open(path, "w", encoding="utf-8", newline="\n") as handle:
        json.dump(data, handle, indent=1, sort_keys=True)
        handle.write("\n")
    print("wrote %s: %d fixtures" % (os.path.relpath(path, ROOT), len(bodies)))


def run(args):
    shards = args.shards
    if shards is None:
        text = os.environ.get("HALCYON_VIEWER_SHARDS")
        shards = int(text) if text else default_shards(os.cpu_count())
    if shards < 1:
        raise SystemExit("the shard count must be at least 1")

    dotnet = os.environ.get("DOTNET", "dotnet")
    base = [dotnet, "test", PROJECT, "--no-build", "-c", args.configuration]

    try:
        listing = subprocess.run(base + ["--list-tests", "--", "NUnit.DisplayName=FullName"], cwd=ROOT, capture_output=True, text=True)
    except FileNotFoundError:
        raise SystemExit("%s is not on the path: run this through mise (`mise run test:viewer`, or `mise exec -- python3 eng/viewer_shards.py`)" % dotnet)
    fixtures = parse_listing(listing.stdout)
    if listing.returncode != 0 or not fixtures:
        sys.stdout.write(listing.stdout + listing.stderr)
        raise SystemExit("could not list the viewer tests: is the project built (dotnet build %s)?" % PROJECT)
    if args.only:
        wanted = set(args.only.split(","))
        unknown = wanted - {short_name(f) for f in fixtures}
        if unknown:
            raise SystemExit("no such fixture: " + ", ".join(sorted(unknown)))
        fixtures = {f: count for f, count in fixtures.items() if short_name(f) in wanted}
    else:
        fixtures = without_separate(fixtures)
    shards = min(shards, len(fixtures))

    # An [Explicit] test is listed, but a filter that names only its class does not run it and the results do not have it: those tests
    # are taken out of what is expected. (The listing does not say which tests are explicit; a new one shows as "listed, 0 ran".)
    selectable = dict(fixtures)
    explicit = {}
    for fixture in fixtures:
        count = min(EXPLICIT_TESTS.get(short_name(fixture), 0), fixtures[fixture])
        if count:
            selectable[fixture] -= count
            explicit[fixture] = count

    groups = plan(fixtures, load_weights(), shards) if shards > 1 else [sorted(fixtures)]
    stamp = time.strftime("%Y%m%d-%H%M%S")
    results = args.results_dir or os.path.join(ROOT, "artifacts", "viewer-tests", stamp)
    print("viewer tests: %d tests in %d fixtures, %d shard(s), results in %s" % (sum(selectable.values()), len(fixtures), shards, results))
    if explicit:
        print("explicit tests, not run: " + ", ".join("%s (%d)" % (short_name(f), n) for f, n in sorted(explicit.items())))

    environment = dict(os.environ)
    environment["HALCYON_TEST_TIMINGS"] = "1"
    if shards > 1 and environment.pop("HALCYON_TEST_REUSE_DB", None):
        # Several processes would race to create the one reused container; each shard has its own, removed when it ends.
        print("HALCYON_TEST_REUSE_DB ignored: shards each start their own MySQL container")

    started = time.time()
    processes = []
    try:
        for index, group in enumerate(groups):
            folder = os.path.join(results, "shard-%d" % index)
            os.makedirs(folder, exist_ok=True)
            command = list(base)
            # What a shard runs: its fixtures, always by a filter, even for one shard. (--simulate-dropped is the test of the totals
            # check: the shard is told one fixture less.)
            run_group = [f for f in group if short_name(f) != args.simulate_dropped]
            if not run_group:
                # An empty filter would select every test.
                print("shard %d: nothing to run, not started" % index)
                continue
            command += ["--filter", build_filter(run_group)]
            command += ["--logger", "trx;LogFileName=shard-%d.trx" % index, "--results-directory", folder]
            shard_environment = dict(environment)
            shard_environment["HALCYON_TEST_TIMINGS_FILE"] = os.path.join(folder, "timings.txt")
            log = open(os.path.join(folder, "output.log"), "w", encoding="utf-8")
            processes.append((index, group, folder, log, subprocess.Popen(command, cwd=ROOT, env=shard_environment, stdout=log, stderr=subprocess.STDOUT)))
            print("shard %d: %d fixtures, %d tests, started" % (index, len(group), sum(selectable.get(f, 0) for f in group)))

        exits = {}
        pending = {index for index, *_ in processes}
        while pending:
            for index, group, folder, log, process in processes:
                if index in pending and process.poll() is not None:
                    pending.discard(index)
                    exits[index] = process.returncode
                    print("shard %d: exit %d after %d s" % (index, process.returncode, time.time() - started))
            time.sleep(2)
    finally:
        for _, _, _, log, process in processes:
            if process.poll() is None:
                process.terminate()
            log.close()

    wall = time.time() - started
    ran = {}
    failed = []
    problems = []
    for index, group, folder, log, process in processes:
        trx = os.path.join(folder, "shard-%d.trx" % index)
        if not os.path.exists(trx):
            problems.append("shard %d wrote no results file (see %s)" % (index, os.path.join(folder, "output.log")))
            continue
        counts, total, shard_failed, _ = parse_trx(trx)
        for fixture, count in counts.items():
            ran[fixture] = ran.get(fixture, 0) + count
        failed += ["shard %d: %s" % (index, name) for name in shard_failed]
        print("shard %d: %d tests, %d failed" % (index, total, len(shard_failed)))

    problems += check_totals(selectable, ran)
    print("")
    print("all shards: %d tests listed, %d ran, %d failed, %d s wall" % (sum(selectable.values()), sum(ran.values()), len(failed), wall))
    for name in failed:
        print("FAILED " + name)
    for problem in problems:
        print("TOTALS " + problem)
    for index, code in sorted(exits.items()):
        if code != 0 and not any(f.startswith("shard %d:" % index) for f in failed):
            print("shard %d exited with %d but failed no test: see %s" % (index, code, os.path.join(results, "shard-%d" % index, "output.log")))

    if args.update_weights_after:
        update_weights(results)
    return 1 if failed or problems or any(code != 0 for code in exits.values()) else 0


def main(argv):
    sys.stdout.reconfigure(line_buffering=True)
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--shards", type=int, help="the number of shards (default HALCYON_VIEWER_SHARDS, else min(4, cores / 8))")
    parser.add_argument("--configuration", "-c", default="Debug")
    parser.add_argument("--results-dir", help="default artifacts/viewer-tests/<time>")
    parser.add_argument("--only", metavar="FIXTURES", help="comma separated fixture class names (no namespace): run only these, still divided into shards")
    parser.add_argument("--update-weights", metavar="RESULTS_DIR", help="rewrite the weights file from a finished run's results and exit")
    parser.add_argument("--update-weights-after", action="store_true", help="rewrite the weights file from this run when it ends")
    parser.add_argument("--simulate-dropped", metavar="FIXTURE", help="test hook: leave this fixture out of its shard's filter, so that the totals check has to fail")
    args = parser.parse_args(argv)
    if args.update_weights:
        update_weights(args.update_weights)
        return 0
    return run(args)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
