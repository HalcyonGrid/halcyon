using System.Net;
using System.Net.Sockets;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.Currency;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>IMoneyModule.ObjectGiveMoney</c>, the one door <c>llGiveMoney</c> and <c>llTransferLindenDollars</c> use (handoff brief 105 batch S1-11, SECURITY). A region with no economy database keeps no
    /// balances and records nothing, so a payment cannot happen: the module says so ("SERVICE_ERROR") and returns no transaction. It used to look at the balance first, and a configured
    /// <c>MinDebugMoney</c> gave every account a balance with no database behind it: the payment "succeeded" and nothing moved. A transfer the ledger refused (<c>UUID.Zero</c>: no such avatar) was reported as
    /// the success "0".
    /// </summary>
    [TestFixture]
    public class AvatarCurrencyObjectGiveMoneyTests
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

        private SceneObjectGroup Payer(UUID owner)
        {
            SceneObjectPart part = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = "Payer", OwnerID = owner };
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        [Test]
        public void WithNoEconomyDatabaseNoPaymentIsMadeEvenWhenMinDebugMoneyGivesEveryoneABalance()
        {
            ConfigSource config = new ConfigSource();
            IConfig economy = config.AddConfig("Economy");
            economy.Set("MinDebugMoney", "100000");
            AvatarCurrency currency = new AvatarCurrency();
            currency.Initialize(m_scene, config);
            UUID owner = UUID.Random();
            SceneObjectGroup payer = Payer(owner);

            string transaction = currency.ObjectGiveMoney(payer.RootPart.UUID, owner, UUID.Random(), 10, out string reason);

            Assert.That(transaction, Is.Empty, "no transaction: nothing was recorded");
            Assert.That(reason, Is.EqualTo("SERVICE_ERROR"));
        }

        [Test]
        public void WithNoEconomyDatabaseAnAmountThatIsNotPositiveStillSaysInvalidAmount()
        {
            AvatarCurrency currency = new AvatarCurrency();
            currency.Initialize(m_scene, new ConfigSource());
            UUID owner = UUID.Random();
            SceneObjectGroup payer = Payer(owner);

            Assert.That(currency.ObjectGiveMoney(payer.RootPart.UUID, owner, UUID.Random(), 0, out string zero), Is.Empty);
            Assert.That(zero, Is.EqualTo("INVALID_AMOUNT"));
            Assert.That(currency.ObjectGiveMoney(payer.RootPart.UUID, owner, UUID.Random(), int.MinValue, out string negative), Is.Empty);
            Assert.That(negative, Is.EqualTo("INVALID_AMOUNT"));
        }
    }
}
