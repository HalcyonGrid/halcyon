using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Capture;

namespace Halcyon.WireCompare.Leap
{
    internal sealed class LslRunSpec
    {
        public string Suffix { get; init; } = string.Empty;

        public string Item { get; init; }

        public bool PutScript { get; init; } = true;

        /// <summary>This run's ready line, when it differs from the check's (the empty string: none). Null: the check's.</summary>
        public string Ready { get; init; }

        /// <summary>A probe run's own id files (for the parse's coverage), or null: the check's.</summary>
        public IReadOnlyList<string> Cases { get; init; }
    }

    internal sealed class LslNotecardSpec
    {
        public string Name { get; init; }

        public string Description { get; init; }

        public string Text { get; init; }
    }

    /// <summary>One automatic check, read from its <c>check.json</c> (brief 66 stage 1). Every path is relative to the checks folder and has been shown to be a regular file inside it.</summary>
    internal sealed class LslCheckSpec
    {
        public string Id { get; init; }

        public string Title { get; init; }

        /// <summary><c>harness</c> (the core and a suite, parsed by the helper) or <c>probe</c> (its own script).</summary>
        public string Kind { get; init; }

        public string Suite { get; init; }

        public string Probe { get; init; }

        public IReadOnlyList<string> Cases { get; init; }

        public IReadOnlyList<LslNotecardSpec> Notecards { get; init; }

        public string ObjectKind { get; init; }

        public double[] Size { get; init; }

        public string Item { get; init; }

        public string Ready { get; init; }

        public string End { get; init; }

        public int Seconds { get; init; }

        public int StallSeconds { get; init; }

        public int Order { get; init; }

        public IReadOnlyList<LslRunSpec> Runs { get; init; }

        public string Fixture { get; init; }

        public string Register { get; init; }

        public string Manual { get; init; }

        public string Needs { get; init; }

        public string PlanBKit { get; init; }

        /// <summary>A probe that does not end with the harness's <c>E|</c> line says its answers in lines of its own (<c>U|</c>, <c>G|</c>): they are kept as said, not parsed into results.</summary>
        public bool LinesOnly => Kind == "probe" && End != "E|";

        /// <summary>The name the object's label is made of: the id, at most 32 characters of <c>[a-z0-9-]</c>.</summary>
        public string Label
        {
            get
            {
                string label = Id.Length > HarnessLimits.LabelMax ? Id.Substring(0, HarnessLimits.LabelMax) : Id;
                return label.TrimEnd('-');
            }
        }
    }

    /// <summary>
    /// The catalogue of automatic checks: every <c>requests/&lt;NN-topic&gt;/check.json</c> of the checks folder (brief 66). **A closed schema**: an unknown key, a key twice, a wrong type, a value outside its pattern, a path that is not a plain
    /// regular file inside the folder (a link, a <c>..</c>, a file of another kind) refuses **the whole catalogue**, naming the file and the key and never repeating a value.
    /// </summary>
    internal sealed class LslCatalogue
    {
        public const long MaxSpecBytes = 64 * 1024;
        public const long MaxCaseFileBytes = HarnessLimits.NotecardBytesMax;

        private static readonly Regex IdPattern = new Regex("^[0-9]{2}[a-z]?-[a-z0-9-]{1,40}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex SuitePath = new Regex("^suites/[A-Za-z0-9._-]+\\z", RegexOptions.CultureInvariant);
        private static readonly Regex RequestPath = new Regex("^requests/[0-9]{2}[a-z]?-[a-z0-9-]+/[A-Za-z0-9._-]+\\z", RegexOptions.CultureInvariant);
        private static readonly Regex FixturePath = new Regex("^tests/Halcyon\\.Scripting\\.Tests/Fixtures/lsl-[a-z0-9-]+\\.txt\\z", RegexOptions.CultureInvariant);
        private static readonly Regex RegisterCell = new Regex("^[A-Za-z0-9._/-]{1,200}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex SuffixPattern = new Regex("^(?:-[a-z0-9]{1,16})?\\z", RegexOptions.CultureInvariant);
        private static readonly Regex LinePattern = new Regex("^[A-Z]\\|[A-Za-z0-9 _.-]{0,30}\\z", RegexOptions.CultureInvariant);

        public const string SelfTestCases = "selftest-cases.txt";

        /// <summary>The checks folder as it really is (links followed once, here).</summary>
        public string Directory { get; init; }

        /// <summary>The checks in the order they run: the lower <c>order</c> first, then by id.</summary>
        public IReadOnlyList<LslCheckSpec> Checks { get; init; }

        private sealed class SpecException : Exception
        {
            public SpecException(string slot)
                : base("closed form")
            {
                Slot = slot;
            }

            public string Slot { get; }
        }

        /// <summary>The catalogue, or null with the problems (fixed sentences naming a file and a key). The folder must hold <c>requests</c>; a request folder with no <c>check.json</c> is a manual check and is not here.</summary>
        public static LslCatalogue Load(string checksDirectory, out IReadOnlyList<string> problems)
        {
            List<string> found = new List<string>();
            problems = found;
            string real;
            try
            {
                real = PrivatePaths.RealPath(Path.GetFullPath(checksDirectory));
                if (!System.IO.Directory.Exists(real))
                {
                    found.Add("The checks folder does not exist.");
                    return null;
                }

                if (!System.IO.Directory.Exists(Path.Combine(real, "requests")))
                {
                    found.Add("The checks folder has no requests folder.");
                    return null;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                found.Add("The checks folder cannot be read.");
                return null;
            }

            List<LslCheckSpec> checks = new List<LslCheckSpec>();
            string requests = Path.Combine(real, "requests");
            List<string> folders;
            try
            {
                folders = System.IO.Directory.GetDirectories(requests).Select(Path.GetFileName).OrderBy(f => f, StringComparer.Ordinal).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                found.Add("The requests folder cannot be read.");
                return null;
            }

            foreach (string folder in folders)
            {
                string relative = "requests/" + folder + "/check.json";
                string spec = Path.Combine(requests, folder, "check.json");
                if (!File.Exists(spec) && new FileInfo(spec).LinkTarget == null)
                    continue;
                try
                {
                    byte[] bytes = ReadRegular(real, relative, MaxSpecBytes);
                    if (bytes == null)
                        throw new SpecException("the file (not a regular file inside the folder, or too large)");
                    checks.Add(Parse(real, folder, bytes));
                }
                catch (SpecException e)
                {
                    found.Add(relative + ": " + e.Slot + " is not in the closed form.");
                }
                catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or IOException or UnauthorizedAccessException)
                {
                    found.Add(relative + ": it is not the JSON a check description is.");
                }
            }

            foreach (IGrouping<string, LslCheckSpec> group in checks.GroupBy(c => c.Register, StringComparer.Ordinal).Where(g => g.Count() > 1))
                found.Add("Two checks name the same register row: " + string.Join(", ", group.Select(c => c.Id)) + ".");

            if (found.Count > 0)
                return null;
            return new LslCatalogue { Directory = real, Checks = checks.OrderBy(c => c.Order).ThenBy(c => c.Id, StringComparer.Ordinal).ToList() };
        }

        /// <summary>
        /// The full path of a file the checks folder holds, or null: the relative path has no <c>..</c>, no empty or dot part, and neither it nor any folder above it inside the checks folder is a link; the file is a regular file.
        /// </summary>
        public static string ResolveFile(string realDirectory, string relative)
        {
            if (string.IsNullOrEmpty(relative) || relative.Contains("..", StringComparison.Ordinal) || relative.StartsWith("/", StringComparison.Ordinal) || relative.Contains('\\', StringComparison.Ordinal))
                return null;
            string[] parts = relative.Split('/');
            string current = realDirectory;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0 || parts[i] == ".")
                    return null;
                current = Path.Combine(current, parts[i]);
                bool last = i == parts.Length - 1;
                try
                {
                    FileSystemInfo info = last ? new FileInfo(current) : new DirectoryInfo(current);
                    if (info.LinkTarget != null || !info.Exists)
                        return null;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return null;
                }
            }

            return current;
        }

        /// <summary>The bytes of a regular file of the folder (not a link, not too large), or null.</summary>
        public static byte[] ReadRegular(string realDirectory, string relative, long maxBytes)
        {
            string path = ResolveFile(realDirectory, relative);
            if (path == null)
                return null;
            try
            {
                FileInfo info = new FileInfo(path);
                if (info.Length > maxBytes)
                    return null;
                using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.None);
                if (!stream.CanSeek)
                    return null;
                byte[] buffer = new byte[stream.Length];
                int total = 0;
                int n;
                while (total < buffer.Length && (n = stream.Read(buffer, total, buffer.Length - total)) > 0)
                    total += n;
                return total == buffer.Length ? buffer : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>The text of a regular file of the folder as strict UTF-8 with no NUL, or null.</summary>
        public static string ReadText(string realDirectory, string relative, long maxBytes)
        {
            byte[] bytes = ReadRegular(realDirectory, relative, maxBytes);
            if (bytes == null)
                return null;
            try
            {
                string text = new UTF8Encoding(false, true).GetString(bytes);
                return text.Contains('\0', StringComparison.Ordinal) ? null : text;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        /// <summary>A JSON object read once, key by key (the bundle reader's way): a key not asked for, a key twice or a value of the wrong kind refuses, and the refusal names the slot.</summary>
        private sealed class Closed
        {
            private readonly Dictionary<string, JsonElement> _keys = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            private readonly HashSet<string> _used = new HashSet<string>(StringComparer.Ordinal);

            public Closed(JsonElement element, string path)
            {
                Path = path;
                if (element.ValueKind != JsonValueKind.Object)
                    throw new SpecException(path);
                foreach (JsonProperty p in element.EnumerateObject())
                {
                    if (!_keys.TryAdd(p.Name, p.Value))
                        throw new SpecException(path + " (a key twice)");
                }
            }

            public string Path { get; }

            public bool Has(string key)
            {
                return _keys.ContainsKey(key);
            }

            private JsonElement Take(string key, JsonValueKind kind)
            {
                if (!_keys.TryGetValue(key, out JsonElement e) || e.ValueKind != kind)
                    throw new SpecException(Path + "." + key);
                _used.Add(key);
                return e;
            }

            public string Str(string key, Func<string, bool> fits)
            {
                string s = Take(key, JsonValueKind.String).GetString();
                if (s == null || !fits(s))
                    throw new SpecException(Path + "." + key);
                return s;
            }

            public int Int(string key, int lo, int hi)
            {
                JsonElement e = Take(key, JsonValueKind.Number);
                if (!e.TryGetInt32(out int v) || v < lo || v > hi)
                    throw new SpecException(Path + "." + key);
                return v;
            }

            public bool Bool(string key)
            {
                if (!_keys.TryGetValue(key, out JsonElement e) || (e.ValueKind != JsonValueKind.True && e.ValueKind != JsonValueKind.False))
                    throw new SpecException(Path + "." + key);
                _used.Add(key);
                return e.ValueKind == JsonValueKind.True;
            }

            public JsonElement Array(string key, int min, int max)
            {
                JsonElement e = Take(key, JsonValueKind.Array);
                int n = e.GetArrayLength();
                if (n < min || n > max)
                    throw new SpecException(Path + "." + key);
                return e;
            }

            public Closed Object(string key)
            {
                return new Closed(Take(key, JsonValueKind.Object), Path + "." + key);
            }

            public void Done()
            {
                if (_used.Count != _keys.Count)
                    throw new SpecException(Path + " (a key that is not in the form)");
            }
        }

        private static bool Printable(string s, int min, int max)
        {
            if (s.Length < min || s.Length > max)
                return false;
            foreach (char c in s)
            {
                if (c < 0x20 || c > 0x7E)
                    return false;
            }

            return true;
        }

        private static bool LineOrEmpty(string s)
        {
            return s.Length == 0 || LinePattern.IsMatch(s);
        }

        private static IReadOnlyList<string> Paths(Closed c, string key, int min, int max, string folder, bool allowSelfTest)
        {
            List<string> paths = new List<string>();
            int i = 0;
            foreach (JsonElement e in c.Array(key, min, max).EnumerateArray())
            {
                string slot = c.Path + "." + key + "[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                if (e.ValueKind != JsonValueKind.String)
                    throw new SpecException(slot);
                string path = e.GetString();
                // A request's own files only: a path into another request, into the suites or elsewhere is not a case file of this check.
                bool fits = RequestPath.IsMatch(path) && path.StartsWith("requests/" + folder + "/", StringComparison.Ordinal);
                if (!fits && !(allowSelfTest && path == SelfTestCases))
                    throw new SpecException(slot);
                if (paths.Contains(path))
                    throw new SpecException(slot);
                paths.Add(path);
                i++;
            }

            return paths;
        }

        private static LslCheckSpec Parse(string realDirectory, string folder, byte[] bytes)
        {
            using JsonDocument doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            Closed top = new Closed(doc.RootElement, "check");
            if (top.Int("schema", 1, 1) != 1)
                throw new SpecException("check.schema");
            string id = top.Str("id", s => IdPattern.IsMatch(s));
            if (id != folder)
                throw new SpecException("check.id (it is not the folder's name)");
            string title = top.Str("title", s => Printable(s, 1, 80));
            string kind = top.Str("kind", s => s is "harness" or "probe");
            string suite = null;
            string probe = null;
            if (kind == "harness")
            {
                suite = top.Str("suite", s => SuitePath.IsMatch(s));
                if (top.Has("probe"))
                    throw new SpecException("check.probe (a harness has a suite)");
            }
            else
            {
                probe = top.Str("probe", s => RequestPath.IsMatch(s) && s.StartsWith("requests/" + folder + "/", StringComparison.Ordinal));
                if (top.Has("suite"))
                    throw new SpecException("check.suite (a probe has its own script)");
            }

            IReadOnlyList<string> cases = Paths(top, "cases", kind == "harness" ? 1 : 0, 8, folder, false);

            List<LslNotecardSpec> notecards = new List<LslNotecardSpec>();
            if (top.Has("notecards"))
            {
                int n = 0;
                foreach (JsonElement e in top.Array("notecards", 0, 8).EnumerateArray())
                {
                    Closed nc = new Closed(e, "check.notecards[" + n.ToString(CultureInfo.InvariantCulture) + "]");
                    string name = nc.Str("name", HarnessLimits.IsItemName);
                    if (notecards.Any(x => x.Name == name) || name.StartsWith("cases", StringComparison.Ordinal) || name == "harness")
                        throw new SpecException(nc.Path + ".name");
                    notecards.Add(new LslNotecardSpec
                    {
                        Name = name,
                        Description = nc.Str("description", s => HarnessLimits.IsItemText(s, HarnessLimits.DescriptionMax, true)),
                        Text = nc.Str("text", s => Encoding.UTF8.GetByteCount(s) <= 1000 && HarnessLimits.IsText(s, false)),
                    });
                    nc.Done();
                    n++;
                }
            }

            Closed o = top.Object("object");
            string objectKind = o.Str("kind", s => s is "box" or "kit");
            double[] size = null;
            string item = null;
            if (objectKind == "box")
            {
                size = new double[3];
                int i = 0;
                foreach (JsonElement e in o.Array("size", 3, 3).EnumerateArray())
                {
                    // At most 3 m: the viewer's current bound for a box side (a larger one it refuses).
                    if (e.ValueKind != JsonValueKind.Number || !e.TryGetDouble(out size[i]) || !HarnessLimits.IsReal(size[i], HarnessLimits.SizeMin, 3.0))
                        throw new SpecException(o.Path + ".size");
                    i++;
                }

                if (o.Has("item"))
                    throw new SpecException(o.Path + ".item (a box has no item)");
            }
            else if (o.Has("item"))
            {
                item = o.Str("item", HarnessLimits.IsItemName);
            }

            o.Done();

            string ready = top.Str("ready", LineOrEmpty);
            string end = top.Str("end", s => s.Length > 0 && LinePattern.IsMatch(s));
            int seconds = top.Int("seconds", 30, 3600);
            int stall = top.Int("stall_seconds", 10, 600);
            int order = top.Int("order", 0, 9999);

            List<LslRunSpec> runs = new List<LslRunSpec>();
            int r = 0;
            foreach (JsonElement e in top.Array("runs", 1, 4).EnumerateArray())
            {
                Closed rc = new Closed(e, "check.runs[" + r.ToString(CultureInfo.InvariantCulture) + "]");
                string suffix = rc.Str("suffix", s => SuffixPattern.IsMatch(s));
                if (runs.Any(x => x.Suffix == suffix))
                    throw new SpecException(rc.Path + ".suffix");
                string runItem = rc.Has("item") ? rc.Str("item", HarnessLimits.IsItemName) : null;
                bool put = !rc.Has("put_script") || rc.Bool("put_script");
                string runReady = rc.Has("ready") ? rc.Str("ready", LineOrEmpty) : null;
                IReadOnlyList<string> runCases = null;
                if (rc.Has("cases"))
                {
                    // A harness's notecards are the check's; only a probe's id files can differ from run to run.
                    if (kind == "harness")
                        throw new SpecException(rc.Path + ".cases (a harness run has the check's notecards)");
                    runCases = Paths(rc, "cases", 0, 8, folder, false);
                }

                rc.Done();
                // A run with an item of its own is a kit object whatever the check's object is (the setpos pair beside the box).
                if (objectKind == "kit" && item == null && runItem == null)
                    throw new SpecException(rc.Path + ".item (a kit run names its item)");
                if (!put && runItem == null && objectKind == "box")
                    throw new SpecException(rc.Path + ".put_script (only a kit object can hold a script already)");
                runs.Add(new LslRunSpec { Suffix = suffix, Item = runItem, PutScript = put, Ready = runReady, Cases = runCases });
                r++;
            }

            string fixture = top.Has("fixture") ? top.Str("fixture", s => FixturePath.IsMatch(s)) : null;
            string register = top.Str("register", s => RegisterCell.IsMatch(s));
            string manual = top.Str("manual", s => Printable(s, 1, 300));
            string needs = top.Str("needs", s => Printable(s, 1, 300));
            string planB = top.Has("plan_b_kit") ? top.Str("plan_b_kit", HarnessLimits.IsItemName) : null;
            top.Done();

            // Every named file must be a regular file inside the folder.
            List<string> files = new List<string>(cases);
            if (suite != null)
                files.Add(suite);
            if (probe != null)
                files.Add(probe);
            foreach (LslRunSpec run in runs.Where(x => x.Cases != null))
                files.AddRange(run.Cases);
            foreach (string file in files)
            {
                if (ResolveFile(realDirectory, file) == null)
                    throw new SpecException("check (the file " + file + " is not a regular file inside the folder)");
            }

            return new LslCheckSpec
            {
                Id = id,
                Title = title,
                Kind = kind,
                Suite = suite,
                Probe = probe,
                Cases = cases,
                Notecards = notecards,
                ObjectKind = objectKind,
                Size = size,
                Item = item,
                Ready = ready,
                End = end,
                Seconds = seconds,
                StallSeconds = stall,
                Order = order,
                Runs = runs,
                Fixture = fixture,
                Register = register,
                Manual = manual,
                Needs = needs,
                PlanBKit = planB,
            };
        }
    }
}
