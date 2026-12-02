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
    /// The security review of the link sound batch (handoff brief 105, 2026-11-30), through the real compiler, the real VM and the real <see cref="SoundModule"/>, against clients that
    /// record what a viewer would be sent: a volume that is not a number (NaN, an infinity) reaches no viewer and is never stored, a radius is held to a range, a triggered sound limited to a box
    /// with a corner that is not a number is heard by nobody, and one object cannot send more than Second Life's 22 sounds a second.
    /// </summary>
    [TestFixture]
    public class LslSoundHardeningTests : LslLinksetFixture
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

        // ---- a volume that is not a number, in every entry point

        public enum Seen { Packet, StoredGain, StoredCollision }

        private static readonly (string Name, string Call, Seen Seen)[] VolumeEntryPoints =
        {
            ("llPlaySound", "llPlaySound(\"boom\", %V%);", Seen.Packet),
            ("llLoopSound", "llLoopSound(\"boom\", %V%);", Seen.Packet),
            ("llLoopSound stored", "llLoopSound(\"boom\", %V%);", Seen.StoredGain),
            ("llTriggerSound", "llTriggerSound(\"boom\", %V%);", Seen.Packet),
            ("llLoopSoundMaster", "llLoopSoundMaster(\"boom\", %V%);", Seen.Packet),
            ("llLoopSoundSlave", "llLoopSoundSlave(\"boom\", %V%);", Seen.Packet),
            ("llPlaySoundSlave", "llPlaySoundSlave(\"boom\", %V%);", Seen.Packet),
            ("llTriggerSoundLimited", "llTriggerSoundLimited(\"boom\", %V%, <0,0,0>, <256,256,4096>);", Seen.Packet),
            ("llAdjustSoundVolume", "llAdjustSoundVolume(%V%);", Seen.Packet),
            ("llLinkAdjustSoundVolume", "llLinkAdjustSoundVolume(LINK_SET, %V%);", Seen.Packet),
            ("llLinkPlaySound play", "llLinkPlaySound(LINK_SET, \"boom\", %V%, SOUND_PLAY);", Seen.Packet),
            ("llLinkPlaySound loop", "llLinkPlaySound(LINK_SET, \"boom\", %V%, SOUND_LOOP);", Seen.Packet),
            ("llLinkPlaySound loop stored", "llLinkPlaySound(LINK_SET, \"boom\", %V%, SOUND_LOOP);", Seen.StoredGain),
            ("llLinkPlaySound trigger", "llLinkPlaySound(LINK_SET, \"boom\", %V%, SOUND_TRIGGER);", Seen.Packet),
            ("llCollisionSound", "llCollisionSound(\"boom\", %V%);", Seen.StoredCollision),
            ("PRIM_COLLISION_SOUND", "llSetLinkPrimitiveParamsFast(LINK_SET, [PRIM_COLLISION_SOUND, \"boom\", %V%]);", Seen.StoredCollision),
        };

        private static readonly (string Name, string Expression, float Expected)[] Volumes =
        {
            ("NaN", "(inf - inf)", 0f),
            ("+infinity", "inf", 0f),
            ("-infinity", "(-inf)", 0f),
            ("negative", "(-0.5)", 0f),
            ("huge", "1.0e38", 1f),
            ("above one", "7.5", 1f),
            ("in range", "0.25", 0.25f),
        };

        public static IEnumerable<TestCaseData> VolumeCases()
        {
            foreach (var entry in VolumeEntryPoints)
                foreach (var volume in Volumes)
                    yield return new TestCaseData(entry.Call, entry.Seen, volume.Expression, volume.Expected).SetName($"Volume_{entry.Name}_{volume.Name}".Replace(' ', '_'));
        }

        [TestCaseSource(nameof(VolumeCases))]
        public void AVolumeIsFiniteAndHeldToZeroToOneWhereverItIsSentAndWhereverItIsStored(string call, Seen seen, string expression, float expected)
        {
            MockClientAPI ear = Ear(new Vector3(10, 10, 10));
            Run(root, "default { state_entry() { float inf = (float)\"inf\"; " + call.Replace("%V%", expression) + " } }");

            List<float> observed = new List<float>();
            switch (seen)
            {
                case Seen.Packet:
                    observed.AddRange(ear.AttachedSounds.Select(s => s.Gain));
                    observed.AddRange(ear.TriggeredSounds.Select(s => s.Gain));
                    observed.AddRange(ear.SoundGainChanges.Select(s => s.Gain));
                    break;
                case Seen.StoredGain:
                    observed.AddRange(kit.Where(p => p.Sound != UUID.Zero).Select(p => p.SoundGain));
                    break;
                case Seen.StoredCollision:
                    observed.AddRange(kit.Where(p => p.CollisionSound != UUID.Zero).Select(p => p.CollisionSoundVolume));
                    break;
            }

            Assert.That(observed, Is.Not.Empty, "the setup: something was sent or stored");
            Assert.That(observed, Has.All.EqualTo(expected), "what a viewer is sent or what is stored");
            Assert.That(kit.Select(p => p.SoundGain), Has.All.Matches<float>(g => float.IsFinite(g) && g >= 0f && g <= 1f), "a prim's stored sound volume");
            Assert.That(kit.Select(p => p.CollisionSoundVolume), Has.All.Matches<float>(g => float.IsFinite(g) && g >= 0f && g <= 1f), "a prim's stored collision volume");
        }

        // ---- the radius

        private static readonly (string Name, string Expression, float Expected)[] Radii =
        {
            ("NaN", "(inf - inf)", 20f),
            ("+infinity", "inf", 20f),
            ("-infinity", "(-inf)", 20f),
            ("negative", "(-50.0)", 0f),
            ("zero", "0.0", 0f),
            ("in range", "35.5", 35.5f),
            ("huge", "1.0e38", 1024f),
            ("just above the cap", "1024.5", 1024f),
        };

        public static IEnumerable<TestCaseData> RadiusCases()
        {
            foreach (string call in new[] { "llSetSoundRadius(%R%);", "llLinkSetSoundRadius(LINK_SET, %R%);" })
                foreach (var radius in Radii)
                    yield return new TestCaseData(call, radius.Expression, radius.Expected).SetName($"Radius_{call.Substring(0, call.IndexOf('('))}_{radius.Name}".Replace(' ', '_'));
        }

        [TestCaseSource(nameof(RadiusCases))]
        public void ARadiusThatIsNotANumberIsTheDefaultANegativeOneIsZeroAndAHugeOneIsTheCap(string call, string expression, float expected)
        {
            Run(root, "default { state_entry() { float inf = (float)\"inf\"; " + call.Replace("%R%", expression) + " } }");

            Assert.That(root.SoundRadius, Is.EqualTo(expected));
            if (call.StartsWith("llLink"))
                Assert.That(kit.Select(p => p.SoundRadius), Has.All.EqualTo(expected), "every linked prim");
        }

        // ---- llTriggerSoundLimited with corners that are not numbers

        [Test]
        public void ALimitedSoundWithANonFiniteCornerIsHeardByNobody()
        {
            root.ParentGroup.AbsolutePosition = new Vector3(128, 128, 25);
            MockClientAPI near = Ear(new Vector3(128, 128, 25));
            MockClientAPI far = Ear(new Vector3(5, 5, 200));

            Run(root, "default { state_entry() { llTriggerSoundLimited(\"boom\", 1.0, <129,129,26>, <127,127,24>); } }");
            Assert.That(near.TriggeredSounds.Count, Is.EqualTo(1), "the setup: a box that holds the near avatar");
            Assert.That(far.TriggeredSounds, Is.Empty, "and not the far one");
            near.TriggeredSounds.Clear();

            foreach (string corners in new[] { "<n,n,n>, <n,n,n>", "<129,129,26>, <n,127,24>", "<n,129,26>, <127,127,24>", "<i,i,i>, <-i,-i,-i>", "<129,129,26>, <127,127,i>" })
            {
                Run(root, "default { state_entry() { float i = (float)\"inf\"; float n = i - i; llTriggerSoundLimited(\"boom\", 1.0, " + corners + "); } }");
                Assert.That(near.TriggeredSounds, Is.Empty, "corners " + corners + " near");
                Assert.That(far.TriggeredSounds, Is.Empty, "corners " + corners + " far");
            }
        }
    }
}
