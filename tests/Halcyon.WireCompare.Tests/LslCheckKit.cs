using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Leap;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// A fake checks folder, a fake results folder with a register, a fake work tree with a fixture and a stand-in for the checks helper, all made in a temporary folder: **the tests never read the real checks folder**. The stand-in does what the helper does
    /// for the three commands (<c>harness</c>, <c>parse</c>, <c>diff</c>) in the shapes the tool reads, and records every call.
    /// </summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal sealed class LslCheckKit : IDisposable
    {
        public const string Region = "Canary Region 7731";

        public string Root { get; }

        public string Checks => Path.Combine(Root, "checks");

        public string Results => Path.Combine(Root, "results");

        public string Repo => Path.Combine(Root, "repo");

        public string Driver => Path.Combine(Root, "driver");

        public List<(string python, string[] args, string cwd)> Calls { get; } = new List<(string, string[], string)>();

        /// <summary>When set, the stand-in helper fails every call with this exit code.</summary>
        public int? FailWith { get; set; }

        public LslCheckKit()
        {
            Root = Path.Combine(Path.GetTempPath(), "lslkit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(Path.Combine(Checks, "suites"));
            Directory.CreateDirectory(Path.Combine(Checks, "requests", "08-lsl-json"));
            Directory.CreateDirectory(Path.Combine(Checks, "requests", "63-lsl-gap"));
            Directory.CreateDirectory(Path.Combine(Checks, "requests", "52-object-limits"));
            Directory.CreateDirectory(Path.Combine(Checks, "requests", "20-manual-only"));
            Directory.CreateDirectory(Results);
            Directory.CreateDirectory(Path.Combine(Repo, "tests", "Halcyon.Scripting.Tests", "Fixtures"));
            Directory.CreateDirectory(Driver);
            File.SetUnixFileMode(Driver, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(Path.Combine(Repo, ".git"));
            File.WriteAllText(Path.Combine(Repo, ".git", "HEAD"), "ref: refs/heads/main\n");
            File.WriteAllText(Path.Combine(Checks, "sl_checks.py"), "# stand-in: the tests do not run it\n");
            File.WriteAllText(Path.Combine(Checks, "selftest-cases.txt"), "#expect st-001|s:hello\nst-001|echo|s:hello\n");
            File.WriteAllText(Path.Combine(Checks, "suites", "json.lsl"), "// suite json\n");
            File.WriteAllText(Path.Combine(Checks, "requests", "08-lsl-json", "cases-01.txt"), "#expect j-001|i:1\nj-001|llX|s:a\nj-002|llX|s:b\n");
            File.WriteAllText(Path.Combine(Checks, "requests", "08-lsl-json", "cases-02.txt"), "j-003|llX|s:c\n");
            File.WriteAllText(Path.Combine(Checks, "requests", "08-lsl-json", "check.json"), Json("08-lsl-json", "harness", o =>
            {
                o["suite"] = "suites/json.lsl";
                o["cases"] = new JsonArray("requests/08-lsl-json/cases-01.txt", "requests/08-lsl-json/cases-02.txt");
                o["fixture"] = "tests/Halcyon.Scripting.Tests/Fixtures/lsl-json.txt";
                o["plan_b_kit"] = "plain-kit";
                o["order"] = 10;
                o["seconds"] = 900;
            }));
            File.WriteAllText(Path.Combine(Checks, "requests", "63-lsl-gap", "gap-probe.lsl"), "// the probe\ndefault { state_entry() { llOwnerSay(\"P|gap-probe 3|ready\"); } }\n");
            File.WriteAllText(Path.Combine(Checks, "requests", "63-lsl-gap", "check.json"), Json("63-lsl-gap", "probe", o =>
            {
                o["probe"] = "requests/63-lsl-gap/gap-probe.lsl";
                o["cases"] = new JsonArray();
                o["ready"] = "P|";
                o["end"] = "G|done";
                o["notecards"] = new JsonArray(new JsonObject { ["name"] = "gap-note", ["description"] = "gap-desc", ["text"] = "" });
                o["manual"] = "step 2l stays by hand";
                o["order"] = 60;
            }));
            File.WriteAllText(Path.Combine(Checks, "requests", "52-object-limits", "limits-probe.lsl"), "// limits probe\n");
            File.WriteAllText(Path.Combine(Checks, "requests", "52-object-limits", "ids.txt"), "lim-1|probe\nlim-2|probe\n");
            File.WriteAllText(Path.Combine(Checks, "requests", "52-object-limits", "check.json"), Json("52-object-limits", "probe", o =>
            {
                o["probe"] = "requests/52-object-limits/limits-probe.lsl";
                o["cases"] = new JsonArray("requests/52-object-limits/ids.txt");
                o["ready"] = "P|";
                o["end"] = "E|";
                o["runs"] = new JsonArray(new JsonObject { ["suffix"] = "-run1" }, new JsonObject { ["suffix"] = "-run2", ["cases"] = new JsonArray("requests/52-object-limits/ids.txt") });
                o["order"] = 80;
            }));
            File.WriteAllText(Path.Combine(Repo, "tests", "Halcyon.Scripting.Tests", "Fixtures", "lsl-json.txt"),
                "# fixture header\nj-001|llX|s:a\ti:1\tMeasured\nj-002|llX|s:b\tf:2.5\tMeasured\nj-gone|llX|s:z\ti:9\tMeasured\n");
            File.WriteAllText(Path.Combine(Results, "README.md"), Register());
        }

        public static string Json(string id, string kind, Action<JsonObject> change)
        {
            JsonObject o = new JsonObject
            {
                ["schema"] = 1,
                ["id"] = id,
                ["title"] = "Title of " + id,
                ["kind"] = kind,
                ["cases"] = new JsonArray(),
                ["object"] = new JsonObject { ["kind"] = "box", ["size"] = new JsonArray(0.5, 0.5, 0.5) },
                ["ready"] = "H|",
                ["end"] = "E|",
                ["seconds"] = 300,
                ["stall_seconds"] = 60,
                ["order"] = 50,
                ["runs"] = new JsonArray(new JsonObject { ["suffix"] = "" }),
                ["register"] = "../checks/requests/" + id + "/",
                ["manual"] = "none: all automatic",
                ["needs"] = "a place to build",
            };
            change(o);
            return o.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        /// <summary>A register in the form of the real one: eight cells, a bar inside a code span in one row, CRLF in none.</summary>
        public static string Register()
        {
            return "# The register\n\nSome words.\n\n"
                + "| Check | Brief | Kind | Suite | Request | Status | Results | Decision |\n"
                + "| --- | --- | --- | --- | --- | --- | --- | --- |\n"
                + "| JSON functions | 08 | function cases | `json` | `../checks/requests/08-lsl-json/` | **Requested** (2026-11-22): 925 cases | | ADR 1 |\n"
                + "| Gap probe (results in `G|` lines) | 63 | probe | | `../checks/requests/63-lsl-gap/` | **Requested** (2026-11-21) | | docs |\n"
                + "| Limits | 52 | probe | | `../checks/requests/52-object-limits/` | **Run** (2026-11-19), partly open | `52-old.md` | brief |\n"
                + "| Manual only | 20 | procedure | | `../checks/requests/20-manual-only/` | **Requested** | | brief |\n"
                + "\nResults: one file per run.\n";
        }

        public string Read(string relative)
        {
            return File.ReadAllText(Path.Combine(Root, relative));
        }

        public LslCheckDependencies Deps(Func<DateTime> now = null, Action<TimeSpan> sleep = null, TimeSpan? startTimeout = null, string home = null, Func<byte[]> random = null)
        {
            DateTime clock = new DateTime(2026, 11, 23, 20, 0, 0, DateTimeKind.Utc);
            return new LslCheckDependencies
            {
                UtcNow = now ?? (() => clock),
                LocalNow = () => new DateTime(2026, 11, 23, 12, 0, 0, DateTimeKind.Local),
                Sleep = sleep ?? (t => clock += t),
                RunPython = Python,
                Random = random ?? (() => new byte[] { 0xab, 0xcd, 0x01, 0x23, 0, 0, 0, 0 }),
                RepositoryRoot = Repo,
                GetEnvironment = _ => null,
                Home = Path.Combine(Root, "home"),
                StartTimeout = startTimeout ?? TimeSpan.FromMinutes(10),
                PollInterval = TimeSpan.FromSeconds(1),
            };
        }

        // ---- the stand-in for the checks helper ----

        public PythonResult Python(string python, IReadOnlyList<string> args, string cwd)
        {
            Calls.Add((python, args.ToArray(), cwd));
            if (FailWith != null)
                return new PythonResult { ExitCode = FailWith.Value };
            // python -I helper command ...
            string command = args[2];
            if (command == "harness")
            {
                File.WriteAllText(args[4], "// harness built from " + Path.GetFileName(args[3]) + "\n" + File.ReadAllText(args[3]));
                return new PythonResult { Output = "wrote it\n" };
            }

            if (command == "parse")
            {
                string chat = args[3];
                string outPath = args[4];
                List<string> cases = args.Skip(5).Skip(1).ToList();
                File.WriteAllText(outPath, ParseChat(File.ReadAllText(chat), cases));
                return new PythonResult { ExitCode = 0 };
            }

            if (command == "diff")
            {
                File.WriteAllText(args[args.ToList().IndexOf("--out") + 1], "{\"same\": 1}\n");
                return new PythonResult();
            }

            return new PythonResult { ExitCode = 2 };
        }

        private static string Decode(string tok)
        {
            return tok;
        }

        /// <summary>The helper's results file for a chat: the shape the tool reads (results, complete, coverage, expectations).</summary>
        public static string ParseChat(string chat, IReadOnlyList<string> caseFiles)
        {
            JsonObject results = new JsonObject();
            bool ended = false;
            foreach (string line in chat.Split('\n'))
            {
                Match r = Regex.Match(line, @"\bR\|([A-Za-z0-9_.-]+)\|1/1\|(.*)$");
                if (r.Success)
                {
                    JsonArray tokens = new JsonArray();
                    if (r.Groups[2].Value.Length > 0)
                    {
                        foreach (string t in r.Groups[2].Value.Split('|'))
                        {
                            int c = t.IndexOf(':');
                            string kind = t.Substring(0, c);
                            string value = Uri.UnescapeDataString(t.Substring(c + 1));
                            tokens.Add(new JsonArray(kind, kind == "i" && int.TryParse(value, out int n) ? JsonValue.Create(n) : JsonValue.Create(value)));
                        }
                    }

                    results[r.Groups[1].Value] = tokens;
                }

                if (Regex.IsMatch(line, @"\bE\|"))
                    ended = true;
            }

            List<string> asked = new List<string>();
            JsonObject expectations = new JsonObject();
            foreach (string file in caseFiles)
            {
                foreach (string line in File.ReadAllLines(file))
                {
                    if (line.StartsWith("#expect ", StringComparison.Ordinal))
                    {
                        string id = line.Substring(8, line.IndexOf('|') - 8);
                        string want = line.Substring(line.IndexOf('|') + 1);
                        bool pass = results.ContainsKey(id) && string.Join("|", ((JsonArray)results[id]).Select(t => ((JsonArray)t)[0] + ":" + ((JsonArray)t)[1])) == want;
                        expectations[id] = new JsonObject { ["pass"] = pass };
                    }
                    else if (line.Trim().Length > 0 && !line.StartsWith("#", StringComparison.Ordinal))
                    {
                        asked.Add(line.Split('|')[0]);
                    }
                }
            }

            JsonObject o = new JsonObject { ["complete"] = ended, ["results"] = results, ["incomplete"] = new JsonArray(), ["env"] = new JsonObject() };
            if (caseFiles.Count > 0)
            {
                o["coverage"] = new JsonObject
                {
                    ["missing"] = new JsonArray(asked.Where(a => !results.ContainsKey(a)).Select(a => (JsonNode)JsonValue.Create(a)).ToArray()),
                    ["unasked"] = new JsonArray(results.Select(p => p.Key).Where(k => !asked.Contains(k)).Select(a => (JsonNode)JsonValue.Create(a)).ToArray()),
                };
                o["expectations"] = expectations;
            }

            return o.ToJsonString();
        }

        // ---- the stand-in for the driver ----

        public string RunId()
        {
            string bundle = Directory.GetFiles(Driver, "*.bundle.json").OrderBy(f => f, StringComparer.Ordinal).Last();
            return Path.GetFileName(bundle).Replace(".bundle.json", string.Empty);
        }

        public string DriverFile(string name)
        {
            return Path.Combine(Driver, name);
        }

        /// <summary>The first chat lines a harness check says, as the driver writes them (an owner line as it is).</summary>
        public static string HarnessChat(bool selfTestOk = true, bool end = true, string extra = "")
        {
            return "H|harness|suite=json|channel=Main|region=" + Region + "\nS|3\n"
                + "R|st-001|1/1|s:" + (selfTestOk ? "hello" : "wrong") + "\n"
                + "R|j-001|1/1|i:1\nR|j-002|1/1|f:2.5\nR|j-003|1/1|s:c\n" + extra + (end ? "E|4|3\n" : string.Empty);
        }

        public void WriteChat(string run, string id, string suffix, string text)
        {
            string path = DriverFile(run + "-" + id + suffix + ".chat.txt");
            File.WriteAllText(path, text);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        public void AppendLog(string run, params string[] lines)
        {
            string path = DriverFile(run + ".check.jsonl");
            bool isNew = !File.Exists(path);
            File.AppendAllText(path, string.Concat(lines.Select(l => l + "\n")));
            if (isNew)
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        public static string LogHeader(string run, string grid)
        {
            return "{\"type\":\"header\",\"schema\":1,\"run\":\"" + run + "\",\"grid\":\"" + grid + "\",\"viewer\":\"Test Viewer 7.3.0\",\"attended\":true}";
        }

        /// <summary>A check line of the driver's log. <paramref name="reason"/> null leaves the key out (a log of an older driver); <paramref name="nullReason"/> writes it as null.</summary>
        public static string LogCheck(string id, string suffix, string outcome, int lines = 10, bool deleted = true, int created = 3, int dropped = 0, string reason = null, bool nullReason = false, int puts = 3)
        {
            return "{\"type\":\"check\",\"id\":\"" + id + "\",\"suffix\":\"" + suffix + "\",\"outcome\":\"" + outcome + "\",\"lines\":" + lines + ",\"debug\":0,\"dropped\":" + dropped + ",\"puts\":" + puts + ",\"created\":" + created + ",\"compiled\":true,\"compile_errors\":0,\"seconds\":20,\"deleted\":" + (deleted ? "true" : "false")
                + (reason != null ? ",\"reason\":\"" + reason + "\"" : nullReason ? ",\"reason\":null" : string.Empty) + "}";
        }

        public static string LogOutcome(string outcome)
        {
            return "{\"type\":\"outcome\",\"outcome\":\"" + outcome + "\"}";
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, true);
            }
            catch (IOException)
            {
            }
        }
    }
}
