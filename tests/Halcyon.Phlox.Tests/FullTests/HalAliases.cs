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

        [Test]
        public void NoHalNameExistsThatTheBranchDidNotHave()
        {
            Assert.That(IwFunctions().Select(sig => "hal" + sig.FunctionName.Substring(2)), Is.SupersetOf(HalAliasBranchNames.Functions));
            var extraFunctions = IwFunctions().Select(sig => "hal" + sig.FunctionName.Substring(2)).Except(HalAliasBranchNames.Functions).ToList();
            var extraConstants = IwConstantCases().Select(c => "HAL_" + ((string)c.Arguments[0]).Substring(3)).Except(HalAliasBranchNames.Constants).ToList();

            // A later iw function or constant gets its alias by the same rule; this lists it so the addition is deliberate.
            Assert.That(extraFunctions, Is.Empty, "iw functions added since the branch (their hal aliases follow automatically; add them to HalAliasBranchNames)");
            Assert.That(extraConstants, Is.Empty, "IW_ constants added since the branch (their HAL_ aliases follow automatically; add them to HalAliasBranchNames)");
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
