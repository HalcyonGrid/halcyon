using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;
using ThrottleOutPacketType = Halcyon.Framework.ThrottleOutPacketType;
using ThrottleOutPacketTypeFlags = Halcyon.Framework.ThrottleOutPacketTypeFlags;
using ThrottleRates = Halcyon.Region.ClientStack.LindenUDP.ThrottleRates;
using TokenBucket = Halcyon.Region.ClientStack.LindenUDP.TokenBucket;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A neighbouring region's content arriving minutes late after a teleport (handoff brief 123): a region of PBR prims put one reliable <c>GenericStreamingMessage</c> a prim in the circuit's Task
    /// queue at the moment the viewer was first sent the prim, the circuit's 6 MiB limit (1.5 times <c>MAX_TOTAL_QUEUE_SIZE</c>) was crossed and the rest dropped for good, and the region's prim updates, made
    /// only when that queue has run empty, waited behind all of it (7 to 10 minutes at a child agent's throttle). The messages now wait in the circuit's own list and leave a few at a time after the prim updates of
    /// each pull. The circuit here is the real <c>LLClientView</c> over a real <c>LLUDPClient</c>; the pull is run by hand and the queue emptied by hand (there is no socket), as the outgoing loop does.
    /// </summary>
    [TestFixture]
    public class OverridePacingTests
    {
        private const int MaxTotalQueueSize = 4 * 1024 * 1024;

        private Scene m_scene;
        private LLUDPServer m_server;
        private LLUDPClient m_udp;
        private LLClientView m_client;
        private readonly UUID m_owner = UUID.Random();

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(17600, 1000, 1000, null, null, null);
            ConfigSource config = new ConfigSource();
            uint port = 0;
            m_server = new LLUDPServer(IPAddress.Loopback, ref port, 0, false, config);
            m_udp = new LLUDPClient(m_server, new ThrottleRates(config), new TokenBucket(null, 0, 0), 1, UUID.Random(), new IPEndPoint(IPAddress.Loopback, 9), 0, 0);
            m_client = new LLClientView(new IPEndPoint(IPAddress.Loopback, 9), m_scene, m_server, m_udp, m_udp.AgentID, UUID.Random(), 1);
            Field("_hasMadeRegionHandshake").SetValue(m_client, true);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private static FieldInfo Field(string name)
        {
            return typeof(LLClientView).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        }

        /// <summary>Prims with a material on every face and an override that says a good deal on each face: a message of about 1.5 KB, as the log of a large local grid showed.</summary>
        private List<SceneObjectPart> Region(int prims)
        {
            GltfOverride rich = new GltfOverride
            {
                BaseColor = new[] { 1f, 0.5f, 0.25f, 1f },
                BaseColorTexture = Guid.NewGuid(),
                NormalTexture = Guid.NewGuid(),
                MetallicRoughnessTexture = Guid.NewGuid(),
                EmissiveTexture = Guid.NewGuid(),
                Metallic = 0.5f,
                Roughness = 0.25f,
            };
            List<SceneObjectPart> parts = new List<SceneObjectPart>();
            const int perGroup = 100;
            for (int made = 0; made < prims; made += perGroup)
            {
                SceneObjectPart root = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "root", OwnerID = m_owner };
                SceneObjectGroup group = new SceneObjectGroup(root);
                for (int i = 1; i < Math.Min(perGroup, prims - made); i++)
                    group.AddPart(new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(101, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "child" + i, OwnerID = m_owner });
                m_scene.AddNewSceneObject(group, false);
                parts.AddRange(group.GetParts());
            }
            foreach (SceneObjectPart part in parts)
            {
                Assert.That(m_scene.GltfMaterials.SetMaterial(part, -1, new UUID("00000000-0000-0000-0000-000000000001"), rich), Is.EqualTo(GltfChange.Applied));
            }
            return parts;
        }

        /// <summary>What a viewer's first send of a prim does: the update is queued for the pull and the overrides are told.</summary>
        private void FirstSend(SceneObjectPart part)
        {
            m_client.SendPrimitiveToClient(part, 0, part.OffsetPosition, PrimUpdateFlags.FullUpdate);
            m_scene.GltfMaterials.SendOverridesTo(m_client, part);
        }

        /// <summary>One run of the circuit's queue-empty callback for the Task category, as the outgoing loop runs it when the Task queue has run empty.</summary>
        private void Pull()
        {
            typeof(LLClientView).GetMethod("EmptyQueueProcessUpdates", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m_client, new object[] { ThrottleOutPacketTypeFlags.Task });
        }

        /// <summary>What the outgoing loop does at the wire, without the wire: takes every packet out of the Task queue and says what each was.</summary>
        private List<PacketType> Drain()
        {
            object[] outboxes = (object[])typeof(LLUDPClient).GetField("m_packetOutboxes", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(m_udp);
            FieldInfo size = typeof(LLUDPClient).GetField("_currentOutboundQueueSize", BindingFlags.NonPublic | BindingFlags.Instance);
            object task = outboxes[(int)ThrottleOutPacketType.Task];
            MethodInfo dequeue = task.GetType().GetMethod("Dequeue");
            List<PacketType> types = new List<PacketType>();
            while (true)
            {
                object[] args = new object[] { null };
                if (!(bool)dequeue.Invoke(task, args))
                    break;
                OutgoingPacket packet = (OutgoingPacket)args[0];
                types.Add(packet.Type);
                size.SetValue(m_udp, (int)size.GetValue(m_udp) - packet.DataSize);
            }
            return types;
        }

        [Test]
        public void ARegionOfThousandsOfOverridePrimsDoesNotFillTheQueueAndNothingIsLost()
        {
            const int prims = 5500;
            List<SceneObjectPart> parts = Region(prims);

            foreach (SceneObjectPart part in parts)
                FirstSend(part);

            Assert.That(m_udp.OutboundQueueSize, Is.LessThan(MaxTotalQueueSize / 8), "the first send puts nothing in the queue: the messages wait for the pull");

            int peak = 0, objects = 0, overrides = 0, firstObject = -1, lastOverride = -1, packets = 0;
            for (int pull = 0; pull < 100000 && (objects < prims || overrides < prims); pull++)
            {
                Pull();
                peak = Math.Max(peak, m_udp.OutboundQueueSize);
                foreach (PacketType type in Drain())
                {
                    packets++;
                    if (type == PacketType.ObjectUpdate && firstObject < 0)
                        firstObject = packets;
                    if (type == PacketType.GenericStreamingMessage)
                        lastOverride = packets;
                }
                // count by what the pull holds: what is left of each list
                objects = prims - PendingFullUpdates().Count;
                overrides = prims - PendingOverrides().Count;
            }

            Assert.That(PendingFullUpdates(), Is.Empty, "every prim update left");
            Assert.That(PendingOverrides(), Is.Empty, "every override message left: none was dropped for the size of the queue");
            Assert.That(peak, Is.LessThan(MaxTotalQueueSize), "the queue never holds more than its limit (it was 6 MiB at once before)");
            Assert.That(firstObject, Is.GreaterThan(0).And.LessThan(lastOverride), "the region's first object update leaves before its last override message");
        }

        [Test]
        public void AnOverrideNeverLeavesBeforeItsObjectsUpdate()
        {
            List<SceneObjectPart> parts = Region(600);
            foreach (SceneObjectPart part in parts)
                FirstSend(part);

            int pulls = 0;
            while ((PendingFullUpdates().Count > 0 || PendingOverrides().Count > 0) && pulls++ < 10000)
            {
                HashSet<uint> overridesBefore = PendingOverrides();
                Pull();
                HashSet<uint> left = new HashSet<uint>(overridesBefore.Except(PendingOverrides()));
                HashSet<uint> updatesStillWaiting = PendingFullUpdates();
                Assert.That(left.Intersect(updatesStillWaiting), Is.Empty, "an override left while its object's update was still waiting (pull " + pulls + ")");
                Drain();
            }
            Assert.That(PendingOverrides(), Is.Empty);
            Assert.That(pulls, Is.GreaterThan(1), "the messages left over several pulls, a few at a time");
        }

        [Test]
        public void ThePrimsOverridesAreToldOnceHoweverOftenAskedBeforeTheirTurn()
        {
            SceneObjectPart part = Region(1)[0];
            FirstSend(part);
            m_scene.GltfMaterials.SendOverridesTo(m_client, part);
            m_scene.GltfMaterials.SendOverridesTo(m_client, part);

            Assert.That(PendingOverrides(), Is.EquivalentTo(new[] { part.LocalId }));
        }

        [Test]
        public void AnOverrideThatCannotBeMadeCostsTheOthersNothing()
        {
            List<SceneObjectPart> parts = Region(10);
            foreach (SceneObjectPart part in parts)
                m_scene.GltfMaterials.SendOverridesTo(m_client, part);   // the objects were told long ago: only the messages wait
            parts[3].Shape = null;   // a prim that is gone from under the pull: its message cannot be made

            int told = 0;
            for (int pull = 0; pull < 20; pull++)
            {
                Pull();
                told += Drain().Count(type => type == PacketType.GenericStreamingMessage);
            }

            Assert.That(told, Is.EqualTo(parts.Count - 1), "the nine others were told, each once");
            Assert.That(PendingOverrides(), Is.Empty, "the failed one is not tried again for ever either");
        }

        [Test]
        public void AnOverrideWaitingForItsTurnIsDroppedWithTheKillOfItsObject()
        {
            List<SceneObjectPart> parts = Region(50);
            foreach (SceneObjectPart part in parts)
                FirstSend(part);
            SceneObjectPart killed = parts[40];
            Assert.That(PendingOverrides(), Does.Contain(killed.LocalId));

            m_client.SendKillObject(m_scene.RegionInfo.RegionHandle, killed.LocalId);

            Assert.That(PendingOverrides(), Does.Not.Contain(killed.LocalId), "the kill took its override with its update: the viewer is not told of a prim it was told is gone");
            Assert.That(PendingOverrides().Count, Is.EqualTo(parts.Count - 1));

            // and one that is queued again after a non-permanent kill (an object that comes back into view) is sent as any other
            m_client.SendNonPermanentKillObject(m_scene.RegionInfo.RegionHandle, parts[41].LocalId);
            Assert.That(PendingOverrides(), Does.Not.Contain(parts[41].LocalId));
            FirstSend(parts[41]);
            Assert.That(PendingOverrides(), Does.Contain(parts[41].LocalId));
        }

        [Test]
        public void ThePauseForACrossingKeepsWhatWaitsAsItKeepsThePrimUpdatesAndTheResumeLetsItGoExceptTheObjectsLeftOut()
        {
            List<SceneObjectPart> parts = Region(30);
            foreach (SceneObjectPart part in parts)
                FirstSend(part);

            m_client.PauseUpdatesAndFlush().Wait(5000);
            Pull();
            Assert.That(PendingFullUpdates().Count, Is.EqualTo(parts.Count), "a paused circuit converts no prim update");
            Assert.That(PendingOverrides().Count, Is.EqualTo(parts.Count), "and none of the messages that follow them");
            Assert.That(Drain(), Is.Empty);

            m_client.ResumeUpdates(new[] { parts[0].LocalId });
            for (int i = 0; i < 100 && (PendingFullUpdates().Count > 0 || PendingOverrides().Count > 0); i++)
            {
                Pull();
                Drain();
            }
            Assert.That(PendingOverrides(), Is.Empty);
            Assert.That(PendingFullUpdates(), Is.Empty);
        }

        private HashSet<uint> PendingFullUpdates()
        {
            object list = Field("m_primFullUpdates").GetValue(m_client);
            HashSet<uint> ids = new HashSet<uint>();
            foreach (object update in (System.Collections.IEnumerable)list)
                ids.Add(((SceneObjectPart)update.GetType().GetField("Part").GetValue(update)).LocalId);
            return ids;
        }

        private HashSet<uint> PendingOverrides()
        {
            FieldInfo field = Field("m_pendingOverrides");   // the list the messages wait in
            if (field == null)
                return new HashSet<uint>();
            return new HashSet<uint>(((IEnumerable<SceneObjectPart>)field.GetValue(m_client)).Select(p => p.LocalId));
        }
    }
}
