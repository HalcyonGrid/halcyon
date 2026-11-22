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
    /// The narrow UDP path that answers an asset-by-id TransferRequest (source type 2) after brief 19 retired the general one (docs/legacy-viewer-paths.md item 2): only for an agent whose
    /// capabilities have no ViewerAsset. An agent that has ViewerAsset is answered with the missing-asset error, whether or not it has read its capabilities yet.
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
            Caps caps = new Caps(server, "abc" + Guid.NewGuid().ToString("N"), UUID.Random(), "Region");
            if (viewerAsset)
                caps.RegisterHandler("ViewerAsset", "http://aperture.example/CAPS/HTT/" + UUID.Random());
            return caps;
        }

        [Test]
        public void AnAgentThatHasNotFetchedItsSeedYetIsAnsweredWithTheMissingAssetError()
        {
            FakeTimeProvider time = new FakeTimeProvider();
            Caps caps = MakeCaps(time, viewerAsset: true);
            UdpAssetFallback fallback = new UdpAssetFallback(time);

            Assert.That(fallback.Decide(caps.AgentID, caps), Is.EqualTo(UdpAssetVerdict.RefuseHasViewerAsset), "the capabilities are not worked around: a viewer that asks before it has read them is told the asset is missing");

            time.Advance(TimeSpan.FromSeconds(30));
            Assert.That(fallback.Decide(caps.AgentID, caps), Is.EqualTo(UdpAssetVerdict.RefuseHasViewerAsset), "nor for a while after login");
        }

        [Test]
        public void AnAgentWithViewerAssetIsAnsweredWithTheMissingAssetErrorHoweverOldItsCapabilities()
        {
            FakeTimeProvider time = new FakeTimeProvider();
            Caps caps = MakeCaps(time, viewerAsset: true);
            UdpAssetFallback fallback = new UdpAssetFallback(time);

            time.Advance(TimeSpan.FromMinutes(30));

            Assert.That(fallback.Decide(caps.AgentID, caps), Is.EqualTo(UdpAssetVerdict.RefuseHasViewerAsset));
        }

        [Test]
        public void AnAgentWhoseCapabilitiesLackViewerAssetGetsTheAssetWhenEverItAsks()
        {
            FakeTimeProvider time = new FakeTimeProvider();
            Caps caps = MakeCaps(time, viewerAsset: false);
            UdpAssetFallback fallback = new UdpAssetFallback(time);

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

            for (int i = 0; i < UdpAssetFallback.LimitPerMinute + 50; i++)
                Assert.That(fallback.Decide(caps.AgentID, caps), Is.EqualTo(UdpAssetVerdict.RefuseHasViewerAsset));
        }
    }
}
