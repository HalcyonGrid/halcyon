using System;
using System.Globalization;
using System.IO;
using System.Linq;

using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using LibreMetaverse;
using NUnit.Framework;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace CompilerTests.FullTests
{
    [TestFixture]
    class ModernCompiler
    {
        private const string FloatScript = @"default
        {
            state_entry()
            {
                float value = 1.25;
            }
        }";

        [Test]
        public void FloatLiteralUsesDotDecimalUnderFrenchCulture()
        {
            CultureInfo originalCulture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                TestListener listener = new TestListener();
                MCompilerFrontend compiler = new MCompilerFrontend(listener);

                var script = compiler.Compile(FloatScript);

                Assert.That(listener.ErrorCount, Is.Zero);
                Assert.That(script, Is.Not.Null);
                Assert.That(script.ConstPool.OfType<float>(), Does.Contain(1.25f));
            }
            finally
            {
                CultureInfo.CurrentCulture = originalCulture;
            }
        }

        [Test]
        public void EmbeddedCompilerTemplatesWorkOutsideApplicationDirectory()
        {
            string originalDirectory = Directory.GetCurrentDirectory();
            DirectoryInfo temporaryDirectory = Directory.CreateTempSubdirectory();
            try
            {
                Directory.SetCurrentDirectory(temporaryDirectory.FullName);
                TestListener listener = new TestListener();
                MCompilerFrontend compiler = new MCompilerFrontend(listener);

                var script = compiler.Compile(FloatScript);

                Assert.That(listener.ErrorCount, Is.Zero);
                Assert.That(script, Is.Not.Null);
            }
            finally
            {
                Directory.SetCurrentDirectory(originalDirectory);
                temporaryDirectory.Delete(true);
            }
        }

        [Test]
        public void InvalidLexicalCharacterRejectsTheScript()
        {
            TestListener listener = new TestListener();
            MCompilerFrontend compiler = new MCompilerFrontend(listener);
            const string invalidScript = @"default { state_entry() { integer value = 1; $ } }";

            var script = compiler.Compile(invalidScript);

            Assert.That(script, Is.Null);
            Assert.That(listener.ErrorCount, Is.GreaterThan(0));
        }

        [Test]
        public void FailedCompileClearsBytecodeFromPreviousCompile()
        {
            TestListener listener = new TestListener();
            MCompilerFrontend compiler = new MCompilerFrontend(listener, true);

            Assert.That(compiler.Compile(FloatScript), Is.Not.Null);
            Assert.That(compiler.GeneratedByteCode, Is.Not.Null.And.Not.Empty);

            listener.Reset();
            Assert.That(compiler.Compile("default {"), Is.Null);
            Assert.That(compiler.GeneratedByteCode, Is.Null);
        }

        [Test]
        public void LibreMetaverseImmutableVectorsAndRotationsRoundTripThroughProtobuf()
        {
            Vector3 vector = new Vector3(1.25f, -2.5f, 3.75f);
            Quaternion rotation = new Quaternion(0.1f, 0.2f, 0.3f, 0.9f);

            SerializedLSLPrimitive[] values =
            {
                SerializedLSLPrimitive.FromPrimitive(vector),
                SerializedLSLPrimitive.FromPrimitive(rotation)
            };

            using (MemoryStream stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, values);
                stream.Position = 0;
                SerializedLSLPrimitive[] restored = ProtoBuf.Serializer.Deserialize<SerializedLSLPrimitive[]>(stream);

                Assert.That(restored[0].Value, Is.EqualTo(vector));
                Assert.That(restored[1].Value, Is.EqualTo(rotation));
            }
        }

        [Test]
        public void ChainedComparisonsEvaluateLeftToRight()
        {
            // Defect fixed in brief 22: Gen.g had no rule for a comparison whose left operand
            // was another comparison, so these failed to compile with tree-parser noise.
            const string script = @"integer a = 1 == 2 != 3;
                integer b = 3 < 2 < 1;
                integer c = 1 == 1 == 2;
                integer d = 2 > 1 >= 1;
                default { state_entry() { } }";

            TestListener listener = new TestListener();
            var compiled = new MCompilerFrontend(listener).Compile(script);
            Assert.That(listener.ErrorMessages(), Is.Empty);
            Assert.That(compiled, Is.Not.Null);

            var interpreter = CompilerTests.InterpRunner.Run(compiled);
            Assert.That(interpreter.ScriptState.Globals, Is.EqualTo(new object[] { 1, 1, 0, 1 }));
        }

        [TestCase(@"llOwnerSay(""x""(1));", @"line 3:15 Only a function can be called, not ""x""")]
        [TestCase(@"float f = llGetTime()(1);", "line 3:14 Only a function can be called, not llGetTime()")]
        public void CallingSomethingOtherThanAFunctionIsATypeError(string statement, string message)
        {
            // Defect fixed in brief 22: the type pass skipped these and the generator failed with
            // ANTLR 3 tree-parser noise.
            TestListener listener = new TestListener();
            var compiled = new MCompilerFrontend(listener).Compile("f()\n{\n    " + statement + "\n}\ndefault { state_entry() { } }");
            Assert.That(compiled, Is.Null);
            Assert.That(listener.ErrorMessages(), Does.StartWith(message));
        }

        [Test]
        public void EmptyStringLiteralIsEmpty()
        {
            // Defect fixed in brief 22: with the 3.5.1 ANTLR 3 runtime, Assembler.g turned "" into
            // the string "<EOF>". InWorldz shipped with runtime 3.3.1, under which it was "".
            TestListener listener = new TestListener();
            var compiled = new MCompilerFrontend(listener).Compile(@"string a = """"; list b = [""""]; default { state_entry() { } }");
            Assert.That(compiled, Is.Not.Null);
            Assert.That(compiled.ConstPool, Does.Not.Contain("<EOF>"));

            var interpreter = CompilerTests.InterpRunner.Run(compiled);
            Assert.That(interpreter.ScriptState.Globals[0], Is.EqualTo(""));
            Assert.That(((Halcyon.Phlox.Types.LSLList)interpreter.ScriptState.Globals[1]).Members, Is.EqualTo(new object[] { "" }));
        }
    }
}
