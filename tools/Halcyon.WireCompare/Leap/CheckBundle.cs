using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>What a check puts in its object: a box of a size, or a kit object by the name it has in the kit folder.</summary>
    internal sealed class BundleObject
    {
        public string Kind { get; init; }

        /// <summary>The box's three sizes in metres; null for a kit.</summary>
        public double[] Size { get; init; }

        /// <summary>The kit item's name; null for a box, and for a kit whose runs each name theirs.</summary>
        public string Item { get; init; }

        public string Label { get; init; }
    }

    internal sealed class BundleNotecard
    {
        public string Name { get; init; }

        public string Description { get; init; }

        public string Text { get; init; }
    }

    internal sealed class BundleScript
    {
        public string Name { get; init; }

        public string Text { get; init; }
    }

    internal sealed class BundleRun
    {
        /// <summary>Appended to the check's id in the file names and the log: empty, or <c>-</c> and up to 16 of a-z and 0-9.</summary>
        public string Suffix { get; init; } = string.Empty;

        /// <summary>This run's kit item, which makes its object a kit.</summary>
        public string Item { get; init; }

        /// <summary>False when the kit object already holds a running script: nothing is put but the notecards.</summary>
        public bool PutScript { get; init; } = true;

        /// <summary>This run's ready line, when it differs from the check's; the empty string means no ready line (touch a few seconds after the object is ready). Null: the check's.</summary>
        public string Ready { get; init; }
    }

    internal sealed class BundleCheck
    {
        public string Id { get; init; }

        public string Title { get; init; }

        public BundleObject Object { get; init; }

        public IReadOnlyList<BundleNotecard> Notecards { get; init; } = Array.Empty<BundleNotecard>();

        /// <summary>The script put into the object; null when no run puts one.</summary>
        public BundleScript Script { get; init; }

        /// <summary>The line that says the script started (<c>H|</c>, <c>P|</c>); empty for none.</summary>
        public string Ready { get; init; }

        /// <summary>The line that ends the run (<c>E|</c>, <c>U|done</c>, <c>G|done</c>).</summary>
        public string End { get; init; }

        public int Seconds { get; init; }

        public int StallSeconds { get; init; }

        public IReadOnlyList<BundleRun> Runs { get; init; }

        /// <summary>Plan B: the kit object that already holds empty items, rezzed instead of a box when the region has no the region's capability that makes an item in an object's contents.</summary>
        public string PlanBKit { get; init; }
    }

    /// <summary>
    /// The bundle the orchestrator writes for one run of checks (brief 66): <c>&lt;run&gt;.bundle.json</c> in the driver's private results directory. **It is read as input**: only through <see cref="ResultFiles"/> (a regular file, the
    /// owner's, mode 0600, not a link, at most 4 MiB), parsed with a bounded <c>JsonDocument</c> (depth 16) into a closed shape in which an unknown key, a duplicate key, a wrong type or a value outside its pattern refuses the whole
    /// bundle, and every string is held to the patch's own bounds, so that a bad bundle fails here and never in the viewer. A refusal is a fixed sentence that names the slot and never repeats a value.
    /// </summary>
    internal sealed class CheckBundle
    {
        public const int Schema = 1;

        public const long MaxBytes = 4L << 20;

        public string Run { get; init; }

        public string Grid { get; init; }

        public DateTime CreatedUtc { get; init; }

        public IReadOnlyList<BundleCheck> Checks { get; init; }

        public static string FileName(string run)
        {
            return run + ".bundle.json";
        }

        public static bool IsCheckId(string id)
        {
            return id != null && IdPattern.IsMatch(id);
        }

        public static bool IsRunId(string run)
        {
            return run != null && RunPattern.IsMatch(run);
        }

        /// <summary>The bundle in <paramref name="directory"/> that was made for this run id, or null with a refusal.</summary>
        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        public static CheckBundle Load(string directory, string run, DateTime now, string gridLabel, TimeSpan maxAge, out string refusal)
        {
            if (!IsRunId(run))
            {
                refusal = "The bundle's name is not a run id.";
                return null;
            }

            byte[] bytes = ResultFiles.ReadBounded(directory, FileName(run), MaxBytes, out string why);
            if (bytes == null)
            {
                refusal = "The bundle is not read: " + why;
                return null;
            }

            CheckBundle bundle;
            try
            {
                bundle = Parse(bytes, run);
            }
            catch (BundleException e)
            {
                refusal = "The bundle is not in the closed form: " + e.Slot + ".";
                return null;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException or OverflowException)
            {
                refusal = "The bundle is not in the closed form: it is not the JSON the orchestrator writes.";
                return null;
            }

            if (bundle.CreatedUtc > now + FutureSlack)
            {
                refusal = "The bundle is dated in the future.";
                return null;
            }

            if (now - bundle.CreatedUtc > maxAge)
            {
                refusal = "The bundle is too old (more than " + ((int)maxAge.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " minutes): make a new one.";
                return null;
            }

            if (bundle.Grid != gridLabel)
            {
                refusal = "The bundle was made for another grid label than the viewer's.";
                return null;
            }

            refusal = null;
            return bundle;
        }

        /// <summary>The newest bundle in the directory (by its run id, which starts with its time), or null with a refusal; an older bundle is never used instead of a newest one that is refused. A bundle that has a check log has been run.</summary>
        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        public static CheckBundle LoadNewest(string directory, DateTime now, string gridLabel, TimeSpan maxAge, out string refusal)
        {
            string newest = null;
            try
            {
                foreach (string name in ResultFiles.NamesEndingWith(directory, ".bundle.json"))
                {
                    string run = name.Substring(0, name.Length - ".bundle.json".Length);
                    if (IsRunId(run) && (newest == null || string.CompareOrdinal(run, newest) > 0))
                        newest = run;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                refusal = "The results directory cannot be read.";
                return null;
            }

            if (newest == null)
            {
                refusal = "No bundle is waiting in the results directory: run halcyon-wire lsl-check first.";
                return null;
            }

            if (ResultFiles.Exists(directory, newest + ".check.jsonl"))
            {
                refusal = "That bundle has already been run: make a new one.";
                return null;
            }

            return Load(directory, newest, now, gridLabel, maxAge, out refusal);
        }

        private static readonly Regex RunPattern = new Regex("^[0-9]{8}T[0-9]{6}Z-[0-9a-f]{8}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex IdPattern = new Regex("^[0-9]{2}[a-z]?-[a-z0-9-]{1,40}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex SuffixPattern = new Regex("^(?:-[a-z0-9]{1,16})?\\z", RegexOptions.CultureInvariant);
        private static readonly Regex LinePattern = new Regex("^[A-Z]\\|[A-Za-z0-9 _.-]{0,30}\\z", RegexOptions.CultureInvariant);
        private static readonly TimeSpan FutureSlack = TimeSpan.FromMinutes(5);

        private const int MaxChecks = 32;
        private const int MaxNotecards = 16;
        private const int MaxRuns = 4;

        private sealed class BundleException : Exception
        {
            public BundleException(string slot)
                : base("closed form")
            {
                Slot = slot;
            }

            public string Slot { get; }
        }

        /// <summary>A JSON object read once, key by key: a key not asked for, a key twice, or a value of the wrong kind refuses the bundle, and the refusal names the slot and never the key or the value.</summary>
        private sealed class Closed
        {
            private readonly Dictionary<string, JsonElement> _keys = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            private readonly HashSet<string> _used = new HashSet<string>(StringComparer.Ordinal);
            private readonly string _path;

            public Closed(JsonElement element, string path)
            {
                _path = path;
                if (element.ValueKind != JsonValueKind.Object)
                    throw new BundleException(path);
                foreach (JsonProperty p in element.EnumerateObject())
                {
                    if (!_keys.TryAdd(p.Name, p.Value))
                        throw new BundleException(path);
                }
            }

            public string Path => _path;

            public bool Has(string key)
            {
                return _keys.ContainsKey(key);
            }

            private JsonElement Take(string key, JsonValueKind kind)
            {
                if (!_keys.TryGetValue(key, out JsonElement e) || e.ValueKind != kind)
                    throw new BundleException(_path + "." + key);
                _used.Add(key);
                return e;
            }

            public string Str(string key, Func<string, bool> fits)
            {
                string s = Take(key, JsonValueKind.String).GetString();
                if (s == null || !fits(s))
                    throw new BundleException(_path + "." + key);
                return s;
            }

            public int Int(string key, int lo, int hi)
            {
                JsonElement e = Take(key, JsonValueKind.Number);
                if (!e.TryGetInt32(out int v) || v < lo || v > hi)
                    throw new BundleException(_path + "." + key);
                return v;
            }

            public bool Bool(string key)
            {
                if (!_keys.TryGetValue(key, out JsonElement e) || (e.ValueKind != JsonValueKind.True && e.ValueKind != JsonValueKind.False))
                    throw new BundleException(_path + "." + key);
                _used.Add(key);
                return e.ValueKind == JsonValueKind.True;
            }

            public JsonElement Array(string key, int min, int max)
            {
                JsonElement e = Take(key, JsonValueKind.Array);
                int n = e.GetArrayLength();
                if (n < min || n > max)
                    throw new BundleException(_path + "." + key);
                return e;
            }

            public Closed Object(string key)
            {
                JsonElement e = Take(key, JsonValueKind.Object);
                return new Closed(e, _path + "." + key);
            }

            public void Done()
            {
                if (_used.Count != _keys.Count)
                    throw new BundleException(_path);
            }
        }

        private static bool Printable(string s, int max)
        {
            if (s.Length > max)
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

        internal static CheckBundle Parse(byte[] bytes, string run)
        {
            using JsonDocument doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            Closed top = new Closed(doc.RootElement, "bundle");
            if (top.Int("schema", Schema, Schema) != Schema)
                throw new BundleException("bundle.schema");
            string found = top.Str("run", IsRunId);
            if (found != run)
                throw new BundleException("bundle.run");
            string grid = top.Str("grid", Signature.SignatureWriter.IsLabel);
            string created = top.Str("created_utc", s => s.Length == 20);
            if (!DateTime.TryParseExact(created, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime createdUtc))
                throw new BundleException("bundle.created_utc");
            JsonElement list = top.Array("checks", 1, MaxChecks);
            List<BundleCheck> checks = new List<BundleCheck>();
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            int index = 0;
            foreach (JsonElement c in list.EnumerateArray())
            {
                BundleCheck check = ReadCheck(c, "checks[" + index.ToString(CultureInfo.InvariantCulture) + "]");
                if (!ids.Add(check.Id))
                    throw new BundleException("checks[" + index.ToString(CultureInfo.InvariantCulture) + "].id");
                checks.Add(check);
                index++;
            }

            top.Done();
            return new CheckBundle { Run = found, Grid = grid, CreatedUtc = createdUtc, Checks = checks };
        }

        private static BundleCheck ReadCheck(JsonElement element, string path)
        {
            Closed c = new Closed(element, path);
            string id = c.Str("id", s => IdPattern.IsMatch(s));
            string title = c.Str("title", s => s.Length > 0 && Printable(s, 80));
            Closed o = c.Object("object");
            string kind = o.Str("kind", s => s is "box" or "kit");
            double[] size = null;
            string item = null;
            if (kind == "box")
            {
                JsonElement sizes = o.Array("size", 3, 3);
                size = new double[3];
                int i = 0;
                foreach (JsonElement e in sizes.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Number || !e.TryGetDouble(out size[i]) || !HarnessLimits.IsReal(size[i], HarnessLimits.SizeMin, HarnessLimits.SizeMax))
                        throw new BundleException(o.Path + ".size");
                    i++;
                }
            }
            else if (o.Has("item"))
            {
                item = o.Str("item", HarnessLimits.IsItemName);
            }

            string label = o.Str("label", HarnessLimits.IsLabel);
            o.Done();

            List<BundleNotecard> notecards = new List<BundleNotecard>();
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            int n = 0;
            foreach (JsonElement e in c.Array("notecards", 0, MaxNotecards).EnumerateArray())
            {
                Closed nc = new Closed(e, path + ".notecards[" + n.ToString(CultureInfo.InvariantCulture) + "]");
                string name = nc.Str("name", HarnessLimits.IsItemName);
                if (!names.Add(name))
                    throw new BundleException(nc.Path + ".name");
                notecards.Add(new BundleNotecard
                {
                    Name = name,
                    Description = nc.Str("description", s => HarnessLimits.IsItemText(s, HarnessLimits.DescriptionMax, true)),
                    Text = nc.Str("text", s => HarnessLimits.IsText(s, false)),
                });
                nc.Done();
                n++;
            }

            BundleScript script = null;
            if (c.Has("script"))
            {
                Closed sc = c.Object("script");
                script = new BundleScript { Name = sc.Str("name", HarnessLimits.IsItemName), Text = sc.Str("text", s => HarnessLimits.IsText(s, true)) };
                sc.Done();
            }

            string ready = c.Str("ready", LineOrEmpty);
            string end = c.Str("end", s => s.Length > 0 && LinePattern.IsMatch(s));
            int seconds = c.Int("seconds", 30, 3600);
            int stall = c.Int("stall_seconds", 10, 600);
            string planB = c.Has("plan_b_kit") ? c.Str("plan_b_kit", HarnessLimits.IsItemName) : null;

            List<BundleRun> runs = new List<BundleRun>();
            HashSet<string> suffixes = new HashSet<string>(StringComparer.Ordinal);
            int r = 0;
            foreach (JsonElement e in c.Array("runs", 1, MaxRuns).EnumerateArray())
            {
                Closed rc = new Closed(e, path + ".runs[" + r.ToString(CultureInfo.InvariantCulture) + "]");
                string suffix = rc.Str("suffix", s => SuffixPattern.IsMatch(s));
                if (!suffixes.Add(suffix))
                    throw new BundleException(rc.Path + ".suffix");
                string runItem = rc.Has("item") ? rc.Str("item", HarnessLimits.IsItemName) : null;
                bool put = !rc.Has("put_script") || rc.Bool("put_script");
                string runReady = rc.Has("ready") ? rc.Str("ready", LineOrEmpty) : null;
                rc.Done();
                if (put && script == null)
                    throw new BundleException(path + ".script");
                if (kind == "kit" && item == null && runItem == null)
                    throw new BundleException(rc.Path + ".item");
                runs.Add(new BundleRun { Suffix = suffix, Item = runItem, PutScript = put, Ready = runReady });
                r++;
            }

            c.Done();
            return new BundleCheck
            {
                Id = id,
                Title = title,
                Object = new BundleObject { Kind = kind, Size = size, Item = item, Label = label },
                Notecards = notecards,
                Script = script,
                Ready = ready,
                End = end,
                Seconds = seconds,
                StallSeconds = stall,
                Runs = runs,
                PlanBKit = planB,
            };
        }
    }
}
