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
        private readonly UUID m_owner = UUID.Random();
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

            int allowed = Enumerable.Range(0, 100).Count(_ => throttle.TryAcquire(m_owner, m_scriptA));

            Assert.That(allowed, Is.EqualTo(5), "the burst, and nothing more while no time passes");
        }

        [Test]
        public void ACallIsAllowedAgainAsTimePassesAtTheRefillRate()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 2, scriptPerSecond: 2, regionBurst: 1000, regionPerSecond: 1000);
            Assert.That(throttle.TryAcquire(m_owner, m_scriptA) && throttle.TryAcquire(m_owner, m_scriptA), Is.True);
            Assert.That(throttle.TryAcquire(m_owner, m_scriptA), Is.False);

            m_now += 499;
            Assert.That(throttle.TryAcquire(m_owner, m_scriptA), Is.False, "a half second is a token at two a second, less 1 ms");
            m_now += 1;
            Assert.That(throttle.TryAcquire(m_owner, m_scriptA), Is.True);
            Assert.That(throttle.TryAcquire(m_owner, m_scriptA), Is.False);
        }

        [Test]
        public void TheBucketNeverHoldsMoreThanTheBurstHoweverLongAScriptWaits()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 3, scriptPerSecond: 1, regionBurst: 1000, regionPerSecond: 1000);

            m_now += 10_000_000;

            Assert.That(Enumerable.Range(0, 50).Count(_ => throttle.TryAcquire(m_owner, m_scriptA)), Is.EqualTo(3));
        }

        [Test]
        public void EachScriptHasItsOwnBucket()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 2, scriptPerSecond: 1, regionBurst: 1000, regionPerSecond: 1000);
            throttle.TryAcquire(m_owner, m_scriptA);
            throttle.TryAcquire(m_owner, m_scriptA);
            Assert.That(throttle.TryAcquire(m_owner, m_scriptA), Is.False);

            Assert.That(throttle.TryAcquire(m_owner, m_scriptB), Is.True, "a busy script costs another none of its calls");
        }

        [Test]
        public void TheRegionHasABucketThatManyScriptsShare()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 100, scriptPerSecond: 100, regionBurst: 10, regionPerSecond: 1);

            int allowed = Enumerable.Range(0, 200).Count(_ => throttle.TryAcquire(UUID.Random(), UUID.Random()));

            Assert.That(allowed, Is.EqualTo(10), "two hundred scripts, one call each: the region's burst");
        }

        [Test]
        public void ARefusalByTheRegionTakesNothingFromTheScriptsOwnBucket()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 3, scriptPerSecond: 1, regionBurst: 1, regionPerSecond: 1);
            Assert.That(throttle.TryAcquire(m_owner, m_scriptB), Is.True);
            Assert.That(throttle.TryAcquire(m_owner, m_scriptA), Is.False, "refused by the region");

            m_now += 1000;

            Assert.That(throttle.TryAcquire(m_owner, m_scriptA), Is.True);
            m_now += 1000;
            Assert.That(throttle.TryAcquire(m_owner, m_scriptA), Is.True);
        }

        [Test]
        public void AnOwnerHasABucketThatAllItsScriptsShare()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 100, scriptPerSecond: 100, regionBurst: 1000, regionPerSecond: 1000);

            int allowed = Enumerable.Range(0, 200).Count(_ => throttle.TryAcquire(m_owner, UUID.Random()));

            Assert.That(allowed, Is.EqualTo(20), "two hundred scripts of one owner, a fresh item id each: the owner's burst of 20");
            m_now += 1000;
            Assert.That(Enumerable.Range(0, 200).Count(_ => throttle.TryAcquire(m_owner, UUID.Random())), Is.EqualTo(4), "and four a second after");
        }

        [Test]
        public void ARefusalByTheOwnerTakesNothingFromTheRegionsBucket()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 100, scriptPerSecond: 100, regionBurst: 30, regionPerSecond: 0, ownerBurst: 20, ownerPerSecond: 0);
            Assert.That(Enumerable.Range(0, 100).Count(_ => throttle.TryAcquire(m_owner, UUID.Random())), Is.EqualTo(20));

            Assert.That(Enumerable.Range(0, 100).Count(_ => throttle.TryAcquire(UUID.Random(), UUID.Random())), Is.EqualTo(10),
                "the 80 refused calls of the first owner took nothing: 30 less the 20 it was given is what is left");
        }

        [Test]
        public void ARefusalByTheScriptOrTheRegionTakesNothingFromTheOwnersBucket()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 1, scriptPerSecond: 0, regionBurst: 2, regionPerSecond: 0, ownerBurst: 3, ownerPerSecond: 0);
            Assert.That(throttle.TryAcquire(m_owner, m_scriptA), Is.True);
            Assert.That(throttle.TryAcquire(m_owner, m_scriptA), Is.False, "refused by the script");
            Assert.That(throttle.TryAcquire(UUID.Random(), UUID.Random()), Is.True, "the region's second call");
            Assert.That(throttle.TryAcquire(m_owner, m_scriptB), Is.False, "refused by the region");

            ScriptEnvironmentThrottle other = new ScriptEnvironmentThrottle(Now, scriptBurst: 1, scriptPerSecond: 0, regionBurst: 100, regionPerSecond: 0, ownerBurst: 3, ownerPerSecond: 0);
            other.TryAcquire(m_owner, m_scriptA);
            other.TryAcquire(m_owner, m_scriptA);
            other.TryAcquire(m_owner, m_scriptA);
            Assert.That(other.TryAcquire(m_owner, m_scriptB), Is.True, "two refusals by the script left the owner a second call of its three");
            Assert.That(other.TryAcquire(m_owner, UUID.Random()), Is.True, "and a third");
            Assert.That(other.TryAcquire(m_owner, UUID.Random()), Is.False, "then it is the owner's bucket");
        }

        [Test]
        public void ThrottlingAThousandOwnersDoesNotKeepThemAllInMemoryForever()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 2, scriptPerSecond: 1, regionBurst: 100000, regionPerSecond: 100000, ownerBurst: 2, ownerPerSecond: 1);
            for (int i = 0; i < 5000; i++)
                throttle.TryAcquire(UUID.Random(), UUID.Random());

            m_now += 60_000;
            throttle.TryAcquire(UUID.Random(), UUID.Random());

            Assert.That(throttle.TrackedOwners, Is.LessThan(100), "the buckets of owners that are full again are forgotten");
        }

        [Test]
        public void AClockThatGoesBackwardsGivesNoExtraCalls()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 2, scriptPerSecond: 1, regionBurst: 1000, regionPerSecond: 1000);
            throttle.TryAcquire(m_owner, m_scriptA);
            throttle.TryAcquire(m_owner, m_scriptA);

            m_now -= 100_000;

            Assert.That(throttle.TryAcquire(m_owner, m_scriptA), Is.False);
        }

        [Test]
        public void ThrottlingAThousandScriptsDoesNotKeepThemAllInMemoryForever()
        {
            ScriptEnvironmentThrottle throttle = new ScriptEnvironmentThrottle(Now, scriptBurst: 2, scriptPerSecond: 1, regionBurst: 100000, regionPerSecond: 100000);
            for (int i = 0; i < 5000; i++)
                throttle.TryAcquire(UUID.Random(), UUID.Random());

            m_now += 60_000;
            throttle.TryAcquire(UUID.Random(), UUID.Random());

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
        public void WithNothingPendingTakeDueAnswersTheSameEmptyListAndTakesNoLock()
        {
            EnvironmentBroadcastGate gate = new EnvironmentBroadcastGate(Now, 1000);

            Assert.That(gate.TakeDue(), Is.SameAs(gate.TakeDue()), "no list is made for a frame with nothing to tell");

            // A frame with nothing pending must not wait for the lock that Mark takes: hold it from here and call from another thread.
            object gateLock = typeof(EnvironmentBroadcastGate).GetField("m_lock", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(gate);
            lock (gateLock)
            {
                System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<UUID>> frame = System.Threading.Tasks.Task.Run(() => gate.TakeDue());
                Assert.That(frame.Wait(2000), Is.True, "TakeDue waited for the lock although nothing was pending");
                Assert.That(frame.Result, Is.Empty);
            }
        }

        [Test]
        public void AChangeMarkedAfterAnEmptyFrameIsStillTold()
        {
            EnvironmentBroadcastGate gate = new EnvironmentBroadcastGate(Now, 1000);
            Assert.That(gate.TakeDue(), Is.Empty);

            gate.Mark(UUID.Zero);

            Assert.That(gate.TakeDue(), Is.EqualTo(new[] { UUID.Zero }));
            Assert.That(gate.TakeDue(), Is.Empty);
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
