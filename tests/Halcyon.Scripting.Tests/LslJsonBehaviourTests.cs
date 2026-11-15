using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Configuration;
using Halcyon.Phlox.Types;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Region.Framework.Scenes;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// Replays Fixtures/lsl-json.txt and Fixtures/lsl-json-differences.txt against llJson2List,
    /// llJsonGetValue, llJsonValueType, llJsonSetValue and llList2Json. Together the two files are the
    /// recording of the old LitJson-based implementation over one corpus: the first holds the inputs on
    /// which the System.Text.Json implementation answers the same, the second those on which it deliberately
    /// answers differently, each with the old answer beside the new one (ADR scripting/0001).
    /// Read the header of a file for the format.
    /// </summary>
    [TestFixture]
    public class LslJsonBehaviourTests
    {
        private LSLSystemAPI api;
        private Scene world;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("InWorldz.Phlox");
            world = SceneHelper.CreateScene(9002, 1000, 1000);
            api = new LSLSystemAPI(new MockScriptEngine(world, configSource), null, 0, UUID.Zero);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            SceneHelper.TearDownScene(world);
        }

        private static string RepositoryRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null);
            return dir.FullName;
        }

        private static IEnumerable<TestCaseData> Cases(string fixture)
        {
            string root = RepositoryRoot();
            int number = 0;
            foreach (string line in File.ReadAllLines(Path.Combine(root, "tests/Halcyon.Scripting.Tests/Fixtures", fixture), Encoding.UTF8))
            {
                number++;
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string name = line.Length > 110 ? line.Substring(0, 110) + "..." : line;
                yield return new TestCaseData(line).SetName(fixture + ":" + number + " " + name);
            }
        }

        public static IEnumerable<TestCaseData> RecordedBehaviour() => Cases("lsl-json.txt");

        public static IEnumerable<TestCaseData> DocumentedDifferences() => Cases("lsl-json-differences.txt");

        [TestCaseSource(nameof(RecordedBehaviour))]
        public void AnswersAsLitJsonDid(string line)
        {
            Replay(line);
        }

        // Where System.Text.Json (ADR scripting/0001) deliberately answers differently from LitJson; the old answer is in the file.
        [TestCaseSource(nameof(DocumentedDifferences))]
        public void AnswersDifferentlyFromLitJsonOnPurpose(string line)
        {
            Replay(line);
        }

        // LitJson recursed without limit; the reader here stops at 1000 levels, which is far more than a script writes
        // and a hostile document cannot push the stack past.
        [Test]
        public void NestingIsBoundedNotFatal()
        {
            string ok = new string('[', 900) + new string(']', 900);
            Assert.That(api.llJsonGetValue(ok, new LSLList()), Is.EqualTo(ok));

            foreach (int depth in new[] { 1001, 5000 })
            {
                string deep = new string('[', depth) + new string(']', depth);
                Assert.That(api.llJsonGetValue(deep, new LSLList()), Is.EqualTo(OpenSim.Region.ScriptEngine.Shared.ScriptBase.ScriptBaseClass.JSON_INVALID));
                Assert.That(api.llJsonSetValue(deep, new LSLList(new object[] { 0 }), "x"), Is.EqualTo(OpenSim.Region.ScriptEngine.Shared.ScriptBase.ScriptBaseClass.JSON_INVALID));
                // not JSON as far as llJson2List can tell, so it comes back as the text itself
                Assert.That(api.llJson2List(deep).Data, Is.EqualTo(new object[] { deep }));
            }
        }

        private void Replay(string line)
        {
            int arrow = FindArrow(line);
            string call = line.Substring(0, arrow);
            string expected = line.Substring(arrow + 4);
            int note = expected.IndexOf("  # LitJson: ", StringComparison.Ordinal);
            if (note >= 0)
                expected = expected.Substring(0, note); // what LitJson returned, kept for the reader
            Assert.That(Run(call), Is.EqualTo(expected), line);
        }

        // The first " => " outside a quoted string.
        private static int FindArrow(string line)
        {
            int i = 0;
            while (i < line.Length)
            {
                if (line[i] == '"')
                {
                    ReadQuoted(line, ref i);
                    continue;
                }
                if (string.CompareOrdinal(line, i, " => ", 0, 4) == 0)
                    return i;
                i++;
            }
            throw new FormatException("no ' => ' in " + line);
        }

        private string Run(string call)
        {
            int i = call.IndexOf(' ');
            string kind = call.Substring(0, i);
            i++;
            switch (kind)
            {
                case "J2L":
                {
                    string text = ReadQuoted(call, ref i);
                    return FormatList(api.llJson2List(text));
                }
                case "GET":
                case "TYPE":
                {
                    string json = ReadQuoted(call, ref i);
                    LSLList spec = new LSLList(ReadSpec(call, ref i));
                    string result = kind == "GET" ? api.llJsonGetValue(json, spec) : api.llJsonValueType(json, spec);
                    return Quote(result);
                }
                case "SET":
                {
                    string json = ReadQuoted(call, ref i);
                    LSLList spec = new LSLList(ReadSpec(call, ref i));
                    i++;
                    string value = ReadQuoted(call, ref i);
                    return Quote(api.llJsonSetValue(json, spec, value));
                }
                case "L2J":
                {
                    string type = ReadQuoted(call, ref i);
                    i++;
                    LSLList items = new LSLList(ReadSpec(call, ref i));
                    return Quote(api.llList2Json(type, items));
                }
                default:
                    throw new FormatException("unknown kind " + kind);
            }
        }

        // ---- the little notation of the fixture files ----

        private static string ReadQuoted(string s, ref int i)
        {
            if (s[i] != '"')
                throw new FormatException("expected a quote at " + i + " in " + s);
            var sb = new StringBuilder();
            i++;
            while (s[i] != '"')
            {
                char c = s[i++];
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                char e = s[i++];
                if (e == 'u')
                {
                    sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                }
                else
                {
                    sb.Append(e);
                }
            }
            i++;
            return sb.ToString();
        }

        private static string Quote(string s)
        {
            if (s == null)
                return "<null>";
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c >= ' ' && c <= '~') sb.Append(c);
                else sb.Append("\\u").Append(((int)c).ToString("x4"));
            }
            return sb.Append('"').ToString();
        }

        // [s"a",i0,f1.5,v<1, 2, 3>,r<0, 0, 0, 1>] -> the objects an LSL list holds.
        private static object[] ReadSpec(string s, ref int i)
        {
            while (s[i] == ' ') i++;
            if (s[i] != '[')
                throw new FormatException("expected [ at " + i + " in " + s);
            i++;
            var items = new List<object>();
            while (s[i] != ']')
            {
                if (s[i] == ',') { i++; continue; }
                char tag = s[i++];
                switch (tag)
                {
                    case 's':
                        items.Add(ReadQuoted(s, ref i));
                        break;
                    case 'i':
                    case 'f':
                    {
                        int start = i;
                        while (s[i] != ',' && s[i] != ']') i++;
                        string token = s.Substring(start, i - start);
                        if (tag == 'i') items.Add(int.Parse(token, CultureInfo.InvariantCulture));
                        else items.Add(float.Parse(token, CultureInfo.InvariantCulture));
                        break;
                    }
                    case 'v':
                    case 'r':
                    {
                        int end = s.IndexOf('>', i);
                        float[] n = s.Substring(i + 1, end - i - 1).Split(',').Select(p => float.Parse(p.Trim(), CultureInfo.InvariantCulture)).ToArray();
                        i = end + 1;
                        if (tag == 'v') items.Add(new Vector3(n[0], n[1], n[2]));
                        else items.Add(new Quaternion(n[0], n[1], n[2], n[3]));
                        break;
                    }
                    default:
                        throw new FormatException("unknown element tag " + tag + " in " + s);
                }
            }
            i++;
            return items.ToArray();
        }

        private static string FormatElement(object o)
        {
            switch (o)
            {
                case string s: return "s" + Quote(s);
                case int n: return "i" + n.ToString(CultureInfo.InvariantCulture);
                case float f: return "f" + f.ToString("R", CultureInfo.InvariantCulture);
                case Vector3 v: return "v" + v;
                case Quaternion q: return "r" + q;
                default: return o.GetType().Name + ":" + o;
            }
        }

        private static string FormatList(LSLList list)
        {
            return "[" + string.Join(", ", list.Data.Select(FormatElement)) + "]";
        }
    }
}
