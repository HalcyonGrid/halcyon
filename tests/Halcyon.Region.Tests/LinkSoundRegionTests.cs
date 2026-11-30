using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules.World.Sound;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Data.Thoosa.Serialization;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The region side of the link sound functions (handoff brief 105 batch S1-1): the sound flags a viewer is sent, the sound a prim keeps, the triggered sound limited to a box, and the stored
    /// form of a prim's collision sound and sound state, which the batch reuses and does not change (so no migration: AGENTS.md rule 5).
    /// </summary>
    [TestFixture]
    public class LinkSoundRegionTests
    {
        private Scene scene;
        private SoundModule module;
        private int nextLocalId = 90000;

        [SetUp]
        public void SetUp()
        {
            scene = SceneHelper.CreateFullScene(19158, 1000, 1000);
            module = new SoundModule();
            module.Initialize(scene, new ConfigSource());
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(scene);
        }

        private MockClientAPI Present(Vector3 position, bool child = false)
        {
            UUID id = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = scene };
            ScenePresence presence = new ScenePresence(scene, 256f, client) { UUID = id, LocalId = (uint)nextLocalId++, IsChildAgent = child };
            presence.AbsolutePosition = position;
            scene.SceneContents.AddScenePresence(presence);
            return client;
        }

        private SceneObjectPart Prim(Vector3 position)
        {
            SceneObjectPart part = SceneUtil.RandomSOP("Emitter", 1);
            part.OwnerID = UUID.Random();
            SceneObjectGroup group = new SceneObjectGroup(part);
            scene.AddNewSceneObject(group, false);
            group.AbsolutePosition = position;
            return part;
        }

        // ---- the flags a viewer is sent

        [Test]
        public void TheViewerFlagsHaveTheValuesTheProtocolGivesThem()
        {
            // the link sound functions build these bits (a master and a slave are flags of the attached sound), so they are pinned
            Assert.That((byte)SoundFlags.None, Is.EqualTo(0));
            Assert.That((byte)SoundFlags.Loop, Is.EqualTo(1));
            Assert.That((byte)SoundFlags.SyncMaster, Is.EqualTo(2));
            Assert.That((byte)SoundFlags.SyncSlave, Is.EqualTo(4));
            Assert.That((byte)SoundFlags.Queue, Is.EqualTo(16));
            Assert.That((byte)SoundFlags.Stop, Is.EqualTo(32));
        }

        [Test]
        public void ALoopingMasterKeepsItsSoundAndItsSyncFlagLikeAnyLoop()
        {
            SceneObjectPart part = Prim(new Vector3(128, 128, 30));
            MockClientAPI ear = Present(new Vector3(128, 128, 30));
            UUID sound = UUID.Random();

            part.UpdateSound(sound, 0.5f, SoundFlags.Loop | SoundFlags.SyncMaster);

            Assert.That(part.Sound, Is.EqualTo(sound), "the sound is kept for a viewer who arrives later");
            Assert.That(part.SoundGain, Is.EqualTo(0.5f));
            Assert.That(part.SoundOptions, Is.EqualTo((byte)(SoundFlags.Loop | SoundFlags.SyncMaster)));
            Assert.That(ear.AttachedSounds, Has.Count.EqualTo(1));
            Assert.That(ear.AttachedSounds[0].Flags, Is.EqualTo((byte)(SoundFlags.Loop | SoundFlags.SyncMaster)));
        }

        [Test]
        public void AOneShotSlaveIsSentButNotKept()
        {
            SceneObjectPart part = Prim(new Vector3(128, 128, 30));
            MockClientAPI ear = Present(new Vector3(128, 128, 30));

            part.UpdateSound(UUID.Random(), 1f, SoundFlags.SyncSlave);

            Assert.That(part.Sound, Is.EqualTo(UUID.Zero), "a sound that plays once is not stored");
            Assert.That(ear.AttachedSounds[0].Flags, Is.EqualTo((byte)SoundFlags.SyncSlave));
        }

        [Test]
        public void TheQueueFlagStaysWhenAnotherSoundIsPlayed()
        {
            SceneObjectPart part = Prim(new Vector3(128, 128, 30));
            part.SoundOptions = (byte)SoundFlags.Queue;
            MockClientAPI ear = Present(new Vector3(128, 128, 30));

            part.UpdateSound(UUID.Random(), 1f, SoundFlags.Loop | SoundFlags.SyncSlave);

            Assert.That(ear.AttachedSounds[0].Flags, Is.EqualTo((byte)(SoundFlags.Queue | SoundFlags.Loop | SoundFlags.SyncSlave)));
            Assert.That(part.SoundOptions, Is.EqualTo((byte)(SoundFlags.Queue | SoundFlags.Loop | SoundFlags.SyncSlave)));
        }

        // ---- the triggered sound limited to a box

        [Test]
        public void ALimitedTriggerGoesToTheAvatarsInsideTheBoxOnly()
        {
            SceneObjectPart part = Prim(new Vector3(100, 100, 30));
            MockClientAPI inside = Present(new Vector3(102, 101, 30));
            MockClientAPI outside = Present(new Vector3(120, 100, 30));
            MockClientAPI above = Present(new Vector3(102, 101, 60));
            UUID sound = UUID.Random();

            part.SendSoundLimited(sound, 0.7f, new Vector3(105, 105, 35), new Vector3(95, 95, 25));

            Assert.That(inside.TriggeredSounds, Has.Count.EqualTo(1));
            Assert.That(inside.TriggeredSounds[0].SoundId, Is.EqualTo(sound));
            Assert.That(inside.TriggeredSounds[0].Gain, Is.EqualTo(0.7f));
            Assert.That(inside.TriggeredSounds[0].ObjectId, Is.EqualTo(part.UUID));
            Assert.That(outside.TriggeredSounds, Is.Empty, "outside the box on the east side");
            Assert.That(above.TriggeredSounds, Is.Empty, "outside the box above");
        }

        [Test]
        public void TheBoxTakesItsCornersInEitherOrderAndTheEdgesAreInside()
        {
            SceneObjectPart part = Prim(new Vector3(100, 100, 30));
            MockClientAPI onTheEdge = Present(new Vector3(105, 95, 30));

            part.SendSoundLimited(UUID.Random(), 1f, new Vector3(95, 105, 25), new Vector3(105, 95, 35));   // the corners swapped on two axes

            Assert.That(onTheEdge.TriggeredSounds, Has.Count.EqualTo(1));
        }

        [Test]
        public void ALimitedTriggerGoesToNoChildAgent()
        {
            SceneObjectPart part = Prim(new Vector3(100, 100, 30));
            MockClientAPI neighbour = Present(new Vector3(100, 100, 30), child: true);

            part.SendSoundLimited(UUID.Random(), 1f, new Vector3(200, 200, 100), new Vector3(0, 0, 0));

            Assert.That(neighbour.TriggeredSounds, Is.Empty, "a child agent has no position in this region to test");
        }

        [Test]
        public void AnUnlimitedTriggerStillGoesToEveryone()
        {
            SceneObjectPart part = Prim(new Vector3(100, 100, 30));
            MockClientAPI far = Present(new Vector3(250, 250, 30));

            part.SendSound(UUID.Random(), 1f, (byte)SoundFlags.None, true);

            Assert.That(far.TriggeredSounds, Has.Count.EqualTo(1));
        }

        // ---- the stored form of the collision sound and the sound state (no migration)

        private static SceneObjectGroup StoredGroup(out SceneObjectPart part)
        {
            part = SceneUtil.RandomSOP("Root", 1);
            part.CollisionSound = UUID.Random();
            part.CollisionSoundVolume = 0.25f;
            part.Sound = UUID.Random();
            part.SoundGain = 0.5f;
            part.SoundRadius = 7.5f;
            part.SoundOptions = (byte)(SoundFlags.Loop | SoundFlags.SyncMaster | SoundFlags.Queue);
            return new SceneObjectGroup(part);
        }

        private static void AssertSoundFields(SceneObjectPart expected, SceneObjectPart actual)
        {
            Assert.That(actual.CollisionSound, Is.EqualTo(expected.CollisionSound));
            Assert.That(actual.CollisionSoundVolume, Is.EqualTo(expected.CollisionSoundVolume));
            Assert.That(actual.Sound, Is.EqualTo(expected.Sound));
            Assert.That(actual.SoundGain, Is.EqualTo(expected.SoundGain));
            Assert.That(actual.SoundRadius, Is.EqualTo(expected.SoundRadius));
            Assert.That(actual.SoundOptions, Is.EqualTo(expected.SoundOptions));
        }

        [Test]
        public void TheCollisionSoundAndTheSoundStateSurviveTheObjectXmlAnArchiveHolds()
        {
            SceneObjectGroup group = StoredGroup(out SceneObjectPart part);

            SceneObjectGroup back = SceneObjectSerializer.FromXml2Format(SceneObjectSerializer.ToXml2Format(group, true));

            AssertSoundFields(part, back.RootPart);
        }

        [Test]
        public void TheCollisionSoundAndTheSoundStateSurviveTheStoredProtobufForm()
        {
            SceneObjectGroup group = StoredGroup(out SceneObjectPart part);
            Halcyon.Region.Data.Thoosa.Engines.SerializationEngine engine = new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine();

            byte[] bytes = engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.None);
            SceneObjectGroup back = engine.SceneObjectSerializer.DeserializeGroupFromBytes(bytes);

            AssertSoundFields(part, back.RootPart);
        }

        [Test]
        public void AnObjectStoredBeforeTheCollisionSoundWasWrittenLoadsWithNone()
        {
            SceneObjectGroup group = StoredGroup(out SceneObjectPart part);
            string xml = SceneObjectSerializer.ToXml2Format(group, true);

            string older = Regex.Replace(xml, @"<CollisionSound>.*?</CollisionSound>|<CollisionSoundVolume>.*?</CollisionSoundVolume>", "", RegexOptions.Singleline);

            Assert.That(older, Is.Not.EqualTo(xml), "the setup: the elements were there to remove");
            SceneObjectGroup back = SceneObjectSerializer.FromXml2Format(older);
            Assert.That(back.RootPart.CollisionSound, Is.EqualTo(UUID.Zero));
            Assert.That(back.RootPart.CollisionSoundVolume, Is.EqualTo(0f));
        }

        // ---- a volume or radius that is not a number is never stored or loaded (security review, 2026-11-30)

        [Test]
        public void APartsSoundValuesThatAreNotNumbersAreMadeSafeWhereverTheyAreSetAndNumbersAreKept()
        {
            SceneObjectPart part = SceneUtil.RandomSOP("Root", 1);

            part.SoundGain = float.NaN;
            part.CollisionSoundVolume = float.PositiveInfinity;
            part.SoundRadius = float.NaN;
            Assert.That(part.SoundGain, Is.EqualTo(0f));
            Assert.That(part.CollisionSoundVolume, Is.EqualTo(0f));
            Assert.That(part.SoundRadius, Is.EqualTo(20f), "the default");

            // a stored number is read back as it was written (a stored form is a contract); the range is held where a script sets a value
            part.SoundGain = 3.4f;
            part.CollisionSoundVolume = 2f;
            part.SoundRadius = 5000f;
            Assert.That(part.SoundGain, Is.EqualTo(3.4f));
            Assert.That(part.CollisionSoundVolume, Is.EqualTo(2f));
            Assert.That(part.SoundRadius, Is.EqualTo(5000f));

            Assert.That(SoundLimits.Volume(9f), Is.EqualTo(1f));
            Assert.That(SoundLimits.Volume(-1f), Is.EqualTo(0f));
            Assert.That(SoundLimits.Volume(double.NaN), Is.EqualTo(0f));
            Assert.That(SoundLimits.Volume(2.0), Is.EqualTo(1f));
            Assert.That(SoundLimits.Radius(-5f), Is.EqualTo(0f));
            Assert.That(SoundLimits.Radius(1e30f), Is.EqualTo(SoundLimits.MaxRadius));
            Assert.That(SoundLimits.Radius(float.NaN), Is.EqualTo(SoundLimits.DefaultRadius));
        }

        [Test]
        public void ASoundWithAVolumeThatIsNotANumberIsSentAsSilenceAndKeptAsSilence()
        {
            SceneObjectPart part = Prim(new Vector3(128, 128, 30));
            MockClientAPI ear = Present(new Vector3(128, 128, 30));

            part.SendSound(UUID.Random(), float.NaN, (byte)SoundFlags.None, true);
            part.UpdateSound(UUID.Random(), float.NaN, SoundFlags.Loop);
            part.AdjustSoundGain(double.NaN);
            part.SendSoundLimited(UUID.Random(), float.PositiveInfinity, new Vector3(0, 0, 0), new Vector3(256, 256, 4096));

            Assert.That(ear.TriggeredSounds.Select(s => s.Gain), Has.All.EqualTo(0f));
            Assert.That(ear.AttachedSounds.Select(s => s.Gain), Has.All.EqualTo(0f));
            Assert.That(ear.SoundGainChanges.Select(s => s.Gain), Has.All.EqualTo(0f));
            Assert.That(ear.TriggeredSounds.Count + ear.AttachedSounds.Count + ear.SoundGainChanges.Count, Is.EqualTo(4));
            Assert.That(part.SoundGain, Is.EqualTo(0f));
        }

        [Test]
        public void ALimitedTriggerWithACornerThatIsNotANumberGoesToNobody()
        {
            SceneObjectPart part = Prim(new Vector3(128, 128, 30));
            MockClientAPI ear = Present(new Vector3(128, 128, 30));

            part.SendSoundLimited(UUID.Random(), 1f, new Vector3(float.NaN, 200, 200), new Vector3(0, 0, 0));
            part.SendSoundLimited(UUID.Random(), 1f, new Vector3(200, 200, 200), new Vector3(0, float.NegativeInfinity, 0));

            Assert.That(ear.TriggeredSounds, Is.Empty);
        }

        [Test]
        public void ALimitedTriggerDoesNotReachAnAvatarWhosePositionIsNotANumber()
        {
            SceneObjectPart part = Prim(new Vector3(128, 128, 30));
            MockClientAPI ear = Present(new Vector3(float.NaN, 128, 30));

            part.SendSoundLimited(UUID.Random(), 1f, new Vector3(0, 0, 0), new Vector3(256, 256, 4096));

            Assert.That(ear.TriggeredSounds, Is.Empty);
        }

        [Test]
        public void AStoredNaNInTheObjectXmlLoadsAsSilenceAndTheDefaultRadius()
        {
            SceneObjectGroup group = StoredGroup(out SceneObjectPart part);
            string xml = SceneObjectSerializer.ToXml2Format(group, true);
            string poisoned = Regex.Replace(xml, @"<SoundGain>.*?</SoundGain>", "<SoundGain>NaN</SoundGain>", RegexOptions.Singleline);
            poisoned = Regex.Replace(poisoned, @"<CollisionSoundVolume>.*?</CollisionSoundVolume>", "<CollisionSoundVolume>NaN</CollisionSoundVolume>", RegexOptions.Singleline);
            poisoned = Regex.Replace(poisoned, @"<SoundRadius>.*?</SoundRadius>", "<SoundRadius>NaN</SoundRadius>", RegexOptions.Singleline);

            Assert.That(poisoned, Is.Not.EqualTo(xml), "the setup: the elements were there to change");
            SceneObjectPart back = SceneObjectSerializer.FromXml2Format(poisoned).RootPart;

            Assert.That(back.SoundGain, Is.EqualTo(0f));
            Assert.That(back.CollisionSoundVolume, Is.EqualTo(0f));
            Assert.That(back.SoundRadius, Is.EqualTo(20f));
        }

        [Test]
        public void AStoredNaNInTheProtobufFormLoadsAsSilenceAndTheDefaultRadius()
        {
            StoredGroup(out SceneObjectPart part);
            SceneObjectPartSnapshot snapshot = SceneObjectPartSnapshot.FromSceneObjectPart(part, SerializationFlags.None);
            snapshot.SoundGain = float.NaN;
            snapshot.CollisionSoundVolume = float.NaN;
            snapshot.SoundRadius = float.PositiveInfinity;

            SceneObjectPart back = snapshot.ToSceneObjectPart();

            Assert.That(back.SoundGain, Is.EqualTo(0f));
            Assert.That(back.CollisionSoundVolume, Is.EqualTo(0f));
            Assert.That(back.SoundRadius, Is.EqualTo(20f));
        }
    }
}
