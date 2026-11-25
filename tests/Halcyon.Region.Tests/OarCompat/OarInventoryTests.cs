using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Serialization;
using Halcyon.Framework;
using Halcyon.Framework.Serialization;
using Halcyon.Framework.Serialization.External;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.Region.Tests.OarCompat
{
    /// <summary>
    /// Brief 86 item 1: what is in an OpenSim archive, counted without loading it into a scene. The object files are read as XML (the element histogram) and then run through the
    /// object reader alone (<see cref="SceneObjectSerializer.FromXml2Format"/>), with the part serializer's unknown-element and unknown-attribute events listened to: what it raises is what
    /// Halcyon's reader never reads. Report only: counts, element and attribute names, numeric values. Explicit: the archive is outside the repository (<see cref="OarTestData.Variable"/>).
    /// </summary>
    [TestFixture]
    [Explicit("Reads a real archive from the folder named by HALCYON_TEST_DATA")]
    [Category("OarCompat")]
    public class OarInventoryTests
    {
        private static readonly Regex NumberOrBool = new Regex(@"^(-?[0-9]+(\.[0-9]+)?|true|false|True|False)$", RegexOptions.Compiled);

        private sealed class PathStat
        {
            public int Occurrences;
            public int Objects;
            public int LastObject = -1;
            public readonly Dictionary<string, int> Values = new Dictionary<string, int>();
            public bool NonNumericValues;
            public readonly Dictionary<string, int> Words = new Dictionary<string, int>();
            public int Texts;
        }

        private static void Count(Dictionary<string, PathStat> table, string key, int obj, string value)
        {
            if (!table.TryGetValue(key, out PathStat stat))
                table[key] = stat = new PathStat();
            stat.Occurrences++;
            if (stat.LastObject != obj)
            {
                stat.Objects++;
                stat.LastObject = obj;
            }
            if (value != null)
            {
                stat.Texts++;
                if (NumberOrBool.IsMatch(value))
                {
                    stat.Values.TryGetValue(value, out int n);
                    stat.Values[value] = n + 1;
                }
                else if (value.Length > 0)
                    stat.NonNumericValues = true;
            }
        }

        private static void Walk(string xml, int obj, Dictionary<string, PathStat> elements, Dictionary<string, PathStat> attributes)
        {
            using XmlReader reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            List<string> stack = new List<string>();
            string partRelative = null;
            int partDepth = -1;
            // Leaf text of the element being read.
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        {
                            string name = reader.LocalName;
                            bool empty = reader.IsEmptyElement;
                            stack.Add(name);
                            if (name == "SceneObjectPart" && partDepth < 0)
                                partDepth = stack.Count - 1;
                            string key = partDepth >= 0 ? string.Join("/", stack.Skip(partDepth)) : string.Join("/", stack);
                            partRelative = key;
                            if (reader.HasAttributes)
                            {
                                while (reader.MoveToNextAttribute())
                                    Count(attributes, key + "@" + reader.Name, obj, reader.Value);
                                reader.MoveToElement();
                            }
                            if (empty)
                            {
                                Count(elements, key, obj, "");
                                stack.RemoveAt(stack.Count - 1);
                                if (partDepth >= 0 && stack.Count == partDepth)
                                    partDepth = -1;
                            }
                            else
                                Count(elements, key, obj, null);
                            break;
                        }
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                        {
                            string key = partDepth >= 0 ? string.Join("/", stack.Skip(partDepth)) : string.Join("/", stack);
                            if (elements.TryGetValue(key, out PathStat stat))
                            {
                                stat.Texts++;
                                string v = reader.Value.Trim();
                                if (NumberOrBool.IsMatch(v))
                                {
                                    stat.Values.TryGetValue(v, out int n);
                                    stat.Values[v] = n + 1;
                                }
                                else if (v.Length > 0)
                                {
                                    stat.NonNumericValues = true;
                                    if (Regex.IsMatch(v, @"^[A-Za-z]{1,30}$") && (key.EndsWith("PreferredPhysicsShape") || key.EndsWith("PhysicsShapeType") || key.EndsWith("/Flags") || key.EndsWith("ProfileShape") || key.EndsWith("HollowShape")))
                                    {
                                        stat.Words.TryGetValue(v, out int w);
                                        stat.Words[v] = w + 1;
                                    }
                                }
                            }
                            break;
                        }
                    case XmlNodeType.EndElement:
                        stack.RemoveAt(stack.Count - 1);
                        if (partDepth >= 0 && stack.Count == partDepth)
                            partDepth = -1;
                        break;
                }
            }
            _ = partRelative;
        }

        private static void Report(string title, Dictionary<string, PathStat> table, int objects)
        {
            OarTestData.Say("");
            OarTestData.Say("== " + title + " (path: occurrences, objects containing it; numeric values with counts when few) ==");
            foreach (KeyValuePair<string, PathStat> kv in table.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                string values = "";
                if (kv.Value.Values.Count > 0 && kv.Value.Values.Count <= 12)
                    values = " values{" + string.Join(", ", kv.Value.Values.OrderByDescending(v => v.Value).Select(v => v.Key + "=" + v.Value)) + "}" + (kv.Value.NonNumericValues ? "+other" : "");
                else if (kv.Value.Values.Count > 12)
                    values = " (" + kv.Value.Values.Count + " distinct numeric values" + (kv.Value.NonNumericValues ? ", others text" : "") + ")";
                if (kv.Value.Words.Count > 0 && kv.Value.Words.Count <= 12)
                    values += " words{" + string.Join(", ", kv.Value.Words.OrderByDescending(v => v.Value).Select(v => v.Key + "=" + v.Value)) + "}";
                OarTestData.Say("  " + kv.Key + ": " + kv.Value.Occurrences + ", " + kv.Value.Objects + (kv.Value.Objects == objects ? " (all)" : "") + values);
            }
        }

        private static void Bump(Dictionary<string, int> table, string key)
        {
            table.TryGetValue(key, out int n);
            table[key] = n + 1;
        }

        private static void SayTable(string title, Dictionary<string, int> table)
        {
            OarTestData.Say("== " + title + " ==");
            foreach (KeyValuePair<string, int> kv in table.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal))
                OarTestData.Say("  " + kv.Key + ": " + kv.Value);
        }

        /// <summary>Counts of what the element histogram cannot show: enumeration names, text and colour, the extra-parameter blocks against the flat elements, link set sizes. Numbers and enumeration names only.</summary>
        private static void ReportPartDetails(List<string> objectXml)
        {
            Dictionary<string, int> flags = new Dictionary<string, int>();
            Dictionary<string, int> profileShape = new Dictionary<string, int>();
            Dictionary<string, int> hollowShape = new Dictionary<string, int>();
            Dictionary<string, int> blocks = new Dictionary<string, int>();
            Dictionary<string, int> blockVersusFlat = new Dictionary<string, int>();
            Dictionary<string, int> textColor = new Dictionary<string, int>();
            Dictionary<string, int> sizes = new Dictionary<string, int>();
            Dictionary<string, int> misc = new Dictionary<string, int>();
            Regex enumNames = new Regex(@"^[A-Za-z ,]{1,100}$");
            foreach (string xml in objectXml)
            {
                XmlDocument doc = new XmlDocument { XmlResolver = null };
                doc.LoadXml(xml);
                XmlNodeList parts = doc.GetElementsByTagName("SceneObjectPart");
                Bump(sizes, parts.Count.ToString());
                foreach (XmlNode part in parts)
                {
                    string Text(string path) => part.SelectSingleNode(path)?.InnerText ?? "";
                    string f = Text("Flags");
                    Bump(flags, enumNames.IsMatch(f) ? f : "(not enumeration names)");
                    Bump(profileShape, Text("Shape/ProfileShape"));
                    Bump(hollowShape, Text("Shape/HollowShape"));

                    bool hasText = Text("Text").Length > 0;
                    if (hasText)
                    {
                        Bump(misc, "parts with floating text");
                        Bump(textColor, "R" + Text("Color/R") + " G" + Text("Color/G") + " B" + Text("Color/B") + " A" + Text("Color/A"));
                    }
                    if (Text("ParticleSystem").Length > 0) Bump(misc, "parts with a particle system");
                    if (Text("TextureAnimation").Length > 0) Bump(misc, "parts with a texture animation");
                    if (Text("Shape/SculptData").Length > 0) Bump(misc, "parts with sculpt data bytes");
                    if (Text("Description").Length > 0) Bump(misc, "parts with a description");
                    if (Text("SitName").Length > 0) Bump(misc, "parts with a sit name");
                    if (Text("TouchName").Length > 0) Bump(misc, "parts with a touch name");
                    if (Text("SitTargetPosition/X") == Text("SitTargetPositionLL/X") && Text("SitTargetPosition/Y") == Text("SitTargetPositionLL/Y") && Text("SitTargetPosition/Z") == Text("SitTargetPositionLL/Z")
                        && Text("SitTargetOrientation/W") == Text("SitTargetOrientationLL/W") && Text("SitTargetOrientation/X") == Text("SitTargetOrientationLL/X")
                        && Text("SitTargetOrientation/Y") == Text("SitTargetOrientationLL/Y") && Text("SitTargetOrientation/Z") == Text("SitTargetOrientationLL/Z"))
                        Bump(misc, "parts whose sit target equals its LL sit target");
                    else
                        Bump(misc, "parts whose sit target differs from its LL sit target");

                    // The extra-parameter blocks against the flat elements Halcyon reads instead.
                    string eb = Text("Shape/ExtraParams");
                    bool flexi = false, light = false, sculpt = false, projection = false;
                    if (eb.Length > 0)
                    {
                        byte[] bytes = Convert.FromBase64String(eb);
                        int i = 1;
                        for (int n = 0; n < bytes[0] && i + 6 <= bytes.Length; n++)
                        {
                            ushort type = (ushort)(bytes[i] | (bytes[i + 1] << 8));
                            int size = BitConverter.ToInt32(bytes, i + 2);
                            i += 6 + size;
                            Bump(blocks, "0x" + type.ToString("X2"));
                            if (type == 0x10) flexi = true;
                            else if (type == 0x20) light = true;
                            else if (type == 0x30) sculpt = true;
                            else if (type == 0x40) projection = true;
                        }
                    }
                    else
                        Bump(blocks, "(empty)");
                    bool flatFlexi = Text("Shape/FlexiEntry") == "true", flatLight = Text("Shape/LightEntry") == "true", flatSculpt = Text("Shape/SculptEntry") == "true";
                    Bump(blockVersusFlat, "flexi block " + flexi + " / flat " + flatFlexi);
                    Bump(blockVersusFlat, "light block " + light + " / flat " + flatLight);
                    Bump(blockVersusFlat, "sculpt block " + sculpt + " / flat " + flatSculpt);
                    Bump(blockVersusFlat, "projection block " + projection + " / flat element present " + (part.SelectSingleNode("Shape/ProjectionEntry") != null));
                }
            }

            SayTable("link set sizes (parts per object: objects)", sizes);
            SayTable("part Flags (enumeration names)", flags);
            SayTable("ProfileShape", profileShape);
            SayTable("HollowShape", hollowShape);
            SayTable("parts with ...", misc);
            SayTable("floating text colour values on parts that have text (the unread Color element)", textColor);
            SayTable("extra-parameter block types in the bytes", blocks);
            SayTable("extra-parameter block against the flat element Halcyon reads", blockVersusFlat);
        }

        [TestCaseSource(typeof(OarTestData), nameof(OarTestData.Names))]
        public void InventoryOfTheArchive(string file)
        {
            string path = OarTestData.PathOf(file);
            OarTestData.Say("ARCHIVE " + file);
            Dictionary<string, int> folders = new Dictionary<string, int>();
            Dictionary<string, int> assetKinds = new Dictionary<string, int>();
            Dictionary<string, PathStat> elements = new Dictionary<string, PathStat>();
            Dictionary<string, PathStat> attributes = new Dictionary<string, PathStat>();
            Dictionary<string, PathStat> parcelElements = new Dictionary<string, PathStat>();
            Dictionary<string, PathStat> settingsElements = new Dictionary<string, PathStat>();
            Dictionary<string, PathStat> controlElements = new Dictionary<string, PathStat>();
            List<string> objectXml = new List<string>();
            long objectBytes = 0, assetBytes = 0;
            int terrainBytes = 0;
            string terrainFolderEntry = null;
            int parcelCount = 0, settingsCount = 0, obj = 0;
            string controlXml = null;
            byte[] settingsBytes = null;

            using (Stream gz = new GZipStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), CompressionMode.Decompress))
            {
                TarArchiveReader tar = new TarArchiveReader(gz) { MaxEntryBytes = 512L * 1024 * 1024, MaxTotalBytes = 4L * 1024 * 1024 * 1024 };
                string name;
                TarArchiveReader.TarEntryType type;
                byte[] data;
                while ((data = tar.ReadEntry(out name, out type)) != null)
                {
                    if (type == TarArchiveReader.TarEntryType.TYPE_DIRECTORY)
                        continue;
                    string folder = name.Contains('/') ? name.Substring(0, name.IndexOf('/') + 1) : "(root)";
                    folders.TryGetValue(folder, out int f);
                    folders[folder] = f + 1;
                    if (folder == ArchiveConstants.OBJECTS_PATH)
                    {
                        string xml = Encoding.UTF8.GetString(data);
                        objectXml.Add(xml);
                        objectBytes += data.Length;
                        Walk(xml, obj++, elements, attributes);
                    }
                    else if (folder == ArchiveConstants.ASSETS_PATH)
                    {
                        assetBytes += data.Length;
                        string rest = name.Substring(folder.Length);
                        int i = rest.LastIndexOf('_');
                        string ext = i < 0 ? "(no extension)" : rest.Substring(i);
                        assetKinds.TryGetValue(ext, out int a);
                        assetKinds[ext] = a + 1;
                    }
                    else if (folder == "landdata/")
                    {
                        parcelCount++;
                        Walk(Encoding.UTF8.GetString(data), parcelCount, parcelElements, new Dictionary<string, PathStat>());
                    }
                    else if (folder == ArchiveConstants.TERRAINS_PATH)
                    {
                        terrainBytes = data.Length;
                        terrainFolderEntry = Path.GetExtension(name);
                    }
                    else if (folder == ArchiveConstants.SETTINGS_PATH)
                    {
                        settingsCount++;
                        settingsBytes = data;
                        Walk(Encoding.UTF8.GetString(data), settingsCount, settingsElements, new Dictionary<string, PathStat>());
                    }
                    else if (name == ArchiveConstants.CONTROL_FILE_PATH)
                    {
                        controlXml = Encoding.UTF8.GetString(data);
                        Walk(controlXml, 1, controlElements, new Dictionary<string, PathStat>());
                    }
                }
            }

            OarTestData.Say("== entries by folder ==");
            foreach (KeyValuePair<string, int> kv in folders.OrderBy(k => k.Key))
                OarTestData.Say("  " + kv.Key + ": " + kv.Value);
            OarTestData.Say("object entry bytes: " + objectBytes + "; asset entry bytes: " + assetBytes);
            OarTestData.Say("== assets by entry-name suffix ==");
            foreach (KeyValuePair<string, int> kv in assetKinds.OrderByDescending(k => k.Value))
                OarTestData.Say("  " + kv.Key + ": " + kv.Value);

            Report("control file (archive.xml)", controlElements, 1);
            if (controlXml != null)
            {
                XmlDocument control = new XmlDocument { XmlResolver = null };
                control.LoadXml(controlXml);
                foreach (XmlAttribute a in control.DocumentElement.Attributes)
                    OarTestData.Say("  control attribute " + a.Name + " = " + a.Value);
            }

            OarTestData.Say("terrain: " + terrainBytes + " bytes, entry extension " + terrainFolderEntry + (terrainBytes % 4 == 0 && Math.Sqrt(terrainBytes / 4) % 1 == 0 ? ", " + (int)Math.Sqrt(terrainBytes / 4) + " x " + (int)Math.Sqrt(terrainBytes / 4) + " floats (r32)" : ""));
            Report("settings elements", settingsElements, settingsCount);
            Report("parcel (landdata) elements", parcelElements, parcelCount);
            Report("object XML paths (SceneObjectPart relative; groups by full path)", elements, obj);
            Report("object XML attributes", attributes, obj);

            // The reader's side: run every object through the object reader alone and listen to the part serializer's unknown-node events.
            FieldInfo field = typeof(SceneObjectPart).GetField("serializer", BindingFlags.NonPublic | BindingFlags.Static);
            XmlSerializer serializer = (XmlSerializer)field.GetValue(null);
            Dictionary<string, int> unknownElements = new Dictionary<string, int>();
            Dictionary<string, int> unknownAttributes = new Dictionary<string, int>();
            XmlElementEventHandler onElement = (s, e) =>
            {
                string key = e.ObjectBeingDeserialized?.GetType().Name + "/" + e.Element.Name;
                unknownElements.TryGetValue(key, out int n);
                unknownElements[key] = n + 1;
            };
            XmlAttributeEventHandler onAttribute = (s, e) =>
            {
                string key = e.ObjectBeingDeserialized?.GetType().Name + "@" + e.Attr.Name;
                unknownAttributes.TryGetValue(key, out int n);
                unknownAttributes[key] = n + 1;
            };
            int parsed = 0, notParsed = 0, parts = 0;
            Dictionary<string, int> failures = new Dictionary<string, int>();
            serializer.UnknownElement += onElement;
            serializer.UnknownAttribute += onAttribute;
            using (LogCapture log = new LogCapture())
            {
                try
                {
                    foreach (string xml in objectXml)
                    {
                        SceneObjectGroup group = SceneObjectSerializer.FromXml2Format(xml);
                        if (group == null)
                            notParsed++;
                        else
                        {
                            parsed++;
                            parts += group.GetParts().Count;
                        }
                    }
                }
                finally
                {
                    serializer.UnknownElement -= onElement;
                    serializer.UnknownAttribute -= onAttribute;
                }
                foreach (log4net.Core.LoggingEvent e in log.Events.Where(e => e.Level >= log4net.Core.Level.Warn))
                {
                    string key = e.Level + ": " + Regex.Replace((e.RenderedMessage ?? "").Split('\n')[0], @"[0-9a-fA-F]{8}-[0-9a-fA-F-]{27}", "<uuid>");
                    failures.TryGetValue(key, out int n);
                    failures[key] = n + 1;
                }
            }

            OarTestData.Say("");
            OarTestData.Say("objects read by the object reader alone: " + parsed + ", not read: " + notParsed + ", parts in those: " + parts);
            foreach (KeyValuePair<string, int> kv in failures.OrderByDescending(k => k.Value))
                OarTestData.Say("  log " + kv.Key + " x" + kv.Value);
            OarTestData.Say("== elements the part reader never reads (type/element: occurrences) ==");
            foreach (KeyValuePair<string, int> kv in unknownElements.OrderBy(k => k.Key, StringComparer.Ordinal))
                OarTestData.Say("  " + kv.Key + ": " + kv.Value);
            OarTestData.Say("== attributes the part reader never reads (type@attribute: occurrences) ==");
            foreach (KeyValuePair<string, int> kv in unknownAttributes.OrderBy(k => k.Key, StringComparer.Ordinal))
                OarTestData.Say("  " + kv.Key + ": " + kv.Value);

            ReportPartDetails(objectXml);

            if (settingsBytes != null)
            {
                try
                {
                    RegionSettings settings = RegionSettingsSerializer.Deserialize(settingsBytes);
                    OarTestData.Say("region settings read: water height " + settings.WaterHeight + ", agent limit " + settings.AgentLimit + ", fixed sun " + settings.FixedSun + ", use estate sun " + settings.UseEstateSun);
                }
                catch (Exception e)
                {
                    OarTestData.Say("region settings: reader threw " + e.GetType().Name);
                }
            }
        }
    }
}
