using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Sound;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The sound rate limit (security review of the link sound batch, handoff brief 105, 2026-11-30): one object (a linkset) sends at most Second Life's 22 sounds a second to a viewer, through
    /// the real compiler, VM and <see cref="SoundModule"/>; the rest are dropped, not queued, and counted.
    /// </summary>
    [TestFixture]
    public class LslSoundRateTests : LslLinksetFixture
    {
        private SceneObjectPart[] kit;
        private SceneObjectPart root => kit[0];
        private int nextLocalId = 91000;

        [SetUp]
        public void SetUpSounds()
        {
            new SoundModule().Initialize(World, null);
            kit = MakeKit();
        }

        private SceneObjectPart[] MakeKit()
        {
            SceneObjectPart[] made = Kit(false);
            SceneObjectPart[] ordered = { made[0], made[0].ParentGroup.GetLinkNumPart(2), made[0].ParentGroup.GetLinkNumPart(3) };
            ordered[0].Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "boom", Type = (int)AssetType.Sound, InvType = (int)InventoryType.Sound, AssetID = UUID.Random(),
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            }, false, false);
            return ordered;
        }

        private MockClientAPI Ear(Vector3 at)
        {
            UUID id = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = id, LocalId = (uint)nextLocalId++, IsChildAgent = false };
            presence.AbsolutePosition = at;
            World.SceneContents.AddScenePresence(presence);
            return client;
        }

        // ---- the per-object rate

        private int Packets(MockClientAPI ear)
        {
            return ear.TriggeredSounds.Count + ear.AttachedSounds.Count + ear.SoundGainChanges.Count;
        }

        /// <summary>The most an object may have sent after this long: the burst, the rate for the time that passed, and a little slack for the clock.</summary>
        private static int AtMost(Stopwatch sw)
        {
            return 22 + (int)Math.Ceiling(22 * sw.Elapsed.TotalSeconds) + 2;
        }

        [Test]
        public void TwentyThousandLinkSoundTriggersOnThreePrimsSendAboutOneSecondsWorthToAViewer()
        {
            MockClientAPI ear = Ear(new Vector3(10, 10, 10));
            Stopwatch sw = Stopwatch.StartNew();
            Run(root, "default { state_entry() { integer i; for (i = 0; i < 20000; ++i) { llLinkPlaySound(LINK_SET, \"boom\", 1.0, SOUND_TRIGGER); } } }");
            sw.Stop();

            Assert.That(ear.TriggeredSounds.Count, Is.LessThanOrEqualTo(AtMost(sw)), "one object, one viewer: " + ear.TriggeredSounds.Count + " in " + sw.ElapsedMilliseconds + " ms");
            Assert.That(ear.TriggeredSounds.Count, Is.GreaterThanOrEqualTo(22), "the burst is delivered");
        }

        [Test]
        public void TwentyThousandTriggersFromOnePrimAreHeldTheSameWay()
        {
            MockClientAPI ear = Ear(new Vector3(10, 10, 10));
            Stopwatch sw = Stopwatch.StartNew();
            Run(root, "default { state_entry() { integer i; for (i = 0; i < 20000; ++i) { llTriggerSound(\"boom\", 1.0); } } }");
            sw.Stop();

            Assert.That(ear.TriggeredSounds.Count, Is.LessThanOrEqualTo(AtMost(sw)));
            Assert.That(ear.TriggeredSounds.Count, Is.GreaterThanOrEqualTo(22));
        }

        [Test]
        public void TheLimitedTriggerAndTheVolumeAdjustAndThePlayAreInTheSameBudget()
        {
            MockClientAPI ear = Ear(new Vector3(10, 10, 10));
            Stopwatch sw = Stopwatch.StartNew();
            Run(root, "default { state_entry() { integer i; for (i = 0; i < 3000; ++i) { llTriggerSoundLimited(\"boom\", 1.0, <0,0,0>, <256,256,4096>); llPlaySound(\"boom\", 1.0); llLinkAdjustSoundVolume(LINK_SET, 0.5); } } }");
            sw.Stop();

            Assert.That(Packets(ear), Is.LessThanOrEqualTo(AtMost(sw)), "all the kinds together: " + Packets(ear));
        }

        [Test]
        public void AFewSoundsASecondAreNeverDropped()
        {
            MockClientAPI ear = Ear(new Vector3(10, 10, 10));
            Run(root, "default { state_entry() { integer i; for (i = 0; i < 10; ++i) { llTriggerSound(\"boom\", 1.0); } } }");

            Assert.That(ear.TriggeredSounds.Count, Is.EqualTo(10));
        }

        [Test]
        public void ASecondObjectIsNotHeldBackByTheFirstOnesFlood()
        {
            MockClientAPI ear = Ear(new Vector3(10, 10, 10));
            Run(root, "default { state_entry() { integer i; for (i = 0; i < 5000; ++i) { llTriggerSound(\"boom\", 1.0); } } }");
            int afterFlood = ear.TriggeredSounds.Count;

            SceneObjectPart[] other = MakeKit();
            Run(other[0], "default { state_entry() { integer i; for (i = 0; i < 5; ++i) { llTriggerSound(\"boom\", 1.0); } } }");

            Assert.That(ear.TriggeredSounds.Count - afterFlood, Is.EqualTo(5), "the other object's five all arrive");
            Assert.That(ear.TriggeredSounds.Count(s => s.ObjectId == other[0].UUID), Is.EqualTo(5));
        }

        [Test]
        public void ADroppedSoundIsCountedInTheRegionsMetric()
        {
            Ear(new Vector3(10, 10, 10));
            long before = World.StatsReporter.Measurements.SoundDropped;
            Run(root, "default { state_entry() { integer i; for (i = 0; i < 2000; ++i) { llTriggerSound(\"boom\", 1.0); } } }");

            Assert.That(World.StatsReporter.Measurements.SoundDropped - before, Is.GreaterThan(1000));
        }
    }
}
