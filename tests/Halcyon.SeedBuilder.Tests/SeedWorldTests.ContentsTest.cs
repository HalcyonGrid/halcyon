using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>
    /// The contents test box next to the welcome sign in region A (the owner's request of 2026-11-19, for GitHub issue 71, "Prim contents stop at 26 items in Firestorm"): one object whose task inventory holds
    /// 100 items of mixed kinds, with ordered names, so that a viewer that lists fewer shows where the list stops.
    /// </summary>
    public sealed partial class SeedWorldTests
    {
        private const string ContentsTestHover = "Contents test: 100 items\nOpen Contents (Edit > Content tab): all 100 items should list (bug: the list used to stop at 26)";

        private static SceneObjectGroup ContentsBox()
        {
            return Find(A, "Contents test: 100 items");
        }

        private static TaskInventoryItem[] ContentsItems(SceneObjectGroup box = null)
        {
            return (box ?? ContentsBox()).RootPart.TaskInventory.Values.OrderBy(i => i.Name, StringComparer.Ordinal).ToArray();
        }

        [Test]
        public void TheContentsTestBoxIsInRegionAOnlyWithTheOwnersHoverTextAndTheDocumentedName()
        {
            SceneObjectGroup box = ContentsBox();

            Assert.That(box.RootPart.Text, Is.EqualTo(ContentsTestHover));
            Assert.That(box.RootPart.Text.Length, Is.LessThanOrEqualTo(254), "hover text is cut at 254 characters");
            Assert.That(B.Objects.Any(o => o.RootPart.Name == box.RootPart.Name), Is.False, "one box, in region A");
            Assert.That(box.GetParts().Count, Is.EqualTo(1));
            Assert.That(box.RootPart.OwnerID, Is.EqualTo(SeedIdsTestAccount));
            Assert.That(box.RootPart.CreatorID, Is.EqualTo(SeedIdsTestAccount));
        }

        [Test]
        public void TheContentsTestBoxStandsNextToTheWelcomeSignOnTheGroundInsideTheRegionClearOfEveryOtherObject()
        {
            SceneObjectGroup box = ContentsBox();
            SceneObjectGroup sign = Find(A, "Welcome sign");
            Vector3 at = box.RootPart.GroupPosition;

            Assert.That(Vector3.Distance(at, sign.RootPart.GroupPosition), Is.LessThanOrEqualTo(12f), "next to the welcome sign");
            Assert.That(at.X, Is.InRange(1f, 254f));
            Assert.That(at.Y, Is.InRange(1f, 254f));
            Assert.That(box.RootPart.Scale.X, Is.InRange(0.5f, 2f), "a box one can click");

            float[] mine = Box(box.RootPart);
            double ground = TerrainModel.HeightAt(A.Column, at.X, at.Y);
            Assert.That(mine[2], Is.EqualTo(ground).Within(0.001), "standing on the ground");

            // A metre of clearance all round, so that it can be clicked and its text read without a station in the way: no overlap with another object grown by a metre.
            foreach (SceneObjectPart other in Parts(A).Where(p => p.UUID != box.RootPart.UUID))
            {
                float[] theirs = SweptBox(other);
                float[] grown = { theirs[0] - 1f, theirs[1] - 1f, theirs[2] - 1f, theirs[3] + 1f, theirs[4] + 1f, theirs[5] + 1f };
                Assert.That(Overlap(mine, grown), Is.False, "the contents test box is within a metre of " + other.Name);
            }

            // And not on the border path (y 126 to 130) or the landing point.
            Assert.That(Math.Abs(at.Y - SeedWorld.PathY), Is.GreaterThan(4f));
            Assert.That(Vector3.Distance(new Vector3(at.X, at.Y, 0), new Vector3(SeedWorld.Landing.X, SeedWorld.Landing.Y, 0)), Is.GreaterThan(4f));
        }

        [Test]
        public void TheContentsTestBoxHoldsExactlyOneHundredItemsWithUniqueOrderedNamesAndIdentifiers()
        {
            SceneObjectGroup box = ContentsBox();
            TaskInventoryItem[] items = ContentsItems(box);

            Assert.That(items, Has.Length.EqualTo(100));
            Assert.That(box.RootPart.TaskInventory.Count, Is.EqualTo(100));

            // "Item 001 ..." to "Item 100 ...": sorted by name they are in the order of their numbers, so a missing tail is the numbers that are missing.
            for (int i = 0; i < 100; i++)
                Assert.That(items[i].Name, Does.StartWith("Item " + (i + 1).ToString("000") + " "), "item " + (i + 1));

            Assert.That(items.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count(), Is.EqualTo(100), "unique names");
            Assert.That(items.Select(i => i.ItemID).Distinct().Count(), Is.EqualTo(100), "unique identifiers");
            Assert.That(items.Select(i => i.ItemID), Does.Not.Contain(UUID.Zero));
            Assert.That(items.Select(i => i.Name), Has.All.Matches<string>(n => n.Length <= 63), "a name is at most 63 characters, what a viewer allows");
            Assert.That(items, Has.All.Matches<TaskInventoryItem>(i => i.OwnerID == SeedIdsTestAccount && i.CreatorID == SeedIdsTestAccount && i.ParentPartID == box.RootPart.UUID));
        }

        [Test]
        public void TheContentsTestItemsAreMixedKindsAndEachNameSaysItsKind()
        {
            TaskInventoryItem[] items = ContentsItems();
            Dictionary<string, AssetType> kinds = new Dictionary<string, AssetType>
            {
                ["notecard"] = AssetType.Notecard, ["script"] = AssetType.LSLText, ["texture"] = AssetType.Texture, ["sound"] = AssetType.Sound,
                ["animation"] = AssetType.Animation, ["gesture"] = AssetType.Gesture, ["object"] = AssetType.Object,
            };

            foreach (TaskInventoryItem item in items)
            {
                string kind = Regex.Match(item.Name, @"^Item \d{3} (?<kind>[a-z]+)").Groups["kind"].Value;
                Assert.That(kinds.ContainsKey(kind), Is.True, item.Name);
                Assert.That(item.Type, Is.EqualTo((int)kinds[kind]), item.Name);
            }

            Assert.That(items.Count(i => i.Type == (int)AssetType.Notecard), Is.GreaterThanOrEqualTo(60), "mostly notecards: cheap text");
            foreach (AssetType other in kinds.Values.Where(k => k != AssetType.Notecard))
                Assert.That(items.Count(i => i.Type == (int)other), Is.GreaterThanOrEqualTo(2), other.ToString());
            Assert.That(items.Count(i => i.Type == (int)AssetType.LSLText), Is.GreaterThanOrEqualTo(3));

            Assert.That(items.Where(i => i.Type == (int)AssetType.LSLText).Select(i => i.InvType), Has.All.EqualTo((int)InventoryType.LSL));
            Assert.That(items.Where(i => i.Type == (int)AssetType.Sound).Select(i => i.InvType), Has.All.EqualTo((int)InventoryType.Sound));
            Assert.That(items.Where(i => i.Type == (int)AssetType.Animation).Select(i => i.InvType), Has.All.EqualTo((int)InventoryType.Animation));
            Assert.That(items.Where(i => i.Type == (int)AssetType.Gesture).Select(i => i.InvType), Has.All.EqualTo((int)InventoryType.Gesture));
            Assert.That(items.Where(i => i.Type == (int)AssetType.Texture).Select(i => i.InvType), Has.All.EqualTo((int)InventoryType.Texture));
        }

        [Test]
        public void TheContentsTestItemsHaveNoCopyNoModifyAndNoTransferVariantsAndALongNameAndAnAccentedOne()
        {
            TaskInventoryItem[] items = ContentsItems();
            uint copy = (uint)PermissionMask.Copy, modify = (uint)PermissionMask.Modify, transfer = (uint)PermissionMask.Transfer;

            Assert.That(items.Count(i => (i.CurrentPermissions & copy) == 0 && (i.CurrentPermissions & modify) != 0 && (i.CurrentPermissions & transfer) != 0), Is.GreaterThanOrEqualTo(3), "no copy");
            Assert.That(items.Count(i => (i.CurrentPermissions & modify) == 0 && (i.CurrentPermissions & copy) != 0 && (i.CurrentPermissions & transfer) != 0), Is.GreaterThanOrEqualTo(3), "no modify");
            Assert.That(items.Count(i => (i.CurrentPermissions & transfer) == 0 && (i.CurrentPermissions & copy) != 0 && (i.CurrentPermissions & modify) != 0), Is.GreaterThanOrEqualTo(3), "no transfer");
            Assert.That(items.Count(i => (i.CurrentPermissions & (copy | modify | transfer)) == (copy | modify | transfer)), Is.GreaterThanOrEqualTo(50), "most have every permission");
            foreach (TaskInventoryItem item in items)
            {
                Assert.That(item.BasePermissions & item.CurrentPermissions, Is.EqualTo(item.CurrentPermissions), item.Name + ": the base mask holds the owner's");
                Assert.That(item.CurrentPermissions & (uint)PermissionMask.Move, Is.Not.Zero, item.Name);
            }

            // The names say it, so that the tester can check what the viewer shows in the Contents' properties.
            Assert.That(items.Where(i => (i.CurrentPermissions & copy) == 0).Select(i => i.Name), Has.All.Contain("no copy"));
            Assert.That(items.Where(i => (i.CurrentPermissions & modify) == 0).Select(i => i.Name), Has.All.Contain("no mod"));
            Assert.That(items.Where(i => (i.CurrentPermissions & transfer) == 0).Select(i => i.Name), Has.All.Contain("no transfer"));

            // A name at the viewer's limit, and names with spaces and accents (UTF-8 in the XML, and in the Xfer file).
            Assert.That(items.Count(i => i.Name.Length == 63), Is.GreaterThanOrEqualTo(1), "a name of 63 characters");
            Assert.That(items.Count(i => i.Name.Any(c => c > 127)), Is.GreaterThanOrEqualTo(1), "a name with accents");
            Assert.That(items.Count(i => i.Name.Count(c => c == ' ') >= 6), Is.GreaterThanOrEqualTo(1), "a name with many spaces");
            Assert.That(items.Where(i => i.Name.Any(c => c > 127)).Select(i => Encoding.UTF8.GetByteCount(i.Name)), Has.All.LessThanOrEqualTo(63), "an accented name is within 63 bytes too");
        }

        [Test]
        public void EveryContentsTestItemsAssetIsInTheArchiveOrIsADefaultAssetOfTheGridAndTheListHereMatchesTheAssetSets()
        {
            Dictionary<string, byte[]> archive = ReadArchive(Oar(A));
            TaskInventoryItem[] items = ContentsItems();
            Assert.That(items.Select(i => i.AssetID), Does.Not.Contain(UUID.Zero));

            // The default assets the box uses are in the asset sets of the grid, with the same name and type.
            Dictionary<UUID, (string name, int type)> inTheSets = new Dictionary<UUID, (string, int)>();
            foreach (string file in Directory.GetFiles(Path.Combine(s_root, "bin", "assets"), "*.xml", SearchOption.AllDirectories))
            {
                foreach (XElement section in XDocument.Load(file).Descendants("Section"))
                {
                    Dictionary<string, string> keys = section.Elements("Key").ToDictionary(k => (string)k.Attribute("Name"), k => (string)k.Attribute("Value"), StringComparer.Ordinal);
                    if (keys.ContainsKey("assetID") && keys.ContainsKey("name") && keys.ContainsKey("assetType"))
                        inTheSets[new UUID(keys["assetID"])] = (keys["name"], int.Parse(keys["assetType"]));
                }
            }

            foreach (KeyValuePair<UUID, string> asset in ContentsTest.DefaultAssetNames)
                Assert.That(inTheSets.ContainsKey(asset.Key), Is.True, asset.Value + " " + asset.Key + " is not in bin/assets");
            foreach (TaskInventoryItem item in items)
            {
                bool carried = A.Assets.Any(a => a.Id == item.AssetID && (int)a.Type == item.Type);
                bool isDefault = ContentsTest.DefaultAssetNames.ContainsKey(item.AssetID) || DefaultTextures.Names.ContainsKey(item.AssetID);
                Assert.That(carried || isDefault, Is.True, item.Name + " uses an asset the archive does not carry and the grid does not have");
                if (isDefault && inTheSets.TryGetValue(item.AssetID, out (string name, int type) found))
                    Assert.That(found.type, Is.EqualTo(item.Type), item.Name);
                if (carried)
                    Assert.That(archive.Keys.Any(k => k.StartsWith("assets/" + item.AssetID, StringComparison.Ordinal)), Is.True, item.Name + " is not in the archive");
            }

            // Nothing large: a notecard, a script and two small objects are all the archive gains.
            Assert.That(A.Assets.Where(a => items.Any(i => i.AssetID == a.Id)).Sum(a => (long)a.Data.Length), Is.LessThan(20_000));
        }

        [Test]
        public void TheContentsTestBoxIsInTheManifestWithItsItemCount()
        {
            JsonElement manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(s_output, "manifest.json"))).RootElement;
            JsonElement[] regions = manifest.GetProperty("regions").EnumerateArray().ToArray();

            JsonElement a = regions.Single(r => r.GetProperty("name").GetString() == "Test Region A").GetProperty("contentsTest");
            Assert.That(a.GetProperty("name").GetString(), Is.EqualTo("Contents test: 100 items"));
            Assert.That(a.GetProperty("items").GetInt32(), Is.EqualTo(100));
            Assert.That(a.GetProperty("text").GetString(), Is.EqualTo(ContentsTestHover));
            Assert.That(a.GetProperty("x").GetSingle(), Is.EqualTo(ContentsBox().RootPart.GroupPosition.X).Within(0.001));
            Assert.That(a.GetProperty("y").GetSingle(), Is.EqualTo(ContentsBox().RootPart.GroupPosition.Y).Within(0.001));

            Assert.That(regions.Single(r => r.GetProperty("name").GetString() == "Test Region B").GetProperty("contentsTest").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        [Test]
        public void TheContentsTestScriptAndNotecardAreReadableFilesOfTheContentDirectory()
        {
            Assert.That(s_content.ScriptNames(), Does.Contain("contents-test"));
            Assert.That(Encoding.UTF8.GetString(s_content.Script("contents-test")), Does.Contain("default"));
            Assert.That(s_content.Notecard("contents-test"), Does.Contain("Contents test"));
        }

        // ---- through a region ----------------------------------------------------------------------------------

        private sealed class CapturingXfer : IXfer
        {
            public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();

            public bool AddNewFile(string fileName, byte[] data)
            {
                Files[fileName] = data;
                return true;
            }
        }

        [Test]
        public void TheLoadedRegionKeepsAllHundredItemsAndTellsAViewerAboutAllOfThemOnBothPaths()
        {
            Scene scene = LoadedRegion(A, out ArchiveLoadResult result);
            try
            {
                Assert.That(result.Failed, Is.False);
                SceneObjectGroup box = scene.GetEntities().OfType<SceneObjectGroup>().Single(g => g.Name == "Contents test: 100 items");
                string[] built = ContentsItems().Select(i => i.Name).ToArray();

                // After the archive's load: the same 100 names, and a serial a viewer takes to mean "there is a list" (0 means nothing was ever in it).
                Assert.That(box.RootPart.TaskInventory.Count, Is.EqualTo(100));
                Assert.That(box.RootPart.TaskInventory.Values.Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(built));
                Assert.That(box.RootPart.InventorySerial, Is.GreaterThan(0u));
                Assert.That(box.RootPart.TaskInventory.Values.Select(i => i.OwnerID), Has.All.EqualTo(SeedIdsTestAccount));

                // The capability's answer (the viewers of today), as the owner's account and as a stranger.
                foreach (UUID agent in new[] { SeedIdsTestAccount, UUID.Random() })
                {
                    var caps = new Halcyon.Region.CoreModules.Capabilities.TaskInventoryCapsModule.TaskInventoryCaps(scene, agent);
                    Assert.That(caps.Describe(box.UUID, null, out OSDMap reply), Is.EqualTo(Halcyon.Region.CoreModules.Capabilities.TaskInventoryCapsModule.TaskInventoryStatus.Ok));
                    OSDArray contents = (OSDArray)reply["contents"];
                    Assert.That(contents.Count, Is.EqualTo(100));
                    Assert.That(contents.Cast<OSDMap>().Select(m => m["name"].AsString()).OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(built));
                }

                // The file of the Xfer path (the UDP messages that Firestorm and the Linden viewer fall back on): the whole list, one record per item, the way LLInventory parses it.
                CapturingXfer xfer = new CapturingXfer();
                MockClientAPI client = new MockClientAPI { AgentId = SeedIdsTestAccount };
                box.RootPart.Inventory.RequestInventoryFile(client, xfer);
                Assert.That(xfer.Files, Has.Count.EqualTo(1));
                string file = Encoding.UTF8.GetString(xfer.Files.Values.Single());
                Assert.That(Regex.Matches(file, @"^\s*inv_item\s+0\s*$", RegexOptions.Multiline).Count, Is.EqualTo(100), "one inv_item record each");
                Assert.That(Regex.Matches(file, @"^\s*item_id\s+", RegexOptions.Multiline).Count, Is.EqualTo(100));
                foreach (string name in built)
                    Assert.That(file, Does.Contain("name\t" + name + "|"), name);
                TestContext.Out.WriteLine("the Xfer file of the 100 items is {0} bytes ({1} packets of 1000)", file.Length, (file.Length + 999) / 1000);
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}
