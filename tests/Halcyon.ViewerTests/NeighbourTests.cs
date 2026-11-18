using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A viewer in a region with a neighbour next door (ADR 0030, handoff brief 31 stage 2c): the first region tells the viewer about the neighbour on the event queue
    /// (<c>EnableSimulator</c>, then <c>EstablishAgentCommunication</c> with the neighbour's seed capability), the viewer connects its circuit to the neighbour, and the first
    /// region, which waits for the neighbour to say the viewer arrived, is told it did. No proxy here: this is the neighbour mechanism the TLS layout is compared with
    /// (<see cref="TlsViewerTests"/>). What the harness's client does not do for itself is <see cref="EventQueueTap"/>'s note.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class NeighbourTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private ChildProcess m_regionA;
        private ChildProcess m_regionB;
        private string m_nameA, m_nameB;

        [OneTimeSetUp]
        public async Task StartTwoNeighbours()
        {
            int x = TestGrid.UniqueRegionXBlock(6) + 2;   // two unused locations on each side
            m_nameA = "Neighbour A " + x;
            m_nameB = "Neighbour B " + (x + 1);
            m_regionB = await World.StartRegion(m_nameB, x + 1, config => { });
            m_regionA = await World.StartRegion(m_nameA, x, config => { });
        }

        /// <summary>How many times the first region has logged that the neighbour never got the viewer's circuit.</summary>
        private int Waits()
        {
            return System.Text.RegularExpressions.Regex.Matches(m_regionA.Output(), "Waiting for viewer connection").Count;
        }

        /// <summary>
        /// The failure the stage 2a worker saw ('[REMOTEPRESENCE] Waiting for viewer connection ... failed: (500)' from the neighbour, a viewer that never reached it) is this: LibreMetaverse
        /// 3.3.0 is told about the neighbour and does not connect to it, the neighbour waits ten seconds for a circuit and answers the first region 500, and the first region asks again.
        /// It is the harness's client and not the region: the test below, whose client connects as a real viewer does, has no wait. If LibreMetaverse learns to connect by itself this test
        /// fails, and <see cref="EventQueueTap"/>'s connecting can go.
        /// </summary>
        [Test]
        public async Task LibreMetaverseDoesNotConnectToTheNeighbourByItselfSoTheNeighbourWaitsForACircuitThatDoesNotComeAndAnswersNo()
        {
            ViewerAccount account = await World.CreateReturningAccount();

            int before = Waits();
            EventQueueTap tap = null;
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account, "uri:" + m_nameA + "&128&128&30", client => tap = EventQueueTap.Attach(client, connectNeighbours: false)))
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(40);
                while (Waits() == before && DateTime.UtcNow < deadline)
                    await Task.Delay(250);

                Assert.That(tap.Names(), Does.Contain("EnableSimulator").And.Contain("EstablishAgentCommunication"), "the region told the viewer");
                Assert.That(viewer.Client.Network.Simulators.Count, Is.EqualTo(1), "and the client did not connect to the neighbour");
                Assert.That(Waits(), Is.GreaterThan(before), "so the neighbour answered 500 after its wait");
            }
        }

        [Test]
        public async Task AViewerIsToldAboutTheNeighbourAndItsCircuitReachesIt()
        {
            ViewerAccount account = await World.CreateReturningAccount();

            int before = Waits();
            EventQueueTap tap = null;
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account, "uri:" + m_nameA + "&128&128&30", client => tap = EventQueueTap.Attach(client, connectNeighbours: true)))
            {
                Assert.That(await EventQueueTap.WaitForSimulator(viewer.Client, m_nameB), Is.Not.Null,
                    "the viewer connected to the neighbour. Event queue messages: " + tap.Names() + "\n" + m_regionA.OutputTail() + "\n" + m_regionB.OutputTail());

                // The neighbour told the first region the viewer arrived, so it answered at once: not a 500 after the ten seconds it waits.
                await Task.Delay(500);
                Assert.That(Waits(), Is.EqualTo(before));

                // And each region was named once: the viewer's acknowledgements keep the queue from sending a batch again (ADR 0030 decision 10).
                Assert.That(tap.EnabledEndpoints(), Is.Unique, tap.Names());
                Assert.That(tap.Messages.Count(m => m.Name == "EstablishAgentCommunication"), Is.EqualTo(tap.EnabledEndpoints().Length), tap.Names());
            }
        }
    }
}
