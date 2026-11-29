using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Halcyon.Configuration;
using Halcyon.Data.Null;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using log4net;

namespace Halcyon.ApplicationPlugins.SeedRegion
{
    /// <summary>What <see cref="RegionLandSeeder.Seed"/> did with a region.</summary>
    public enum LandSeedOutcome
    {
        /// <summary><c>[Startup] seed_land</c> is not set: nothing was looked at.</summary>
        NotConfigured,

        /// <summary>The marker is there: the land seed was used on this region before, and is never used again on it.</summary>
        AlreadySeeded,

        /// <summary>The region's land is not the one a new region has: nothing was changed.</summary>
        RegionHasContent,

        /// <summary>The parcels, their environments, the overrides and the switch are applied and the marker is written.</summary>
        Seeded,

        /// <summary>The file was not acceptable or something could not be applied: the reason is in the log, the land is as it was, there is no marker, and the region carries on.</summary>
        Failed,
    }

    /// <summary>
    /// <c>[Startup] seed_land</c> (handoff brief 107, stage 2b): a region's parcels, the environment of each, the layer scripts put on the region's or a parcel's environment, and the switch "parcels may override", read from one
    /// JSON file and applied once, to a region whose land is still the one a new region has. It runs after <c>seed_oar</c> (an archive carries no parcels) and has the same two conditions and the same kind of marker:
    /// <list type="bullet">
    /// <item>"Once": <c>seed/&lt;region UUID&gt;.land.done</c> under <see cref="Util.dataDir"/>, written last, only after everything is applied, never for a region that was skipped or failed. (Its own file: the archive seed's marker is already there by then.)</item>
    /// <item>"Empty": the region's land is one parcel that covers every cell. Anything else is content and is left exactly as it is.</item>
    /// </list>
    /// <para><b>The file</b> (<c>version</c> 1): <c>allowParcelEnvironment</c> (optional, the switch), <c>regionScriptOverrides</c> (optional, a list of <c>{ "rule": "WATER_FOG", "args": [[r, g, b], density, modifier] }</c>: the name of a
    /// constant of <see cref="EnvironmentRule"/> and the arguments <c>llSetEnvironment</c> takes in order, a vector as three numbers, a rotation as four, a number, a string), and <c>parcels</c>: each with <c>id</c> (a UUID), <c>name</c>,
    /// <c>description</c>, <c>ownerId</c>, <c>groupOwned</c> (the parcel is deeded to the group <c>ownerId</c>), <c>cells</c> (rectangles <c>[x0, y0, x1, y1]</c> of the 64 by 64 cells of 4 m, the ends included, row 0 at the south),
    /// <c>environment</c> (optional: the LLSD XML an archive's environment entry holds, <c>{ environment: { day_cycle } }</c>) and <c>scriptOverrides</c> (optional, as the region's; only with an environment, because a parcel
    /// with none of its own has no day to layer on).</para>
    /// <para><b>Bounds</b>: the file at most <see cref="MaxFileBytes"/>, JSON nested at most <see cref="MaxDepth"/>, at most <see cref="MaxParcels"/> parcels (the number of cells), <see cref="MaxRectangles"/> rectangles in one parcel, a
    /// name of <see cref="MaxNameChars"/> and a description of <see cref="MaxDescriptionChars"/> characters, an environment of at most <see cref="SettingsAsset.MaxRequestBytes"/>, and an override list of at most
    /// <see cref="ScriptEnvironmentRules.MaxItems"/> items. The whole file is read, checked (every cell in exactly one parcel, every environment and override accepted by a scratch environment store) before the region is
    /// touched; a failure after that puts the land of a new region back.</para>
    /// </summary>
    public static class RegionLandSeeder
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The setting, in <c>[Startup]</c>.</summary>
        public const string SettingName = "seed_land";

        public const long MaxFileBytes = 16L * 1024 * 1024;
        public const int MaxDepth = 16;
        public const int MaxParcels = 64 * 64;
        public const int MaxRectangles = 64 * 64;
        public const int MaxNameChars = 127;
        public const int MaxDescriptionChars = 254;
        private const int GridCells = 64;

        /// <summary>The file <c>[Startup] seed_land</c> names as a full path (a relative path is read from the configuration directory), or null when it is not set.</summary>
        public static string FilePath(IConfigSource source)
        {
            string value = source?.Configs["Startup"]?.GetString(SettingName, string.Empty);
            if (string.IsNullOrWhiteSpace(value))
                return null;
            value = value.Trim();
            return Path.IsPathRooted(value) ? value : Path.GetFullPath(Path.Combine(Util.configDir(), value));
        }

        /// <summary>A reason this process must not start, or null: one file cannot seed two regions.</summary>
        public static string Problem(IConfigSource source, int regionCount)
        {
            if (FilePath(source) != null && regionCount > 1)
                return "[Startup] " + SettingName + " is set, and this process runs " + regionCount + " regions: one file cannot seed two regions' land. Unset " + SettingName + ", or give each region its own process.";
            return null;
        }

        /// <summary>Where the marker of a region is.</summary>
        public static string MarkerPath(string dataDir, UUID regionId)
        {
            return Path.Combine(dataDir, RegionSeeder.MarkerFolder, regionId.ToString() + ".land.done");
        }

        // ---- the parsed file ---------------------------------------------------------------------------------------

        private sealed class ParcelSpec
        {
            public UUID Id;
            public string Name, Description;
            public UUID Owner;
            public bool GroupOwned;
            public bool[,] Cells = new bool[GridCells, GridCells];
            public string Environment;
            public List<object> Overrides;
        }

        private sealed class LandFile
        {
            public bool? AllowParcelEnvironment;
            public List<object> RegionOverrides;
            public List<ParcelSpec> Parcels = new List<ParcelSpec>();
        }

        private sealed class Refused : Exception
        {
            public Refused(string message) : base(message) { }
        }

        private static LandFile Read(string path)
        {
            FileInfo info = new FileInfo(path);
            if (!info.Exists)
                throw new Refused("the file is not there");
            if (info.Length > MaxFileBytes)
                throw new Refused("the file is larger than " + MaxFileBytes + " bytes");

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = MaxDepth, CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false });
            }
            catch (JsonException)
            {
                throw new Refused("the file is not JSON, or is nested deeper than " + MaxDepth);
            }

            using (document)
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out JsonElement version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int v) || v != 1)
                    throw new Refused("the file's version is not 1");

                LandFile file = new LandFile();
                if (root.TryGetProperty("allowParcelEnvironment", out JsonElement allow))
                {
                    if (allow.ValueKind != JsonValueKind.True && allow.ValueKind != JsonValueKind.False)
                        throw new Refused("allowParcelEnvironment is not true or false");
                    file.AllowParcelEnvironment = allow.GetBoolean();
                }
                if (root.TryGetProperty("regionScriptOverrides", out JsonElement regionRules))
                    file.RegionOverrides = Rules(regionRules);

                if (!root.TryGetProperty("parcels", out JsonElement parcels) || parcels.ValueKind != JsonValueKind.Array || parcels.GetArrayLength() == 0)
                    throw new Refused("the file has no parcels");
                if (parcels.GetArrayLength() > MaxParcels)
                    throw new Refused("more than " + MaxParcels + " parcels");

                HashSet<UUID> ids = new HashSet<UUID>();
                int[,] covered = new int[GridCells, GridCells];
                foreach (JsonElement element in parcels.EnumerateArray())
                {
                    ParcelSpec parcel = Parcel(element);
                    if (!ids.Add(parcel.Id))
                        throw new Refused("two parcels have one id");
                    for (int x = 0; x < GridCells; x++)
                        for (int y = 0; y < GridCells; y++)
                            if (parcel.Cells[x, y])
                                covered[x, y]++;
                    file.Parcels.Add(parcel);
                }
                foreach (int count in covered)
                    if (count != 1)
                        throw new Refused("the parcels do not cover every cell exactly once");
                return file;
            }
        }

        private static string Text(JsonElement parcel, string name, int max, bool required)
        {
            if (!parcel.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            {
                if (required)
                    throw new Refused("a parcel has no " + name);
                return string.Empty;
            }
            if (value.ValueKind != JsonValueKind.String)
                throw new Refused(name + " is not a string");
            string text = value.GetString();
            if (text.Length > max)
                throw new Refused(name + " is longer than " + max + " characters");
            return text;
        }

        private static ParcelSpec Parcel(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
                throw new Refused("a parcel is not an object");
            ParcelSpec parcel = new ParcelSpec();
            if (!UUID.TryParse(Text(element, "id", 36, true), out parcel.Id) || parcel.Id == UUID.Zero)
                throw new Refused("a parcel's id is not a UUID");
            parcel.Name = Text(element, "name", MaxNameChars, true);
            parcel.Description = Text(element, "description", MaxDescriptionChars, false);
            if (!UUID.TryParse(Text(element, "ownerId", 36, true), out parcel.Owner))
                throw new Refused("a parcel's ownerId is not a UUID");
            if (element.TryGetProperty("groupOwned", out JsonElement group))
            {
                if (group.ValueKind != JsonValueKind.True && group.ValueKind != JsonValueKind.False)
                    throw new Refused("groupOwned is not true or false");
                parcel.GroupOwned = group.GetBoolean();
            }

            if (!element.TryGetProperty("cells", out JsonElement cells) || cells.ValueKind != JsonValueKind.Array || cells.GetArrayLength() == 0 || cells.GetArrayLength() > MaxRectangles)
                throw new Refused("a parcel's cells are not a list of one to " + MaxRectangles + " rectangles");
            foreach (JsonElement rectangle in cells.EnumerateArray())
            {
                if (rectangle.ValueKind != JsonValueKind.Array || rectangle.GetArrayLength() != 4)
                    throw new Refused("a rectangle is not [x0, y0, x1, y1]");
                int[] c = new int[4];
                int i = 0;
                foreach (JsonElement number in rectangle.EnumerateArray())
                {
                    if (number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out c[i]))
                        throw new Refused("a rectangle's end is not a whole number");
                    i++;
                }
                if (c.Any(n => n < 0 || n >= GridCells) || c[0] > c[2] || c[1] > c[3])
                    throw new Refused("a rectangle is outside the 64 by 64 cells or backwards");
                for (int x = c[0]; x <= c[2]; x++)
                    for (int y = c[1]; y <= c[3]; y++)
                        parcel.Cells[x, y] = true;
            }

            if (element.TryGetProperty("environment", out JsonElement environment) && environment.ValueKind != JsonValueKind.Null)
            {
                if (environment.ValueKind != JsonValueKind.String || environment.GetString().Length > SettingsAsset.MaxRequestBytes)
                    throw new Refused("an environment is not text of at most " + SettingsAsset.MaxRequestBytes + " characters");
                parcel.Environment = environment.GetString();
            }
            if (element.TryGetProperty("scriptOverrides", out JsonElement overrides) && overrides.ValueKind != JsonValueKind.Null)
            {
                if (parcel.Environment == null)
                    throw new Refused("a parcel with no environment of its own has no day to put a script override on");
                parcel.Overrides = Rules(overrides);
            }
            return parcel;
        }

        // A list of { rule, args }: the flat list llSetEnvironment takes.
        private static List<object> Rules(JsonElement list)
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
                throw new Refused("an override list is not a list of rules");
            List<object> rules = new List<object>();
            foreach (JsonElement rule in list.EnumerateArray())
            {
                if (rule.ValueKind != JsonValueKind.Object || !rule.TryGetProperty("rule", out JsonElement name) || name.ValueKind != JsonValueKind.String
                    || !rule.TryGetProperty("args", out JsonElement args) || args.ValueKind != JsonValueKind.Array)
                    throw new Refused("a rule is not { rule, args }");
                FieldInfo field = typeof(EnvironmentRule).GetField(name.GetString(), BindingFlags.Public | BindingFlags.Static);
                if (field == null || field.FieldType != typeof(int) || !field.IsLiteral)
                    throw new Refused("a rule is not one llSetEnvironment takes");
                rules.Add((int)field.GetRawConstantValue());
                foreach (JsonElement arg in args.EnumerateArray())
                    rules.Add(Argument(arg));
                if (rules.Count > ScriptEnvironmentRules.MaxItems)
                    throw new Refused("an override list is longer than " + ScriptEnvironmentRules.MaxItems);
            }
            return rules;
        }

        private static object Argument(JsonElement arg)
        {
            switch (arg.ValueKind)
            {
                case JsonValueKind.Number:
                    return arg.GetDouble();
                case JsonValueKind.String:
                    return arg.GetString();
                case JsonValueKind.Array:
                    double[] n = arg.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Number ? e.GetDouble() : throw new Refused("a vector holds a value that is not a number")).ToArray();
                    if (n.Length == 3)
                        return new Vector3((float)n[0], (float)n[1], (float)n[2]);
                    if (n.Length == 4)
                        return new Quaternion((float)n[0], (float)n[1], (float)n[2], (float)n[3]);
                    throw new Refused("a vector has three numbers and a rotation four");
                default:
                    throw new Refused("an argument is not a number, a string, a vector or a rotation");
            }
        }

        // A scratch environment store takes every environment and override of the file once, so that what the live region is asked to apply has been accepted before the region is touched.
        private static void DryRun(LandFile file)
        {
            EnvironmentState scratch = new EnvironmentState(UUID.Random(), new NullDataStore(), id => null);
            if (!scratch.Load())
                throw new Refused("the scratch environment store could not start");
            if (file.RegionOverrides != null)
                CheckOverrides(scratch, UUID.Zero, -1, file.RegionOverrides);
            int local = 1;
            foreach (ParcelSpec parcel in file.Parcels)
            {
                local++;
                if (parcel.Environment == null)
                    continue;
                EnvironmentUpdate applied = scratch.ApplyTrusted(parcel.Id, local, -1, parcel.Environment);
                if (!applied.Ok)
                    throw new Refused("an environment is not acceptable: " + applied.Message);
                if (parcel.Overrides != null)
                    CheckOverrides(scratch, parcel.Id, local, parcel.Overrides);
            }
        }

        private static void CheckOverrides(EnvironmentState scratch, UUID parcelId, int local, List<object> rules)
        {
            ScriptEnvironmentChange change = ScriptEnvironmentRules.Parse(rules, null);
            if (change.Status != EnvironmentStatus.Ok)
                throw new Refused("an override is not acceptable (a rule or a value out of range)");
            if (!scratch.ApplyScriptOverrides(parcelId, local, -1, change).Ok)
                throw new Refused("an override could not be applied");
        }

        // ---- seeding -------------------------------------------------------------------------------------------------

        /// <summary>
        /// Applies <paramref name="filePath"/> to <paramref name="scene"/> if the land seed has not been used on the region and its land is the one a new region has, and says what it did. Never throws for a bad file or a failed
        /// apply: that is <see cref="LandSeedOutcome.Failed"/>, with the land of a new region put back if it had been replaced.
        /// </summary>
        public static LandSeedOutcome Seed(Scene scene, string filePath, string dataDir)
        {
            string marker = MarkerPath(dataDir, scene.RegionInfo.RegionID);
            string name = Path.GetFileName(filePath);
            if (File.Exists(marker))
            {
                m_log.InfoFormat("[SEED]: Region {0} has used its land seed already: not applying it again.", scene.RegionInfo.RegionName);
                return LandSeedOutcome.AlreadySeeded;
            }

            LandManagementModule land = (scene.LandChannel as LandChannel)?.Module;
            bool replaced = false;
            try
            {
                if (land == null)
                    throw new Refused("the region has no land module");
                if (!LandIsNewRegions(land))
                {
                    m_log.InfoFormat("[SEED]: Region {0} has land that is not a new region's: the land seed is for an empty region, and nothing is applied.", scene.RegionInfo.RegionName);
                    return LandSeedOutcome.RegionHasContent;
                }

                LandFile file = Read(filePath);
                DryRun(file);
                IExtEnvironment environment = scene.RequestModuleInterface<IExtEnvironment>();
                if (environment == null && (file.AllowParcelEnvironment.HasValue || file.RegionOverrides != null || file.Parcels.Any(p => p.Environment != null)))
                    throw new Refused("the region has no environment module and the file needs one");

                m_log.InfoFormat("[SEED]: Applying {0} to region {1}: {2} parcels.", name, scene.RegionInfo.RegionName, file.Parcels.Count);
                replaced = true;
                Apply(scene, land, environment, file);
                scene.LandChannel.UpdateLandPrimCounts();

                WriteMarker(marker, name);
                m_log.InfoFormat("[SEED]: Region {0} has its land seeded from {1}.", scene.RegionInfo.RegionName, name);
                return LandSeedOutcome.Seeded;
            }
            catch (Exception e)
            {
                // One error, naming the file and the reason; the region carries on with the land it has (a new region's, if the seed had replaced it), and the next start tries again (no marker).
                m_log.ErrorFormat("[SEED]: Could not seed the land of region {0} from {1}: {2}", scene.RegionInfo.RegionName, name, e is Refused ? e.Message : e.GetType().Name + ": " + e.Message);
                if (replaced)
                {
                    try { land.ResetSimLandObjects(); }
                    catch (Exception again) { m_log.ErrorFormat("[SEED]: The land of region {0} could not be put back: {1}", scene.RegionInfo.RegionName, again.GetType().Name); }
                }
                return LandSeedOutcome.Failed;
            }
        }

        private static bool LandIsNewRegions(LandManagementModule land)
        {
            List<ILandObject> parcels = land.AllParcels();
            if (parcels.Count != 1)
                return false;
            bool[,] bitmap = parcels[0].getLandBitmap();
            foreach (bool cell in bitmap)
                if (!cell)
                    return false;
            return true;
        }

        private static void Apply(Scene scene, LandManagementModule land, IExtEnvironment environment, LandFile file)
        {
            // The new parcels are added over the whole-region parcel, which then owns no cell and goes (removeLandObject refuses a parcel that still owns one).
            land.ResetSimLandObjects();
            int wholeRegion = land.AllParcels().Single().landData.LocalID;
            int claimed = Util.UnixTimeSinceEpoch();

            List<(ParcelSpec Spec, ILandObject Land)> added = new List<(ParcelSpec, ILandObject)>();
            foreach (ParcelSpec spec in file.Parcels)
            {
                ILandObject parcel = new LandObject(spec.Owner, spec.GroupOwned, scene);
                parcel.landData.GlobalID = spec.Id;
                parcel.landData.Name = spec.Name;
                parcel.landData.Description = spec.Description;
                parcel.landData.OwnerID = spec.Owner;
                parcel.landData.GroupID = spec.GroupOwned ? spec.Owner : UUID.Zero;
                parcel.landData.IsGroupOwned = spec.GroupOwned;
                parcel.landData.ClaimDate = claimed;
                parcel.setLandBitmap(spec.Cells);
                added.Add((spec, land.AddLandObject(parcel)));
            }
            land.removeLandObject(wholeRegion);
            if (land.AllParcels().Count != file.Parcels.Count)
                throw new Refused("the whole-region parcel could not be removed");

            foreach ((ParcelSpec spec, ILandObject parcel) in added)
            {
                if (spec.Environment != null && !environment.ImportParcelEnvironment(spec.Id, parcel.landData.LocalID, spec.Environment))
                    throw new Refused("a parcel's environment was not applied");
                if (spec.Overrides != null && !environment.ImportScriptOverrides(spec.Id, parcel.landData.LocalID, spec.Overrides))
                    throw new Refused("a parcel's script override was not applied");
            }
            if (file.RegionOverrides != null && !environment.ImportScriptOverrides(UUID.Zero, -1, file.RegionOverrides))
                throw new Refused("the region's script override was not applied");
            if (file.AllowParcelEnvironment.HasValue && !environment.SetAllowParcelEnvironment(file.AllowParcelEnvironment.Value))
                throw new Refused("the switch was not set");
        }

        private static void WriteMarker(string marker, string fileName)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(marker));
            File.WriteAllText(marker, "seeded " + DateTime.UtcNow.ToString("o") + " from " + fileName + "\n");
        }
    }
}
