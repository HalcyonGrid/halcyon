using System;
using System.Net;
using System.Net.Sockets;
using Halcyon.Configuration;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Aperture is mandatory (ADR 0027 point 9): the simulator serves no textures or meshes, so a region without
    /// Aperture's token configured does not start, and a region with it always offers the capabilities Aperture serves.
    /// </summary>
    [TestFixture]
    public class AssetCapsModuleTests
    {
        private static IConfigSource With(string toml)
        {
            return TomlConfigSource.Parse(toml, "test");
        }

        [Test]
        public void ATokenIsEnoughToConfigureAperture()
        {
            Assert.That(AssetCapsModule.ApertureConfigurationProblem(With("[Startup]\naperture_server_caps_token = \"t\"\n")), Is.Null);
        }

        [TestCase("[Startup]\n")]
        [TestCase("[Other]\nx = 1\n")]
        [TestCase("[Startup]\naperture_server_port = 8000\n")]
        [TestCase("[Startup]\naperture_server_caps_token = \"\"\n")]
        [TestCase("[Startup]\nuse_aperture_server = true\n")]
        public void WithoutATokenTheProblemNamesTheSetting(string toml)
        {
            string problem = AssetCapsModule.ApertureConfigurationProblem(With(toml));

            Assert.That(problem, Does.Contain("aperture_server_caps_token"));
            Assert.That(problem, Does.Contain("Aperture is required"));
        }

        [Test]
        public void TheModuleRefusesToInitializeWithoutAToken()
        {
            AssetCapsModule module = new AssetCapsModule();

            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => module.Initialize(With("[Startup]\n")));
            Assert.That(e.Message, Does.Contain("[Startup] aperture_server_caps_token"));
        }

        [Test]
        public void TheOldSwitchIsNotNeededAndDoesNothing()
        {
            AssetCapsModule module = new AssetCapsModule();

            Assert.DoesNotThrow(() => module.Initialize(With("[Startup]\nuse_aperture_server = false\naperture_server_caps_token = \"t\"\n")));
        }

        /// <summary>
        /// A stand-in for Aperture's control route: answers 200 to every request (ADDCAP is all RegisterCaps sends).
        /// </summary>
        private static HttpListener StartFakeAperture(out int port)
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            HttpListener listener = new HttpListener();
            listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
            listener.Start();
            return listener;
        }

        private static Caps RegisterCapsFor(string toml, out Scene scene, out HttpListener aperture)
        {
            int apertureLocalPort = 0;
            aperture = StartFakeAperture(out apertureLocalPort);
            Func<HttpListener, System.Threading.Tasks.Task> serve = async listener =>
            {
                try
                {
                    while (listener.IsListening)
                    {
                        HttpListenerContext context = await listener.GetContextAsync();
                        context.Response.StatusCode = 200;
                        context.Response.Close();
                    }
                }
                catch (Exception)
                {
                    // The listener was closed: the test is over.
                }
            };
            _ = serve(aperture);

            scene = SceneHelper.CreateScene(9158, 1000, 1000);
            // The URLs Aperture's address is built from (host and port): the fake listens on the loopback.
            ((Halcyon.Framework.Servers.HttpServer.BaseHttpServer)scene.CommsManager.HttpServer).HostName = "127.0.0.1";
            AssetCapsModule module = new AssetCapsModule();
            module.Initialize(With(toml.Replace("{port}", apertureLocalPort.ToString())));
            module.AddRegion(scene);

            Caps caps = new Caps(scene.CommsManager.HttpServer, "caps-path", UUID.Random(), "localhost");
            module.RegisterCaps(caps.AgentID, caps);
            return caps;
        }

        [Test]
        public void ViewerAssetIsTheSameUrlAsGetTextureAndGetMesh()
        {
            Scene scene;
            HttpListener aperture;
            Caps caps = RegisterCapsFor("[Startup]\naperture_server_port = {port}\naperture_server_caps_token = \"t\"\n", out scene, out aperture);
            try
            {
                Assert.That(caps.RefusalReason, Is.Null, "Aperture answered: the agent proceeds");
                Assert.That(caps.CapsHandlers.ContainsCap("ViewerAsset"), Is.True);
                string viewerAsset = caps.CapsHandlers["ViewerAsset"].ExternalHandlerURL;
                Assert.That(viewerAsset, Does.Contain("/CAPS/HTT/"));
                Assert.That(viewerAsset, Is.EqualTo(caps.CapsHandlers["GetTexture"].ExternalHandlerURL));
                if (caps.CapsHandlers.ContainsCap("GetMesh"))
                    Assert.That(caps.CapsHandlers["GetMesh"].ExternalHandlerURL, Is.EqualTo(viewerAsset));
            }
            finally
            {
                aperture.Close();
                SceneHelper.TearDownScene(scene);
            }
        }

        [Test]
        public void WhenApertureCannotBeReachedTheAgentIsRefusedWithAFixedReasonAndNothingIsRegistered()
        {
            Scene scene = SceneHelper.CreateScene(9159, 1000, 1000);
            try
            {
                ((Halcyon.Framework.Servers.HttpServer.BaseHttpServer)scene.CommsManager.HttpServer).HostName = "127.0.0.1";
                // A port nothing listens on: the loopback refuses the connection.
                TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();

                AssetCapsModule module = new AssetCapsModule();
                module.Initialize(With("[Startup]\naperture_server_port = " + closedPort + "\naperture_server_caps_token = \"t\"\n"));
                module.AddRegion(scene);
                Caps caps = new Caps(scene.CommsManager.HttpServer, "caps-path", UUID.Random(), "localhost");

                Assert.DoesNotThrow(() => module.RegisterCaps(caps.AgentID, caps));
                Assert.That(caps.RefusalReason, Is.EqualTo("This grid's asset service is unavailable. Please try again later."), "the fixed reason, with no address, port or token in it");
                Assert.That(caps.CapsHandlers.ContainsCap("UploadBakedTexture"), Is.False, "nothing else is registered for a refused agent");
                Assert.That(caps.CapsHandlers.ContainsCap("ViewerAsset"), Is.False);
                Assert.That(caps.CapsHandlers.ContainsCap("GetTexture"), Is.False);
                Assert.That(caps.CapsHandlers.ContainsCap("GetMesh"), Is.False, "the simulator has no GetMesh of its own to fall back to");
                Assert.DoesNotThrow(() => module.DeregisterCaps(caps.AgentID, caps));
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}
