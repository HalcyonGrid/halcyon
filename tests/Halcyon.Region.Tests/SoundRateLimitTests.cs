using System.Diagnostics;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules.World.Sound;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The sound throttle of an object (security review of the link sound batch, handoff brief 105): the token bucket on its own with a clock the test moves, and an object's sound methods
    /// against a region with an avatar present.
    /// </summary>
    [TestFixture]
    public class SoundRateLimitTests
    {
        private static readonly long Second = Stopwatch.Frequency;

        // ---- the bucket

        [Test]
        public void ABurstOfTwentyTwoIsAllowedAndTheNextIsDropped()
        {
            SoundRateLimit limit = new SoundRateLimit();
            long now = 1000;

            for (int i = 0; i < 22; i++)
                Assert.That(limit.TryAcquire(now), Is.EqualTo(SoundRateVerdict.Allowed), "sound " + i);

            Assert.That(limit.TryAcquire(now), Is.Not.EqualTo(SoundRateVerdict.Allowed));
        }

        [Test]
        public void TheSustainedRateIsTwentyTwoASecond()
        {
            SoundRateLimit limit = new SoundRateLimit();
            long now = 0;
            int allowed = 0;

            // ten seconds of 1000 attempts a second
            for (int step = 0; step < 10_000; step++)
            {
                now = step * (Second / 1000);
                if (limit.TryAcquire(now) == SoundRateVerdict.Allowed)
                    allowed++;
            }

            Assert.That(allowed, Is.InRange(22 + 10 * 22 - 2, 22 + 10 * 22 + 2), "the burst and ten seconds at 22 a second");
        }

        [Test]
        public void ABurstIsRestoredAfterASecondOfQuiet()
        {
            SoundRateLimit limit = new SoundRateLimit();
            while (limit.TryAcquire(0) == SoundRateVerdict.Allowed) { }

            int allowed = 0;
            for (int i = 0; i < 100; i++)
                if (limit.TryAcquire(Second) == SoundRateVerdict.Allowed)
                    allowed++;

            Assert.That(allowed, Is.EqualTo(22));
        }

        [Test]
        public void AFewSoundsASecondAreNeverDropped()
        {
            SoundRateLimit limit = new SoundRateLimit();

            for (int i = 0; i < 600; i++)   // ten minutes of five a second
                Assert.That(limit.TryAcquire(i * (Second / 5)), Is.EqualTo(SoundRateVerdict.Allowed));
        }

        [Test]
        public void ASpellIsReportedOnceAndAnotherBeginsWhenTheObjectHasBeenQuiet()
        {
            SoundRateLimit limit = new SoundRateLimit();
            long now = 0;
            int reported = 0;

            for (int i = 0; i < 5000; i++)
            {
                now += Second / 5000;
                if (limit.TryAcquire(now) == SoundRateVerdict.DroppedFirstOfSpell)
                    reported++;
            }
            Assert.That(reported, Is.EqualTo(1), "one flood is one spell");

            now += 3 * Second;   // quiet long enough to fill again
            Assert.That(limit.TryAcquire(now), Is.EqualTo(SoundRateVerdict.Allowed));
            for (int i = 0; i < 5000; i++)
            {
                now += Second / 5000;
                if (limit.TryAcquire(now) == SoundRateVerdict.DroppedFirstOfSpell)
                    reported++;
            }
            Assert.That(reported, Is.EqualTo(2), "the next flood is the next spell");
        }

        [Test]
        public void AClockThatGoesBackAddsNothingAndBreaksNothing()
        {
            SoundRateLimit limit = new SoundRateLimit();
            long now = 10 * Second;
            while (limit.TryAcquire(now) == SoundRateVerdict.Allowed) { }

            Assert.That(limit.TryAcquire(now - 5 * Second), Is.Not.EqualTo(SoundRateVerdict.Allowed));
            Assert.That(limit.TryAcquire(now + Second), Is.EqualTo(SoundRateVerdict.Allowed), "and time going forward from where it was still refills");
        }

        [Test]
        public void ManyThreadsTogetherStillGetNoMoreThanTheBudget()
        {
            SoundRateLimit limit = new SoundRateLimit();
            int allowed = 0;

            System.Threading.Tasks.Parallel.For(0, 8, _ =>
            {
                for (int i = 0; i < 10_000; i++)
                    if (limit.TryAcquire(0) == SoundRateVerdict.Allowed)
                        System.Threading.Interlocked.Increment(ref allowed);
            });

            Assert.That(allowed, Is.EqualTo(22));
        }

        // ---- an object's sound methods

        private Scene scene;
        private int nextLocalId = 95000;

        [SetUp]
        public void SetUp()
        {
            scene = SceneHelper.CreateFullScene(19159, 1000, 1000);
            new SoundModule().Initialize(scene, new ConfigSource());
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(scene);
        }

        private MockClientAPI Present()
        {
            UUID id = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = scene };
            ScenePresence presence = new ScenePresence(scene, 256f, client) { UUID = id, LocalId = (uint)nextLocalId++, IsChildAgent = false };
            presence.AbsolutePosition = new Vector3(128, 128, 30);
            scene.SceneContents.AddScenePresence(presence);
            return client;
        }

        private SceneObjectPart Prim()
        {
            SceneObjectPart part = SceneUtil.RandomSOP("Emitter", 1);
            part.OwnerID = UUID.Random();
            scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            return part;
        }

        private SceneObjectPart Child(SceneObjectPart root)
        {
            SceneObjectPart child = SceneUtil.RandomSOP("Child", 2);
            child.OwnerID = root.OwnerID;
            SceneObjectGroup childGroup = new SceneObjectGroup(child);
            scene.AddNewSceneObject(childGroup, false);
            root.ParentGroup.LinkOtherGroupPrimsToThisGroup(childGroup);
            return child;
        }

        /// <summary>The most an object may have sent after this long: the burst, the rate for the time that passed, and a little slack.</summary>
        private static int AtMost(Stopwatch sw)
        {
            return 22 + (int)System.Math.Ceiling(22 * sw.Elapsed.TotalSeconds) + 2;
        }

        [Test]
        public void TheCollisionSoundIsHeldByTheSameLimit()
        {
            SceneObjectPart part = Prim();
            MockClientAPI ear = Present();
            part.CollisionSound = UUID.Random();
            part.CollisionSoundVolume = 1f;

            // the collision path sends the sound the way every other path does
            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 0; i < 1000; i++)
                part.SendSound(part.CollisionSound, part.CollisionSoundVolume, (byte)SoundFlags.None, true);

            Assert.That(ear.TriggeredSounds.Count, Is.InRange(22, AtMost(sw)));
        }

        [Test]
        public void ThePrimsOfOneObjectShareOneBudgetAndAnotherObjectHasItsOwn()
        {
            SceneObjectPart root = Prim();
            SceneObjectPart child = Child(root);
            SceneObjectPart other = Prim();
            MockClientAPI ear = Present();

            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 0; i < 500; i++)
            {
                root.SendSound(UUID.Random(), 1f, (byte)SoundFlags.None, true);
                child.SendSound(UUID.Random(), 1f, (byte)SoundFlags.None, true);
            }
            int fromTheLinkset = ear.TriggeredSounds.Count;
            int atMost = AtMost(sw);
            other.SendSound(UUID.Random(), 1f, (byte)SoundFlags.None, true);

            Assert.That(fromTheLinkset, Is.InRange(22, atMost), "two prims of one object together");
            Assert.That(ear.TriggeredSounds.Count - fromTheLinkset, Is.EqualTo(1), "another object is not held back");
        }

        [Test]
        public void ALoopThatTheLimitDroppedIsKeptAndTheObjectIsUpdatedSoViewersHearIt()
        {
            SceneObjectPart part = Prim();
            Present();
            for (int i = 0; i < 100; i++)
                part.SendSound(UUID.Random(), 1f, (byte)SoundFlags.None, true);
            UUID sound = UUID.Random();
            long updatesBefore = part.FullUpdateCounter;

            part.UpdateSound(sound, 0.5f, SoundFlags.Loop);

            Assert.That(part.Sound, Is.EqualTo(sound));
            Assert.That(part.SoundGain, Is.EqualTo(0.5f));
            Assert.That(part.FullUpdateCounter, Is.GreaterThan(updatesBefore), "the object update carries the sound");
        }

        [Test]
        public void ADroppedSoundIsCounted()
        {
            SceneObjectPart part = Prim();
            long before = scene.StatsReporter.Measurements.SoundDropped;

            MockClientAPI ear = Present();
            for (int i = 0; i < 100; i++)
                part.SendSound(UUID.Random(), 1f, (byte)SoundFlags.None, true);

            long dropped = scene.StatsReporter.Measurements.SoundDropped - before;
            Assert.That(dropped, Is.GreaterThan(0));
            Assert.That(dropped + ear.TriggeredSounds.Count, Is.EqualTo(100), "every sound was either sent or counted");
        }
    }
}
