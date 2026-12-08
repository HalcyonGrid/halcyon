using System;
using System.Collections.Generic;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.InstantMessage;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What the presence module tells the messaging server of where an avatar is (<c>agent_location</c>), around a held rider (ADR 0048, the review of A8 stage 1): the region entered reports the avatar when it holds it, so
    /// the region that keeps the avatar after a cancel states its location again, even when it thinks it said so already; and a hold that is undone is forgotten without a word, so that a later arrival is reported.
    /// </summary>
    [TestFixture]
    public class PresenceModuleTests
    {
        private Scene _scene;
        private PresenceModule _module;
        private readonly List<(UUID Agent, Scene Scene)> _sent = new List<(UUID, Scene)>();
        private readonly List<UUID> _sessions = new List<UUID>();

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            _sent.Clear();
            _sessions.Clear();
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _module = new PresenceModule();
            _module.LocationSender = (agent, scene, session) => { lock (_sent) _sent.Add((agent, scene)); _sessions.Add(session); };
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private int Sent()
        {
            for (int i = 0; i < 100; i++)
            {
                lock (_sent)
                    if (_sent.Count > 0) break;
                Thread.Sleep(10);
            }
            Thread.Sleep(50);
            lock (_sent)
                return _sent.Count;
        }

        [Test]
        public void ARestateIsSentEvenWhenTheModuleRecordedTheAvatarHereAlready()
        {
            UUID agent = UUID.Random();
            _module.OnSetRootAgentScene(agent, _scene);
            Assert.That(Sent(), Is.EqualTo(1));
            _module.OnSetRootAgentScene(agent, _scene);
            Assert.That(Sent(), Is.EqualTo(1), "the module does not repeat itself");

            _module.OnRestateRootAgentScene(agent, _scene);

            Assert.That(Sent(), Is.EqualTo(2), "a restate is sent: the region entered may have reported the avatar there meanwhile");
        }

        [Test]
        public void AForgottenAvatarIsReportedAgainAtItsNextArrival()
        {
            UUID agent = UUID.Random();
            _module.OnSetRootAgentScene(agent, _scene);
            Assert.That(Sent(), Is.EqualTo(1));

            _module.OnForgetRootAgentScene(agent, _scene);
            Assert.That(Sent(), Is.EqualTo(1), "forgetting sends nothing");
            _module.OnSetRootAgentScene(agent, _scene);

            Assert.That(Sent(), Is.EqualTo(2));
        }

        [Test]
        public void TheLocationNamesTheSessionOfTheViewerThatHoldsTheAvatar()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = _scene };
            ControlsTestKit.Present(_scene, client, child: false);

            _module.OnSetRootAgentScene(client.AgentId, _scene);

            Assert.That(Sent(), Is.EqualTo(1));
            Assert.That(_sessions, Is.EqualTo(new[] { client.SessionId }), "the user server writes the location of that session and no other");
        }

        [Test]
        public void ARestateNamesTheSessionToo()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = _scene };
            ControlsTestKit.Present(_scene, client, child: false);

            _module.OnRestateRootAgentScene(client.AgentId, _scene);

            Assert.That(Sent(), Is.EqualTo(1));
            Assert.That(_sessions, Is.EqualTo(new[] { client.SessionId }));
        }

        [Test]
        public void AnAvatarTheRegionHasNoViewerForNamesNoSession()
        {
            _module.OnSetRootAgentScene(UUID.Random(), _scene);

            Assert.That(Sent(), Is.EqualTo(1));
            Assert.That(_sessions, Is.EqualTo(new[] { UUID.Zero }), "the user server then writes the session it reads");
        }

        [Test]
        public void TheRequestNamesTheSessionAsAnOptionalMember()
        {
            UUID agent = UUID.Random(), region = UUID.Random(), session = UUID.Random();

            System.Collections.Hashtable request = PresenceModule.LocationParameters(agent, region, 1099511628032000UL, session);

            Assert.That(request["SessionID"], Is.EqualTo(session.ToString()));
            Assert.That(request["AgentID"], Is.EqualTo(agent.ToString()));
            Assert.That(request["RegionUUID"], Is.EqualTo(region.ToString()));
            Assert.That(request["RegionHandle"], Is.EqualTo("1099511628032000"));
        }

        [Test]
        public void ARequestWithNoSessionHasNoSessionMemberAndIsTheRequestOfTheEarlierRelease()
        {
            System.Collections.Hashtable request = PresenceModule.LocationParameters(UUID.Random(), UUID.Random(), 5, UUID.Zero);

            Assert.That(request.ContainsKey("SessionID"), Is.False, "an older messaging server and user server never see a member they do not know, and a zero id is no session");
            Assert.That(request.Count, Is.EqualTo(3), "the three members a 10.0.x region has always sent");
        }
    }
}
