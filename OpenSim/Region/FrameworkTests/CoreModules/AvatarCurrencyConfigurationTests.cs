using System.Linq;
using System.Net;
using System.Net.Sockets;
using Halcyon.Configuration;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Avatar.Currency;
using OpenSim.Region.FrameworkTests.CoreModules;
using OpenSim.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// A configuration with no [Economy] section is a free economy, never a crash (brief 38, H3): the module used to read
    /// the section before testing it for null and took the whole simulator down with a NullReferenceException.
    /// </summary>
    [TestFixture]
    public class AvatarCurrencyConfigurationTests
    {
        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            ushort port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            m_scene = SceneHelper.CreateFullScene(port, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void AConfigurationWithNoEconomySectionStartsTheModuleAndSaysNoEconomyIsConfigured()
        {
            AvatarCurrency currency = new AvatarCurrency();

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Info))
            {
                Assert.DoesNotThrow(() => currency.Initialize(m_scene, new ConfigSource()));

                Assert.That(log.Messages.Count(m => m.Contains("[CURRENCY]") && m.Contains("No economy is configured")), Is.EqualTo(1), string.Join("\n", log.Messages));
            }

            Assert.That(m_scene.RequestModuleInterface<IMoneyModule>(), Is.SameAs(currency), "the money module is still registered");
        }

        [Test]
        public void AConfigurationWithNoEconomySectionCostsNothingAndAsksNoDatabase()
        {
            AvatarCurrency currency = new AvatarCurrency();
            currency.Initialize(m_scene, new ConfigSource());
            UUID agent = UUID.Random();

            EconomyData data = currency.GetEconomyData();
            Assert.That(data.PriceUpload, Is.EqualTo(0));
            Assert.That(data.PriceGroupCreate, Is.LessThanOrEqualTo(0));

            // No connection string anywhere: none of these may reach for a database (they would throw).
            Assert.That(currency.UploadChargeApplies(AssetType.Texture), Is.False);
            Assert.That(currency.UploadCovered(agent), Is.True);
            Assert.That(currency.GroupCreationCovered(agent), Is.True);
            Assert.DoesNotThrow(() => currency.ApplyGroupCreationCharge(agent));
            Assert.DoesNotThrow(() => currency.ApplyUploadCharge(agent));
        }

        [Test]
        public void AnEmptyEconomySectionAndAMissingOneGiveTheSamePrices()
        {
            AvatarCurrency missing = new AvatarCurrency();
            missing.Initialize(m_scene, new ConfigSource());
            EconomyData withNoSection = missing.GetEconomyData();

            var config = new ConfigSource();
            config.AddConfig("Economy");
            AvatarCurrency empty = new AvatarCurrency();
            empty.Initialize(m_scene, config);

            Assert.That(empty.GetEconomyData(), Is.EqualTo(withNoSection));
            Assert.That(empty.GetCurrencySymbol(), Is.EqualTo(missing.GetCurrencySymbol()));
        }
    }
}
