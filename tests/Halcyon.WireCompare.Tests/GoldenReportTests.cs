using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// A whole report for a small pair of synthetic signatures, held byte for byte: the strings of the Phases table (same, tolerable difference, difference, not comparable), of each section's heading and of every
    /// fixed sentence are the report's contract, and nothing but a change of them may change this text. It is the test that sees a verdict mapped to another.
    /// </summary>
    [TestFixture]
    public class GoldenReportTests
    {
        /// <summary>Four phases: one the same on both sides, one with a tolerable difference (a count of 3 against 4), one with a difference (a message on one side only) and one empty on both.</summary>
        internal static (Sig a, Sig b) Pair()
        {
            Sig a = new Sig(scenario: "golden", viewer: "viewer-a", tres: 10);
            Sig b = new Sig(grid: "sl", scenario: "golden", viewer: "viewer-a", tres: 10);
            foreach (Sig s in new[] { a, b })
            {
                s.Mark(0, "p-same");
                Run(s, "ObjectProperties", 12, 10, 50, 0);
                s.Mark(1000, "p-tol");
            }

            Run(a, "ChatFromSimulator", 3, 1010, 100, 100);
            Run(b, "ChatFromSimulator", 4, 1010, 100, 100);
            foreach (Sig s in new[] { a, b })
                s.Mark(2000, "p-diff");
            Run(a, "AlertMessage", 2, 2010, 100, 200);
            foreach (Sig s in new[] { a, b })
            {
                s.Mark(3000, "p-empty");
                s.Mark(4000, "end");
            }

            return (a, b);
        }

        /// <summary><paramref name="count"/> inbound packets of one message, each with a sequence number of its own.</summary>
        private static void Run(Sig s, string name, int count, double startMs, double gapMs, long firstSeq)
        {
            for (int i = 0; i < count; i++)
                s.Pkt(startMs + i * gapMs, "in", name, 60, firstSeq + i);
        }

        [Test]
        public void The_report_of_a_small_pair_is_what_it_is_to_the_byte()
        {
            (Sig a, Sig b) = Pair();
            string report = Cmp.Run(a, b).Report;
            Assert.That(report, Is.EqualTo(Golden));
        }

        private const string Golden = """
# halcyon-wire comparison

Verdict: difference

2 tolerable, 2 differences, 0 not comparable.

Scenario: golden

this report is not safe to share: A is not a share-safe signature: the sizes, block counts, object lists and fields that fingerprint a region are in it, and this report carries what it holds of them.
this report is not safe to share: B is not a share-safe signature: the sizes, block counts, object lists and fields that fingerprint a region are in it, and this report carries what it holds of them.

## Runs

| | A | B |
| --- | --- | --- |
| grid | halcyon | sl |
| scenario | golden | golden |
| run | 1 | 1 |
| viewer build | viewer-a | viewer-a |
| Halcyon commit | abc1234 | none |
| tool | halcyon-wire | halcyon-wire |
| schema | 3 | 3 |
| share-safe | no | no |
| time resolution | 10 ms | 10 ms |
| packets | 17 | 16 |
| skipped | 0 | 0 |
| fragments | 0 | 0 |
| decode failures | 0 | 0 |
| other circuits | 0 | 0 |
| other traffic | 0 | 0 |
| over the packet limit | 0 | 0 |

## Warnings

- time resolution: A 10 ms, B 10 ms. Every timing tolerance is widened by 10 ms.

## Round trip

The viewer's own measure of the round trip to the region: a reliable packet it sent, to the first packet that acknowledges it, over the whole run. Every timing below is to be read beside it.

| | A | B |
| --- | --- | --- |
| median | none | none |
| 95th percentile | none | none |
| acknowledgements | 0 | 0 |

Each side's median is taken off its response times (the server time is compared, never below zero), except a time that never left the viewer. The difference of the two medians, 0.0 ms (at most 1000 ms), is added to the tolerance of the first occurrence of a message that arrives: it is the network's, not the grid's.

## Phases

| phase | A packets | B packets | A seconds | B seconds | verdict |
| --- | --- | --- | --- | --- | --- |
| (start) | 0 | 0 | 0.000 | 0.000 | not comparable |
| p-same | 12 | 12 | 1.000 | 1.000 | same |
| p-tol | 3 | 4 | 1.000 | 1.000 | tolerable difference |
| p-diff | 2 | 0 | 1.000 | 1.000 | difference |
| p-empty | 0 | 0 | 1.000 | 1.000 | not comparable |
| end | 0 | 0 | 0.000 | 0.000 | not comparable |
| (run) | 17 | 16 | 4.000 | 4.000 | difference |

## Phase p-tol: tolerable difference

### Messages: tolerable difference

1 comparison(s) were the same and are not listed.

| What | A | B | Verdict | Note |
| --- | --- | --- | --- | --- |
| ChatFromSimulator (in) | 3 | 4 | tolerable difference | count |

## Phase p-diff: difference

### Messages: difference

| What | A | B | Verdict | Note |
| --- | --- | --- | --- | --- |
| AlertMessage (in) | 2 | 0 | difference | only on A |

## Phase (run): difference

### Messages: difference

3 comparison(s) were the same and are not listed.

| What | A | B | Verdict | Note |
| --- | --- | --- | --- | --- |
| AlertMessage (in) | 2 | 0 | difference | only on A |
| ChatFromSimulator (in) | 3 | 4 | tolerable difference | count |

## Classification

Each difference is a lead, not a verdict on the code. The owner classes it: by design (cite the ADR), viewer behaviour (the same on both grids, or explained by the viewer's own record), network (explained by the round trip above), or candidate defect (read the code that produced it; the standing rule decides).

The thresholds that turn a number into "same", "tolerable difference" or "difference" are in docs/wire-comparison.md, "The thresholds".
""" + "\n";
    }
}
