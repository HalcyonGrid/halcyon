using Halcyon.Configuration;
using Halcyon.Region.CoreModules.Avatar.Profiles;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// What a note may be written about and how big it may be (brief 20 session A review, item 3): the target must be an account (404, nothing written), a note is bounded by
    /// <c>NotesMaxBytes</c> (4096), and a profile that cannot be changed leaves no note behind. The store is null here: a request that must write nothing would fail with a null reference if it did.
    /// </summary>
    [TestFixture]
    public class ProfileNotesRulesTests
    {
        private Scene m_scene;
        private TestCommunicationsManager.TestProfiles m_profiles;
        private readonly UUID m_agent = UUID.Random();

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9365, 1000, 1000);
            m_profiles = ((TestCommunicationsManager)m_scene.CommsManager).Profiles;
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private AgentProfileModule.AgentProfileCaps Caps(AgentProfileSettings settings = null)
        {
            return new AgentProfileModule.AgentProfileCaps(m_scene, settings ?? AgentProfileSettings.FromConfig(null), null, m_agent, null, null, null, null, new object());
        }

        [Test]
        public void ANoteAboutSomeoneWhoIsNoAccountIsNotFoundAndNothingIsWritten()
        {
            m_profiles.Set(m_agent, 0);
            AgentProfileModule.AgentProfileCaps caps = Caps();

            AgentProfileModule.AgentProfileCaps.ChangeResult result = caps.Change(UUID.Random(), new OSDMap { ["notes"] = OSD.FromString("who?") });

            Assert.That(result.Status, Is.EqualTo(404));
        }

        [Test]
        public void AProfileThatCannotBeChangedLeavesNoNoteBehind()
        {
            // The agent has no account the user service can find: the profile change is a 404, and the note in the same request is not written (the store is null: a write would throw).
            AgentProfileModule.AgentProfileCaps caps = Caps();

            AgentProfileModule.AgentProfileCaps.ChangeResult result = caps.Change(m_agent, new OSDMap { ["sl_about_text"] = OSD.FromString("about"), ["notes"] = OSD.FromString("a note about myself") });

            Assert.That(result.Status, Is.EqualTo(404));
        }

        [Test]
        public void ANoteOverTheConfiguredBoundIsRefusedWithoutBeingWrittenAndTheBoundDefaultsTo4096()
        {
            m_profiles.Set(m_agent, 0);
            UUID friend = UUID.Random();
            m_profiles.Set(friend, 0);

            Assert.That(AgentProfileSettings.FromConfig(null).NotesMaxBytes, Is.EqualTo(4096));
            AgentProfileModule.AgentProfileCaps caps = Caps();
            Assert.That(caps.Change(friend, new OSDMap { ["notes"] = OSD.FromString(new string('n', 4097)) }).Status, Is.EqualTo(400));

            AgentProfileSettings small = AgentProfileSettings.FromConfig(TomlConfigSource.Parse("[AgentProfile]\nNotesMaxBytes = 100\n", "test"));
            Assert.That(Caps(small).Change(friend, new OSDMap { ["notes"] = OSD.FromString(new string('n', 101)) }).Status, Is.EqualTo(400));
        }

        [Test]
        public void TheNoteSettingsDefaultAndAreClamped()
        {
            AgentProfileSettings defaults = AgentProfileSettings.FromConfig(null);
            Assert.That(defaults.NotesMaxBytes, Is.EqualTo(4096));
            Assert.That(defaults.MaxNotesPerAgent, Is.EqualTo(1000));

            AgentProfileSettings low = AgentProfileSettings.FromConfig(TomlConfigSource.Parse("[AgentProfile]\nNotesMaxBytes = 1\nMaxNotesPerAgent = 0\n", "test"));
            Assert.That(low.NotesMaxBytes, Is.EqualTo(64));
            Assert.That(low.MaxNotesPerAgent, Is.EqualTo(1));

            AgentProfileSettings high = AgentProfileSettings.FromConfig(TomlConfigSource.Parse("[AgentProfile]\nNotesMaxBytes = 999999\nMaxNotesPerAgent = 99999999\n", "test"));
            Assert.That(high.NotesMaxBytes, Is.EqualTo(65530), "never past the column and the viewer's own limit");
            Assert.That(high.MaxNotesPerAgent, Is.EqualTo(100000));
        }
    }
}
