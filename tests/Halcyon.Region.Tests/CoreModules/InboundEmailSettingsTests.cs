using System.Linq;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules.Scripting.EmailModules;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary><c>[SMTP] enabled</c> switches both halves of script mail: with it off, or with no section, a region receives no mail and has nothing to complain of.</summary>
    [TestFixture]
    [NonParallelizable]
    public class InboundEmailSettingsTests
    {
        private const string Store = "Server=127.0.0.1;Database=none;User ID=none;Password=none;";

        private static (bool Receives, bool Complained) Start(string enabled, string inbound, string connection, bool section = true)
        {
            Scene scene = SceneHelper.CreateFullScene(9396, 1000, 1000);
            try
            {
                ConfigSource source = new ConfigSource();
                source.AddConfig("Startup");
                if (section)
                {
                    IConfig smtp = source.AddConfig("SMTP");
                    if (enabled != null) smtp.Set("enabled", enabled);
                    if (inbound != null) smtp.Set("inbound", inbound);
                    if (connection != null) smtp.Set("inbound_storage_connection", connection);
                }

                using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
                {
                    new GetEmailModule().Initialize(scene, source);
                    return (scene.RequestModuleInterface<IGetEmailModule>() != null, log.Messages.Any(m => m.Contains("[InboundEmail]")));
                }
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        [Test]
        public void NoSectionReceivesNothingAndSaysNothing()
        {
            Assert.That(Start(null, null, null, section: false), Is.EqualTo((false, false)));
        }

        [TestCase("false", null)]
        [TestCase("false", Store)]
        [TestCase(null, null)]
        [TestCase(null, Store)]
        public void ScriptMailThatIsOffReceivesNothingAndSaysNothing(string enabled, string connection)
        {
            Assert.That(Start(enabled, null, connection), Is.EqualTo((false, false)));
        }

        [Test]
        public void InboundMailThatIsOffIsNoFault()
        {
            Assert.That(Start("true", "false", null), Is.EqualTo((false, false)));
        }

        [Test]
        public void ScriptMailThatIsOnWithNoStoreIsReported()
        {
            Assert.That(Start("true", null, null), Is.EqualTo((false, true)));
        }

        [Test]
        public void ScriptMailThatIsOnWithAStoreReceives()
        {
            Assert.That(Start("true", null, Store), Is.EqualTo((true, false)));
        }
    }
}
