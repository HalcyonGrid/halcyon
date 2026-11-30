using System;
using System.Linq;
using Halcyon.Phlox.Types;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llMinEventDelay</c> (handoff brief 105 batch S1-11, SECURITY): a floor on how often a script's events are handled. It used to shout "not implemented". The function bounds what a script may ask
    /// (a hostile or careless value cannot be NaN, negative or for ever), and <see cref="EventDelayGate"/> is the floor itself: an event that arrives sooner than the delay after the last one handled is
    /// dropped (the wiki's "lost transferred info"), except the three lifecycle events a script cannot do without. The delay only ever removes work, so no value can starve a region or another script.
    /// </summary>
    [TestFixture]
    public class LslMinEventDelayTests : LslGapFixture
    {
        // ---------------------------------------------------------------- the function

        [Test]
        public void TheFunctionHandsTheEngineTheDelayAndShoutsNothing()
        {
            LSLSystemAPI api = ApiFor(Host());
            api.llMinEventDelay(0.5f);
            Assert.That(Engine.MinEventDelays, Has.Count.EqualTo(1));
            Assert.That(Engine.MinEventDelays[0].Delay, Is.EqualTo(0.5).Within(1e-6));
            Assert.That(Say.Debug, Is.Empty);
        }

        [TestCase(float.NaN, 0.0)]
        [TestCase(-1f, 0.0)]
        [TestCase(float.NegativeInfinity, 0.0)]
        [TestCase(0f, 0.0)]
        [TestCase(float.PositiveInfinity, MinEventDelay.MaxSeconds)]
        [TestCase(1e30f, MinEventDelay.MaxSeconds)]
        [TestCase(61f, MinEventDelay.MaxSeconds)]
        [TestCase(60f, 60.0)]
        [TestCase(0.001f, 0.001)]
        public void AnyValueIsHeldToZeroAndTheMaximum(float asked, double given)
        {
            ApiFor(Host()).llMinEventDelay(asked);
            Assert.That(Engine.MinEventDelays.Single().Delay, Is.EqualTo(given).Within(1e-6));
        }

        [Test]
        public void ItCompilesAsAFloatTakingProcedureAndRunsFromAScript()
        {
            Assert.That(Compiles("default { state_entry() { llMinEventDelay(0.25); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { integer i = llMinEventDelay(0.25); } }"), Is.False, "it returns nothing");
            Run(Host(), "default { state_entry() { llMinEventDelay(0.25); } }");
            Assert.That(Engine.MinEventDelays.Single().Delay, Is.EqualTo(0.25).Within(1e-6));
            Assert.That(Say.Debug, Is.Empty);
        }

        // ---------------------------------------------------------------- the floor

        private long m_now;
        private EventDelayGate NewGate()
        {
            m_now = 5_000;
            return new EventDelayGate(() => m_now);
        }

        [Test]
        public void WithNoDelayEveryEventIsHandled()
        {
            EventDelayGate gate = NewGate();
            UUID script = UUID.Random();
            for (int n = 0; n < 100; n++)
                Assert.That(gate.Admit(script, SupportedEventList.Events.TOUCH_START), Is.True);
            Assert.That(gate.Count, Is.EqualTo(0), "a script with no delay costs the gate nothing");
        }

        [Test]
        public void AnEventSoonerThanTheDelayAfterTheLastHandledOneIsDropped()
        {
            EventDelayGate gate = NewGate();
            UUID script = UUID.Random();
            gate.Set(script, 1.0);

            Assert.That(gate.Admit(script, SupportedEventList.Events.TOUCH_START), Is.True, "the first");
            m_now += 500;
            Assert.That(gate.Admit(script, SupportedEventList.Events.TOUCH_START), Is.False, "half a second later");
            m_now += 499;
            Assert.That(gate.Admit(script, SupportedEventList.Events.TIMER), Is.False, "999 ms after the first, whatever the event");
            m_now += 1;
            Assert.That(gate.Admit(script, SupportedEventList.Events.TOUCH_START), Is.True, "a full second after the first");
            m_now += 10;
            Assert.That(gate.Admit(script, SupportedEventList.Events.TOUCH_START), Is.False, "the delay runs from the last one handled, not from the last one dropped");
        }

        [Test]
        public void ADroppedFloodDoesNotMoveTheWindow()
        {
            EventDelayGate gate = NewGate();
            UUID script = UUID.Random();
            gate.Set(script, 1.0);
            gate.Admit(script, SupportedEventList.Events.TOUCH_START);
            int handled = 0;
            for (int n = 0; n < 10_000; n++)
            {
                m_now += 1;   // an event every millisecond for ten seconds
                if (gate.Admit(script, SupportedEventList.Events.TOUCH_START))
                    handled++;
            }
            Assert.That(handled, Is.InRange(9, 10), "about one a second, however many arrive");
        }

        [TestCase(SupportedEventList.Events.STATE_ENTRY)]
        [TestCase(SupportedEventList.Events.STATE_EXIT)]
        [TestCase(SupportedEventList.Events.ON_REZ)]
        public void TheLifecycleEventsAreNeverDroppedAndDoNotStartTheDelay(SupportedEventList.Events lifecycle)
        {
            EventDelayGate gate = NewGate();
            UUID script = UUID.Random();
            gate.Set(script, 60.0);
            Assert.That(gate.Admit(script, SupportedEventList.Events.TOUCH_START), Is.True);
            Assert.That(gate.Admit(script, lifecycle), Is.True, "a script that sets a long delay can still enter and leave a state");
            Assert.That(gate.Admit(script, lifecycle), Is.True);
            Assert.That(gate.Admit(script, SupportedEventList.Events.TOUCH_START), Is.False, "and the delay still runs from the touch");
        }

        [Test]
        public void ZeroEndsTheDelayAndForgetsTheScript()
        {
            EventDelayGate gate = NewGate();
            UUID script = UUID.Random();
            gate.Set(script, 10.0);
            Assert.That(gate.Count, Is.EqualTo(1));
            gate.Admit(script, SupportedEventList.Events.TOUCH_START);
            gate.Set(script, 0.0);
            Assert.That(gate.Admit(script, SupportedEventList.Events.TOUCH_START), Is.True);
            Assert.That(gate.Count, Is.EqualTo(0));
        }

        [Test]
        public void AScriptThatIsRemovedLeavesNothingBehind()
        {
            EventDelayGate gate = NewGate();
            UUID[] scripts = Enumerable.Range(0, 500).Select(_ => UUID.Random()).ToArray();
            foreach (UUID s in scripts) gate.Set(s, 1.0);
            Assert.That(gate.Count, Is.EqualTo(500));
            foreach (UUID s in scripts) gate.Remove(s);
            Assert.That(gate.Count, Is.EqualTo(0));
            gate.Remove(UUID.Random());   // an unknown script is not an error
        }

        [Test]
        public void TheDelaysOfDifferentScriptsAreSeparate()
        {
            EventDelayGate gate = NewGate();
            UUID a = UUID.Random(), b = UUID.Random();
            gate.Set(a, 5.0);
            gate.Admit(a, SupportedEventList.Events.TOUCH_START);
            Assert.That(gate.Admit(a, SupportedEventList.Events.TOUCH_START), Is.False);
            Assert.That(gate.Admit(b, SupportedEventList.Events.TOUCH_START), Is.True, "a script that asked for nothing is untouched by another's delay");
        }

        [Test]
        public void AClockThatGoesBackwardsHandlesTheEventAndStartsAgain()
        {
            EventDelayGate gate = NewGate();
            UUID script = UUID.Random();
            gate.Set(script, 1.0);
            gate.Admit(script, SupportedEventList.Events.TOUCH_START);
            m_now -= 100_000;   // a tick counter that wrapped, or a clock stepped back
            Assert.That(gate.Admit(script, SupportedEventList.Events.TOUCH_START), Is.True, "never a long silence because of a clock");
            m_now += 10;
            Assert.That(gate.Admit(script, SupportedEventList.Events.TOUCH_START), Is.False);
        }

        [Test]
        public void ANaNOrNegativeOrHugeDelayGivenStraightToTheGateIsHeldToo()
        {
            EventDelayGate gate = NewGate();
            UUID script = UUID.Random();
            gate.Set(script, double.NaN);
            Assert.That(gate.Admit(script, SupportedEventList.Events.TOUCH_START), Is.True);
            Assert.That(gate.Admit(script, SupportedEventList.Events.TOUCH_START), Is.True, "NaN is no delay");
            gate.Set(script, double.PositiveInfinity);
            gate.Admit(script, SupportedEventList.Events.TOUCH_START);
            m_now += (long)(MinEventDelay.MaxSeconds * 1000) + 1;
            Assert.That(gate.Admit(script, SupportedEventList.Events.TOUCH_START), Is.True, "an endless delay is the maximum");
        }
    }
}
