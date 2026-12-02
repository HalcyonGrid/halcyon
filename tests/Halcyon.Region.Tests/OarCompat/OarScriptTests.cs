using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.OarCompat
{
    /// <summary>
    /// Brief 86 item 3: the scripts of an OpenSim archive compiled with the Phlox compiler, the one the script loader uses (<see cref="CompilerFrontend"/> with a listener that collects what the compiler says).
    /// Pass and fail counts, and the failures grouped by message with a count and the id of one script (never script text: the message's quoted names are replaced unless they are a library function's
    /// name). Report only. Explicit: the archive is outside the repository (<see cref="OarTestData.Variable"/>).
    /// </summary>
    [TestFixture]
    [Explicit("Reads a real archive from the folder named by HALCYON_TEST_DATA")]
    [Category("OarCompat")]
    public class OarScriptTests
    {
        private sealed class Collector : ILSLListener
        {
            public readonly List<string> Errors = new List<string>();
            public readonly List<string> Infos = new List<string>();
            public void Info(string message) { Infos.Add(message); }
            public void Error(string message) { Errors.Add(message); }
            public bool HasErrors() { return Errors.Count > 0; }
            public void CompilationFinished() { }
        }

        // A name that belongs to the script API and not to the script: kept in a message.
        private static readonly Regex ApiName = new Regex(@"^(ll|os|iw|bot|hal|HAL_|osm|[A-Z][A-Z0-9_]{3,})");

        private static string Normalize(string message)
        {
            string m = (message ?? "").Replace("\r", " ").Replace("\n", " ");
            // quoted names and tokens: kept only when they are API names or the reserved words of the language
            m = Regex.Replace(m, @"(['""`‘“])([^'""`’”]{0,80}?)(['""`’”])", match => ApiName.IsMatch(match.Groups[2].Value) ? match.Value : "<name>");
            // a message that quotes a statement of the script ("X and Y have incompatible types in <statement>"): the statement and both expressions are script text and are cut
            m = Regex.Replace(m, @"^(.*?line \d+(?:[,:]\d+)?:?\s*)?.* have incompatible types in .*$", match => (match.Groups[1].Success ? match.Groups[1].Value : "") + "<expression> and <expression> have incompatible types in <statement>");
            // positions
            m = Regex.Replace(m, @"\b(line|Line|col|column|Column|position|at)\s*[:=]?\s*\d+(\s*[,:]\s*\d+)?", "$1 <pos>");
            m = Regex.Replace(m, @"\(\s*\d+\s*,\s*\d+\s*\)", "(<pos>)");
            m = Regex.Replace(m, @"[0-9]+", "<n>");
            return m.Length > 240 ? m.Substring(0, 240) : m;
        }

        [TestCaseSource(typeof(OarTestData), nameof(OarTestData.Names))]
        public void CompileTheScriptsOfTheArchive(string file)
        {
            string path = OarTestData.PathOf(file);
            OarTestData.Say("ARCHIVE " + file);
            List<(UUID Id, byte[] Data)> scripts = new List<(UUID, byte[])>();
            OarArchiveEntries.Assets(path, e => e.Type == (sbyte)AssetType.LSLText, (e, bytes) => scripts.Add((e.Id, bytes)));
            OarTestData.Say("script assets found: " + scripts.Count);

            // A control: the same compiler refuses a script that calls a function that does not exist, so a pass below is a real pass.
            Collector control = new Collector();
            CompiledScript controlScript = new CompilerFrontend(control).Compile("default { state_entry() { llNoSuchFunction(); } }");
            OarTestData.Say("control (a call of an unknown function): compiled " + (controlScript != null) + ", errors reported " + control.Errors.Count);
            Assert.That(controlScript == null || control.HasErrors(), Is.True, "the compiler accepted a script that calls a function that does not exist");

            string rawFile = Environment.GetEnvironmentVariable("HALCYON_OAR_RAW");
            int passed = 0, failed = 0, timedOut = 0, threw = 0;
            Dictionary<string, (int Count, UUID Example)> groups = new Dictionary<string, (int, UUID)>();
            Dictionary<string, (int Count, UUID Example)> firstErrorGroups = new Dictionary<string, (int, UUID)>();
            Dictionary<string, int> sizeBuckets = new Dictionary<string, int>();
            Dictionary<string, (int Count, UUID Example)> infoGroups = new Dictionary<string, (int, UUID)>();
            Dictionary<string, int> osFunctions = new Dictionary<string, int>();
            int usesOs = 0;
            HashSet<string> passedTexts = new HashSet<string>(), failedTexts = new HashSet<string>();
            List<int> sizes = new List<int>();
            List<string> raw = new List<string>();
            Stopwatch total = Stopwatch.StartNew();
            long slowest = 0;
            foreach ((UUID id, byte[] data) in scripts)
            {
                string text = Utils.BytesToString(data);
                Collector listener = new Collector();
                CompiledScript script = null;
                Exception thrown = null;
                Stopwatch one = Stopwatch.StartNew();
                Task task = Task.Run(() =>
                {
                    try { script = new CompilerFrontend(listener).Compile(text); }
                    catch (Exception e) { thrown = e; }
                });
                if (!task.Wait(TimeSpan.FromSeconds(60)))
                {
                    timedOut++;
                    OarTestData.Say("  compile of " + id + " did not finish in 60 s; left running");
                    continue;
                }
                slowest = Math.Max(slowest, one.ElapsedMilliseconds);

                sizes.Add(text.Length);
                MatchCollection osCalls = Regex.Matches(text, @"\b(os[A-Z][A-Za-z0-9_]*)\s*\(");
                if (osCalls.Count > 0) usesOs++;
                foreach (string name in osCalls.Select(m => m.Groups[1].Value).Distinct())
                    Bump(osFunctions, name);
                foreach (string info in listener.Infos.Select(Normalize).Distinct())
                {
                    infoGroups.TryGetValue(info, out var ig);
                    infoGroups[info] = (ig.Count + 1, ig.Count == 0 ? id : ig.Example);
                }
                string bucket = text.Length < 1000 ? "under 1 KB" : text.Length < 10000 ? "1 to 10 KB" : "10 KB or more";
                if (thrown != null)
                {
                    threw++;
                    string key = "compiler threw " + thrown.GetType().Name + ": " + Normalize(thrown.Message);
                    groups.TryGetValue(key, out var g);
                    groups[key] = (g.Count + 1, g.Count == 0 ? id : g.Example);
                    raw.Add(id + " threw " + thrown.GetType().Name + " " + thrown.Message);
                    continue;
                }
                string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
                if (script != null && !listener.HasErrors())
                {
                    passedTexts.Add(hash);
                    passed++;
                    continue;
                }
                failed++;
                failedTexts.Add(hash);
                Bump(sizeBuckets, "failed, source " + bucket);
                HashSet<string> seen = new HashSet<string>();
                foreach (string error in listener.Errors)
                {
                    raw.Add(id + " " + error);
                    string key = Normalize(error);
                    if (!seen.Add(key)) continue;
                    groups.TryGetValue(key, out var g);
                    groups[key] = (g.Count + 1, g.Count == 0 ? id : g.Example);
                }
                if (listener.Errors.Count == 0)
                {
                    groups.TryGetValue("(compile returned nothing and said nothing)", out var g);
                    groups["(compile returned nothing and said nothing)"] = (g.Count + 1, g.Count == 0 ? id : g.Example);
                }
                else
                {
                    string first = Normalize(listener.Errors[0]);
                    firstErrorGroups.TryGetValue(first, out var f);
                    firstErrorGroups[first] = (f.Count + 1, f.Count == 0 ? id : f.Example);
                }
            }
            total.Stop();

            OarTestData.Say("compiled in " + total.Elapsed.TotalSeconds.ToString("F1") + " s (slowest " + slowest + " ms): passed " + passed + ", failed " + failed + ", compiler threw " + threw + ", did not finish " + timedOut + ", of " + scripts.Count);
            foreach (KeyValuePair<string, int> kv in sizeBuckets)
                OarTestData.Say("  " + kv.Key + ": " + kv.Value);
            sizes.Sort();
            OarTestData.Say("script source size in characters: smallest " + sizes.First() + ", median " + sizes[sizes.Count / 2] + ", largest " + sizes.Last() + "; scripts that call an os function: " + usesOs);
            OarTestData.Say("== os functions called (name: scripts) ==");
            foreach (KeyValuePair<string, int> kv in osFunctions.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal))
                OarTestData.Say("  " + kv.Key + ": " + kv.Value);
            OarTestData.Say("== compiler informational messages (scripts, example id, normalized text) ==");
            foreach (KeyValuePair<string, (int Count, UUID Example)> kv in infoGroups.OrderByDescending(k => k.Value.Count).ThenBy(k => k.Key, StringComparer.Ordinal))
                OarTestData.Say("  x" + kv.Value.Count + " [" + kv.Value.Example + "] " + kv.Key);
            OarTestData.Say("distinct source texts (by SHA-256): passing " + passedTexts.Count + ", failing " + failedTexts.Count + "; of the failing, also in a passing script " + failedTexts.Count(passedTexts.Contains));
            OarTestData.Say("== failure groups, every distinct message of a script counted once per script (messages: count, example script id) ==");
            foreach (KeyValuePair<string, (int Count, UUID Example)> kv in groups.OrderByDescending(k => k.Value.Count).ThenBy(k => k.Key, StringComparer.Ordinal))
                OarTestData.Say("  x" + kv.Value.Count + " [" + kv.Value.Example + "] " + kv.Key);
            OarTestData.Say("== groups by each failed script's FIRST message ==");
            foreach (KeyValuePair<string, (int Count, UUID Example)> kv in firstErrorGroups.OrderByDescending(k => k.Value.Count).ThenBy(k => k.Key, StringComparer.Ordinal))
                OarTestData.Say("  x" + kv.Value.Count + " [" + kv.Value.Example + "] " + kv.Key);

            if (!string.IsNullOrEmpty(rawFile))
                File.WriteAllLines(rawFile, raw, Encoding.UTF8);
            Assert.That(timedOut, Is.EqualTo(0), "a compile did not finish");
        }

        private static void Bump(Dictionary<string, int> table, string key)
        {
            table.TryGetValue(key, out int n);
            table[key] = n + 1;
        }
    }
}
