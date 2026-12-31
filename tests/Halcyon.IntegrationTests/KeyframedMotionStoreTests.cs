using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using static Halcyon.Testing.KeyframedMotionKit;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A keyframed motion through the region database and a restart (ADR scripting/0011), against MySQL: a one-shot motion that has finished is stored as stopped, so the prim loaded from the row stays where the motion left it and the
    /// region logs nothing about it; one that was cut off part way runs on to its end; a loop and a ping-pong carry on; and a row that an earlier region wrote with a finished motion still playing (its position at or past the end, below
    /// zero) loads as a motion that is stopped where the prim stands. The prims are driven with the wall clock, as the region drives them. Run by <c>mise run test:integration</c>, filter <c>KeyframedMotionStoreTests</c>.
    /// </summary>
    [TestFixture]
    public class KeyframedMotionStoreTests
    {
        private const int Keyframes = 3;
        private static readonly Vector3 Start = new Vector3(100f, 100f, 50f);

        private MySQLDataStore m_store;
        private Scene m_scene;
        private UUID m_regionId;

        [SetUp]
        public void SetUp()
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            m_store = new MySQLDataStore();
            m_store.Initialize(HalcyonDatabase.RegionConnectionString);
            m_scene = SceneHelper.CreateFullScene(9406, 1000, 1000);
            GiveOneParcel(m_scene);
            m_regionId = UUID.Random();
            m_scene.RegionInfo.RegionID = m_regionId;
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            m_store.Dispose();
        }

        /// <summary>The prim is written to the region database, the running prim leaves the scene, and the row is read back and restored in the scene as a region does at start-up.</summary>
        private SceneObjectGroup StoreAndRestore(SceneObjectGroup group)
        {
            m_store.BulkStoreObjects(new[] { group });
            group.AddKeyframedMotion(null, KeyframeAnimation.Commands.Pause);
            m_scene.DeleteSceneObject(group, true);
            SceneObjectGroup loaded = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID);
            m_scene.AddRestoredSceneObject(loaded, true, true);
            return loaded;
        }

        private static void AssertAt(SceneObjectGroup group, Vector3 expected, string why)
        {
            Assert.That(group.AbsolutePosition.X, Is.EqualTo(expected.X).Within(0.01f), why + " (X)");
            Assert.That(group.AbsolutePosition.Y, Is.EqualTo(expected.Y).Within(0.01f), why + " (Y)");
            Assert.That(group.AbsolutePosition.Z, Is.EqualTo(expected.Z).Within(0.01f), why + " (Z)");
        }

        [TestCase(KeyframeAnimation.Modes.Forward, TestName = "A finished forward motion stays where it is after the prim is stored and loaded")]
        [TestCase(KeyframeAnimation.Modes.Reverse, TestName = "A finished reverse motion stays where it is after the prim is stored and loaded")]
        public void AFinishedOneShotMotionStaysWhereItIsAfterAStoreAndALoad(KeyframeAnimation.Modes mode)
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Group(m_scene, Start);
                Play(group, mode, Keyframes);
                RunToTheEnd(m_scene, Keyframes);
                Vector3 where = group.AbsolutePosition;
                Assert.That((where - Start).Length(), Is.EqualTo(Keyframes * KeyframeDistance).Within(0.01f), "the setup: the motion ran");

                SceneObjectGroup loaded = StoreAndRestore(group);
                Step(m_scene, 40);

                AssertAt(loaded, where, "the prim stays where the motion left it");
                Assert.That(loaded.RootPart.KeyframeAnimation.CurrentCommand, Is.EqualTo(KeyframeAnimation.Commands.Stop));
                Assert.That(log.KeyframeProblems, Is.Empty, "and the region says nothing about it");
            }
        }

        [Test]
        public void AOneShotMotionCutOffPartWayRunsOnToItsEndAfterAStoreAndALoad()
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Group(m_scene, Start);
                KeyframeAnimation animation = Play(group, KeyframeAnimation.Modes.Forward, Keyframes);
                for (int i = 0; i < 100 && animation.CurrentAnimationPosition < 1; i++)
                    Step(m_scene, 1);
                Assert.That(animation.CurrentAnimationPosition, Is.EqualTo(1), "the setup: cut off with two keyframes to go");
                animation.TimeLastTick = 0;

                SceneObjectGroup loaded = StoreAndRestore(group);
                Step(m_scene, 20 + 8 * Keyframes);

                AssertAt(loaded, new Vector3(Start.X + Keyframes * KeyframeDistance, Start.Y, Start.Z), "the keyframes left to run were run");
                Assert.That(log.KeyframeProblems, Is.Empty);
            }
        }

        [TestCase(KeyframeAnimation.Modes.Loop)]
        [TestCase(KeyframeAnimation.Modes.PingPong)]
        public void ALoopingMotionCarriesOnAfterAStoreAndALoad(KeyframeAnimation.Modes mode)
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Group(m_scene, Start);
                KeyframeAnimation animation = Play(group, mode, Keyframes);
                Step(m_scene, 12);
                animation.TimeLastTick = 0;

                SceneObjectGroup loaded = StoreAndRestore(group);
                Vector3 before = loaded.AbsolutePosition;
                Step(m_scene, 20);

                Assert.That(loaded.RootPart.KeyframeAnimation.CurrentCommand, Is.EqualTo(KeyframeAnimation.Commands.Play));
                Assert.That((loaded.AbsolutePosition - before).Length(), Is.GreaterThan(0.05f), "it moves");
                Assert.That(log.KeyframeProblems, Is.Empty);
            }
        }

        [TestCase(KeyframeAnimation.Modes.Forward, Keyframes, TestName = "A row with a forward motion playing one past its last keyframe loads as a stopped motion")]
        [TestCase(KeyframeAnimation.Modes.Forward, 15, TestName = "A row with a forward motion playing far past its end loads as a stopped motion")]
        [TestCase(KeyframeAnimation.Modes.Forward, -1, TestName = "A row with a forward motion playing at a negative position loads as a stopped motion")]
        [TestCase(KeyframeAnimation.Modes.Reverse, -1, TestName = "A row with a reverse motion playing one before its first keyframe loads as a stopped motion")]
        public void ARowThatHoldsAFinishedMotionStillPlayingLoadsAsAStoppedMotion(KeyframeAnimation.Modes mode, int position)
        {
            using (KeyframedMotionKit.Log log = new KeyframedMotionKit.Log())
            {
                SceneObjectGroup group = Group(m_scene, Start);
                KeyframeAnimation row = Animation(group, mode, Keyframes);
                row.CurrentCommand = KeyframeAnimation.Commands.Play;
                row.CurrentAnimationPosition = position;
                group.RootPart.KeyframeAnimation = row;

                SceneObjectGroup loaded = StoreAndRestore(group);
                Step(m_scene, 40);

                AssertAt(loaded, Start, "the prim stays where it stands");
                Assert.That(loaded.RootPart.KeyframeAnimation.CurrentCommand, Is.EqualTo(KeyframeAnimation.Commands.Stop));
                Assert.That(log.KeyframeProblems.Where(l => l.StartsWith("ERROR")), Is.Empty, "it is not an error");
            }
        }

        [Test]
        public void ATranslationOnlyMotionKeepsNoRotationListThroughTheRow()
        {
            SceneObjectGroup group = Group(m_scene, Start);
            Play(group, KeyframeAnimation.Modes.Loop, Keyframes);

            SceneObjectGroup loaded = StoreAndRestore(group);

            Assert.That(loaded.RootPart.KeyframeAnimation.RotationList, Is.Null.Or.Empty);
            Assert.That(loaded.RootPart.KeyframeAnimation.PositionList, Has.Length.EqualTo(Keyframes));
        }
    }
}
