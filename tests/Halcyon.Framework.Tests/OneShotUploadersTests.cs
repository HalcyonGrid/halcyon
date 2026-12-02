using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework.Communications.Capabilities;
using Halcyon.Framework.Servers.HttpServer;
using LibreMetaverse;
using NUnit.Framework;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The one-shot upload URLs a viewer is given (<see cref="OneShotUploaders"/>): long unique random paths, one post each, a lifetime, a bound per agent, and gone with the agent's
    /// capabilities. A path is a bearer secret, so the rules here are what keep "post to someone else's pending upload first" out of reach.
    /// </summary>
    [TestFixture]
    public class OneShotUploadersTests
    {
        /// <summary>A clock that moves when the test says, with timers that fire when it passes them.</summary>
        private sealed class ManualTime : TimeProvider
        {
            private sealed class ManualTimer : ITimer
            {
                private readonly ManualTime m_owner;
                private readonly TimerCallback m_callback;
                private readonly object m_state;
                public DateTimeOffset DueAt;
                public bool Disposed;

                public ManualTimer(ManualTime owner, TimerCallback callback, object state, DateTimeOffset dueAt)
                {
                    m_owner = owner;
                    m_callback = callback;
                    m_state = state;
                    DueAt = dueAt;
                }

                public void Fire() { m_callback(m_state); }

                public bool Change(TimeSpan dueTime, TimeSpan period) { return true; }

                public void Dispose() { Disposed = true; m_owner.m_timers.Remove(this); }

                public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
            }

            private DateTimeOffset m_now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
            private readonly List<ManualTimer> m_timers = new List<ManualTimer>();

            public override DateTimeOffset GetUtcNow() { return m_now; }

            public override ITimer CreateTimer(TimerCallback callback, object state, TimeSpan dueTime, TimeSpan period)
            {
                ManualTimer timer = new ManualTimer(this, callback, state, m_now + dueTime);
                m_timers.Add(timer);
                return timer;
            }

            public int LiveTimers { get { return m_timers.Count; } }

            public void Advance(TimeSpan by)
            {
                m_now += by;
                foreach (ManualTimer due in m_timers.Where(t => t.DueAt <= m_now).ToList())
                    due.Fire();
            }
        }

        private BaseHttpServer m_server;
        private ManualTime m_time;
        private OneShotUploaders m_uploaders;

        [SetUp]
        public void SetUp()
        {
            m_server = new BaseHttpServer(9000, IPAddress.Loopback);
            m_time = new ManualTime();
            m_uploaders = new OneShotUploaders(m_time, TimeSpan.FromMinutes(10), 4);
        }

        private bool Found(string path)
        {
            return m_server.TryFindStreamHandler("POST", path, out IRequestHandler _);
        }

        private string Post(string path, byte[] data)
        {
            Assert.That(m_server.TryFindStreamHandler("POST", path, out IRequestHandler handler), Is.True, "the server finds the uploader");
            return System.Text.Encoding.UTF8.GetString(((BaseStreamHandler)handler).Handle(path, new MemoryStream(data), null, null));
        }

        [Test]
        public void PathsAreUniqueLongRandomAndNotInTheOldFormat()
        {
            HashSet<string> seen = new HashSet<string>();
            for (int i = 0; i < 5000; i++)
            {
                string path = OneShotUploaders.NewPath();
                Assert.That(Regex.IsMatch(path, @"^/CAPS/UL/[0-9a-f]{32}$"), Is.True, path);
                Assert.That(seen.Add(path), Is.True, "no repeats");
            }

            // 128 bits means every hex digit is in play: a source with a short range (the old 5000 to 8000) would leave most of them unused.
            for (int digit = 0; digit < 32; digit++)
                Assert.That(seen.Select(p => p[OneShotUploaders.PathPrefix.Length + digit]).Distinct().Count(), Is.EqualTo(16), "digit " + digit + " is not constrained");
        }

        [Test]
        public void AnUploaderRegisteredWithABoundCarriesItAndOneWithoutDoesNot()
        {
            string bounded = m_uploaders.Register(m_server, UUID.Random(), data => "ok", 512 * 1024);
            string unbounded = m_uploaders.Register(m_server, UUID.Random(), data => "ok");

            Assert.That(m_server.TryFindStreamHandler("POST", bounded, out IRequestHandler boundedHandler), Is.True);
            Assert.That(m_server.TryFindStreamHandler("POST", unbounded, out IRequestHandler unboundedHandler), Is.True);
            Assert.That(((BinaryStreamHandler)boundedHandler).MaxRequestBytes, Is.EqualTo(512 * 1024), "deleting the initialiser would leave it unbounded");
            Assert.That(((BinaryStreamHandler)unboundedHandler).MaxRequestBytes, Is.EqualTo(0), "the default reads whatever arrives, as every uploader always has");
        }

        [Test]
        public void ARegisteredPathReachesItsAcceptorOnceWithTheBytesPosted()
        {
            List<byte[]> got = new List<byte[]>();
            string path = m_uploaders.Register(m_server, UUID.Random(), data => { got.Add(data); return "ok"; });

            Assert.That(Post(path, new byte[] { 1, 2, 3 }), Is.EqualTo("ok"));
            Assert.That(got.Single(), Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(Found(path), Is.False, "a second post to the same URL finds nothing");
            Assert.That(m_uploaders.PendingCount, Is.EqualTo(0));
            Assert.That(m_time.LiveTimers, Is.EqualTo(0), "the expiry timer went with it");
        }

        [Test]
        public void AGuessedOrUnknownPathFindsNothingAndChangesNothing()
        {
            int calls = 0;
            string path = m_uploaders.Register(m_server, UUID.Random(), data => { calls++; return "ok"; });

            Assert.That(Found(OneShotUploaders.PathPrefix + new string('0', 32)), Is.False);
            Assert.That(Found(OneShotUploaders.PathPrefix), Is.False);
            Assert.That(Found(path.Substring(0, path.Length - 1) + (path.EndsWith("0") ? "1" : "0")), Is.False, "one digit off");
            Assert.That(calls, Is.EqualTo(0));
            Assert.That(m_uploaders.PendingCount, Is.EqualTo(1), "the real one is still waiting");
            Assert.That(Found(path), Is.True);
        }

        [Test]
        public void AnUploaderThatIsNeverPostedToIsRemovedAfterItsLifetime()
        {
            UUID agent = UUID.Random();
            string path = m_uploaders.Register(m_server, agent, data => "ok");

            m_time.Advance(TimeSpan.FromMinutes(9));
            Assert.That(Found(path), Is.True, "still waiting inside the lifetime");

            m_time.Advance(TimeSpan.FromMinutes(2));
            Assert.That(Found(path), Is.False, "gone after ten minutes");
            Assert.That(m_uploaders.PendingCount, Is.EqualTo(0));
            Assert.That(m_uploaders.PendingCountFor(agent), Is.EqualTo(0));
            Assert.That(m_time.LiveTimers, Is.EqualTo(0));
        }

        [Test]
        public void AnAgentHasABoundedNumberPendingAndTheOldestIsDropped()
        {
            UUID agent = UUID.Random();
            UUID other = UUID.Random();
            string otherPath = m_uploaders.Register(m_server, other, data => "other");
            List<string> paths = new List<string>();
            for (int i = 0; i < 4; i++)
                paths.Add(m_uploaders.Register(m_server, agent, data => "ok"));
            Assert.That(m_uploaders.PendingCountFor(agent), Is.EqualTo(4));

            string newest = m_uploaders.Register(m_server, agent, data => "ok");

            Assert.That(m_uploaders.PendingCountFor(agent), Is.EqualTo(4), "never more than the bound");
            Assert.That(Found(paths[0]), Is.False, "the oldest was dropped");
            Assert.That(Found(paths[1]) && Found(paths[2]) && Found(paths[3]) && Found(newest), Is.True);
            Assert.That(Found(otherPath), Is.True, "another agent's is not counted against this one");

            for (int i = 0; i < 1000; i++)
                m_uploaders.Register(m_server, agent, data => "ok");
            Assert.That(m_uploaders.PendingCountFor(agent), Is.EqualTo(4));
            Assert.That(m_server.GetStreamHandlerKeys().Count(k => k.StartsWith("POST:" + OneShotUploaders.PathPrefix)), Is.EqualTo(5), "the server holds no more handlers than are pending");
            Assert.That(m_time.LiveTimers, Is.EqualTo(5));
        }

        [Test]
        public void CancellingAnAgentRemovesItsUploadersAndNoOnesElse()
        {
            UUID leaving = UUID.Random();
            UUID staying = UUID.Random();
            string gone1 = m_uploaders.Register(m_server, leaving, data => "ok");
            string gone2 = m_uploaders.Register(m_server, leaving, data => "ok");
            string kept = m_uploaders.Register(m_server, staying, data => "ok");

            m_uploaders.CancelAgent(leaving);

            Assert.That(Found(gone1) || Found(gone2), Is.False);
            Assert.That(Found(kept), Is.True);
            Assert.That(m_uploaders.PendingCountFor(leaving), Is.EqualTo(0));
            Assert.That(m_time.LiveTimers, Is.EqualTo(1));
        }

        [Test]
        public void AnAgentsUploaderIsNotReachedByAnotherAgentsPath()
        {
            // The registry keys on the secret path alone: possession is the whole proof, so no other value (an agent id, a capability path, a count) reaches an uploader.
            UUID victim = UUID.Random();
            string path = m_uploaders.Register(m_server, victim, data => "victim's");
            string attacker = m_uploaders.Register(m_server, UUID.Random(), data => "attacker's");

            Assert.That(attacker, Is.Not.EqualTo(path));
            Assert.That(Post(attacker, new byte[0]), Is.EqualTo("attacker's"));
            Assert.That(Found(path), Is.True, "the victim's is untouched by the attacker's post");
            Assert.That(path, Does.Not.Contain(victim.ToString()), "no agent id is in a path");
            Assert.That(path, Does.Not.Contain(victim.Guid.ToString("N")));
        }

        [Test]
        public void ARequestInsideTheHandlerWhenItIsClaimedElsewhereIsRefused()
        {
            int calls = 0;
            string path = m_uploaders.Register(m_server, UUID.Random(), data => { calls++; return "ok"; });
            Assert.That(m_server.TryFindStreamHandler("POST", path, out IRequestHandler held), Is.True);

            // Two posts that both found the handler before it was removed: the first is taken, the second is told no and nothing runs twice.
            string first = System.Text.Encoding.UTF8.GetString(((BaseStreamHandler)held).Handle(path, new MemoryStream(new byte[] { 1 }), null, null));
            string second = System.Text.Encoding.UTF8.GetString(((BaseStreamHandler)held).Handle(path, new MemoryStream(new byte[] { 2 }), null, null));

            Assert.That(first, Is.EqualTo("ok"));
            Assert.That(second, Does.Contain("<string>error</string>"));
            Assert.That(calls, Is.EqualTo(1));
        }

        [Test]
        public void ConcurrentPostsToOneUploaderRunItsAcceptorExactlyOnce()
        {
            for (int round = 0; round < 50; round++)
            {
                int calls = 0;
                string path = m_uploaders.Register(m_server, UUID.Random(), data => { Interlocked.Increment(ref calls); return "ok"; });
                Assert.That(m_server.TryFindStreamHandler("POST", path, out IRequestHandler held), Is.True);

                System.Threading.Tasks.Parallel.For(0, 8, _ => ((BaseStreamHandler)held).Handle(path, new MemoryStream(new byte[] { 1 }), null, null));

                Assert.That(calls, Is.EqualTo(1), "round " + round);
            }
        }

        [Test]
        public void ACapabilityUrlIsNeverWrittenToALogAndOtherPathsAre()
        {
            Assert.That(BaseHttpServer.LoggablePath("/CAPS/UL/" + new string('a', 32)), Is.EqualTo("/CAPS/(redacted)"));
            Assert.That(BaseHttpServer.LoggablePath("/CAPS/0123-seed0000/"), Does.Not.Contain("seed"));
            Assert.That(BaseHttpServer.LoggablePath("/get_grid_info"), Is.EqualTo("/get_grid_info"));
            Assert.That(BaseHttpServer.LoggablePath(null), Is.Null);
        }

        [Test]
        public void ACapsObjectGivesTheViewerAFullUrlAndRemovesItsUploadersWithItsHandlers()
        {
            m_server.HostName = "127.0.0.1";
            Caps caps = new Caps(m_server, "caps-secret", UUID.Random(), "Region");
            Caps another = new Caps(m_server, "other-secret", UUID.Random(), "Region");

            string url = caps.RegisterUploader(data => "ok");
            string keptUrl = another.RegisterUploader(data => "ok");

            Assert.That(url, Does.StartWith(m_server.PublicServerURI + OneShotUploaders.PathPrefix));
            Assert.That(url, Does.Not.Contain("caps-secret"));
            string path = url.Substring(m_server.PublicServerURI.Length);
            string keptPath = keptUrl.Substring(m_server.PublicServerURI.Length);
            Assert.That(Found(path), Is.True);

            caps.DeregisterHandlers();

            Assert.That(Found(path), Is.False, "the agent's capabilities are gone and so is the upload it was waiting to make");
            Assert.That(Found(keptPath), Is.True);
            OneShotUploaders.Shared.CancelAgent(another.AgentID);
        }
    }
}
