using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.Currency;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Once a transfer has committed, nothing after it may turn the payment into an exception (handoff brief 117, review finding F1). The balance notification reads the balance on a new connection and
    /// the viewer's send can fail: with the charge made first, an exception there left the buyer charged and the thing not delivered (a parcel, a classified, a mesh upload) or told a script that money
    /// that moved had not. Each test below is one payer, run against a stand-in database whose plain reads fail after the first commit.
    /// </summary>
    [TestFixture]
    public class AvatarCurrencyAfterTheMoneyMovedTests
    {
        private Scene m_scene;
        private EconomyLedger m_ledger;
        private AvatarCurrency m_currency;
        private UUID m_system;
        private readonly Dictionary<UUID, MockClientAPI> m_clients = new Dictionary<UUID, MockClientAPI>();
        private uint m_nextLocalId = 92000;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19119, 1000, 1000);
            m_ledger = new EconomyLedger();
            m_currency = new AvatarCurrency();
            IConfigSource config = new ConfigSource();
            IConfig economy = config.AddConfig("Economy");
            economy.Set("PriceUpload", "10");
            economy.Set("PriceGroupCreate", "25");
            m_currency.Initialize(m_scene, config);
            m_currency.UseEconomyDatabase(m_ledger.Open);
            m_system = UUID.Random();
            m_currency.CurrencyAccountID = m_system;
            m_ledger.Seed(m_system, 0);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private UUID Account(long balance, bool inRegion = true)
        {
            UUID id = UUID.Random();
            m_ledger.Seed(id, balance);
            if (inRegion)
            {
                MockClientAPI client = new MockClientAPI { AgentId = id, Scene = m_scene };
                ScenePresence presence = new ScenePresence(m_scene, 256f, client) { UUID = id, LocalId = m_nextLocalId++, IsChildAgent = false, Firstname = "Pay", Lastname = "Er" };
                presence.RegisterToEvents();
                presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
                m_scene.SceneContents.AddScenePresence(presence);
                m_clients[id] = client;
            }
            return id;
        }

        private SceneObjectGroup Vendor(UUID owner, int price, byte saleType = 1)
        {
            SceneObjectPart part = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f + 3 * m_scene.GetEntities().Count, 40f), Quaternion.Identity, Vector3.Zero, false)
            {
                Name = "Vendor", OwnerID = owner, SalePrice = price, ObjectSaleType = saleType,
            };
            uint perms = (uint)(PermissionMask.All | PermissionMask.Export);
            part.BaseMask = part.OwnerMask = part.NextOwnerMask = perms;
            SceneObjectGroup vendor = new SceneObjectGroup(part);
            m_scene.AddNewSceneObject(vendor, false);
            return vendor;
        }

        [Test]
        public void ALandBuyWhoseBalanceNotificationFailsStillTransfersTheParcelItChargedFor()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            ILandObject parcel = Substitute.For<ILandObject>();
            parcel.landData.Returns(new LandData { OwnerID = seller, SalePrice = 50, Name = "P", AABBMin = Vector3.Zero });
            EventManager.LandBuyArgs args = new EventManager.LandBuyArgs(buyer, UUID.Zero, true, false, false, 1, 256, 50, true)
            { parcel = parcel, originalParcelOwner = seller, originalParcelPrice = 50, landValidated = true };
            LandManagementModule land = new LandManagementModule();
            m_scene.EventManager.OnLandBuyPaid += land.handleLandBuyRequest;
            m_ledger.FailPlainReadsAfterCommit = true;
            try
            {
                Assert.DoesNotThrow(() => m_scene.ProcessParcelBuy(args), "a failed notification is not a failed purchase");
            }
            finally
            {
                m_scene.EventManager.OnLandBuyPaid -= land.handleLandBuyRequest;
            }

            Assert.That(m_ledger.BalanceOf(buyer), Is.EqualTo(50));
            Assert.That(m_ledger.BalanceOf(seller), Is.EqualTo(50));
            Assert.That(args.amountDebited, Is.EqualTo(50));
            Assert.That(parcel.ReceivedCalls().Count(c => c.GetMethodInfo().Name == "updateLandSold"), Is.EqualTo(1), "the parcel changed hands: money and parcel move together");
        }

        [Test]
        public void AClassifiedWhoseBalanceNotificationFailsIsStillAuthorisedAndSaved()
        {
            UUID advertiser = Account(100);
            EventManager.ClassifiedPaymentArgs args = new EventManager.ClassifiedPaymentArgs(advertiser, UUID.Random(), 0, 30, "Classified charge", false);
            m_ledger.FailPlainReadsAfterCommit = true;

            Assert.DoesNotThrow(() => m_scene.EventManager.TriggerClassifiedPayment(m_clients[advertiser], args));

            Assert.That(args.mIsAuthorized, Is.True, "the fee was taken, so the ad is saved");
            Assert.That(m_ledger.BalanceOf(advertiser), Is.EqualTo(70));
        }

        [Test]
        public void AMeshUploadWhoseBalanceNotificationFailsIsStillChargedAndSaysSo()
        {
            UUID uploader = Account(100);
            m_ledger.FailPlainReadsAfterCommit = true;
            bool charged = false;

            Assert.DoesNotThrow(() => charged = m_currency.ApplyMeshUploadCharge(uploader, 1, 1));

            Assert.That(charged, Is.True, "the 20 was taken: the caller must go on and make the mesh, not leave it unmade and unrefunded");
            Assert.That(m_ledger.BalanceOf(uploader), Is.EqualTo(80));
        }

        [Test]
        public void AnUploadChargeSaysSoWhateverTheDatabaseDoesAfterTheCommit()
        {
            UUID agent = Account(100);
            m_ledger.FailPlainReadsAfterCommit = true;

            Assert.That(m_currency.ApplyUploadCharge(agent), Is.True);
            Assert.That(m_ledger.BalanceOf(agent), Is.EqualTo(90));
        }

        [Test]
        public void AGroupCreationChargeSaysSoWhateverTheDatabaseDoesAfterTheCommit()
        {
            UUID agent = Account(100);
            m_ledger.FailPlainReadsAfterCommit = true;

            Assert.That(m_currency.ApplyGroupCreationCharge(agent), Is.True);
            Assert.That(m_ledger.BalanceOf(agent), Is.EqualTo(75));
        }

        [Test]
        public void AScriptsPaymentWhoseBalanceNotificationFailsReturnsItsTransactionNumber()
        {
            UUID owner = Account(100);
            UUID payee = Account(0);
            SceneObjectGroup vendor = Vendor(owner, 0, 0);
            m_ledger.FailPlainReadsAfterCommit = true;
            string id = null;

            Assert.DoesNotThrow(() => id = m_currency.ObjectGiveMoney(vendor.UUID, owner, payee, 10, out string reason), "the script must not be told of an exception for money that moved (it would pay again)");

            Assert.That(id, Is.Not.Empty);
            Assert.That(m_ledger.BalanceOf(owner), Is.EqualTo(90));
            Assert.That(m_ledger.BalanceOf(payee), Is.EqualTo(10));
        }

        [Test]
        public void AnAvatarsPaymentToAnObjectStillRaisesTheMoneyEventWhenTheBalanceNotificationFails()
        {
            UUID payer = Account(100);
            UUID owner = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(owner, 0, 0);
            int events = 0;
            m_currency.OnObjectPaid += (id, from, amount) => events++;
            m_ledger.FailPlainReadsAfterCommit = true;

            Assert.DoesNotThrow(() => m_scene.EventManager.TriggerMoneyTransfer(m_scene, new EventManager.MoneyTransferArgs(payer, vendor.UUID, 10, 5008, "test")));

            Assert.That(m_ledger.BalanceOf(owner), Is.EqualTo(10));
            Assert.That(events, Is.EqualTo(1));
        }

        [Test]
        public void AnObjectBuyWhoseBalanceNotificationFailsKeepsTheSaleAndDoesNotRefund()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10, 1);
            m_ledger.FailPlainReadsAfterCommit = true;

            Assert.DoesNotThrow(() => m_currency.ObjectBuy(m_clients[buyer], buyer, UUID.Zero, UUID.Zero, UUID.Zero, vendor.RootPart.LocalId, 1, 10));

            Assert.That(vendor.OwnerID, Is.EqualTo(buyer), "delivered");
            Assert.That(m_ledger.BalanceOf(buyer), Is.EqualTo(90));
            Assert.That(m_ledger.BalanceOf(seller), Is.EqualTo(10));
            Assert.That(m_ledger.Moved.Count, Is.EqualTo(2), "the charge's two rows and no refund");
        }
    }
}
