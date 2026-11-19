using System;
using System.IO;
using System.Reflection;
using System.Threading;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using log4net;

namespace Halcyon.ApplicationPlugins.SeedRegion
{
    /// <summary>What <see cref="RegionSeeder.Seed"/> did with a region.</summary>
    public enum SeedOutcome
    {
        /// <summary><c>[Startup] seed_oar</c> is not set: nothing was looked at.</summary>
        NotConfigured,

        /// <summary>The marker is there: the seed was used on this region before, and is never used again on it.</summary>
        AlreadySeeded,

        /// <summary>The region holds objects, or terrain that is not the one a new region is given: nothing was loaded.</summary>
        RegionHasContent,

        /// <summary>The archive is loaded, its objects and terrain are in the region's store, and the marker is written.</summary>
        Seeded,

        /// <summary>The archive could not be loaded, or its result could not be stored: the reason is in the log, there is no marker, and the region carries on with what it has.</summary>
        Failed,
    }

    /// <summary>
    /// <c>[Startup] seed_oar</c> (handoff brief 32): on start-up a region loads a region archive into itself once, if it is empty, and never over content. The two rules, and what "empty" and "once" mean:
    /// <list type="bullet">
    /// <item>"Once": the marker file <c>seed/&lt;region UUID&gt;.done</c> under <see cref="Util.dataDir"/>. It is written after the archive's objects and terrain are in the region's store, never before, and never for a
    /// region that was skipped or failed. With the marker there, the archive is not even opened.</item>
    /// <item>"Empty": the region has no objects, and its terrain is still the one a new region is given (a region that has been started before has stored that terrain, read back as single-precision numbers,
    /// so the comparison allows a millimetre). A region with either is content, and is left exactly as it is: the load of an archive replaces terrain, and nothing is ever deleted to make room for the seed.</item>
    /// </list>
    /// Land (parcels) is not part of an archive and is not touched. A failed load is logged once, names the file and the reason, and is not a failed region.
    /// </summary>
    public static class RegionSeeder
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The setting, in <c>[Startup]</c>.</summary>
        public const string SettingName = "seed_oar";

        /// <summary>The folder of the markers, under the data directory.</summary>
        public const string MarkerFolder = "seed";

        /// <summary>How far apart a stored height and a new region's may be and still count as the same: stored terrain is read back as single-precision numbers.</summary>
        private const double TerrainTolerance = 0.001;

        /// <summary>The archive <c>[Startup] seed_oar</c> names as a full path (a relative path is read from the configuration directory, <see cref="Util.configDir"/>), or null when it is not set.</summary>
        public static string ArchivePath(IConfigSource source)
        {
            IConfig startup = source?.Configs["Startup"];
            string value = startup?.GetString(SettingName, String.Empty);
            if (String.IsNullOrWhiteSpace(value))
                return null;

            value = value.Trim();
            return Path.IsPathRooted(value) ? value : Path.GetFullPath(Path.Combine(Util.configDir(), value));
        }

        /// <summary>A reason this process must not start, or null: one archive cannot seed two regions, so the key with more than one region is a configuration error.</summary>
        public static string Problem(IConfigSource source, int regionCount)
        {
            if (ArchivePath(source) != null && regionCount > 1)
                return "[Startup] " + SettingName + " is set, and this process runs " + regionCount + " regions: one archive cannot seed two regions. Unset " + SettingName + ", or give each region its own process.";
            return null;
        }

        /// <summary>Where the marker of a region is.</summary>
        public static string MarkerPath(string dataDir, UUID regionId)
        {
            return Path.Combine(dataDir, MarkerFolder, regionId.ToString() + ".done");
        }

        /// <summary>
        /// Loads <paramref name="archivePath"/> into <paramref name="scene"/> if the seed has not been used on the region and the region is empty (see the type's remarks), and says what it did. The archive is loaded with
        /// reassignment on, as <c>load oar --allow-reassign</c> does: an owner or creator the grid does not know becomes the estate owner, and no-copy objects are loaded (a load without reassignment
        /// leaves them out, and the world has one). Never throws for a bad archive: that is <see cref="SeedOutcome.Failed"/>.
        /// </summary>
        public static SeedOutcome Seed(Scene scene, string archivePath, string dataDir)
        {
            string marker = MarkerPath(dataDir, scene.RegionInfo.RegionID);
            if (File.Exists(marker))
            {
                m_log.InfoFormat("[SEED]: Region {0} has used its seed already ({1}): not loading it again.", scene.RegionInfo.RegionName, Path.GetFileName(marker));
                return SeedOutcome.AlreadySeeded;
            }

            int objects = scene.CountAllObjects();
            if (objects > 0)
            {
                m_log.InfoFormat("[SEED]: Region {0} holds {1} objects: the seed is for an empty region, and nothing is loaded.", scene.RegionInfo.RegionName, objects);
                return SeedOutcome.RegionHasContent;
            }

            if (!TerrainIsNewRegionsTerrain(scene.Heightmap))
            {
                m_log.InfoFormat("[SEED]: Region {0} has terrain that is not a new region's: the seed is for an empty region, and nothing is loaded.", scene.RegionInfo.RegionName);
                return SeedOutcome.RegionHasContent;
            }

            string name = Path.GetFileName(archivePath);
            try
            {
                IRegionArchiverModule archiver = scene.RequestModuleInterface<IRegionArchiverModule>();
                if (archiver == null)
                    throw new InvalidOperationException("the region has no archiver module");

                if (!File.Exists(archivePath))
                    throw new FileNotFoundException("the file is not there");

                m_log.InfoFormat("[SEED]: Loading {0} into the empty region {1}.", name, scene.RegionInfo.RegionName);
                ArchiveLoadResult result = archiver.LoadArchive(archivePath, true, false, null, CancellationToken.None, null, null, ArchiveLimits.Default);

                // The marker says the seed is used: the world must be in the store first, or a restart before the next backup would lose it and never seed again.
                scene.SaveTerrain();
                if (!scene.BackupNow())
                    throw new IOException("the objects could not be stored");

                WriteMarker(marker, name);
                m_log.InfoFormat("[SEED]: Region {0} is seeded: {1} of {2} objects loaded from {3}.", scene.RegionInfo.RegionName, result.ObjectsLoaded, result.ObjectsInArchive, name);
                return SeedOutcome.Seeded;
            }
            catch (Exception e)
            {
                // One error, naming the file and the reason; the region carries on with what it has, and the next start tries again (no marker).
                m_log.ErrorFormat("[SEED]: Could not seed region {0} from {1}: {2}: {3}", scene.RegionInfo.RegionName, name, e.GetType().Name, e.Message);
                return SeedOutcome.Failed;
            }
        }

        private static void WriteMarker(string marker, string archiveName)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(marker));
            File.WriteAllText(marker, "seeded " + DateTime.UtcNow.ToString("o") + " from " + archiveName + "\n");
        }

        /// <summary>True when the heights are the ones a new region is generated with.</summary>
        internal static bool TerrainIsNewRegionsTerrain(ITerrainChannel terrain)
        {
            if (terrain == null)
                return true;

            double[,] fresh = new TerrainChannel().GetDoubles();
            if (terrain.Width != fresh.GetLength(0) || terrain.Height != fresh.GetLength(1))
                return false;

            for (int x = 0; x < terrain.Width; x++)
                for (int y = 0; y < terrain.Height; y++)
                    if (Math.Abs(terrain[x, y] - fresh[x, y]) > TerrainTolerance)
                        return false;
            return true;
        }
    }
}
