using System.Collections.Generic;
using System.Text;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.VM;
using Halcyon.Phlox.Types;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What a script and a notecard that were stored with one trailing NUL (a stock Firestorm 7.2.5 viewer appends it to every buffered upload, and a grid that did not strip it stored it) do when
    /// they are read: the compile that follows a save and the one that runs a script from the asset both hand <c>Utils.BytesToString</c> of the stored bytes to the compiler, and a notecard is
    /// read line by line by <c>NotecardCache</c>. The grid now strips the NUL when it stores a save; this holds what is already stored.
    /// </summary>
    [TestFixture]
    public class TrailingNulReadTests
    {
        private sealed class Listener : ILSLListener
        {
            public readonly List<string> Errors = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Errors.Add(message); }
            public bool HasErrors() { return Errors.Count > 0; }
            public void CompilationFinished() { }
        }

        private const string Script = "default\n{\n    state_entry()\n    {\n        llOwnerSay(\"Hello\");\n    }\n}\n";

        private static CompiledScript Compile(string source, out Listener listener)
        {
            listener = new Listener();
            return new CompilerFrontend(listener).Compile(source);
        }

        [Test]
        public void AScriptStoredWithATrailingNulCompilesAsTheScriptWithoutIt()
        {
            CompiledScript plain = Compile(Utils.BytesToString(Encoding.UTF8.GetBytes(Script)), out Listener plainListener);
            CompiledScript stored = Compile(Utils.BytesToString(Encoding.UTF8.GetBytes(Script + "\0")), out Listener storedListener);

            Assert.That(plainListener.Errors, Is.Empty);
            Assert.That(storedListener.Errors, Is.Empty, "no error for the NUL");
            Assert.That(stored, Is.Not.Null);
            Assert.That(plain, Is.Not.Null);
        }

        [Test]
        public void ANotecardStoredWithATrailingNulIsReadLineForLine()
        {
            string text = "first line\nsecond line";
            byte[] plain = Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + Encoding.UTF8.GetByteCount(text) + "\n" + text + "}\n");
            byte[] stored = new byte[plain.Length + 1];
            plain.CopyTo(stored, 0);

            Assert.That(Lines(stored), Is.EqualTo(Lines(plain)));
            Assert.That(Lines(stored), Is.EqualTo(new[] { "first line", "second line" }));
        }

        private static string[] Lines(byte[] data)
        {
            UUID id = UUID.Random();
            NotecardCache.Cache(id, data);
            int count = NotecardCache.GetLines(id);
            string[] lines = new string[count];
            for (int i = 0; i < count; i++)
                lines[i] = NotecardCache.GetLine(id, i, 0, 1000);
            return lines;
        }
    }
}
