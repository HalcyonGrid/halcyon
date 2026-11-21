using System.Linq;
using Halcyon.Region.CoreModules.World.LightShare;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The flood rules of <c>llSetEnvironment</c> (docs/environment.md "llSetEnvironment"): a throttle for each script and for the whole region (the wiki's <c>ENV_THROTTLE</c>), and the gate that tells
    /// the agents of a script's changes once an interval however many there were. Both take their clock as a parameter, so none of these tests waits.
    /// </summary>
    [TestFixture]
    public class ScriptEnvironmentLimitsTests
    {
        private long m_now;
        private readonly UUID m_scriptA = UUID.Random();
        private readonly UUID m_scriptB = UUID.Random();

        [SetUp]
        public void SetUp()
        {
            m_now = 1_000_000;
        }

        private long Now() { return m_now; }

        // ---- the throttle

        [Test]
        public void AScriptMayMakeABurstOfCallsAndThenIsRefused()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 5, scriptPerSecond: 1, regionBurst: 1000, regionPerSecond: 1000);

            int allowed = Enumerable.Range(0, 100).Count(_ => throttle.TryAcquire(m_scriptA));

            Assert.That(allowed, Is.EqualTo(5), "the burst, and nothing more while no time passes");
        }

        [Test]
        public void ACallIsAllowedAgainAsTimePassesAtTheRefillRate()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 2, scriptPerSecond: 2, regionBurst: 1000, regionPerSecond: 1000);
            Assert.That(throttle.TryAcquire(m_scriptA) && throttle.TryAcquire(m_scriptA), Is.True);
            Assert.That(throttle.TryAcquire(m_scriptA), Is.False);

            m_now += 499;
            Assert.That(throttle.TryAcquire(m_scriptA), Is.False, "a half second is a token at two a second, less 1 ms");
            m_now += 1;
            Assert.That(throttle.TryAcquire(m_scriptA), Is.True);
            Assert.That(throttle.TryAcquire(m_scriptA), Is.False);
        }

        [Test]
        public void TheBucketNeverHoldsMoreThanTheBurstHoweverLongAScriptWaits()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 3, scriptPerSecond: 1, regionBurst: 1000, regionPerSecond: 1000);

            m_now += 10_000_000;

            Assert.That(Enumerable.Range(0, 50).Count(_ => throttle.TryAcquire(m_scriptA)), Is.EqualTo(3));
        }

        [Test]
        public void EachScriptHasItsOwnBucket()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 2, scriptPerSecond: 1, regionBurst: 1000, regionPerSecond: 1000);
            throttle.TryAcquire(m_scriptA);
            throttle.TryAcquire(m_scriptA);
            Assert.That(throttle.TryAcquire(m_scriptA), Is.False);

            Assert.That(throttle.TryAcquire(m_scriptB), Is.True, "a busy script costs another none of its calls");
        }

        [Test]
        public void TheRegionHasABucketThatManyScriptsShare()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 100, scriptPerSecond: 100, regionBurst: 10, regionPerSecond: 1);

            int allowed = Enumerable.Range(0, 200).Count(_ => throttle.TryAcquire(UUID.Random()));

            Assert.That(allowed, Is.EqualTo(10), "two hundred scripts, one call each: the region's burst");
        }

        [Test]
        public void ARefusalByTheRegionTakesNothingFromTheScriptsOwnBucket()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 3, scriptPerSecond: 1, regionBurst: 1, regionPerSecond: 1);
            Assert.That(throttle.TryAcquire(m_scriptB), Is.True);
            Assert.That(throttle.TryAcquire(m_scriptA), Is.False, "refused by the region");

            m_now += 1000;

            Assert.That(throttle.TryAcquire(m_scriptA), Is.True);
            m_now += 1000;
            Assert.That(throttle.TryAcquire(m_scriptA), Is.True);
        }

        [Test]
        public void AClockThatGoesBackwardsGivesNoExtraCalls()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 2, scriptPerSecond: 1, regionBurst: 1000, regionPerSecond: 1000);
            throttle.TryAcquire(m_scriptA);
            throttle.TryAcquire(m_scriptA);

            m_now -= 100_000;

            Assert.That(throttle.TryAcquire(m_scriptA), Is.False);
        }

        [Test]
        public void ThrottlingAThousandScriptsDoesNotKeepThemAllInMemoryForever()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 2, scriptPerSecond: 1, regionBurst: 100000, regionPerSecond: 100000);
            for (int i = 0; i < 5000; i++)
                throttle.TryAcquire(UUID.Random());

            m_now += 60_000;
            throttle.TryAcquire(UUID.Random());

            Assert.That(throttle.TrackedScripts, Is.LessThan(100), "the buckets of scripts that are full again are forgotten");
        }

        // ---- the broadcast gate

        [Test]
        public void TheFirstChangeAfterAQuietSpellIsToldAtOnce()
        {
            EnvironmentBroadcastGate gate = new EnvironmentBroadcastGate(Now, 1000);
            gate.Mark(UUID.Zero);

            Assert.That(gate.TakeDue(), Is.EqualTo(new[] { UUID.Zero }));
            Assert.That(gate.TakeDue(), Is.Empty, "and only once");
        }

        [Test]
        public void ThousandsOfChangesInAnIntervalAreOneTellingAtTheEndOfIt()
        {
            EnvironmentBroadcastGate gate = new EnvironmentBroadcastGate(Now, 1000);
            gate.Mark(UUID.Zero);
            gate.TakeDue();

            for (int i = 0; i < 5000; i++)
            {
                gate.Mark(UUID.Zero);
                m_now += 0;
                Assert.That(gate.TakeDue(), Is.Empty, "still inside the interval");
            }
            m_now += 999;
            Assert.That(gate.TakeDue(), Is.Empty);
            m_now += 1;
            Assert.That(gate.TakeDue(), Is.EqualTo(new[] { UUID.Zero }), "one telling carries all of them");
            Assert.That(gate.TakeDue(), Is.Empty);
        }

        [Test]
        public void NothingChangedMeansNothingIsDueHoweverLongItIs()
        {
            EnvironmentBroadcastGate gate = new EnvironmentBroadcastGate(Now, 1000);

            m_now += 1_000_000;

            Assert.That(gate.TakeDue(), Is.Empty);
        }

        [Test]
        public void EachScopeHasItsOwnInterval()
        {
            UUID parcel = UUID.Random();
            EnvironmentBroadcastGate gate = new EnvironmentBroadcastGate(Now, 1000);
            gate.Mark(UUID.Zero);
            gate.TakeDue();

            gate.Mark(parcel);
            gate.Mark(UUID.Zero);

            Assert.That(gate.TakeDue(), Is.EqualTo(new[] { parcel }), "the region waits for its interval, the parcel does not wait for the region's");
        }

        [Test]
        public void AGateThatHasSeenManyParcelsForgetsTheOnesThatAreQuiet()
        {
            EnvironmentBroadcastGate gate = new EnvironmentBroadcastGate(Now, 1000);
            for (int i = 0; i < 3000; i++)
                gate.Mark(UUID.Random());
            gate.TakeDue();

            m_now += 10 * 60_000;
            gate.Mark(UUID.Zero);
            gate.TakeDue();

            Assert.That(gate.TrackedScopes, Is.LessThan(10));
        }
    }
}
