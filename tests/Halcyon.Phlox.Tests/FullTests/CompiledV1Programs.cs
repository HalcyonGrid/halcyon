using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Tests.Harness;
using Halcyon.Phlox.VM;
using NUnit.Framework;

namespace CompilerTests.FullTests
{
    /// <summary>
    /// The guard of the standing rule (ADR 0047 amendment 2026-11-24): the VM executes every compiler-output version from the oldest supported to the current, and the instruction set only grows.
    /// <c>CompiledV1/programs</c> holds programs compiled by the version-1 compiler (the last build before <c>list.key</c>, which made version 2) and the record of each run on the version-1 VM, made
    /// by <see cref="ScriptRun"/> (CompiledV1/README.md says how). Every test here must stay green for as long as version 1 is supported. A change to the VM that moves a result is a break of saved
    /// script state, not of a test: it is a major-version event and raises <c>OldestSupportedCompilerOutputVersion</c> (<c>src/Halcyon.Phlox/AGENTS.md</c>).
    /// </summary>
    [TestFixture]
    class CompiledV1Programs
    {
        internal static string FixtureDirectory => Path.Combine(TestContext.CurrentContext.TestDirectory, "CompiledV1");

        public static IEnumerable<string> ProgramNames()
        {
            string directory = Path.Combine(AppContext.BaseDirectory, "CompiledV1", "programs");
            return Directory.GetFiles(directory, "*.plx").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }

        /// <summary>The compiled program as a version-1 install saved it (the protobuf of <see cref="SerializedScript"/>).</summary>
        internal static CompiledScript LoadProgram(string name)
        {
            using (FileStream file = File.OpenRead(Path.Combine(FixtureDirectory, "programs", name + ".plx")))
                return ProtoBuf.Serializer.Deserialize<SerializedScript>(file).ToCompiledScript();
        }

        [Test]
        public void TheSetIsAboutFortyProgramsAndEachHasItsRecordedRun()
        {
            string[] names = ProgramNames().ToArray();

            Assert.That(names.Length, Is.GreaterThanOrEqualTo(40));
            foreach (string name in names)
                Assert.That(File.Exists(Path.Combine(FixtureDirectory, "programs", name + ".golden")), Is.True, name + " has no recorded run");
        }

        [TestCaseSource(nameof(ProgramNames))]
        public void AProgramCompiledByTheVersionOneCompilerDoesOnTheCurrentVMWhatItDidOnTheVersionOneVM(string name)
        {
            CompiledScript program = LoadProgram(name);
            string recorded = File.ReadAllText(Path.Combine(FixtureDirectory, "programs", name + ".golden"));

            ScriptRun run = ScriptRun.Start(program);
            run.RunAll();

            Assert.That(string.Join("\n", run.Log) + "\n", Is.EqualTo(recorded));
        }

        [Test]
        public void TheFixturesAreOldCodeThatTheCurrentCompilerWouldNotEmitForTheProgramsThatPutAKeyInAList()
        {
            // If a fixture were a program of the current compiler the guard would prove nothing. The programs that put a key in a list are the ones version 2 changed (list.key follows each list built or
            // added to): their compiled code is different now. (Any later compiler change may move more of them; these three must stay different for as long as they hold keys.)
            foreach (string name in new[] { "key-list-roundtrip", "list-strings-key", "programs-list-key-entries" })
            {
                CompiledScript old = LoadProgram(name);
                Halcyon.Phlox.Glue.CompilerFrontend frontend = new Halcyon.Phlox.Glue.CompilerFrontend(new TestListener());
                CompiledScript current = frontend.Compile(File.ReadAllText(Path.Combine(FixtureDirectory, "lsl", name + ".lsl")));

                Assert.That(current, Is.Not.Null, name);
                Assert.That(old.ByteCode, Is.Not.EqualTo(current.ByteCode), name + ": the current compiler emits the same code as the fixture");
            }
        }

        [Test]
        public void TheInstructionSetOnlyGrows()
        {
            // opcodes-v1.txt is the instruction set of the version-1 compiler, name and number. An instruction is never removed, renumbered or changed to mean something else; a new one goes after the
            // last (and a later compiler-output version adds its own list beside this one).
            string[] expected = File.ReadAllLines(Path.Combine(FixtureDirectory, "opcodes-v1.txt")).Where(l => l.Trim().Length > 0).ToArray();
            Dictionary<string, int> now = Enum.GetValues(typeof(Halcyon.Phlox.Types.OpCode)).Cast<Halcyon.Phlox.Types.OpCode>().ToDictionary(o => o.ToString(), o => (int)o);

            Assert.That(expected.Length, Is.GreaterThan(100));
            foreach (string line in expected)
            {
                string[] parts = line.Split(' ');
                Assert.That(now.ContainsKey(parts[0]), Is.True, "instruction " + parts[0] + " was removed or renamed");
                Assert.That(now[parts[0]], Is.EqualTo(int.Parse(parts[1])), "instruction " + parts[0] + " was renumbered");
            }
        }
    }
}
