using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>
    /// A results file as the helper writes it (<c>parse</c>), read into what the orchestrator needs: whether the run was complete, the answers, which cases were never answered and which known answers held. Read as input: a bounded
    /// <c>JsonDocument</c>, and a shape that is not the helper's is refused (null), never guessed at.
    /// </summary>
    internal sealed class ParsedResults
    {
        public bool Complete { get; init; }

        /// <summary>Case id to the answer's tokens, each as <c>kind:normalised value</c>.</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> Answers { get; init; }

        public IReadOnlyList<string> Missing { get; init; }

        public IReadOnlyList<string> Unasked { get; init; }

        /// <summary>Whether the helper was given case files (the coverage and the known answers are there only then).</summary>
        public bool HadCases { get; init; }

        /// <summary>Known answer id to whether it held.</summary>
        public IReadOnlyDictionary<string, bool> Expectations { get; init; }

        public bool SelfTestRan => Expectations.Keys.Any(IsSelfTest);

        public bool SelfTestPassed => SelfTestRan && Expectations.Where(p => IsSelfTest(p.Key)).All(p => p.Value);

        /// <summary>Known answers that are not the self-test's: how many held and how many there are.</summary>
        public (int passed, int total) Known => (Expectations.Count(p => !IsSelfTest(p.Key) && p.Value), Expectations.Count(p => !IsSelfTest(p.Key)));

        /// <summary>Cases answered and cases asked, the self-test's not counted.</summary>
        public (int answered, int asked) Coverage
        {
            get
            {
                int answered = Answers.Keys.Count(k => !IsSelfTest(k) && !Unasked.Contains(k));
                int missing = Missing.Count(k => !IsSelfTest(k));
                return (answered, answered + missing);
            }
        }

        public static bool IsSelfTest(string id)
        {
            return id.StartsWith("st-", StringComparison.Ordinal);
        }

        /// <summary>The results in the helper's JSON, or null with a fixed sentence.</summary>
        public static ParsedResults Read(byte[] json, out string problem)
        {
            problem = null;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("results", out JsonElement results) || results.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("complete", out JsonElement complete) || (complete.ValueKind != JsonValueKind.True && complete.ValueKind != JsonValueKind.False))
                {
                    problem = "the results file is not in the helper's form";
                    return null;
                }

                Dictionary<string, IReadOnlyList<string>> answers = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
                foreach (JsonProperty p in results.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.Array)
                    {
                        problem = "the results file is not in the helper's form";
                        return null;
                    }

                    List<string> tokens = new List<string>();
                    foreach (JsonElement t in p.Value.EnumerateArray())
                    {
                        if (t.ValueKind != JsonValueKind.Array || t.GetArrayLength() != 2 || t[0].ValueKind != JsonValueKind.String)
                        {
                            problem = "the results file is not in the helper's form";
                            return null;
                        }

                        string value = t[1].ValueKind == JsonValueKind.String ? t[1].GetString() : t[1].ValueKind == JsonValueKind.Number ? t[1].GetRawText() : null;
                        if (value == null)
                        {
                            problem = "the results file is not in the helper's form";
                            return null;
                        }

                        tokens.Add(LslTokens.Normal(t[0].GetString(), value));
                    }

                    answers[p.Name] = tokens;
                }

                List<string> missing = new List<string>();
                List<string> unasked = new List<string>();
                bool hadCases = false;
                if (root.TryGetProperty("coverage", out JsonElement coverage) && coverage.ValueKind == JsonValueKind.Object)
                {
                    hadCases = true;
                    if (coverage.TryGetProperty("missing", out JsonElement m) && m.ValueKind == JsonValueKind.Array)
                        missing.AddRange(m.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()));
                    if (coverage.TryGetProperty("unasked", out JsonElement u) && u.ValueKind == JsonValueKind.Array)
                        unasked.AddRange(u.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()));
                }

                Dictionary<string, bool> expectations = new Dictionary<string, bool>(StringComparer.Ordinal);
                if (root.TryGetProperty("expectations", out JsonElement ex) && ex.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty p in ex.EnumerateObject())
                    {
                        bool held = p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("pass", out JsonElement pass) && pass.ValueKind == JsonValueKind.True;
                        expectations[p.Name] = held;
                    }
                }

                return new ParsedResults { Complete = complete.ValueKind == JsonValueKind.True, Answers = answers, Missing = missing, Unasked = unasked, HadCases = hadCases, Expectations = expectations };
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                problem = "the results file is not JSON";
                return null;
            }
        }
    }

    /// <summary>The helper's own way of comparing answers (floats to 6 decimals, vectors and rotations to 5, everything else exactly), written once here so that a recorded answer and a new one are compared as the helper would.</summary>
    internal static class LslTokens
    {
        /// <summary>One token, its value decoded and put in a form two runs can be compared in: <c>kind:value</c>.</summary>
        public static string Normal(string kind, string value)
        {
            try
            {
                if (kind == "f")
                    return "f:" + double.Parse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture).ToString("F6", CultureInfo.InvariantCulture);
                if (kind == "v" || kind == "r")
                {
                    string[] parts = value.Trim().TrimStart('<').TrimEnd('>').Split(',');
                    return kind + ":" + string.Join(",", parts.Select(p => double.Parse(p.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture).ToString("F5", CultureInfo.InvariantCulture)));
                }
            }
            catch (FormatException)
            {
            }
            catch (OverflowException)
            {
            }

            return kind + ":" + value;
        }

        /// <summary>The tokens of a recorded answer (<c>s:..|i:..</c>, a string percent-encoded), normalised.</summary>
        public static IReadOnlyList<string> Tokens(string answer)
        {
            if (answer.Length == 0)
                return Array.Empty<string>();
            List<string> tokens = new List<string>();
            foreach (string token in answer.Split('|'))
            {
                int colon = token.IndexOf(':');
                if (colon <= 0)
                {
                    tokens.Add("?:" + token);
                    continue;
                }

                string kind = token.Substring(0, colon);
                string value = token.Substring(colon + 1);
                tokens.Add(Normal(kind, kind == "i" ? value : Unescape(value)));
            }

            return tokens;
        }

        private static string Unescape(string value)
        {
            try
            {
                return Uri.UnescapeDataString(value);
            }
            catch (UriFormatException)
            {
                return value;
            }
        }
    }

    /// <summary>What the comparison with a recorded fixture found (brief 66): the answers that are the same, the ones that changed (each with what was recorded and what it is now), the ones the fixture has no line for and the recorded ones the new run did not answer.</summary>
    internal sealed class FixtureComparison
    {
        public int Same { get; init; }

        public IReadOnlyList<(string id, string recorded, string now)> Changed { get; init; }

        public IReadOnlyList<string> NotInFixture { get; init; }

        public IReadOnlyList<string> MissingNow { get; init; }

        /// <summary>The comparison, or null when the fixture has no line that can be read.</summary>
        public static FixtureComparison Compare(string fixtureText, ParsedResults results)
        {
            Regex rawNumbers = new Regex("^-?[0-9]+( -?[0-9]+)*\\z", RegexOptions.CultureInvariant);
            Dictionary<string, IReadOnlyList<string>> recorded = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (string raw in fixtureText.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string[] columns = line.Split('\t');
                if (columns.Length < 2)
                    continue;
                string id = columns[0].Split('|')[0];
                // The profile fixture's answer column is the rule; the harness's own numbers are its fourth column, and that is what a new run answers.
                if (columns.Length >= 4 && rawNumbers.IsMatch(columns[3]))
                    recorded[id] = LslTokens.Tokens(string.Join("|", columns[3].Split(' ').Select(n => "i:" + n)));
                else
                    recorded[id] = LslTokens.Tokens(columns[1]);
            }

            if (recorded.Count == 0)
                return null;

            int same = 0;
            List<(string, string, string)> changed = new List<(string, string, string)>();
            List<string> notInFixture = new List<string>();
            foreach (KeyValuePair<string, IReadOnlyList<string>> answer in results.Answers.Where(a => !ParsedResults.IsSelfTest(a.Key)).OrderBy(a => a.Key, StringComparer.Ordinal))
            {
                if (!recorded.TryGetValue(answer.Key, out IReadOnlyList<string> then))
                    notInFixture.Add(answer.Key);
                else if (then.SequenceEqual(answer.Value))
                    same++;
                else
                    changed.Add((answer.Key, Show(then), Show(answer.Value)));
            }

            List<string> missingNow = recorded.Keys.Where(k => !results.Answers.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
            return new FixtureComparison { Same = same, Changed = changed, NotInFixture = notInFixture, MissingNow = missingNow };
        }

        private static string Show(IReadOnlyList<string> tokens)
        {
            string text = string.Join("|", tokens);
            StringBuilder b = new StringBuilder();
            foreach (char c in text.Length > 160 ? text.Substring(0, 160) + "..." : text)
                b.Append(c >= 0x20 && c < 0x7F ? c : '?');
            return b.ToString();
        }
    }

    /// <summary>The names of the files the orchestrator makes in the results folder (brief 66), and the rule that none is ever overwritten.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal static class LslResultNames
    {
        private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        /// <summary>
        /// A new, empty file, **mode 0600 from its first byte** (a results file holds a region's name and the rest of what the owner's chat file held). Created with <c>CreateNew</c>, so an existing file or a link planted under the name is an
        /// <see cref="IOException"/> and is never replaced or followed.
        /// </summary>
        public static FileStream CreatePrivateNew(string path)
        {
            return new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 1, UnixCreateMode = Private });
        }

        /// <summary>The stem of a results file: <c>&lt;id&gt;&lt;suffix&gt;-&lt;yyyy-mm-dd&gt;</c>, and <c>-&lt;label&gt;</c> after it for every grid but Second Life's own (<c>sl</c>), so a beta or a Halcyon run never sits under the name of a Second Life one.</summary>
        public static string Stem(string id, string suffix, DateTime date, string label)
        {
            return id + suffix + "-" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + (label == "sl" ? string.Empty : "-" + label);
        }

        /// <summary>
        /// Makes the file empty and new, under the first of <c>stem + extension</c>, <c>stem-2 + extension</c>, ... that does not exist, and returns its name. Created with <c>CreateNew</c>, so a name that appeared meanwhile (or a link planted
        /// under it) is skipped, never followed, and nothing is replaced. The helper then writes into the file that is already there.
        /// </summary>
        public static string Reserve(string directory, string stem, string extension, out string chosenStem)
        {
            for (int n = 1; n < 1000; n++)
            {
                string candidateStem = n == 1 ? stem : stem + "-" + n.ToString(CultureInfo.InvariantCulture);
                string name = candidateStem + extension;
                try
                {
                    using FileStream stream = CreatePrivateNew(Path.Combine(directory, name));
                    chosenStem = candidateStem;
                    return name;
                }
                catch (IOException) when (File.Exists(Path.Combine(directory, name)) || new FileInfo(Path.Combine(directory, name)).LinkTarget != null)
                {
                    // Taken (or a link planted there): the next one.
                }
            }

            throw new IOException("Too many results files of that name.");
        }

        private static readonly Regex DatedName = new Regex("^(?<stem>.+)-(?<date>[0-9]{4}-[0-9]{2}-[0-9]{2})(?:-(?<n>[0-9]+))?\\.json\\z", RegexOptions.CultureInvariant);

        /// <summary>The newest Second Life results file of a check run (the same id and suffix, no grid label after the date): the one a Halcyon run is compared with. Null when there is none.</summary>
        public static string NewestSecondLife(string directory, string id, string suffix)
        {
            string wanted = id + suffix;
            string best = null;
            (string date, int n) bestKey = (string.Empty, 0);
            foreach (string file in Directory.GetFiles(directory, wanted + "-*.json"))
            {
                string name = Path.GetFileName(file);
                Match m = DatedName.Match(name);
                if (!m.Success || m.Groups["stem"].Value != wanted)
                    continue;
                (string, int) key = (m.Groups["date"].Value, m.Groups["n"].Success ? int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) : 1);
                if (best == null || string.CompareOrdinal(key.Item1, bestKey.date) > 0 || (key.Item1 == bestKey.date && key.Item2 > bestKey.n))
                {
                    best = name;
                    bestKey = key;
                }
            }

            return best;
        }
    }
}
