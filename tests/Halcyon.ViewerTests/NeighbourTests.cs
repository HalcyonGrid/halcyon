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
            int x = TestGrid.UniqueRegionX();
            m_nameA = "Neighbour A " + x;
            m_nameB = "Neighbour B " + (x + 1);
            m_regionB = await World.StartRegion(m_nameB, x + 1, config => { });
            m_regionA = await World.StartRegion(m_nameA, x, config => { });
        }

        [Test]
        public async Task AViewerIsToldAboutTheNeighbourAndItsCircuitReachesIt()
        {
            ViewerAccount account = await World.CreateReturningAccount();

            EventQueueTap tap = null;
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account, "uri:" + m_nameA + "&128&128&30", client => tap = EventQueueTap.Attach(client, connectNeighbours: true)))
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(40);
                while (viewer.Client.Network.Simulators.Count < 2 && DateTime.UtcNow < deadline)
                    await Task.Delay(100);

                Assert.That(viewer.Client.Network.Simulators.Count, Is.EqualTo(2), "the viewer connected to the neighbour. Event queue messages: " + tap.Names() + "\n" + m_regionA.OutputTail() + "\n" + m_regionB.OutputTail());

                // The neighbour told the first region the viewer arrived, so it answered at once: not a 500 after the ten seconds it waits.
                await Task.Delay(500);
                Assert.That(m_regionA.OutputTail(), Does.Not.Contain("Waiting for viewer connection"));

                // And each of the two messages came once: the viewer's acknowledgements keep the queue from sending a batch again (ADR 0030 decision 10).
                Assert.That(tap.Messages.Count(m => m.Name == "EnableSimulator"), Is.EqualTo(1), tap.Names());
                Assert.That(tap.Messages.Count(m => m.Name == "EstablishAgentCommunication"), Is.EqualTo(1), tap.Names());
            }
        }
    }
}
