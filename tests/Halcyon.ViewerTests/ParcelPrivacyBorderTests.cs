using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Messages.Linden;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Two viewers and a closed parcel at a region border (ADR 0049): one stands on open land in the first region, the other flies over the border and back. Each viewer's own messages say whom it has drawn, by a
    /// viewer's rules: a full update draws the avatar as the object of the region that sent it, and only a kill of that object from that region takes it away.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ParcelPrivacyBorderTests
    {
        // The closed strip lies along the second region's west border. An avatar that crosses at ClosedY arrives on it, one that crosses at OpenY arrives on the open land south of it.
        private const int StripWest = 0, StripSouth = 96, StripEast = 64, StripNorth = 160;
        private const int ClosedY = 128, OpenY = 40;

        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private ChildProcess m_regionA, m_regionB;
        private string m_nameA, m_nameB;

        [OneTimeSetUp]
        public async Task StartTwoNeighboursWithAClosedStripBetweenThem()
        {
            int x = TestGrid.UniqueRegionXBlock(6) + 2;   // two unused locations on each side
            m_nameA = "Privacy A " + x;
            m_nameB = "Privacy B " + (x + 1);
            m_regionB = await World.StartRegion(m_nameB, x + 1, config => config.Configs["Startup"].Set("allow_grid_gods", true));
            m_regionA = await World.StartRegion(m_nameA, x, config => { });

            ViewerAccount god = await World.CreateReturningAccount();
            await GodRezObjectTests.SetGodLevel(god, 200);
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, god, "uri:" + m_nameB + "&128&128&30"))
                await CloseTheStrip(viewer);
        }

        private string Logs() { return World.Logs(m_regionA) + "\n" + World.Logs(m_regionB); }

        private async Task CloseTheStrip(ViewerSession viewer)
        {
            GridClient client = viewer.Client;
            Simulator sim = client.Network.CurrentSim;
            Dictionary<int, Parcel> answers = new Dictionary<int, Parcel>();
            client.Parcels.ParcelProperties += (s, e) =>
            {
                lock (answers)
                    answers[e.SequenceID] = e.Parcel;
            };

            async Task<Parcel> At(float x, float y, int sequence)
            {
                client.Parcels.RequestParcelProperties(sim, y + 1, x + 1, y, x, sequence, false);
                Parcel found = null;
                await LoginTests.WaitFor(() => { lock (answers) return answers.TryGetValue(sequence, out found); }, "the parcel at " + x + ", " + y);
                return found;
            }

            Parcel whole = await At(StripWest + 8, StripSouth + 8, 7001);
            client.Parcels.ParcelSubdivide(sim, StripWest, StripSouth, StripEast, StripNorth);

            Parcel strip = null;
            for (int sequence = 7002; sequence < 7022 && (strip == null || strip.Area == whole.Area); sequence++)
            {
                await Task.Delay(500);
                strip = await At(StripWest + 8, StripSouth + 8, sequence);
            }
            Assert.That(strip.Area, Is.EqualTo((StripEast - StripWest) * (StripNorth - StripSouth)), "the strip is a parcel of its own\n" + World.Logs(m_regionB));

            OSDMap update = new ParcelPropertiesUpdateMessage
            {
                LocalID = strip.LocalID, Name = "Closed strip", Desc = "", MusicURL = "", MediaURL = "", MediaDesc = "", MediaType = "", ParcelFlags = strip.Flags, Landing = strip.Landing, Category = strip.Category,
            }.Serialize();
            update["see_avs"] = false;
            LlsdResponse answer = await viewer.PostCapability("ParcelPropertiesUpdate", update);
            Assert.That(answer.Status, Is.EqualTo(HttpStatusCode.OK), World.Logs(m_regionB));

            Assert.That((await At(StripWest + 8, StripSouth + 8, 7100)).SeeAVs, Is.False, "the strip is closed\n" + World.Logs(m_regionB));
            Assert.That((await At(StripWest + 8, OpenY, 7101)).SeeAVs, Is.True, "the land south of it is open\n" + World.Logs(m_regionB));
        }

        /// <summary>A viewer, and whom it has drawn.</summary>
        private sealed class Agent : IAsyncDisposable
        {
            private readonly object m_lock = new object();
            private readonly Dictionary<UUID, (ulong Region, uint LocalId)> m_drawn = new Dictionary<UUID, (ulong, uint)>();
            private readonly List<UUID> m_lost = new List<UUID>();

            public ViewerSession Viewer { get; private set; }
            public GridClient Client { get { return Viewer.Client; } }
            public UUID Id { get { return Viewer.Account.Id; } }
            public string Region { get { return Client.Network.CurrentSim?.Name; } }

            public static async Task<Agent> Enter(string region, int x, int y, string neighbour)
            {
                Agent agent = new Agent();
                ViewerAccount account = await World.CreateReturningAccount();
                agent.Viewer = await ViewerSession.LogIn(World, account, "uri:" + region + "&" + x + "&" + y + "&30", client =>
                {
                    EventQueueTap.Attach(client, connectNeighbours: true);
                    client.Self.Movement.Camera.Far = 256f;
                    client.Network.RegisterCallback(PacketType.ObjectUpdate, agent.OnObjectUpdate);
                    client.Network.RegisterCallback(PacketType.KillObject, agent.OnKill);
                });
                Assert.That(await EventQueueTap.WaitForSimulator(agent.Client, neighbour), Is.Not.Null, "the viewer did not connect to " + neighbour + "\n" + World.Logs());
                return agent;
            }

            private void OnObjectUpdate(object sender, PacketReceivedEventArgs e)
            {
                foreach (ObjectUpdatePacket.ObjectDataBlock block in ((ObjectUpdatePacket)e.Packet).ObjectData)
                {
                    if (block.PCode != (byte)PCode.Avatar)
                        continue;
                    lock (m_lock)
                        m_drawn[block.FullID] = (e.Simulator.Handle, block.ID);
                }
            }

            private void OnKill(object sender, PacketReceivedEventArgs e)
            {
                foreach (KillObjectPacket.ObjectDataBlock block in ((KillObjectPacket)e.Packet).ObjectData)
                {
                    lock (m_lock)
                    {
                        foreach (UUID avatar in m_drawn.Where(d => d.Value == (e.Simulator.Handle, block.ID)).Select(d => d.Key).ToArray())
                        {
                            m_drawn.Remove(avatar);
                            m_lost.Add(avatar);
                        }
                    }
                }
            }

            public bool Draws(Agent other) { lock (m_lock) return m_drawn.ContainsKey(other.Id); }

            /// <summary>How many times this viewer had the other avatar drawn and was told to take it away.</summary>
            public int Lost(Agent other) { lock (m_lock) return m_lost.Count(id => id == other.Id); }

            /// <summary>Flies east or west with the key held down until this viewer's region is the named one, then lets the key go and hovers.</summary>
            public async Task FlyTo(string region, bool east)
            {
                AgentManager.AgentMovement movement = Client.Self.Movement;
                movement.UpdateInterval = 0;   // the updates are sent from here

                void Send(bool forward)
                {
                    movement.BodyRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, east ? 0f : (float)Math.PI);
                    movement.HeadRotation = movement.BodyRotation;
                    movement.Camera.SetPositionOrientation(Client.Self.SimPosition + new Vector3(0, 0, 1), 0f, 0f, east ? 0f : (float)Math.PI);
                    movement.ResetControlFlags();
                    movement.AtPos = forward;
                    movement.Fly = true;
                    movement.SendUpdate(false);
                }

                DateTime deadline = DateTime.UtcNow.AddSeconds(60);
                while (Region != region)
                {
                    Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "the avatar did not reach " + region + ": it is in " + Region + " at " + Client.Self.SimPosition + "\n" + World.Logs());
                    Send(true);
                    await Task.Delay(200);
                }
                for (int i = 0; i < 5; i++)
                {
                    Send(false);
                    await Task.Delay(200);
                }
            }

            public async ValueTask DisposeAsync() { await Viewer.DisposeAsync(); }
        }

        private async Task Eventually(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            while (!condition())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "not so 15 s later: " + what + "\n" + Logs());
                await Task.Delay(100);
            }
        }

        [Test]
        public async Task AnAvatarThatCrossesOntoAClosedParcelLeavesTheViewOfTheOneItLeftBehindAndComesBackWithTheWayBack()
        {
            await using Agent watcher = await Agent.Enter(m_nameA, 232, ClosedY - 4, m_nameB);
            await using Agent walker = await Agent.Enter(m_nameA, 244, ClosedY, m_nameB);
            await Eventually(() => watcher.Draws(walker) && walker.Draws(watcher), "both on open land in one region: each draws the other");

            await walker.FlyTo(m_nameB, east: true);
            await Eventually(() => !watcher.Draws(walker), "the one left behind no longer draws the avatar on the closed parcel next door");
            await Eventually(() => !walker.Draws(watcher), "the avatar on the closed parcel no longer draws the one left behind");

            // Neither moves now, and neither comes back into view.
            await Task.Delay(3000);
            Assert.That(watcher.Draws(walker), Is.False, "still hidden from the one left behind\n" + Logs());
            Assert.That(walker.Draws(watcher), Is.False, "still hidden from the one on the closed parcel\n" + Logs());

            await walker.FlyTo(m_nameA, east: false);
            await Eventually(() => watcher.Draws(walker), "back on open land: the watcher draws the walker again");
            await Eventually(() => walker.Draws(watcher), "back on open land: the walker draws the watcher again");
        }

        [Test]
        public async Task AnAvatarThatCrossesOntoOpenLandStaysInViewThroughout()
        {
            await using Agent watcher = await Agent.Enter(m_nameA, 232, OpenY - 4, m_nameB);
            await using Agent walker = await Agent.Enter(m_nameA, 244, OpenY, m_nameB);
            await Eventually(() => watcher.Draws(walker) && walker.Draws(watcher), "both on open land in one region: each draws the other");
            int watcherLost = watcher.Lost(walker), walkerLost = walker.Lost(watcher);

            await walker.FlyTo(m_nameB, east: true);
            await Task.Delay(3000);
            await walker.FlyTo(m_nameA, east: false);
            await Task.Delay(3000);

            Assert.That(watcher.Draws(walker) && walker.Draws(watcher), Is.True, "each still draws the other\n" + Logs());
            Assert.That(watcher.Lost(walker), Is.EqualTo(watcherLost), "the watcher was never told to take the walker away\n" + Logs());
            Assert.That(walker.Lost(watcher), Is.EqualTo(walkerLost), "the walker was never told to take the watcher away\n" + Logs());
        }
    }
}
