using System.Linq;
using System.Net;
using System.Net.Sockets;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules.Avatar.Currency;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.CoreModules.Avatar.Profiles;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The classified advertisement's minimum price is told in the grid's own currency symbol (brief 53 D1): the alert used to carry the old
    /// InWorldz symbol as a literal, whatever the grid set.
    /// </summary>
    [TestFixture]
    public class OpenProfileCurrencyTests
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

        private string MinimumPriceAlert(IConfigSource config)
        {
            // The money module goes first, as in the region's start-up order: the profile module reads its symbol once.
            AvatarCurrency money = new AvatarCurrency();
            money.Initialize(m_scene, config);

            ConfigSource profileConfig = new ConfigSource();
            profileConfig.AddConfig("Startup");
            OpenProfileModule profile = new OpenProfileModule();
            profile.Initialize(m_scene, profileConfig);

            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            profile.ClassifiedInfoUpdate(UUID.Random(), 0, "A name", "A description", UUID.Zero, 1, UUID.Zero, Vector3.Zero, 0, 1, client);

            return client.Alerts.Single();
        }

        [Test]
        public void TheMinimumPriceAlertSaysHalByDefault()
        {
            string alert = MinimumPriceAlert(new ConfigSource());

            Assert.That(alert, Does.Contain("hal$" + OpenProfileModule.MIN_CLASSIFIED_PRICE), alert);
            Assert.That(alert, Does.Not.Contain("I'z"));
        }

        [Test]
        public void TheMinimumPriceAlertSaysTheGridsOwnSymbol()
        {
            ConfigSource config = new ConfigSource();
            config.AddConfig("Economy").Set("CurrencySymbol", "Elsewhere$");

            string alert = MinimumPriceAlert(config);

            Assert.That(alert, Does.Contain("Elsewhere$" + OpenProfileModule.MIN_CLASSIFIED_PRICE), alert);
        }
    }
}
