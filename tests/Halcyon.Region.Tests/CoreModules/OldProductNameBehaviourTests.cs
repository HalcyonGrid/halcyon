using Halcyon.Configuration;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.CoreModules.Agent.BotManager;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Behaviour that is not keyed on the old product's name (ADR 0039, decisions 4 and 7): a bot may carry the
    /// name, the dead InWorldz viewer is not given 15 wearables, and the three InWorldz staff account types are not Plus users.
    /// </summary>
    [TestFixture]
    public class OldProductNameBehaviourTests
    {
        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9341, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        /// <summary>
        /// The hard-coded refusal of any bot name that contains the old product's name does not exist (a grid-configurable block list would be a separate
        /// feature): the request goes on to the rest of the checks, and those say why it stopped.
        /// </summary>
        [TestCase("InWorldz", "Smith")]
        [TestCase("Smith", "inworldzer")]
        public void ABotNameThatContainsTheOldProductNameIsNoLongerRefusedForThat(string first, string last)
        {
            var source = new ConfigSource();
            source.AddConfig("BotSettings");
            var manager = new BotManager();
            manager.Initialize(m_scene, source);

            UUID bot = manager.CreateBot(first, last, new Vector3(128, 128, 30), null, UUID.Zero, UUID.Random(), out string reason);

            Assert.That(bot, Is.EqualTo(UUID.Zero), "the test scene has no parcel to rez on, so the request still stops, further on");
            Assert.That(reason, Does.Not.Contain("already been taken"));
            Assert.That(reason, Does.Contain("Land parcel could not be found"));
        }

        [Test]
        public void ABotNameWithWhitespaceIsStillRefused()
        {
            var source = new ConfigSource();
            source.AddConfig("BotSettings");
            var manager = new BotManager();
            manager.Initialize(m_scene, source);

            UUID bot = manager.CreateBot("Two Words", "Smith", new Vector3(128, 128, 30), null, UUID.Zero, UUID.Random(), out string reason);

            Assert.That(bot, Is.EqualTo(UUID.Zero));
            Assert.That(reason, Does.Contain("cannot contain whitespace"));
        }

        [TestCase("InWorldz Release 1.0", 16)]
        [TestCase("Imprudence 1.4", 15)]
        [TestCase("Firestorm-Release 7.1", 16)]
        public void OnlyImprudenceIsGivenTheFifteenWearables(string clientVersion, int expected)
        {
            Assert.That(LLClientView.MaxWearables(clientVersion, 16), Is.EqualTo(expected));
        }

        [Test]
        public void FewerWearablesThanTheLimitAreAllSent()
        {
            Assert.That(LLClientView.MaxWearables("Imprudence 1.4", 4), Is.EqualTo(4));
        }

        [TestCase("inworldz co-founder")]
        [TestCase("inworldz grid monkey")]
        [TestCase("inworldz employee")]
        [TestCase("INWORLDZ EMPLOYEE")]
        public void TheOldStaffAccountTypesAreNotPlusUsers(string customType)
        {
            Assert.That(new RegionInfo().IsPlusUser(customType), Is.False);
        }

        [TestCase("plus")]
        [TestCase("Cornerstone")]
        [TestCase("cornerstone plus")]
        [TestCase("founding member")]
        [TestCase("retired founding member")]
        public void TheOtherTiersStayPlusUsers(string customType)
        {
            Assert.That(new RegionInfo().IsPlusUser(customType), Is.True);
        }
    }
}
