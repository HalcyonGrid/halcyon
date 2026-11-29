// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Phlox.Compiler;
using Halcyon.Phlox.Types;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>One verdict group of <see cref="LslParityVerdicts"/>: a batch (Planned) or a missing subsystem (Delayed), with the names it holds.</summary>
    internal sealed class ParityGroup
    {
        public ParityGroup(string name, string needs, string unblocks, string functions, string constants, string events)
        {
            Name = name;
            Needs = needs;
            Unblocks = unblocks;
            Functions = Split(functions);
            Constants = Split(constants);
            Events = Split(events);
        }

        public string Name { get; }

        public string Needs { get; }

        /// <summary>What would unblock the group (Delayed only).</summary>
        public string Unblocks { get; }

        public string[] Functions { get; }

        public string[] Constants { get; }

        public string[] Events { get; }

        public int Count { get { return Functions.Length + Constants.Length + Events.Length; } }

        private static string[] Split(string words)
        {
            return words.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        }
    }

    /// <summary>
    /// <b>The parity guard</b> (handoff brief 105 stage 0, <c>docs/lsl-coverage.md</c>): <c>tests/Fixtures/lsl-second-life-names.tsv</c> lists every function, constant and event of Second Life's current LSL with its
    /// signature, type and value, and whether Second Life marks it deprecated. Every name in it must be in exactly one of four states: <b>Implemented</b> (in Phlox's tables, and not a stub that only shouts "not
    /// implemented"), <b>Delayed</b> (<see cref="LslParityVerdicts.Delayed"/>: a named missing subsystem, and what unblocks it), <b>Excluded</b> (Second Life deprecates it and Halcyon has not implemented it: no work,
    /// owner decision 2026-11-29; a deprecated name Halcyon already implements stays implemented) or, for now, <b>Planned</b> (<see cref="LslParityVerdicts.Planned"/>: built by a stage 1 or 2 batch of brief 105, a
    /// temporary state that those stages drive to zero). A name Second Life adds fails here until it is built or listed; a name built fails here until its Planned or Delayed line is removed, so the lists cannot go stale.
    /// </summary>
    [TestFixture]
    public class LslNameParityGuardTests
    {
        private const string FixturePath = "tests/Fixtures/lsl-second-life-names.tsv";

        private const int FunctionsInTheInventory = 519;
        private const int ConstantsInTheInventory = 1019;
        private const int EventsInTheInventory = 43;

        /// <summary>The Planned names at the end of stage 0: the count stage 1 and 2 must take to zero. It may only go down.</summary>
        private const int PlannedAtTheEndOfStageZero = 345;

        /// <summary>The deprecated names Second Life has and Halcyon has not implemented: Excluded, no work.</summary>
        private static readonly string[] ExcludedFunctions = { "llRemoteDataSetRegion" };

        private static readonly string[] ExcludedConstants = { "VEHICLE_FLAG_NO_FLY_UP" };

        /// <summary>
        /// Constants Halcyon has whose value is not Second Life's: found by stage 0 and recorded in docs/lsl-coverage.md, not fixed (a script may hold the old number). A new difference fails the test; a fixed one
        /// must be removed from here.
        /// </summary>
        private static readonly string[] KnownConstantValueDifferences =
        {
            "ESTATE_ACCESS_ALLOWED_AGENT_ADD",
            "ESTATE_ACCESS_ALLOWED_AGENT_REMOVE",
            "ESTATE_ACCESS_ALLOWED_GROUP_ADD",
            "ESTATE_ACCESS_ALLOWED_GROUP_REMOVE",
            "ESTATE_ACCESS_BANNED_AGENT_ADD",
            "ESTATE_ACCESS_BANNED_AGENT_REMOVE",
            "TOUCH_INVALID_FACE",
        };

        private sealed class SecondLifeName
        {
            public char Kind;
            public string Name;
            public bool Deprecated;
            public string Source;
            public string Signature;
        }

        private static string RepositoryRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "Halcyon.slnx not found above the test directory");
            return dir.FullName;
        }

        private static List<SecondLifeName> Inventory()
        {
            List<SecondLifeName> names = new List<SecondLifeName>();
            foreach (string line in File.ReadAllLines(Path.Combine(RepositoryRoot(), FixturePath)))
            {
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string[] f = line.Split('\t');
                Assert.That(f.Length, Is.EqualTo(5), "a fixture line has five tab-separated columns: " + line);
                names.Add(new SecondLifeName { Kind = f[0][0], Name = f[1], Deprecated = f[2] == "D", Source = f[3], Signature = f[4] });
            }
            return names;
        }

        private static IEnumerable<SecondLifeName> Of(List<SecondLifeName> all, char kind)
        {
            return all.Where(n => n.Kind == kind);
        }

        // A method of the engine whose whole body is a call that shouts "not implemented": its name is in the tables and it does nothing.
        private static readonly Regex StubMethod = new Regex(
            @"public\s+[\w<>\.\[\]]+\s+(\w+)\s*\([^)]*\)\s*\{\s*(?://[^\r\n]*\s*)*NotImplemented\(""(\w+)[^""]*""\);\s*(?:return[^;]*;\s*)?\}",
            RegexOptions.Compiled);

        private static HashSet<string> StubbedFunctions()
        {
            HashSet<string> stubs = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "src/Halcyon.Scripting"), "LSLSystemAPI*.cs"))
            {
                foreach (Match m in StubMethod.Matches(File.ReadAllText(file)))
                {
                    if (m.Groups[1].Value == m.Groups[2].Value)
                        stubs.Add(m.Groups[1].Value);
                }
            }
            return stubs;
        }

        private static HashSet<string> ImplementedFunctions(List<SecondLifeName> all)
        {
            HashSet<string> stubs = StubbedFunctions();
            HashSet<string> deprecated = new HashSet<string>(Of(all, 'F').Where(n => n.Deprecated).Select(n => n.Name));
            // a deprecated name Halcyon already has stays implemented, even where it is a no-op (owner decision 2026-11-29)
            return new HashSet<string>(Of(all, 'F').Select(n => n.Name)
                .Where(n => Defaults.SystemMethods.ContainsKey(n) && (!stubs.Contains(n) || deprecated.Contains(n))), StringComparer.Ordinal);
        }

        private static HashSet<string> ImplementedConstants(List<SecondLifeName> all)
        {
            return new HashSet<string>(Of(all, 'C').Select(n => n.Name).Where(n => DefaultConstants.Constants.ContainsKey(n)), StringComparer.Ordinal);
        }

        private static HashSet<string> ImplementedEvents(List<SecondLifeName> all)
        {
            SupportedEventList events = new SupportedEventList();
            return new HashSet<string>(Of(all, 'E').Select(n => n.Name).Where(n => events.HasEventByName(n)), StringComparer.Ordinal);
        }

        private static IEnumerable<string> Names(IEnumerable<ParityGroup> groups, char kind)
        {
            foreach (ParityGroup g in groups)
            {
                foreach (string n in kind == 'F' ? g.Functions : kind == 'C' ? g.Constants : g.Events)
                    yield return n;
            }
        }

        private static IEnumerable<string> Listed(char kind)
        {
            return Names(LslParityVerdicts.Delayed, kind).Concat(Names(LslParityVerdicts.Planned, kind));
        }

        private static List<SecondLifeName> Missing(List<SecondLifeName> all, char kind)
        {
            HashSet<string> done = kind == 'F' ? ImplementedFunctions(all) : kind == 'C' ? ImplementedConstants(all) : ImplementedEvents(all);
            return Of(all, kind).Where(n => !done.Contains(n.Name)).ToList();
        }

        // ---- the data file

        [Test]
        public void TheFixtureHoldsEveryNameWithItsKindAndNoDuplicate()
        {
            List<SecondLifeName> all = Inventory();

            Assert.That(Of(all, 'F').Count(), Is.EqualTo(FunctionsInTheInventory));
            Assert.That(Of(all, 'C').Count(), Is.EqualTo(ConstantsInTheInventory));
            Assert.That(Of(all, 'E').Count(), Is.EqualTo(EventsInTheInventory));
            Assert.That(all.Select(n => n.Kind), Is.All.AnyOf('F', 'C', 'E'));
            Assert.That(all.GroupBy(n => n.Kind + n.Name).Where(g => g.Count() > 1).Select(g => g.Key), Is.Empty, "a name twice");
            Assert.That(all.Select(n => n.Source), Is.All.AnyOf("kw", "wiki"));
            foreach (SecondLifeName f in Of(all, 'F'))
                Assert.That(f.Signature, Does.Match(@"^(void|integer|float|string|key|vector|rotation|list) " + f.Name + @"\(.*\)$"), f.Name);
        }

        // ---- the guard

        [Test]
        public void EveryFunctionIsImplementedDelayedExcludedOrPlanned()
        {
            List<SecondLifeName> all = Inventory();
            HashSet<string> listed = new HashSet<string>(Listed('F'), StringComparer.Ordinal);

            string[] lost = Missing(all, 'F').Where(n => !listed.Contains(n.Name) && !(n.Deprecated && ExcludedFunctions.Contains(n.Name))).Select(n => n.Name).ToArray();

            Assert.That(lost, Is.Empty, "Second Life functions that are not implemented, not Delayed, not Excluded (deprecated) and not Planned: build them or list them with a reason");
        }

        [Test]
        public void EveryConstantIsImplementedDelayedExcludedOrPlanned()
        {
            List<SecondLifeName> all = Inventory();
            HashSet<string> listed = new HashSet<string>(Listed('C'), StringComparer.Ordinal);

            string[] lost = Missing(all, 'C').Where(n => !listed.Contains(n.Name) && !(n.Deprecated && ExcludedConstants.Contains(n.Name))).Select(n => n.Name).ToArray();

            Assert.That(lost, Is.Empty, "Second Life constants that are not implemented, not Delayed, not Excluded (deprecated) and not Planned");
        }

        [Test]
        public void EveryEventIsImplementedDelayedOrPlanned()
        {
            List<SecondLifeName> all = Inventory();
            HashSet<string> listed = new HashSet<string>(Listed('E'), StringComparer.Ordinal);

            string[] lost = Missing(all, 'E').Where(n => !listed.Contains(n.Name)).Select(n => n.Name).ToArray();

            Assert.That(lost, Is.Empty, "Second Life events that are not implemented, not Delayed and not Planned");
        }

        [TestCase('F')]
        [TestCase('C')]
        [TestCase('E')]
        public void ANameIsInOneListOnly(char kind)
        {
            string[] twice = Listed(kind).GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();

            Assert.That(twice, Is.Empty, "listed in more than one group of Delayed and Planned");
        }

        [TestCase('F')]
        [TestCase('C')]
        [TestCase('E')]
        public void EveryListedNameIsASecondLifeName(char kind)
        {
            HashSet<string> real = new HashSet<string>(Of(Inventory(), kind).Select(n => n.Name), StringComparer.Ordinal);

            Assert.That(Listed(kind).Where(n => !real.Contains(n)), Is.Empty, "a Delayed or Planned name that is not in the Second Life inventory (a typo, or Second Life removed it)");
        }

        [TestCase('F')]
        [TestCase('C')]
        [TestCase('E')]
        public void NoListedNameIsImplementedYet(char kind)
        {
            List<SecondLifeName> all = Inventory();
            HashSet<string> done = kind == 'F' ? ImplementedFunctions(all) : kind == 'C' ? ImplementedConstants(all) : ImplementedEvents(all);

            Assert.That(Listed(kind).Where(done.Contains), Is.Empty, "implemented now: remove it from its Delayed or Planned group (and from the batch's line in docs/lsl-coverage.md)");
        }

        // ---- Excluded (deprecated)

        [Test]
        public void TheExcludedNamesAreDeprecatedInSecondLifeAndNotImplemented()
        {
            List<SecondLifeName> all = Inventory();

            foreach (SecondLifeName n in Of(all, 'F').Where(n => ExcludedFunctions.Contains(n.Name)))
                Assert.That(n.Deprecated, Is.True, n.Name);
            foreach (SecondLifeName n in Of(all, 'C').Where(n => ExcludedConstants.Contains(n.Name)))
                Assert.That(n.Deprecated, Is.True, n.Name);
            Assert.That(ExcludedFunctions.Concat(ExcludedConstants).Intersect(Listed('F').Concat(Listed('C'))), Is.Empty, "an Excluded name is not also Delayed or Planned");
            Assert.That(ExcludedFunctions.Count(Defaults.SystemMethods.ContainsKey), Is.EqualTo(0), "an Excluded function is not in the table");
            Assert.That(ExcludedConstants.Count(DefaultConstants.Constants.ContainsKey), Is.EqualTo(0), "an Excluded constant is not in the table");
        }

        [Test]
        public void EveryDeprecatedNameNotImplementedIsExcludedAndTheExcludedListIsComplete()
        {
            List<SecondLifeName> all = Inventory();

            string[] deprecatedMissingFunctions = Missing(all, 'F').Where(n => n.Deprecated).Select(n => n.Name).ToArray();
            string[] deprecatedMissingConstants = Missing(all, 'C').Where(n => n.Deprecated).Select(n => n.Name).ToArray();

            Assert.That(deprecatedMissingFunctions, Is.EquivalentTo(ExcludedFunctions));
            Assert.That(deprecatedMissingConstants, Is.EquivalentTo(ExcludedConstants));
            Assert.That(Missing(all, 'E').Where(n => n.Deprecated), Is.Empty);
        }

        // ---- Delayed

        [Test]
        public void EveryDelayedGroupNamesWhatItNeedsAndWhatUnblocksIt()
        {
            Assert.That(LslParityVerdicts.Delayed, Is.Not.Empty);
            foreach (ParityGroup g in LslParityVerdicts.Delayed)
            {
                Assert.That(g.Needs, Is.Not.Empty, g.Name);
                Assert.That(g.Unblocks, Is.Not.Empty, g.Name);
                Assert.That(g.Count, Is.GreaterThan(0), g.Name);
            }
        }

        // ---- Planned (temporary)

        [Test]
        public void PlannedOnlyGoesDown()
        {
            int planned = LslParityVerdicts.Planned.Sum(g => g.Count);

            TestContext.Out.WriteLine("Planned (brief 105 stage 1/2): " + planned + " names in " + LslParityVerdicts.Planned.Length + " batches");
            foreach (ParityGroup g in LslParityVerdicts.Planned)
                TestContext.Out.WriteLine("  " + g.Name + ": " + g.Functions.Length + " functions, " + g.Constants.Length + " constants, " + g.Events.Length + " events: " + g.Needs);

            Assert.That(planned, Is.LessThanOrEqualTo(PlannedAtTheEndOfStageZero), "a name was added to Planned: build it, or list it as Delayed with its reason");
            Assert.That(LslParityVerdicts.Planned.Select(g => g.Name), Is.Unique);
            Assert.That(LslParityVerdicts.Planned.Where(g => g.Count == 0).Select(g => g.Name), Is.Empty, "a batch with no names left: delete its group");
        }

        /// <summary>Fails until brief 105 stages 1 and 2 have built or delayed every Planned name. Run it by name to see how many are left; when it passes, delete the Planned state.</summary>
        [Test, Explicit("Fails until the Planned list of brief 105 stage 1 and 2 is empty")]
        public void NothingIsPlannedAnyMore()
        {
            Assert.That(LslParityVerdicts.Planned.Sum(g => g.Count), Is.EqualTo(0));
        }

        // ---- the stubs

        [Test]
        public void ANonDeprecatedFunctionThatOnlyShoutsNotImplementedIsNotImplementedAndIsPlanned()
        {
            List<SecondLifeName> all = Inventory();
            HashSet<string> deprecated = new HashSet<string>(Of(all, 'F').Where(n => n.Deprecated).Select(n => n.Name));
            HashSet<string> planned = new HashSet<string>(Names(LslParityVerdicts.Planned, 'F'));

            string[] stubsOfSecondLife = StubbedFunctions().Where(s => Of(all, 'F').Any(f => f.Name == s) && !deprecated.Contains(s)).ToArray();

            Assert.That(stubsOfSecondLife.Where(s => !planned.Contains(s)), Is.Empty, "a stub that is neither built nor Planned (the engine method only shouts)");
        }

        // ---- signatures and values of what is implemented

        [Test]
        public void EveryImplementedFunctionHasSecondLifesReturnTypeAndArgumentTypes()
        {
            List<string> differences = new List<string>();
            foreach (SecondLifeName f in Of(Inventory(), 'F').Where(n => Defaults.SystemMethods.ContainsKey(n.Name)))
            {
                Match m = Regex.Match(f.Signature, @"^(\w+) (\w+)\((.*)\)$");
                string[] args = m.Groups[3].Value.Length == 0 ? new string[0] : m.Groups[3].Value.Split(new[] { ", " }, StringSplitOptions.None).Select(a => a.Split(' ')[0]).ToArray();
                FunctionSig sig = Defaults.SystemMethods[f.Name];
                string ours = sig.ReturnType.ToString().ToLowerInvariant() + "(" + string.Join(",", sig.ParamTypes.Select(t => t.ToString().ToLowerInvariant())) + ")";
                string theirs = m.Groups[1].Value + "(" + string.Join(",", args) + ")";
                if (ours != theirs)
                    differences.Add(f.Name + ": Halcyon " + ours + ", Second Life " + theirs);
            }

            Assert.That(differences, Is.Empty);
        }

        [Test]
        public void EveryImplementedEventHasSecondLifesArgumentTypes()
        {
            SupportedEventList events = new SupportedEventList();
            List<string> differences = new List<string>();
            foreach (SecondLifeName e in Of(Inventory(), 'E').Where(n => events.HasEventByName(n.Name)))
            {
                Match m = Regex.Match(e.Signature, @"^(\w+)\((.*)\)$");
                string[] args = m.Groups[2].Value.Length == 0 ? new string[0] : m.Groups[2].Value.Split(new[] { ", " }, StringSplitOptions.None).Select(a => a.Split(' ')[0]).ToArray();
                string ours = string.Join(",", events.GetEventByName(e.Name).ParamTypes.Select(t => t.ToString().ToLowerInvariant()));
                if (ours != string.Join(",", args))
                    differences.Add(e.Name + ": Halcyon " + ours + ", Second Life " + string.Join(",", args));
            }

            Assert.That(differences, Is.Empty);
        }

        [Test]
        public void EveryImplementedConstantHasSecondLifesTypeAndValueExceptTheKnownDifferences()
        {
            List<string> differences = new List<string>();
            foreach (SecondLifeName c in Of(Inventory(), 'C').Where(n => DefaultConstants.Constants.ContainsKey(n.Name)))
            {
                Match m = Regex.Match(c.Signature, @"^(\w+)(?: = (.*))?$");
                string type = m.Groups[1].Value;
                ConstantSymbol ours = DefaultConstants.Constants[c.Name];
                string ourType = ours.Type.Name.ToLowerInvariant();
                bool textType = type == "string" && (ourType == "string" || ourType == "key");
                if (!textType && ourType != type)
                {
                    differences.Add(c.Name + ": type " + ourType + ", Second Life " + type);
                    continue;
                }
                if (textType || !m.Groups[2].Success)
                    continue;
                if (!SameNumbers(m.Groups[2].Value, ours.ConstValue))
                    differences.Add(c.Name + ": " + ours.ConstValue + ", Second Life " + m.Groups[2].Value);
            }

            Assert.That(differences.Select(d => d.Substring(0, d.IndexOf(':'))), Is.EquivalentTo(KnownConstantValueDifferences),
                "the constants whose value differs from Second Life's (docs/lsl-coverage.md lists them): " + string.Join("; ", differences));
        }

        private static IEnumerable<double> Numbers(string text)
        {
            foreach (string part in text.Trim('<', '>').Split(','))
            {
                string p = part.Trim();
                if (p.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    yield return Convert.ToInt64(p.Substring(2), 16);
                else
                    yield return double.Parse(p, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        private static bool SameNumbers(string second, string ours)
        {
            double[] a = Numbers(second).ToArray();
            double[] b = Numbers(ours).ToArray();
            if (a.Length != b.Length)
                return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (Math.Abs(a[i] - b[i]) > 1e-6 * Math.Max(1.0, Math.Abs(a[i])))
                    return false;
            }
            return true;
        }
    }
}
