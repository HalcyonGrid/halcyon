using System.Linq;
using System.Net;
using System.Net.Sockets;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The name and the description a viewer sends for an object are held to 63 and 127 code points (brief 70, decision 3; <c>docs/unicode.md</c>): Second Life's limits are in UTF-8 bytes, Halcyon's
    /// count what a person counts. The cut never falls inside a surrogate pair, and a name that fits is kept as it is.
    /// </summary>
    [TestFixture]
    public sealed class ObjectNameLimitTests
    {
        private const string Emoji = "\U0001F600";

        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        private Scene m_scene;
        private SceneObjectPart m_part;
        private MockClientAPI m_client;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(1f, 1f, 1f);
            m_client = new MockClientAPI { AgentId = UUID.Random() };
            m_part = new SceneObjectPart(m_client.AgentId, shape, new Vector3(100f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false);
            m_part.Name = "Box";
            m_part.OwnerID = m_client.AgentId;
            m_scene.AddNewSceneObject(new SceneObjectGroup(m_part), false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void ANameOfSeventyAccentedLettersIsCutToSixtyThreeCodePoints()
        {
            m_scene.SceneGraph.PrimName(m_client, m_part.LocalId, new string('é', 70));

            Assert.That(m_part.Name, Is.EqualTo(new string('é', 63)));
        }

        [Test]
        public void ANameOfFortyEmojiIsKeptAndSixtyThreeAreTheMost()
        {
            string forty = string.Concat(Enumerable.Repeat(Emoji, 40));
            m_scene.SceneGraph.PrimName(m_client, m_part.LocalId, forty);
            Assert.That(m_part.Name, Is.EqualTo(forty));

            m_scene.SceneGraph.PrimName(m_client, m_part.LocalId, string.Concat(Enumerable.Repeat(Emoji, 70)));
            Assert.That(m_part.Name, Is.EqualTo(string.Concat(Enumerable.Repeat(Emoji, 63))));
        }

        [Test]
        public void ANameThatEndsInAnEmojiPastTheLimitLosesTheWholeEmoji()
        {
            m_scene.SceneGraph.PrimName(m_client, m_part.LocalId, new string('a', 63) + Emoji);

            Assert.That(m_part.Name, Is.EqualTo(new string('a', 63)));
            Assert.That(m_part.Name.All(c => !char.IsSurrogate(c)), Is.True);
        }

        [Test]
        public void ADescriptionOfTwoHundredAccentedLettersIsCutToOneHundredTwentySevenCodePoints()
        {
            m_scene.SceneGraph.PrimDescription(m_client, m_part.LocalId, new string('é', 200));

            Assert.That(m_part.Description, Is.EqualTo(new string('é', 127)));
        }

        [Test]
        public void ANameAndADescriptionThatFitAreKeptAsTheyWere()
        {
            string name = new string('a', 62) + Emoji;
            string description = new string('b', 126) + Emoji;

            m_scene.SceneGraph.PrimName(m_client, m_part.LocalId, name);
            m_scene.SceneGraph.PrimDescription(m_client, m_part.LocalId, description);

            Assert.That(m_part.Name, Is.EqualTo(name));
            Assert.That(m_part.Description, Is.EqualTo(description));
        }
    }
}
