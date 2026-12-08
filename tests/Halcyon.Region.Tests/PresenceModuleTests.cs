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
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _module = new PresenceModule();
            _module.LocationSender = (agent, scene) => { lock (_sent) _sent.Add((agent, scene)); };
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
    }
}
