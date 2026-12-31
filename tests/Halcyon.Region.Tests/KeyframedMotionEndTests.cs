using System;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using static Halcyon.Testing.KeyframedMotionKit;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The end of a keyframed motion and a region restart (ADR scripting/0011). A one-shot motion (<c>KFM_FORWARD</c> or <c>KFM_REVERSE</c>) that has reached its last keyframe is stopped, as <c>KFM_CMD_STOP</c> leaves
    /// a motion: the prim stays where the motion put it, the stored animation says so, and a region that loads the prim neither replays the motion nor logs an error. <c>KFM_LOOP</c> and <c>KFM_PING_PONG</c> never end and carry
    /// on after a load, and a one-shot motion that was cut off part way carries on to its end. Content stored with a position outside the list of keyframes loads as a motion that is stopped where the prim stands (a one-shot
    /// motion) or runs on (a loop), and never throws. The prims here are driven frame by frame, with the wall clock the region times a motion by, and what the region logs is read back.
    /// </summary>
    [TestFixture]
    public class KeyframedMotionEndTests
    {
        private const int Keyframes = 3;
        private static readonly Vector3 Start = new Vector3(100f, 100f, 50f);

        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9401, 1000, 1000);
            GiveOneParcel(m_scene);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Prim()
        {
            return Group(m_scene, Start);
        }

        private static void AssertNoSign(KeyframedMotionKit.Log log)
        {
            Assert.That(log.KeyframeProblems, Is.Empty, "a motion that has ended or is stored out of range is not an error");
        }

        private static void AssertAt(SceneObjectGroup group, Vector3 expected, string why)
        {
            Assert.That(group.AbsolutePosition.X, Is.EqualTo(expected.X).Within(0.01f), why + " (X)");
            Assert.That(group.AbsolutePosition.Y, Is.EqualTo(expected.Y).Within(0.01f), why + " (Y)");
            Assert.That(group.AbsolutePosition.Z, Is.EqualTo(expected.Z).Within(0.01f), why + " (Z)");
        }

        private static Vector3 Along(float keyframes)
        {
            return new Vector3(Start.X + keyframes * KeyframeDistance, Start.Y, Start.Z);
        }

        [Test]
        public void AFinishedForwardMotionEndsAtItsLastKeyframeAndIsStopped()
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                KeyframeAnimation animation = Play(group, KeyframeAnimation.Modes.Forward, Keyframes);

                RunToTheEnd(m_scene, Keyframes);

                AssertAt(group, Along(Keyframes), "the motion ran its three keyframes");
                Assert.That(animation.CurrentCommand, Is.EqualTo(KeyframeAnimation.Commands.Stop), "the finished motion is stored as stopped, so that a load does not start it");
                Assert.That(animation.CurrentAnimationPosition, Is.EqualTo(0), "stopped, it is back at its first keyframe, as KFM_CMD_STOP leaves it");
                AssertNoSign(log);
            }
        }

        [Test]
        public void AFinishedReverseMotionEndsAtItsFirstKeyframeAndIsStoppedAtItsLast()
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                KeyframeAnimation animation = Play(group, KeyframeAnimation.Modes.Reverse, Keyframes);

                RunToTheEnd(m_scene, Keyframes);

                AssertAt(group, Along(-Keyframes), "the motion ran its three keyframes backwards");
                Assert.That(animation.CurrentCommand, Is.EqualTo(KeyframeAnimation.Commands.Stop));
                Assert.That(animation.CurrentAnimationPosition, Is.EqualTo(Keyframes - 1), "a reverse motion starts at its last keyframe, and so does a stopped one");
                AssertNoSign(log);
            }
        }

        [Test]
        public void AFinishedForwardMotionStaysWhereItIsAfterARestart()
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                KeyframeAnimation animation = Play(group, KeyframeAnimation.Modes.Forward, Keyframes);
                RunToTheEnd(m_scene, Keyframes);
                Vector3 where = group.AbsolutePosition;

                SceneObjectGroup restarted = Restart(m_scene, group, Persisted(animation));
                Step(m_scene, 40);

                AssertAt(restarted, where, "the prim stays where the motion left it");
                AssertNoSign(log);
            }
        }

        [Test]
        public void AFinishedReverseMotionStaysWhereItIsAfterARestart()
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                KeyframeAnimation animation = Play(group, KeyframeAnimation.Modes.Reverse, Keyframes);
                RunToTheEnd(m_scene, Keyframes);
                Vector3 where = group.AbsolutePosition;

                SceneObjectGroup restarted = Restart(m_scene, group, Persisted(animation));
                Step(m_scene, 40);

                AssertAt(restarted, where, "the prim stays where the motion left it");
                AssertNoSign(log);
            }
        }

        [TestCase(KeyframeAnimation.Modes.Forward, Keyframes, TestName = "A forward motion stored with its position one past the last keyframe stays where it is")]
        [TestCase(KeyframeAnimation.Modes.Forward, 15, TestName = "A forward motion stored with its position far past the end stays where it is")]
        [TestCase(KeyframeAnimation.Modes.Forward, -1, TestName = "A forward motion stored with a negative position stays where it is")]
        [TestCase(KeyframeAnimation.Modes.Reverse, -1, TestName = "A reverse motion stored with its position one before the first keyframe stays where it is")]
        [TestCase(KeyframeAnimation.Modes.Reverse, -9, TestName = "A reverse motion stored with its position far before the start stays where it is")]
        [TestCase(KeyframeAnimation.Modes.Reverse, Keyframes, TestName = "A reverse motion stored with its position past the end stays where it is")]
        public void AOneShotMotionStoredPlayingWithItsPositionOutsideTheKeyframesStaysWhereItIsAfterALoad(KeyframeAnimation.Modes mode, int position)
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                KeyframeAnimation stored = Animation(group, mode, Keyframes);
                stored.CurrentCommand = KeyframeAnimation.Commands.Play;
                stored.CurrentAnimationPosition = position;
                Vector3 where = group.AbsolutePosition;

                SceneObjectGroup restarted = Restart(m_scene, group, Persisted(stored));
                Step(m_scene, 40);

                AssertAt(restarted, where, "content stored by a region that left a finished motion as playing loads as a finished motion");
                Assert.That(log.KeyframeProblems, Is.Empty);
            }
        }

        [Test]
        public void PlayAfterAOneShotMotionHasEndedRunsItAgainFromWhereThePrimStands()
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                Play(group, KeyframeAnimation.Modes.Forward, Keyframes);
                RunToTheEnd(m_scene, Keyframes);

                group.AddKeyframedMotion(null, KeyframeAnimation.Commands.Play);
                RunToTheEnd(m_scene, Keyframes);

                AssertAt(group, Along(2 * Keyframes), "KFM_CMD_PLAY on a stopped motion plays it from its start, here");
                AssertNoSign(log);
            }
        }

        [Test]
        public void PlayAfterAReverseMotionHasEndedRunsItAgainBackwards()
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                Play(group, KeyframeAnimation.Modes.Reverse, Keyframes);
                RunToTheEnd(m_scene, Keyframes);

                group.AddKeyframedMotion(null, KeyframeAnimation.Commands.Play);
                RunToTheEnd(m_scene, Keyframes);

                AssertAt(group, Along(-2 * Keyframes), "a reverse motion is played from its last keyframe again");
                AssertNoSign(log);
            }
        }

        [Test]
        public void StopOnAReverseMotionPutsItBackAtItsLastKeyframe()
        {
            SceneObjectGroup group = Prim();
            KeyframeAnimation animation = Play(group, KeyframeAnimation.Modes.Reverse, Keyframes);
            animation.CurrentAnimationPosition = 0;

            group.AddKeyframedMotion(null, KeyframeAnimation.Commands.Stop);

            Assert.That(animation.CurrentAnimationPosition, Is.EqualTo(Keyframes - 1), "KFM_CMD_STOP resets a motion to its beginning, which for a reverse motion is its last keyframe");
        }

        [Test]
        public void AOneShotMotionCutOffPartWayCarriesOnAfterARestartToTheSameEnd()
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                KeyframeAnimation animation = Play(group, KeyframeAnimation.Modes.Forward, Keyframes);
                // the first keyframe done: the position is at its second
                for (int i = 0; i < 100 && animation.CurrentAnimationPosition < 1; i++)
                    Step(m_scene, 1);
                Assert.That(animation.CurrentAnimationPosition, Is.EqualTo(1), "the setup: cut off with two keyframes to go");

                SceneObjectGroup restarted = Restart(m_scene, group, Persisted(animation));
                Step(m_scene, 20 + 8 * Keyframes);

                AssertAt(restarted, Along(Keyframes), "the keyframes left to run were run");
                Assert.That(restarted.RootPart.KeyframeAnimation.CurrentCommand, Is.EqualTo(KeyframeAnimation.Commands.Stop));
                AssertNoSign(log);
            }
        }

        [TestCase(KeyframeAnimation.Modes.Loop)]
        [TestCase(KeyframeAnimation.Modes.PingPong)]
        public void ALoopingMotionCarriesOnAfterARestart(KeyframeAnimation.Modes mode)
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                KeyframeAnimation animation = Play(group, mode, Keyframes);
                Step(m_scene, 12);   // part way, a loop never has an end

                SceneObjectGroup restarted = Restart(m_scene, group, Persisted(animation));
                Vector3 before = restarted.AbsolutePosition;
                Step(m_scene, 20);

                Assert.That(restarted.RootPart.KeyframeAnimation.CurrentCommand, Is.EqualTo(KeyframeAnimation.Commands.Play), "a loop is still playing");
                Assert.That((restarted.AbsolutePosition - before).Length(), Is.GreaterThan(0.05f), "and it moves");
                AssertNoSign(log);
            }
        }

        /// <summary>
        /// A motion stored part way through its first keyframe: keyframes of ten seconds, a quarter of the first one run, and the clock of the process that
        /// stored it some way from this one's.
        /// </summary>
        private static KeyframeAnimation StoredPartWay(SceneObjectGroup group, KeyframeAnimation.Modes mode, int storedTickFromNow)
        {
            KeyframeAnimation stored = Animation(group, mode, Keyframes);
            stored.TimeList = Enumerable.Repeat(TimeSpan.FromSeconds(10), Keyframes).ToArray();
            stored.CurrentCommand = KeyframeAnimation.Commands.Play;
            stored.TimeElapsed = 2500;
            stored.TimeLastTick = unchecked(Environment.TickCount + storedTickFromNow);
            return stored;
        }

        [TestCase(KeyframeAnimation.Modes.Forward, -3600000, TestName = "AMotionStoredAnHourAgoCarriesOnFromWhereItWas")]
        [TestCase(KeyframeAnimation.Modes.Forward, 3600000, TestName = "AMotionStoredByAHostWhoseClockWasAheadCarriesOnFromWhereItWas")]
        [TestCase(KeyframeAnimation.Modes.Forward, int.MinValue, TestName = "AMotionStoredWithItsClockHalfAWrapAwayCarriesOnFromWhereItWas")]
        [TestCase(KeyframeAnimation.Modes.Loop, -3600000, TestName = "ALoopStoredAnHourAgoCarriesOnFromWhereItWas")]
        [TestCase(KeyframeAnimation.Modes.PingPong, 3600000, TestName = "APingPongStoredByAHostWhoseClockWasAheadCarriesOnFromWhereItWas")]
        public void AMotionCutOffByARestartCarriesOnFromWhereItWas(KeyframeAnimation.Modes mode, int storedTickFromNow)
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                SceneObjectGroup restarted = Restart(m_scene, group, Persisted(StoredPartWay(group, mode, storedTickFromNow)));
                Step(m_scene, 8);

                KeyframeAnimation animation = restarted.RootPart.KeyframeAnimation;
                Assert.That(animation.CurrentAnimationPosition, Is.EqualTo(0), "the time the region was down is not run on the motion: it is still on its first keyframe");
                Assert.That(restarted.AbsolutePosition.X, Is.GreaterThan(Along(0.25f).X + 0.001f), "it carries on from a quarter of the way along that keyframe");
                Assert.That(restarted.AbsolutePosition.X, Is.LessThan(Along(0.5f).X), "and has not jumped ahead");
                Assert.That(animation.CurrentCommand, Is.EqualTo(KeyframeAnimation.Commands.Play));
                AssertNoSign(log);
            }
        }

        [TestCase(KeyframeAnimation.Modes.Loop, Keyframes)]
        [TestCase(KeyframeAnimation.Modes.Loop, -2)]
        [TestCase(KeyframeAnimation.Modes.PingPong, Keyframes)]
        [TestCase(KeyframeAnimation.Modes.PingPong, -2)]
        public void ALoopingMotionStoredWithAPositionOutsideTheKeyframesStillRunsAfterALoad(KeyframeAnimation.Modes mode, int position)
        {
            SceneObjectGroup group = Prim();
            KeyframeAnimation stored = Animation(group, mode, Keyframes);
            stored.CurrentCommand = KeyframeAnimation.Commands.Play;
            stored.CurrentAnimationPosition = position;

            SceneObjectGroup restarted = Restart(m_scene, group, Persisted(stored));
            Vector3 before = restarted.AbsolutePosition;
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                Step(m_scene, 20);

                Assert.That((restarted.AbsolutePosition - before).Length(), Is.GreaterThan(0.05f), "a loop is not a finished motion: it runs");
                Assert.That(restarted.RootPart.KeyframeAnimation.CurrentAnimationPosition, Is.InRange(0, Keyframes - 1));
                Assert.That(log.KeyframeProblems, Is.Empty, "it is not an error");
            }
        }

        [Test]
        public void ATranslationOnlyMotionWhoseRotationListIsEmptyRunsAsOneWithNoRotationList()
        {
            // an animation that went through the object XML (a take and a rez, a copy, an archive) has an empty rotation list where llSetKeyframedMotion made none
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                KeyframeAnimation animation = Animation(group, KeyframeAnimation.Modes.Forward, Keyframes);
                animation.RotationList = new Quaternion[0];
                group.AddKeyframedMotion(animation, KeyframeAnimation.Commands.Play);

                RunToTheEnd(m_scene, Keyframes);

                AssertAt(group, Along(Keyframes), "the motion ran");
                AssertNoSign(log);
            }
        }

        [Test]
        public void ARotationOnlyMotionWhosePositionListIsEmptyRunsAsOneWithNoPositionList()
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                KeyframeAnimation animation = Animation(group, KeyframeAnimation.Modes.Forward, Keyframes);
                animation.PositionList = new Vector3[0];
                animation.RotationList = new[] { Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f) };
                group.AddKeyframedMotion(animation, KeyframeAnimation.Commands.Play);

                RunToTheEnd(m_scene, Keyframes);

                AssertAt(group, Start, "no position list, no movement");
                Assert.That(animation.CurrentCommand, Is.EqualTo(KeyframeAnimation.Commands.Stop));
                AssertNoSign(log);
            }
        }

        [TestCase(KeyframeAnimation.Modes.Forward)]
        [TestCase(KeyframeAnimation.Modes.Reverse)]
        [TestCase(KeyframeAnimation.Modes.Loop)]
        [TestCase(KeyframeAnimation.Modes.PingPong)]
        public void AMotionWhoseListsAreShorterThanItsTimesNeverThrows(KeyframeAnimation.Modes mode)
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                KeyframeAnimation animation = Animation(group, mode, Keyframes);
                animation.PositionList = new[] { new Vector3(KeyframeDistance, 0f, 0f) };
                animation.RotationList = new[] { Quaternion.Identity, Quaternion.Identity };
                group.AddKeyframedMotion(animation, KeyframeAnimation.Commands.Play);

                Step(m_scene, 60);

                Assert.That(log.KeyframeProblems, Is.Empty, "a keyframe with no data is a keyframe that does not move the prim");
            }
        }

        [Test]
        public void ANewMotionSetWhileAnotherRunsReplacesItWithNoError()
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Prim();
                Play(group, KeyframeAnimation.Modes.Forward, 5);
                Step(m_scene, 10);
                Vector3 where = group.AbsolutePosition;

                KeyframeAnimation second = Animation(group, KeyframeAnimation.Modes.Forward, 2);
                second.InitialPosition = where;
                group.AddKeyframedMotion(second, KeyframeAnimation.Commands.Play);
                RunToTheEnd(m_scene, 2);

                AssertAt(group, new Vector3(where.X + 2 * KeyframeDistance, where.Y, where.Z), "the second motion ran from where the first was");
                AssertNoSign(log);
            }
        }
    }
}
