using System.Collections.Generic;
using System.Linq;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llDetectedDamage</c> and <c>llAdjustDamage</c> in the two damage events (handoff brief 123 item B6 stage 3, ADR scripting/0010 point 7). In <c>on_damage</c> they reach the region's open batch (a later script sees an
    /// earlier script's change); in <c>final_damage</c>, and in an event that was carried to another region with the script's state, they read the record the event holds and change nothing. Outside the two events the read answers
    /// an empty list, and the change shouts on the debug channel once.
    /// </summary>
    [TestFixture]
    public class LslDamageEventTests : LslGapFixture
    {
        /// <summary>The batch the test plays: events it reads, and the changes it was asked for.</summary>
        private sealed class FakeBatch : IDamageBatch
        {
            public readonly List<DamageDetail> Events = new List<DamageDetail>();
            public readonly List<(int Index, float Amount, UUID Task, string Script)> Changes = new List<(int, float, UUID, string)>();
            public bool Open = true;

            public int Count { get { return Events.Count; } }
            public bool IsOpen { get { return Open; } }
            public DamageDetail Read(int index) { return index >= 0 && index < Events.Count ? Events[index] : null; }

            public bool Adjust(int index, float newAmount, UUID task, string script)
            {
                Changes.Add((index, newAmount, task, script));
                if (!Open || index < 0 || index >= Events.Count || float.IsNaN(newAmount) || float.IsInfinity(newAmount))
                    return false;
                Events[index].Amount = newAmount;
                return true;
            }
        }

        private static FakeBatch Batch(params (float Amount, int Type, float Original)[] events)
        {
            FakeBatch batch = new FakeBatch();
            foreach ((float amount, int type, float original) in events)
                batch.Events.Add(new DamageDetail { Amount = amount, DamageType = type, Original = original });
            return batch;
        }

        private static PostedEvent OnDamage(FakeBatch batch)
        {
            return new PostedEvent
            {
                EventType = SupportedEventList.Events.ON_DAMAGE, Args = new object[] { batch.Count }, Context = batch,
                DetectVars = batch.Events.Select(e => new DetectVariables { DamageAmount = e.Amount, DamageType = e.DamageType, DamageOriginal = e.Original }).ToArray(),
            };
        }

        private static PostedEvent FinalDamage(params (float Amount, int Type, float Original)[] events)
        {
            return new PostedEvent
            {
                EventType = SupportedEventList.Events.FINAL_DAMAGE, Args = new object[] { events.Length },
                DetectVars = events.Select(e => new DetectVariables { DamageAmount = e.Amount, DamageType = e.Type, DamageOriginal = e.Original }).ToArray(),
            };
        }

        private string Csv(PostedEvent evt, string handler)
        {
            string source = "string r; default { " + handler + " }";
            return (string)RunEvent(Host(), source, evt).ScriptState.Globals[0];
        }

        // ---- llDetectedDamage

        [Test]
        public void InOnDamageItAnswersTheAmountTheTypeAndTheOriginalAmountOfTheEvent()
        {
            FakeBatch batch = Batch((25f, 5, 50f), (7f, 9, 7f));

            Assert.That(Csv(OnDamage(batch), "on_damage(integer n) { r = llList2CSV(llDetectedDamage(0)) + \"|\" + llList2CSV(llDetectedDamage(1)); }"), Is.EqualTo("25, 5, 50|7, 9, 7"));
        }

        [Test]
        public void InOnDamageItReadsTheBatchLiveSoAnEarlierScriptsChangeIsSeen()
        {
            FakeBatch batch = Batch((40f, 0, 40f));
            PostedEvent evt = OnDamage(batch);
            batch.Events[0].Amount = 12f;   // another script's llAdjustDamage, after the event was posted

            Assert.That(Csv(evt, "on_damage(integer n) { r = llList2CSV(llDetectedDamage(0)); }"), Is.EqualTo("12, 0, 40"));
        }

        [Test]
        public void InFinalDamageItAnswersTheFinalAmountTheTypeAndTheOriginalAmount()
        {
            Assert.That(Csv(FinalDamage((15f, 5, 40f)), "final_damage(integer n) { r = llList2CSV(llDetectedDamage(0)); }"), Is.EqualTo("15, 5, 40"));
        }

        [Test]
        public void ANegativeAmountIsAHealAndTheImpactTypeIsMinusOne()
        {
            Assert.That(Csv(FinalDamage((-30f, -1, -30f)), "final_damage(integer n) { r = llList2CSV(llDetectedDamage(0)); }"), Is.EqualTo("-30, -1, -30"));
        }

        [Test]
        public void ANumberOutsideTheEventAnswersAnEmptyList()
        {
            FakeBatch batch = Batch((25f, 5, 50f));

            Assert.That(Csv(OnDamage(batch), "on_damage(integer n) { r = \"[\" + llList2CSV(llDetectedDamage(1)) + \"][\" + llList2CSV(llDetectedDamage(-1)) + \"]\"; }"), Is.EqualTo("[][]"));
        }

        [Test]
        public void OutsideTheTwoEventsItAnswersAnEmptyList()
        {
            Assert.That((string)Run(Host(), "string r; default { state_entry() { r = \"[\" + llList2CSV(llDetectedDamage(0)) + \"]\"; } }").ScriptState.Globals[0], Is.EqualTo("[]"), "in state_entry");

            PostedEvent touch = new PostedEvent
            {
                EventType = SupportedEventList.Events.TOUCH_START, Args = new object[] { 1 },
                DetectVars = new[] { new DetectVariables { DamageAmount = 9f, DamageType = 3, DamageOriginal = 9f } },   // a record that happens to hold damage numbers is no damage event
            };
            Assert.That(Csv(touch, "touch_start(integer n) { r = \"[\" + llList2CSV(llDetectedDamage(0)) + \"]\"; }"), Is.EqualTo("[]"), "in touch_start");
        }

        [Test]
        public void AnEventCarriedToAnotherRegionAnswersFromItsSavedRecord()
        {
            PostedEvent carried = OnDamage(Batch((25f, 5, 50f)));
            carried.Context = null;   // the batch belongs to the region that opened it: a saved state has none

            Assert.That(Csv(carried, "on_damage(integer n) { r = llList2CSV(llDetectedDamage(0)); }"), Is.EqualTo("25, 5, 50"));
        }

        // ---- llAdjustDamage

        [Test]
        public void InOnDamageItChangesTheEventOfTheBatchAndTellsItWhoDidIt()
        {
            FakeBatch batch = Batch((40f, 0, 40f));
            SceneObjectPart host = Host();

            Interpreter run = RunEvent(host, "string r; default { on_damage(integer n) { llAdjustDamage(0, 20.0); r = llList2CSV(llDetectedDamage(0)); } }", OnDamage(batch));

            Assert.That(batch.Changes, Has.Count.EqualTo(1));
            Assert.That(batch.Changes[0].Index, Is.EqualTo(0));
            Assert.That(batch.Changes[0].Amount, Is.EqualTo(20f));
            Assert.That(batch.Changes[0].Task, Is.EqualTo(host.UUID), "the prim the script is in: task_id of the combat log");
            Assert.That(batch.Changes[0].Script, Is.Not.Null, "and the script's name");
            Assert.That((string)run.ScriptState.Globals[0], Is.EqualTo("20, 0, 40"), "the script sees its own change at once");
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void ANegativeIndexAnIndexOutOfRangeAndANumberThatIsNotANumberChangeNothingAndSayNothing()
        {
            FakeBatch batch = Batch((40f, 0, 40f));

            RunEvent(Host(), "default { on_damage(integer n) { llAdjustDamage(-1, 1.0); llAdjustDamage(1, 1.0); llAdjustDamage(0, (float)\"nan\"); llAdjustDamage(0, 1.0 / 0.0); } }", OnDamage(batch));

            Assert.That(batch.Events[0].Amount, Is.EqualTo(40f));
            Assert.That(Say.Debug, Is.Empty, "silently, as the wiki says of an index out of range");
        }

        [Test]
        public void OutsideOnDamageItShoutsOnTheDebugChannelOnceAndChangesNothing()
        {
            Run(Host(), "default { state_entry() { llAdjustDamage(0, 5.0); } }");

            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("llAdjustDamage"));
        }

        [Test]
        public void InFinalDamageItShoutsOnceAndTheFinalAmountStands()
        {
            PostedEvent evt = FinalDamage((15f, 5, 40f));

            string r = Csv(evt, "final_damage(integer n) { llAdjustDamage(0, 99.0); r = llList2CSV(llDetectedDamage(0)); }");

            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(r, Is.EqualTo("15, 5, 40"));
        }

        [Test]
        public void InAnEventThatWasCarriedToAnotherRegionItDoesNothingAndShoutsNothing()
        {
            PostedEvent carried = OnDamage(Batch((25f, 5, 50f)));
            carried.Context = null;

            string r = Csv(carried, "on_damage(integer n) { llAdjustDamage(0, 1.0); r = llList2CSV(llDetectedDamage(0)); }");

            Assert.That(r, Is.EqualTo("25, 5, 50"), "the batch is another region's: the record stands");
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void AHandlerThatCameAfterTheSettleChangesNothing()
        {
            FakeBatch batch = Batch((40f, 0, 40f));
            batch.Open = false;   // the quarter second passed

            RunEvent(Host(), "default { on_damage(integer n) { llAdjustDamage(0, 1.0); } }", OnDamage(batch));

            Assert.That(batch.Events[0].Amount, Is.EqualTo(40f));
        }

        // ---- the names

        [Test]
        public void TheFunctionsAndTheEventsCompileWithTheirSignatures()
        {
            Assert.That(Compiles("default { on_damage(integer n) { list l = llDetectedDamage(n - 1); llAdjustDamage(0, 1.5); } final_damage(integer n) { list l = llDetectedDamage(0); } }"), Is.True);
            Assert.That(Compiles("default { on_damage(integer n) { integer i = llAdjustDamage(0, 1.5); } }"), Is.False, "llAdjustDamage returns nothing");
            Assert.That(Compiles("default { state_entry() { llDamage(llGetOwner(), 5.0, DAMAGE_TYPE_FIRE); float h = llGetHealth(llGetOwner()); } }"), Is.True);
        }
    }
}
