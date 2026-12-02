using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Framework;
using LibreMetaverse;
using LibreMetaverse.Packets;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Animated mesh (handoff brief 15, session 2; docs/animated-mesh.md). What the viewer's source says it sends and reads, done by the harness's client: the Animated Mesh checkbox
    /// is an <c>ObjectExtraParams</c> with type 0x70 and a four-byte flag word (<c>LLVOVolume::setExtendedMeshFlags</c>, <c>LLExtendedMeshParams</c>); the region sends it back in the
    /// extra parameters of the object's updates to everyone; and a script's animation reaches each viewer as an <c>ObjectAnimation</c> (<c>process_object_animation</c>). What a viewer
    /// draws, an animesh pet walking, is the owner's check (viewer-validation.md, "Brief 15 session 2"); a mesh rigged to a skeleton is not something the harness has.
    /// </summary>
    [TestFixture]
    public class AnimatedMeshTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static int s_channel = 31000;

        private static readonly UUID Walk = new UUID("6ed24bd8-91aa-4b12-ccc7-c97c857ab4e0");   // the viewer's built-in WALK, data/avataranimations.xml

        private const string PetScript =
            "default\n{\n" +
            "    state_entry()\n    {\n        llListen(CHANNEL, \"\", NULL_KEY, \"\");\n        llSay(0, \"ready\");\n    }\n" +
            "    listen(integer channel, string name, key id, string message)\n    {\n" +
            "        if (message == \"start\") llStartObjectAnimation(\"walk\");\n" +
            "        else if (message == \"stop\") llStopObjectAnimation(\"walk\");\n" +
            "        else if (message == \"names\") llSay(0, \"names:\" + llDumpList2String(llGetObjectAnimationNames(), \",\"));\n" +
            "        else if (message == \"flood\")\n        {\n" +
            "            integer i;\n" +
            "            for (i = 0; i < 1000; ++i) { llStartObjectAnimation(\"walk\"); llStopObjectAnimation(\"walk\"); }\n" +
            "            llStartObjectAnimation(\"walk\");\n" +
            "            llSay(0, \"flooded\");\n        }\n" +
            "    }\n}\n";

        /// <summary>A viewer that records the packets about objects: the extra parameters of each object update, and every <c>ObjectAnimation</c>.</summary>
        private sealed class Watcher : IAsyncDisposable
        {
            public ViewerSession Viewer { get; private set; }
            public readonly Dictionary<uint, bool> Animated = new Dictionary<uint, bool>();
            public readonly List<(UUID Object, UUID[] Animations, int[] Sequences, DateTime At)> Animations = new List<(UUID, UUID[], int[], DateTime)>();
            public readonly List<string> Heard = new List<string>();

            public static async Task<Watcher> Enter(ViewerAccount account)
            {
                Watcher watcher = new Watcher();
                watcher.Viewer = await ViewerSession.LogIn(World, account, prepare: client =>
                {
                    client.Network.RegisterCallback(PacketType.ObjectUpdate, (s, e) =>
                    {
                        ObjectUpdatePacket update = (ObjectUpdatePacket)e.Packet;
                        foreach (ObjectUpdatePacket.ObjectDataBlock block in update.ObjectData)
                        {
                            PrimitiveBaseShape shape = new PrimitiveBaseShape();
                            shape.ExtraParams = block.ExtraParams;
                            lock (watcher.Animated)
                                watcher.Animated[block.ID] = shape.AnimatedMeshEnabled;
                        }
                    });
                    client.Network.RegisterCallback(PacketType.ObjectAnimation, (s, e) =>
                    {
                        ObjectAnimationPacket pack = (ObjectAnimationPacket)e.Packet;
                        lock (watcher.Animations)
                            watcher.Animations.Add((pack.Sender.ID, pack.AnimationList.Select(a => a.AnimID).ToArray(), pack.AnimationList.Select(a => a.AnimSequenceID).ToArray(), DateTime.UtcNow));
                    });
                    client.Self.ChatFromSimulator += (s, e) => { lock (watcher.Heard) watcher.Heard.Add(e.Message); };
                });
                // A script's chat reaches only an agent that has finished arriving.
                await Task.Delay(3000);
                return watcher;
            }

            public bool IsAnimated(uint localId) { lock (Animated) return Animated.TryGetValue(localId, out bool animated) && animated; }

            public bool HasSeen(uint localId) { lock (Animated) return Animated.ContainsKey(localId); }

            public List<(UUID Object, UUID[] Animations, int[] Sequences, DateTime At)> AnimationsFor(UUID prim)
            {
                lock (Animations)
                    return Animations.Where(a => a.Object == prim).ToList();
            }

            public bool HasHeard(string text) { lock (Heard) return Heard.Any(m => m.Contains(text)); }

            public async ValueTask DisposeAsync() { await Viewer.DisposeAsync(); }
        }

        /// <summary>What the viewer's Animated Mesh checkbox sends (<c>LLViewerObject::parameterChanged</c>): the extended mesh parameter, in use, with its flag word.</summary>
        private static void SendExtendedMesh(ViewerSession viewer, uint localId, bool inUse, byte[] data)
        {
            ObjectExtraParamsPacket pack = new ObjectExtraParamsPacket();
            pack.AgentData.AgentID = viewer.Client.Self.AgentID;
            pack.AgentData.SessionID = viewer.Client.Self.SessionID;
            pack.ObjectData = new[]
            {
                new ObjectExtraParamsPacket.ObjectDataBlock { ObjectLocalID = localId, ParamType = PrimitiveBaseShape.ExtendedMeshParamType, ParamInUse = inUse, ParamSize = (uint)data.Length, ParamData = data },
            };
            viewer.Client.Network.SendPacket(pack);
        }

        private static readonly byte[] Checked = { 1, 0, 0, 0 };
        private static readonly byte[] Unchecked = { 0, 0, 0, 0 };

        /// <summary>
        /// The region marks only a mesh as animated (docs/animated-mesh.md), and a harness viewer cannot make one: the region will not turn a prim into a mesh through its extra
        /// parameters, and a mesh upload needs a money module the harness does not have. So the mesh object is made as a take makes an object asset: the region's serializer writes a
        /// group whose root is a mesh with a known vertex count as the bytes a take stores (an object asset in the asset store), and an inventory item of the owner is pointed at it.
        /// Rezzing that item is then a mesh object in the region, owned by the owner, that a viewer can edit and script as any other. (The item is one the owner made by taking a box, so
        /// that it is a real row of the inventory service's; the mesh asset the object names is not in the store, and nothing here draws it.)
        /// </summary>
        private static async Task<UUID> MakeAMeshObjectItem(ViewerAccount owner)
        {
            UUID boxAsset = await GodRezObjectTests.MakeAnObjectAsset(owner);

            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SculptEntry = true;
            shape.SculptType = (byte)SculptType.Mesh;
            shape.SculptTexture = UUID.Random();
            shape.VertexCount = 300;
            Halcyon.Region.Framework.Scenes.SceneObjectPart root = new Halcyon.Region.Framework.Scenes.SceneObjectPart(owner.Id, shape, new Vector3(128, 128, 30), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "Animesh test object";
            root.OwnerID = owner.Id;
            root.CreatorID = owner.Id;
            root.BaseMask = root.OwnerMask = root.NextOwnerMask = 0x7FFFFFFF;
            Halcyon.Region.Framework.Scenes.SceneObjectGroup group = new Halcyon.Region.Framework.Scenes.SceneObjectGroup(root);
            byte[] bytes = new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine().InventoryObjectSerializer.SerializeGroupToInventoryBytes(group, Halcyon.Region.Framework.Scenes.Serialization.SerializationFlags.None);

            AssetBase mesh = World.AddAsset(AssetType.Object, bytes, "Animesh test object");
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("UPDATE inventoryitems SET assetID = @new WHERE avatarID = @a AND assetID = @old", connection))
                {
                    command.Parameters.AddWithValue("@new", mesh.FullID.ToString());
                    command.Parameters.AddWithValue("@a", owner.Id.ToString());
                    command.Parameters.AddWithValue("@old", boxAsset.ToString());
                    Assert.That(command.ExecuteNonQuery(), Is.GreaterThan(0), "the inventory item now holds the mesh object");
                }
            }

            return new UUID(GodRezObjectTests.Scalar("SELECT inventoryID FROM inventoryitems WHERE avatarID = @a AND assetID = '" + mesh.FullID + "' LIMIT 1", owner));
        }

        /// <summary>Rezzes the inventory item (as a viewer's drag from inventory does) and returns the prim that appears, owned by the visitor.</summary>
        private static async Task<Primitive> RezFromInventory(GodRezObjectTests.Visitor owner, UUID item)
        {
            HashSet<uint> before;
            lock (owner.Objects)
                before = owner.Objects.Values.Select(p => p.LocalID).ToHashSet();
            Vector3 position = owner.Viewer.Client.Self.SimPosition + new Vector3(0, 0, 2);
            owner.Viewer.Client.Network.SendPacket(new RezObjectPacket
            {
                AgentData = new RezObjectPacket.AgentDataBlock { AgentID = owner.Viewer.Client.Self.AgentID, SessionID = owner.Viewer.Client.Self.SessionID, GroupID = UUID.Zero },
                RezData = new RezObjectPacket.RezDataBlock
                {
                    FromTaskID = UUID.Zero, BypassRaycast = 1, RayStart = position, RayEnd = position, RayTargetID = UUID.Zero, RayEndIsIntersection = false,
                    RezSelected = false, RemoveItem = false, ItemFlags = 0, GroupMask = 0, EveryoneMask = 0, NextOwnerMask = 0x7FFFFFFF,
                },
                InventoryData = new RezObjectPacket.InventoryDataBlock
                {
                    ItemID = item, FolderID = UUID.Zero, CreatorID = owner.Account.Id, OwnerID = owner.Account.Id, GroupID = UUID.Zero,
                    BaseMask = 0x7FFFFFFF, OwnerMask = 0x7FFFFFFF, GroupMask = 0, EveryoneMask = 0, NextOwnerMask = 0x7FFFFFFF,
                    GroupOwned = false, TransactionID = UUID.Zero, Type = (sbyte)AssetType.Object, InvType = (sbyte)InventoryType.Object,
                    Flags = 0, SaleType = 0, SalePrice = 0, Name = Utils.StringToBytes("Animesh test object"), Description = new byte[0], CreationDate = 0, CRC = 0,
                },
            });

            Primitive rezzed = null;
            await LoginTests.WaitFor(() =>
            {
                lock (owner.Objects)
                    rezzed = owner.Objects.Values.FirstOrDefault(p => !before.Contains(p.LocalID) && p.ParentID == 0 && (p.OwnerID == owner.Account.Id || (p.Flags & PrimFlags.ObjectYouOwner) != 0));
                return rezzed != null;
            }, "the mesh object rezzed from inventory to be sent to the viewer");
            return rezzed;
        }

        /// <summary>A pet: an observer in the region, the owner with a mesh object whose script obeys chat on a channel, and the channel.</summary>
        private sealed class Pet : IAsyncDisposable
        {
            public Watcher Observer;
            public GodRezObjectTests.Visitor Owner;
            public Primitive Box;
            public int Channel;
            public ViewerAccount OwnerAccount;

            public static async Task<Pet> Make()
            {
                Pet pet = new Pet { Channel = System.Threading.Interlocked.Increment(ref s_channel) };
                pet.OwnerAccount = await World.CreateAccount();
                UUID item = await MakeAMeshObjectItem(pet.OwnerAccount);
                ViewerAccount watcherAccount = await World.CreateAccount();
                pet.Observer = await Watcher.Enter(watcherAccount);
                pet.Owner = await GodRezObjectTests.Visitor.Enter(pet.OwnerAccount, null);
                Primitive mesh = await RezFromInventory(pet.Owner, item);
                pet.Box = await GodRezObjectTests.InstallScriptInto(pet.Owner, mesh, PetScript.Replace("CHANNEL", pet.Channel.ToString()));
                await LoginTests.WaitFor(() => pet.Observer.HasSeen(pet.Box.LocalID), "the other viewer to be sent the box");
                return pet;
            }

            public async Task Mark()
            {
                SendExtendedMesh(Owner.Viewer, Box.LocalID, true, Checked);
                await LoginTests.WaitFor(() => Observer.IsAnimated(Box.LocalID), "the other viewer to be told the object is animated");
            }

            public async Task Command(string command) { await Owner.Say(command, Channel); }

            public async ValueTask DisposeAsync()
            {
                await Owner.DisposeAsync();
                await Observer.DisposeAsync();
            }
        }

        [Test]
        public async Task TheOwnerMarksAnObjectAnimatedAndAnotherViewerIsToldInItsExtraParameters()
        {
            await using Pet pet = await Pet.Make();
            Assert.That(pet.Observer.IsAnimated(pet.Box.LocalID), Is.False, "a new object is not animated");

            await pet.Mark();
            Assert.That(pet.Observer.IsAnimated(pet.Box.LocalID), Is.True);

            // The checkbox taken off is the parameter in use with no flags; the next update has no parameter.
            SendExtendedMesh(pet.Owner.Viewer, pet.Box.LocalID, true, Unchecked);
            await LoginTests.WaitFor(() => !pet.Observer.IsAnimated(pet.Box.LocalID), "the other viewer to be told the object is not animated any more");
        }

        [Test]
        public async Task SomeoneElseCannotMarkTheOwnersObjectAnimated()
        {
            await using Pet pet = await Pet.Make();
            ViewerAccount intruder = await World.CreateAccount();
            await using (Watcher other = await Watcher.Enter(intruder))
            {
                await LoginTests.WaitFor(() => other.HasSeen(pet.Box.LocalID), "the intruder to see the box");
                SendExtendedMesh(other.Viewer, pet.Box.LocalID, true, Checked);
                await Task.Delay(3000);
                Assert.That(pet.Observer.IsAnimated(pet.Box.LocalID), Is.False, "the region did not take an edit from someone who may not edit the object");
                Assert.That(other.IsAnimated(pet.Box.LocalID), Is.False);
            }

            // The same packet from the owner is taken, so the silence above is the region's refusal and not a packet that never arrived.
            await pet.Mark();
        }

        [Test]
        public async Task APlainBoxCannotBeMarkedAnimatedOnlyAMeshCan()
        {
            // The viewer's checkbox is enabled for a plain prim (its triangle estimate is 0), so the viewer sends the request; the region refuses it and no other viewer is told anything.
            ViewerAccount ownerAccount = await World.CreateAccount();
            await using Watcher observer = await Watcher.Enter(await World.CreateAccount());
            await using GodRezObjectTests.Visitor owner = await GodRezObjectTests.Visitor.Enter(ownerAccount, null);
            Primitive box = await GodRezObjectTests.RezBox(owner.Viewer, ownerAccount);
            await LoginTests.WaitFor(() => observer.HasSeen(box.LocalID), "the other viewer to be sent the box");

            SendExtendedMesh(owner.Viewer, box.LocalID, true, Checked);
            SendExtendedMesh(owner.Viewer, box.LocalID, true, Checked);
            await Task.Delay(3000);

            Assert.That(observer.IsAnimated(box.LocalID), Is.False, "a prim that is not a mesh is not an animated object");
        }

        [Test]
        public async Task AParameterThatIsNotFourBytesMarksNothing()
        {
            await using Pet pet = await Pet.Make();
            SendExtendedMesh(pet.Owner.Viewer, pet.Box.LocalID, true, new byte[] { 1 });
            SendExtendedMesh(pet.Owner.Viewer, pet.Box.LocalID, true, new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 });
            await Task.Delay(3000);
            Assert.That(pet.Observer.IsAnimated(pet.Box.LocalID), Is.False);

            await pet.Mark();
        }

        [Test]
        public async Task AScriptsAnimationReachesEveryViewerAndAnArrivingOneAndAStopEmptiesTheList()
        {
            await using Pet pet = await Pet.Make();
            await pet.Mark();

            await pet.Command("start");
            await LoginTests.WaitFor(() => pet.Observer.AnimationsFor(pet.Box.ID).Any(a => a.Animations.SequenceEqual(new[] { Walk })), "the other viewer to be told the animation");
            var started = pet.Observer.AnimationsFor(pet.Box.ID).Last(a => a.Animations.Length == 1);
            Assert.That(started.Sequences[0], Is.GreaterThan(0));

            await pet.Command("names");
            // A built-in animation is listed by its key as a string, as Second Life does (brief 67 item 3, the beta grid's 15-animesh cases), not by its name.
            await LoginTests.WaitFor(() => pet.Owner.HasHeard("names:" + Walk), "the script to list what it runs (the built-in WALK, by its key)");

            // A viewer that arrives later is told what runs as it is sent the object.
            ViewerAccount lateAccount = await World.CreateAccount();
            await using (Watcher late = await Watcher.Enter(lateAccount))
            {
                await LoginTests.WaitFor(() => late.AnimationsFor(pet.Box.ID).Any(a => a.Animations.SequenceEqual(new[] { Walk })), "the viewer that arrived to be told what runs");
                Assert.That(late.IsAnimated(pet.Box.LocalID), Is.True);
            }

            await pet.Command("stop");
            await LoginTests.WaitFor(() => pet.Observer.AnimationsFor(pet.Box.ID).Last().Animations.Length == 0, "the other viewer to be told the list is empty");
        }

        [Test]
        public async Task AnObjectThatIsNotAnimatedRunsNothingAndSendsNothing()
        {
            await using Pet pet = await Pet.Make();

            await pet.Command("start");
            await pet.Command("names");
            await LoginTests.WaitFor(() => pet.Owner.HasHeard("names:"), "the script to list the names it runs");
            await Task.Delay(2000);

            Assert.That(pet.Owner.HeardStartingWith("names:"), Is.EqualTo("names:"), "none");
            Assert.That(pet.Observer.AnimationsFor(pet.Box.ID), Is.Empty);
        }

        [Test]
        public async Task AScriptThatStartsAndStopsInALoopDoesNotFloodTheViewers()
        {
            await using Pet pet = await Pet.Make();
            await pet.Mark();

            DateTime before = DateTime.UtcNow;
            await pet.Command("flood");
            await LoginTests.WaitFor(() => pet.Owner.HasHeard("flooded"), "the script to finish its 1000 starts and stops");
            await Task.Delay(3000);

            var messages = pet.Observer.AnimationsFor(pet.Box.ID);
            double seconds = (DateTime.UtcNow - before).TotalSeconds;
            Assert.That(messages, Is.Not.Empty, "the animation that ends the loop is sent");
            // At most one message per prim per interval (250 ms by default), whatever the script does: 2000 changes became a few messages.
            Assert.That(messages.Count, Is.LessThanOrEqualTo((int)(seconds / 0.25) + 2), "the region coalesces changes: " + messages.Count + " messages in " + seconds.ToString("0.0") + " s");
            Assert.That(messages.Count, Is.LessThan(100));
            Assert.That(messages.Last().Animations, Is.EqualTo(new[] { Walk }), "and the last one is the state the loop ended in");
        }
    }
}
