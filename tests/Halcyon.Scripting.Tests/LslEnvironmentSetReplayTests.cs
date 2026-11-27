using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.CoreModules.World.Permissions;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Replays <c>tests/Fixtures/sl-environment-set.txt</c>: the case lines of the Second Life check 16-llsetenvironment (suite <c>environment-set 2</c>) and the answers Second Life gave on 2026-11-26 (handoff brief 96).
    /// The check ran with a script whose owner is an estate manager of the region and owns none of the parcels the cases name, so the answer to a parcel is <c>-9</c> whatever the rule list says;
    /// the region cases (position <c>&lt;-1,-1,z&gt;</c>) are the measured part. The replay gives each case to Halcyon the way the harness does (a script that makes the calls, reads the rule back, and
    /// puts the answer in the harness's own token form) in a region with the real permissions module and the extended environment module, a script owner who is an estate manager, and three parcels that
    /// someone else owns. A line where Halcyon answers differently carries a <c>D|id|answer|reason</c> line after its <c>R</c> line (Halcyon's present answer): the test pins it, so a change shows
    /// at once, and an Explicit test expects Second Life's answer for them (run it to list what is still different). The owner decides each; when Halcyon is aligned the <c>D</c> line goes.
    /// A case whose Second Life answer holds <c>-8</c> (ENV_THROTTLE, still answered after the harness waited ten times a second) is not compared: Halcyon's throttle has its own numbers.
    /// </summary>
    [TestFixture]
    public class LslEnvironmentSetReplayTests
    {
        private const string Fixture = "sl-environment-set.txt";

        private Scene world;
        private MockScriptEngine engine;
        private ExtEnvironmentModule module;
        private long now;
        private SceneObjectPart host;
        private UUID texKey;

        private readonly UUID manager = UUID.Random();
        private readonly UUID someoneElse = UUID.Random();

        private sealed class Chat : IWorldComm
        {
            public void SetWorkArrivedDelegate(Halcyon.Region.Framework.Interfaces.WorkArrivedDelegate workArrived) { }
            public int Listen(uint LocalID, UUID itemID, UUID hostID, int channel, string name, UUID id, string msg) { return 0; }
            public void DeliverMessage(ChatTypeEnum type, int channel, string name, UUID id, string msg, UUID DestID) { }
            public bool HasMessages() { return false; }
            public IWorldCommListenerInfo GetNextMessage() { return null; }
            public void ListenControl(UUID itemID, int handle, int active) { }
            public void ListenRemove(UUID itemID, int handle) { }
            public void DeleteListener(UUID itemID) { }
            public object[] GetSerializationData(UUID itemID) { return null; }
            public void CreateFromData(uint localID, UUID itemID, UUID hostID, object[] data) { }
            public bool UUIDIsPrim(UUID id) { return false; }
        }

        private sealed class Errors : ILSLListener
        {
            public readonly List<string> Messages = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Messages.Add(message); }
            public bool HasErrors() { return Messages.Count > 0; }
            public void CompilationFinished() { }
        }

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            now = 9_000_000;
            var configSource = new ConfigSource();
            configSource.AddConfig("Phlox");
            world = SceneHelper.CreateFullScene(9297, 1000, 1000);
            var profiles = ((TestCommunicationsManager)world.CommsManager).Profiles;
            ConfigSource startup = new ConfigSource();
            IConfig config = startup.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            config.Set("allow_grid_gods", true);
            new PermissionsModule().Initialize(world, startup);
            profiles.Set(manager, 0);
            world.RegionInfo.EstateSettings.AddEstateManager(manager);

            // Three parcels, as the check's three parcel points were: none is the script owner's.
            ILandChannel channel = Substitute.For<ILandChannel>();
            channel.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns((ILandObject)null);
            var parcels = new List<ILandObject>();
            foreach (float x in new[] { 128f, 10f, 200f })
            {
                ILandObject parcel = Substitute.For<ILandObject>();
                parcel.landData.Returns(new LandData { GlobalID = UUID.Random(), OwnerID = someoneElse, LocalID = 3 + parcels.Count });
                channel.GetLandObject(x, x).Returns(parcel);
                parcels.Add(parcel);
            }
            channel.AllParcels().Returns(parcels);
            world.LandChannel = channel;

            IEstateModule estate = Substitute.For<IEstateModule>();
            world.RegisterModuleInterface<IEstateModule>(estate);
            world.RegisterModuleInterface<IWorldComm>(new Chat());
            engine = new MockScriptEngine(world, configSource);
            module = new ExtEnvironmentModule { Clock = () => now };
            module.Initialize(new ConfigSource());
            module.AddRegion(world);
            // Second Life refused every call on a parcel (-9) to this script's owner, an estate manager who owns none of them, and the run does not say why: the parcel was not his, or the region's parcel
            // environments were off. Halcyon would let an estate manager change a parcel, so the replay refuses parcels the other way (the switch off): what it compares is the answer a refused call gets and the
            // order of the checks, not who may. That question is a difference of its own (the reconcile entry of brief 96), not replayed.
            module.SetAllowParcelEnvironment(false);

            // The harness cube: the texture item tex-a and the two notecards the harness reads.
            host = SceneUtil.RandomSOP("Root", 1);
            host.OwnerID = manager;
            new SceneObjectGroup(host);
            texKey = UUID.Random();
            Add("tex-a", AssetType.Texture, InventoryType.Texture, texKey);
            Add("cases-00", AssetType.Notecard, InventoryType.Notecard, UUID.Random());
            Add("cases-01", AssetType.Notecard, InventoryType.Notecard, UUID.Random());
        }

        private void Add(string name, AssetType type, InventoryType invType, UUID asset)
        {
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = name, Type = (int)type, InvType = (int)invType, AssetID = asset, OwnerID = manager, CreatorID = manager }, false, false);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            SceneHelper.TearDownScene(world);
        }

        // ---- the fixture

        public sealed class Case
        {
            public string Id;
            public string CaseLine;
            public string SecondLife;           // the R line
            public string HalcyonToday;         // the D line's answer, or null
            public string Reason;
            public override string ToString() { return Id; }
        }

        private static List<Case> Cases()
        {
            var cases = new List<Case>();
            string[] lines = File.ReadAllLines(Path.Combine(SecondLifeResultLines.RepositoryRoot(), "tests", "Fixtures", Fixture), Encoding.UTF8);
            Case current = null;
            foreach (string line in lines)
            {
                if (line.Length == 0 || line[0] == '#')
                    continue;
                if (line.StartsWith("R|", StringComparison.Ordinal))
                {
                    string[] p = line.Split(new[] { '|' }, 4);
                    Assert.That(current != null && current.Id == p[1], "an R line follows its case line: " + line);
                    current.SecondLife = p.Length > 3 ? p[3] : "";
                }
                else if (line.StartsWith("D|", StringComparison.Ordinal))
                {
                    // D|id|reason|answer: the reason has no bar, the answer (the tokens of an R line) has several
                    string[] p = line.Split(new[] { '|' }, 4);
                    Assert.That(current.Id, Is.EqualTo(p[1]), "a D line follows its R line: " + line);
                    current.Reason = p[2];
                    current.HalcyonToday = p[3];
                }
                else
                {
                    current = new Case { Id = line.Split('|')[0], CaseLine = line };
                    cases.Add(current);
                }
            }
            return cases;
        }

        public static IEnumerable<TestCaseData> Compared()
        {
            foreach (Case c in Cases().Where(c => !NotCompared(c) && c.HalcyonToday == null))
                yield return new TestCaseData(c).SetName("EnvSet " + c.Id);
        }

        public static IEnumerable<TestCaseData> KnownDifferences()
        {
            foreach (Case c in Cases().Where(c => c.HalcyonToday != null))
                yield return new TestCaseData(c).SetName("EnvSet " + c.Id + " Halcyon today");
        }

        public static IEnumerable<TestCaseData> KnownDifferencesAsSecondLifeAnswers()
        {
            foreach (Case c in Cases().Where(c => c.HalcyonToday != null))
                yield return new TestCaseData(c).SetName("EnvSet " + c.Id + " as Second Life");
        }

        /// <summary>An answer Second Life gave while its throttle still held after the harness waited ten times: ordering, not the rule.</summary>
        private static bool NotCompared(Case c)
        {
            return Regex.IsMatch(c.SecondLife, @"(^|\|)i:-8(\||$)") && !c.CaseLine.Contains("+loop") && c.Id != "constants";
        }

        [Test, TestCaseSource(nameof(Compared))]
        public void HalcyonAnswersAsSecondLifeDid(Case c)
        {
            Assert.That(Same(Replay(c), Normalize(c.SecondLife), c), Is.True, c.CaseLine + "\nSecond Life: " + string.Join(" | ", Normalize(c.SecondLife)) + "\nHalcyon:     " + string.Join(" | ", Replay(c)));
        }

        [Test, TestCaseSource(nameof(KnownDifferences))]
        public void WhereHalcyonDiffersItAnswersWhatTheFixtureSays(Case c)
        {
            Assert.That(Same(Replay(c), Normalize(c.HalcyonToday), c), Is.True, c.Reason + "\nPinned:  " + string.Join(" | ", Normalize(c.HalcyonToday)) + "\nHalcyon: " + string.Join(" | ", Replay(c)));
        }

        [Test, Explicit("Lists what still differs from Second Life; the decision on each is the owner's"), TestCaseSource(nameof(KnownDifferencesAsSecondLifeAnswers))]
        public void WhereHalcyonDiffersItAnswersAsSecondLifeDid(Case c)
        {
            Assert.That(Same(Replay(c), Normalize(c.SecondLife), c), Is.True, c.Reason + "\nSecond Life: " + string.Join(" | ", Normalize(c.SecondLife)) + "\nHalcyon:     " + string.Join(" | ", Replay(c)));
        }

        [Test]
        public void TheFixtureIsAWholeRun()
        {
            List<Case> cases = Cases();
            Assert.That(cases, Has.Count.EqualTo(194));
            Assert.That(cases.Count(c => c.SecondLife == null), Is.Zero, "every case has Second Life's line");
            Assert.That(cases.Count(c => c.CaseLine.Split('|')[0] == "constants"), Is.EqualTo(1));
        }

        /// <summary>Not an assertion: the replay of every case, to write the D lines (set HALCYON_ENVSET_REPORT to a file to get them).</summary>
        [Test]
        public void ReportEveryAnswer()
        {
            string path = Environment.GetEnvironmentVariable("HALCYON_ENVSET_REPORT");
            if (string.IsNullOrEmpty(path))
                Assert.Pass();
            var sb = new StringBuilder();
            foreach (Case c in Cases())
            {
                string[] answer = Replay(c);
                bool same = Same(answer, Normalize(c.SecondLife), c);
                sb.Append(same ? "SAME" : (NotCompared(c) ? "SKIP" : "DIFF")).Append('|').Append(c.Id).Append("|SL ").Append(string.Join(" ", Normalize(c.SecondLife))).Append("|H ").Append(string.Join(" ", answer)).Append('\n');
            }
            File.WriteAllText(path, sb.ToString());
        }

        // ---- running a case

        private static readonly string[] ClearAltitudes = { "-1.0", "0.0", "1500.0", "2500.0", "3500.0" };

        private string[] Replay(Case c)
        {
            // The harness's reset(): an empty list at the region's five altitudes, before every case; the clock then moves on so that the case starts with a full throttle.
            RunScript(string.Join(" ", ClearAltitudes.Select(z => "llSetEnvironment(<-1.0, -1.0, " + z + ">, []);")), "list gOut;");
            now += 3_600_000;

            string[] t = c.CaseLine.Split('|');
            string fn = t[1];
            int bracket = Array.IndexOf(t, "[");
            string[] scalars = t.Skip(2).Take(Math.Max(0, bracket < 0 ? t.Length - 2 : bracket - 2)).ToArray();
            string[] items = bracket < 0 ? new string[0] : t.Skip(bracket + 1).Take(t.Length - bracket - 2).ToArray();

            string body;
            switch (fn)
            {
                case "constants":
                    body = "gOut = [ENV_OK, ENV_NO_ENVIRONMENT, ENV_INVALID_RULE, ENV_VALIDATION_FAIL, ENV_THROTTLE, ENV_NO_PERMISSIONS, SKY_CLOUD_TEXTURE, SKY_MOON_TEXTURE, SKY_SUN_TEXTURE, SKY_BLUE, SKY_HAZE, WATER_NORMAL_TEXTURE];";
                    break;
                case "llSetEnvironment":
                    body = Sequence(items);
                    break;
                case "llSetEnvironment+get":
                    body = Sequence(items) + " gOut += [\"|\"]; gOut += llGetEnvironment(" + Literal(scalars[0]) + ", [" + Literal(scalars[1]) + "]);";
                    break;
                case "llSetEnvironment+loop":
                    body = Loop(int.Parse(scalars[0].Substring(2), CultureInfo.InvariantCulture), items, 0f);
                    break;
                case "llSetEnvironment+loop-wait":
                    body = Loop(int.Parse(scalars[0].Substring(2), CultureInfo.InvariantCulture), items, float.Parse(scalars[1].Substring(2), CultureInfo.InvariantCulture));
                    break;
                case "llSetEnvironment+time":
                    body = "llResetTime(); integer r = llSetEnvironment(" + Literal(items[0]) + ", [" + string.Join(", ", items.Skip(2).Select(Literal)) + "]); gOut = [r, llRound(llGetTime() * 100.0)];";
                    break;
                default:
                    throw new InvalidOperationException("unknown function " + fn);
            }

            return RunScript(body, "list gOut;").Select(Token).ToArray();
        }

        private string Sequence(string[] items)
        {
            var sb = new StringBuilder();
            sb.Append("gOut = [];");
            int i = 0;
            while (i < items.Length)
            {
                int count = int.Parse(items[i + 1].Substring(2), CultureInfo.InvariantCulture);
                sb.Append(" gOut += llSetEnvironment(").Append(Literal(items[i])).Append(", [").Append(string.Join(", ", items.Skip(i + 2).Take(count).Select(Literal))).Append("]);");
                i += 2 + count;
            }
            return sb.ToString();
        }

        private string Loop(int n, string[] call, float waitSeconds)
        {
            string p = Literal(call[0]);
            int count = int.Parse(call[1].Substring(2), CultureInfo.InvariantCulture);
            string rules = string.Join(", ", call.Skip(2).Take(count).Select(Literal));
            string head = "integer ok; integer thr; integer oth; integer first; integer i; for (i = 0; i < " + n + "; ++i) { integer r = llSetEnvironment(" + p + ", [" + rules + "]); if (r == ENV_OK) ++ok; else if (r == ENV_THROTTLE) ++thr; else { ++oth; if (!first) first = r; } }";
            if (waitSeconds > 0f)
                return head + " llSleep(" + waitSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "); gOut = [ok, thr, llSetEnvironment(" + p + ", [" + rules + "])];";
            return head + " gOut = [ok, thr, oth, first];";
        }

        /// <summary>One item of a case, as an LSL literal.</summary>
        private string Literal(string item)
        {
            string kind = item.Substring(0, 2);
            string value = Uri.UnescapeDataString(item.Substring(2));
            switch (kind)
            {
                case "i:": return value;
                case "f:": return value.Contains('.') || value.Contains('e') ? value : value + ".0";
                case "v:":
                case "r:": return value;
                case "c:": return value;
                case "k:": return "(key)\"" + value + "\"";
                case "s:":
                    if (value == "@tex") value = texKey.ToString();
                    return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
                default: throw new InvalidOperationException("unknown item " + item);
            }
        }

        private object[] RunScript(string body, string globals)
        {
            string source = globals + "\ndefault { state_entry() { " + body + " } }";
            var errors = new Errors();
            CompiledScript script = new MCompilerFrontend(errors).Compile(source);
            Assert.That(script, Is.Not.Null, string.Join("; ", errors.Messages) + "\n" + source);

            var api = new LSLSystemAPI(engine, host, host.LocalId, UUID.Random());
            var shim = new SyscallShim(call => { });
            shim.SystemAPI = api;
            var interpreter = new Interpreter(script, shim);
            shim.Interpreter = interpreter;
            api.Script = interpreter;

            Pump(interpreter);
            EventInfo entry = interpreter.Script.FindEvent(interpreter.ScriptState.LSLState, (int)SupportedEventList.Events.STATE_ENTRY);
            interpreter.ScriptState.DoEvent(entry, new PostedEvent { EventType = SupportedEventList.Events.STATE_ENTRY, Args = new object[0] }, new object[0]);
            Pump(interpreter);
            return ((LSLList)interpreter.ScriptState.Globals[0]).Data;
        }

        private static void Pump(Interpreter interpreter)
        {
            int guard = 0;
            while (true)
            {
                RuntimeState.Status state = interpreter.ScriptState.RunState;
                if (state == RuntimeState.Status.Running)
                    interpreter.Tick();
                else if (state == RuntimeState.Status.Sleeping)
                    interpreter.ScriptState.RunState = RuntimeState.Status.Running;
                else
                    break;
                Assert.That(++guard, Is.LessThan(5000000), "the script did not finish");
            }
        }

        // ---- the harness's token form

        private static string Token(object v)
        {
            switch (v)
            {
                case int i: return "i:" + i.ToString(CultureInfo.InvariantCulture);
                case float f: return "f:" + f.ToString("0.000000", CultureInfo.InvariantCulture);
                case Vector3 vec: return "v:<" + F5(vec.X) + ", " + F5(vec.Y) + ", " + F5(vec.Z) + ">";
                case Quaternion q: return "r:<" + F5(q.X) + ", " + F5(q.Y) + ", " + F5(q.Z) + ", " + F5(q.W) + ">";
                case UUID k: return "k:" + k;
                case string s: return "s:" + s;
                default: return "?:" + v;
            }
        }

        private static string F5(float f) { return f.ToString("0.00000", CultureInfo.InvariantCulture); }

        /// <summary>The fixture's tokens are percent-encoded: decode them to the form <see cref="Token"/> makes.</summary>
        private static string[] Normalize(string tokens)
        {
            if (tokens.Length == 0)
                return new string[0];
            return tokens.Split('|').Select(t => t.Substring(0, 2) + Uri.UnescapeDataString(t.Substring(2))).ToArray();
        }

        /// <summary>
        /// Whether two answers agree. Numbers within 1e-4. When no call took (no <c>i:1</c> among the codes before the <c>|</c>), the values read back are the sky's own state, which is another region's in Second Life:
        /// only their count and types are compared.
        /// </summary>
        private static bool Same(string[] h, string[] sl, Case c)
        {
            // A read of the sun or the moon gives, after its first four values (rotation, scale, colour or brightness, the texture flag), what is worked out from the sky's other settings (the light the sun
            // or moon gives, the ambient), which are Second Life's region's own: only the types of those are compared.
            int strict = c.Id == "region-sky_moon" || c.Id == "region-sky_sun" ? 4 : int.MaxValue;
            int bar = Array.IndexOf(sl, "s:|");
            int hbar = Array.IndexOf(h, "s:|");
            if (bar != hbar)
                return false;
            if (bar >= 0 && !sl.Take(bar).Contains("i:1"))
                return h.Take(bar).SequenceEqual(sl.Take(bar)) && h.Skip(bar).Select(t => t[0]).SequenceEqual(sl.Skip(bar).Select(t => t[0]));
            if (h.Length != sl.Length)
                return false;
            for (int i = 0; i < h.Length; i++)
            {
                if (h[i].Length < 2 || sl[i].Length < 2 || h[i][0] != sl[i][0])
                    return false;
                if (bar >= 0 && i - bar > strict)
                    continue;   // the type matched above
                if (h[i][0] == 'f' || h[i][0] == 'v' || h[i][0] == 'r')
                {
                    float[] p = Numbers(h[i]), q = Numbers(sl[i]);
                    if (p.Length != q.Length || p.Zip(q, (m, n) => Math.Abs(m - n) > 1e-4f * Math.Max(1f, Math.Abs(n))).Any(d => d))
                        return false;
                }
                else if (h[i] != sl[i])
                    return false;
            }
            return true;
        }

        private static float[] Numbers(string token)
        {
            return token.Substring(2).Trim('<', '>').Split(',').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        }
    }
}
