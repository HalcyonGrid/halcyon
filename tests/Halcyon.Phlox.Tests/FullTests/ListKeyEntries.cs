using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using LibreMetaverse;
using NUnit.Framework;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace CompilerTests.FullTests
{
    /// <summary>
    /// Which entries of a list are keys (handoff brief 69: "UUID-looking strings stay strings"). A <c>key</c> and a <c>string</c> are the same .NET string at run time, so a list marks the entries that are
    /// keys: the compiler emits <c>list.key</c> for an entry whose type in the script is <c>key</c>; a host function puts an <see cref="LSLKeyValue"/> in the list it builds; every list operation carries
    /// the marks; the marks are saved with the list. An entry is never a key because of what its text looks like. The answer of <c>llGetListEntryType</c> over these marks is tested in
    /// <c>LslKeyTypingTests</c> of the scripting tests.
    /// </summary>
    [TestFixture]
    class ListKeyEntries
    {
        private const string Uuid = "093ad249-5eae-9ed7-9585-c4a82ee98792";
        private const string Other = "11111111-2222-3333-4444-555555555555";

        private static LSLList List(params object[] entries) => new LSLList(entries);

        private static string Marks(LSLList list) => string.Concat(Enumerable.Range(0, list.Length).Select(i => list.IsKey(i) ? "K" : "-"));

        // ---- the list

        [Test]
        public void AListOfPlainEntriesHasNoKeyAndAKeyValueBecomesItsTextWithTheMark()
        {
            Assert.That(Marks(List(Uuid, 1, 2.5f)), Is.EqualTo("---"), "a string that looks like a UUID is not a key");
            Assert.That(List(Uuid).HasKeys, Is.False);

            LSLList list = List("a", new LSLKeyValue(Uuid), "b", new LSLKeyValue(Other));
            Assert.That(Marks(list), Is.EqualTo("-K-K"));
            Assert.That(list.Data, Is.EqualTo(new object[] { "a", Uuid, "b", Other }), "a key is kept as its text, the same string as a string entry");
            Assert.That(list.Members, Is.EqualTo(list.Data));
            Assert.That(list.HasKeys, Is.True);

            var entries = new List<object> { new LSLKeyValue(Uuid), "x" };
            LSLList fromList = new LSLList(entries);
            Assert.That(Marks(fromList), Is.EqualTo("K-"));
            Assert.That(entries[0], Is.InstanceOf<LSLKeyValue>(), "the caller's own list is not changed");
            Assert.That(Marks(new LSLList(new LSLKeyValue(Uuid))), Is.EqualTo("K"));
        }

        [Test]
        public void WithKeyMarksOneEntryFromTheFrontOrTheEndAndLeavesTheOriginalAlone()
        {
            LSLList list = List("a", "b", "c");
            Assert.That(Marks(list.WithKey(1)), Is.EqualTo("-K-"));
            Assert.That(Marks(list.WithKey(-1)), Is.EqualTo("--K"));
            Assert.That(Marks(list.WithKey(0).WithKey(2)), Is.EqualTo("K-K"));
            Assert.That(Marks(list), Is.EqualTo("---"), "a list is immutable");
            Assert.That(Marks(list.WithKey(3)), Is.EqualTo("---"), "no such entry: nothing");
            Assert.That(Marks(list.WithKey(-4)), Is.EqualTo("---"));
            Assert.That(Marks(new LSLList().WithKey(0)), Is.Empty);
        }

        [Test]
        public void TheMarksTravelWithTheirEntriesThroughAppendPrependAndPlus()
        {
            LSLList keys = List(new LSLKeyValue(Uuid), "s");
            LSLList plain = List("p", 7);

            Assert.That(Marks(keys.Append(plain)), Is.EqualTo("K---"));
            Assert.That(Marks(plain.Append(keys)), Is.EqualTo("--K-"));
            Assert.That(Marks(keys.Prepend(plain)), Is.EqualTo("--K-"));
            Assert.That(Marks(keys + plain), Is.EqualTo("K---"));
            Assert.That(Marks(plain + keys), Is.EqualTo("--K-"));

            Assert.That(Marks(plain.Append(new LSLKeyValue(Other))), Is.EqualTo("--K"));
            Assert.That(Marks(plain.Prepend(new LSLKeyValue(Other))), Is.EqualTo("K--"));
            Assert.That(Marks(keys.Append("x")), Is.EqualTo("K--"));
            Assert.That(Marks(keys.Prepend("x")), Is.EqualTo("-K-"));
            Assert.That(Marks(keys.Append(Uuid)), Is.EqualTo("K--"), "a string appended is a string, whatever it looks like");
            Assert.That(Marks(plain.Append(plain)), Is.EqualTo("----"));
        }

        [Test]
        public void TheMarksTravelThroughSublistsDeletionsAndSorts()
        {
            LSLList list = List("a", new LSLKeyValue(Uuid), "c", new LSLKeyValue(Other), "e");

            Assert.That(Marks(list.GetSublist(1, 3)), Is.EqualTo("K-K"));
            Assert.That(Marks(list.GetSublist(0, 0)), Is.EqualTo("-"));
            Assert.That(Marks(list.GetSublist(3, 1)), Is.EqualTo("-KK-"), "start after end: the head up to end, then the tail from start");

            Assert.That(Marks(list.DeleteSublist(0, 0)), Is.EqualTo("K-K-"));
            Assert.That(Marks(list.DeleteSublist(1, 2)), Is.EqualTo("-K-"));
            Assert.That(Marks(list.DeleteSublist(9, 9)), Is.EqualTo("-K-K-"), "nothing deleted");

            LSLList sorted = List("d", new LSLKeyValue("b"), "c", new LSLKeyValue("a")).Sort(1, 1);
            Assert.That(sorted.Data, Is.EqualTo(new object[] { "a", "b", "c", "d" }));
            Assert.That(Marks(sorted), Is.EqualTo("KK--"), "the keys a and b sort to positions 0 and 1, the strings c and d to 2 and 3");
            LSLList descending = List("d", new LSLKeyValue("b"), "c", new LSLKeyValue("a")).Sort(1, 0);
            Assert.That(descending.Data, Is.EqualTo(new object[] { "d", "c", "b", "a" }));
            Assert.That(Marks(descending), Is.EqualTo("--KK"));

            // A strided sort moves a stride as one: the key stays in its slot of the stride.
            LSLList strided = List("z", new LSLKeyValue(Uuid), "a", new LSLKeyValue(Other)).Sort(2, 1);
            Assert.That(strided.Data, Is.EqualTo(new object[] { "a", Other, "z", Uuid }));
            Assert.That(Marks(strided), Is.EqualTo("-K-K"));
        }

        [Test]
        public void ACopyKeepsTheMarks()
        {
            LSLList list = List("a", new LSLKeyValue(Uuid));
            Assert.That(Marks(new LSLList(list)), Is.EqualTo("-K"));
            Assert.That(Marks(new LSLList(list.Data, new[] { true, false })), Is.EqualTo("K-"), "marks given with the entries");
            Assert.That(Marks(new LSLList(list.Data, new[] { false, false })), Is.EqualTo("--"));
            Assert.That(Marks(new LSLList(list.Data, null)), Is.EqualTo("--"));
        }

        // ---- the bytecode

        private static string Assembly(string source)
        {
            TestListener listener = new TestListener();
            MCompilerFrontend compiler = new MCompilerFrontend(listener, true);
            CompiledScript script = compiler.Compile(source);
            Assert.That(script, Is.Not.Null, "does not compile");
            return compiler.GeneratedByteCode;
        }

        private static IEnumerable<string> Lines(string assembly) => assembly.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

        [Test]
        public void ThePositionOfEachKeyOfAListLiteralIsMarkedAfterItIsBuiltAndNoOtherIsMarked()
        {
            string asm = Assembly(@"
key gOwner;
default { state_entry() {
    key k = ""x"";
    string s = ""y"";
    list l = [k, s, 3, (key)""z"", NULL_KEY, (string)k, llGetOwner(), gOwner];
} }");
            // positions 0 (k), 3 (the cast), 4 (the constant: NULL_KEY is a key), 6 (the call) and 7 (the global)
            string[] marks = Lines(asm).Where(l => l.StartsWith("list.key", StringComparison.Ordinal)).ToArray();
            Assert.That(marks, Is.EqualTo(new[] { "list.key 0", "list.key 3", "list.key 4", "list.key 6", "list.key 7" }));
            string[] all = Lines(asm).ToArray();
            int build = Array.FindIndex(all, l => l.StartsWith("buildlist 8", StringComparison.Ordinal));
            Assert.That(all[build + 1], Is.EqualTo("list.key 0"), "the marks follow the instruction that builds the list");
        }

        [Test]
        public void AListOfNothingButStringsAndNumbersCompilesToTheSameCodeAsBefore()
        {
            string asm = Assembly(@"default { state_entry() { list l = [""a"", 1, 2.5, <1,2,3>]; string s = ""u""; l += s; l = l + ""v""; l = ""w"" + l; l += [""q""]; } }");
            Assert.That(asm, Does.Not.Contain("list.key"));
        }

        [Test]
        public void AKeyAddedToAListInAnyWayIsMarkedWhereItWentIn()
        {
            string asm = Assembly(@"
default { state_entry() {
    key k = ""x"";
    list l;
    l += k;
    l = l + k;
    l = k + l;
    l = l + (list)k;
    l = (list)k;
    l += [k];
    l = [] + l + k + ""s"";
} }");
            string[] all = Lines(asm).ToArray();
            // l += k : append, then the mark of the last entry, then the store
            int append = Array.FindIndex(all, l => l == "list.append");
            Assert.That(all[append + 1], Is.EqualTo("list.key -1"));
            Assert.That(all.Count(l => l == "list.key -1"), Is.EqualTo(3), "l += k, l + k, and the k of [] + l + k + \"s\" (the string after it is not marked)");
            int prepend = Array.FindIndex(all, l => l == "list.prepend");
            Assert.That(all[prepend + 1], Is.EqualTo("list.key 0"), "k + l: the key is the first entry");
            Assert.That(all.Count(l => l == "lcast"), Is.EqualTo(2));
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == "lcast")
                    Assert.That(all[i + 1], Is.EqualTo("list.key 0"), "(list)k");
            }
        }

        // ---- run

        private static Interpreter Run(string source)
        {
            TestListener listener = new TestListener();
            CompiledScript script = new MCompilerFrontend(listener).Compile(source);
            Assert.That(script, Is.Not.Null);
            Interpreter interpreter = new Interpreter(script, null);
            Pump(interpreter);
            EventInfo entry = interpreter.Script.FindEvent(interpreter.ScriptState.LSLState, (int)SupportedEventList.Events.STATE_ENTRY);
            interpreter.ScriptState.DoEvent(entry, new PostedEvent { EventType = SupportedEventList.Events.STATE_ENTRY, Args = new object[0] }, new object[0]);
            Pump(interpreter);
            return interpreter;
        }

        private static void Pump(Interpreter interpreter)
        {
            int guard = 0;
            while (interpreter.ScriptState.RunState == RuntimeState.Status.Running)
            {
                interpreter.Tick();
                Assert.That(++guard, Is.LessThan(100000));
            }
        }

        [Test]
        public void TheRunListHasTheMarksTheScriptGaveItAndAStringThatLooksLikeAKeyHasNone()
        {
            Interpreter i = Run(@"
list gA; list gB; list gC; list gD;
default { state_entry() {
    key k = """ + Uuid + @""";
    string s = """ + Uuid + @""";
    gA = [k, s, (key)s, (string)k, NULL_KEY, ""x""];
    gB = gA + k;
    gB = s + gB;
    gC = (list)k;
    gD += k;
    gD += s;
} }");
            Assert.That(Marks((LSLList)i.ScriptState.Globals[0]), Is.EqualTo("K-K-K-"));
            Assert.That(Marks((LSLList)i.ScriptState.Globals[1]), Is.EqualTo("-K-K-K-K"), "s in front (a string), the six entries of gA, then k");
            Assert.That(Marks((LSLList)i.ScriptState.Globals[2]), Is.EqualTo("K"));
            Assert.That(Marks((LSLList)i.ScriptState.Globals[3]), Is.EqualTo("K-"), "gD += k, then gD += s");
        }

        // ---- the saved state

        private static LSLList RoundTrip(LSLList list)
        {
            using (var stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, SerializedLSLList.FromList(list));
                stream.Position = 0;
                return ProtoBuf.Serializer.Deserialize<SerializedLSLList>(stream).ToList();
            }
        }

        [Test]
        public void ASavedListKeepsItsKeysAndAListWithNoneWritesNothingNew()
        {
            LSLList list = List("a", new LSLKeyValue(Uuid), 3, new LSLKeyValue(Other), Uuid);
            LSLList back = RoundTrip(list);
            Assert.That(back.Data, Is.EqualTo(list.Data));
            Assert.That(Marks(back), Is.EqualTo("-K-K-"));

            LSLList plain = List("a", Uuid, 3);
            Assert.That(Marks(RoundTrip(plain)), Is.EqualTo("---"), "a list saved by an earlier build, or with no key: a string that looks like a UUID is still a string");

            // Byte for byte the same as a list always was: field 1 only.
            byte[] bytes;
            using (var stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, SerializedLSLList.FromList(plain));
                bytes = stream.ToArray();
            }
            Assert.That(SerializedLSLList.FromList(plain).KeyPositions, Is.Null);
            Assert.That(bytes.Length, Is.GreaterThan(0));
            using (var stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, SerializedLSLList.FromList(list));
                Assert.That(stream.Length, Is.GreaterThan(bytes.Length));
            }
        }

        [Test]
        public void AKeyPositionOutsideTheListOfADamagedStateIsIgnored()
        {
            var serialized = SerializedLSLList.FromList(List("a", "b"));
            serialized.KeyPositions = new List<int> { 1, 5, -2 };
            Assert.That(Marks(serialized.ToList()), Is.EqualTo("-K"));
        }

        [Test]
        public void AScriptsGlobalListKeepsItsKeysThroughAFullStateRoundTrip()
        {
            Interpreter i = Run(@"
list gA;
default { state_entry() { key k = """ + Uuid + @"""; gA = [""s"", k]; } }");
            RuntimeState state = i.ScriptState;
            SerializedRuntimeState saved = SerializedRuntimeState.FromRuntimeState(state, 2);
            using (var stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, saved);
                stream.Position = 0;
                RuntimeState restored = ProtoBuf.Serializer.Deserialize<SerializedRuntimeState>(stream).ToRuntimeState();
                Assert.That(Marks((LSLList)restored.Globals[0]), Is.EqualTo("-K"));
                Assert.That(((LSLList)restored.Globals[0]).Data, Is.EqualTo(new object[] { "s", Uuid }));
            }
        }
    }
}
