using System.Collections.Generic;
using System.Linq;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llList2ListSlice</c>, <c>llListFindStrided</c>, <c>llListFindListNext</c> and <c>llListSortStrided</c> (the LSL gap check, docs/lsl-coverage.md), through the real compiler and VM: every example
    /// the wiki gives, the edge cases it names (a negative index, an exclusion range, an empty test list, a stride that does not divide the list), and hostile numbers that must not loop.
    /// </summary>
    [TestFixture]
    public class LslGapListFunctionTests : LslGapFixture
    {
        private const string Seven = "list l = [0, 1, 2, 3, 4, 5, 6];";

        private object[] Ints(object list)
        {
            return ((LSLList)list).Data;
        }

        private object[] Results(string source)
        {
            // A function that looped by a hostile number would not come back: no script here may take long.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            object[] globals = Run(source).ScriptState.Globals;
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(10000), "the script took too long");
            return globals;
        }

        [Test]
        public void TheCallsCompileWithTheirSignaturesAndRunWithNoDelay()
        {
            Assert.That(Compiles("default { state_entry() { list a = llList2ListSlice([1], 0, -1, 1, 0); integer b = llListFindStrided([1], [1], 0, -1, 1); integer c = llListFindListNext([1], [1], 0); list d = llListSortStrided([1], 1, 0, 1); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { integer a = llList2ListSlice([1], 0, -1, 1, 0); } }"), Is.False, "llList2ListSlice returns a list");
            Assert.That(Compiles("default { state_entry() { llList2ListSlice([1], 0, -1, 1); } }"), Is.False, "five arguments");
            Assert.That(Compiles("default { state_entry() { list a = llListFindStrided([1], [1], 0, -1, 1); } }"), Is.False, "llListFindStrided returns an integer");
            Assert.That(Compiles("default { state_entry() { llListFindListNext([1], [1]); } }"), Is.False, "three arguments");
            Assert.That(Compiles("default { state_entry() { llListSortStrided([1], 1, 0); } }"), Is.False, "four arguments");

            Run("default { state_entry() { llList2ListSlice([1], 0, -1, 1, 0); llListFindStrided([1], [1], 0, -1, 1); llListFindListNext([1], [1], 0); llListSortStrided([1], 1, 0, 1); } }");
            Assert.That(Delays, Is.Empty, "the wiki lists no forced delay for any of the four");
        }

        // ---- llList2ListSlice: the wiki's examples

        [Test]
        public void LlList2ListSliceTakesTheSliceOfEachStride()
        {
            object[] g = Results(Seven + " list a; list b; list c; default { state_entry() { a = llList2ListSlice(l, 0, -1, 3, 0); b = llList2ListSlice(l, 0, -1, 3, 1); c = llList2ListSlice(l, 1, -1, 3, 1); } }");
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { 0, 3, 6 }));
            Assert.That(Ints(g[2]), Is.EqualTo(new object[] { 1, 4 }));
            Assert.That(Ints(g[3]), Is.EqualTo(new object[] { 2, 5 }));
        }

        [Test]
        public void LlList2ListSliceCountsANegativeSliceIndexFromTheEndOfTheStride()
        {
            object[] g = Results(Seven + " list a; list b; default { state_entry() { a = llList2ListSlice(l, 2, -1, 3, -1); b = llList2ListSlice(l, 0, -1, 3, -3); } }");
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { 4 }), "the last stride, [5, 6], has no third entry");
            Assert.That(Ints(g[2]), Is.EqualTo(new object[] { 0, 3, 6 }), "-3 of a stride of 3 is its first");
        }

        [Test]
        public void LlList2ListSliceWithStartAfterEndIsAnExclusionRange()
        {
            object[] g = Results(Seven + " list a; default { state_entry() { a = llList2ListSlice(l, 4, 2, 1, 0); } }");
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { 0, 1, 2, 4, 5, 6 }), "index 3 is skipped");
        }

        [Test]
        public void LlList2ListSliceExclusionRangeWithAnEndBeforeTheStartOfTheListIsJustTheStartToTheEnd()
        {
            object[] g = Results(Seven + " list a; list b; default { state_entry() { a = llList2ListSlice(l, 4, -10, 1, 0); b = llList2ListSlice(l, 4, 20, 1, 0); } }");
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { 4, 5, 6 }));
            Assert.That(Ints(g[2]), Is.EqualTo(new object[] { 4, 5, 6 }), "an end past the end is the end");
        }

        [Test]
        public void LlList2ListSliceOutOfRangeIndexesAreNotAnErrorAndSelectWhatExists()
        {
            object[] g = Results(Seven + " list a; list b; list c; list d; default { state_entry() { a = llList2ListSlice(l, 0, 100, 1, 0); b = llList2ListSlice(l, 100, 200, 1, 0); c = llList2ListSlice(l, -100, -50, 1, 0); d = llList2ListSlice(l, 5, 3, 1, 0); } }");
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { 0, 1, 2, 3, 4, 5, 6 }));
            Assert.That(Ints(g[2]), Is.Empty);
            Assert.That(Ints(g[3]), Is.Empty);
            Assert.That(Ints(g[4]), Is.EqualTo(new object[] { 0, 1, 2, 3, 5, 6 }));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void LlList2ListSliceOfAStrideThatDoesNotDivideTheListGivesTheEntriesThatExist()
        {
            object[] g = Results("list l = [10, 11, 12, 13, 14]; list a; list b; default { state_entry() { a = llList2ListSlice(l, 0, -1, 2, 0); b = llList2ListSlice(l, 0, -1, 2, 1); } }");
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { 10, 12, 14 }));
            Assert.That(Ints(g[2]), Is.EqualTo(new object[] { 11, 13 }));
        }

        [Test]
        public void LlList2ListSliceTakesOnlyEntriesThatLieInsideTheRange()
        {
            // Second Life (beta grid, 63-lsl-gap case slice-0-3-3-1): the stride that starts at 3 would take entry 4, which is past the end index 3, so only entry 1 comes. (Halcyon gave 1, 4.)
            object[] g = Results(Seven + " list a; list b; list c; default { state_entry() { a = llList2ListSlice(l, 0, 3, 3, 1); b = llList2ListSlice(l, 0, 3, 3, 0); c = llList2ListSlice(l, 0, 4, 3, 1); } }");
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { 1 }));
            Assert.That(Ints(g[2]), Is.EqualTo(new object[] { 0, 3 }), "entry 3 is inside 0..3");
            Assert.That(Ints(g[3]), Is.EqualTo(new object[] { 1, 4 }), "entry 4 is inside 0..4");
        }

        [Test]
        public void LlList2ListSliceOfAStrideOfZeroIsEmptyAndOfANegativeStrideIsTheWholeList()
        {
            // Second Life (case slice-0-m1-0-0): a stride of 0 gives the empty list (Halcyon treated it as 1 and gave the whole list). A negative stride was not measured: it is still read as 1.
            object[] g = Results(Seven + " list a; list b; list c; list d; default { state_entry() { a = llList2ListSlice(l, 0, -1, 0, 0); b = llList2ListSlice(l, 0, -1, -4, 0); c = llList2ListSlice(l, 0, -1, 3, 3); d = llList2ListSlice(l, 0, -1, 3, -4); } }");
            Assert.That(Ints(g[1]), Is.Empty);
            Assert.That(Ints(g[2]), Is.EqualTo(new object[] { 0, 1, 2, 3, 4, 5, 6 }));
            Assert.That(Ints(g[3]), Is.Empty);
            Assert.That(Ints(g[4]), Is.Empty);
        }

        [Test]
        public void LlList2ListSliceOfAnEmptyListIsEmpty()
        {
            Assert.That(Ints(Results("list a; default { state_entry() { a = llList2ListSlice([], 0, -1, 2, 0); } }")[0]), Is.Empty);
        }

        [Test]
        public void LlList2ListSliceWithTheExtremeIntegersFinishesAtOnce()
        {
            object[] g = Results(Seven + @" list a; list b; list c; list d; default { state_entry() {
  a = llList2ListSlice(l, -2147483648, -1, 1, 0);
  b = llList2ListSlice(l, 0, 2147483647, 2147483647, 0);
  c = llList2ListSlice(l, -2147483648, 2147483647, 1, -2147483648);
  d = llList2ListSlice(l, 2147483647, -2147483648, -2147483648, 2147483647); } }");
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { 0, 1, 2, 3, 4, 5, 6 }));
            Assert.That(Ints(g[2]), Is.EqualTo(new object[] { 0 }));
            Assert.That(Ints(g[3]), Is.Empty);
            Assert.That(Ints(g[4]), Is.Empty);
        }

        [Test]
        public void LlList2ListSliceKeepsTheTypesOfWhatItTakes()
        {
            object[] g = Results("list a; default { state_entry() { a = llList2ListSlice([\"a\", 1, <1,2,3>, \"b\", 2, <4,5,6>], 0, -1, 3, 2); } }");
            Assert.That(Ints(g[0]), Is.EqualTo(new object[] { new Vector3(1, 2, 3), new Vector3(4, 5, 6) }));
        }

        // ---- llListFindStrided: the wiki's table

        private const string Records = "list l = [\"a\", 0, \"b\", 1, \"c\", 2, \"b\", 1];";

        [Test]
        public void LlListFindStridedFindsTheFirstMatchInsideTheRange()
        {
            object[] g = Results(Records + @" integer a; integer b; integer c; integer d; integer e; default { state_entry() {
  a = llListFindStrided(l, [""b""], 0, -1, 1);
  b = llListFindStrided(l, [""b"", 1], 2, -1, 1);
  c = llListFindStrided(l, [""b""], 3, -1, 1);
  d = llListFindStrided(l, [""b"", 1], 3, -2, 1);
  e = llListFindStrided(l, [""b"", 2], 0, -1, 1); } }");
            Assert.That(g.Skip(1).Take(5), Is.EqualTo(new object[] { 2, 2, 6, -1, -1 }));
        }

        [Test]
        public void LlListFindStridedChecksOnlyThePositionsOfTheStride()
        {
            object[] g = Results(Records + @" integer a; integer b; integer c; integer d; default { state_entry() {
  a = llListFindStrided(l, [""c""], 0, -1, 2);
  b = llListFindStrided(l, [""c""], 0, -1, 3);
  c = llListFindStrided(l, [""c""], 0, -1, 4);
  d = llListFindStrided(l, [""c""], 1, -1, 2); } }");
            Assert.That(g.Skip(1).Take(4), Is.EqualTo(new object[] { 4, -1, 4, -1 }));
        }

        [Test]
        public void LlListFindStridedMatchesTypeAndCaseExactly()
        {
            object[] g = Results("list l = [\"1\", 1, 1.0, \"Justice\"]; integer a; integer b; integer c; integer d; default { state_entry() { a = llListFindStrided(l, [1], 0, -1, 1); b = llListFindStrided(l, [1.0], 0, -1, 1); c = llListFindStrided(l, [\"justice\"], 0, -1, 1); d = llListFindStrided(l, [\"1\"], 0, -1, 1); } }");
            Assert.That(g.Skip(1).Take(4), Is.EqualTo(new object[] { 1, 2, -1, 0 }));
        }

        [Test]
        public void LlListFindStridedWithAnEmptyTestListIsTheStartOfTheRange()
        {
            // Second Life (beta grid, 63-lsl-gap case findstrided-empty-test): an empty test matches at the start, so start 3 gives 3 (Halcyon gave 0). In an empty list there is no range: -1,
            // as llListFindListNext of two empty lists is (case findnext-empty-both).
            object[] g = Results(Records + " integer a; integer b; integer c; integer d; default { state_entry() { a = llListFindStrided(l, [], 0, -1, 1); b = llListFindStrided(l, [], 3, -1, 1); c = llListFindStrided([], [], 0, -1, 1); d = llListFindStrided(l, [], 9, -1, 1); } }");
            Assert.That(g.Skip(1).Take(4), Is.EqualTo(new object[] { 0, 3, -1, -1 }));
        }

        [Test]
        public void LlListFindStridedWithAStartBeforeTheListIsMinusOne()
        {
            // Second Life (case findstrided-start-m20): a start of -20 in a list of eight is outside it and finds nothing (Halcyon moved it to the first stride position and found the entry at 4).
            object[] g = Results(Records + " integer a; integer b; default { state_entry() { a = llListFindStrided(l, [\"c\"], -20, -1, 1); b = llListFindStrided(l, [\"c\"], -8, -1, 1); } }");
            Assert.That(g.Skip(1).Take(2), Is.EqualTo(new object[] { -1, 4 }), "-8 is the first entry of eight");
        }

        [Test]
        public void LlListFindStridedInAnEmptyListOrWithATestLongerThanTheListIsMinusOne()
        {
            object[] g = Results("integer a; integer b; integer c; default { state_entry() { a = llListFindStrided([], [1], 0, -1, 1); b = llListFindStrided([1], [1, 2], 0, -1, 1); c = llListFindStrided([1, 2, 3], [3], 3, -1, 1); } }");
            Assert.That(g.Take(3), Is.EqualTo(new object[] { -1, -1, -1 }));
        }

        [Test]
        public void LlListFindStridedTreatsAStrideBelowOneAsOne()
        {
            object[] g = Results(Records + " integer a; integer b; default { state_entry() { a = llListFindStrided(l, [\"c\"], 0, -1, 0); b = llListFindStrided(l, [\"c\"], 0, -1, -5); } }");
            Assert.That(g.Skip(1).Take(2), Is.EqualTo(new object[] { 4, 4 }));
        }

        [Test]
        public void LlListFindStridedWithTheExtremeIntegersFinishesAtOnce()
        {
            object[] g = Results(Records + @" integer a; integer b; integer c; integer d; default { state_entry() {
  a = llListFindStrided(l, [""c""], -2147483648, 2147483647, 1);
  b = llListFindStrided(l, [""c""], 0, -1, 2147483647);
  c = llListFindStrided(l, [""c""], 2147483647, -2147483648, 1);
  d = llListFindStrided(l, [""c""], -2147483648, -2147483648, -2147483648); } }");
            Assert.That(g.Skip(1).Take(4), Is.EqualTo(new object[] { -1, -1, -1, -1 }), "a start before the list is outside it");
        }

        // ---- llListFindListNext: the wiki's examples

        [Test]
        public void LlListFindListNextFindsTheNthMatchFromTheStart()
        {
            object[] g = Results("list l = [\"Resident\", \"Alexia\", \"Resident\", \"Bob\", \"Resident\", \"Steve\", \"Resident\", \"Evil\"]; list r; default { state_entry() { integer i; for (i = 0; i < 6; ++i) r += llListFindListNext(l, [\"Resident\"], i); } }");
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { 0, 2, 4, 6, -1, -1 }));
        }

        [Test]
        public void LlListFindListNextCountsFromTheEndForANegativeInstance()
        {
            object[] g = Results("list l = [\"Resident\", \"Alexia\", \"Resident\", \"Bob\", \"Resident\", \"Steve\", \"Resident\", \"Evil\"]; list r; default { state_entry() { integer i; for (i = -1; i > -7; --i) r += llListFindListNext(l, [\"Resident\"], i); } }");
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { 6, 4, 2, 0, -1, -1 }));
        }

        [Test]
        public void LlListFindListNextFindsAWholeSublistAndKeepsTypesApart()
        {
            object[] g = Results("list l = [\"A\", 0, \"B\", 1, \"C\", 2, \"A\", 0, \"A\", 1, \"A\", \"A\", 0, <1,2,3>, \"c\"]; list r; list n; integer v; integer c; default { state_entry() { r = [llListFindListNext(l, [\"A\", 0], 0), llListFindListNext(l, [\"A\", 0], 1), llListFindListNext(l, [\"A\", 0], 2), llListFindListNext(l, [\"A\", 0], 3)]; n = [llListFindListNext(l, [\"A\", 0], -1), llListFindListNext(l, [\"A\", 0], -2), llListFindListNext(l, [\"A\", 0], -3), llListFindListNext(l, [\"A\", 0], -4)]; v = llListFindListNext(l, [<1,2,3>], -1); c = llListFindListNext(l, [\"c\"], 0); } }");
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { 0, 6, 11, -1 }));
            Assert.That(Ints(g[2]), Is.EqualTo(new object[] { 11, 6, 0, -1 }));
            Assert.That(g[3], Is.EqualTo(13));
            Assert.That(g[4], Is.EqualTo(14));
        }

        [Test]
        public void LlListFindListNextWithAnEmptyTestListIsTheInstanceUpToTheLengthOfTheList()
        {
            // Second Life (beta grid, 63-lsl-gap cases findnext-empty-test-2, -m1, -9 and findnext-empty-both): an empty test matches everywhere, so the instance is the index, no further than the
            // length of the list (instance 9 in a list of three gives 3; Halcyon gave 9), and in an empty list nothing matches at all (-1; Halcyon gave 0).
            object[] g = Results("list l = [1, 2, 3]; integer a; integer b; integer c; integer d; integer e; integer f; default { state_entry() { a = llListFindListNext([], [], 0); b = llListFindListNext(l, [], 0); c = llListFindListNext(l, [], 2); d = llListFindListNext([], [1], 0); e = llListFindListNext(l, [], 9); f = llListFindListNext(l, [], -1); } }");
            Assert.That(g.Skip(1).Take(6), Is.EqualTo(new object[] { -1, 0, 2, -1, 3, 2 }));
        }

        [Test]
        public void LlListFindListNextOverlappingMatchesAreEachAMatch()
        {
            object[] g = Results("list r; default { state_entry() { r = [llListFindListNext([1, 1, 1, 1], [1, 1], 0), llListFindListNext([1, 1, 1, 1], [1, 1], 1), llListFindListNext([1, 1, 1, 1], [1, 1], 2), llListFindListNext([1, 1, 1, 1], [1, 1], 3)]; } }");
            Assert.That(Ints(g[0]), Is.EqualTo(new object[] { 0, 1, 2, -1 }));
        }

        [Test]
        public void LlListFindListNextWithTheExtremeInstancesFinishesAtOnce()
        {
            object[] g = Results("integer a; integer b; integer c; default { state_entry() { a = llListFindListNext([1, 2], [2], 2147483647); b = llListFindListNext([1, 2], [2], -2147483648); c = llListFindListNext([1, 2], [], -2147483648); } }");
            Assert.That(g.Take(3), Is.EqualTo(new object[] { -1, -1, -1 }));
        }

        // ---- llListSortStrided

        [Test]
        public void LlListSortStridedSortsTheRecordsByTheKeyColumn()
        {
            object[] g = Results("list a; list d; default { state_entry() { list l = [\"b\", 3, \"a\", 1, \"c\", 2]; a = llListSortStrided(l, 2, 1, 1); d = llListSortStrided(l, 2, 1, 0); } }");
            Assert.That(Ints(g[0]), Is.EqualTo(new object[] { "a", 1, "c", 2, "b", 3 }));
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { "b", 3, "c", 2, "a", 1 }));
        }

        [Test]
        public void LlListSortStridedWithKeyZeroIsLlListSort()
        {
            object[] g = Results("list a; list b; default { state_entry() { list l = [\"b\", 3, \"a\", 1, \"c\", 2]; a = llListSortStrided(l, 2, 0, 1); b = llListSort(l, 2, 1); } }");
            Assert.That(Ints(g[0]), Is.EqualTo(new object[] { "a", 1, "b", 3, "c", 2 }));
            Assert.That(Ints(g[1]), Is.EqualTo(Ints(g[0])));
        }

        [Test]
        public void LlListSortStridedCountsANegativeKeyFromTheEndOfTheStride()
        {
            object[] g = Results("list a; default { state_entry() { a = llListSortStrided([\"b\", 3, \"a\", 1, \"c\", 2], 2, -1, 1); } }");
            Assert.That(Ints(g[0]), Is.EqualTo(new object[] { "a", 1, "c", 2, "b", 3 }));
        }

        [Test]
        public void LlListSortStridedAscendsOnlyForExactlyOne()
        {
            // Second Life (beta grid, 63-lsl-gap cases sortstrided-asc-2 and sortstrided-asc-m1): the flag is exactly 1 for ascending; 2 and -1 sort descending, as 0 does. (An earlier version of Halcyon
            // read the flag as a boolean, as llListSort does, and ascended for every non-zero.)
            object[] g = Results("list a; list b; list c; list d; default { state_entry() { list l = [3, 1, 2]; a = llListSortStrided(l, 1, 0, 1); b = llListSortStrided(l, 1, 0, 2); c = llListSortStrided(l, 1, 0, -1); d = llListSortStrided(l, 1, 0, 0); } }");
            Assert.That(Ints(g[0]), Is.EqualTo(new object[] { 1, 2, 3 }));
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { 3, 2, 1 }), "2 is not 1");
            Assert.That(Ints(g[2]), Is.EqualTo(new object[] { 3, 2, 1 }), "-1 is not 1");
            Assert.That(Ints(g[3]), Is.EqualTo(new object[] { 3, 2, 1 }));
        }

        [Test]
        public void LlListSortStridedWithAListThatIsNotAWholeNumberOfStridesReturnsItUnchanged()
        {
            object[] g = Results("list a; default { state_entry() { a = llListSortStrided([3, 1, 2, 9, 8], 2, 0, 1); } }");
            Assert.That(Ints(g[0]), Is.EqualTo(new object[] { 3, 1, 2, 9, 8 }));
        }

        [Test]
        public void LlListSortStridedWithAKeyOutsideTheStrideReturnsAnEmptyList()
        {
            object[] g = Results("list a; list b; list c; default { state_entry() { a = llListSortStrided([3, 1, 2, 9], 2, 2, 1); b = llListSortStrided([3, 1, 2, 9], 2, -3, 1); c = llListSortStrided([3, 1, 2, 9], 2, 2147483647, 1); } }");
            Assert.That(Ints(g[0]), Is.Empty);
            Assert.That(Ints(g[1]), Is.Empty);
            Assert.That(Ints(g[2]), Is.Empty);
        }

        [Test]
        public void LlListSortStridedTreatsAStrideBelowOneAsOne()
        {
            object[] g = Results("list a; list b; default { state_entry() { a = llListSortStrided([3, 1, 2], 0, 0, 1); b = llListSortStrided([3, 1, 2], -7, 0, 1); } }");
            Assert.That(Ints(g[0]), Is.EqualTo(new object[] { 1, 2, 3 }));
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { 1, 2, 3 }));
        }

        [Test]
        public void LlListSortStridedComparesStringsByCodePointAndNumbersAsNumbers()
        {
            object[] g = Results("list a; list b; list c; default { state_entry() { a = llListSortStrided([\"a\", \"B\", \"b\", \"A\"], 1, 0, 1); b = llListSortStrided([\"25\", \"127\", \"3\"], 1, 0, 1); c = llListSortStrided([2147483647, -2147483648, 0], 1, 0, 1); } }");
            Assert.That(Ints(g[0]), Is.EqualTo(new object[] { "A", "B", "a", "b" }));
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { "127", "25", "3" }));
            Assert.That(Ints(g[2]), Is.EqualTo(new object[] { -2147483648, 0, 2147483647 }), "large integers do not overflow the comparison");
        }

        [Test]
        public void LlListSortStridedSortsVectorsByMagnitudeAndLeavesRotationsAsTheyAre()
        {
            object[] g = Results("list a; list b; default { state_entry() { a = llListSortStrided([<3,0,0>, <1,0,0>, <2,0,0>], 1, 0, 1); b = llListSortStrided([<0,0,0,2>, <0,0,0,1>], 1, 0, 1); } }");
            Assert.That(Ints(g[0]), Is.EqualTo(new object[] { new Vector3(1, 0, 0), new Vector3(2, 0, 0), new Vector3(3, 0, 0) }));
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { new Quaternion(0, 0, 0, 2), new Quaternion(0, 0, 0, 1) }));
        }

        [Test]
        public void LlListSortStridedKeepsEachRecordTogetherAndDoesNotChangeTheSourceList()
        {
            object[] g = Results("list l; list a; default { state_entry() { l = [\"x\", 3, <1,1,1>, \"y\", 1, <2,2,2>]; a = llListSortStrided(l, 3, 1, 1); } }");
            Assert.That(Ints(g[1]), Is.EqualTo(new object[] { "y", 1, new Vector3(2, 2, 2), "x", 3, new Vector3(1, 1, 1) }));
            Assert.That(Ints(g[0]), Is.EqualTo(new object[] { "x", 3, new Vector3(1, 1, 1), "y", 1, new Vector3(2, 2, 2) }));
        }

        [Test]
        public void LlListSortStridedOfAnEmptyListIsEmpty()
        {
            Assert.That(Ints(Results("list a; default { state_entry() { a = llListSortStrided([], 2, 0, 1); } }")[0]), Is.Empty);
        }

        [Test]
        public void LlListSortStridedSortsAListLongerThanTheOldCapAndFinishesQuickly()
        {
            // Directly, as the VM's own memory limit keeps a script from building a list this long. 30000 stride-1 records were refused (returned unsorted) by the old 10000 cap.
            LSLSystemAPI api = ApiFor(Host());
            var random = new System.Random(7);
            object[] items = Enumerable.Range(0, 30000).Select(i => (object)i).OrderBy(i => random.Next()).ToArray();
            var list = new LSLList(items);
            api.llListSortStrided(new LSLList(items.Take(100).ToArray()), 1, 0, 1);   // the first call pays for the JIT

            var clock = System.Diagnostics.Stopwatch.StartNew();
            LSLList sorted = api.llListSortStrided(list, 1, 0, 1);
            clock.Stop();

            Assert.That(sorted.Data, Is.EqualTo(Enumerable.Range(0, 30000).Select(i => (object)i).ToArray()));
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(100), "an O(n log n) sort of 30000 records");
            Assert.That(Say.Debug, Is.Empty, "no refusal on the debug channel");

            object[] records = Enumerable.Range(0, 10000).SelectMany(i => new object[] { i * 7919 % 10007, i }).ToArray();
            clock.Restart();
            LSLList strided = api.llListSortStrided(new LSLList(records), 2, 0, 0);
            clock.Stop();
            Assert.That(strided.Length, Is.EqualTo(20000));
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(250), "10000 records of two entries, descending");
        }

        [Test]
        public void LlListSortStridedKeepsRecordsWithEqualKeysInTheirOrderAscendingAndDescending()
        {
            // Changed with the O(n log n) sort: the old exchange sort did not keep equal keys in order ([2a, 2b, 1] came back as [1, 2b, 2a]); a stable sort does.
            LSLSystemAPI api = ApiFor(Host());
            var list = new LSLList(new object[] { 2, "a", 2, "b", 1, "c", 2, "d", 1, "e" });
            Assert.That(api.llListSortStrided(list, 2, 0, 1).Data, Is.EqualTo(new object[] { 1, "c", 1, "e", 2, "a", 2, "b", 2, "d" }));
            Assert.That(api.llListSortStrided(list, 2, 0, 0).Data, Is.EqualTo(new object[] { 2, "a", 2, "b", 2, "d", 1, "c", 1, "e" }));
        }

        /// <summary>The sort before this change, kept as the reference: an exchange sort that never swaps keys of different types.</summary>
        private static object[] ReferenceSort(object[] source, int stride, int key, bool ascending)
        {
            object[] sorted = (object[])source.Clone();
            for (int i = 0; i < sorted.Length - stride; i += stride)
            {
                for (int j = i + stride; j < sorted.Length; j += stride)
                {
                    if (ReferenceCompare(sorted[i + key], sorted[j + key], ascending) > 0)
                    {
                        for (int k = 0; k < stride; k++)
                            (sorted[i + k], sorted[j + k]) = (sorted[j + k], sorted[i + k]);
                    }
                }
            }
            return sorted;
        }

        private static int ReferenceCompare(object left, object right, bool ascending)
        {
            int result = 0;
            if (left is string ls && right is string rs)
                result = System.Math.Sign(string.CompareOrdinal(ls, rs));
            else if (left is int li && right is int ri)
                result = li.CompareTo(ri);
            else if (left is float lf && right is float rf)
                result = lf.CompareTo(rf);
            else if (left is Vector3 lv && right is Vector3 rv)
                result = Vector3.Mag(lv).CompareTo(Vector3.Mag(rv));
            return ascending ? result : -result;
        }

        private static object KeyOfKind(int kind, int n)
        {
            switch (kind)
            {
                case 0: return "k" + n.ToString("D4");
                case 1: return n - 50;
                case 2: return (n - 50) * 0.25f;
                case 3: return new Vector3(n + 1, 0, 0);
                default: return new Quaternion(0, 0, 0, 1);   // never moves
            }
        }

        [Test]
        public void LlListSortStridedGivesTheOldResultOnRandomListsWithDistinctKeysOfMixedTypes()
        {
            LSLSystemAPI api = ApiFor(Host());
            var random = new System.Random(20261121);
            for (int round = 0; round < 400; round++)
            {
                int stride = random.Next(1, 5);
                int records = random.Next(0, 40);
                int key = random.Next(0, stride);
                bool ascending = random.Next(2) == 1;
                var numbers = Enumerable.Range(0, records).OrderBy(i => random.Next()).ToArray();   // a distinct number for each record, so no two keys of one type tie
                var items = new List<object>();
                for (int r = 0; r < records; r++)
                {
                    for (int c = 0; c < stride; c++)
                        items.Add(c == key ? KeyOfKind(random.Next(5), numbers[r]) : (object)random.Next(1000));
                }
                object[] source = items.ToArray();
                object[] expected = ReferenceSort(source, stride, key, ascending);
                object[] actual = api.llListSortStrided(new LSLList(source), stride, key, ascending ? 1 : 0).Data;
                Assert.That(actual, Is.EqualTo(expected), "round " + round + " stride " + stride + " key " + key + " ascending " + ascending);
            }
        }

        [Test]
        public void LlListSortStridedWithTiedKeysOrdersTheKeysAsTheOldOneDidAndKeepsEveryRecord()
        {
            LSLSystemAPI api = ApiFor(Host());
            var random = new System.Random(99);
            for (int round = 0; round < 400; round++)
            {
                int stride = random.Next(1, 4);
                int records = random.Next(1, 40);
                bool ascending = random.Next(2) == 1;
                var items = new List<object>();
                for (int r = 0; r < records; r++)
                {
                    items.Add(KeyOfKind(random.Next(4), random.Next(6)));   // few values, so many ties
                    for (int c = 1; c < stride; c++)
                        items.Add(r * 10 + c);   // the record's number, so a record can be told
                }
                object[] source = items.ToArray();
                object[] expected = ReferenceSort(source, stride, 0, ascending);
                object[] actual = api.llListSortStrided(new LSLList(source), stride, 0, ascending ? 1 : 0).Data;

                // The same keys in the same places (the old sort's order among equal keys was an accident: the records themselves are checked below).
                Assert.That(Enumerable.Range(0, records).Select(r => actual[r * stride]), Is.EqualTo(Enumerable.Range(0, records).Select(r => expected[r * stride])), "round " + round);
                // Every record is still whole and present once.
                var whole = Enumerable.Range(0, records).Select(r => string.Join("|", actual.Skip(r * stride).Take(stride).Select(o => o.ToString()))).OrderBy(x => x, System.StringComparer.Ordinal);
                var before = Enumerable.Range(0, records).Select(r => string.Join("|", source.Skip(r * stride).Take(stride).Select(o => o.ToString()))).OrderBy(x => x, System.StringComparer.Ordinal);
                Assert.That(whole, Is.EqualTo(before), "round " + round);
                // Stable: among equal keys of one type, the records keep their original order (their numbers, from the second column, rise).
                if (stride > 1)
                {
                    for (int r = 1; r < records; r++)
                    {
                        if (actual[(r - 1) * stride].GetType() == actual[r * stride].GetType() && actual[(r - 1) * stride].Equals(actual[r * stride]))
                            Assert.That((int)actual[(r - 1) * stride + 1], Is.LessThan((int)actual[r * stride + 1]), "round " + round + " record " + r);
                    }
                }
            }
        }
    }
}
