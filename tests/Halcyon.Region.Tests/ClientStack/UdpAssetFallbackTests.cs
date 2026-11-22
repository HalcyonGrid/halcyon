using System;
using System.Net;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.ClientStack.LindenUDP;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.ClientStack
{
    /// <summary>
    /// The narrow UDP path that answers an asset-by-id TransferRequest (source type 2) after brief 19 retired the general one (docs/legacy-viewer-paths.md item 2): only for an agent that has not
    /// fetched its seed capability yet, within 60 seconds, or whose capabilities have no ViewerAsset. An agent that has ViewerAsset and knows it is answered with the missing-asset error.
    /// </summary>
    [TestFixture]
    public class UdpAssetFallbackTests
    {
        private static uint s_port = 9300;

        private sealed class FakeTimeProvider : TimeProvider
        {
            private DateTimeOffset m_now = new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
            private long m_ticks;
            public override long TimestampFrequency { get { return 1000; } }
            public override long GetTimestamp() { return m_ticks; }
            public override DateTimeOffset GetUtcNow() { return m_now; }
            public void Advance(TimeSpan by) { m_now += by; m_ticks += (long)(by.TotalSeconds * 1000); }
        }

        private static Caps MakeCaps(FakeTimeProvider time, bool viewerAsset)
        {
            BaseHttpServer server = new BaseHttpServer(s_port++, IPAddress.Loopback);
            Caps caps = new Caps(server, "abc" + Guid.NewGuid().ToString("N"), UUID.Random(), "Region", time);
            if (viewerAsset)
                caps.RegisterHandler("ViewerAsset", "http://aperture.example/CAPS/HTT/" + UUID.Random());
            return caps;
        }

        [Test]
        public void AnAgentThatHasNotFetchedItsSeedYetGetsTheAssetOverUdp()
        {
            FakeTimeProvider time = new FakeTimeProvider();
            Caps caps = MakeCaps(time, viewerAsset: true);
            UdpAssetFallback fallback = new UdpAssetFallback(time);

            Assert.That(fallback.Decide(caps.AgentID, caps), Is.EqualTo(UdpAssetVerdict.ServeBeforeCapabilities));

            time.Advance(TimeSpan.FromSeconds(59));
            Assert.That(fallback.Decide(caps.AgentID, caps), Is.EqualTo(UdpAssetVerdict.ServeBeforeCapabilities), "still inside the grace period");
        }

        [Test]
        public void AnEstablishedAgentWithViewerAssetIsAnsweredWithTheMissingAssetError()
        {
            FakeTimeProvider time = new FakeTimeProvider();
            Caps caps = MakeCaps(time, viewerAsset: true);
            UdpAssetFallback fallback = new UdpAssetFallback(time);

            caps.MarkSeedFetched();

            Assert.That(fallback.Decide(caps.AgentID, caps), Is.EqualTo(UdpAssetVerdict.RefuseHasViewerAsset));
        }

        [Test]
        public void TheGracePeriodExpires()
        {
            FakeTimeProvider time = new FakeTimeProvider();
            Caps caps = MakeCaps(time, viewerAsset: true);
            UdpAssetFallback fallback = new UdpAssetFallback(time);

            time.Advance(TimeSpan.FromSeconds(61));

            Assert.That(fallback.Decide(caps.AgentID, caps), Is.EqualTo(UdpAssetVerdict.RefuseHasViewerAsset), "a viewer that has not asked for its capabilities in a minute is not 'not yet'");
        }

        [Test]
        public void AnAgentWhoseCapabilitiesLackViewerAssetGetsTheAssetWhenEverItAsks()
        {
            FakeTimeProvider time = new FakeTimeProvider();
            Caps caps = MakeCaps(time, viewerAsset: false);
            UdpAssetFallback fallback = new UdpAssetFallback(time);

            caps.MarkSeedFetched();
            time.Advance(TimeSpan.FromMinutes(30));

            Assert.That(fallback.Decide(caps.AgentID, caps), Is.EqualTo(UdpAssetVerdict.ServeNoViewerAsset), "Aperture was down at login: the viewer has no other way to read the asset");
        }

        [Test]
        public void AnAgentWithNoCapabilitiesAtAllGetsTheAsset()
        {
            UdpAssetFallback fallback = new UdpAssetFallback(new FakeTimeProvider());

            Assert.That(fallback.Decide(UUID.Random(), null), Is.EqualTo(UdpAssetVerdict.ServeNoViewerAsset));
        }

        [Test]
        public void TheRateIsBoundedPerAgentAndTheWindowOpensAgain()
        {
            FakeTimeProvider time = new FakeTimeProvider();
            Caps caps = MakeCaps(time, viewerAsset: false);
            Caps other = MakeCaps(time, viewerAsset: false);
            UdpAssetFallback fallback = new UdpAssetFallback(time);

            int served = 0;
            for (int i = 0; i < UdpAssetFallback.LimitPerMinute + 50; i++)
                if (fallback.Decide(caps.AgentID, caps) == UdpAssetVerdict.ServeNoViewerAsset)
                    served++;

            Assert.That(served, Is.EqualTo(UdpAssetFallback.LimitPerMinute));
            Assert.That(fallback.Decide(caps.AgentID, caps), Is.EqualTo(UdpAssetVerdict.RefuseRateLimited));
            Assert.That(fallback.Decide(other.AgentID, other), Is.EqualTo(UdpAssetVerdict.ServeNoViewerAsset), "the bound is per agent");

            time.Advance(TimeSpan.FromSeconds(61));
            Assert.That(fallback.Decide(caps.AgentID, caps), Is.EqualTo(UdpAssetVerdict.ServeNoViewerAsset));
        }

        [Test]
        public void ARefusedRequestIsNotCountedAgainstTheRate()
        {
            FakeTimeProvider time = new FakeTimeProvider();
            Caps caps = MakeCaps(time, viewerAsset: true);
            UdpAssetFallback fallback = new UdpAssetFallback(time);
            caps.MarkSeedFetched();

            for (int i = 0; i < UdpAssetFallback.LimitPerMinute + 50; i++)
                Assert.That(fallback.Decide(caps.AgentID, caps), Is.EqualTo(UdpAssetVerdict.RefuseHasViewerAsset));
        }
    }
}
