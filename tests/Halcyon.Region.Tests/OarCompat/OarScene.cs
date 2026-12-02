using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Serialization;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.CoreModules.World.Serializer;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;

namespace Halcyon.Region.Tests.OarCompat
{
    /// <summary>An in-process scene with what an archive load and save need (terrain, the object serializer, the archiver, a quiet estate module): the pattern of the archiver tests, no grid and no database.</summary>
    internal sealed class OarScene : IDisposable
    {
        // Region settings are applied by a load and the region then tells its viewers (the estate module does); the scene of these checks has none.
        private sealed class QuietEstateModule : IEstateModule
        {
            public string Name { get { return "Quiet estate module"; } }
            public bool IsSharedModule { get { return false; } }
            public void Initialize(Scene scene, IConfigSource source) { }
            public void PostInitialize() { }
            public void Close() { }
            public uint GetRegionFlags() { return 0; }
            public bool IsManager(UUID avatarID) { return false; }
            public void sendRegionHandshakeToAll() { }
            public void sendRegionInfoPacketToAll() { }
            public EstateResult EstateBanUser(UUID user, bool isBanned) { return EstateResult.Success; }
            public EstateResult EstateAllowUser(UUID user, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateAllowGroup(UUID group, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateQueryBannedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedGroup(UUID group) { return EstateResult.Success; }
        }

        /// <summary>What a load under bigger limits than the console's may read: 16 GiB in all, 2 GiB an entry.</summary>
        public static readonly ArchiveLimits Big = new ArchiveLimits(16L * 1024 * 1024 * 1024, 2L * 1024 * 1024 * 1024);

        /// <summary>
        /// Loads an archive the way the console's <c>load oar</c> does (the default limits); if that load fails (it is refused before anything of the region is touched when an archive is over the limits)
        /// it is tried again under <see cref="Big"/>, and <paramref name="limitNote"/> says which one it took.
        /// </summary>
        public ArchiveLoadResult Load(string path, Action<int, int> progress, out string limitNote)
        {
            try
            {
                limitNote = "default limits (2 GiB in all, 256 MiB an entry)";
                return Archiver.LoadArchive(path, false, false, null, CancellationToken.None, () => true, progress, ArchiveLimits.Default);
            }
            catch (ArchiveLoadFailedException)
            {
                limitNote = "the default limits (2 GiB in all, 256 MiB an entry) refused or failed the load; loaded under 16 GiB / 2 GiB";
                return Archiver.LoadArchive(path, false, false, null, CancellationToken.None, () => true, progress, Big);
            }
        }

        /// <summary>The SHA-256 of what the scene's asset store holds for each id (null when it holds nothing).</summary>
        public static Dictionary<UUID, string> StoreHashes(Scene scene, IEnumerable<UUID> ids)
        {
            Dictionary<UUID, string> hashes = new Dictionary<UUID, string>();
            foreach (UUID id in ids)
            {
                AssetBase asset = scene.CommsManager.AssetCache.GetAsset(id, AssetRequestInfo.InternalRequest());
                hashes[id] = asset?.Data == null ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(asset.Data));
            }
            return hashes;
        }

        public Scene Scene { get; }
        public ArchiverModule Archiver { get; }
        private readonly TerrainModule m_terrain;

        public OarScene(uint x, uint y)
        {
            IConfigSource config = new ConfigSource();
            config.AddConfig("Startup");
            // The simulator registers its object serialization engine at start-up (the Thoosa module); the archive code reads objects held in prim inventories through it.
            ProviderRegistry.Instance.RegisterInterface<Halcyon.Region.Framework.Scenes.Serialization.ISerializationEngine>(new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine());
            Scene = SceneHelper.CreateFullScene(9000, x, y);
            m_terrain = new TerrainModule();
            m_terrain.Initialize(config);
            m_terrain.AddRegion(Scene);
            new SerializerModule().Initialize(Scene, config);
            Scene.RegisterModuleInterface<IEstateModule>(new QuietEstateModule());
            Archiver = new ArchiverModule();
            Archiver.Initialize(Scene, config);
        }

        public List<SceneObjectGroup> Groups()
        {
            return Scene.Entities.GetEntities().OfType<SceneObjectGroup>().ToList();
        }

        public void Dispose()
        {
            Archiver.Close();
            SceneHelper.TearDownScene(Scene);
        }
    }

    /// <summary>One asset entry of an archive: its id, its entry-name suffix, its type and its size. The bytes are not kept.</summary>
    internal sealed record OarAssetEntry(UUID Id, string Suffix, sbyte Type, int Length);

    internal static class OarArchiveEntries
    {
        /// <summary>The SHA-256 of every asset entry of an archive, by id, with its entry-name suffix and its size. Only the hashes are kept.</summary>
        public static Dictionary<UUID, (string Suffix, string Hash, int Length)> Hashes(string path)
        {
            Dictionary<UUID, (string, string, int)> hashes = new Dictionary<UUID, (string, string, int)>();
            OarArchiveEntries.Assets(path, e => true, (e, bytes) => hashes[e.Id] = (e.Suffix, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), bytes.Length));
            return hashes;
        }

        /// <summary>The object files of an archive as text.</summary>
        public static List<string> Objects(string path)
        {
            List<string> objects = new List<string>();
            using Stream gz = new GZipStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), CompressionMode.Decompress);
            TarArchiveReader tar = new TarArchiveReader(gz) { MaxEntryBytes = 512L * 1024 * 1024, MaxTotalBytes = 4L * 1024 * 1024 * 1024 };
            string name;
            TarArchiveReader.TarEntryType type;
            byte[] data;
            while ((data = tar.ReadEntry(out name, out type)) != null)
                if (type != TarArchiveReader.TarEntryType.TYPE_DIRECTORY && name.StartsWith(ArchiveConstants.OBJECTS_PATH, StringComparison.Ordinal))
                    objects.Add(System.Text.Encoding.UTF8.GetString(data));
            return objects;
        }

        /// <summary>The asset entries of an archive (the bytes dropped as they are read), and with <paramref name="keep"/> the bytes of those it selects.</summary>
        public static List<OarAssetEntry> Assets(string path, Func<OarAssetEntry, bool> keep, Action<OarAssetEntry, byte[]> kept)
        {
            List<OarAssetEntry> entries = new List<OarAssetEntry>();
            using Stream gz = new GZipStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), CompressionMode.Decompress);
            TarArchiveReader tar = new TarArchiveReader(gz) { MaxEntryBytes = 512L * 1024 * 1024, MaxTotalBytes = 4L * 1024 * 1024 * 1024 };
            string name;
            TarArchiveReader.TarEntryType type;
            byte[] data;
            while ((data = tar.ReadEntry(out name, out type)) != null)
            {
                if (type == TarArchiveReader.TarEntryType.TYPE_DIRECTORY || !name.StartsWith(ArchiveConstants.ASSETS_PATH, StringComparison.Ordinal))
                    continue;
                string rest = name.Substring(ArchiveConstants.ASSETS_PATH.Length);
                int i = rest.LastIndexOf(ArchiveConstants.ASSET_EXTENSION_SEPARATOR, StringComparison.Ordinal);
                if (i < 0)
                    continue;
                string suffix = rest.Substring(i);
                if (!ArchiveConstants.EXTENSION_TO_ASSET_TYPE.TryGetValue(suffix, out sbyte assetType))
                    assetType = sbyte.MinValue;
                OarAssetEntry entry = new OarAssetEntry(new UUID(rest.Substring(0, i)), suffix, assetType, data.Length);
                entries.Add(entry);
                if (keep != null && keep(entry))
                    kept(entry, data);
            }
            return entries;
        }
    }
}
