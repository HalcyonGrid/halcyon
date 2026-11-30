using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
    /// Every payment in a region is one checked transaction: nothing is delivered and no <c>money</c> event fires unless the money moved, and no balance goes below zero (handoff brief 117, stage T, written
    /// before the fixes: these were red). The module runs against <see cref="EconomyLedger"/>, a stand-in for the economy database that undoes a rolled-back transaction, holds a locked row and lets a thread in
    /// between an unlocked read and the write that depends on it. The same claims against MySQL, with every payer on a connection of its own, are in <c>AvatarCurrencyMoneyMovesOnceIntegrationTests</c> (not run here).
    /// </summary>
    [TestFixture]
    public class AvatarCurrencyMoneyMovesOnceTests
    {
        private const int Gift = 5001;
        private const int PayObject = 5008;

        private Scene m_scene;
        private EconomyLedger m_ledger;
        private AvatarCurrency m_currency;
        private UUID m_system;
        private readonly Dictionary<UUID, MockClientAPI> m_clients = new Dictionary<UUID, MockClientAPI>();
        private uint m_nextLocalId = 91000;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19117, 1000, 1000);
            m_ledger = new EconomyLedger();
            m_currency = new AvatarCurrency();
            m_currency.Initialize(m_scene, new ConfigSource());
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

        /// <summary>An account that holds <paramref name="balance"/>; with <paramref name="inRegion"/> an avatar standing in the region too.</summary>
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

        /// <summary>A vendor: an object owned by <paramref name="owner"/> (a group's id for one deeded to the group), for sale or paid to.</summary>
        private SceneObjectGroup Vendor(UUID owner, int price, byte saleType = 1, bool group = false, bool transferable = true)
        {
            SceneObjectPart part = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f + 3 * m_scene.GetEntities().Count, 40f), Quaternion.Identity, Vector3.Zero, false)
            {
                Name = "Vendor", OwnerID = owner, SalePrice = price, ObjectSaleType = saleType,
            };
            if (group)
                part.GroupID = owner;
            uint perms = (uint)(PermissionMask.All | PermissionMask.Export);
            if (!transferable)
                perms &= ~(uint)PermissionMask.Transfer;
            part.BaseMask = part.OwnerMask = part.NextOwnerMask = perms;
            SceneObjectGroup vendor = new SceneObjectGroup(part);
            m_scene.AddNewSceneObject(vendor, false);
            return vendor;
        }

        private void Buy(UUID buyer, SceneObjectGroup vendor, int price, byte saleType = 1)
        {
            m_currency.ObjectBuy(m_clients[buyer], buyer, UUID.Zero, UUID.Zero, UUID.Zero, vendor.RootPart.LocalId, saleType, price);
        }

        private void Pay(UUID payer, UUID receiver, int amount, int type)
        {
            m_scene.EventManager.TriggerMoneyTransfer(m_scene, new EventManager.MoneyTransferArgs(payer, receiver, amount, type, "test"));
        }

        // ---------------------------------------------------------------- D1: a buy that charges nothing delivers nothing

        [Test]
        public void ABuyFromAnObjectDeededToAGroupAtAPriceDeliversNothingAndTheBuyerIsTold()
        {
            UUID buyer = Account(100);
            UUID groupId = UUID.Random();   // a group is not an account: it is not in users
            SceneObjectGroup vendor = Vendor(groupId, 10, group: true);

            Buy(buyer, vendor, 10);

            Assert.That(vendor.OwnerID, Is.EqualTo(groupId), "the object was not handed over");
            Assert.That(m_ledger.Moved, Is.Empty, "and nothing was charged");
            Assert.That(m_ledger.BalanceOf(buyer), Is.EqualTo(100));
            Assert.That(m_clients[buyer].Alerts, Is.Not.Empty, "the buyer is told");
        }

        [Test]
        public void ABuyWhoseChargeFailsDeliversNothing()
        {
            UUID buyer = Account(100);
            UUID seller = UUID.Random();   // no such account: the transfer cannot be made
            SceneObjectGroup vendor = Vendor(seller, 10);

            Buy(buyer, vendor, 10);

            Assert.That(vendor.OwnerID, Is.EqualTo(seller), "the object stays with its owner when the money cannot move");
            Assert.That(m_ledger.Moved, Is.Empty);
            Assert.That(m_clients[buyer].Alerts, Is.Not.Empty);
        }

        [Test]
        public void AnOrdinaryBuyChargesTheBuyerPaysTheSellerAndHandsTheObjectOver()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10);

            Buy(buyer, vendor, 10);

            Assert.That(vendor.OwnerID, Is.EqualTo(buyer));
            Assert.That(m_ledger.BalanceOf(buyer), Is.EqualTo(90));
            Assert.That(m_ledger.BalanceOf(seller), Is.EqualTo(10));
            Assert.That(m_ledger.Moved.Count, Is.EqualTo(2), "the credit and the debit");
        }

        // ---------------------------------------------------------------- D2: no money, no money event

        [Test]
        public void APaymentToAVendorDeededToAGroupRaisesNoMoneyEvent()
        {
            UUID payer = Account(100);
            UUID groupId = UUID.Random();
            SceneObjectGroup vendor = Vendor(groupId, 0, saleType: 0, group: true);
            List<int> paid = new List<int>();
            m_currency.OnObjectPaid += (obj, agent, amount) => paid.Add(amount);

            Pay(payer, vendor.RootPart.UUID, 10, PayObject);

            Assert.That(paid, Is.Empty, "no money moved, so the script is not told it did");
            Assert.That(m_ledger.Moved, Is.Empty);
            Assert.That(m_ledger.BalanceOf(payer), Is.EqualTo(100));
        }

        [Test]
        public void APaymentToAnObjectRaisesTheMoneyEventOnlyAfterTheMoneyMoved()
        {
            UUID payer = Account(100);
            UUID owner = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(owner, 0, saleType: 0);
            List<int> paid = new List<int>();
            m_currency.OnObjectPaid += (obj, agent, amount) => paid.Add(amount);

            Pay(payer, vendor.RootPart.UUID, 10, PayObject);

            Assert.That(paid, Is.EqualTo(new[] { 10 }));
            Assert.That(m_ledger.BalanceOf(payer), Is.EqualTo(90));
            Assert.That(m_ledger.BalanceOf(owner), Is.EqualTo(10));
        }

        [Test]
        public void APaymentThatCouldNotBeMadeRaisesNoMoneyEventWhateverTheReason()
        {
            UUID payer = Account(100);
            UUID owner = UUID.Random();   // an owner who is no account
            SceneObjectGroup vendor = Vendor(owner, 0, saleType: 0);
            List<int> paid = new List<int>();
            m_currency.OnObjectPaid += (obj, agent, amount) => paid.Add(amount);

            Pay(payer, vendor.RootPart.UUID, 10, PayObject);

            Assert.That(paid, Is.Empty);
            Assert.That(m_ledger.Moved, Is.Empty);
        }

        // ---------------------------------------------------------------- D7: the server decides what a payment is

        [Test]
        public void ATransactionTypeTheViewerSendsOutsideGiftAndPayObjectIsRefused()
        {
            UUID payer = Account(100);
            UUID payee = Account(0, inRegion: false);

            foreach (int type in new[] { 0, 1101, 1103, 5000, 5002, 6001, 9000, 10000, int.MaxValue, -1 })
                Pay(payer, payee, 10, type);

            Assert.That(m_ledger.Moved, Is.Empty, "no row is stored under a type of the viewer's choosing");
            Assert.That(m_ledger.BalanceOf(payer), Is.EqualTo(100));
            Assert.That(m_clients[payer].Alerts, Is.Not.Empty, "the payer is told");
        }

        [Test]
        public void AGiftIsStoredAsAGift()
        {
            UUID payer = Account(100);
            UUID payee = Account(0, inRegion: false);

            Pay(payer, payee, 10, Gift);

            Assert.That(m_ledger.Moved.Select(r => r.Type).Distinct(), Is.EqualTo(new[] { Gift }));
            Assert.That(m_ledger.BalanceOf(payee), Is.EqualTo(10));
        }

        // ---------------------------------------------------------------- D3: one checked transfer

        [Test]
        public void AChargeTheBalanceDoesNotCoverIsRefusedAndNothingIsWritten()
        {
            UUID agent = Account(5, inRegion: false);

            UUID id = m_currency.ApplyCharge(agent, 1101, 10, "upload");

            Assert.That(id, Is.EqualTo(UUID.Zero), "a refused charge has no transaction");
            Assert.That(m_ledger.Moved, Is.Empty);
            Assert.That(m_ledger.BalanceOf(agent), Is.EqualTo(5), "an account is never driven below zero");
        }

        [Test]
        public void AFailureBetweenTheTwoRowsOfATransferLeavesNothingBehind()
        {
            UUID agent = Account(100, inRegion: false);
            m_ledger.FailOnInsertNumber = 2;

            try { m_currency.ApplyCharge(agent, 1101, 10, "upload"); }
            catch (Exception) { }   // either answer is a failed charge; what matters is what it left

            Assert.That(m_ledger.Moved, Is.Empty, "no credit without its debit");
            Assert.That(m_ledger.BalanceOf(agent), Is.EqualTo(100));
            Assert.That(m_ledger.BalanceOf(m_system), Is.EqualTo(0));
        }

        [Test]
        public void TwentyThreadsChargingTenFromAHundredPayTenAndNoBalanceGoesNegative()
        {
            UUID agent = Account(100, inRegion: false);
            int paid = 0;
            using (ManualResetEventSlim go = new ManualResetEventSlim(false))
            {
                Task[] threads = Enumerable.Range(0, 20).Select(n => Task.Run(() =>
                {
                    go.Wait();
                    try
                    {
                        if (m_currency.ApplyCharge(agent, n % 2 == 0 ? Gift : 5000, 10, "pay") != UUID.Zero)
                            Interlocked.Increment(ref paid);
                    }
                    catch (Exception)
                    {
                        // a deadlock victim is a refused charge
                    }
                })).ToArray();
                go.Set();
                Task.WaitAll(threads);
            }

            Assert.That(paid, Is.LessThanOrEqualTo(10), "never more than the balance paid for");
            Assert.That(m_ledger.BalanceOf(agent), Is.GreaterThanOrEqualTo(0));
            Assert.That(m_ledger.BalanceOf(agent), Is.EqualTo(100 - 10L * paid), "what is gone is what was paid");
            Assert.That(m_ledger.BalanceOf(agent), Is.EqualTo(m_ledger.SumOf(agent)), "and the total is the sum of the rows");
        }

        // ---------------------------------------------------------------- D6: a balance is 64 bits

        [Test]
        public void ABalanceAboveTwoToTheThirtyFirstIsReadCorrectly()
        {
            UUID rich = Account(3000000000L, inRegion: false);

            long balance = m_currency.CurrentBalance(rich);

            Assert.That(balance, Is.EqualTo(3000000000L));
        }

        // ---------------------------------------------------------------- D4: a parcel changes hands only when it was paid for

        private sealed class LandSales
        {
            public readonly ILandObject Parcel = Substitute.For<ILandObject>();
            public EventManager.LandBuyArgs Args;
        }

        private LandSales BuyLand(UUID buyer, UUID seller, int price)
        {
            LandSales sale = new LandSales();
            sale.Parcel.landData.Returns(new LandData { OwnerID = seller, SalePrice = price, Name = "Parcel", AABBMin = new Vector3(0f, 0f, 0f) });
            sale.Args = new EventManager.LandBuyArgs(buyer, UUID.Zero, true, false, false, 1, 256, price, true)
            {
                parcel = sale.Parcel, originalParcelOwner = seller, originalParcelPrice = price, landValidated = true,
            };
            // the scene's order: the economy validates, then the economy's handler (charging) runs before the land module's (transferring); the land module's is added here after the economy's, as the catalog does
            LandManagementModule land = new LandManagementModule();
            m_scene.EventManager.OnLandBuy += land.handleLandBuyRequest;
            try
            {
                m_scene.EventManager.TriggerValidateLandBuy(m_scene, sale.Args);
                m_scene.EventManager.TriggerLandBuy(m_scene, sale.Args);
            }
            finally
            {
                m_scene.EventManager.OnLandBuy -= land.handleLandBuyRequest;
            }
            return sale;
        }

        [Test]
        public void AParcelWhoseChargeFailsStaysWithItsSeller()
        {
            UUID buyer = Account(100);
            UUID seller = UUID.Random();   // no such account: the charge cannot be made

            LandSales sale = BuyLand(buyer, seller, 50);

            sale.Parcel.DidNotReceive().updateLandSold(Arg.Any<UUID>(), Arg.Any<UUID>(), Arg.Any<bool>());
            Assert.That(m_ledger.Moved, Is.Empty);
            Assert.That(m_clients[buyer].Alerts, Is.Not.Empty, "the buyer is told");
        }

        [Test]
        public void AParcelThatWasPaidForChangesHands()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);

            LandSales sale = BuyLand(buyer, seller, 50);

            sale.Parcel.Received(1).updateLandSold(buyer, Arg.Any<UUID>(), Arg.Any<bool>());
            Assert.That(m_ledger.BalanceOf(buyer), Is.EqualTo(50));
            Assert.That(m_ledger.BalanceOf(seller), Is.EqualTo(50));
        }

        // ---------------------------------------------------------------- a classified is acted on only when it was paid for

        [Test]
        public void AClassifiedChargeThatFailsIsNotAuthorised()
        {
            UUID advertiser = Account(100);
            m_currency.CurrencyAccountID = UUID.Random();   // the system account is gone: the charge cannot be made
            EventManager.ClassifiedPaymentArgs args = new EventManager.ClassifiedPaymentArgs(advertiser, UUID.Random(), 0, 30, "Classified charge", false);

            m_scene.EventManager.TriggerClassifiedPayment(m_clients[advertiser], args);

            Assert.That(args.mIsAuthorized, Is.False, "the classified is not saved on a charge that did not happen");
            Assert.That(m_ledger.Moved, Is.Empty);
        }

        [Test]
        public void AClassifiedChargeThatSucceedsIsAuthorisedAndMovesTheMoney()
        {
            UUID advertiser = Account(100);
            EventManager.ClassifiedPaymentArgs args = new EventManager.ClassifiedPaymentArgs(advertiser, UUID.Random(), 0, 30, "Classified charge", false);

            m_scene.EventManager.TriggerClassifiedPayment(m_clients[advertiser], args);

            Assert.That(args.mIsAuthorized, Is.True);
            Assert.That(m_ledger.BalanceOf(advertiser), Is.EqualTo(70));
            Assert.That(m_ledger.BalanceOf(m_system), Is.EqualTo(30));
        }
    }
}
