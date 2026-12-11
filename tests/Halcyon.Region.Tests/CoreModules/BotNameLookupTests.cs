using Halcyon.Configuration;
using Halcyon.Region.CoreModules.Agent.BotManager;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// A bot may not take the name of an account, and a name that could not be looked up is never taken for free (handoff brief 123 item L3): with the user service not answering the bot is not made, and the reason says so.
    /// </summary>
    [TestFixture]
    public class BotNameLookupTests
    {
        private Scene m_scene;
        private BotManager m_manager;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9206, 1000, 1000);
            var source = new ConfigSource();
            source.AddConfig("BotSettings");
            m_manager = new BotManager();
            m_manager.Initialize(m_scene, source);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void ABotIsNotMadeWhileTheUserServiceCannotSayWhetherItsNameIsAnAccounts()
        {
            ((TestCommunicationsManager)m_scene.CommsManager).Profiles.LookupsFail = true;

            UUID id = m_manager.CreateBot("Test", "Bot", new Vector3(128, 128, 30), "", UUID.Zero, UUID.Random(), out string reason);

            Assert.That(id, Is.EqualTo(UUID.Zero));
            Assert.That(reason, Does.Contain("could not be checked"));
        }

        [Test]
        public void AnAnsweredNoSuchAccountIsNotAFailedCheck()
        {
            UUID id = m_manager.CreateBot("Test", "Bot", new Vector3(128, 128, 30), "", UUID.Zero, UUID.Random(), out string reason);

            Assert.That(reason, Does.Not.Contain("could not be checked"), "whatever else stops this bot, the name was found free");
        }
    }
}
