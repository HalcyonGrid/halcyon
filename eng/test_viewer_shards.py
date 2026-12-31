"""Tests of the viewer test shard runner's planning and totals check: `mise run test:viewer:runner`, or
`python3 -m unittest discover -s eng -p 'test_viewer_shards.py'`. They start no dotnet process and need no Docker."""

import json
import os
import tempfile
import unittest

import viewer_shards as shards

NS = "Halcyon.IntegrationTests.Viewer."


def listing(*names):
    return "The following Tests are available:\n" + "".join("    " + NS + n + "\n" for n in names)


class ListingTests(unittest.TestCase):
    def test_fixtures_are_counted_from_the_listed_names(self):
        counts = shards.parse_listing(listing("AisTests.A", "AisTests.B(1)", "AisTests.B(2.5)", "GroupTests.C"))
        self.assertEqual({NS + "AisTests": 3, NS + "GroupTests": 1}, counts)

    def test_the_banner_lines_are_not_tests(self):
        self.assertEqual({}, shards.parse_listing("Test run for x.dll (.NETCoreApp,Version=v11.0)\nThe following Tests are available:\n"))

    def test_a_dot_inside_an_argument_does_not_move_the_fixture(self):
        self.assertEqual(NS + "AisTests", shards.fixture_of(NS + "AisTests.A(\"x.y.z\")"))


class SeparateFixturesTests(unittest.TestCase):
    def test_the_earlier_release_crossing_fixtures_are_left_to_their_own_gate(self):
        listed = {"Halcyon.ViewerTests.CrossingPreviousWestTests": 26, "Halcyon.ViewerTests.CrossingPreviousNorthTests": 26,
                  "Halcyon.ViewerTests.CrossingPreviousSouthTests": 26, "Halcyon.ViewerTests.ChatTests": 4}
        self.assertEqual(shards.without_separate(listed), {"Halcyon.ViewerTests.ChatTests": 4})


class PlanTests(unittest.TestCase):
    def test_every_fixture_lands_in_exactly_one_shard(self):
        fixtures = {NS + c: 1 for c in "ABCDEFGHIJ"}
        weights = {c: float(i + 1) for i, c in enumerate("ABCDEFGHIJ")}
        planned = shards.plan(fixtures, weights, 4)
        flat = sorted(f for group in planned for f in group)
        self.assertEqual(sorted(fixtures), flat)

    def test_the_heaviest_fixtures_are_spread_out(self):
        fixtures = {NS + c: 1 for c in "ABCD"}
        planned = shards.plan(fixtures, {"A": 100.0, "B": 100.0, "C": 1.0, "D": 1.0}, 2)
        for group in planned:
            self.assertEqual(1, len([f for f in group if f in (NS + "A", NS + "B")]))

    def test_a_fixture_that_is_not_in_the_weights_file_still_runs(self):
        fixtures = {NS + "Known": 1, NS + "AlsoKnown": 1, NS + "Brand_new": 2}
        planned = shards.plan(fixtures, {"Known": 10.0, "AlsoKnown": 30.0}, 2)
        self.assertIn(NS + "Brand_new", [f for group in planned for f in group])

    def test_a_fixture_that_is_not_in_the_weights_file_gets_the_median_weight(self):
        fixtures = {NS + "Heavy": 1, NS + "Light": 1, NS + "Mid": 1, NS + "New": 1}
        planned = shards.plan(fixtures, {"Heavy": 100.0, "Mid": 20.0, "Light": 1.0}, 2)
        # Median 20: Heavy (100) alone against Mid + New + Light (41).
        self.assertEqual([NS + "Heavy"], [g for g in planned if NS + "Heavy" in g][0])

    def test_no_weights_at_all_still_divides_the_fixtures(self):
        fixtures = {NS + c: 1 for c in "ABCDE"}
        planned = shards.plan(fixtures, {}, 2)
        self.assertEqual(sorted(fixtures), sorted(f for g in planned for f in g))
        self.assertLessEqual(abs(len(planned[0]) - len(planned[1])), 1)

    def test_the_tls_fixtures_stay_in_one_shard(self):
        fixtures = {NS + "TlsViewerTests": 2, NS + "TlsLoadMeasurementTests": 1}
        fixtures.update({NS + c: 1 for c in "ABCDEF"})
        weights = {"TlsViewerTests": 5.0, "TlsLoadMeasurementTests": 5.0}
        weights.update({c: 100.0 for c in "ABCDEF"})
        for count in (2, 3, 4):
            planned = shards.plan(fixtures, weights, count)
            holders = [i for i, g in enumerate(planned) if NS + "TlsViewerTests" in g or NS + "TlsLoadMeasurementTests" in g]
            self.assertEqual(1, len(holders), "shards: %d" % count)

    def test_a_plan_is_repeatable(self):
        fixtures = {NS + c: 1 for c in "ABCDEFG"}
        weights = {c: float(1 + i % 3) for i, c in enumerate("ABCDEFG")}
        self.assertEqual(shards.plan(fixtures, weights, 3), shards.plan(dict(fixtures), dict(weights), 3))

    def test_more_shards_than_fixtures_leaves_empty_shards(self):
        planned = shards.plan({NS + "A": 1}, {}, 3)
        self.assertEqual(1, sum(len(g) for g in planned))

    def test_the_filter_names_each_fixture_with_a_trailing_dot(self):
        self.assertEqual("FullyQualifiedName~X.GroupTests.|FullyQualifiedName~X.AisTests.", shards.build_filter(["X.GroupTests", "X.AisTests"]))


class DefaultsTests(unittest.TestCase):
    def test_the_default_is_a_core_per_eight_to_at_most_four(self):
        self.assertEqual(4, shards.default_shards(32))
        self.assertEqual(4, shards.default_shards(64))
        self.assertEqual(2, shards.default_shards(16))
        self.assertEqual(1, shards.default_shards(8))
        self.assertEqual(1, shards.default_shards(4))
        self.assertEqual(1, shards.default_shards(None))


class TotalsTests(unittest.TestCase):
    def test_matching_counts_are_clean(self):
        self.assertEqual([], shards.check_totals({NS + "A": 3, NS + "B": 1}, {NS + "A": 3, NS + "B": 1}))

    def test_a_shard_that_dropped_a_fixture_fails_the_check(self):
        problems = shards.check_totals({NS + "A": 3, NS + "B": 1}, {NS + "A": 3})
        self.assertIn("B: 1 tests listed, 0 ran", problems)
        self.assertIn("in all: 4 tests listed, 3 ran", problems)

    def test_a_fixture_that_ran_twice_or_was_not_listed_fails_the_check(self):
        self.assertTrue(shards.check_totals({NS + "A": 1}, {NS + "A": 2}))
        self.assertTrue(shards.check_totals({NS + "A": 1}, {NS + "A": 1, NS + "Surprise": 1}))


TRX = """<?xml version="1.0" encoding="UTF-8"?>
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Results>
    <UnitTestResult testId="1" testName="One" outcome="Passed" duration="00:00:01.5000000" />
    <UnitTestResult testId="2" testName="Two" outcome="Failed" duration="00:01:00.0000000" />
    <UnitTestResult testId="3" testName="Three" outcome="Passed" duration="00:00:02.0000000" />
  </Results>
  <TestDefinitions>
    <UnitTest id="1"><TestMethod className="Halcyon.IntegrationTests.Viewer.AisTests" name="One" /></UnitTest>
    <UnitTest id="2"><TestMethod className="Halcyon.IntegrationTests.Viewer.AisTests" name="Two" /></UnitTest>
    <UnitTest id="3"><TestMethod className="Halcyon.IntegrationTests.Viewer.GroupTests" name="Three" /></UnitTest>
  </TestDefinitions>
  <ResultSummary outcome="Failed"><Counters total="3" executed="3" passed="2" failed="1" />
  </ResultSummary>
</TestRun>
"""


class ResultsTests(unittest.TestCase):
    def test_a_results_file_is_read_per_fixture(self):
        with tempfile.TemporaryDirectory() as folder:
            path = os.path.join(folder, "r.trx")
            with open(path, "w", encoding="utf-8") as handle:
                handle.write(TRX)
            counts, total, failed, seconds = shards.parse_trx(path)
        self.assertEqual({NS + "AisTests": 2, NS + "GroupTests": 1}, counts)
        self.assertEqual(3, total)
        self.assertEqual(["Two"], failed)
        self.assertAlmostEqual(61.5, seconds[NS + "AisTests"])

    def test_the_weights_are_refreshed_from_a_results_folder(self):
        with tempfile.TemporaryDirectory() as folder:
            os.makedirs(os.path.join(folder, "shard-0"))
            with open(os.path.join(folder, "shard-0", "shard-0.trx"), "w", encoding="utf-8") as handle:
                handle.write(TRX)
            with open(os.path.join(folder, "shard-0", "timings.txt"), "w", encoding="utf-8") as handle:
                handle.write("Fixture timings in seconds: tests, set-up, test bodies\n  AisTests      2      4.5     61.5\n")
            target = os.path.join(folder, "weights.json")
            shards.update_weights(folder, target)
            with open(target, encoding="utf-8") as handle:
                data = json.load(handle)
            self.assertEqual({"setup": 4.5, "body": 61.5}, data["seconds"]["AisTests"])
            self.assertEqual(66.0, shards.load_weights(target)["AisTests"])
            self.assertEqual(2.0, shards.load_weights(target)["GroupTests"])

    def test_a_missing_weights_file_is_no_weights(self):
        self.assertEqual({}, shards.load_weights("/nonexistent/weights.json"))


if __name__ == "__main__":
    unittest.main()
