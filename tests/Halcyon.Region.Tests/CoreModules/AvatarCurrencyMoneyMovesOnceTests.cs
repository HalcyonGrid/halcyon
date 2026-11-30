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

        // ---------------------------------------------------------------- stage 3: a priced object owned by a group is neither paid nor bought until group money exists

        private const string GroupRefusal = "group";

        [Test]
        public void AnObjectDeededToAGroupCannotBeBoughtAtAPriceAndTheBuyerIsToldWhy()
        {
            UUID buyer = Account(100);
            UUID groupId = UUID.Random();
            SceneObjectGroup vendor = Vendor(groupId, 10, group: true);
            int deliveries = 0;
            m_currency.ObjectDelivery = (scene, client, category, localId, saleType) => { deliveries++; return true; };

            Buy(buyer, vendor, 10);

            Assert.That(m_clients[buyer].Alerts.Any(a => a.IndexOf(GroupRefusal, StringComparison.OrdinalIgnoreCase) >= 0 && a.IndexOf("until group money exists", StringComparison.OrdinalIgnoreCase) >= 0), Is.True,
                "the buyer is told that group-owned objects cannot be paid until group money exists");
            Assert.That(deliveries, Is.EqualTo(0));
            Assert.That(m_ledger.Moved, Is.Empty);
        }

        [Test]
        public void AnObjectDeededToAGroupCannotBePaidAndThePayerIsToldWhyWithoutTheEconomyBeingAsked()
        {
            UUID payer = Account(100);
            UUID groupId = UUID.Random();
            SceneObjectGroup vendor = Vendor(groupId, 0, saleType: 0, group: true);
            List<int> paid = new List<int>();
            m_currency.OnObjectPaid += (obj, agent, amount) => paid.Add(amount);
            m_ledger.ClearLog();

            Pay(payer, vendor.RootPart.UUID, 10, PayObject);

            Assert.That(m_clients[payer].Alerts.Any(a => a.IndexOf(GroupRefusal, StringComparison.OrdinalIgnoreCase) >= 0 && a.IndexOf("until group money exists", StringComparison.OrdinalIgnoreCase) >= 0), Is.True);
            Assert.That(paid, Is.Empty);
            Assert.That(m_ledger.Log, Is.Empty, "refused before the balance is looked at");
        }

        [Test]
        public void AnObjectDeededToAGroupAtNoPriceIsStillGivenAway()
        {
            UUID buyer = Account(100);
            UUID groupId = UUID.Random();
            SceneObjectGroup vendor = Vendor(groupId, 0, group: true);

            Buy(buyer, vendor, 0);

            Assert.That(vendor.OwnerID, Is.EqualTo(buyer), "a free object needs no group money");
            Assert.That(m_ledger.Moved, Is.Empty);
        }

        [Test]
        public void AnObjectOwnedByAnAvatarWhoseGroupIsSetIsNotAGroupObject()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10);
            vendor.RootPart.GroupID = UUID.Random();   // set to a group, owned by the avatar: not deeded

            Buy(buyer, vendor, 10);

            Assert.That(vendor.OwnerID, Is.EqualTo(buyer));
            Assert.That(m_ledger.BalanceOf(seller), Is.EqualTo(10));
        }

        [Test]
        public void APaymentToAnObjectThatIsNotThereIsRefusedAndNothingMoves()
        {
            UUID payer = Account(100);
            List<int> paid = new List<int>();
            m_currency.OnObjectPaid += (obj, agent, amount) => paid.Add(amount);

            Assert.DoesNotThrow(() => Pay(payer, UUID.Random(), 10, PayObject), "a viewer can name an object that is not there");

            Assert.That(paid, Is.Empty);
            Assert.That(m_ledger.Moved, Is.Empty);
            Assert.That(m_clients[payer].Alerts, Is.Not.Empty);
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
            // the scene's own order: validate, charge, and only then transfer (the land module listens for the last step)
            LandManagementModule land = new LandManagementModule();
            m_scene.EventManager.OnLandBuyPaid += land.handleLandBuyRequest;
            try
            {
                m_scene.ProcessParcelBuy(sale.Args);
            }
            finally
            {
                m_scene.EventManager.OnLandBuyPaid -= land.handleLandBuyRequest;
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

        [Test]
        public void AParcelThatWasPaidForSaysWhatWasDebited()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);

            LandSales sale = BuyLand(buyer, seller, 50);

            Assert.That(sale.Args.amountDebited, Is.EqualTo(50), "the land module transfers the parcel on this and on nothing else");
        }

        [Test]
        public void AParcelThatWasNotPaidForSaysNothingWasDebited()
        {
            UUID buyer = Account(100);
            UUID seller = UUID.Random();

            LandSales sale = BuyLand(buyer, seller, 50);

            Assert.That(sale.Args.amountDebited, Is.EqualTo(-1), "not zero: a parcel at no price is debited 0");
        }

        [Test]
        public void AParcelAtNoPriceFromAGroupIsGivenAwayAndNothingIsRecorded()
        {
            UUID buyer = Account(100);
            UUID groupId = UUID.Random();   // a group is no account: a free parcel needs none

            LandSales sale = BuyLand(buyer, groupId, 0);

            sale.Parcel.Received(1).updateLandSold(buyer, Arg.Any<UUID>(), Arg.Any<bool>());
            Assert.That(sale.Args.amountDebited, Is.EqualTo(0));
            Assert.That(m_ledger.Moved, Is.Empty);
        }

        [Test]
        public void TheLandModuleDoesNotTransferAParcelTheEconomyDidNotCharge()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            ILandObject parcel = Substitute.For<ILandObject>();
            parcel.landData.Returns(new LandData { OwnerID = seller, SalePrice = 50 });
            EventManager.LandBuyArgs args = new EventManager.LandBuyArgs(buyer, UUID.Zero, true, false, false, 1, 256, 50, true) { parcel = parcel, landValidated = true, economyValidated = true };

            new LandManagementModule().handleLandBuyRequest(m_scene, args);

            parcel.DidNotReceive().updateLandSold(Arg.Any<UUID>(), Arg.Any<UUID>(), Arg.Any<bool>());
        }

        [Test]
        public void AParcelThatChangedHandsAfterItWasValidatedIsNotChargedFor()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            UUID someoneElse = Account(0, inRegion: false);
            LandSales sale = new LandSales();
            sale.Parcel.landData.Returns(new LandData { OwnerID = someoneElse, SalePrice = 50 });   // sold to someone else since the validation
            sale.Args = new EventManager.LandBuyArgs(buyer, UUID.Zero, true, false, false, 1, 256, 50, true) { parcel = sale.Parcel, originalParcelOwner = seller, originalParcelPrice = 50, landValidated = true };

            m_scene.ProcessParcelBuy(sale.Args);

            Assert.That(m_ledger.Moved, Is.Empty, "the buyer paid nobody");
            Assert.That(sale.Args.amountDebited, Is.EqualTo(-1));
            Assert.That(m_clients[buyer].Alerts, Is.Not.Empty);
        }

        // ---------------------------------------------------------------- charge, then deliver, and give the money back when delivery fails

        [Test]
        public void EveryCheckOnTheObjectRunsBeforeTheChargeAndBeforeDelivery()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10, transferable: false);
            int deliveries = 0;
            m_currency.ObjectDelivery = (scene, client, category, localId, saleType) => { deliveries++; return true; };

            Buy(buyer, vendor, 10);

            Assert.That(deliveries, Is.EqualTo(0), "a sale the object's permissions refuse is refused before anything happens");
            Assert.That(m_ledger.Moved, Is.Empty);
            Assert.That(m_clients[buyer].Alerts, Is.Not.Empty);
        }

        [Test]
        public void ADeliveryThatFailsAfterTheChargeIsReversedAndTheBuyerIsToldHeIsWhole()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10);
            m_currency.ObjectDelivery = (scene, client, category, localId, saleType) => false;

            Buy(buyer, vendor, 10);

            Assert.That(vendor.OwnerID, Is.EqualTo(seller));
            Assert.That(m_ledger.BalanceOf(buyer), Is.EqualTo(100), "the payment came back");
            Assert.That(m_ledger.BalanceOf(seller), Is.EqualTo(0));
            Assert.That(m_ledger.Moved.Count, Is.EqualTo(4), "the charge and its reversal, both on the record");
            Assert.That(m_ledger.Moved.Skip(2).All(r => r.Type == 5005), "the reversal is a refund");
            Assert.That(m_clients[buyer].Alerts.Any(a => a.IndexOf("refund", StringComparison.OrdinalIgnoreCase) >= 0), Is.True, "the buyer is told");
        }

        [Test]
        public void TheReversalIsMadeEvenWhenTheSellerHasSpentTheMoneyAlready()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            UUID elsewhere = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10);
            m_currency.ObjectDelivery = (scene, client, category, localId, saleType) =>
            {
                // between the charge and the failure the seller pays the 10 away (another region process)
                Assert.That(m_currency.Transfer(seller, elsewhere, 10, 5001, "spent").Paid, Is.True);
                return false;
            };

            Buy(buyer, vendor, 10);

            Assert.That(m_ledger.BalanceOf(buyer), Is.EqualTo(100), "the buyer is not left short because the seller is");
            Assert.That(m_ledger.BalanceOf(seller), Is.EqualTo(-10), "the seller is in debt: he was paid by a sale that did not happen and spent it");
        }

        [Test]
        public void ADeliveryThatThrowsIsAFailedDeliveryAndTheChargeIsReversed()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10);
            m_currency.ObjectDelivery = (scene, client, category, localId, saleType) => throw new InvalidOperationException("the store failed");

            Assert.DoesNotThrow(() => Buy(buyer, vendor, 10));

            Assert.That(m_ledger.BalanceOf(buyer), Is.EqualTo(100));
        }

        [Test]
        public void AReversalThatCannotBeMadeIsToldToTheBuyerSoThatSomeoneCanPutItRight()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10);
            m_currency.ObjectDelivery = (scene, client, category, localId, saleType) =>
            {
                m_ledger.FailOnInsertNumber = 3;   // the reversal's first row
                return false;
            };

            Buy(buyer, vendor, 10);

            Assert.That(m_ledger.BalanceOf(buyer), Is.EqualTo(90), "the money did not come back");
            Assert.That(m_clients[buyer].Alerts.Any(a => a.IndexOf("report", StringComparison.OrdinalIgnoreCase) >= 0), Is.True, "the buyer is told to report it");
        }

        [Test]
        public void AFreeBuyAndAnOwnersTestBuyAreDeliveredAndMoveNothing()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            int deliveries = 0;
            m_currency.ObjectDelivery = (scene, client, category, localId, saleType) => { deliveries++; return true; };

            Buy(buyer, Vendor(seller, 0), 0);
            Buy(buyer, Vendor(buyer, 25), 25);

            Assert.That(deliveries, Is.EqualTo(2));
            Assert.That(m_ledger.Moved, Is.Empty);
        }

        [Test]
        public void TheSellerIsToldOfTheSaleAndNotTheBuyerTwice()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0);   // in the region
            SceneObjectGroup vendor = Vendor(seller, 10);

            Buy(buyer, vendor, 10);

            Assert.That(m_clients[seller].MoneyBalances.Any(b => b.Description.Contains("paid you")), Is.True, "the seller hears that he was paid");
            Assert.That(m_clients[buyer].MoneyBalances.Count(b => b.Description.Contains("paid you")), Is.EqualTo(0), "the buyer, who now owns the object, is not told he was paid");
        }

        // ---------------------------------------------------------------- the money that goes back

        [Test]
        public void ARefundMovesTheMoneyBackEvenFromAnAccountThatHoldsNothing()
        {
            UUID agent = Account(70, inRegion: false);

            bool refunded = m_currency.RefundCharge(agent, 30, "Classified charge refunded");

            Assert.That(refunded, Is.True);
            Assert.That(m_ledger.BalanceOf(agent), Is.EqualTo(100));
            Assert.That(m_ledger.BalanceOf(m_system), Is.EqualTo(-30), "the system account is not asked for a balance");
            Assert.That(m_ledger.Moved.Select(r => r.Type).Distinct(), Is.EqualTo(new[] { 5005 }));
        }

        [Test]
        public void ARefundThatCannotBeMadeSaysSo()
        {
            m_ledger.FailOnInsertNumber = 1;

            Assert.That(m_currency.RefundCharge(Account(70, inRegion: false), 30, "x"), Is.False);
            Assert.That(m_currency.RefundCharge(Account(70, inRegion: false), 0, "nothing to give back"), Is.True);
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
