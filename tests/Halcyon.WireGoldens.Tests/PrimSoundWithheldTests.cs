using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// ADR 0049 point 7: the object update of a prim carries a per-viewer "without its sound" flag, set by the scene when the viewer may not hear the wearer of an attachment with a looping sound. A prim sent with it
    /// has sound id zero, gain zero and radius zero (the way an update with no sound is written, so zero compression works); a prim sent without it carries the sound as before; and an update that
    /// replaces a queued one replaces its flag. Run on the real outgoing path with no socket (<see cref="PacketTap"/>).
    /// </summary>
    [TestFixture]
    public class PrimSoundWithheldTests
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private Halcyon.Region.Framework.Scenes.Scene m_scene;
        private PacketTap m_tap;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            Golden.UseTheProcessCulture();
            m_scene = SceneHelper.CreateScene(19303, 1000, 1000);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [SetUp]
        public void SetUp()
        {
            m_tap?.Dispose();
            m_tap = new PacketTap(m_scene, Ids.Id(1), Ids.Id(2));
            LLClientView view = m_tap.View;
            Type viewType = typeof(LLClientView);
            PacketTap.Set(view, "m_primUpdatesLock", new object());
            PacketTap.Set(view, "m_primFullUpdates", Activator.CreateInstance(
                viewType.GetField("m_primFullUpdates", Instance).FieldType,
                Activator.CreateInstance(viewType.GetNestedType("PrimUpdateComparer", BindingFlags.NonPublic), true)));
            PacketTap.Set(view, "m_primTerseUpdates", Activator.CreateInstance(viewType.GetField("m_primTerseUpdates", Instance).FieldType));
            PacketTap.Set(view, "_pastKills", Activator.CreateInstance(viewType.GetField("_pastKills", Instance).FieldType));
        }

        [TearDown]
        public void TearDown()
        {
            m_tap?.Dispose();
            m_tap = null;
        }

        private SceneObjectPart LoopingPart(uint localId, UUID sound)
        {
            SceneObjectPart part = SceneUtil.RandomSOP("looper " + localId, localId);
            part.Shape.PCode = (byte)PCode.Prim;
            part.RegionHandle = m_scene.RegionInfo.RegionHandle;
            SceneObjectGroup group = new SceneObjectGroup(part);
            typeof(SceneObjectGroup).GetField("m_scene", Instance).SetValue(group, m_scene);
            part.Sound = sound;
            part.SoundGain = 0.75f;
            part.SoundRadius = 12f;
            part.SoundOptions = (byte)SoundFlags.Loop;
            return part;
        }

        /// <summary>What the objects of the update packets that left are carrying as sound: (sound id, gain, radius, flags), by local id.</summary>
        private Dictionary<uint, (UUID Sound, float Gain, float Radius, byte Flags)> SentSounds(Action action)
        {
            Dictionary<uint, (UUID, float, float, byte)> seen = new Dictionary<uint, (UUID, float, float, byte)>();
            m_tap.Capture(action, packet =>
            {
                if (packet is ObjectUpdatePacket update)
                {
                    foreach (ObjectUpdatePacket.ObjectDataBlock block in update.ObjectData)
                        seen[block.ID] = (block.Sound, block.Gain, block.Radius, block.Flags);
                }
                return false;
            });
            return seen;
        }

        [Test]
        public void APrimSentWithoutItsSoundCarriesSoundIdGainAndRadiusOfZero()
        {
            UUID sound = UUID.Random();
            SceneObjectPart part = LoopingPart(7001, sound);

            var seen = SentSounds(() =>
            {
                m_tap.View.SendPrimitiveToClient(part, 0, Vector3.Zero, PrimUpdateFlags.FullUpdate | PrimUpdateFlags.WithoutSound);
                m_tap.View.FlushPrimUpdates();
            });

            Assert.That(seen[7001].Sound, Is.EqualTo(UUID.Zero));
            Assert.That(seen[7001].Gain, Is.EqualTo(0f));
            Assert.That(seen[7001].Radius, Is.EqualTo(0f));
        }

        [Test]
        public void APrimSentWithoutTheFlagCarriesItsSoundAsBefore()
        {
            UUID sound = UUID.Random();
            SceneObjectPart part = LoopingPart(7002, sound);

            var seen = SentSounds(() =>
            {
                m_tap.View.SendPrimitiveToClient(part, 0, Vector3.Zero, PrimUpdateFlags.FullUpdate);
                m_tap.View.FlushPrimUpdates();
            });

            Assert.That(seen[7002].Sound, Is.EqualTo(sound));
            Assert.That(seen[7002].Gain, Is.EqualTo(0.75f));
            Assert.That(seen[7002].Radius, Is.EqualTo(12f));
            Assert.That(seen[7002].Flags, Is.EqualTo((byte)SoundFlags.Loop));
        }

        [Test]
        public void TheFlagIsPerPrimAndAnUpdateThatReplacesAQueuedOneReplacesItsFlag()
        {
            UUID sound = UUID.Random();
            SceneObjectPart silenced = LoopingPart(7003, sound), heard = LoopingPart(7004, sound), changed = LoopingPart(7005, sound);

            var seen = SentSounds(() =>
            {
                m_tap.View.SendPrimitiveToClient(silenced, 0, Vector3.Zero, PrimUpdateFlags.FullUpdate | PrimUpdateFlags.WithoutSound);
                m_tap.View.SendPrimitiveToClient(heard, 0, Vector3.Zero, PrimUpdateFlags.FullUpdate);
                m_tap.View.SendPrimitiveToClient(changed, 0, Vector3.Zero, PrimUpdateFlags.FullUpdate | PrimUpdateFlags.WithoutSound);
                m_tap.View.SendPrimitiveToClient(changed, 0, Vector3.Zero, PrimUpdateFlags.FullUpdate);   // the listener may hear the wearer again before the queue was sent
                m_tap.View.FlushPrimUpdates();
            });

            Assert.That(seen[7003].Sound, Is.EqualTo(UUID.Zero));
            Assert.That(seen[7004].Sound, Is.EqualTo(sound));
            Assert.That(seen[7005].Sound, Is.EqualTo(sound), "the later update decides");
        }

        [Test]
        public void TheFullUpdateFlagsOfTheSceneNeverMeanWithoutSound()
        {
            Assert.That(PrimUpdateFlags.FullUpdate.HasFlag(PrimUpdateFlags.WithoutSound), Is.False, "FullUpdate and ForcedFullUpdate are the scene's words for \"everything changed\": a prim sent so carries its sound");
            Assert.That(PrimUpdateFlags.ForcedFullUpdate.HasFlag(PrimUpdateFlags.WithoutSound), Is.False);
            Assert.That(((uint)PrimUpdateFlags.WithoutSound & (uint)(PrimUpdateFlags.TerseUpdate | PrimUpdateFlags.Sound | PrimUpdateFlags.FindBest)), Is.EqualTo(0u));
        }
    }
}
