using System;
using System.Net;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// <see cref="EventQueueTap"/> connects to a neighbour whichever of its two event queue messages its callbacks see first (brief 122): LibreMetaverse runs them on thread-pool work
    /// items, so <c>EstablishAgentCommunication</c> can be seen before <c>EnableSimulator</c>, and the tap used to drop it and never connect. The tests need no grid.
    /// </summary>
    [TestFixture]
    public class EventQueueTapOrderTests
    {
        private static readonly Uri Seed = new Uri("https://neighbour/seed");
        private static readonly IPEndPoint Neighbour = new IPEndPoint(IPAddress.Parse("127.0.0.1"), 9001);

        [Test]
        public void TheRegionIsEnabledFirstAndTheSeedThenConnects()
        {
            EventQueueTap tap = new EventQueueTap();

            Assert.That(tap.Enabled(Neighbour, 42), Is.Empty, "nothing to connect to without a seed");
            (IPAddress Address, ushort Port, ulong Handle, Uri Seed)? connection = tap.Established(Neighbour, Seed);

            Assert.That(connection, Is.Not.Null);
            Assert.That(connection.Value.Port, Is.EqualTo(9001));
            Assert.That(connection.Value.Handle, Is.EqualTo(42UL));
            Assert.That(connection.Value.Seed, Is.EqualTo(Seed));
        }

        [Test]
        public void TheSeedComesFirstAndIsKeptUntilTheRegionIsEnabled()
        {
            EventQueueTap tap = new EventQueueTap();

            Assert.That(tap.Established(Neighbour, Seed), Is.Null, "the handle is not known yet");
            var connections = tap.Enabled(Neighbour, 42);

            Assert.That(connections, Has.Length.EqualTo(1));
            Assert.That(connections[0].Handle, Is.EqualTo(42UL));
            Assert.That(connections[0].Seed, Is.EqualTo(Seed));
            Assert.That(tap.Enabled(Neighbour, 42), Is.Empty, "and it connects once");
        }

        [Test]
        public void ARegionIsMatchedByItsAddressAndNotByAnother()
        {
            EventQueueTap tap = new EventQueueTap();
            IPEndPoint other = new IPEndPoint(IPAddress.Parse("127.0.0.1"), 9002);

            Assert.That(tap.Established(other, new Uri("https://other/seed")), Is.Null);
            Assert.That(tap.Enabled(Neighbour, 42), Is.Empty);
            Assert.That(tap.Enabled(other, 43), Has.Length.EqualTo(1));
        }
    }
}
