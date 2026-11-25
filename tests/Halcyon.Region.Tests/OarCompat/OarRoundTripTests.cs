using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.Framework.Scenes;
using Halcyon.ServiceHost.Tests.Contract;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.OarCompat
{
    /// <summary>
    /// Brief 86 item 4: an OpenSim archive loaded into one scene, saved as a Halcyon archive, and that archive loaded into a second scene; every part compared. A part is followed through the two loads by a tag
    /// the check puts in its sit name (a load gives every object new ids), and compared as what Halcyon writes of it (the part's own XML, element by element: the position, rotation, scale, name,
    /// description, shape, texture entry, permission masks, flags, material, physics shape type, inventory items), plus the physics body, the decoded texture ids and the inventory item counts. The differences
    /// are counted by element kind. Report only. Explicit: the archive is outside the repository (<see cref="OarTestData.Variable"/>).
    /// </summary>
    [TestFixture]
    [Explicit("Reads a real archive from the folder named by HALCYON_TEST_DATA")]
    [Category("OarCompat")]
    public class OarRoundTripTests
    {
        private const string TagStart = "#oar#";

        private static string PartXml(SceneObjectPart part)
        {
            using StringWriter sw = new StringWriter();
            using (XmlTextWriter writer = new XmlTextWriter(sw))
                part.ToXml(writer);
            return sw.ToString();
        }

        private sealed class Record
        {
            public string Tag;
            public bool Root;
            public Dictionary<string, string> Fields = new Dictionary<string, string>();
            public List<Dictionary<string, string>> Items = new List<Dictionary<string, string>>();
            public Dictionary<string, string> Phys = new Dictionary<string, string>();
            public bool HasBody;
            public bool Physical;
            public string TextureIds;
        }

        private static void Flatten(XmlNode node, string path, Dictionary<string, string> into)
        {
            bool leaf = true;
            foreach (XmlNode child in node.ChildNodes)
            {
                if (child.NodeType == XmlNodeType.Element)
                {
                    leaf = false;
                    Flatten(child, path + "/" + child.LocalName, into);
                }
            }
            if (leaf)
            {
                // an id is <X><UUID>text</UUID></X> in an archive and <X><Guid>text</Guid></X> in what Halcyon writes: the same element
                if (path.EndsWith("/UUID", StringComparison.Ordinal) || path.EndsWith("/Guid", StringComparison.Ordinal))
                    path = path.Substring(0, path.LastIndexOf('/'));
                into[path] = node.InnerText;
            }
        }

        private static Record Capture(SceneObjectPart part)
        {
            string name = part.SitName ?? "";
            Record r = new Record { Tag = name.StartsWith(TagStart, StringComparison.Ordinal) ? name.Substring(0, name.IndexOf('|')) : null, Root = part.ParentGroup.RootPart == part };
            XmlDocument doc = new XmlDocument { XmlResolver = null };
            doc.LoadXml(PartXml(part));
            foreach (XmlNode child in doc.DocumentElement.ChildNodes)
            {
                if (child.NodeType != XmlNodeType.Element)
                    continue;
                if (child.LocalName == "TaskInventory")
                {
                    foreach (XmlNode item in child.ChildNodes.Cast<XmlNode>().Where(n => n.NodeType == XmlNodeType.Element))
                    {
                        Dictionary<string, string> d = new Dictionary<string, string>();
                        Flatten(item, "Item", d);
                        r.Items.Add(d);
                    }
                }
                else
                    Flatten(child, child.LocalName, r.Fields);
            }
            // the tag is not part of the sit name being compared
            if (r.Fields.TryGetValue("SitName", out string sit) && sit.StartsWith(TagStart, StringComparison.Ordinal))
                r.Fields["SitName"] = sit.Substring(sit.IndexOf('|') + 1);
            if (part.PhysActor != null)
            {
                try
                {
                    Halcyon.Physics.Manager.IMaterial m = part.PhysActor.GetMaterial();
                    r.Phys["Material.Preset"] = m.MaterialPreset.ToString();
                    r.Phys["Material.Density"] = m.Density.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                    r.Phys["Material.StaticFriction"] = m.StaticFriction.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                    r.Phys["Material.DynamicFriction"] = m.DynamicFriction.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                    r.Phys["Material.Restitution"] = m.Restitution.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                    r.Phys["Material.GravityMultiplier"] = m.GravityMultiplier.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                    object props = part.PhysActor.Properties;
                    foreach (System.Reflection.PropertyInfo pi in typeof(Halcyon.Physics.Manager.IPhysicsProperties).GetProperties())
                    {
                        object v = pi.GetValue(props);
                        if (v is float || v is double || v is int || v is uint || v is byte || v is bool || v is Enum)
                            r.Phys["Properties." + pi.Name] = Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
                    }
                }
                catch (Exception e) { r.Phys["error"] = e.GetType().Name; }
            }
            r.HasBody = part.PhysActor != null;
            r.Physical = part.PhysActor != null && part.PhysActor.IsPhysical;
            try
            {
                Primitive.TextureEntry te = new Primitive.TextureEntry(part.Shape.TextureEntry, 0, part.Shape.TextureEntry.Length);
                r.TextureIds = string.Join(",", new[] { te.DefaultTexture?.TextureID.ToString() ?? "-" }.Concat(te.FaceTextures.Select(f => f?.TextureID.ToString() ?? "-")));
            }
            catch { r.TextureIds = "(unreadable)"; }
            return r;
        }


        private static readonly HashSet<string> Masked = new HashSet<string> { "UUID", "LocalId", "ParentID", "FolderID", "InventorySerial", "RegionHandle" };

        /// <summary>The parts of some groups as sorted text, without the elements a load always gives new values (ids and the inventory serial), so that two groups that hold the same can be compared.</summary>
        private static List<string> Describe(IEnumerable<SceneObjectGroup> groups)
        {
            List<string> parts = new List<string>();
            foreach (SceneObjectGroup g in groups)
                foreach (SceneObjectPart part in g.GetParts())
                {
                    XmlDocument doc = new XmlDocument { XmlResolver = null };
                    doc.LoadXml(PartXml(part));
                    Dictionary<string, string> fields = new Dictionary<string, string>();
                    List<string> items = new List<string>();
                    foreach (XmlNode child in doc.DocumentElement.ChildNodes.Cast<XmlNode>().Where(n => n.NodeType == XmlNodeType.Element))
                    {
                        if (child.LocalName == "TaskInventory")
                        {
                            foreach (XmlNode item in child.ChildNodes.Cast<XmlNode>().Where(n => n.NodeType == XmlNodeType.Element))
                            {
                                Dictionary<string, string> d = new Dictionary<string, string>();
                                Flatten(item, "Item", d);
                                items.Add(string.Join(";", d.Where(kv => !kv.Key.Contains("ItemID") && !kv.Key.EndsWith("/ParentID") && !kv.Key.EndsWith("ParentPartID")).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value)));
                            }
                        }
                        else
                            Flatten(child, child.LocalName, fields);
                    }
                    parts.Add(string.Join(";", fields.Where(kv => !Masked.Contains(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value)) + "|items:" + string.Join(",", items.OrderBy(x => x, StringComparer.Ordinal)));
                }
            parts.Sort(StringComparer.Ordinal);
            return parts;
        }

        private static List<SceneObjectGroup> DecodeObjectAsset(byte[] bytes, out string form)
        {
            Halcyon.Region.Framework.Scenes.Serialization.IInventoryObjectSerializer serializer = null;
            if (ProviderRegistry.Instance.TryGet<Halcyon.Region.Framework.Scenes.Serialization.ISerializationEngine>(out var engine))
                serializer = engine.InventoryObjectSerializer;
            if (serializer != null && serializer.IsValidCoalesced(bytes))
            {
                form = "binary coalesced";
                return serializer.DeserializeCoalescedObjFromInventoryBytes(bytes).Groups.ToList();
            }
            if (serializer != null && serializer.IsValidGroup(bytes))
            {
                form = "binary";
                return new List<SceneObjectGroup> { serializer.DeserializeGroupFromInventoryBytes(bytes) };
            }
            string xml = Utils.BytesToString(bytes);
            if (xml.Contains("<CoalescedSceneObject"))
            {
                form = "XML coalesced";
                return Halcyon.Region.Framework.Scenes.Serialization.CoalescedSceneObjectSerializer.FromXmlFormat(xml).Groups.ToList();
            }
            SceneObjectGroup g =Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.FromOriginalXmlFormat(xml);
            if (g != null)
            {
                form = "XML";
                return new List<SceneObjectGroup> { g };
            }
            form = "XML, unreadable";
            throw new InvalidDataException("the object reader returned nothing");
        }

        /// <summary>The object assets whose bytes differ between the original archive and the saved one (the archive writer turns a binary object asset into XML): are the objects in them the same?</summary>
        private static void CompareObjectAssets(string original, string saved, Dictionary<UUID, (string Suffix, string Hash, int Length)> origHash, Dictionary<UUID, (string Suffix, string Hash, int Length)> savedHash)
        {
            HashSet<UUID> differing = origHash.Where(kv => kv.Value.Suffix == "_object.xml" && savedHash.TryGetValue(kv.Key, out var s) && s.Hash != kv.Value.Hash).Select(kv => kv.Key).ToHashSet();
            if (differing.Count == 0)
                return;
            Dictionary<UUID, byte[]> a = new Dictionary<UUID, byte[]>(), b = new Dictionary<UUID, byte[]>();
            OarArchiveEntries.Assets(original, e => differing.Contains(e.Id), (e, bytes) => a[e.Id] = bytes);
            OarArchiveEntries.Assets(saved, e => differing.Contains(e.Id), (e, bytes) => b[e.Id] = bytes);
            Dictionary<string, int> outcome = new Dictionary<string, int>();
            foreach (UUID id in differing)
            {
                try
                {
                    List<string> da = Describe(DecodeObjectAsset(a[id], out string formA));
                    List<string> db = Describe(DecodeObjectAsset(b[id], out string formB));
                    OarLoadTests.Bump(outcome, formA + " -> " + formB + (da.SequenceEqual(db) ? ": same objects" : ": objects differ (" + da.Count + " vs " + db.Count + " parts)"));
                }
                catch (Exception e)
                {
                    OarLoadTests.Bump(outcome, "could not compare: " + e.GetType().Name);
                }
            }
            OarTestData.Say("== object assets whose bytes differ between the original and the saved archive (" + differing.Count + "): the objects in them, decoded and compared without ids ==");
            foreach (KeyValuePair<string, int> kv in outcome.OrderByDescending(k => k.Value))
                OarTestData.Say("  " + kv.Key + ": " + kv.Value);
        }


        /// <summary>
        /// Assets the original archive had that the saved one has not: how many appear, by id, in the text of the object assets that cannot be read (their contents cannot be gathered, so what only they
        /// refer to is not saved). Ids only.
        /// </summary>
        private static void ExplainUnsaved(string original, Dictionary<UUID, (string Suffix, string Hash, int Length)> origHash, Dictionary<UUID, (string Suffix, string Hash, int Length)> savedHash)
        {
            HashSet<UUID> notSaved = origHash.Keys.Where(k => !savedHash.ContainsKey(k)).ToHashSet();
            if (notSaved.Count == 0)
                return;
            Dictionary<UUID, byte[]> objects = new Dictionary<UUID, byte[]>();
            OarArchiveEntries.Assets(original, e => e.Type == (sbyte)AssetType.Object, (e, bytes) => objects[e.Id] = bytes);
            HashSet<UUID> mentioned = new HashSet<UUID>();
            Dictionary<string, int> why = new Dictionary<string, int>();
            int unreadable = 0;
            using (LogCapture log = new LogCapture())
            {
                foreach (KeyValuePair<UUID, byte[]> kv in objects)
                {
                    bool readable;
                    try { DecodeObjectAsset(kv.Value, out _); readable = true; }
                    catch (Exception e) { readable = false; OarLoadTests.Bump(why, e.GetType().Name); }
                    if (readable)
                        continue;
                    unreadable++;
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(Utils.BytesToString(kv.Value), @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}"))
                        mentioned.Add(new UUID(m.Value));
                }
            }
            OarTestData.Say("== assets of the original archive not in the saved one: " + notSaved.Count + "; object assets that cannot be read: " + unreadable + " of " + objects.Count
                + " (" + string.Join(", ", why.Select(kv => kv.Key + " x" + kv.Value)) + "); of the unsaved, named by id in the text of those: " + notSaved.Count(mentioned.Contains) + " ==");
            foreach (string suffix in notSaved.Select(i => origHash[i].Suffix).Distinct().OrderBy(x => x, StringComparer.Ordinal))
                OarTestData.Say("  " + suffix + ": unsaved " + notSaved.Count(i => origHash[i].Suffix == suffix) + ", of them named in an unreadable object " + notSaved.Count(i => origHash[i].Suffix == suffix && mentioned.Contains(i)));
        }


        private static readonly System.Text.RegularExpressions.Regex IdText = new System.Text.RegularExpressions.Regex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

        /// <summary>
        /// Predicts which assets of the original archive a save can reach: the closure, by id, over the object files the load kept (not the ones the no-copy rule left out), through object, script and
        /// wearable assets (the asset kinds the gatherer opens), with an unreadable object asset opaque as it is to the gatherer, or read as text. Compared with what the save wrote.
        /// </summary>
        private static void PredictSaved(string original, Dictionary<UUID, (string Suffix, string Hash, int Length)> origHash, Dictionary<UUID, (string Suffix, string Hash, int Length)> savedHash)
        {
            Dictionary<UUID, string> text = new Dictionary<UUID, string>();     // the text of the assets the gatherer opens
            Dictionary<UUID, bool> readable = new Dictionary<UUID, bool>();
            OarArchiveEntries.Assets(original, e => e.Suffix == "_object.xml" || e.Suffix == "_script.lsl" || e.Suffix == "_clothing.txt" || e.Suffix == "_bodypart.txt",
                (e, bytes) =>
                {
                    if (e.Suffix == "_object.xml")
                    {
                        try
                        {
                            List<SceneObjectGroup> groups = DecodeObjectAsset(bytes, out _);
                            text[e.Id] = string.Concat(groups.Select(g => Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToOriginalXmlFormat(g, false)));
                            readable[e.Id] = true;
                        }
                        catch (Exception)
                        {
                            text[e.Id] = Utils.BytesToString(bytes);
                            readable[e.Id] = false;
                        }
                    }
                    else
                        text[e.Id] = Utils.BytesToString(bytes);
                });
            List<string> objectFiles = OarArchiveEntries.Objects(original);
            // an object holding an item without the copy permission (bit 0x8000 of the current permissions) is left out of a load that does not reassign owners
            bool NoCopyContents(string xml)
            {
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(xml, @"<CurrentPermissions>([0-9]+)</CurrentPermissions>"))
                    if (uint.TryParse(m.Groups[1].Value, out uint mask) && (mask & 0x8000) == 0)
                        return true;
                return false;
            }
            List<string> kept = objectFiles.Where(x => !NoCopyContents(x)).ToList();

            foreach (bool opaque in new[] { true, false })
            {
                HashSet<UUID> reached = new HashSet<UUID>();
                Queue<UUID> queue = new Queue<UUID>();
                void Visit(string t)
                {
                    foreach (System.Text.RegularExpressions.Match m in IdText.Matches(t))
                    {
                        UUID id = new UUID(m.Value);
                        if (origHash.ContainsKey(id) && reached.Add(id))
                            queue.Enqueue(id);
                    }
                    // a face's texture is in the texture entry, base64 bytes, not as text
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(t, @"<TextureEntry>([A-Za-z0-9+/=\s]*)</TextureEntry>"))
                    {
                        try
                        {
                            byte[] bytes = Convert.FromBase64String(m.Groups[1].Value);
                            Primitive.TextureEntry te = new Primitive.TextureEntry(bytes, 0, bytes.Length);
                            foreach (UUID id in new[] { te.DefaultTexture?.TextureID ?? UUID.Zero }.Concat(te.FaceTextures.Select(f => f?.TextureID ?? UUID.Zero)))
                                if (id != UUID.Zero && origHash.ContainsKey(id) && reached.Add(id))
                                    queue.Enqueue(id);
                        }
                        catch (Exception) { }
                    }
                }
                foreach (string file in kept)
                    Visit(file);
                while (queue.Count > 0)
                {
                    UUID id = queue.Dequeue();
                    if (text.TryGetValue(id, out string t) && !(opaque && readable.TryGetValue(id, out bool ok) && !ok))
                        Visit(t);
                }
                HashSet<UUID> saved = savedHash.Keys.ToHashSet();
                OarTestData.Say("== predicted reach with " + kept.Count + " of " + objectFiles.Count + " object files kept (the others hold an item with no copy permission), unreadable object assets " + (opaque ? "opaque" : "read as text")
                    + ": predicted " + reached.Count + ", saved " + saved.Count + ", predicted but not saved " + reached.Count(i => !saved.Contains(i)) + ", saved but not predicted " + saved.Count(i => !reached.Contains(i)) + " ==");
            }
        }

        private static bool SameNumber(string a, string b)
        {
            if (double.TryParse(a, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double x)
                && double.TryParse(b, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double y))
                return Math.Abs(x - y) <= 1e-6 * Math.Max(1.0, Math.Max(Math.Abs(x), Math.Abs(y)));
            return false;
        }

        private static string ItemKey(Dictionary<string, string> item)
        {
            item.TryGetValue("Item/Name", out string n);
            item.TryGetValue("Item/Type", out string t);
            item.TryGetValue("Item/AssetID", out string a);
            return (t ?? "") + "|" + (a ?? "") + "|" + (n ?? "");
        }

        [TestCaseSource(typeof(OarTestData), nameof(OarTestData.Names))]
        public async System.Threading.Tasks.Task RoundTripTheArchive(string file)
        {
            string path = OarTestData.PathOf(file);
            OarTestData.Say("ARCHIVE " + file);
            string dir = Path.Combine(Path.GetTempPath(), "halcyon-oar-roundtrip-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string saved = Path.Combine(dir, "saved.oar");
            try
            {
                List<OarAssetEntry> original = OarArchiveEntries.Assets(path, null, null);
                Dictionary<UUID, (string Suffix, string Hash, int Length)> origHash = OarArchiveEntries.Hashes(path);
                Dictionary<UUID, string> aHash = null, bHash = null;
                Dictionary<string, Record> before = new Dictionary<string, Record>();
                int objectsA, partsA;
                using (OarScene a = new OarScene(1000, 1000))
                {
                    Stopwatch loadClock = Stopwatch.StartNew();
                    ArchiveLoadResult loadA = a.Load(path, null, out string noteA);
                    OarTestData.Say("scene A load: " + loadA + " in " + loadClock.Elapsed.TotalSeconds.ToString("F1") + " s; " + noteA);
                    // let the physics bodies settle (they are made on the meshing stage's own threads)
                    List<SceneObjectPart> partsOfA = a.Groups().SelectMany(g => g.GetParts()).ToList();
                    int last = -1, stable = Environment.TickCount, start = Environment.TickCount;
                    while (Environment.TickCount - start < 60000)
                    {
                        int now = partsOfA.Count(p => p.PhysActor == null);
                        if (now != last) { last = now; stable = Environment.TickCount; }
                        else if (Environment.TickCount - stable >= 2000) break;
                        Thread.Sleep(200);
                    }
                    int n = 0;
                    foreach (SceneObjectPart part in partsOfA)
                        part.SitName = TagStart + (n++) + "|" + (part.SitName ?? "");
                    foreach (SceneObjectPart part in partsOfA)
                    {
                        Record r = Capture(part);
                        before[r.Tag] = r;
                    }
                    objectsA = a.Groups().Count;
                    aHash = OarScene.StoreHashes(a.Scene, origHash.Keys);
                    partsA = partsOfA.Count;

                    Stopwatch save = Stopwatch.StartNew();
                    ArchiveSaveResult result = await a.Archiver.SaveArchiveAsync(saved, true, null, false, CancellationToken.None);
                    OarTestData.Say("save: " + save.Elapsed.TotalSeconds.ToString("F1") + " s; " + result + "; file " + (new FileInfo(saved).Length / (1024 * 1024)) + " MiB");
                }

                List<OarAssetEntry> resaved = OarArchiveEntries.Assets(saved, null, null);
                HashSet<UUID> resavedIds = resaved.Select(e => e.Id).ToHashSet();
                OarTestData.Say("== assets of the original archive and of the saved one, by type: original / saved / not in the saved archive / saved but not in the original ==");
                foreach (string suffix in original.Select(e => e.Suffix).Union(resaved.Select(e => e.Suffix)).OrderBy(x => x, StringComparer.Ordinal))
                {
                    HashSet<UUID> o = original.Where(e => e.Suffix == suffix).Select(e => e.Id).ToHashSet();
                    HashSet<UUID> r = resaved.Where(e => e.Suffix == suffix).Select(e => e.Id).ToHashSet();
                    OarTestData.Say("  " + suffix + ": " + o.Count + " / " + r.Count + " / " + o.Count(i => !r.Contains(i)) + " / " + r.Count(i => !o.Contains(i)));
                }
                Dictionary<UUID, (string Suffix, string Hash, int Length)> savedHash = OarArchiveEntries.Hashes(saved);
                Dictionary<string, Record> after = new Dictionary<string, Record>();
                int objectsB, partsB;
                using (OarScene b = new OarScene(1000, 1000))
                {
                    ArchiveLoadResult loadB;
                    using (LogCapture log = new LogCapture())
                    {
                        Stopwatch load = Stopwatch.StartNew();
                        loadB = b.Load(saved, null, out string noteB);
                        OarTestData.Say("limits for the second load: " + noteB);
                        OarTestData.Say("scene B load of the saved archive: " + loadB + " in " + load.Elapsed.TotalSeconds.ToString("F1") + " s");
                        Dictionary<string, int> buckets = new Dictionary<string, int>();
                        foreach (log4net.Core.LoggingEvent e in log.Events.Where(e => e.Level >= log4net.Core.Level.Warn))
                            OarLoadTests.Bump(buckets, e.Level.Name + " " + OarLoadTests.Normalize(e.RenderedMessage));
                        foreach (KeyValuePair<string, int> kv in buckets.OrderByDescending(k => k.Value))
                            OarTestData.Say("  logged x" + kv.Value + " " + kv.Key);
                    }
                    List<SceneObjectPart> partsOfB = b.Groups().SelectMany(g => g.GetParts()).ToList();
                    int last = -1, stable = Environment.TickCount, start = Environment.TickCount;
                    while (Environment.TickCount - start < 60000)
                    {
                        int now = partsOfB.Count(p => p.PhysActor == null);
                        if (now != last) { last = now; stable = Environment.TickCount; }
                        else if (Environment.TickCount - stable >= 2000) break;
                        Thread.Sleep(200);
                    }
                    foreach (SceneObjectPart part in partsOfB)
                    {
                        Record r = Capture(part);
                        if (r.Tag != null)
                            after[r.Tag] = r;
                    }
                    objectsB = b.Groups().Count;
                    bHash = OarScene.StoreHashes(b.Scene, origHash.Keys);
                    partsB = partsOfB.Count;
                }

                // Every asset's bytes by SHA-256: the archive as read, the first scene's store after the load, the saved archive, the second scene's store after the reload.
                OarTestData.Say("== asset bytes by SHA-256, by type: assets in the original archive / first store same, differs, missing / saved archive same, differs, missing / second store same, differs, missing ==");
                foreach (string suffix in origHash.Values.Select(v => v.Suffix).Distinct().OrderBy(x => x, StringComparer.Ordinal))
                {
                    List<KeyValuePair<UUID, (string Suffix, string Hash, int Length)>> ofType = origHash.Where(kv => kv.Value.Suffix == suffix).ToList();
                    int[] c = new int[9];
                    foreach (KeyValuePair<UUID, (string Suffix, string Hash, int Length)> kv in ofType)
                    {
                        string h = kv.Value.Hash;
                        aHash.TryGetValue(kv.Key, out string ah);
                        c[ah == null ? 2 : ah == h ? 0 : 1]++;
                        if (savedHash.TryGetValue(kv.Key, out var sh)) c[sh.Hash == h ? 3 : 4]++; else c[5]++;
                        bHash.TryGetValue(kv.Key, out string bh);
                        c[bh == null ? 8 : bh == h ? 6 : 7]++;
                    }
                    OarTestData.Say("  " + suffix + ": " + ofType.Count + " / " + c[0] + ", " + c[1] + ", " + c[2] + " / " + c[3] + ", " + c[4] + ", " + c[5] + " / " + c[6] + ", " + c[7] + ", " + c[8]);
                }
                CompareObjectAssets(path, saved, origHash, savedHash);
                ExplainUnsaved(path, origHash, savedHash);
                PredictSaved(path, origHash, savedHash);
                OarTestData.Say("  assets in the saved archive that the original did not have: " + savedHash.Keys.Count(k => !origHash.ContainsKey(k)));
                OarTestData.Say("objects A " + objectsA + " / B " + objectsB + "; prims A " + partsA + " / B " + partsB + "; tagged prims found again " + after.Count + " of " + before.Count);

                Dictionary<string, int> differ = new Dictionary<string, int>();      // element path: prims whose value differs
                Dictionary<string, int> formatOnly = new Dictionary<string, int>();  // element path: prims whose text differs but the number is the same
                Dictionary<string, int> onlyA = new Dictionary<string, int>();
                Dictionary<string, int> onlyB = new Dictionary<string, int>();
                Dictionary<string, int> itemDiffers = new Dictionary<string, int>();
                Dictionary<string, int> direct = new Dictionary<string, int>();
                Dictionary<string, string> example = new Dictionary<string, string>();
                Dictionary<string, int> serialDelta = new Dictionary<string, int>();
                int partsWithAnyDifference = 0, partsLost = 0;
                foreach (KeyValuePair<string, Record> kv in before)
                {
                    if (!after.TryGetValue(kv.Key, out Record b))
                    {
                        partsLost++;
                        continue;
                    }
                    Record a = kv.Value;
                    bool any = false;
                    if (a.Fields.TryGetValue("InventorySerial", out string sa0) && b.Fields.TryGetValue("InventorySerial", out string sb0) && long.TryParse(sa0, out long na) && long.TryParse(sb0, out long nb))
                        OarLoadTests.Bump(serialDelta, "InventorySerial B minus A = " + (nb - na) + (a.Items.Count == 0 ? " (no inventory items)" : " (has inventory items)"));
                    foreach (string key in a.Fields.Keys.Union(b.Fields.Keys))
                    {
                        bool inA = a.Fields.TryGetValue(key, out string va), inB = b.Fields.TryGetValue(key, out string vb);
                        if (inA && !inB) { OarLoadTests.Bump(onlyA, key); any = true; }
                        else if (!inA && inB) { OarLoadTests.Bump(onlyB, key); any = true; }
                        else if (va != vb)
                        {
                            if (SameNumber(va, vb)) OarLoadTests.Bump(formatOnly, key);
                            else { OarLoadTests.Bump(differ, key); any = true; }
                        }
                    }
                    if (a.Items.Count != b.Items.Count) { OarLoadTests.Bump(direct, "inventory item count differs"); any = true; }
                    else
                    {
                        List<Dictionary<string, string>> sa = a.Items.OrderBy(ItemKey, StringComparer.Ordinal).ToList();
                        List<Dictionary<string, string>> sb = b.Items.OrderBy(ItemKey, StringComparer.Ordinal).ToList();
                        for (int i = 0; i < sa.Count; i++)
                            foreach (string key in sa[i].Keys.Union(sb[i].Keys))
                            {
                                bool inA = sa[i].TryGetValue(key, out string va), inB = sb[i].TryGetValue(key, out string vb);
                                if (inA != inB || (va != vb && !SameNumber(va, vb)))
                                {
                                    OarLoadTests.Bump(itemDiffers, key);
                                    any = true;
                                }
                            }
                    }
                    foreach (string k in a.Phys.Keys.Union(b.Phys.Keys))
                    {
                        a.Phys.TryGetValue(k, out string pa);
                        b.Phys.TryGetValue(k, out string pb);
                        if (pa != pb && !SameNumber(pa ?? "", pb ?? ""))
                        {
                            OarLoadTests.Bump(direct, "physics " + k + " differs");
                            any = true;
                        }
                    }
                    if (a.HasBody != b.HasBody) { OarLoadTests.Bump(direct, "physics body " + (a.HasBody ? "lost" : "gained")); any = true; }
                    if (a.Physical != b.Physical) { OarLoadTests.Bump(direct, "physical flag differs"); any = true; }
                    if (a.TextureIds != b.TextureIds) { OarLoadTests.Bump(direct, "decoded texture ids differ"); any = true; }
                    if (a.Root != b.Root) { OarLoadTests.Bump(direct, "root part differs"); any = true; }
                    if (any) partsWithAnyDifference++;
                }
                OarTestData.Say("prims lost: " + partsLost + "; prims with at least one difference: " + partsWithAnyDifference + " of " + before.Count);
                void SayTable(string title, Dictionary<string, int> t)
                {
                    OarTestData.Say("== " + title + " (element: prims) ==");
                    foreach (KeyValuePair<string, int> kv in t.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal))
                        OarTestData.Say("  " + kv.Key + ": " + kv.Value);
                }
                SayTable("part elements whose value differs", differ);
                SayTable("part elements present only in scene A's XML", onlyA);
                SayTable("part elements present only in scene B's XML", onlyB);
                SayTable("part elements whose text differs but the number is the same", formatOnly);
                SayTable("inventory item elements that differ (matched by type, asset and name)", itemDiffers);
                SayTable("other differences", direct);
                SayTable("InventorySerial change (prims)", serialDelta);
                OarTestData.Say("physics fields compared on " + before.Values.Count(r => r.Phys.Count > 0) + " prims with a body: " + string.Join(", ", before.Values.SelectMany(r => r.Phys.Keys).Distinct().OrderBy(x => x, StringComparer.Ordinal)));
                OarTestData.Say("  values seen (field: distinct values and prims): " + string.Join("; ", before.Values.SelectMany(r => r.Phys).Where(kv => kv.Key.StartsWith("Material.", StringComparison.Ordinal)).GroupBy(kv => kv.Key).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key + ": " + string.Join(", ", g.GroupBy(x => x.Value).OrderByDescending(x => x.Count()).Take(5).Select(x => x.Key + " x" + x.Count())))));
                OarTestData.Say("physics bodies: prims with a body A " + before.Values.Count(r => r.HasBody) + " / B " + after.Values.Count(r => r.HasBody)
                    + "; physical A " + before.Values.Count(r => r.Physical) + " / B " + after.Values.Count(r => r.Physical));
                _ = example;
            }
            finally
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, true);
            }
        }

        private static readonly System.Text.RegularExpressions.Regex Safe = new System.Text.RegularExpressions.Regex(@"^(-?[0-9]+(\.[0-9]+)?([eE][-+]?[0-9]+)?|true|false|None|[A-Za-z]+( [A-Za-z]+){0,5}|[A-Za-z]+(, [A-Za-z]+){0,5})$");
        private static readonly HashSet<string> NotShown = new HashSet<string> { "Name", "Description", "Text", "SitName", "TouchName" };

        /// <summary>
        /// The other half of the comparison: what the load did to the values the archive's own object files hold. Each part of the archive's XML is paired with the loaded part by name, creation date, link
        /// number and scale, and the elements both XML documents have (the archive's and what Halcyon writes of the loaded part) are compared. Where an element's value changed, the pairs are shown only when
        /// the values are numbers or enumeration names, never text.
        /// </summary>
        [TestCaseSource(typeof(OarTestData), nameof(OarTestData.Names))]
        public void WhatTheLoadDidToTheValuesOfTheArchive(string file)
        {
            string path = OarTestData.PathOf(file);
            OarTestData.Say("ARCHIVE " + file);
            List<string> objectXml = OarArchiveEntries.Objects(path);
            List<Record> original = new List<Record>();
            foreach (string xml in objectXml)
            {
                XmlDocument doc = new XmlDocument { XmlResolver = null };
                doc.LoadXml(xml);
                foreach (XmlNode part in doc.GetElementsByTagName("SceneObjectPart"))
                {
                    Record r = new Record();
                    foreach (XmlNode child in part.ChildNodes)
                    {
                        if (child.NodeType != XmlNodeType.Element)
                            continue;
                        if (child.LocalName == "TaskInventory")
                        {
                            foreach (XmlNode item in child.ChildNodes.Cast<XmlNode>().Where(n => n.NodeType == XmlNodeType.Element))
                            {
                                Dictionary<string, string> d = new Dictionary<string, string>();
                                Flatten(item, "Item", d);
                                r.Items.Add(d);
                            }
                        }
                        else
                            Flatten(child, child.LocalName, r.Fields);
                    }
                    original.Add(r);
                }
            }

            using OarScene scene = new OarScene(1000, 1000);
            scene.Load(path, null, out _);
            List<Record> loaded = scene.Groups().SelectMany(g => g.GetParts()).Select(Capture).ToList();
            OarTestData.Say("prims in the archive's XML " + original.Count + "; loaded " + loaded.Count);

            static string Key(Record r)
            {
                r.Fields.TryGetValue("Name", out string name);
                r.Fields.TryGetValue("CreationDate", out string date);
                r.Fields.TryGetValue("LinkNum", out string link);
                string Round(string k) => r.Fields.TryGetValue(k, out string v) && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? Math.Round(d, 2).ToString(System.Globalization.CultureInfo.InvariantCulture) : "?";
                return name + "|" + date + "|" + link + "|" + Round("Scale/X") + "," + Round("Scale/Y") + "," + Round("Scale/Z");
            }

            Dictionary<string, List<Record>> pool = loaded.GroupBy(Key).ToDictionary(g => g.Key, g => g.ToList());
            HashSet<string> byDesign = new HashSet<string> { "UUID", "LocalId", "ParentID", "FolderID", "InventorySerial", "RegionHandle" };
            Dictionary<string, int> changed = new Dictionary<string, int>();
            Dictionary<string, int> same = new Dictionary<string, int>();
            Dictionary<string, int> formatOnly = new Dictionary<string, int>();
            Dictionary<string, Dictionary<string, int>> pairs = new Dictionary<string, Dictionary<string, int>>();
            Dictionary<string, int> originalOnly = new Dictionary<string, int>();
            Dictionary<string, int> loadedOnly = new Dictionary<string, int>();
            Dictionary<string, int> itemChanged = new Dictionary<string, int>();
            int unmatched = 0, matched = 0;
            foreach (Record o in original)
            {
                if (!pool.TryGetValue(Key(o), out List<Record> candidates) || candidates.Count == 0)
                {
                    unmatched++;
                    string Of(string k) => o.Fields.TryGetValue(k, out string v) && Safe.IsMatch(v) ? v : "(text)";
                    OarTestData.Say("  archive prim with no loaded counterpart: link " + Of("LinkNum") + ", base mask " + Of("BaseMask") + ", owner mask " + Of("OwnerMask") + ", group mask " + Of("GroupMask") + ", everyone mask " + Of("EveryoneMask")
                        + ", next owner mask " + Of("NextOwnerMask") + ", flags " + Of("Flags") + ", owner is creator " + (o.Fields.TryGetValue("OwnerID", out string own) && o.Fields.TryGetValue("CreatorID", out string cre) && own == cre)
                        + "; inventory items " + o.Items.Count + ", of them without the copy permission (current) " + o.Items.Count(i => i.TryGetValue("Item/CurrentPermissions", out string cp) && uint.TryParse(cp, out uint cm) && (cm & 0x8000) == 0));
                    continue;
                }
                Record best = candidates.OrderBy(c => o.Fields.Count(kv => c.Fields.TryGetValue(kv.Key, out string v) && v != kv.Value && !SameNumber(v, kv.Value))).First();
                candidates.Remove(best);
                matched++;
                foreach (string key in o.Fields.Keys.Union(best.Fields.Keys))
                {
                    if (byDesign.Contains(key) || key.StartsWith("UUID/", StringComparison.Ordinal) || key.StartsWith("FolderID/", StringComparison.Ordinal))
                        continue;
                    bool inO = o.Fields.TryGetValue(key, out string vo), inL = best.Fields.TryGetValue(key, out string vl);
                    if (inO && !inL) OarLoadTests.Bump(originalOnly, key);
                    else if (!inO && inL) OarLoadTests.Bump(loadedOnly, key);
                    else if (vo == vl) OarLoadTests.Bump(same, key);
                    else if (SameNumber(vo, vl)) OarLoadTests.Bump(formatOnly, key);
                    else
                    {
                        OarLoadTests.Bump(changed, key);
                        string head = key.Split('/')[0];
                        if (!NotShown.Contains(head) && vo.Length <= 40 && vl.Length <= 40 && Safe.IsMatch(vo) && Safe.IsMatch(vl))
                        {
                            if (!pairs.TryGetValue(key, out Dictionary<string, int> pc)) pairs[key] = pc = new Dictionary<string, int>();
                            OarLoadTests.Bump(pc, vo + " -> " + vl);
                        }
                    }
                }
                // inventory items, matched by type, asset and name
                List<Dictionary<string, string>> so = o.Items.OrderBy(ItemKey, StringComparer.Ordinal).ToList();
                List<Dictionary<string, string>> sl = best.Items.OrderBy(ItemKey, StringComparer.Ordinal).ToList();
                if (so.Count != sl.Count) OarLoadTests.Bump(itemChanged, "item count differs");
                else
                    for (int i = 0; i < so.Count; i++)
                        foreach (string key in so[i].Keys.Union(sl[i].Keys))
                        {
                            if (key.Contains("/ItemID") || key.Contains("/OldItemID") || key.Contains("/ParentID") || key.Contains("/ParentPartID"))
                                continue;
                            bool inO = so[i].TryGetValue(key, out string vo), inL = sl[i].TryGetValue(key, out string vl);
                            if (inO != inL)
                                OarLoadTests.Bump(itemChanged, key + (inO ? " (only in the archive)" : " (only in what Halcyon writes)"));
                            else if (vo != vl && !SameNumber(vo, vl))
                                OarLoadTests.Bump(itemChanged, key + (inO && inL && Safe.IsMatch(vo) && Safe.IsMatch(vl) && !key.EndsWith("/Name") && !key.EndsWith("/Description") ? " (" + vo + " -> " + vl + ")" : ""));
                        }
            }
            OarTestData.Say("prims matched " + matched + ", archive prims with no loaded counterpart under the key " + unmatched);
            OarTestData.Say("== elements both documents have: same / numerically same / changed (only elements that ever differ are listed) ==");
            foreach (string key in same.Keys.Union(changed.Keys).Union(formatOnly.Keys).OrderBy(k => k, StringComparer.Ordinal))
            {
                same.TryGetValue(key, out int a); formatOnly.TryGetValue(key, out int f); changed.TryGetValue(key, out int c);
                if (c > 0 || f > 0)
                    OarTestData.Say("  " + key + ": " + a + " / " + f + " / " + c);
            }
            OarTestData.Say("  elements that never changed: " + same.Keys.Count(k => !changed.ContainsKey(k) && !formatOnly.ContainsKey(k)));
            foreach (KeyValuePair<string, Dictionary<string, int>> kv in pairs.OrderBy(k => k.Key, StringComparer.Ordinal))
                OarTestData.Say("  changed " + kv.Key + ": " + string.Join("; ", kv.Value.OrderByDescending(v => v.Value).Take(8).Select(v => v.Key + " x" + v.Value)));
            OarTestData.Say("== in the archive's XML only (not in what Halcyon writes) ==");
            foreach (KeyValuePair<string, int> kv in originalOnly.OrderBy(k => k.Key, StringComparer.Ordinal)) OarTestData.Say("  " + kv.Key + ": " + kv.Value);
            OarTestData.Say("== in what Halcyon writes only ==");
            foreach (KeyValuePair<string, int> kv in loadedOnly.OrderBy(k => k.Key, StringComparer.Ordinal)) OarTestData.Say("  " + kv.Key + ": " + kv.Value);
            OarTestData.Say("== inventory item elements that changed in the load ==");
            foreach (KeyValuePair<string, int> kv in itemChanged.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal)) OarTestData.Say("  " + kv.Key + ": " + kv.Value);
        }
    }
}
