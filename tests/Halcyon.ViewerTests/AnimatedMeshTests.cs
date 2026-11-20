using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Framework;
using LibreMetaverse;
using LibreMetaverse.Packets;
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

        /// <summary>A pet: an observer in the region, the owner with a box whose script obeys chat on a channel, and the channel.</summary>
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
                ViewerAccount watcherAccount = await World.CreateAccount();
                pet.Observer = await Watcher.Enter(watcherAccount);
                pet.Owner = await GodRezObjectTests.Visitor.Enter(pet.OwnerAccount, null);
                pet.Box = await GodRezObjectTests.InstallScript(pet.Owner, PetScript.Replace("CHANNEL", pet.Channel.ToString()));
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
            await LoginTests.WaitFor(() => pet.Owner.HasHeard("names:WALK"), "the script to list the names it runs (the built-in WALK)");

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
