using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Compare;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Kit
{
    internal sealed class ScenarioStep
    {
        public string Op { get; init; }

        public string Name { get; init; }

        public double Seconds { get; init; }

        public int At { get; init; }

        public int Left { get; init; }

        public int Up { get; init; }

        public int Yaw { get; init; }

        public bool On { get; init; }

        public string Text { get; init; }

        public double TimeoutSeconds { get; init; }

        /// <summary>For <c>sit</c>: where the seat is, in metres in the avatar's own frame at the start (forward, left, up).</summary>
        public double Forward { get; init; }

        public double LeftMetres { get; init; }

        public double UpMetres { get; init; }

        public static string Marker(ScenarioStep step) => step.Op is "mark" or "drop" ? step.Name : null;
    }

    internal sealed class ScenarioSpace
    {
        public double RadiusMetres { get; init; }

        public double UpMetres { get; init; }

        public double DownMetres { get; init; }
    }

    internal sealed class ScenarioFile
    {
        public string Name { get; init; }

        public string Purpose { get; init; }

        public IReadOnlyList<string> Grids { get; init; }

        public double DurationSeconds { get; init; }

        public string Cache { get; init; }

        public bool SecondAvatar { get; init; }

        public bool LeavesTestSpace { get; init; }

        /// <summary>The extent the scenario uses, relative to the avatar's start; null when it leaves the test space.</summary>
        public ScenarioSpace Space { get; init; }

        public IReadOnlyList<string> Course { get; init; }

        public IReadOnlyDictionary<string, string> ViewerSettings { get; init; }

        public IReadOnlyList<string> Prerequisites { get; init; }

        public IReadOnlyList<ScenarioStep> Steps { get; init; }

        public IReadOnlyList<string> Manual { get; init; }

        public IReadOnlyList<string> LookAt { get; init; }
    }

    /// <summary>How far from the start the steps of a scenario can take the avatar, by the rough rule of <see cref="ScenarioKit.Reach"/>.</summary>
    internal sealed class ScenarioReach
    {
        public double RadiusMetres { get; init; }

        public double UpMetres { get; init; }
    }

    internal sealed class StepInfo
    {
        public StepInfo(string op, string arguments, string meaning, bool needsPatch)
        {
            Op = op;
            Arguments = arguments;
            Meaning = meaning;
            NeedsPatch = needsPatch;
        }

        public string Op { get; }

        public string Arguments { get; }

        public string Meaning { get; }

        /// <summary>True when the step is carried out by the viewer patch's own operations (the <c>FSTest</c> contract); false when stage C does it with stock operations, or the owner does it at a prompt.</summary>
        public bool NeedsPatch { get; }
    }

    /// <summary>
    /// The scenario kit (brief 51 stage B, ADR 0041 option S): the scenarios an attended run follows on both grids, each a file under <c>scenarios/</c>, embedded in the tool, in a closed step vocabulary that the LEAP
    /// driver of stage C will execute and that a person can follow by hand before the driver exists. A scenario file is part of the repository and is checked as strictly as input, because the driver will act on it:
    /// an op outside the vocabulary, a number outside its range, an unknown key or a manual that disagrees with the steps is refused.
    /// </summary>
    internal static class ScenarioKit
    {
        /// <summary>The test space: ten metres horizontally of the avatar's start, from one metre below to ten metres above it.</summary>
        public const double TestSpaceRadius = 10;

        public const double TestSpaceUp = 10;

        public const double TestSpaceDown = 1;

        /// <summary>The avatar's walking speed, metres a second, in the rough reach the validator holds a scenario to.</summary>
        public const double WalkSpeed = 3.2;

        /// <summary>Running, and flying (horizontally and up), metres a second.</summary>
        public const double RunSpeed = 5.1;

        /// <summary>How far in front of the start the course's wall stands, so how far forward the avatar can get when the course has it.</summary>
        public const double WallDistance = 6;

        public static IReadOnlyList<string> CoursePieces { get; } = new[] { "wall", "ramp", "step", "seat" };

        /// <summary>The closed step vocabulary. A step with <see cref="StepInfo.NeedsPatch"/> is carried out by one of the viewer patch's own operations (its contract, version 1); the others need none.</summary>
        public static IReadOnlyList<StepInfo> Steps { get; } = new[]
        {
            new StepInfo("mark", "name", "send the marker line on channel 7041 (the driver dispatches the chat command; by hand the owner types it)", false),
            new StepInfo("wait", "seconds (0.1 to 120)", "do nothing for that long", false),
            new StepInfo("move", "at, left, up, yaw (each -1, 0 or 1), seconds (0.05 to 60)", "hold those movement controls for that long, as a held key would, then release them and wait for the reply", true),
            new StepInfo("stop", "none", "end a move at once and stop the autopilot", true),
            new StepInfo("fly", "on", "turn flying on or off", true),
            new StepInfo("drop", "name", "after a hand confirmation, send a Card 36 or fall ladder marker, wait for the worn probe to confirm the floor and the settled hover, and turn flight off", true),
            new StepInfo("run", "on", "turn always-run on or off", true),
            new StepInfo("jump", "none", "one jump, the way the jump key does it", true),
            new StepInfo("record", "on", "start or stop the viewer's per-update record of the own avatar (merged into the signature by stage C)", true),
            new StepInfo("notify", "text (at most 200 characters)", "one local line to the owner in nearby chat, prefixed wire:, never sent to the region", false),
            new StepInfo("hand", "text (at most 200 characters), timeout_seconds (1 to 600)", "the owner does the step by hand (a teleport, a chat line, a sit, an inventory action) at a prompt, and types /wire next when done; no operation of the viewer patch's contract does it", false),
            new StepInfo("world", "timeout_seconds (1 to 600)", "wait until the avatar is in the world (the viewer's start-up reached its last state), at once when it already is; the login of a run that starts before the viewer does", false),
            new StepInfo("sit", "forward, left, up (metres in the avatar's frame at the start, inside the test space)", "sit on the object nearest that place with the viewer's stock sit request (the nearest in the whole region, with no distance or owner check, so it must be preceded by a hand step that asks the owner whether the seat is in place); when the viewer finds none the owner sits by hand at a prompt", false),
            new StepInfo("stand", "none", "stand up with the viewer's stock stand request", false),
        };

        private static readonly Regex Printable = new Regex(@"^[\x20-\x7E]*\z", RegexOptions.CultureInvariant);
        /// <summary>
        /// The only viewer settings a scenario may set (an allow-list, never a deny-list: a setting the viewer has and this list lacks is refused). The driver passes them on the viewer's command line with <c>--set</c>; a setting that could start or
        /// change a login (the viewer's auto-login, the saved login info, the remembered password, the last run's version) is never among them, and none is: the tool never starts a login of any kind.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string[]> AllowedViewerSettings = new Dictionary<string, string[]>(StringComparer.Ordinal) { ["AlwaysRun"] = new[] { "0", "1" } };

        private static readonly Regex SettingName = new Regex(@"^[A-Za-z0-9_]{1,40}\z", RegexOptions.CultureInvariant);
        private static readonly Regex SettingValue = new Regex(@"^[A-Za-z0-9._-]{0,40}\z", RegexOptions.CultureInvariant);
        private static readonly Regex TypedMarker = new Regex(@"/7041 mark ([a-z0-9-]+)", RegexOptions.CultureInvariant);

        private static readonly string[] TopLevelKeys =
        {
            "name", "purpose", "grids", "duration_seconds", "cache", "second_avatar", "leaves_test_space", "space", "course", "viewer_settings", "prerequisites", "steps", "manual", "look_at",
        };

        private static readonly Lazy<IReadOnlyList<ScenarioFile>> Loaded = new Lazy<IReadOnlyList<ScenarioFile>>(LoadAll);

        public static IReadOnlyList<ScenarioFile> All => Loaded.Value;

        /// <summary>A scenario by name, from the catalogue only: a name that is not a label (a path, a file name) finds nothing.</summary>
        public static ScenarioFile Find(string name)
        {
            return SignatureWriter.IsLabel(name) ? All.FirstOrDefault(s => s.Name == name) : null;
        }

        private static IReadOnlyList<ScenarioFile> LoadAll()
        {
            Assembly assembly = typeof(ScenarioKit).Assembly;
            List<ScenarioFile> files = new List<ScenarioFile>();
            foreach (string resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith("scenarios/", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
            {
                using Stream stream = assembly.GetManifestResourceStream(resource);
                using StreamReader reader = new StreamReader(stream, new UTF8Encoding(false));
                List<string> problems = Validate(reader.ReadToEnd(), out ScenarioFile scenario);
                if (problems.Count > 0)
                    throw new InvalidDataException("The embedded scenario " + resource + " is not valid: " + string.Join(" ", problems));
                files.Add(scenario);
            }

            return files;
        }

        /// <summary>
        /// Checks a scenario file and, when it is valid, returns it. Every problem is a fixed sentence about a key or a step number: the file's text is never repeated.
        /// </summary>
        public static List<string> Validate(string json, out ScenarioFile scenario)
        {
            scenario = null;
            List<string> problems = new List<string>();
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json ?? string.Empty);
            }
            catch (JsonException)
            {
                problems.Add("The file is not JSON.");
                return problems;
            }

            using (doc)
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    problems.Add("The file is not a JSON object.");
                    return problems;
                }

                if (HasDuplicateKey(root))
                {
                    problems.Add("The file has a key twice (in an object of the file or of a step).");
                    return problems;
                }

                foreach (JsonProperty p in root.EnumerateObject())
                {
                    if (Array.IndexOf(TopLevelKeys, p.Name) < 0)
                        problems.Add("The file has a key that is not part of a scenario.");
                }

                foreach (string key in TopLevelKeys)
                {
                    if (!root.TryGetProperty(key, out _))
                        problems.Add("The key '" + key + "' is missing.");
                }

                if (problems.Count > 0)
                    return problems;

                string name = Text(root, "name", problems, 32);
                if (name != null && !SignatureWriter.IsLabel(name))
                    problems.Add("The name is a label: lower-case letters, digits, '.', '_' or '-'.");
                string purpose = Text(root, "purpose", problems, 700);
                if (purpose != null && purpose.Length < 60)
                    problems.Add("The purpose is too short to say what the scenario is for.");
                List<string> grids = Strings(root, "grids", problems, 8, 16);
                if (grids.Count == 0 || grids.Any(g => g != "halcyon" && g != "sl"))
                    problems.Add("The grids are 'halcyon' and 'sl'.");
                double duration = Number(root, "duration_seconds", problems, 1, 3600);
                string cache = Text(root, "cache", problems, 8);
                if (cache != "cold" && cache != "warm")
                    problems.Add("The cache is 'cold' or 'warm'.");
                bool secondAvatar = Bool(root, "second_avatar", problems);
                bool leaves = Bool(root, "leaves_test_space", problems);
                ScenarioSpace space = Space(root, leaves, problems);
                List<string> course = Strings(root, "course", problems, 8, 16);
                if (course.Any(c => !CoursePieces.Contains(c)))
                    problems.Add("The course names a piece that is not one of the course's.");
                Dictionary<string, string> settings = Settings(root, problems);
                List<string> prerequisites = Strings(root, "prerequisites", problems, 20, 400);
                if (prerequisites.Count == 0)
                    problems.Add("A scenario has prerequisites.");
                List<ScenarioStep> steps = ReadSteps(root, problems);
                List<string> manual = Strings(root, "manual", problems, 40, 600);
                List<string> lookAt = Strings(root, "look_at", problems, 10, 32);
                if (lookAt.Count == 0 || lookAt.Any(l => !Comparer.Sections.Any(s => s.Name == l)))
                    problems.Add("The look-at names sections of the report, and at least one.");

                if (SitWithoutHand(steps))
                    problems.Add("A sit step is immediately preceded by a hand step that asks the owner whether the seat is in place: the viewer's sit request takes the nearest object in the whole region, with no distance and no owner check.");
                if (space != null && steps.Any(s => s.Op == "sit" && (Math.Sqrt(s.Forward * s.Forward + s.LeftMetres * s.LeftMetres) > space.RadiusMetres || s.UpMetres > space.UpMetres || s.UpMetres < -space.DownMetres)))
                    problems.Add("A sit step names a place outside the extent the scenario declares.");
                double timed = steps.Where(s => s.Op == "wait" || s.Op == "move").Sum(s => s.Seconds);
                if (duration < timed)
                    problems.Add("The duration is shorter than the waits and moves of the steps.");
                if (steps.Any(s => s.Op == "drop") && (!leaves || DropWithoutHand(steps)))
                    problems.Add("A drop leaves the test space and must immediately follow a hand confirmation.");
                string[] made = steps.Select(ScenarioStep.Marker).Where(name => name != null).ToArray();
                string[] typed = manual.SelectMany(l => TypedMarker.Matches(l).Select(m => m.Groups[1].Value)).ToArray();
                if (manual.Count == 0)
                    problems.Add("A scenario has a manual procedure.");
                else if (!made.SequenceEqual(typed, StringComparer.Ordinal))
                    problems.Add("The manual procedure types the markers of the steps in a different way (each '/7041 mark NAME', in the order of the steps).");

                if (problems.Count == 0 && space != null)
                {
                    // The steps are held to the extent the file declares: at the avatar's speed, the moves must not take it further than that.
                    ScenarioReach reach = Reach(steps, course, settings);
                    if (reach.RadiusMetres > space.RadiusMetres + 1e-9)
                        problems.Add("The moves of the steps take the avatar further from the start than the declared radius_m (" + WalkSpeed.ToString("0.#", CultureInfo.InvariantCulture) + " m/s walking, " + RunSpeed.ToString("0.#", CultureInfo.InvariantCulture) + " running or flying; a wall in the course stops it at " + WallDistance.ToString("0", CultureInfo.InvariantCulture) + " m).");
                    if (reach.UpMetres > space.UpMetres + 1e-9)
                        problems.Add("Flying up in the steps takes the avatar higher than the declared up_m.");
                }

                if (problems.Count > 0)
                    return problems;

                scenario = new ScenarioFile
                {
                    Name = name,
                    Purpose = purpose,
                    Grids = grids,
                    DurationSeconds = duration,
                    Cache = cache,
                    SecondAvatar = secondAvatar,
                    LeavesTestSpace = leaves,
                    Space = space,
                    Course = course,
                    ViewerSettings = settings,
                    Prerequisites = prerequisites,
                    Steps = steps,
                    Manual = manual,
                    LookAt = lookAt,
                };
                return problems;
            }
        }

        /// <summary>True when an object of the document, at any depth, holds a key twice: a parser that kept one of them would let the validator and the driver read two different files.</summary>
        private static bool HasDuplicateKey(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonProperty p in e.EnumerateObject())
                {
                    if (!seen.Add(p.Name) || HasDuplicateKey(p.Value))
                        return true;
                }
            }
            else if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in e.EnumerateArray())
                {
                    if (HasDuplicateKey(item))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// How far the steps can take the avatar from its start, roughly: moves in the avatar's frame at the walking speed (or the running speed when always-run is set or a <c>run</c> step turns it on, or flying), the forward
        /// travel stopped at the wall when the course has one, the position tracked in the start frame while no move turns (a turn is not modelled, so after one the length of the path is the bound), and the height reached
        /// by moves up while flying. It is an estimate that never under-counts a plain walk: a scenario declares at least this much.
        /// </summary>
        public static ScenarioReach Reach(IReadOnlyList<ScenarioStep> steps, IReadOnlyList<string> course, IReadOnlyDictionary<string, string> settings)
        {
            bool running = settings != null && settings.TryGetValue("AlwaysRun", out string always) && always == "1";
            bool flying = false;
            bool turned = false;
            bool wall = course != null && course.Contains("wall");
            double x = 0;
            double y = 0;
            double z = 0;
            double path = 0;
            double radius = 0;
            double up = 0;
            foreach (ScenarioStep step in steps)
            {
                switch (step.Op)
                {
                    case "run":
                        running = step.On;
                        break;
                    case "fly":
                        flying = step.On;
                        break;
                    case "move":
                        double speed = running || flying ? RunSpeed : WalkSpeed;
                        double along = Math.Sqrt(step.At * step.At + step.Left * step.Left);
                        if (along > 0)
                        {
                            double metres = speed * step.Seconds;
                            path += metres;
                            x += step.At / along * metres;
                            y += step.Left / along * metres;
                            if (wall)
                                x = Math.Min(x, WallDistance);
                        }

                        if (step.Yaw != 0)
                            turned = true;
                        if (flying && step.Up != 0)
                        {
                            z += step.Up * RunSpeed * step.Seconds;
                            up = Math.Max(up, z);
                        }

                        radius = Math.Max(radius, Math.Sqrt(x * x + y * y));
                        break;
                }
            }

            return new ScenarioReach { RadiusMetres = turned ? Math.Max(radius, path) : radius, UpMetres = up };
        }

        private static string Text(JsonElement e, string key, List<string> problems, int max)
        {
            JsonElement v = e.GetProperty(key);
            if (v.ValueKind != JsonValueKind.String)
            {
                problems.Add("The key '" + key + "' is text.");
                return null;
            }

            string s = v.GetString();
            if (s.Length > max || !Printable.IsMatch(s))
            {
                problems.Add("The key '" + key + "' is printable ASCII of at most " + max.ToString(CultureInfo.InvariantCulture) + " characters.");
                return null;
            }

            return s;
        }

        private static double Number(JsonElement e, string key, List<string> problems, double min, double max)
        {
            JsonElement v = e.GetProperty(key);
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double d) || d < min || d > max)
            {
                problems.Add("The key '" + key + "' is a number from " + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture) + ".");
                return 0;
            }

            return d;
        }

        private static bool Bool(JsonElement e, string key, List<string> problems)
        {
            JsonElement v = e.GetProperty(key);
            if (v.ValueKind != JsonValueKind.True && v.ValueKind != JsonValueKind.False)
            {
                problems.Add("The key '" + key + "' is true or false.");
                return false;
            }

            return v.ValueKind == JsonValueKind.True;
        }

        private static List<string> Strings(JsonElement e, string key, List<string> problems, int maxItems, int maxLength)
        {
            List<string> list = new List<string>();
            JsonElement v = e.GetProperty(key);
            if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() > maxItems)
            {
                problems.Add("The key '" + key + "' is a list of at most " + maxItems.ToString(CultureInfo.InvariantCulture) + " texts.");
                return list;
            }

            foreach (JsonElement item in v.EnumerateArray())
            {
                string s = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                if (s == null || s.Length > maxLength || !Printable.IsMatch(s))
                {
                    problems.Add("The key '" + key + "' holds a text that is not printable ASCII of at most " + maxLength.ToString(CultureInfo.InvariantCulture) + " characters.");
                    return new List<string>();
                }

                list.Add(s);
            }

            return list;
        }

        private static Dictionary<string, string> Settings(JsonElement root, List<string> problems)
        {
            Dictionary<string, string> settings = new Dictionary<string, string>(StringComparer.Ordinal);
            JsonElement v = root.GetProperty("viewer_settings");
            if (v.ValueKind != JsonValueKind.Object)
            {
                problems.Add("The key 'viewer_settings' is an object.");
                return settings;
            }

            foreach (JsonProperty p in v.EnumerateObject())
            {
                string value = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
                if (!SettingName.IsMatch(p.Name) || value == null || !SettingValue.IsMatch(value))
                {
                    problems.Add("A viewer setting is a name of letters, digits and underscores and a short plain value.");
                    continue;
                }

                if (!AllowedViewerSettings.TryGetValue(p.Name, out string[] values) || Array.IndexOf(values, value) < 0)
                {
                    problems.Add("A viewer setting is one of the allow-list (AlwaysRun, 0 or 1): no setting that could start or change a login is ever passed to the viewer.");
                    continue;
                }

                settings[p.Name] = value;
            }

            return settings;
        }

        private static ScenarioSpace Space(JsonElement root, bool leaves, List<string> problems)
        {
            JsonElement v = root.GetProperty("space");
            if (v.ValueKind == JsonValueKind.Null)
            {
                if (!leaves)
                    problems.Add("A scenario that stays in the test space declares the extent it uses.");
                return null;
            }

            if (leaves)
                problems.Add("A scenario that leaves the test space declares no extent (space is null).");
            if (v.ValueKind != JsonValueKind.Object)
            {
                problems.Add("The key 'space' is an object with radius_m, up_m and down_m, or null.");
                return null;
            }

            foreach (JsonProperty p in v.EnumerateObject())
            {
                if (p.Name != "radius_m" && p.Name != "up_m" && p.Name != "down_m")
                    problems.Add("The key 'space' has a key that is not part of a test space.");
            }

            double radius = Extent(v, "radius_m", TestSpaceRadius, problems);
            double up = Extent(v, "up_m", TestSpaceUp, problems);
            double down = Extent(v, "down_m", TestSpaceDown, problems);
            return new ScenarioSpace { RadiusMetres = radius, UpMetres = up, DownMetres = down };
        }

        private static double Extent(JsonElement space, string key, double limit, List<string> problems)
        {
            if (!space.TryGetProperty(key, out JsonElement v) || v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double d) || d < 0)
            {
                problems.Add("The test space has the number '" + key + "', 0 or more.");
                return 0;
            }

            if (d > limit)
                problems.Add("The extent '" + key + "' is beyond the test space (" + limit.ToString(CultureInfo.InvariantCulture) + " metres).");
            return d;
        }

        private static readonly Dictionary<string, string[]> StepKeys = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["mark"] = new[] { "op", "name" },
            ["wait"] = new[] { "op", "seconds" },
            ["move"] = new[] { "op", "at", "left", "up", "yaw", "seconds" },
            ["stop"] = new[] { "op" },
            ["fly"] = new[] { "op", "on" },
            ["drop"] = new[] { "op", "name" },
            ["run"] = new[] { "op", "on" },
            ["jump"] = new[] { "op" },
            ["record"] = new[] { "op", "on" },
            ["notify"] = new[] { "op", "text" },
            ["hand"] = new[] { "op", "text", "timeout_seconds" },
            ["world"] = new[] { "op", "timeout_seconds" },
            ["sit"] = new[] { "op", "forward", "left", "up" },
            ["stand"] = new[] { "op" },
        };

        /// <summary>
        /// True when a <c>sit</c> step is not immediately preceded by a <c>hand</c> step. The viewer's stock sit request (<c>requestSit</c> with a position) sits on the nearest object in the whole region, starting its search at 10,000 m, with no
        /// distance cap and no owner check: if the course's seat is missing the avatar would sit on a stranger's object, so the owner confirms that the seat is in place first.
        /// </summary>
        public static bool SitWithoutHand(IReadOnlyList<ScenarioStep> steps)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                if (steps[i].Op == "sit" && (i == 0 || steps[i - 1].Op != "hand"))
                    return true;
            }

            return false;
        }

        public static bool DropWithoutHand(IReadOnlyList<ScenarioStep> steps)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                if (steps[i].Op == "drop" && (i == 0 || steps[i - 1].Op != "hand"))
                    return true;
            }

            return false;
        }

        private static readonly Regex DropMarker = new Regex(@"\Af36-(?:(?:short|long)(?:-prim)?|recover-(?:terrain|prim)|fall-(?:0p5|1|1p5|2|3|4|6|8|12|16|20|30|45)-(?:still-[1-3]|held-1))\z", RegexOptions.CultureInvariant);

        private static List<ScenarioStep> ReadSteps(JsonElement root, List<string> problems)
        {
            List<ScenarioStep> steps = new List<ScenarioStep>();
            JsonElement list = root.GetProperty("steps");
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0 || list.GetArrayLength() > 100)
            {
                problems.Add("The key 'steps' is a list of 1 to 100 steps.");
                return steps;
            }

            int number = 0;
            foreach (JsonElement s in list.EnumerateArray())
            {
                number++;
                string where = "Step " + number.ToString(CultureInfo.InvariantCulture) + ": ";
                string op = s.ValueKind == JsonValueKind.Object && s.TryGetProperty("op", out JsonElement o) && o.ValueKind == JsonValueKind.String ? o.GetString() : null;
                if (op == null || !StepKeys.TryGetValue(op, out string[] keys))
                {
                    problems.Add(where + "the step is not in the closed step vocabulary.");
                    continue;
                }

                foreach (JsonProperty p in s.EnumerateObject())
                {
                    if (Array.IndexOf(keys, p.Name) < 0)
                        problems.Add(where + "the step has a key that its kind does not take.");
                }

                int before = problems.Count;
                ScenarioStep step = ReadStep(op, s, where, problems);
                if (problems.Count == before)
                    steps.Add(step);
            }

            return steps;
        }

        private static ScenarioStep ReadStep(string op, JsonElement s, string where, List<string> problems)
        {
            switch (op)
            {
                case "mark":
                    string name = StepText(s, "name", where, problems, 32);
                    if (name != null && !SignatureWriter.IsMarkerName(name))
                        problems.Add(where + "a marker name is a-z, 0-9 and '-', up to 32 characters.");
                    return new ScenarioStep { Op = op, Name = name };
                case "drop":
                    string drop = StepText(s, "name", where, problems, 32);
                    if (drop != null && !DropMarker.IsMatch(drop))
                        problems.Add(where + "a drop uses a Card 36 or fall ladder marker.");
                    return new ScenarioStep { Op = op, Name = drop };
                case "wait":
                    return new ScenarioStep { Op = op, Seconds = StepNumber(s, "seconds", where, problems, 0.1, 120, required: true) };
                case "move":
                    int at = Axis(s, "at", where, problems);
                    int left = Axis(s, "left", where, problems);
                    int up = Axis(s, "up", where, problems);
                    int yaw = Axis(s, "yaw", where, problems);
                    if (at == 0 && left == 0 && up == 0 && yaw == 0)
                        problems.Add(where + "a move holds at least one control.");
                    return new ScenarioStep { Op = op, At = at, Left = left, Up = up, Yaw = yaw, Seconds = StepNumber(s, "seconds", where, problems, 0.05, 60, required: true) };
                case "fly":
                case "run":
                case "record":
                    if (!s.TryGetProperty("on", out JsonElement on) || (on.ValueKind != JsonValueKind.True && on.ValueKind != JsonValueKind.False))
                        problems.Add(where + "the step has 'on', true or false.");
                    return new ScenarioStep { Op = op, On = s.TryGetProperty("on", out on) && on.ValueKind == JsonValueKind.True };
                case "notify":
                    return new ScenarioStep { Op = op, Text = NotACommand(StepText(s, "text", where, problems, 200), where, problems) };
                case "hand":
                    return new ScenarioStep { Op = op, Text = NotACommand(StepText(s, "text", where, problems, 200), where, problems), TimeoutSeconds = StepNumber(s, "timeout_seconds", where, problems, 1, 600, required: true) };
                case "world":
                    return new ScenarioStep { Op = op, TimeoutSeconds = StepNumber(s, "timeout_seconds", where, problems, 1, 600, required: true) };
                case "sit":
                    return new ScenarioStep
                    {
                        Op = op,
                        Forward = StepNumber(s, "forward", where, problems, -TestSpaceRadius, TestSpaceRadius, required: true),
                        LeftMetres = StepNumber(s, "left", where, problems, -TestSpaceRadius, TestSpaceRadius, required: true),
                        UpMetres = StepNumber(s, "up", where, problems, -TestSpaceDown, TestSpaceUp, required: true),
                    };
                default:
                    return new ScenarioStep { Op = op };
            }
        }

        /// <summary>A text the driver shows or the owner reads never begins with a slash: typed into the chat bar, a line that does is a command (<c>/me</c>, <c>/gohome</c>), not chat.</summary>
        private static string NotACommand(string text, string where, List<string> problems)
        {
            if (text != null && text.TrimStart().StartsWith('/'))
            {
                problems.Add(where + "the text does not begin with '/': a line typed into chat that does is a command.");
                return null;
            }

            return text;
        }

        private static string StepText(JsonElement s, string key, string where, List<string> problems, int max)
        {
            if (!s.TryGetProperty(key, out JsonElement v) || v.ValueKind != JsonValueKind.String)
            {
                problems.Add(where + "the step has the text '" + key + "'.");
                return null;
            }

            string text = v.GetString();
            if (text.Length == 0 || text.Length > max || !Printable.IsMatch(text))
            {
                problems.Add(where + "the text '" + key + "' is printable ASCII of 1 to " + max.ToString(CultureInfo.InvariantCulture) + " characters.");
                return null;
            }

            return text;
        }

        private static double StepNumber(JsonElement s, string key, string where, List<string> problems, double min, double max, bool required)
        {
            if (!s.TryGetProperty(key, out JsonElement v))
            {
                if (required)
                    problems.Add(where + "the step has the number '" + key + "'.");
                return 0;
            }

            if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double d) || d < min || d > max)
            {
                problems.Add(where + "the number '" + key + "' is from " + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture) + ".");
                return 0;
            }

            return d;
        }

        private static int Axis(JsonElement s, string key, string where, List<string> problems)
        {
            if (!s.TryGetProperty(key, out JsonElement v))
                return 0;
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int i) || i < -1 || i > 1)
            {
                problems.Add(where + "a movement control is -1, 0 or 1.");
                return 0;
            }

            return i;
        }

        /// <summary>The scenario as text for the terminal: what it is for, what it needs, the steps and the manual procedure.</summary>
        public static string Describe(ScenarioFile s)
        {
            StringBuilder b = new StringBuilder();
            b.Append(s.Name).Append(": ").Append(s.Purpose).Append("\n\n");
            b.Append("Grids: ").Append(string.Join(", ", s.Grids)).Append(". About ").Append(s.DurationSeconds.ToString("0", CultureInfo.InvariantCulture)).Append(" seconds. Cache: ").Append(s.Cache)
                .Append(". Second avatar: ").Append(s.SecondAvatar ? "yes" : "no").Append(".\n");
            if (s.LeavesTestSpace)
                b.Append("This scenario leaves the test space on purpose: start it deliberately.\n");
            else
                b.Append("Stays inside the test space: within ").Append(s.Space.RadiusMetres.ToString("0.#", CultureInfo.InvariantCulture)).Append(" m of the start, up to ").Append(s.Space.UpMetres.ToString("0.#", CultureInfo.InvariantCulture))
                    .Append(" m above and ").Append(s.Space.DownMetres.ToString("0.#", CultureInfo.InvariantCulture)).Append(" m below it.\n");
            b.Append("Course pieces: ").Append(s.Course.Count == 0 ? "none" : string.Join(", ", s.Course)).Append(".\n");
            b.Append("Viewer settings: ").Append(s.ViewerSettings.Count == 0 ? "none" : string.Join(", ", s.ViewerSettings.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value))).Append(".\n\n");
            b.Append("Prerequisites:\n");
            foreach (string p in s.Prerequisites)
                b.Append("  - ").Append(p).Append('\n');
            b.Append("\nSteps (the driver of the later stage runs these; a step marked * needs the viewer patch):\n");
            int n = 0;
            foreach (ScenarioStep step in s.Steps)
            {
                n++;
                b.Append("  ").Append(n.ToString(CultureInfo.InvariantCulture)).Append(". ").Append(StepText(step)).Append('\n');
            }

            b.Append("\nManual procedure (no driver needed):\n");
            n = 0;
            foreach (string line in s.Manual)
            {
                n++;
                b.Append("  ").Append(n.ToString(CultureInfo.InvariantCulture)).Append(". ").Append(line).Append('\n');
            }

            b.Append("\nLook at, in the report: ").Append(string.Join(", ", s.LookAt)).Append(".\n");
            return b.ToString();
        }

        private static string StepText(ScenarioStep s)
        {
            bool patch = Steps.First(x => x.Op == s.Op).NeedsPatch;
            string args = s.Op switch
            {
                "mark" or "drop" => s.Name,
                "wait" => s.Seconds.ToString("0.##", CultureInfo.InvariantCulture) + " s",
                "move" => "at=" + s.At.ToString(CultureInfo.InvariantCulture) + " left=" + s.Left.ToString(CultureInfo.InvariantCulture) + " up=" + s.Up.ToString(CultureInfo.InvariantCulture) + " yaw=" + s.Yaw.ToString(CultureInfo.InvariantCulture)
                    + " for " + s.Seconds.ToString("0.##", CultureInfo.InvariantCulture) + " s",
                "fly" or "run" or "record" => s.On ? "on" : "off",
                "notify" => s.Text,
                "hand" => s.Text + " (waits up to " + s.TimeoutSeconds.ToString("0", CultureInfo.InvariantCulture) + " s)",
                "world" => "(waits up to " + s.TimeoutSeconds.ToString("0", CultureInfo.InvariantCulture) + " s)",
                "sit" => s.Forward.ToString("0.##", CultureInfo.InvariantCulture) + " m ahead, " + s.LeftMetres.ToString("0.##", CultureInfo.InvariantCulture) + " m left, " + s.UpMetres.ToString("0.##", CultureInfo.InvariantCulture) + " m up",
                _ => string.Empty,
            };
            return s.Op + (args.Length > 0 ? " " + args : string.Empty) + (patch ? " *" : string.Empty);
        }

        /// <summary>One line per scenario: name, seconds and the first sentence of the purpose.</summary>
        public static string List()
        {
            StringBuilder b = new StringBuilder();
            foreach (ScenarioFile s in All)
            {
                int stop = s.Purpose.IndexOf(". ", StringComparison.Ordinal);
                string first = stop > 0 ? s.Purpose.Substring(0, stop + 1) : s.Purpose;
                b.Append(s.Name.PadRight(16)).Append(s.DurationSeconds.ToString("0", CultureInfo.InvariantCulture).PadLeft(5)).Append(" s  ").Append(first).Append('\n');
            }

            return b.ToString();
        }
    }
}
