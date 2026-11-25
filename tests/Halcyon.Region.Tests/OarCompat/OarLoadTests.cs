using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.ServiceHost.Tests.Contract;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.OarCompat
{
    /// <summary>
    /// Brief 86 items 2 and 5: an OpenSim archive and a Halcyon 0.9 archive loaded into an in-process scene through <see cref="ArchiveReadRequest"/> (by way of <see cref="ArchiverModule.LoadArchive"/>),
    /// the way the archiver tests do it. Report only. Explicit: the archives are outside the repository (<see cref="OarTestData.Variable"/>).
    /// </summary>
    [TestFixture]
    [Explicit("Reads real archives from the folder named by HALCYON_TEST_DATA")]
    [Category("OarCompat")]
    public class OarLoadTests
    {
        // Ids the viewer itself ships: a prim that names one needs no asset in the archive.
        private static readonly HashSet<UUID> ViewerDefaults = new HashSet<UUID>
        {
            new UUID("5748decc-f629-461c-9a36-a35a221fe21f"), // blank
            new UUID("89556747-24cb-43ed-920b-47caed15465f"), // plywood
            new UUID("8dcd4a48-2d37-4909-9f78-f7a9eb4ef903"), // transparent
            new UUID("8b5fec65-8d8d-9dc5-cda8-8fdf2716e361"), // media
            new UUID("b8d3965a-ad78-bf43-699b-bff8eca6c975"), // terrain dirt
            new UUID("abb783e6-3e93-26c0-248a-247666855da3"), // terrain grass
            new UUID("179cdabd-398a-9b6b-1391-4dc333ba321f"), // terrain mountain
            new UUID("beb169c7-11ea-fff2-efe5-0f24dc881df2"), // terrain rock
        };

        internal static string Normalize(string message)
        {
            string first = (message ?? "").Split('\n')[0];
            first = Regex.Replace(first, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", "<uuid>");
            first = Regex.Replace(first, @"for shape .*?:", "for shape <name>:"); // a shape is named after its prim: content, not reported
            first = Regex.Replace(first, @"[0-9]+", "<n>");
            return first.Length > 220 ? first.Substring(0, 220) : first;
        }

        internal static void SayLog(LogCapture log)
        {
            Dictionary<string, int> buckets = new Dictionary<string, int>();
            foreach (log4net.Core.LoggingEvent e in log.Events.Where(e => e.Level >= log4net.Core.Level.Warn))
            {
                string key = e.Level.Name + " [" + e.LoggerName.Split('.').Last() + "] " + Normalize(e.RenderedMessage) + (e.ExceptionObject != null ? " (exception " + e.ExceptionObject.GetType().Name + ")" : "");
                buckets.TryGetValue(key, out int n);
                buckets[key] = n + 1;
            }
            OarTestData.Say("== warnings and errors logged, distinct messages (digits and ids normalized): " + buckets.Count + " distinct, " + buckets.Values.Sum() + " lines ==");
            foreach (KeyValuePair<string, int> kv in buckets.OrderByDescending(k => k.Value))
                OarTestData.Say("  x" + kv.Value + " " + kv.Key);
            OarTestData.Say("info lines logged: " + log.Events.Count(e => e.Level < log4net.Core.Level.Warn));
        }

        [TestCaseSource(typeof(OarTestData), nameof(OarTestData.Names))]
        public void LoadTheArchive(string file)
        {
            string path = OarTestData.PathOf(file);
            OarTestData.Say("ARCHIVE " + file);
            using OarScene scene = new OarScene(1000, 1000);
            Process process = Process.GetCurrentProcess();

            // What the archive holds, from its entry names (a second read; the bytes of object assets are kept to try the object reader on them).
            Dictionary<UUID, byte[]> objectAssets = new Dictionary<UUID, byte[]>();
            Dictionary<UUID, byte[]> notecardAssets = new Dictionary<UUID, byte[]>();
            List<OarAssetEntry> archiveAssets = OarArchiveEntries.Assets(path, e => e.Type == (sbyte)AssetType.Object || e.Type == (sbyte)AssetType.Notecard, (e, bytes) =>
            {
                if (e.Type == (sbyte)AssetType.Object) objectAssets[e.Id] = bytes;
                else notecardAssets[e.Id] = bytes;
            });
            HashSet<UUID> inArchive = archiveAssets.Select(a => a.Id).ToHashSet();

            ArchiveLoadResult result = null;
            string limitNote = "";
            Exception failure = null;
            List<(int, int)> progress = new List<(int, int)>();
            Stopwatch clock = Stopwatch.StartNew();
            using (LogCapture log = new LogCapture())
            {
                try
                {
                    result = scene.Load(path, (done, total) => progress.Add((done, total)), out limitNote);
                }
                catch (Exception e)
                {
                    failure = e;
                }
                clock.Stop();
                OarTestData.Say("load: " + clock.Elapsed.TotalSeconds.ToString("F1") + " s; peak working set of the process " + (process.PeakWorkingSet64 / (1024 * 1024)) + " MiB; managed heap now " + (GC.GetTotalMemory(false) / (1024 * 1024)) + " MiB");
                OarTestData.Say("limits: " + limitNote);
                OarTestData.Say("load result: " + (result != null ? result.ToString() : "threw " + failure.GetType().Name));
                SayLog(log);
            }

            List<SceneObjectGroup> groups = scene.Groups();
            List<SceneObjectPart> parts = groups.SelectMany(g => g.GetParts()).ToList();
            OarTestData.Say("scene after load: objects " + groups.Count + ", prims " + parts.Count + ", link sets of more than one prim " + groups.Count(g => g.GetParts().Count > 1)
                + ", largest link set " + (groups.Count == 0 ? 0 : groups.Max(g => g.GetParts().Count)) + ", progress calls " + progress.Count + " (last " + (progress.Count == 0 ? "none" : progress.Last().ToString()) + ")");
            OarTestData.Say("parcels: the check's scene has the no-parcel stand-in and the loader reads no landdata entry, so none are applied");

            // Terrain.
            ITerrainChannel terrain = scene.Scene.Heightmap;
            double min = double.MaxValue, max = double.MinValue;
            for (int x = 0; x < terrain.Width; x++)
                for (int y = 0; y < terrain.Height; y++)
                {
                    min = Math.Min(min, terrain[x, y]);
                    max = Math.Max(max, terrain[x, y]);
                }
            OarTestData.Say("terrain after load: " + terrain.Width + " x " + terrain.Height + ", height range " + min.ToString("F2") + " to " + max.ToString("F2"));
            RegionSettings s = scene.Scene.RegionInfo.RegionSettings;
            OarTestData.Say("region settings after load: water height " + s.WaterHeight + ", agent limit " + s.AgentLimit + ", object bonus " + s.ObjectBonus + ", fixed sun " + s.FixedSun + ", use estate sun " + s.UseEstateSun
                + ", terrain limits " + s.TerrainLowerLimit + " to " + s.TerrainRaiseLimit + ", maturity " + s.Maturity + ", elevation 1 SW " + s.Elevation1SW + ", elevation 2 SW " + s.Elevation2SW
                + ", terrain textures set (non-zero) " + new[] { s.TerrainTexture1, s.TerrainTexture2, s.TerrainTexture3, s.TerrainTexture4 }.Count(t => t != UUID.Zero));

            // Assets: what is in the archive by type, what the store holds, and whether the bytes and the type survived.
            OarTestData.Say("== assets in the archive by type: stored in the scene's asset store with the same type and length / missing / different ==");
            AssetStore store = scene.Scene.CommsManager.AssetCache;
            int same = 0, missing = 0, differ = 0;
            Dictionary<string, int[]> byType = new Dictionary<string, int[]>();
            foreach (OarAssetEntry a in archiveAssets)
            {
                AssetBase stored = store.GetAsset(a.Id, AssetRequestInfo.InternalRequest());
                if (!byType.TryGetValue(a.Suffix, out int[] counts))
                    byType[a.Suffix] = counts = new int[3];
                if (stored == null) { missing++; counts[1]++; }
                else if (stored.Type != a.Type || stored.Data == null || stored.Data.Length != a.Length)
                {
                    differ++;
                    counts[2]++;
                    OarTestData.Say("  different: " + a.Id + " " + a.Suffix + ": type " + a.Type + " -> " + stored.Type + ", length " + a.Length + " -> " + (stored.Data == null ? "none" : stored.Data.Length.ToString())
                        + (notecardAssets.TryGetValue(a.Id, out byte[] original) && stored.Data != null
                            ? "; the original has " + original.Count(b => b == 13) + " carriage returns, " + original.Count(b => b == 10) + " line feeds, " + original.Count(b => b >= 0x80) + " bytes of 0x80 or more; the stored one has " + stored.Data.Count(b => b == 13) + ", " + stored.Data.Count(b => b == 10) + ", " + stored.Data.Count(b => b >= 0x80)
                              + "; equals the original with CRLF turned to LF: " + System.Text.Encoding.Latin1.GetString(stored.Data).Equals(System.Text.Encoding.Latin1.GetString(original).Replace("\r\n", "\n"), StringComparison.Ordinal)
                            : ""));
                }
                else { same++; counts[0]++; }
            }
            foreach (KeyValuePair<string, int[]> kv in byType.OrderBy(k => k.Key))
                OarTestData.Say("  " + kv.Key + ": same " + kv.Value[0] + " / missing " + kv.Value[1] + " / different " + kv.Value[2]);
            OarTestData.Say("  all: same " + same + " / missing " + missing + " / different " + differ + " of " + archiveAssets.Count + "; distinct ids " + inArchive.Count);

            // Asset ids the loaded objects refer to, and whether the archive holds them.
            Dictionary<string, HashSet<UUID>> referenced = new Dictionary<string, HashSet<UUID>>();
            void Refer(string kind, UUID id)
            {
                if (id == UUID.Zero)
                    return;
                if (!referenced.TryGetValue(kind, out HashSet<UUID> set))
                    referenced[kind] = set = new HashSet<UUID>();
                set.Add(id);
            }
            int unreadableTextureEntries = 0, unreadableParticles = 0;
            foreach (SceneObjectPart part in parts)
            {
                try
                {
                    Primitive.TextureEntry te = new Primitive.TextureEntry(part.Shape.TextureEntry, 0, part.Shape.TextureEntry.Length);
                    if (te.DefaultTexture != null) Refer("face texture", te.DefaultTexture.TextureID);
                    foreach (Primitive.TextureEntryFace face in te.FaceTextures)
                        if (face != null)
                            Refer("face texture", face.TextureID);
                }
                catch { unreadableTextureEntries++; }
                int sculptKind = part.Shape.SculptType & 0x3F;
                if (part.Shape.SculptEntry)
                    Refer(sculptKind == (int)SculptType.Mesh ? "mesh" : "sculpt texture", part.Shape.SculptTexture);
                Refer("part sound", part.Sound);
                Refer("part collision sound", part.CollisionSound);
                if (part.ParticleSystem != null && part.ParticleSystem.Length > 0)
                {
                    try { Refer("particle texture", new Primitive.ParticleSystem(part.ParticleSystem, 0).Texture); }
                    catch { unreadableParticles++; }
                }
                foreach (TaskInventoryItem item in part.TaskInventory.Values)
                    Refer("inventory item, type " + item.Type, item.AssetID);
            }
            foreach (UUID id in new[] { s.TerrainTexture1, s.TerrainTexture2, s.TerrainTexture3, s.TerrainTexture4 })
                Refer("terrain texture", id);
            OarTestData.Say("== asset ids the loaded objects and settings refer to (distinct): in the archive / viewer-shipped default / in neither ==");
            HashSet<UUID> allMissing = new HashSet<UUID>();
            foreach (KeyValuePair<string, HashSet<UUID>> kv in referenced.OrderBy(k => k.Key))
            {
                int inside = kv.Value.Count(i => inArchive.Contains(i));
                int shipped = kv.Value.Count(i => !inArchive.Contains(i) && ViewerDefaults.Contains(i));
                int neither = kv.Value.Count - inside - shipped;
                foreach (UUID id in kv.Value.Where(i => !inArchive.Contains(i) && !ViewerDefaults.Contains(i)))
                    allMissing.Add(id);
                OarTestData.Say("  " + kv.Key + ": " + kv.Value.Count + " = " + inside + " / " + shipped + " / " + neither);
            }
            HashSet<UUID> allReferenced = referenced.Values.SelectMany(v => v).ToHashSet();
            OarTestData.Say("  all kinds: " + allReferenced.Count + " distinct, " + allReferenced.Count(i => inArchive.Contains(i)) + " in the archive, " + allReferenced.Count(i => !inArchive.Contains(i) && ViewerDefaults.Contains(i))
                + " viewer defaults, " + allMissing.Count + " in neither (unreadable texture entries " + unreadableTextureEntries + ", unreadable particle systems " + unreadableParticles + ")");
            int unreferenced = inArchive.Count(i => !allReferenced.Contains(i));
            OarTestData.Say("  archive assets that no loaded object or setting refers to: " + unreferenced);

            // What the loaded prims look like to the physics and the viewer.
            Dictionary<string, int> shape = new Dictionary<string, int>();
            foreach (SceneObjectPart part in parts)
            {
                Bump(shape, "PreferredPhysicsShape " + part.Shape.PreferredPhysicsShape);
                Bump(shape, "Material " + part.Material);
                Bump(shape, "Flags " + part.Flags);
                Bump(shape, "has physics actor " + (part.PhysActor != null));
                Bump(shape, "physical " + (part.PhysActor != null && part.PhysActor.IsPhysical));
                Bump(shape, "sculpt kind " + (part.Shape.SculptEntry ? ((part.Shape.SculptType & 0x3F) == (int)SculptType.Mesh ? "mesh" : "sculpt " + (part.Shape.SculptType & 0x3F)) : "none"));
            }
            // The physics bodies are made on the meshing stage's own threads: wait until the number of prims without one has been the same for two seconds (at most a minute).
            int last = -1, stableSince = Environment.TickCount, waitStart = Environment.TickCount;
            while (Environment.TickCount - waitStart < 60000)
            {
                int now = parts.Count(p => p.PhysActor == null);
                if (now != last) { last = now; stableSince = Environment.TickCount; }
                else if (Environment.TickCount - stableSince >= 2000) break;
                Thread.Sleep(200);
            }
            OarTestData.Say("physics bodies settled after " + ((Environment.TickCount - waitStart) / 1000.0).ToString("F1") + " s");

            // The prims that are neither phantom nor given a physics body: what they are.
            Dictionary<string, int> noBody = new Dictionary<string, int>();
            foreach (SceneObjectPart part in parts.Where(p => p.PhysActor == null))
            {
                bool phantom = (part.Flags & PrimFlags.Phantom) != 0;
                string kind = part.Shape.SculptEntry ? ((part.Shape.SculptType & 0x3F) == (int)SculptType.Mesh ? "mesh" : "sculpt " + (part.Shape.SculptType & 0x3F) + (inArchive.Contains(part.Shape.SculptTexture) ? " (map in archive)" : " (map not in archive)")) : "prim profile " + part.Shape.ProfileCurve + " path " + part.Shape.PathCurve + " hollow " + part.Shape.ProfileHollow;
                float smallest = Math.Min(part.Scale.X, Math.Min(part.Scale.Y, part.Scale.Z));
                Bump(noBody, (phantom ? "phantom: " : "not phantom: ") + kind);
                if (!phantom)
                    Bump(noBody, "not phantom, smallest scale component " + (smallest < 0.01f ? "under 0.01" : smallest < 0.05f ? "0.01 to 0.05" : "0.05 or more"));
            }
            Dictionary<string, int> noBodyParams = new Dictionary<string, int>();
            Dictionary<string, int> bodyParams = new Dictionary<string, int>();
            foreach (SceneObjectPart part in parts.Where(p => (p.Flags & PrimFlags.Phantom) == 0 && !p.Shape.SculptEntry))
            {
                PrimitiveBaseShape h = part.Shape;
                List<string> features = new List<string>();
                if (h.PathBegin != 0) features.Add("path-begin");
                if (h.PathEnd != 0) features.Add("path-end");
                if (h.ProfileBegin != 0) features.Add("profile-begin");
                if (h.ProfileEnd != 0) features.Add("profile-end");
                if (h.ProfileHollow != 0) features.Add("hollow");
                if (h.PathTaperX != 0 || h.PathTaperY != 0) features.Add("taper");
                if (h.PathTwist != 0 || h.PathTwistBegin != 0) features.Add("twist");
                if (h.PathShearX != 0 || h.PathShearY != 0) features.Add("shear");
                if (h.PathRadiusOffset != 0 || h.PathRevolutions != 0 || h.PathSkew != 0) features.Add("ring-params");
                if (h.FlexiEntry) features.Add("flexi");
                string key = "profile " + h.ProfileCurve + " path " + h.PathCurve + " [" + string.Join(",", features) + "]";
                Bump(part.PhysActor == null ? noBodyParams : bodyParams, key);
            }
            OarTestData.Say("== non-phantom non-sculpt prims WITHOUT a body, by shape features (with the same key's count WITH a body) ==");
            foreach (KeyValuePair<string, int> kv in noBodyParams.OrderByDescending(k => k.Value))
            {
                bodyParams.TryGetValue(kv.Key, out int withBody);
                OarTestData.Say("  " + kv.Key + ": without " + kv.Value + ", with " + withBody);
            }
            OarTestData.Say("== plain boxes (profile 1, path 16, no features) without a body: scale and the root/child position; and the smallest scale of those with a body ==");
            foreach (SceneObjectPart part in parts.Where(p => p.PhysActor == null && (p.Flags & PrimFlags.Phantom) == 0 && !p.Shape.SculptEntry && p.Shape.ProfileCurve == 1 && p.Shape.PathCurve == 16 && p.Shape.ProfileHollow == 0 && p.Shape.ProfileBegin == 0 && p.Shape.ProfileEnd == 0).Take(30))
                OarTestData.Say("  scale " + part.Scale + (part.ParentGroup.RootPart == part ? " root" : " child") + " of " + part.ParentGroup.GetParts().Count + " prims, link " + part.LinkNum + ", PCode " + part.Shape.PCode + ", state " + part.Shape.State);
            OarTestData.Say("  smallest scale component among plain boxes with a body: " + parts.Where(p => p.PhysActor != null && !p.Shape.SculptEntry && p.Shape.ProfileCurve == 1 && p.Shape.PathCurve == 16 && p.Shape.ProfileHollow == 0).Min(p => Math.Min(p.Scale.X, Math.Min(p.Scale.Y, p.Scale.Z))));
            OarTestData.Say("== objects with a non-phantom prim lacking a body: prims / non-phantom / non-phantom with body / non-phantom without body (root has a body) ==");
            foreach (SceneObjectGroup g in groups.Where(g => g.GetParts().Any(p => p.PhysActor == null && (p.Flags & PrimFlags.Phantom) == 0)).Take(60))
            {
                List<SceneObjectPart> ps = g.GetParts().ToList();
                List<SceneObjectPart> np = ps.Where(p => (p.Flags & PrimFlags.Phantom) == 0).ToList();
                OarTestData.Say("  " + ps.Count + " / " + np.Count + " / " + np.Count(p => p.PhysActor != null) + " / " + np.Count(p => p.PhysActor == null) + " (root " + (g.RootPart.PhysActor != null ? "has" : "lacks") + " a body, root phantom " + ((g.RootPart.Flags & PrimFlags.Phantom) != 0) + ")");
            }
            OarTestData.Say("== prims with no physics body, by phantom flag and shape ==");
            foreach (KeyValuePair<string, int> kv in noBody.OrderBy(k => k.Key, StringComparer.Ordinal))
                OarTestData.Say("  " + kv.Key + ": " + kv.Value);
            OarTestData.Say("== loaded prims ==");
            foreach (KeyValuePair<string, int> kv in shape.OrderBy(k => k.Key, StringComparer.Ordinal))
                OarTestData.Say("  " + kv.Key + ": " + kv.Value);

            // The 306 objects held in prim inventories: read the way an object rezzed from a prim's contents is.
            int objectOk = 0, objectBad = 0;
            Dictionary<string, int> objectFailures = new Dictionary<string, int>();
            using (LogCapture log = new LogCapture())
            {
                IInventoryObjectSerializer serializer = null;
                if (ProviderRegistry.Instance.TryGet<ISerializationEngine>(out ISerializationEngine engine))
                    serializer = engine.InventoryObjectSerializer;
                foreach (KeyValuePair<UUID, byte[]> kv in objectAssets)
                {
                    if (serializer != null && serializer.IsValidCoalesced(kv.Value))
                    {
                        Bump(objectFailures, "coalesced object asset (a set of objects in one asset)");
                        continue;
                    }
                    if (serializer != null && serializer.IsValidGroup(kv.Value))
                    {
                        SceneObjectGroup protobuf = null;
                        try { protobuf = serializer.DeserializeGroupFromInventoryBytes(kv.Value); } catch (Exception) { }
                        Bump(objectFailures, protobuf != null ? "binary-form object asset, read by the inventory serializer" : "binary-form object asset, the inventory serializer failed");
                        continue;
                    }
                    SceneObjectGroup g = SceneObjectSerializer.FromOriginalXmlFormat(UUID.Zero, Utils.BytesToString(kv.Value));
                    if (g != null) objectOk++;
                    else
                    {
                        objectBad++;
                        SceneObjectGroup g2 = SceneObjectSerializer.FromXml2Format(Utils.BytesToString(kv.Value));
                        Bump(objectFailures, "original-format reader failed; xml2 reader " + (g2 != null ? "reads it" : "fails too"));
                    }
                }
                foreach (log4net.Core.LoggingEvent e in log.Events.Where(e => e.Level >= log4net.Core.Level.Error))
                    Bump(objectFailures, "log: " + Normalize(e.RenderedMessage));
            }
            OarTestData.Say("== object assets (inventory objects): " + objectAssets.Count + "; XML-form assets read by the original-format object reader " + objectOk + ", failed " + objectBad + " ==");
            foreach (KeyValuePair<string, int> kv in objectFailures)
                OarTestData.Say("  " + kv.Key + ": " + kv.Value);
            // where the unreadable object assets fail: the exception's frames (code locations, never content)
            using (LogCapture frames = new LogCapture())
            {
                foreach (KeyValuePair<UUID, byte[]> kv in objectAssets)
                {
                    if (SceneObjectSerializer.FromOriginalXmlFormat(UUID.Zero, Utils.BytesToString(kv.Value)) != null)
                        continue;
                    log4net.Core.LoggingEvent first = frames.Events.LastOrDefault(e => e.Level >= log4net.Core.Level.Error);
                    if (first != null)
                    {
                        OarTestData.Say("  first unreadable object asset " + kv.Key + ", the exception:");
                        foreach (string line in (first.RenderedMessage ?? "").Split('\n').Take(8))
                            OarTestData.Say("    " + System.Text.RegularExpressions.Regex.Replace(line.Trim(), @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", "<uuid>"));
                    }
                    break;
                }
            }

            Assert.That(failure, Is.Null, "the load threw");
        }

        internal static void Bump(Dictionary<string, int> table, string key)
        {
            table.TryGetValue(key, out int n);
            table[key] = n + 1;
        }
    }
}
