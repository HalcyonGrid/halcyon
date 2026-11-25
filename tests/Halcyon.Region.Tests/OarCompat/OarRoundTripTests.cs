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

        [Test]
        public async System.Threading.Tasks.Task RoundTripTheOpenSimArchive()
        {
            string path = OarTestData.PathOf(OarTestData.OpenSimArchive);
            string dir = Path.Combine(Path.GetTempPath(), "halcyon-oar-roundtrip-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string saved = Path.Combine(dir, "saved.oar");
            try
            {
                List<OarAssetEntry> original = OarArchiveEntries.Assets(path, null, null);
                Dictionary<string, Record> before = new Dictionary<string, Record>();
                int objectsA, partsA;
                using (OarScene a = new OarScene(1000, 1000))
                {
                    ArchiveLoadResult loadA = a.Archiver.LoadArchive(path, false, false, null, CancellationToken.None, () => true, null, ArchiveLimits.Default);
                    OarTestData.Say("scene A load: " + loadA);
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
                Dictionary<string, Record> after = new Dictionary<string, Record>();
                int objectsB, partsB;
                using (OarScene b = new OarScene(1000, 1000))
                {
                    ArchiveLoadResult loadB;
                    using (LogCapture log = new LogCapture())
                    {
                        Stopwatch load = Stopwatch.StartNew();
                        loadB = b.Archiver.LoadArchive(saved, false, false, null, CancellationToken.None, () => true, null, ArchiveLimits.Default);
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
                    partsB = partsOfB.Count;
                }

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
        [Test]
        public void WhatTheLoadDidToTheValuesOfTheArchive()
        {
            string path = OarTestData.PathOf(OarTestData.OpenSimArchive);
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
            scene.Archiver.LoadArchive(path, false, false, null, CancellationToken.None, () => true, null, ArchiveLimits.Default);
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
