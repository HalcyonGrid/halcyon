using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llGiveMoney</c> and <c>llTransferLindenDollars</c> (handoff brief 105 batch S1-11, SECURITY): money moves only through the economy interface, only from the account of the object's owner, only
    /// when that owner granted <c>PERMISSION_DEBIT</c> to the script, only for a positive amount to a real key, and at most 30 payments in 30 seconds for all the scripts of one owner in a region. With no
    /// economy at all the function fails the way the wiki's functions fail (0, or a <c>transaction_result</c> that says it failed): it never shouts "not implemented". These tests use a recording stand-in for
    /// the economy so that what the function asks of it, and what it never asks, is exact.
    /// </summary>
    [TestFixture]
    public class LslGiveMoneyTests : LslGapFixture
    {
        private sealed class Ledger : IMoneyModule
        {
            public readonly List<(UUID Object, UUID From, UUID To, int Amount)> Payments = new List<(UUID, UUID, UUID, int)>();
            public string FailWith;
            public int Calls;   // every time the economy was asked, whatever it answered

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
            public EconomyData GetEconomyData() { return new EconomyData(); }
            public event ObjectPaid OnObjectPaid { add { } remove { } }

            public string ObjectGiveMoney(UUID objectID, UUID fromID, UUID toID, int amount, out string reason)
            {
                Calls++;
                if (FailWith != null)
                {
                    reason = FailWith;
                    return string.Empty;
                }
                Payments.Add((objectID, fromID, toID, amount));
                reason = string.Empty;
                return "1000" + Payments.Count;
            }
        }

        private Ledger m_ledger;
        private long m_now;
        private readonly UUID m_payee = UUID.Random();

        [SetUp]
        public void MoneySetUp()
        {
            m_ledger = new Ledger();
            World.RegisterModuleInterface<IMoneyModule>(m_ledger);
            m_now = 1_000_000;
            PaymentRateLimiter.Clock = () => m_now;
            PaymentRateLimiter.Reset();
        }

        [TearDown]
        public void MoneyTearDown()
        {
            PaymentRateLimiter.Clock = null;
            PaymentRateLimiter.Reset();
        }

        /// <summary>A prim of <paramref name="objectOwner"/> holding a script item whose owner is <paramref name="itemOwner"/> and whose permissions were granted by <paramref name="granter"/>.</summary>
        private (SceneObjectPart Host, UUID Item) Payer(UUID? objectOwner = null, UUID? itemOwner = null, UUID? granter = null, int mask = ScriptBaseClass.PERMISSION_DEBIT, bool groupOwned = false)
        {
            UUID owner = objectOwner ?? Owner;
            SceneObjectPart host = Host(owner);
            if (groupOwned)
                host.GroupID = owner;
            UUID item = UUID.Random();
            TaskInventoryItem entry = new TaskInventoryItem
            {
                ItemID = item, Name = "script", OwnerID = itemOwner ?? owner, CreatorID = owner, ParentID = host.UUID, ParentPartID = host.UUID,
                Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, PermsGranter = granter ?? owner, PermsMask = mask,
            };
            host.Inventory.AddInventoryItem(entry, false, false);
            return (host, item);
        }

        private int Give(SceneObjectPart host, UUID item, string destination, string amount)
        {
            Interpreter i = Run(host, "integer r; default { state_entry() { r = llGiveMoney(\"" + destination + "\", " + amount + "); } }", item);
            return (int)i.ScriptState.Globals[0];
        }

        private string Transfer(SceneObjectPart host, UUID item, string destination, string amount)
        {
            Interpreter i = Run(host, "string r; default { state_entry() { r = (string)llTransferLindenDollars(\"" + destination + "\", " + amount + "); } }", item);
            return (string)i.ScriptState.Globals[0];
        }

        private (int Success, string Data) LastTransactionResult()
        {
            var posted = Engine.PostedScriptEvents.Last(e => e.Event.EventName == "transaction_result");
            return ((int)posted.Event.Params[1], (string)posted.Event.Params[2]);
        }

        // ---------------------------------------------------------------- what works

        [Test]
        public void AnOwnersPaymentGoesThroughTheEconomyFromTheOwnersAccountForTheOwnersObject()
        {
            var p = Payer();
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "25"), Is.EqualTo(1));
            Assert.That(m_ledger.Payments, Has.Count.EqualTo(1));
            Assert.That(m_ledger.Payments[0], Is.EqualTo((p.Host.ParentGroup.RootPart.UUID, Owner, m_payee, 25)));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void ATransferToAnAvatarAnswersTheTransactionResultEventAndSaysSo()
        {
            var p = Payer();
            Transfer(p.Host, p.Item, m_payee.ToString(), "7");
            Assert.That(m_ledger.Payments.Select(x => x.Amount), Is.EqualTo(new[] { 7 }));
            Assert.That(LastTransactionResult().Success, Is.EqualTo(1));
        }

        // ---------------------------------------------------------------- the economy is not there

        [Test]
        public void WithNoEconomyModuleGiveMoneyFailsAsADocumentedFailureAndNeverShoutsNotImplemented()
        {
            World.UnregisterModuleInterface<IMoneyModule>(m_ledger);
            var p = Payer();
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "25"), Is.EqualTo(0));
            Assert.That(Say.Debug.Any(s => s.IndexOf("implemented", StringComparison.OrdinalIgnoreCase) >= 0), Is.False, string.Join(" | ", Say.Debug));
        }

        [Test]
        public void WithNoEconomyModuleATransferReportsAFailedTransactionAndNeverShoutsNotImplemented()
        {
            World.UnregisterModuleInterface<IMoneyModule>(m_ledger);
            var p = Payer();
            Transfer(p.Host, p.Item, m_payee.ToString(), "25");
            (int success, string data) = LastTransactionResult();
            Assert.That(success, Is.EqualTo(0));
            Assert.That(data, Is.EqualTo("SERVICE_ERROR"));
            Assert.That(Say.Debug.Any(s => s.IndexOf("implemented", StringComparison.OrdinalIgnoreCase) >= 0), Is.False, string.Join(" | ", Say.Debug));
        }

        [Test]
        public void AnEconomyThatRefusesIsAFailureAndTheReasonIsTheEventsData()
        {
            m_ledger.FailWith = "LINDENDOLLAR_INSUFFICIENTFUNDS";
            var p = Payer();
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "25"), Is.EqualTo(0));
            Transfer(p.Host, p.Item, m_payee.ToString(), "25");
            Assert.That(LastTransactionResult(), Is.EqualTo((0, "LINDENDOLLAR_INSUFFICIENTFUNDS")));
        }

        // ---------------------------------------------------------------- permission: whose money, whose say

        [Test]
        public void WithoutThePermissionNothingIsAskedOfTheEconomy()
        {
            var p = Payer(mask: 0);
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "25"), Is.EqualTo(0));
            Transfer(p.Host, p.Item, m_payee.ToString(), "25");
            Assert.That(m_ledger.Payments, Is.Empty);
            Assert.That(Say.Debug, Is.Not.Empty, "the one line the wiki documents");
        }

        [Test]
        public void ADebitPermissionGrantedByAnyoneButTheOwnerPaysNothing()
        {
            var p = Payer(granter: UUID.Random());
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "25"), Is.EqualTo(0));
            Transfer(p.Host, p.Item, m_payee.ToString(), "25");
            Assert.That(m_ledger.Payments, Is.Empty);
        }

        /// <summary>
        /// The hole the old check left: a script of avatar B (dropped into A's object that allows drops) asks B for the permission and B grants it. The grant is B's, so the check "granted by the script's owner"
        /// passed, and the money came from the <i>object's</i> owner A. The money is the object owner's: the script must belong to that owner and the owner must have granted.
        /// </summary>
        [Test]
        public void AScriptOfAnotherOwnerInsideSomeonesObjectCannotSpendTheObjectOwnersMoney()
        {
            UUID attacker = UUID.Random();
            var p = Payer(objectOwner: Owner, itemOwner: attacker, granter: attacker);
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "25"), Is.EqualTo(0));
            Transfer(p.Host, p.Item, m_payee.ToString(), "25");
            Assert.That(m_ledger.Payments, Is.Empty, "no payment from the owner's account, and none from the attacker's for the owner's object either");
        }

        [Test]
        public void AScriptOfTheOwnerGrantedByThatOwnerStillPaysEvenWhenTheObjectWasGivenAround()
        {
            UUID newOwner = UUID.Random();
            var p = Payer(objectOwner: newOwner, itemOwner: newOwner, granter: newOwner);
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "5"), Is.EqualTo(1));
            Assert.That(m_ledger.Payments[0].From, Is.EqualTo(newOwner));
        }

        [Test]
        public void AnObjectDeededToAGroupCannotGiveMoney()
        {
            var p = Payer(groupOwned: true);
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "25"), Is.EqualTo(0));
            Transfer(p.Host, p.Item, m_payee.ToString(), "25");
            Assert.That(m_ledger.Payments, Is.Empty);
        }

        [Test]
        public void AScriptThatIsNotInThePrimPaysNothing()
        {
            var p = Payer();
            Assert.That(Give(p.Host, UUID.Random(), m_payee.ToString(), "25"), Is.EqualTo(0));
            Assert.That(m_ledger.Payments, Is.Empty);
        }

        // ---------------------------------------------------------------- the amount and the payee

        [TestCase("0")]
        [TestCase("-1")]
        [TestCase("-2147483648")]
        public void AnAmountThatIsNotPositiveIsNeverAskedOfTheEconomy(string amount)
        {
            var p = Payer();
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), amount), Is.EqualTo(0));
            Transfer(p.Host, p.Item, m_payee.ToString(), amount);
            Assert.That(m_ledger.Payments, Is.Empty);
            Assert.That(LastTransactionResult().Success, Is.EqualTo(0));
        }

        [Test]
        public void ARealButHugeAmountIsTheEconomysToRefuseAndIsPassedWholeNeverWrapped()
        {
            var p = Payer();
            Give(p.Host, p.Item, m_payee.ToString(), "2147483647");
            Assert.That(m_ledger.Payments.Select(x => x.Amount), Is.EqualTo(new[] { int.MaxValue }));
            m_ledger.Payments.Clear();
            Give(p.Host, p.Item, m_payee.ToString(), "2147483647 + 1");   // wraps in LSL to int.MinValue: refused before the economy
            Assert.That(m_ledger.Payments, Is.Empty);
        }

        [TestCase("")]
        [TestCase("not a key")]
        [TestCase("00000000-0000-0000-0000-000000000000")]
        public void APayeeThatIsNoKeyOrIsTheNullKeyIsNeverAskedOfTheEconomy(string payee)
        {
            var p = Payer();
            Assert.That(Give(p.Host, p.Item, payee, "5"), Is.EqualTo(0));
            Transfer(p.Host, p.Item, payee, "5");
            Assert.That(m_ledger.Payments, Is.Empty);
        }

        // ---------------------------------------------------------------- 30 payments in 30 seconds for all of an owner's scripts in a region

        [Test]
        public void ThirtyPaymentsInThirtySecondsPassAndThe31stDoesNotAndSaysSoOnce()
        {
            var p = Payer();
            for (int n = 0; n < 30; n++)
                Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "1"), Is.EqualTo(1), "payment " + (n + 1));
            Say.Debug.Clear();

            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "1"), Is.EqualTo(0));
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "1"), Is.EqualTo(0));
            Assert.That(m_ledger.Payments, Has.Count.EqualTo(30), "no more than 30 reached the economy");
            Assert.That(Say.Debug, Has.Count.EqualTo(1), "one line, not one for every refused call");
        }

        [Test]
        public void ThePaymentsOfAllOfAnOwnersScriptsCountTogetherAndAnotherOwnerHasItsOwn()
        {
            var first = Payer();
            var second = Payer();
            UUID neighbour = UUID.Random();
            var other = Payer(objectOwner: neighbour);
            for (int n = 0; n < 15; n++) Give(first.Host, first.Item, m_payee.ToString(), "1");
            for (int n = 0; n < 15; n++) Give(second.Host, second.Item, m_payee.ToString(), "1");
            Assert.That(Give(first.Host, first.Item, m_payee.ToString(), "1"), Is.EqualTo(0), "the owner's 31st, from either script");
            Assert.That(Give(second.Host, second.Item, m_payee.ToString(), "1"), Is.EqualTo(0));
            Assert.That(Give(other.Host, other.Item, m_payee.ToString(), "1"), Is.EqualTo(1), "another owner's account is not limited by this one's");
        }

        [Test]
        public void TheWindowSlidesAndPaymentsWorkAgainOnceTheOldOnesAreThirtySecondsOld()
        {
            var p = Payer();
            for (int n = 0; n < 30; n++) Give(p.Host, p.Item, m_payee.ToString(), "1");
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "1"), Is.EqualTo(0));
            m_now += 29_999;
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "1"), Is.EqualTo(0), "29.999 s after the first: still inside the window");
            m_now += 2;
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "1"), Is.EqualTo(1), "past it");
        }

        [Test]
        public void ARefusedAttemptCountsAgainstTheLimitSoALoopCannotHammerTheEconomy()
        {
            // The review's probe: a script looping llGiveMoney with too little money (or a payee who does not exist) made an unlimited number of synchronous
            // calls into the economy. Every attempt that reaches the economy takes a turn, whatever the economy answers.
            m_ledger.FailWith = "LINDENDOLLAR_INSUFFICIENTFUNDS";
            var p = Payer();
            for (int n = 0; n < 100; n++)
                Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "5"), Is.EqualTo(0));
            Assert.That(m_ledger.Calls, Is.EqualTo(PaymentRateLimiter.MaxPayments), "the economy was asked 30 times, not 100");
            Assert.That(PaymentRateLimiter.TryAcquire(World.RegionInfo.RegionID, Owner), Is.False, "and the owner's turns are used up");
        }

        [Test]
        public void ATransferThatTheEconomyRefusesCountsToo()
        {
            m_ledger.FailWith = "INVALID_DESTINATION";
            var p = Payer();
            for (int n = 0; n < 100; n++)
                Transfer(p.Host, p.Item, m_payee.ToString(), "5");
            Assert.That(m_ledger.Calls, Is.EqualTo(PaymentRateLimiter.MaxPayments));
            Assert.That(LastTransactionResult().Data, Is.EqualTo("THROTTLED"));
        }

        [Test]
        public void AnAttemptThatNeverReachedTheEconomyCostsNoTurn()
        {
            var p = Payer();
            var noPermission = Payer(mask: 0);
            for (int n = 0; n < 200; n++)
            {
                Give(p.Host, p.Item, "not a key", "5");                                   // a bad payee
                Give(p.Host, p.Item, m_payee.ToString(), "-5");                           // a bad amount
                Give(noPermission.Host, noPermission.Item, m_payee.ToString(), "5");      // no permission
            }
            Assert.That(m_ledger.Calls, Is.EqualTo(0));
            for (int n = 0; n < 30; n++)
                Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "1"), Is.EqualTo(1), "the owner's thirty turns are all still there: payment " + (n + 1));
        }

        // ---------------------------------------------------------------- the owner changes after the grant

        [Test]
        public void WhenTheObjectChangesOwnerTheOldOwnersGrantPaysNothingFromTheNewOwnersAccount()
        {
            UUID newOwner = UUID.Random();
            var p = Payer();   // granted by Owner
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "1"), Is.EqualTo(1), "setup: it pays for its owner");
            m_ledger.Payments.Clear();

            p.Host.OwnerID = newOwner;   // the object is now someone else's, the script item and its grant are not changed
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "1"), Is.EqualTo(0));

            TaskInventoryItem item = p.Host.Inventory.GetInventoryItem(p.Item);
            item.OwnerID = newOwner;     // even with the item handed over too, the grant is still the old owner's
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "1"), Is.EqualTo(0));
            Transfer(p.Host, p.Item, m_payee.ToString(), "1");
            Assert.That(m_ledger.Payments, Is.Empty);
        }

        [Test]
        public void TheNextOwnerRulesTakeTheGrantAwayWhenAnObjectIsGivenOn()
        {
            var p = Payer();
            p.Host.Inventory.ApplyNextOwnerPermissions();
            TaskInventoryItem item = p.Host.Inventory.GetInventoryItem(p.Item);
            Assert.That(item.PermsMask, Is.EqualTo(0));
            Assert.That(item.PermsGranter, Is.EqualTo(UUID.Zero));
            Assert.That(Give(p.Host, p.Item, m_payee.ToString(), "1"), Is.EqualTo(0));
        }

        [Test]
        public void RezzingAnObjectWhoseGrantWasNotItsOwnersClearsIt()
        {
            var p = Payer(granter: UUID.Random());
            p.Host.Inventory.Rationalize(Owner);
            TaskInventoryItem item = p.Host.Inventory.GetInventoryItem(p.Item);
            Assert.That(item.PermsMask, Is.EqualTo(0));
        }

        [Test]
        public void TheLimiterKeepsNoMemoryForOwnersWhoStoppedPaying()
        {
            for (int n = 0; n < 2000; n++)
                PaymentRateLimiter.TryAcquire(World.RegionInfo.RegionID, UUID.Random());
            m_now += 31_000;
            PaymentRateLimiter.TryAcquire(World.RegionInfo.RegionID, UUID.Random());
            Assert.That(PaymentRateLimiter.TrackedOwners, Is.LessThanOrEqualTo(1), "an old owner's entry is dropped when it is used up");
        }
    }
}
