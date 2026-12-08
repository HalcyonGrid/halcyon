using System.Collections;
using Halcyon.Framework;
using Halcyon.Region.Communications.OGS1;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What a region sends the user server when a viewer's session ends (<c>logout_of_simulator</c>): the session it ends, as the optional member <c>session_id</c> (a 10.1 addition; the user server
    /// uses it so that a log-off of an old session cannot mark a newer one offline). A region that knows no session sends the request it always did.
    /// </summary>
    [TestFixture]
    public class LogOffSessionTests
    {
        private static readonly UUID Agent = UUID.Random();
        private static readonly UUID Region = UUID.Random();

        [Test]
        public void TheRequestNamesTheSessionThatEnds()
        {
            UUID session = UUID.Random();

            Hashtable request = OGS1UserServices.LogOffParameters(Agent, Region, 1099511628032000UL, new Vector3(1f, 2f, 3f), new Vector3(0f, 1f, 0f), session);

            Assert.That(request["session_id"], Is.EqualTo(session.ToString()));
            Assert.That(request["avatar_uuid"], Is.EqualTo(Agent.Guid.ToString()));
            Assert.That(request["region_handle"], Is.EqualTo("1099511628032000"));
        }

        [Test]
        public void ARequestWithNoSessionHasNoSessionMemberAndIsTheRequestOfTheEarlierRelease()
        {
            Hashtable request = OGS1UserServices.LogOffParameters(Agent, Region, 1099511628032000UL, new Vector3(1f, 2f, 3f), new Vector3(0f, 1f, 0f), UUID.Zero);

            Assert.That(request.ContainsKey("session_id"), Is.False, "an older user server never sees a member it does not know, and a zero id is no session");
            Assert.That(request.Count, Is.EqualTo(9), "the nine members a 10.0.x region has always sent");
        }

        [Test]
        public void ARemovalNamesTheSessionOfTheViewerItIsRemovedWith()
        {
            Scene scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = scene };
            ScenePresence presence = ControlsTestKit.Present(scene, client, child: false);

            Assert.That(Scene.SessionToLogOff(presence), Is.EqualTo(client.SessionId));
        }

        [Test]
        public void APresenceWithNoViewerNamesNoSession()
        {
            Assert.That(Scene.SessionToLogOff(null), Is.EqualTo(UUID.Zero));
        }
    }
}
