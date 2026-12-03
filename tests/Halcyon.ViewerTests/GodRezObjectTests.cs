using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// <c>llGodLikeRezObject</c> with the god functions enabled (brief 23 item 4; HalcyonGrid/phlox#7), through scripts that
    /// really run in regions of a real grid: the function rezzes an object's asset, by id, as the owner of the prim the
    /// script is in, and only when the engine setting <c>[Phlox] AllowGodFunctions</c> is on and the prim's owner
    /// passes the scene's god check (<c>allow_grid_gods</c> and a god level of 200). The unit tests cannot cover this:
    /// the unit scene has no chat module, and the function ends in a chat message.
    ///
    /// Two extra simulators are started for this fixture, both with <c>allow_grid_gods</c> on so that the only thing that
    /// differs is the engine setting: "God Rez Off" and "God Rez On". The shared simulator of the world keeps the defaults
    /// (everything off), which is what <c>GodFunctionsTests</c> pins in the unit tests.
    ///
    /// Each script listens on a channel of its own (so the prims earlier tests left in the region stay deaf to later ones) and runs the function for anyone who speaks there, so the avatar who asks can be a
    /// different one from the owner of the prim: that is how these tests tell the identity the function uses (the owner of
    /// the prim) from the one a careless implementation might (whoever touched or spoke).
    /// </summary>
    [TestFixture]
    public class GodRezObjectTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static int s_channel = 1000;
        internal static readonly Vector3 DistinctScale = new Vector3(0.31f, 0.52f, 0.73f);
        /// <summary>The name the object of the asset has: the rezzed object keeps it, as in Second Life.</summary>
        internal const string ObjectName = "God Rez Box";

        private ChildProcess m_off, m_on;
        private ViewerAccount m_god, m_plain;
        private UUID m_asset, m_coalescedAsset;
        private string m_heard = "";

        private static readonly HttpClient s_http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        [OneTimeSetUp]
        public async Task StartRegionsAndMakeTheObject()
        {
            Task<ChildProcess> off = World.StartRegion("God Rez Off", 1021, config => Gods(config, false));
            Task<ChildProcess> on = World.StartRegion("God Rez On", 1022, config => Gods(config, true));

            // Accounts: one a god of the grid (god level 200), one not, and a third that makes the object asset.
            m_god = await World.CreateAccount();
            m_plain = await World.CreateAccount();
            ViewerAccount maker = await World.CreateAccount();
            // The login service sends an account's first login to the grid's default region whatever start location it asks
            // for; every later one honours it. So each account that will start in an extra region logs in once here.
            foreach (ViewerAccount account in new[] { m_god, m_plain })
            {
                await using (await ViewerSession.LogIn(World, account))
                {
                }
            }

            await SetGodLevel(m_god, 200);

            m_asset = await MakeAnObjectAsset(maker);
            m_coalescedAsset = await MakeACoalescedAsset(maker);

            m_off = await off;
            m_on = await on;
        }

        private static void Gods(Halcyon.Configuration.ConfigSource config, bool engineSetting)
        {
            config.Configs["Startup"].Set("allow_grid_gods", true);
            Halcyon.Configuration.IConfig phlox = config.Configs["Phlox"] ?? config.AddConfig("Phlox");
            phlox.Set("AllowGodFunctions", engineSetting);
        }

        /// <summary>
        /// Makes the account a god the way a region's own request to the user server does (<c>update_user_profile</c>): the
        /// user server keeps a profile cache, so a change made in the database would not be seen for five minutes.
        /// </summary>
        internal static async Task SetGodLevel(ViewerAccount account, int level)
        {
            var request = new XmlRpcCore.XmlRpcRequest("update_user_profile", new System.Collections.ArrayList
            {
                new System.Collections.Hashtable { { "avatar_uuid", account.Id.ToString() }, { "god_level", level.ToString() } },
            });
            using (HttpResponseMessage response = await s_http.PostAsync(World.LoginUri,
                new StringContent(Halcyon.Framework.XmlRpcWire.Serialize(request), System.Text.Encoding.UTF8, "text/xml")))
            {
                string answer = await response.Content.ReadAsStringAsync();
                Assert.That(answer, Does.Not.Contain("fault").And.Not.Contain("error"), "making " + account + " a god: " + answer);
            }

            Assert.That(Scalar("SELECT godLevel FROM users WHERE UUID = @a", account), Is.EqualTo(level.ToString()), "the god level reached the database");
        }

        /// <summary>A box the avatar rezzes, names and takes into inventory: its asset is an object in the asset store.</summary>
        internal static async Task<UUID> MakeAnObjectAsset(ViewerAccount maker, string name = ObjectName)
        {
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, maker))
            {
                await Task.Delay(3000);
                Primitive box = await RezBox(viewer, maker);
                // What marks the asset's object: a size nobody gives a new prim. (The rezzed object is named for the transient
                // item the function makes, "God-like rez", so the name cannot say which asset it came from.)
                viewer.Client.Objects.SetScale(viewer.Client.Network.CurrentSim, box.LocalID, DistinctScale, false, false);
                viewer.Client.Objects.SetName(viewer.Client.Network.CurrentSim, box.LocalID, name);
                await Task.Delay(1500);

                viewer.Client.Network.SendPacket(new DeRezObjectPacket
                {
                    AgentData = new DeRezObjectPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                    AgentBlock = new DeRezObjectPacket.AgentBlockBlock
                    {
                        GroupID = UUID.Zero, Destination = 4 /* take */, DestinationID = ObjectsFolder(maker),
                        TransactionID = UUID.Random(), PacketCount = 1, PacketNumber = 0,
                    },
                    ObjectData = new[] { new DeRezObjectPacket.ObjectDataBlock { ObjectLocalID = box.LocalID } },
                });

                UUID asset = UUID.Zero;
                await LoginTests.WaitFor(() => (asset = TakenObjectAsset(maker)) != UUID.Zero, "the taken box in " + maker + "'s inventory");
                return asset;
            }
        }

        /// <summary>Two boxes taken into inventory with one request, which makes one item whose asset holds both (a coalesced object).</summary>
        private static async Task<UUID> MakeACoalescedAsset(ViewerAccount maker)
        {
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, maker))
            {
                await Task.Delay(3000);
                Primitive first = await RezBox(viewer, maker);
                Primitive second = await RezBox(viewer, maker);
                await Task.Delay(1500);

                viewer.Client.Network.SendPacket(new DeRezObjectPacket
                {
                    AgentData = new DeRezObjectPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                    AgentBlock = new DeRezObjectPacket.AgentBlockBlock
                    {
                        GroupID = UUID.Zero, Destination = 4 /* take */, DestinationID = ObjectsFolder(maker),
                        TransactionID = UUID.Random(), PacketCount = 1, PacketNumber = 0,
                    },
                    ObjectData = new[]
                    {
                        new DeRezObjectPacket.ObjectDataBlock { ObjectLocalID = first.LocalID },
                        new DeRezObjectPacket.ObjectDataBlock { ObjectLocalID = second.LocalID },
                    },
                });

                UUID asset = UUID.Zero;
                await LoginTests.WaitFor(() => (asset = CoalescedItemAsset(maker)) != UUID.Zero, "the two boxes taken as one item in " + maker + "'s inventory");
                return asset;
            }
        }

        private static UUID CoalescedItemAsset(ViewerAccount account)
        {
            // OBJECT_HAS_MULTIPLE_ITEMS, 0x200000, is the item's flag for an asset that holds several objects
            string asset = Scalar("SELECT assetID FROM inventoryitems WHERE avatarID = @a AND assetType = 6 AND (flags & 2097152) <> 0 LIMIT 1", account);
            return string.IsNullOrEmpty(asset) ? UUID.Zero : new UUID(asset);
        }

        private static UUID ObjectsFolder(ViewerAccount account)
        {
            return new UUID(Scalar("SELECT folderID FROM inventoryfolders WHERE agentID = @a AND type = 6", account));
        }

        private static UUID TakenObjectAsset(ViewerAccount account)
        {
            string asset = Scalar("SELECT assetID FROM inventoryitems WHERE avatarID = @a AND assetType = 6 AND (flags & 2097152) = 0 LIMIT 1", account);
            return string.IsNullOrEmpty(asset) ? UUID.Zero : new UUID(asset);
        }

        internal static string Scalar(string sql, ViewerAccount account)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    command.Parameters.AddWithValue("@a", account.Id.ToString());
                    return Convert.ToString(command.ExecuteScalar());
                }
            }
        }

        internal static async Task<Primitive> RezBox(ViewerSession viewer, ViewerAccount account)
        {
            List<Primitive> seen = new List<Primitive>();
            HashSet<UUID> known = NotecardTestKit.KnownPrims(viewer);
            EventHandler<PrimEventArgs> handler = (s, e) =>
            {
                lock (seen)
                {
                    if (!known.Contains(e.Prim.ID) && (e.Prim.OwnerID == account.Id || (e.Prim.Flags & PrimFlags.ObjectYouOwner) != 0))
                        seen.Add(e.Prim);
                }
            };
            viewer.Client.Objects.ObjectUpdate += handler;
            try
            {
                Simulator sim = viewer.Client.Network.CurrentSim;
                Vector3 position = viewer.Client.Self.SimPosition + new Vector3(0, 0, 2);
                viewer.Client.Objects.AddPrim(sim, RegionTests.Box(), UUID.Zero, position, new Vector3(1, 1, 1), Quaternion.Identity);
                await LoginTests.WaitFor(() => { lock (seen) return seen.Count > 0; }, "the rezzed box to be sent to the viewer");
                lock (seen)
                    return seen.First();
            }
            finally
            {
                viewer.Client.Objects.ObjectUpdate -= handler;
            }
        }

        /// <summary>An avatar in a region, with what it has heard and every object it has been told about.</summary>
        internal sealed class Visitor : IAsyncDisposable
        {
            public ViewerAccount Account { get; private set; }
            public ViewerSession Viewer { get; private set; }
            public readonly List<string> Heard = new List<string>();
            public readonly Dictionary<UUID, Primitive> Objects = new Dictionary<UUID, Primitive>();
            public readonly Dictionary<UUID, Primitive.ObjectProperties> Properties = new Dictionary<UUID, Primitive.ObjectProperties>();

            /// <param name="start">The place, as <c>x&amp;y&amp;z</c> in the region; the middle of it, 30 m up, when null.</param>
            /// <param name="prepare">Prepares the client before the login (the crossing measurement attaches the event queue tap there).</param>
            public static async Task<Visitor> Enter(ViewerAccount account, string region, string start = null, Action<GridClient> prepare = null)
            {
                Visitor visitor = new Visitor { Account = account };
                visitor.Viewer = await ViewerSession.LogIn(World, account, region == null ? "last" : "uri:" + region + "&" + (start ?? "128&128&30"), prepare);
                visitor.Viewer.Client.Self.ChatFromSimulator += (s, e) => { lock (visitor.Heard) visitor.Heard.Add(e.Message); };
                visitor.Viewer.Client.Objects.ObjectUpdate += (s, e) => { lock (visitor.Objects) visitor.Objects[e.Prim.ID] = e.Prim; };
                visitor.Viewer.Client.Objects.ObjectProperties += (s, e) => { lock (visitor.Properties) visitor.Properties[e.Properties.ObjectID] = e.Properties; };
                // a script's chat reaches only an agent that has finished arriving
                await Task.Delay(3000);
                return visitor;
            }

            public bool HasHeard(string message) { lock (Heard) return Heard.Contains(message); }

            /// <summary>The first thing heard that starts with the text, or null.</summary>
            public string HeardStartingWith(string start) { lock (Heard) return Heard.FirstOrDefault(m => m.StartsWith(start, StringComparison.Ordinal)); }

            public async Task Say(string message, int channel)
            {
                Viewer.Client.Self.Chat(message, channel, ChatType.Normal);
                await Task.CompletedTask;
            }

            public HashSet<UUID> KnownObjects() { lock (Objects) return new HashSet<UUID>(Objects.Keys); }

            public async ValueTask DisposeAsync()
            {
                await Viewer.DisposeAsync();
            }
        }

        private const string ListenerScript =
            "default\n{\n" +
            "    state_entry()\n    {\n        llListen(CHANNEL, \"\", NULL_KEY, \"\");\n        llSay(0, \"ready\");\n    }\n" +
            "    listen(integer channel, string name, key id, string message)\n    {\n" +
            "        llSay(0, \"heard\");\n" +
            "        llGodLikeRezObject((key)\"ASSET\", llGetPos() + <0.0, 0.0, 2.0>);\n" +
            "        llSay(0, \"done\");\n    }\n}\n";

        /// <summary>Rezzes a box owned by the visitor, puts the listener script in it and waits for the script to say it is ready.</summary>
        private Task<Primitive> PrimWithTheScript(Visitor owner, int channel, UUID? asset = null)
        {
            return InstallScript(owner, ListenerScript.Replace("ASSET", (asset ?? m_asset).ToString()).Replace("CHANNEL", channel.ToString()));
        }

        /// <summary>
        /// Rezzes a box owned by the visitor, makes a script in it with the text, as the viewer's editor saves one, and waits for
        /// the script to say "ready" (so its state_entry has to).
        /// </summary>
        internal static async Task<Primitive> InstallScript(Visitor owner, string scriptText)
        {
            Primitive box = await RezBox(owner.Viewer, owner.Account);
            return await InstallScriptInto(owner, box, scriptText);
        }

        /// <summary>As <see cref="InstallScript"/>, in a prim the owner already has (a box, or an object rezzed from inventory).</summary>
        internal static async Task<Primitive> InstallScriptInto(Visitor owner, Primitive box, string scriptText)
        {
            LlsdResponse created = await owner.Viewer.PostCapability("CreateTaskInventoryItem", new OSDMap
            {
                ["object_id"] = OSD.FromUUID(box.ID),
                ["inventory_type"] = OSD.FromInteger((int)InventoryType.LSL),
                ["asset_type"] = OSD.FromInteger((int)AssetType.LSLText),
                ["sub_type"] = OSD.FromInteger(0),
                ["name"] = OSD.FromString("Rezzer"),
                ["description"] = OSD.FromString("(No Description)"),
                ["permissions"] = new OSDMap
                {
                    ["base"] = OSD.FromInteger(0x7fffffff), ["owner"] = OSD.FromInteger(0x7fffffff), ["everyone"] = OSD.FromInteger(0),
                    ["group"] = OSD.FromInteger(0), ["next_owner"] = OSD.FromInteger(0),
                },
                ["params"] = new OSDMap { ["enabled"] = OSD.FromBoolean(false), ["vm"] = OSD.FromString("mono") },
            });
            Assert.That(created.Status, Is.EqualTo(System.Net.HttpStatusCode.OK), created.Raw);
            UUID item = ((OSDMap)created.Body)["item_id"].AsUUID();
            Assert.That(item, Is.Not.EqualTo(UUID.Zero), created.Raw);

            // What the viewer's script editor does on Save: ask for an uploader, send the text, read the compile result.
            LlsdResponse uploader = await owner.Viewer.PostCapability("UpdateScriptTask", new OSDMap
            {
                ["item_id"] = OSD.FromUUID(item),
                ["task_id"] = OSD.FromUUID(box.ID),
                ["is_script_running"] = OSD.FromInteger(1),
                ["target"] = OSD.FromString("mono"),
            });
            Assert.That(uploader.Status, Is.EqualTo(System.Net.HttpStatusCode.OK), uploader.Raw);
            Uri uploadUrl = new Uri(((OSDMap)uploader.Body)["uploader"].AsString());

            using (HttpResponseMessage response = await s_http.PostAsync(uploadUrl,
                new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(scriptText))))
            {
                string result = await response.Content.ReadAsStringAsync();
                Assert.That(result, Does.Not.Contain("errors"), "the script did not compile: " + result);
            }

            await LoginTests.WaitFor(() => owner.HasHeard("ready"), "the script to start and listen");
            return box;
        }

        /// <summary>An object that appeared: what the viewer was told of it, and its properties (the owner is there).</summary>
        internal sealed class Rezzed
        {
            public Primitive Prim;
            public Primitive.ObjectProperties Properties;
        }

        /// <summary>What the objects the visitor was told about after <paramref name="before"/> are: new root prims, with their properties asked for.</summary>
        private static async Task<List<Rezzed>> NewObjects(Visitor visitor, HashSet<UUID> before, int seconds)
        {
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
            List<Primitive> found = new List<Primitive>();
            while (DateTime.UtcNow < deadline && found.Count == 0)
            {
                await Task.Delay(250);
                lock (visitor.Objects)
                    found = visitor.Objects.Values.Where(p => !before.Contains(p.ID) && p.ParentID == 0 && p.PrimData.PCode == PCode.Prim).ToList();
            }

            List<Rezzed> properties = new List<Rezzed>();
            foreach (Primitive prim in found)
            {
                Simulator sim = visitor.Viewer.Client.Network.CurrentSim;
                DateTime ask = DateTime.UtcNow + TimeSpan.FromSeconds(10);
                Primitive.ObjectProperties seen = null;
                while (DateTime.UtcNow < ask)
                {
                    lock (visitor.Properties)
                    {
                        if (visitor.Properties.TryGetValue(prim.ID, out seen))
                            break;
                    }
                    visitor.Viewer.Client.Objects.SelectObject(sim, prim.LocalID);
                    visitor.Viewer.Client.Objects.DeselectObject(sim, prim.LocalID);
                    await Task.Delay(1000);
                }
                if (seen != null)
                    properties.Add(new Rezzed { Prim = prim, Properties = seen });
            }
            return properties;
        }

        /// <summary>
        /// The speaker asks the script of a prim owned by <paramref name="owner"/> to rez, in the named region, and the
        /// result is the objects that appeared that were not there before. The script's own "heard" and "done" are required
        /// even when nothing is rezzed: they prove the script ran the function and that silence is the function's.
        /// </summary>
        private async Task<List<Rezzed>> AskToRez(string region, ViewerAccount owner, ViewerAccount speaker, int secondsToWait, UUID? asset = null)
        {
            int channel = System.Threading.Interlocked.Increment(ref s_channel);
            await using (Visitor ownerVisitor = await Visitor.Enter(owner, region))
            {
                await PrimWithTheScript(ownerVisitor, channel, asset);
                HashSet<UUID> before = ownerVisitor.KnownObjects();

                if (speaker.Id == owner.Id)
                {
                    await ownerVisitor.Say("rez", channel);
                    await LoginTests.WaitFor(() => ownerVisitor.HasHeard("done"), "the script to get past llGodLikeRezObject");
                    var found = await NewObjects(ownerVisitor, before, secondsToWait); lock (ownerVisitor.Heard) m_heard = string.Join(" / ", ownerVisitor.Heard); return found;
                }

                await using (Visitor speakerVisitor = await Visitor.Enter(speaker, region))
                {
                    await speakerVisitor.Say("rez", channel);
                    await LoginTests.WaitFor(() => ownerVisitor.HasHeard("done"), "the script to get past llGodLikeRezObject");
                    var found = await NewObjects(ownerVisitor, before, secondsToWait); lock (ownerVisitor.Heard) m_heard = string.Join(" / ", ownerVisitor.Heard); return found;
                }
            }
        }

        [Test]
        public async Task RefusedWhenTheSettingIsOffEvenForAGodOwner()
        {
            List<Rezzed> rezzed = await AskToRez("God Rez Off", m_god, m_god, 6);

            Assert.That(rezzed, Is.Empty, "AllowGodFunctions is off: the function does nothing, silently.\n" + "heard: " + m_heard + "\n" + World.Logs(m_off));
        }

        [Test]
        public async Task RefusedWhenThePrimOwnerIsNotAGodEvenWithTheSettingOn()
        {
            List<Rezzed> rezzed = await AskToRez("God Rez On", m_plain, m_plain, 6);

            Assert.That(rezzed, Is.Empty, "the owner of the prim is not a god: the function does nothing.\n" + "heard: " + m_heard + "\n" + World.Logs(m_on));
        }

        [Test]
        public async Task WorksForAGodOwnerAndRezzesTheAsset()
        {
            List<Rezzed> rezzed = await AskToRez("God Rez On", m_god, m_god, 40);

            Assert.That(rezzed, Has.Count.EqualTo(1), "an object made from the asset appears.\nheard: " + m_heard + "\n" + World.Logs(m_on));
            Assert.That(rezzed[0].Prim.Scale.X, Is.EqualTo(DistinctScale.X).Within(0.01), "it is the object the asset holds");
            Assert.That(rezzed[0].Prim.Scale.Y, Is.EqualTo(DistinctScale.Y).Within(0.01));
            Assert.That(rezzed[0].Prim.Scale.Z, Is.EqualTo(DistinctScale.Z).Within(0.01));
            Assert.That(rezzed[0].Properties.Name, Is.EqualTo(ObjectName), "the object keeps its own name, as Second Life rezzes it; it was named for the function's transient item");
            Assert.That(rezzed[0].Properties.OwnerID, Is.EqualTo(m_god.Id));
        }

        [Test]
        public async Task AnAssetThatHoldsSeveralObjectsIsRefusedNotMergedIntoOne()
        {
            List<Rezzed> rezzed = await AskToRez("God Rez On", m_god, m_god, 8, m_coalescedAsset);

            Assert.That(rezzed, Is.Empty, "a coalesced asset is not rezzed as one merged object.\nheard: " + m_heard + "\n" + World.Logs(m_on));
            Assert.That(m_heard, Does.Contain("holds several objects"), "the owner is told why, on the debug channel");
        }

        [Test]
        public async Task TheIdentityIsThePrimOwnersWhoeverAsks()
        {
            // The god owns the prim, a plain avatar speaks: the object appears and is the god's, not the speaker's.
            List<Rezzed> rezzed = await AskToRez("God Rez On", m_god, m_plain, 40);

            Assert.That(rezzed, Has.Count.EqualTo(1), "heard: " + m_heard + "\n" + World.Logs(m_on));
            Assert.That(rezzed[0].Properties.OwnerID, Is.EqualTo(m_god.Id), "owned by the owner of the prim");
            Assert.That(rezzed[0].Properties.OwnerID, Is.Not.EqualTo(m_plain.Id));
        }

        [Test]
        public async Task AGodWhoAsksDoesNotLendHisIdentityToAnotherOwnersPrim()
        {
            // A plain avatar owns the prim, the god speaks: refused, because the check is on the prim's owner.
            List<Rezzed> rezzed = await AskToRez("God Rez On", m_plain, m_god, 6);

            Assert.That(rezzed, Is.Empty, "heard: " + m_heard + "\n" + World.Logs(m_on));
        }
    }
}
