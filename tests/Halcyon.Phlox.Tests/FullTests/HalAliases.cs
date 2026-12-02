using System;
using System.Collections.Generic;
using System.Linq;

using Halcyon.Phlox.Compiler;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using NUnit.Framework;

namespace CompilerTests.FullTests
{
    /// <summary>
    /// The <c>hal*</c> / <c>HAL_*</c> aliases of the <c>iw*</c> functions and <c>IW_*</c> constants (ADR phlox/0010): compiler
    /// aliases only, so a script compiles to the same bytecode whichever name it uses.
    /// </summary>
    [TestFixture]
    public class HalAliases
    {
        private sealed class Collect : ILSLListener
        {
            public readonly List<string> Errors = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Errors.Add(message); }
            public bool HasErrors() { return Errors.Count > 0; }
            public void CompilationFinished() { }
        }

        private static CompiledScript Compile(string source, out List<string> errors)
        {
            var listener = new Collect();
            CompiledScript script = new Halcyon.Phlox.Glue.CompilerFrontend(listener).Compile(source);
            errors = listener.Errors;
            return script;
        }

        private static string Literal(VarType type)
        {
            switch (type)
            {
                case VarType.Integer: return "0";
                case VarType.Float: return "0.0";
                case VarType.String: return "\"\"";
                case VarType.Key: return "NULL_KEY";
                case VarType.Vector: return "<0.0, 0.0, 0.0>";
                case VarType.Rotation: return "<0.0, 0.0, 0.0, 1.0>";
                case VarType.List: return "[]";
                default: throw new InvalidOperationException(type.ToString());
            }
        }

        private static string CallOf(string name, FunctionSig sig)
        {
            return "default { state_entry() { " + name + "(" + string.Join(", ", sig.ParamTypes.Select(Literal)) + "); } }";
        }

        private static void AssertSame(CompiledScript a, CompiledScript b, string what)
        {
            Assert.That(a, Is.Not.Null, what + " (iw) compiles");
            Assert.That(b, Is.Not.Null, what + " (hal) compiles");
            Assert.That(b.ByteCode, Is.EqualTo(a.ByteCode), what + ": bytecode");
            Assert.That(b.NumGlobals, Is.EqualTo(a.NumGlobals), what + ": globals");
            Assert.That(b.ConstPool.Select(o => o?.ToString()).ToArray(), Is.EqualTo(a.ConstPool.Select(o => o?.ToString()).ToArray()), what + ": constants");
        }

        private static IEnumerable<FunctionSig> IwFunctions() =>
            Defaults.SystemMethods.Values.Where(sig => sig.FunctionName.StartsWith("iw", StringComparison.Ordinal)).OrderBy(sig => sig.TableIndex);

        public static IEnumerable<TestCaseData> IwFunctionCases() =>
            IwFunctions().Select(sig => new TestCaseData(sig.FunctionName).SetName("Function " + sig.FunctionName));

        [TestCaseSource(nameof(IwFunctionCases))]
        public void AHalFunctionCompilesToTheSameBytecodeAsItsIwOriginal(string iwName)
        {
            FunctionSig sig = Defaults.SystemMethods[iwName];
            string halName = "hal" + iwName.Substring(2);

            CompiledScript viaIw = Compile(CallOf(iwName, sig), out var iwErrors);
            CompiledScript viaHal = Compile(CallOf(halName, sig), out var halErrors);

            Assert.That(iwErrors, Is.Empty, "iw: " + string.Join("; ", iwErrors));
            Assert.That(halErrors, Is.Empty, "hal: " + string.Join("; ", halErrors));
            AssertSame(viaIw, viaHal, iwName);
        }

        public static IEnumerable<TestCaseData> IwConstantCases() =>
            DefaultConstants.Constants.Keys.Where(k => k.StartsWith("IW_", StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal)
                .Select(k => new TestCaseData(k).SetName("Constant " + k));

        [TestCaseSource(nameof(IwConstantCases))]
        public void AHalConstantCompilesToTheSameBytecodeAsItsIwOriginal(string iwName)
        {
            string halName = "HAL_" + iwName.Substring(3);
            string Script(string name) => "default { state_entry() { llOwnerSay((string)" + name + "); } }";

            CompiledScript viaIw = Compile(Script(iwName), out var iwErrors);
            CompiledScript viaHal = Compile(Script(halName), out var halErrors);

            Assert.That(iwErrors, Is.Empty, "iw: " + string.Join("; ", iwErrors));
            Assert.That(halErrors, Is.Empty, "hal: " + string.Join("; ", halErrors));
            AssertSame(viaIw, viaHal, iwName);
        }

        [Test]
        public void EveryIwFunctionAndConstantHasItsAlias()
        {
            // the generic rule: the tables above run over every iw function and IW_ constant, so this only guards the counts
            Assert.That(IwFunctions().Count(), Is.GreaterThan(0));
            Assert.That(IwConstantCases().Count(), Is.GreaterThan(0));
        }

        [Test]
        public void EveryNameOfTheOwnersBranchWorks()
        {
            var problems = new List<string>();
            foreach (string halName in HalAliasBranchNames.Functions)
            {
                string iwName = "iw" + halName.Substring(3);
                if (!Defaults.SystemMethods.TryGetValue(iwName, out FunctionSig sig)) { problems.Add(halName + ": no " + iwName); continue; }
                Compile(CallOf(halName, sig), out var errors);
                if (errors.Count > 0) problems.Add(halName + ": " + errors[0]);
            }
            foreach (string halName in HalAliasBranchNames.Constants)
            {
                string iwName = "IW_" + halName.Substring(4);
                if (!DefaultConstants.Constants.ContainsKey(iwName)) { problems.Add(halName + ": no " + iwName); continue; }
                Compile("default { state_entry() { llOwnerSay((string)" + halName + "); } }", out var errors);
                if (errors.Count > 0) problems.Add(halName + ": " + errors[0]);
            }

            Assert.That(problems, Is.Empty);
        }

        // ---- the rules of the amendment of 2026-11-24 (ADR phlox/0010, "What is added", items 1 to 3) ----

        private static bool IsHalName(string name)
        {
            return name.Length > 3 && name.StartsWith("hal", StringComparison.Ordinal);
        }

        /// <summary>The functions of the tables that are written <c>hal...</c>: with no <c>iw</c> original (an alias is never in the table), so each is hal-only.</summary>
        private static IEnumerable<string> HalOnlyFunctions() => Defaults.SystemMethods.Keys.Where(IsHalName).OrderBy(k => k, StringComparer.Ordinal);

        private static IEnumerable<string> HalOnlyConstants() =>
            DefaultConstants.Constants.Keys.Where(k => k.StartsWith("HAL", StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal);

        /// <summary>(a) The owner's branch had these 81 functions and 85 constants, and every one of them is an alias of an <c>iw</c> name.</summary>
        [Test]
        public void TheBranchsNamesAreAllAliasesOfIwNames()
        {
            Assert.That(IwFunctions().Select(sig => "hal" + sig.FunctionName.Substring(2)), Is.SupersetOf(HalAliasBranchNames.Functions));
            Assert.That(IwConstantCases().Select(c => "HAL_" + ((string)c.Arguments[0]).Substring(3)), Is.SupersetOf(HalAliasBranchNames.Constants));
        }

        /// <summary>
        /// (b) No <c>iw</c> function or <c>IW_</c> constant is added (item 3): the tables hold no <c>iw</c> name that is not in the fixed list of today's. A new function or constant takes the <c>hal</c> /
        /// <c>HAL_</c> prefix alone, and the owner decides if the rule is ever lifted.
        /// </summary>
        [Test]
        public void NoIwNameIsAddedAfterTheFixedList()
        {
            Assert.That(IwFunctions().Select(sig => sig.FunctionName).Except(IwNamesOfTheAmendment.Functions), Is.Empty, "an iw function that is not in the fixed list: no iw name is added, name it hal...");
            Assert.That(IwConstantCases().Select(c => (string)c.Arguments[0]).Except(IwNamesOfTheAmendment.Constants), Is.Empty, "an IW_ constant that is not in the fixed list: no IW_ name is added, name it HAL_...");
            Assert.That(IwNamesOfTheAmendment.Functions.Length, Is.EqualTo(81));
            Assert.That(IwNamesOfTheAmendment.Constants.Length, Is.EqualTo(85));
        }

        /// <summary>(c) A <c>hal</c>-only function or constant is legitimate, and starts <c>hal</c> and an upper-case letter, or <c>HAL_</c>.</summary>
        [Test]
        public void AHalOnlyNameStartsHalAndACapitalLetterOrHalUnderscore()
        {
            Assert.That(HalOnlyFunctions().Where(n => !char.IsUpper(n[3])), Is.Empty, "a function that starts hal must go on with a capital letter");
            Assert.That(HalOnlyConstants().Where(n => !n.StartsWith("HAL_", StringComparison.Ordinal)), Is.Empty, "a constant that starts HAL must go on with an underscore");
        }

        /// <summary>(c) And it compiles, with its own signature, as an ordinary system function (the compiler needs nothing for it).</summary>
        [Test]
        public void EveryHalOnlyFunctionAndConstantCompiles()
        {
            var problems = new List<string>();
            foreach (string name in HalOnlyFunctions())
            {
                Compile(CallOf(name, Defaults.SystemMethods[name]), out var errors);
                if (errors.Count > 0) problems.Add(name + ": " + errors[0]);
            }

            foreach (string name in HalOnlyConstants())
            {
                Compile("default { state_entry() { llOwnerSay((string)" + name + "); } }", out var errors);
                if (errors.Count > 0) problems.Add(name + ": " + errors[0]);
            }

            Assert.That(problems, Is.Empty);
        }

        /// <summary>(d) A <c>hal</c>-only name is never the alias of an <c>iw</c> name: it would be defined twice.</summary>
        [Test]
        public void NoHalOnlyNameIsTheAliasOfAnIwName()
        {
            HashSet<string> aliases = new HashSet<string>(IwFunctions().Select(sig => Halcyon.Phlox.Compiler.HalAliases.ForFunction(sig.FunctionName)));
            Assert.That(HalOnlyFunctions().Where(aliases.Contains), Is.Empty, "a hal-only function that is the alias of an iw function");

            HashSet<string> constantAliases = new HashSet<string>(IwConstantCases().Select(c => Halcyon.Phlox.Compiler.HalAliases.ForConstant((string)c.Arguments[0])));
            Assert.That(HalOnlyConstants().Where(constantAliases.Contains), Is.Empty, "a HAL_ constant that is the alias of an IW_ constant");
        }

        /// <summary>The new controls of the air and the sea are there, hal-only (a check that the guards above see something).</summary>
        [Test]
        public void TheAirControlsAreTheHalOnlyNamesTheGuardsSee()
        {
            Assert.That(HalOnlyFunctions(), Does.Contain("halSetFluidModel").And.Contain("halGetFluidModel").And.Contain("halGetRollingResistance"));
            Assert.That(HalOnlyConstants(), Does.Contain("HAL_DEFAULT"));
        }

        [Test]
        public void TheIwNamesStillCompileWithoutAWarning()
        {
            CompiledScript script = Compile("default { state_entry() { integer x = iwIntRand(5); string s = iwReverseString(\"abc\"); llOwnerSay((string)IW_DELIVER_OK); } }", out var errors);

            Assert.That(script, Is.Not.Null);
            Assert.That(errors, Is.Empty);
        }

        [Test]
        public void AScriptMayMixBothSpellings()
        {
            CompiledScript mixed = Compile("default { state_entry() { integer x = iwIntRand(5); integer y = halIntRand(5); llOwnerSay((string)(HAL_DELIVER_OK + IW_DELIVER_OK)); } }", out var errors);
            CompiledScript plain = Compile("default { state_entry() { integer x = iwIntRand(5); integer y = iwIntRand(5); llOwnerSay((string)(IW_DELIVER_OK + IW_DELIVER_OK)); } }", out var plainErrors);

            Assert.That(errors, Is.Empty);
            Assert.That(plainErrors, Is.Empty);
            AssertSame(plain, mixed, "mixed");
        }

        [Test]
        public void AHalNameThatIsNotAliasedIsStillUndefined()
        {
            CompiledScript script = Compile("default { state_entry() { halNoSuchThing(); } }", out var errors);

            Assert.That(script, Is.Null);
            Assert.That(errors.Any(e => e.Contains("halNoSuchThing")), Is.True, string.Join("; ", errors));
        }

        [Test]
        public void ALlFunctionIsNotGivenAHalName()
        {
            CompiledScript script = Compile("default { state_entry() { halSin(1.0); } }", out _);

            Assert.That(script, Is.Null, "only iw functions have hal aliases");
        }
    }
}
