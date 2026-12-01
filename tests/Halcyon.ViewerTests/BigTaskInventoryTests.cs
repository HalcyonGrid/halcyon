using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A prim with a great many items in it (GitHub issue 71, "Prim contents stop at 26 items in Firestorm"; the maintainers traced it in 2023 to the old LibreMetaverse message definitions, and this branch is on LibreMetaverse
    /// 3.3): a viewer asks for the prim's inventory and must be told of every item, on both of the ways a viewer asks: <c>RequestTaskInventory</c> the capability (what current viewers use), and the UDP
    /// <c>RequestTaskInventory</c> with the Xfer of the inventory file (what a viewer without the capability falls back on; LibreMetaverse 3.3 reads the file with <c>InventoryManager.ParseTaskInventory</c>). The counts are those around 26 and
    /// beyond it: if a limit were anywhere on the way from the region's prim to the viewer's list, one of these would stop short and say where. The file of 100 items is some 70 KB, seventy packets of the Xfer.
    /// What this cannot show is what Firestorm does with the answer: that is the owner's check with the viewer (docs/viewer-validation.md).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class BigTaskInventoryTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        /// <summary>The name of item <paramref name="number"/>: what the contents test box of the seed world has (Item 001 notecard), and scripts at the multiples of 25.</summary>
        private static string ItemName(int number)
        {
            return "Item " + number.ToString("000") + (number % 25 == 0 ? " script" : " notecard");
        }

        private static OSDMap NewItem(UUID primId, int number)
        {
            bool script = number % 25 == 0;
            // Some items with a next owner that may not copy, modify or transfer them: the masks the capability takes.
            int nextOwner = (number % 10) switch { 5 => 0x4000 | 0x2000, 6 => 0x8000 | 0x2000, 7 => 0x8000 | 0x4000, _ => 0x8000 | 0x4000 | 0x2000 };
            OSDMap body = new OSDMap
            {
                ["object_id"] = OSD.FromUUID(primId),
                ["inventory_type"] = OSD.FromInteger((int)(script ? InventoryType.LSL : InventoryType.Notecard)),
                ["asset_type"] = OSD.FromInteger((int)(script ? AssetType.LSLText : AssetType.Notecard)),
                ["sub_type"] = OSD.FromInteger(0),
                ["name"] = OSD.FromString(ItemName(number)),
                ["description"] = OSD.FromString("(No Description)"),
                ["permissions"] = new OSDMap
                {
                    ["base"] = OSD.FromInteger(0x7fffffff),
                    ["owner"] = OSD.FromInteger(0x7fffffff),
                    ["everyone"] = OSD.FromInteger(0),
                    ["group"] = OSD.FromInteger(0),
                    ["next_owner"] = OSD.FromInteger(nextOwner),
                },
            };
            if (script)
                body["params"] = new OSDMap { ["enabled"] = OSD.FromBoolean(true), ["vm"] = OSD.FromString("mono") };
            else
                body["params"] = new OSDMap { ["text"] = OSD.FromString("Contents test item " + number) };
            return body;
        }

        private static async Task AddItems(ViewerSession viewer, UUID primId, int from, int to)
        {
            for (int number = from; number <= to; number++)
            {
                LlsdResponse created = await viewer.PostCapability("CreateTaskInventoryItem", NewItem(primId, number));
                Assert.That(created.Status, Is.EqualTo(HttpStatusCode.OK), created.Raw);
                Assert.That(((OSDMap)created.Body)["success"].AsBoolean(), Is.True, "item " + number + ": " + created.Raw);
            }
        }

        /// <summary>What the capability answers: the serial and the names of the items, in the order sent.</summary>
        internal static async Task<(int serial, List<string> names, OSDArray contents)> ViaCapability(ViewerSession viewer, UUID primId, int? knownSerial = null)
        {
            LlsdResponse response = await TaskInventoryTests.Request(viewer, primId, knownSerial);
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw.Length > 300 ? response.Raw.Substring(0, 300) : response.Raw);
            OSDMap reply = (OSDMap)response.Body;
            OSDArray contents = (OSDArray)reply["contents"];
            return (reply["inventory_serial"].AsInteger(), contents.Cast<OSDMap>().Select(m => m["name"].AsString()).ToList(), contents);
        }

        /// <summary>
        /// What the UDP path gives a viewer: <c>RequestTaskInventory</c>, the reply naming a file, the Xfer of the file (every packet of it), and the file's text. Done by the events of the client so that the
        /// file is seen as the region sent it, whatever LibreMetaverse then makes of it.
        ///
        /// Only a completed transfer is a file. LibreMetaverse raises <c>XferReceived</c> on the last packet with <c>Success</c> true and also, with <c>Success</c> false and the buffer only partly
        /// filled, when the region aborts the transfer (<c>XferModule</c> gives up on a transfer that stalls: no acknowledgement for six windows of 3 s, or longer than its size at 750 bytes a second,
        /// at least 15 s). A partial buffer read as the file looked like a short list (13 of 26 items, 2026-11-30: 9000 of 17903 bytes, then the abort), so an abort is told apart from a short list:
        /// the whole request is made once more (a viewer asks again when it reopens the contents), the abort is printed, and a second abort fails with what it is.
        /// </summary>
        internal static async Task<(short serial, string file)> ViaXfer(ViewerSession viewer, Primitive prim)
        {
            const int Attempts = 2;
            string aborted = null;
            for (int attempt = 1; attempt <= Attempts; attempt++)
            {
                TaskInventoryReplyEventArgs reply = null;
                EventHandler<TaskInventoryReplyEventArgs> replied = (s, e) => { if (e.ItemID == prim.ID) reply = e; };
                XferDownload done = null;
                List<string> events = new List<string>();
                EventHandler<XferReceivedEventArgs> received = (s, e) =>
                {
                    if (reply != null && e.Xfer.Filename == reply.AssetFilename)
                    {
                        lock (events)
                            events.Add("success=" + e.Xfer.Success + " error=" + e.Xfer.Error + " transferred=" + e.Xfer.Transferred + " size=" + e.Xfer.Size + " data=" + (e.Xfer.AssetData?.Length ?? -1));
                        done = e.Xfer;
                    }
                };
                viewer.Client.Inventory.TaskInventoryReply += replied;
                viewer.Client.Assets.XferReceived += received;
                try
                {
                    viewer.Client.Inventory.RequestTaskInventory(prim.LocalID);
                    await LoginTests.WaitFor(() => reply != null, "the UDP ReplyTaskInventory");
                    Assert.That(reply.AssetFilename, Is.Not.Empty, "the reply names the inventory file");
                    viewer.Client.Assets.RequestAssetXfer(reply.AssetFilename, true, false, UUID.Zero, AssetType.Unknown, false);
                    await LoginTests.WaitFor(() => done != null, "the Xfer of the inventory file", 60);
                    lock (events)
                        TestContext.Out.WriteLine("XferReceived events for " + reply.AssetFilename + " (attempt " + attempt + "): " + string.Join(" | ", events));
                    if (done.Success)
                    {
                        Assert.That(done.Transferred, Is.EqualTo(done.Size), "a completed Xfer carried every byte of the file");
                        return (reply.Serial, Encoding.UTF8.GetString(done.AssetData));
                    }
                    aborted = "the region aborted the Xfer of the inventory file (error " + done.Error + ") after " + done.Transferred + " of " + done.Size + " bytes";
                    TestContext.Out.WriteLine(aborted + (attempt < Attempts ? "; asking again" : ""));
                }
                finally
                {
                    viewer.Client.Inventory.TaskInventoryReply -= replied;
                    viewer.Client.Assets.XferReceived -= received;
                }
            }
            Assert.Fail(aborted + ", " + Attempts + " times: a stalled transfer, not a short list");
            return (0, null);
        }

        internal static List<string> NamesInFile(string file)
        {
            return Regex.Matches(file, @"^\s*name\s+(?<name>.*)\|\s*$", RegexOptions.Multiline).Cast<Match>().Select(m => m.Groups["name"].Value).Where(n => n != "Contents").ToList();
        }

        /// <summary>The items LibreMetaverse 3.3 makes of the Xfer file with its own parser (<c>InventoryManager.ParseTaskInventory</c>, which a viewer built on it uses for the UDP path).</summary>
        internal static List<InventoryItem> Parsed(ViewerSession viewer, string file)
        {
            List<InventoryBase> found = InventoryManager.ParseTaskInventory(file);
            Assert.That(found, Is.Not.Null, "LibreMetaverse's ParseTaskInventory gave nothing");
            return found.OfType<InventoryItem>().ToList();
        }

        /// <summary>The items LibreMetaverse 3.3 makes of the capability's answer, each with its own reader of an item's LLSD (<c>InventoryItem.FromOSD</c>, the shape the viewers' AIS3 items have).</summary>
        internal static async Task<List<InventoryItem>> FetchedByCapability(ViewerSession viewer, UUID primId)
        {
            var answer = await ViaCapability(viewer, primId);
            List<InventoryItem> items = answer.contents.Select(m => InventoryItem.FromOSD(m)).ToList();
            Assert.That(items, Has.All.Not.Null, "LibreMetaverse could not read an item of the capability's answer");
            return items;
        }

        private static string[] Expected(int from, int to)
        {
            return Enumerable.Range(from, to - from + 1).Select(ItemName).ToArray();
        }

        // 26 is where Firestorm was said to stop; 27 is one more; 200 is past the largest the owner asked about.
        [TestCase(26)]
        [TestCase(27)]
        [TestCase(50)]
        [TestCase(100)]
        [TestCase(200)]
        public async Task AllTheItemsOfAPrimAreToldToAViewerOnTheCapabilityAndOnTheXferPathAndAgainAfterTheInventoryChanges(int count)
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                await Task.Delay(2000);
                Primitive box = await TaskInventoryTests.RezBox(viewer, account);
                await AddItems(viewer, box.ID, 1, count);
                string[] expected = Expected(1, count);

                // The capability: all of them, once each, with their kinds.
                var first = await ViaCapability(viewer, box.ID);
                Assert.That(first.names, Has.Count.EqualTo(count), "the capability's list");
                Assert.That(first.names.OrderBy(n => n, StringComparer.Ordinal).ToArray(), Is.EqualTo(expected));
                Assert.That(first.contents.Cast<OSDMap>().Count(m => m["type"].AsString() == "lsltext"), Is.EqualTo(count / 25));
                Assert.That(first.contents.Cast<OSDMap>().Count(m => m["type"].AsString() == "notecard"), Is.EqualTo(count - count / 25));

                // The Xfer path: the file holds all of them.
                var xfer = await ViaXfer(viewer, box);
                List<string> inFile = BigTaskInventoryTests.NamesInFile(xfer.file);
                TestContext.Out.WriteLine("{0} items: the Xfer file is {1} bytes", count, xfer.file.Length);
                Assert.That(inFile, Has.Count.EqualTo(count), "the Xfer file's list");
                Assert.That(inFile.OrderBy(n => n, StringComparer.Ordinal).ToArray(), Is.EqualTo(expected));

                // LibreMetaverse 3.3's own parser of that file, and its own call of the capability.
                List<InventoryItem> parsed = Parsed(viewer, xfer.file);
                Assert.That(parsed, Has.Count.EqualTo(count), "LibreMetaverse's ParseTaskInventory");
                Assert.That(parsed.Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray(), Is.EqualTo(expected));
                Assert.That(parsed.Count(i => i.AssetType == AssetType.LSLText), Is.EqualTo(count / 25));
                Assert.That(parsed.Count(i => i.AssetType == AssetType.Notecard), Is.EqualTo(count - count / 25));
                List<InventoryItem> fetched = await FetchedByCapability(viewer, box.ID);
                Assert.That(fetched, Has.Count.EqualTo(count), "LibreMetaverse's InventoryItem.FromOSD of the capability's items");
                Assert.That(fetched.Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray(), Is.EqualTo(expected));

                // Items are added: the serial moves (so asking with the old one is not a 304), and the request after the change is the whole list again, the new items too.
                await AddItems(viewer, box.ID, count + 1, count + 2);
                string[] expectedAfter = Expected(1, count + 2);

                var second = await ViaCapability(viewer, box.ID, first.serial);
                Assert.That(second.serial, Is.Not.EqualTo(first.serial));
                Assert.That(second.names, Has.Count.EqualTo(count + 2));
                Assert.That(second.names.OrderBy(n => n, StringComparer.Ordinal).ToArray(), Is.EqualTo(expectedAfter));

                var secondXfer = await ViaXfer(viewer, box);
                Assert.That(secondXfer.serial, Is.Not.EqualTo(xfer.serial), "the reply's serial moved with the inventory");
                Assert.That(NamesInFile(secondXfer.file).OrderBy(n => n, StringComparer.Ordinal).ToArray(), Is.EqualTo(expectedAfter), "the second Xfer file");

                Assert.That(Parsed(viewer, secondXfer.file).Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray(), Is.EqualTo(expectedAfter), "LibreMetaverse's second parse");
                Assert.That((await FetchedByCapability(viewer, box.ID)).Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray(), Is.EqualTo(expectedAfter), "LibreMetaverse's second fetch by capability");
            }
        }
    }

    /// <summary>
    /// The contents test box of the seed world (<c>Contents test: 100 items</c>, next to the welcome sign of region A), in a region that is seeded with the world's own archive the way the Compose grid seeds Region A:
    /// the object as the archive has it and as the region loads it, not one built through the capability. A viewer asks for its contents, on both paths, and is told of all 100 items, whose names run "Item 001 ..." to "Item 100 ...", of
    /// seven kinds. The avatar is not the owner (the region gave the archive's account to the estate owner), so it is also what a visitor sees: every item, but not the assets and descriptions.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class SeededContentsTestBoxTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private const string RegionName = "Seeded Contents Test";

        [OneTimeSetUp]
        public async Task SeedARegionWithTheWorldsArchive()
        {
            string output = Path.Combine(Path.GetTempPath(), "halcyon-viewer-seed-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (ChildProcess builder = new ChildProcess("Halcyon.SeedBuilder", HalcyonDatabase.RepositoryRoot, "--content", Path.Combine(HalcyonDatabase.RepositoryRoot, "deploy", "compose", "seed"), "--output", output))
                {
                    Assert.That(builder.WaitForExit(TimeSpan.FromMinutes(2)), Is.True, "the seed builder did not finish\n" + builder.Output());
                    Assert.That(builder.ExitCode, Is.EqualTo(0), builder.Output());
                }

                // The archive is read when the simulator starts, so the file can go with the directory once it is up and seeded.
                string archive = Path.Combine(output, "region-a.oar");
                Assert.That(File.Exists(archive), Is.True);
                int x = TestGrid.UniqueRegionXBlock(3) + 1;
                ChildProcess region = await World.StartRegion(RegionName, x, config => config.Configs["Startup"].Set("seed_oar", archive));
                Assert.That(region.Output(), Does.Contain("is seeded:"), region.OutputTail());
            }
            finally
            {
                if (Directory.Exists(output))
                    Directory.Delete(output, true);
            }
        }

        private static async Task<(ViewerSession viewer, Primitive box)> FindTheBox(ViewerAccount account)
        {
            ViewerSession viewer = await ViewerSession.LogIn(World, account, "uri:" + RegionName + "&128&128&30");
            Primitive box = null;
            await LoginTests.WaitFor(() =>
            {
                box = viewer.Client.Network.CurrentSim.ObjectsPrimitives.Values.FirstOrDefault(p => p.Text != null && p.Text.StartsWith("Contents test: 100 items", StringComparison.Ordinal));
                return box != null;
            }, "the contents test box to be sent to the viewer", 60);
            return (viewer, box);
        }

        private static string[] Expected()
        {
            return Enumerable.Range(1, 100).Select(n => "Item " + n.ToString("000") + " ").ToArray();
        }

        private static void AssertWhole(IReadOnlyList<string> names, string how)
        {
            Assert.That(names, Has.Count.EqualTo(100), how);
            string[] sorted = names.OrderBy(n => n, StringComparer.Ordinal).ToArray();
            string[] prefixes = Expected();
            for (int i = 0; i < 100; i++)
                Assert.That(sorted[i], Does.StartWith(prefixes[i]), how + ": item " + (i + 1));
            Assert.That(names.Distinct().Count(), Is.EqualTo(100), how);
        }

        [Test]
        public async Task AViewerIsToldAllHundredItemsOfTheSeedWorldsContentsTestBoxOnTheCapabilityAndOnTheXferPath()
        {
            ViewerAccount account = await World.CreateReturningAccount();
            (ViewerSession viewer, Primitive box) = await FindTheBox(account);
            await using (viewer)
            {
                Assert.That(box.Text, Is.EqualTo("Contents test: 100 items\nOpen Contents (Edit > Content tab): all 100 items should list (bug: the list used to stop at 26)"));

                // The capability: 100, of seven kinds, with the odd names intact.
                var viaCapability = await BigTaskInventoryTests.ViaCapability(viewer, box.ID);
                AssertWhole(viaCapability.names, "the capability");
                Dictionary<string, int> kinds = viaCapability.contents.Cast<OSDMap>().GroupBy(m => m["type"].AsString()).ToDictionary(g => g.Key, g => g.Count());
                TestContext.Out.WriteLine("kinds: " + string.Join(", ", kinds.Select(k => k.Key + " " + k.Value)));
                Assert.That(kinds.Keys, Is.SupersetOf(new[] { "notecard", "lsltext", "texture", "sound", "animatn", "gesture", "object" }));
                Assert.That(viaCapability.names.Any(n => n.Length == 63), Is.True, "a name of 63 characters is not cut");
                Assert.That(viaCapability.names.Any(n => n.Contains("café déjà ñ")), Is.True, "the accents come through");

                // The Xfer path, by hand and by LibreMetaverse's call: the same hundred.
                var xfer = await BigTaskInventoryTests.ViaXfer(viewer, box);
                AssertWhole(BigTaskInventoryTests.NamesInFile(xfer.file), "the Xfer file");
                Assert.That(BigTaskInventoryTests.NamesInFile(xfer.file).Any(n => n.Contains("café déjà ñ")), Is.True, "the accents are in the file");
                TestContext.Out.WriteLine("the Xfer file is {0} bytes", xfer.file.Length);

                List<InventoryItem> parsed = BigTaskInventoryTests.Parsed(viewer, xfer.file);
                AssertWhole(parsed.Select(i => i.Name).ToList(), "LibreMetaverse's ParseTaskInventory");
                Assert.That(parsed.Select(i => i.AssetType).Distinct().Count(), Is.GreaterThanOrEqualTo(7));
                AssertWhole((await BigTaskInventoryTests.FetchedByCapability(viewer, box.ID)).Select(i => i.Name).ToList(), "LibreMetaverse's InventoryItem.FromOSD of the capability's items");

                // Asked again with the serial it has: not modified; the same list when it asks without.
                LlsdResponse notModified = await TaskInventoryTests.Request(viewer, box.ID, viaCapability.serial);
                Assert.That(notModified.Status, Is.EqualTo(HttpStatusCode.NotModified));
                AssertWhole((await BigTaskInventoryTests.ViaCapability(viewer, box.ID)).names, "the capability, asked again");
            }
        }
    }
}
