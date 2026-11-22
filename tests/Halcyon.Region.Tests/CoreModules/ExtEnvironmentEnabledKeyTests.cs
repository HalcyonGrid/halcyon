using System;
using System.Net;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>[Environment] Enabled</c> switched the legacy Windlight module, which brief 19 removed; the extended (EEP) environment is always on and the key is ignored (docs/configuration.md, docs/environment.md).
    /// An operator who kept <c>Enabled = false</c> to silence the legacy module must not lose the whole environment: no <c>ExtEnvironment</c>, no <c>IExtEnvironment</c>.
    /// </summary>
    [TestFixture]
    public class ExtEnvironmentEnabledKeyTests
    {
        [TestCase("false")]
        [TestCase("true")]
        public void AModuleBuiltWithTheOldEnabledKeyStillStartsTheEnvironment(string enabled)
        {
            Scene scene = SceneHelper.CreateFullScene(9271, 1000, 1000);
            try
            {
                global::Halcyon.Configuration.ConfigSource source = new global::Halcyon.Configuration.ConfigSource();
                source.AddConfig("Environment").Set("Enabled", enabled);

                ExtEnvironmentModule module = new ExtEnvironmentModule();
                module.Initialize(source);
                module.AddRegion(scene);
                module.RegionLoaded(scene);

                Assert.That(scene.RequestModuleInterface<IExtEnvironment>(), Is.SameAs(module), "the environment is on whatever the old key says");

                Caps caps = new Caps(new BaseHttpServer(9272, IPAddress.Loopback), "abc", UUID.Random(), "Region");
                scene.EventManager.TriggerOnRegisterCaps(caps.AgentID, caps);
                Assert.That(caps.CapsHandlers.ContainsCap("ExtEnvironment"), Is.True, "the settings capability is offered to every agent");

                module.RemoveRegion(scene);
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}
