using System;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Clients;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Handoff brief 64 follow-up, item 4: <c>DELETE /agent/&lt;id&gt;/&lt;handle&gt;/</c> is how a region tells a neighbour to drop the child agent it holds for an avatar (the avatar logged out, or the neighbour
    /// went out of view); the receiving region closed the connection of <b>any</b> agent it held, so a holder of the grid key could kick any avatar standing in any region. A region now closes the agent only
    /// when it is a child agent here. A root agent is never closed by this call: a teleport or crossing ends with the <c>release</c> call (a separate action, which acts only on an avatar in transit), and
    /// no sender in this repository closes a root agent of another region this way.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class RemoteAgentCloseTests
    {
        private const string Key = "key";   // what Initialize_Unittest gives the module

        private Scene _scene;
        private int _port;
        private RESTInterregionComms _comms;

        [SetUp]
        public void SetUp()
        {
            _closed = 0;
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _scene.SetModuleInterfaces();   // the transit controller, which the release call asks
            _port = (int)((BaseHttpServer)_scene.CommsManager.HttpServer).Port;
            _comms = new RESTInterregionComms();
            _comms.Initialize_Unittest(_scene);
            _comms.AddHTTPHandlers_Unittest();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private int _closed;

        private UUID Present(bool child)
        {
            UUID id = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = _scene };
            client.OnConnectionClosed += delegate { _closed++; };
            _scene.SceneContents.AddScenePresence(new ScenePresence(_scene, 256f, client) { UUID = id, LocalId = (uint)(900 + _scene.SceneContents.GetRootAgentCount()), IsChildAgent = child });
            return id;
        }

        private string Path(UUID agent, string action = "")
        {
            return "/agent/" + agent + "/" + _scene.RegionInfo.RegionHandle + "/" + action;
        }

        private async Task<(int Status, string Body)> Delete(string path)
        {
            return await RawHttp.Send(_port, "DELETE", path, new[] { "Authorization: " + Util.GenerateHttpAuthorization(Key), "Content-Length: 0" }, null);
        }

        [Test]
        public async Task AForgedDeleteOfARootAgentIsRefusedAndChangesNothing()
        {
            UUID victim = Present(child: false);

            (int status, string body) = await Delete(Path(victim));

            Assert.That(status, Is.EqualTo(403));
            Assert.That(body, Is.EqualTo("false"), "a fixed text that names no agent and no reason");
            Assert.That(_closed, Is.EqualTo(0), "the viewer's connection was closed");
            Assert.That(_scene.GetScenePresence(victim), Is.Not.Null);
            Assert.That(_scene.GetScenePresence(victim).IsChildAgent, Is.False);
        }

        [Test]
        public async Task ADeleteOfAChildAgentClosesIt()
        {
            UUID child = Present(child: true);

            (int status, _) = await Delete(Path(child));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_closed, Is.EqualTo(1));
        }

        [Test]
        public async Task ADeleteOfAnAgentThatIsNotHereIsAnsweredAsBefore()
        {
            (int status, _) = await Delete(Path(UUID.Random()));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_closed, Is.EqualTo(0));
        }

        [Test]
        public async Task TheReleaseActionIsUnchangedAndNeverClosesAnAgent()
        {
            // "release" is the call that ends a teleport or a crossing: it acts only on an avatar the region is sending away (the transit record), and it never closes a connection.
            UUID root = Present(child: false);

            (int status, _) = await Delete(Path(root, "release/"));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_closed, Is.EqualTo(0));
        }

        [Test]
        public void TheRealSenderClosesAChildAgentHere()
        {
            // The sender a region uses when its avatar logs out (AvatarRemotePresences.TerminateAllNeighbors) or the neighbour leaves its view: RegionClient, with the grid key.
            UUID child = Present(child: true);
            SimpleRegionInfo here = new SimpleRegionInfo(1000, 1000, "127.0.0.1", (uint)_port) { HttpPort = (uint)_port };

            bool sent = new RegionClient(Key).DoCloseAgentCallAsync(here, child).Result;

            Assert.That(sent, Is.True);
            Assert.That(_closed, Is.EqualTo(1));
        }

        [Test]
        public void TheRealSenderCannotCloseARootAgentHere()
        {
            UUID root = Present(child: false);
            SimpleRegionInfo here = new SimpleRegionInfo(1000, 1000, "127.0.0.1", (uint)_port) { HttpPort = (uint)_port };

            bool sent = new RegionClient(Key).DoCloseAgentCallAsync(here, root).Result;

            Assert.That(sent, Is.False, "the receiving region refused");
            Assert.That(_closed, Is.EqualTo(0));
        }

        [Test]
        public void AnAgentInAnotherRegionOfThisProcessIsStillClosedByTheLocalCall()
        {
            // Regions of one process trust each other (the process is the trust boundary): the local path is not the remote one and is unchanged.
            UUID child = Present(child: true);

            Assert.That(_scene.IncomingCloseAgent(child), Is.True);
            Assert.That(_closed, Is.EqualTo(1));
        }
    }
}
