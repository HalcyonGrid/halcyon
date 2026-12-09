using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The route <c>/region2/access</c> (ADR 0050 point 4, handoff brief 63d-c stage C3): a <c>PUT</c> is a push of a neighbour's snapshot, a <c>GET /region2/access/&lt;holder&gt;/&lt;started&gt;/&lt;sequence&gt;</c> is the
    /// holder's version check. Every check of an interregion route, in the order of <c>ChatRelayEndpoint</c>'s: the grid key from the headers before the body is read (401), the body bound refused unread (413), the body
    /// read (400), the sender a neighbour by handle (403) and registered with the grid (403), no more than a few calls a second from one sender (429). Real regions on real sockets, a raw request by hand.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class AccessCopyRouteTests
    {
        private const long Huge = 10L * 1024 * 1024 * 1024;

        private AccessCopyPair m_pair;
        private Scene m_east;      // the receiver, the holder of a copy
        private Scene m_west;      // the sender, the owner of the land
        private int m_port;

        [SetUp]
        public void SetUp()
        {
            m_pair = new AccessCopyPair();
            m_west = m_pair.West.Scene;
            m_east = m_pair.East.Scene;
            m_port = AccessCopyPair.Port(m_east);
        }

        [TearDown]
        public void TearDown()
        {
            m_pair.Dispose();
        }

        private static string[] Headers(string key, long length)
        {
            string type = "Content-Type: application/octet-stream";
            string len = "Content-Length: " + length;
            return key == null ? new[] { type, len } : new[] { "Authorization: " + Util.GenerateHttpAuthorization(key), type, len };
        }

        private AccessSnapshot SnapshotOf(Scene owner, int facingX = 1, int facingY = 0, long sequence = 1)
        {
            return owner.BuildAccessSnapshot(facingX, facingY, sequence, startedUtcTicks: owner.AccessStartedUtcTicks);
        }

        private Task<(int Status, string Body)> Put(byte[] body, string key = AccessCopyPair.GridKey, int? port = null)
        {
            return RawHttp.Send(port ?? m_port, "PUT", AccessCopy.Path, Headers(key, body.Length), body);
        }

        private Task<(int Status, string Body)> Get(string path, string key = AccessCopyPair.GridKey)
        {
            return RawHttp.Send(m_port, "GET", path, Headers(key, 0), null);
        }

        private string CheckPath(ulong holder, long started, long sequence)
        {
            return AccessCopy.Path + "/" + holder + "/" + started + "/" + sequence;
        }

        // ---- the order of the checks, for a push

        [Test]
        public async Task AMissingKeyIsRefusedFromTheHeadersBeforeTheBodyIsRead()
        {
            // the body is declared and never sent: a handler that read it first would hang
            (int status, _) = await RawHttp.Send(m_port, "PUT", AccessCopy.Path, Headers(null, Huge), null);

            Assert.That(status, Is.EqualTo(401));
        }

        [Test]
        public async Task AWrongKeyIsRefusedFromTheHeadersBeforeTheBodyIsRead()
        {
            (int status, _) = await RawHttp.Send(m_port, "PUT", AccessCopy.Path, Headers("not-the-key", Huge), null);

            Assert.That(status, Is.EqualTo(401));
            Assert.That(m_east.AccessCopies.TryGet(m_west.RegionInfo.RegionHandle, out _), Is.False);
        }

        [Test]
        public async Task ABodyOverTheBoundIsRefusedUnreadAsTooLargeOnceTheKeyIsRight()
        {
            (int status, _) = await RawHttp.Send(m_port, "PUT", AccessCopy.Path, Headers(AccessCopyPair.GridKey, InterregionBounds.AccessCopyBytes + 1), null);

            Assert.That(status, Is.EqualTo(413));
        }

        [Test]
        public void TheBoundIsOneMebibyte()
        {
            Assert.That(InterregionBounds.AccessCopyBytes, Is.EqualTo(1024 * 1024));
        }

        [Test]
        public async Task ABodyThatIsNotASnapshotIsRefusedAsInvalid()
        {
            (int status, _) = await Put(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF });

            Assert.That(status, Is.EqualTo(400));
        }

        [Test]
        public async Task ASnapshotThatNoSoundSenderWritesIsRefusedAsInvalid()
        {
            AccessCopyMessage message = SnapshotOf(m_west).ToMessage();
            message.CellParcel[2] = 30000;

            (int status, _) = await Put(AccessCopyWire.Write(message));

            Assert.That(status, Is.EqualTo(400));
            Assert.That(m_east.AccessCopies.TryGet(m_west.RegionInfo.RegionHandle, out _), Is.False);
        }

        // ---- the sender

        [Test]
        public async Task APushFromARegisteredNeighbourIsTaken()
        {
            (int status, string word) = await Put(AccessCopyWire.Write(SnapshotOf(m_west)));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(word, Is.EqualTo("OK"));
            Assert.That(m_east.AccessCopies.TryGet(m_west.RegionInfo.RegionHandle, out AccessSnapshot held), Is.True);
            Assert.That(held.RegionHandle, Is.EqualTo(m_west.RegionInfo.RegionHandle));
            Assert.That(m_east.AccessCopyService.PushesTaken, Is.EqualTo(1));
        }

        [Test]
        public async Task APushFromARegionTheGridDoesNotKnowIsRefused()
        {
            // a location next door the grid has not registered: the snapshot says it is from there
            AccessSnapshot snapshot = SnapshotOf(m_west);
            AccessCopyMessage message = snapshot.ToMessage();
            message.RegionHandle = Util.RegionHandleFromLocation(1002, 1000);
            message.FacingX = -1;   // the band of a region at the east of this one that faces it
            AccessSnapshot.BandFor(-1, 0, message.BandWidth, out int bandX, out int bandY, out int bandWidth, out int bandHeight);
            (message.BandX, message.BandY, message.BandWidth, message.BandHeight) = (bandX, bandY, bandWidth, bandHeight);

            (int status, _) = await Put(AccessCopyWire.Write(message));

            Assert.That(status, Is.EqualTo(403));
            Assert.That(m_east.AccessCopies.TryGet(message.RegionHandle, out _), Is.False);
        }

        [Test]
        public async Task ARegisteredRegionThatIsNotANeighbourIsRefused()
        {
            // registered with the grid, two regions away
            ulong far = Util.RegionHandleFromLocation(1003, 1000);
            m_pair.Introduce(m_east, m_west);
            RegionInfo record = new RegionInfo { ExternalHostName = "127.0.0.1", HttpPort = 9, RegionID = UUID.Random(), RegionLocX = 1003, RegionLocY = 1000, InternalEndPoint = m_east.RegionInfo.InternalEndPoint };
            m_east.SurroundingRegions.Registered = new RegisteredRegions(() => new System.Collections.Generic.List<SimpleRegionInfo> { record, AccessCopyPair.Record(m_west) });
            AccessCopyMessage message = SnapshotOf(m_west).ToMessage();
            message.RegionHandle = far;

            (int status, _) = await Put(AccessCopyWire.Write(message));

            Assert.That(status, Is.EqualTo(403));
            Assert.That(m_east.AccessCopies.TryGet(far, out _), Is.False);
        }

        [Test]
        public async Task TheRegionItselfIsNotANeighbour()
        {
            AccessCopyMessage message = SnapshotOf(m_west).ToMessage();
            message.RegionHandle = m_east.RegionInfo.RegionHandle;

            (int status, _) = await Put(AccessCopyWire.Write(message));

            Assert.That(status, Is.EqualTo(403));
            Assert.That(m_east.AccessCopies.TryGet(m_east.RegionInfo.RegionHandle, out _), Is.False);
        }

        [Test]
        public async Task ASnapshotOfTheSideThatDoesNotFaceThisRegionIsRefused()
        {
            // the west region's band for a neighbour to its west, sent to the region at its east
            (int status, _) = await Put(AccessCopyWire.Write(SnapshotOf(m_west, facingX: -1)));

            Assert.That(status, Is.EqualTo(403));
            Assert.That(m_east.AccessCopies.TryGet(m_west.RegionInfo.RegionHandle, out _), Is.False);
        }

        [Test]
        public async Task ANeighbourThatIsNotYetKnownAsUpButIsRegisteredIsTaken()
        {
            // the push may arrive before this region has heard the neighbour's up message: the grid's record is enough
            using (AccessCopyPair quiet = new AccessCopyPair(introduce: false))
            {
                quiet.East.Scene.SurroundingRegions.Registered = new RegisteredRegions(() => new System.Collections.Generic.List<SimpleRegionInfo> { AccessCopyPair.Record(quiet.West.Scene) });
                AccessCopyMessage message = SnapshotOf(quiet.West.Scene).ToMessage();

                (int status, _) = await Put(AccessCopyWire.Write(message), port: AccessCopyPair.Port(quiet.East.Scene));

                Assert.That(status, Is.EqualTo(200));
                Assert.That(quiet.East.Scene.AccessCopies.TryGet(quiet.West.Scene.RegionInfo.RegionHandle, out _), Is.True);
            }
        }

        [Test]
        public async Task AnOlderPushIsAnsweredOkAndDropped()
        {
            await Put(AccessCopyWire.Write(SnapshotOf(m_west, sequence: 5)));

            (int status, string word) = await Put(AccessCopyWire.Write(SnapshotOf(m_west, sequence: 4)));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(word, Is.EqualTo("Older"));
            m_east.AccessCopies.TryGet(m_west.RegionInfo.RegionHandle, out AccessSnapshot held);
            Assert.That(held.Sequence, Is.EqualTo(5));
            Assert.That(m_east.AccessCopyService.PushesTaken, Is.EqualTo(1));
            Assert.That(m_east.AccessCopyService.PushesDropped, Is.EqualTo(1));
        }

        // ---- the rate

        [Test]
        public async Task NoMoreThanTheBurstFromOneSenderInOneMoment()
        {
            int ok = 0, slow = 0;
            for (int i = 0; i < AccessCopy.InboundBurst + 4; i++)
            {
                (int status, _) = await Put(AccessCopyWire.Write(SnapshotOf(m_west, sequence: i + 1)));
                if (status == 200) ok++;
                else if (status == 429) slow++;
            }

            Assert.That(ok, Is.EqualTo(AccessCopy.InboundBurst));
            Assert.That(slow, Is.EqualTo(4));
        }

        [Test]
        public async Task TheAllowanceComesBackWithTime()
        {
            for (int i = 0; i < AccessCopy.InboundBurst; i++)
                await Put(AccessCopyWire.Write(SnapshotOf(m_west, sequence: i + 1)));
            (int refused, _) = await Put(AccessCopyWire.Write(SnapshotOf(m_west, sequence: 100)));

            m_pair.Advance(1000);
            (int again, _) = await Put(AccessCopyWire.Write(SnapshotOf(m_west, sequence: 101)));

            Assert.That(refused, Is.EqualTo(429));
            Assert.That(again, Is.EqualTo(200));
        }

        // ---- the version check

        [Test]
        public async Task ACheckWithoutTheKeyIsRefused()
        {
            (int status, _) = await RawHttp.Send(AccessCopyPair.Port(m_west), "GET", CheckPath(m_east.RegionInfo.RegionHandle, 0, 0), Headers(null, Huge), null);

            Assert.That(status, Is.EqualTo(401));
        }

        [Test]
        public async Task ACheckFromARegionTheGridDoesNotKnowIsRefused()
        {
            ulong stranger = Util.RegionHandleFromLocation(1002, 1000);

            (int status, _) = await RawHttp.Send(AccessCopyPair.Port(m_west), "GET", CheckPath(stranger, 0, 0), Headers(AccessCopyPair.GridKey, 0), null);

            Assert.That(status, Is.EqualTo(403));
        }

        [Test]
        public async Task ACheckFromARegionThatIsNotANeighbourIsRefused()
        {
            RegionInfo record = new RegionInfo { ExternalHostName = "127.0.0.1", HttpPort = 9, RegionID = UUID.Random(), RegionLocX = 1003, RegionLocY = 1000, InternalEndPoint = m_west.RegionInfo.InternalEndPoint };
            m_west.SurroundingRegions.Registered = new RegisteredRegions(() => new System.Collections.Generic.List<SimpleRegionInfo> { record, AccessCopyPair.Record(m_east) });

            (int status, _) = await RawHttp.Send(AccessCopyPair.Port(m_west), "GET", CheckPath(record.RegionHandle, 0, 0), Headers(AccessCopyPair.GridKey, 0), null);

            Assert.That(status, Is.EqualTo(403));
        }

        [TestCase("/region2/access")]
        [TestCase("/region2/access/")]
        [TestCase("/region2/access/x/1/1")]
        [TestCase("/region2/access/1/x/1")]
        [TestCase("/region2/access/1/1/x")]
        [TestCase("/region2/access/1/1")]
        [TestCase("/region2/access/1/1/1/1")]
        [TestCase("/region2/access/-1/1/1")]
        public async Task ACheckWhoseVersionIsNotNumbersIsRefusedAsInvalid(string path)
        {
            (int status, _) = await RawHttp.Send(AccessCopyPair.Port(m_west), "GET", path, Headers(AccessCopyPair.GridKey, 0), null);

            Assert.That(status, Is.EqualTo(400));
        }

        [Test]
        public async Task ACheckWithTheVersionTheOwnerHoldsIsAnsweredTheSameWithNoBody()
        {
            ulong holder = m_east.RegionInfo.RegionHandle;
            AccessCopyPair.Pump(m_west);   // the push to the holder
            Assert.That(m_east.AccessCopies.TryGetVersion(m_west.RegionInfo.RegionHandle, out long started, out long sequence), Is.True);

            (int status, string body) = await RawHttp.Send(AccessCopyPair.Port(m_west), "GET", CheckPath(holder, started, sequence), Headers(AccessCopyPair.GridKey, 0), null);

            Assert.That(status, Is.EqualTo(204));
            Assert.That(body, Is.Empty);
        }

        [Test]
        public async Task ACheckWithAnotherVersionIsAnsweredTheCurrentSnapshot()
        {
            ulong holder = m_east.RegionInfo.RegionHandle;
            AccessCopyPair.Pump(m_west);
            m_east.AccessCopies.TryGetVersion(m_west.RegionInfo.RegionHandle, out long started, out long sequence);

            (int status, string body) = await RawHttp.Send(AccessCopyPair.Port(m_west), "GET", CheckPath(holder, started, sequence - 1), Headers(AccessCopyPair.GridKey, 0), null);

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body, Is.Not.Empty);
        }

        // ---- the route is the grid's own: no other verb

        [Test]
        public async Task AVerbThePathDoesNotTakeIsNotFound()
        {
            (int status, _) = await RawHttp.Send(m_port, "POST", AccessCopy.Path, Headers(AccessCopyPair.GridKey, 0), null);

            Assert.That(status, Is.EqualTo(404));
        }
    }
}
