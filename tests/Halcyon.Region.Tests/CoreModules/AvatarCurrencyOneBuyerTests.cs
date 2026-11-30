using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Data;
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
    /// A thing that can be sold once is sold once (handoff brief 117, review findings F2 and F3). An object sold as the original, or a parcel, belongs to one region process: one in-process lock per object
    /// or parcel covers the re-check, the charge, the delivery and the reversal, so a second buyer who asked while the first was between his charge and his delivery waits, finds the thing sold, and is not charged.
    /// An object that was sold as the original is no longer for sale (the new owner did not put it up).
    /// </summary>
    [TestFixture]
    public class AvatarCurrencyOneBuyerTests
    {
        private Scene m_scene;
        private EconomyLedger m_ledger;
        private AvatarCurrency m_currency;
        private readonly Dictionary<UUID, MockClientAPI> m_clients = new Dictionary<UUID, MockClientAPI>();
        private uint m_nextLocalId = 93000;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19120, 1000, 1000);
            m_ledger = new EconomyLedger();
            m_currency = new AvatarCurrency();
            m_currency.Initialize(m_scene, new ConfigSource());
            m_currency.UseEconomyDatabase(m_ledger.Open);
            m_currency.CurrencyAccountID = UUID.Random();
            m_ledger.Seed(m_currency.CurrencyAccountID, 0);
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

        private void Buy(UUID buyer, SceneObjectGroup vendor, int price, byte saleType = 1)
        {
            m_currency.ObjectBuy(m_clients[buyer], buyer, UUID.Zero, UUID.Zero, UUID.Zero, vendor.RootPart.LocalId, saleType, price);
        }

        // ---------------------------------------------------------------- F3

        [Test]
        public void AnObjectSoldAsTheOriginalIsNoLongerForSaleAndAThirdAvatarCannotBuyItFromTheNewOwner()
        {
            UUID first = Account(100);
            UUID third = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10);

            Buy(first, vendor, 10);

            Assert.That(vendor.OwnerID, Is.EqualTo(first));
            Assert.That(vendor.RootPart.ObjectSaleType, Is.EqualTo((byte)0), "the new owner did not put it up for sale");
            Assert.That(vendor.GetParts().All(p => p.ObjectSaleType == 0), Is.True, "no part of it");

            m_ledger.ClearLog();
            Buy(third, vendor, 10);

            Assert.That(vendor.OwnerID, Is.EqualTo(first), "still the first buyer's");
            Assert.That(m_ledger.BalanceOf(third), Is.EqualTo(100), "and the third avatar was not charged");
            Assert.That(m_ledger.BalanceOf(first), Is.EqualTo(90), "nor was the first one paid or refunded anything");
        }

        // ---------------------------------------------------------------- F2, objects

        [Test]
        public void TwoBuyersOfOneObjectSoldAsTheOriginalAtTheSameMomentAreNotBothChargedAndTheSecondIsNotLeftWithNothing()
        {
            UUID first = Account(100);
            UUID second = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10);
            Task secondBuy = null;
            Func<Scene, IClientAPI, UUID, uint, byte, bool> real = m_currency.ObjectDelivery;
            m_currency.ObjectDelivery = (scene, client, category, localId, saleType) =>
            {
                if (secondBuy == null && client.AgentId == first)
                {
                    // the second buyer's whole purchase starts while the first is between his charge and his delivery
                    secondBuy = Task.Run(() => Buy(second, vendor, 10));
                    Thread.Sleep(500);
                }
                return real(scene, client, category, localId, saleType);
            };

            Buy(first, vendor, 10);
            Assert.That(secondBuy, Is.Not.Null);
            Assert.That(secondBuy.Wait(TimeSpan.FromSeconds(20)), Is.True, "the second buyer is not left waiting for ever");

            Assert.That(vendor.OwnerID, Is.EqualTo(first));
            Assert.That(m_ledger.BalanceOf(first), Is.EqualTo(90));
            Assert.That(m_ledger.BalanceOf(second), Is.EqualTo(100), "the second buyer found it sold and paid nothing");
            Assert.That(m_ledger.BalanceOf(seller), Is.EqualTo(10), "the seller was paid once");
            Assert.That(m_ledger.Moved.Count, Is.EqualTo(2), "one transfer: no charge and refund of the second buyer");
        }

        [Test]
        public void ABuyerOfAnotherObjectIsNotHeldUpByASaleThatIsBetweenItsChargeAndItsDelivery()
        {
            UUID first = Account(100);
            UUID other = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup held = Vendor(seller, 10);
            SceneObjectGroup free = Vendor(seller, 10);
            using (ManualResetEventSlim inside = new ManualResetEventSlim(false))
            using (ManualResetEventSlim release = new ManualResetEventSlim(false))
            {
                Func<Scene, IClientAPI, UUID, uint, byte, bool> real = m_currency.ObjectDelivery;
                m_currency.ObjectDelivery = (scene, client, category, localId, saleType) =>
                {
                    if (client.AgentId == first)
                    {
                        inside.Set();
                        release.Wait(TimeSpan.FromSeconds(20));
                    }
                    return real(scene, client, category, localId, saleType);
                };

                Task firstBuy = Task.Run(() => Buy(first, held, 10));
                Assert.That(inside.Wait(TimeSpan.FromSeconds(20)), Is.True);

                Task otherBuy = Task.Run(() => Buy(other, free, 10));
                bool done = otherBuy.Wait(TimeSpan.FromSeconds(10));
                release.Set();
                firstBuy.Wait(TimeSpan.FromSeconds(20));

                Assert.That(done, Is.True, "a different object has a different lock");
                Assert.That(free.OwnerID, Is.EqualTo(other));
                Assert.That(held.OwnerID, Is.EqualTo(first));
            }
        }

        [Test]
        public void ASaleThatTheOwnerTookOffSaleOrRepricedBetweenTheViewersRequestAndTheLockIsRefused()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10);
            vendor.RootPart.SalePrice = 15;

            Buy(buyer, vendor, 10);

            Assert.That(vendor.OwnerID, Is.EqualTo(seller));
            Assert.That(m_ledger.BalanceOf(buyer), Is.EqualTo(100));
        }

        [Test]
        public void AnOwnerChangeThatSaysTrueAndChangesNothingIsNotADeliveryAndTheBuyerIsRefunded()
        {
            // The check after the owner change in PerformObjectBuy (a mutation that removes it survived the review): the change says true, the owner is still the seller.
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10);
            m_scene.LiveOwnerChange = (client, part, group) => true;

            Buy(buyer, vendor, 10);

            Assert.That(vendor.OwnerID, Is.EqualTo(seller), "nothing was handed over");
            Assert.That(m_ledger.BalanceOf(buyer), Is.EqualTo(100), "so the payment went back");
            Assert.That(m_ledger.BalanceOf(seller), Is.EqualTo(0));
            Assert.That(m_ledger.Moved.Count(r => r.Type == 5005), Is.EqualTo(2), "as a refund: two rows of type 5005");
        }

        [Test]
        public void TheSaleLocksAreDroppedWhenTheLastBuyerLeaves()
        {
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10);
            int before = SaleLock.InUse;

            Buy(buyer, vendor, 10);

            Assert.That(SaleLock.InUse, Is.EqualTo(before), "the table does not grow with the number of objects sold");
        }

        // ---------------------------------------------------------------- F5(b)

        [Test]
        public void ACopyThatWasStoredIsDeliveredEvenWhenTheViewersNoticeOfItFails()
        {
            // Review F5(b): PerformObjectBuy case 2 stores the copy and then tells the viewer; a send that throws must not turn a delivered copy into a refund (the buyer would have the item and his money).
            UUID buyer = Account(100);
            UUID seller = Account(0, inRegion: false);
            SceneObjectGroup vendor = Vendor(seller, 10, saleType: 2);
            m_clients[buyer].SendInventoryItemCreateUpdateFailure = new InvalidOperationException("the viewer went away");
            IInventoryStorage storage = Substitute.For<IInventoryStorage>();
            storage.FindFolderForType(Arg.Any<UUID>(), Arg.Any<AssetType>()).Returns(ci => new InventoryFolderBase(UUID.Random(), "Objects", ci.ArgAt<UUID>(0), (short)AssetType.Object, UUID.Random(), 1));
            using (new InventoryProvidersSwap(new InventoryProviders(storage)))
            {
                TestCommunicationsManager comms = (TestCommunicationsManager)m_scene.CommsManager;
                comms.Profiles.Set(buyer, 0);
                comms.Profiles.SetFriendRights(buyer, UUID.Random(), 0);   // gives the account a cached user info over the stubbed storage

                bool delivered = false;
                Assert.DoesNotThrow(() => delivered = m_scene.PerformObjectBuy(m_clients[buyer], UUID.Zero, vendor.RootPart.LocalId, 2));

                Assert.That(delivered, Is.True, "the item was stored: that is a delivery");
            }
        }

        // ---------------------------------------------------------------- F2, parcels

        private sealed class Parcel
        {
            public ILandObject Land;
            public LandData Data;
            public int Sold;
        }

        private Parcel NewParcel(UUID owner, int price, Func<Parcel, Action> whileSelling = null)
        {
            Parcel parcel = new Parcel { Data = new LandData { OwnerID = owner, SalePrice = price, Name = "P", AABBMin = Vector3.Zero } };
            parcel.Land = Substitute.For<ILandObject>();
            parcel.Land.landData.Returns(ci => parcel.Data);
            Action wait = whileSelling != null ? whileSelling(parcel) : null;
            parcel.Land.When(l => l.updateLandSold(Arg.Any<UUID>(), Arg.Any<UUID>(), Arg.Any<bool>())).Do(ci =>
            {
                wait?.Invoke();
                LandData sold = parcel.Data.Copy();
                sold.OwnerID = ci.ArgAt<UUID>(0);
                sold.ClearSaleInfo();
                parcel.Data = sold;
                Interlocked.Increment(ref parcel.Sold);
            });
            return parcel;
        }

        private EventManager.LandBuyArgs LandArgs(UUID buyer, Parcel parcel, int localId, UUID owner, int price)
        {
            return new EventManager.LandBuyArgs(buyer, UUID.Zero, true, false, false, localId, 256, price, true)
            { parcel = parcel.Land, originalParcelOwner = owner, originalParcelPrice = price, landValidated = true };
        }

        [Test]
        public void TwoBuyersOfOneParcelAtTheSameMomentAreNotBothChargedAndTheSecondKeepsHisMoney()
        {
            UUID first = Account(100);
            UUID second = Account(100);
            UUID seller = Account(0, inRegion: false);
            using (ManualResetEventSlim inside = new ManualResetEventSlim(false))
            using (ManualResetEventSlim release = new ManualResetEventSlim(false))
            {
                Parcel parcel = NewParcel(seller, 50, p => () => { inside.Set(); release.Wait(TimeSpan.FromSeconds(20)); });
                LandManagementModule land = new LandManagementModule();
                m_scene.EventManager.OnLandBuyPaid += land.handleLandBuyRequest;
                try
                {
                    // both viewers' requests were validated against the parcel as it was: it is the seller's and for sale
                    EventManager.LandBuyArgs firstArgs = LandArgs(first, parcel, 1, seller, 50);
                    EventManager.LandBuyArgs secondArgs = LandArgs(second, parcel, 1, seller, 50);
                    Task firstBuy = Task.Run(() => m_scene.ProcessParcelBuy(firstArgs));
                    Assert.That(inside.Wait(TimeSpan.FromSeconds(20)), Is.True, "the first buyer is between his charge and the parcel changing hands");

                    Task secondBuy = Task.Run(() => m_scene.ProcessParcelBuy(secondArgs));
                    Thread.Sleep(500);
                    release.Set();
                    Assert.That(Task.WaitAll(new[] { firstBuy, secondBuy }, TimeSpan.FromSeconds(20)), Is.True);
                }
                finally
                {
                    m_scene.EventManager.OnLandBuyPaid -= land.handleLandBuyRequest;
                }

                Assert.That(parcel.Sold, Is.EqualTo(1), "the parcel changed hands once");
                Assert.That(parcel.Data.OwnerID, Is.EqualTo(first));
                Assert.That(m_ledger.BalanceOf(first), Is.EqualTo(50));
                Assert.That(m_ledger.BalanceOf(second), Is.EqualTo(100), "the second buyer was not charged for a parcel that was gone");
                Assert.That(m_ledger.BalanceOf(seller), Is.EqualTo(50));
            }
        }

        [Test]
        public void ABuyerOfAnotherParcelIsNotHeldUpByAPurchaseThatIsBetweenItsChargeAndTheTransfer()
        {
            UUID first = Account(100);
            UUID other = Account(100);
            UUID seller = Account(0, inRegion: false);
            using (ManualResetEventSlim inside = new ManualResetEventSlim(false))
            using (ManualResetEventSlim release = new ManualResetEventSlim(false))
            {
                Parcel held = NewParcel(seller, 50, p => () => { inside.Set(); release.Wait(TimeSpan.FromSeconds(20)); });
                Parcel free = NewParcel(seller, 50);
                LandManagementModule land = new LandManagementModule();
                m_scene.EventManager.OnLandBuyPaid += land.handleLandBuyRequest;
                try
                {
                    Task firstBuy = Task.Run(() => m_scene.ProcessParcelBuy(LandArgs(first, held, 1, seller, 50)));
                    Assert.That(inside.Wait(TimeSpan.FromSeconds(20)), Is.True);

                    Task otherBuy = Task.Run(() => m_scene.ProcessParcelBuy(LandArgs(other, free, 2, seller, 50)));
                    bool done = otherBuy.Wait(TimeSpan.FromSeconds(10));
                    release.Set();
                    firstBuy.Wait(TimeSpan.FromSeconds(20));

                    Assert.That(done, Is.True, "a different parcel has a different lock");
                    Assert.That(free.Data.OwnerID, Is.EqualTo(other));
                }
                finally
                {
                    m_scene.EventManager.OnLandBuyPaid -= land.handleLandBuyRequest;
                }
            }
        }
    }
}
