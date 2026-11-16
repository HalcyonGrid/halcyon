using System;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Halcyon.Configuration;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Caps = OpenSim.Framework.Communications.Capabilities.Caps;
using OpenSim.Region.CoreModules.Capabilities;
using OpenSim.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Whether the simulator hands textures and meshes to Aperture is one setting, and every way an operator writes
    /// it must mean the same thing: the sample file has <c>use_aperture_server = true</c>, which the module once read
    /// as text equal to "yes", so a configuration copied from the sample silently turned Aperture off.
    /// </summary>
    [TestFixture]
    public class AssetCapsModuleTests
    {
        private static bool UsesAperture(IConfigSource source)
        {
            AssetCapsModule module = new AssetCapsModule();
            module.Initialize(source);
            return (bool)typeof(AssetCapsModule).GetField("m_useAperture", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(module);
        }

        private static IConfigSource With(string toml)
        {
            TomlConfigSource source = TomlConfigSource.Parse(toml, "test");

            // The simulator's configuration is the merge of its layers with the aliases Application.CreateArgumentSource
            // registers, which is what lets "yes" and "on" be read as booleans.
            source.Alias.AddAlias("On", true);
            source.Alias.AddAlias("Off", false);
            source.Alias.AddAlias("True", true);
            source.Alias.AddAlias("False", false);
            source.Alias.AddAlias("Yes", true);
            source.Alias.AddAlias("No", false);
            return source;
        }

        [Test]
        public void ATomlBooleanTrueTurnsItOn()
        {
            Assert.That(UsesAperture(With("[Startup]\nuse_aperture_server = true\n")), Is.True);
        }

        [Test]
        public void ATomlBooleanFalseTurnsItOff()
        {
            Assert.That(UsesAperture(With("[Startup]\nuse_aperture_server = false\n")), Is.False);
        }

        [TestCase("yes")]
        [TestCase("true")]
        [TestCase("on")]
        public void TheOldSpellingsStillTurnItOn(string value)
        {
            Assert.That(UsesAperture(With("[Startup]\nuse_aperture_server = \"" + value + "\"\n")), Is.True);
        }

        [TestCase("no")]
        [TestCase("false")]
        public void TheOldSpellingsStillTurnItOff(string value)
        {
            Assert.That(UsesAperture(With("[Startup]\nuse_aperture_server = \"" + value + "\"\n")), Is.False);
        }

        [Test]
        public void ItIsOffWhenNothingSaysOtherwise()
        {
            Assert.That(UsesAperture(With("[Startup]\n")), Is.False);
            Assert.That(UsesAperture(With("[Other]\nx = 1\n")), Is.False);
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
            ((OpenSim.Framework.Servers.HttpServer.BaseHttpServer)scene.CommsManager.HttpServer).HostName = "127.0.0.1";
            AssetCapsModule module = new AssetCapsModule();
            module.Initialize(With(toml.Replace("{port}", apertureLocalPort.ToString())));
            module.AddRegion(scene);

            Caps caps = new Caps(scene.CommsManager.HttpServer, "caps-path", UUID.Random(), "localhost");
            module.RegisterCaps(caps.AgentID, caps);
            return caps;
        }

        [Test]
        public void WithApertureOnViewerAssetIsTheSameUrlAsGetTextureAndGetMesh()
        {
            Scene scene;
            HttpListener aperture;
            Caps caps = RegisterCapsFor("[Startup]\nuse_aperture_server = true\naperture_server_port = {port}\naperture_server_caps_token = \"t\"\n", out scene, out aperture);
            try
            {
                Assert.That(caps.CapsHandlers.ContainsCap("ViewerAsset"), Is.True);
                string viewerAsset = caps.CapsHandlers["ViewerAsset"].ExternalHandlerURL;
                Assert.That(viewerAsset, Does.Contain("/CAPS/HTT/"));
                Assert.That(viewerAsset, Is.EqualTo(caps.CapsHandlers["GetTexture"].ExternalHandlerURL));
            }
            finally
            {
                aperture.Close();
                SceneHelper.TearDownScene(scene);
            }
        }

        [Test]
        public void WithApertureOffTheSimulatorDoesNotOfferViewerAsset()
        {
            Scene scene;
            HttpListener aperture;
            Caps caps = RegisterCapsFor("[Startup]\nuse_aperture_server = false\n", out scene, out aperture);
            try
            {
                Assert.That(caps.CapsHandlers.ContainsCap("ViewerAsset"), Is.False, "The simulator does not serve assets (ADR 0027).");
                Assert.That(caps.CapsHandlers.ContainsCap("GetTexture"), Is.False);
            }
            finally
            {
                aperture.Close();
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}
