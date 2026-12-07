using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llSetParcelForSale</c>, <c>PARCEL_SALE_*</c> and <c>PERMISSION_PRIVILEGED_LAND_ACCESS</c> (handoff brief 123 item B2, batch S1-5, function table 629; SECURITY: it puts someone's land on the market). The
    /// wiki's rules: the script is the parcel owner's and the owner granted it the permission; a price above 0 unless one buyer is named; the codes of <c>PARCEL_SALE_*</c>; nothing is delayed. Halcyon's: the
    /// listing is the one the viewer's About Land makes (the flag, the price and the named buyer on the parcel) and the money moves only when someone buys, through the economy as for any parcel, so a region
    /// with no economy, or one whose product does not allow sales, refuses a listing (and still clears one); a sale that would carry the objects with it is refused because the region's sale does not.
    /// </summary>
    [TestFixture]
    public class LslSetParcelForSaleTests : LslGapFixture
    {
        private sealed class NoEconomy : IMoneyModule
        {
            public string GetCurrencySymbol() { return "L$"; }
            public bool UploadChargeApplies(AssetType type) { return false; }
            public bool UploadCovered(UUID agentID) { return true; }
            public bool ApplyUploadCharge(UUID agentID) { return true; }
            public int MeshUploadCharge(int meshCount, int textureCount) { return 0; }
            public bool MeshUploadCovered(UUID agentID, int meshCount, int textureCount) { return true; }
            public bool ApplyMeshUploadCharge(UUID agentID, int meshCount, int textureCount) { return true; }
            public bool GroupCreationCovered(UUID agentID) { return true; }
            public bool ApplyGroupCreationCharge(UUID agentID) { return true; }
            public bool AmountCovered(UUID agentID, int amount) { return true; }
            public UUID ApplyCharge(UUID agentID, int transCode, int transAmount, string transDesc) { return UUID.Zero; }
            public bool RefundCharge(UUID agentID, int amount, string transDesc) { return true; }
            public string ObjectGiveMoney(UUID objectID, UUID fromID, UUID toID, int amount, out string reason) { reason = ""; return ""; }
            public EconomyData GetEconomyData() { return new EconomyData(); }
            public event ObjectPaid OnObjectPaid { add { } remove { } }
        }

        private LandData m_data;
        private ILandObject m_parcel;
        private ILandChannel m_land;
        private readonly List<LandData> m_updates = new List<LandData>();

        [SetUp]
        public void SaleSetUp()
        {
            m_updates.Clear();   // the fixture is one object for every test
            m_data = new LandData { GlobalID = UUID.Random(), LocalID = 7, OwnerID = Owner, Name = "Mine", Area = 4096, Flags = (uint)ParcelFlags.AllowFly | (uint)ParcelFlags.ForSaleObjects };
            m_parcel = Substitute.For<ILandObject>();
            m_parcel.landData.Returns(_ => m_data);
            m_land = Substitute.For<ILandChannel>();
            m_land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(m_parcel);
            m_land.GetLandObject(Arg.Any<int>(), Arg.Any<int>()).Returns(m_parcel);
            m_land.When(l => l.UpdateLandObject(Arg.Any<int>(), Arg.Any<LandData>())).Do(call =>
            {
                m_updates.Add(call.Arg<LandData>());
                m_data = call.Arg<LandData>();
            });
            World.LandChannel = m_land;
            World.RegisterModuleInterface<IMoneyModule>(new NoEconomy());
        }

        /// <summary>A prim of <paramref name="objectOwner"/> holding a script owned by <paramref name="itemOwner"/> that holds the permission from <paramref name="granter"/>.</summary>
        private (SceneObjectPart Host, UUID Item) Seller(UUID? objectOwner = null, UUID? itemOwner = null, UUID? granter = null, int mask = ScriptBaseClass.PERMISSION_PRIVILEGED_LAND_ACCESS, bool groupOwned = false)
        {
            UUID owner = objectOwner ?? Owner;
            SceneObjectPart host = Host(owner);
            if (groupOwned)
                host.GroupID = owner;
            UUID item = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", OwnerID = itemOwner ?? owner, CreatorID = owner, ParentID = host.UUID, ParentPartID = host.UUID,
                Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, PermsGranter = granter ?? owner, PermsMask = mask,
            }, false, false);
            return (host, item);
        }

        private int Sell(string call, (SceneObjectPart Host, UUID Item)? seller = null)
        {
            (SceneObjectPart host, UUID item) = seller ?? Seller();
            return (int)Run(host, "integer r; default { state_entry() { r = " + call + "; } }", item).ScriptState.Globals[0];
        }

        // ---------------------------------------------------------------- the call and the numbers

        [Test]
        public void TheCallCompilesWithItsSignatureAndTheNumbersAreSecondLifes()
        {
            Assert.That(Compiles("default { state_entry() { integer r = llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5]); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { integer r = llSetParcelForSale(TRUE); } }"), Is.False, "two arguments");
            Assert.That(Compiles("default { state_entry() { integer r = llSetParcelForSale([], TRUE); } }"), Is.False, "an integer, then a list");
            Assert.That(new[] { ScriptBaseClass.PARCEL_SALE_OK, ScriptBaseClass.PARCEL_SALE_ERROR_NO_PARCEL, ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS, ScriptBaseClass.PARCEL_SALE_ERROR_IN_ESCROW,
                ScriptBaseClass.PARCEL_SALE_ERROR_INVALID_PRICE, ScriptBaseClass.PARCEL_SALE_ERROR_BAD_PARAMS }, Is.EqualTo(new[] { 0, 1, 2, 3, 4, 5 }));
            Assert.That(new[] { ScriptBaseClass.PARCEL_SALE_PRICE, ScriptBaseClass.PARCEL_SALE_AGENT, ScriptBaseClass.PARCEL_SALE_OBJECTS }, Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(ScriptBaseClass.PERMISSION_PRIVILEGED_LAND_ACCESS, Is.EqualTo(0x80000));
        }

        // ---------------------------------------------------------------- the listing

        [Test]
        public void ThePriceListsTheParcelWithTheOneTheViewerMakesAndLeavesTheOtherFlagsAlone()
        {
            int code = Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 500])");

            Assert.That(code, Is.EqualTo(ScriptBaseClass.PARCEL_SALE_OK));
            Assert.That(m_updates, Is.Not.Empty);
            Assert.That(m_data.SalePrice, Is.EqualTo(500));
            Assert.That(m_data.AuthBuyerID, Is.EqualTo(UUID.Zero), "anyone may buy");
            Assert.That(m_data.Flags & (uint)ParcelFlags.ForSale, Is.Not.EqualTo(0u));
            Assert.That(m_data.Flags & (uint)ParcelFlags.AllowFly, Is.Not.EqualTo(0u), "the other flags stay");
            Assert.That(m_data.OwnerID, Is.EqualTo(Owner), "no money moves and nothing changes hands");
            m_land.Received().UpdateLandObject(7, Arg.Any<LandData>());
        }

        [Test]
        public void ANamedBuyerMayBeSoldToForNothingButAPriceOfNothingToAnyoneIsRefused()
        {
            UUID buyer = UUID.Random();

            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_AGENT, \"" + buyer + "\", PARCEL_SALE_PRICE, 0])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_OK));
            Assert.That(m_data.AuthBuyerID, Is.EqualTo(buyer));
            Assert.That(m_data.SalePrice, Is.EqualTo(0));
            Assert.That(m_data.Flags & (uint)ParcelFlags.ForSale, Is.Not.EqualTo(0u));

            m_updates.Clear();
            m_data.ClearSaleInfo();
            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 0])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_INVALID_PRICE));
            Assert.That(Sell("llSetParcelForSale(TRUE, [])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_INVALID_PRICE), "no price is no price");
            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, -5, PARCEL_SALE_AGENT, \"" + buyer + "\"])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_INVALID_PRICE), "never a negative price");
            Assert.That(m_updates, Is.Empty);
        }

        [Test]
        public void ANullKeyBuyerIsNoBuyerSoThePriceRuleStillApplies()
        {
            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_AGENT, NULL_KEY, PARCEL_SALE_PRICE, 0])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_INVALID_PRICE));
        }

        [Test]
        public void FalseTakesTheParcelOffSaleAndClearsTheOptions()
        {
            m_data.SalePrice = 900;
            m_data.AuthBuyerID = UUID.Random();
            m_data.Flags |= (uint)ParcelFlags.ForSale | (uint)ParcelFlags.SellParcelObjects;

            Assert.That(Sell("llSetParcelForSale(FALSE, [PARCEL_SALE_PRICE, 5])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_OK), "the options of an off-sale call are of no use and not an error");

            Assert.That(m_data.SalePrice, Is.EqualTo(0));
            Assert.That(m_data.AuthBuyerID, Is.EqualTo(UUID.Zero));
            Assert.That(m_data.Flags & (uint)(ParcelFlags.ForSale | ParcelFlags.SellParcelObjects | ParcelFlags.ForSaleObjects), Is.EqualTo(0u));
            Assert.That(m_data.Flags & (uint)ParcelFlags.AllowFly, Is.Not.EqualTo(0u));
        }

        [Test]
        public void TheLastOfARepeatedOptionWinsAndAFloatPriceIsTruncated()
        {
            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 10, PARCEL_SALE_PRICE, 20.9])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_OK));
            Assert.That(m_data.SalePrice, Is.EqualTo(20));
        }

        [Test]
        public void ASaleThatLeavesTheObjectsOutIsAcceptedAndOneThatTakesThemIsRefusedBecauseTheRegionsSaleDoesNotCarryThem()
        {
            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5, PARCEL_SALE_OBJECTS, FALSE])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_OK));
            m_updates.Clear();

            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5, PARCEL_SALE_OBJECTS, TRUE])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_BAD_PARAMS));
            Assert.That(m_updates, Is.Empty);
            Assert.That(Say.Debug, Has.Some.Contains("objects"), "the script's owner is told why");
        }

        // ---------------------------------------------------------------- the parameters

        [Test]
        public void AParameterNoOneCanReadIsBadParamsAndNothingChanges()
        {
            string[] bad =
            {
                "[PARCEL_SALE_PRICE]",                                                // no value
                "[PARCEL_SALE_PRICE, \"five\"]",                                      // a string for a price
                "[PARCEL_SALE_PRICE, 5, 99, 1]",                                      // an option that is none
                "[PARCEL_SALE_PRICE, 5, PARCEL_SALE_AGENT, \"not a key\"]",           // a buyer that is no key
                "[PARCEL_SALE_PRICE, 5, PARCEL_SALE_AGENT, 12]",                      // a number for a buyer
                "[\"x\", 5]",                                                         // the option is a string
                "[PARCEL_SALE_PRICE, 1e30]",                                          // a price no integer holds
            };
            foreach (string options in bad)
                Assert.That(Sell("llSetParcelForSale(TRUE, " + options + ")"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_BAD_PARAMS), options);
            Assert.That(m_updates, Is.Empty);
        }

        // ---------------------------------------------------------------- who may

        [Test]
        public void WithoutThePermissionNothingHappens()
        {
            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5])", Seller(mask: ScriptBaseClass.PERMISSION_DEBIT)), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS), "another permission is not it");
            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5])", Seller(mask: 0)), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS));
            Assert.That(Sell("llSetParcelForSale(FALSE, [])", Seller(mask: 0)), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS), "taking it off sale needs it too");
            Assert.That(m_updates, Is.Empty);
        }

        [Test]
        public void ThePermissionMustHaveBeenGrantedByTheOwnerAndTheScriptMustBeTheOwners()
        {
            UUID stranger = UUID.Random();

            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5])", Seller(granter: stranger)), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS), "a stranger's grant");
            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5])", Seller(itemOwner: stranger)), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS), "a script of another dropped in");
            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5])", Seller(groupOwned: true)), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS), "an object deeded to a group cannot grant it");
            Assert.That(m_updates, Is.Empty);
        }

        [Test]
        public void TheObjectsOwnerMustBeTheParcelsOwner()
        {
            UUID stranger = UUID.Random();

            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5])", Seller(objectOwner: stranger)), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS), "someone else's object on the parcel");
            m_data.OwnerID = stranger;
            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS), "the parcel is someone else's");
            m_data.OwnerID = Owner;
            m_data.IsGroupOwned = true;
            m_data.GroupID = Owner;
            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS), "a group's parcel is not an avatar's to sell by script");
            Assert.That(m_updates, Is.Empty);
        }

        [Test]
        public void ThePermissionIsCheckedBeforeAnythingIsSaidAboutTheParameters()
        {
            Assert.That(Sell("llSetParcelForSale(TRUE, [99, 99])", Seller(mask: 0)), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS));
        }

        // ---------------------------------------------------------------- what is not there

        [Test]
        public void NoParcelUnderTheObjectIsCodeOne()
        {
            m_land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns((ILandObject)null);
            m_land.GetLandObject(Arg.Any<int>(), Arg.Any<int>()).Returns((ILandObject)null);

            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PARCEL));
        }

        [Test]
        public void AParcelInEscrowCannotBeListedButCanBeTakenOffSale()
        {
            m_data.AuctionID = 4242;

            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_IN_ESCROW));
            Assert.That(m_updates, Is.Empty);
            Assert.That(Sell("llSetParcelForSale(FALSE, [])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_OK));
        }

        // ---------------------------------------------------------------- the region's economy and product

        [Test]
        public void ARegionWithNoEconomyCannotListAParcelBecauseNoOneCouldBuyItButStillClearsOne()
        {
            World.UnregisterModuleInterface<IMoneyModule>(World.RequestModuleInterface<IMoneyModule>());
            m_data.Flags |= (uint)ParcelFlags.ForSale;
            m_data.SalePrice = 70;

            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS));
            Assert.That(m_updates, Is.Empty);
            Assert.That(Sell("llSetParcelForSale(FALSE, [])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_OK));
            Assert.That(m_data.SalePrice, Is.EqualTo(0));
        }

        [Test]
        public void AProductThatDoesNotAllowSalesRefusesAListingAsTheViewersAboutLandDoes()
        {
            World.RegionInfo.Product = ProductRulesUse.PlusUse;

            Assert.That(Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5])"), Is.EqualTo(ScriptBaseClass.PARCEL_SALE_ERROR_NO_PERMISSIONS));
            Assert.That(m_updates, Is.Empty);
        }

        [Test]
        public void ThereIsNoDelay()
        {
            Sell("llSetParcelForSale(TRUE, [PARCEL_SALE_PRICE, 5])");

            Assert.That(Delays, Is.Empty);
        }

        // ---------------------------------------------------------------- who may grant the permission

        [Test]
        public void OnlyTheObjectsOwnerMayGrantThePermissionAsWithDebit()
        {
            (SceneObjectPart host, UUID item) = Seller(mask: 0);
            UUID stranger = UUID.Random();

            Run(host, "default { state_entry() { llRequestPermissions(\"" + stranger + "\", PERMISSION_PRIVILEGED_LAND_ACCESS); } }", item);

            Assert.That(Say.Debug, Has.Some.Contains("PERMISSION_PRIVILEGED_LAND_ACCESS"), "asked of someone else it is dropped and the script is told");
            Say.Debug.Clear();

            Run(host, "default { state_entry() { llRequestPermissions(\"" + Owner + "\", PERMISSION_PRIVILEGED_LAND_ACCESS); } }", item);

            Assert.That(Say.Debug, Has.None.Contains("PERMISSION_PRIVILEGED_LAND_ACCESS"), "asked of the owner it is asked");
        }
    }
}
