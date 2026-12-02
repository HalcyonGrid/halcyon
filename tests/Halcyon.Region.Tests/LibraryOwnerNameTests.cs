using Halcyon.Framework.Communications.Cache;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The library's owner is a name the viewer asks the grid for, as for any creator or owner (ADR inventory/0005 point 6): the new id and the id the
    /// library had before it both answer the library's name, so an item copied before the change does not show a blank or unknown creator.
    /// </summary>
    [TestFixture]
    public class LibraryOwnerNameTests
    {
        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9183, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void TheNewLibraryOwnerAndTheOldOneAreBothAnsweredWithTheLibrarysName()
        {
            MockClientAPI viewer = new MockClientAPI { AgentId = UUID.Random() };

            m_scene.CommsManager.HandleUUIDNameRequest(new UUID("ba2a564a-f0f1-4b82-9c61-b7520bfcd09f"), viewer);
            m_scene.CommsManager.HandleUUIDNameRequest(new UUID("11111111-1111-0000-0000-000100bba000"), viewer);

            Assert.That(viewer.NameReplies, Has.Count.EqualTo(2));
            Assert.That(viewer.NameReplies[0], Is.EqualTo((new UUID("ba2a564a-f0f1-4b82-9c61-b7520bfcd09f"), "Mr", "Halcyon")));
            Assert.That(viewer.NameReplies[1], Is.EqualTo((new UUID("11111111-1111-0000-0000-000100bba000"), "Mr", "Halcyon")), "the reply carries the id that was asked");
        }

        [Test]
        public void TheLibraryOwnersNameIsKnownToTheRegionsOwnLookupsToo()
        {
            Assert.That(m_scene.CommsManager.UUIDNameRequestString(LibraryRootFolder.OwnerId), Is.EqualTo("Mr Halcyon"));
            Assert.That(m_scene.CommsManager.UUIDNameRequestString(LibraryRootFolder.LegacyOwnerId), Is.EqualTo("Mr Halcyon"));
            Assert.That(m_scene.CommsManager.UUIDNameRequestString(UUID.Random()), Is.EqualTo("(unknown)"));
        }
    }
}
