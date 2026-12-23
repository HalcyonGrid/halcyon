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
    /// The object update of a prim carries the prim's media version string (<c>x-mv:NNNNNNNNNN/agent</c>) in its <c>MediaURL</c> field. The region raises the version each time a face's media
    /// changes; a viewer that holds the prim compares the string with the one it has and, when it differs, fetches the prim's media again. A prim with no media sends the field empty.
    /// Run on the real outgoing path with no socket (<see cref="PacketTap"/>).
    /// </summary>
    [TestFixture]
    public class PrimMediaVersionTests
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private Halcyon.Region.Framework.Scenes.Scene m_scene;
        private PacketTap m_tap;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            Golden.UseTheProcessCulture();
            m_scene = SceneHelper.CreateScene(19304, 1000, 1000);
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

        private SceneObjectPart Part(uint localId, string mediaUrl)
        {
            SceneObjectPart part = SceneUtil.RandomSOP("media " + localId, localId);
            part.Shape.PCode = (byte)PCode.Prim;
            part.RegionHandle = m_scene.RegionInfo.RegionHandle;
            SceneObjectGroup group = new SceneObjectGroup(part);
            typeof(SceneObjectGroup).GetField("m_scene", Instance).SetValue(group, m_scene);
            part.MediaUrl = mediaUrl;
            return part;
        }

        /// <summary>The <c>MediaURL</c> field of each object in the update packets that left, by local id.</summary>
        private Dictionary<uint, byte[]> SentMediaUrls(SceneObjectPart part)
        {
            Dictionary<uint, byte[]> seen = new Dictionary<uint, byte[]>();
            m_tap.Capture(() =>
            {
                m_tap.View.SendPrimitiveToClient(part, 0, Vector3.Zero, PrimUpdateFlags.FullUpdate);
                m_tap.View.FlushPrimUpdates();
            }, packet =>
            {
                if (packet is ObjectUpdatePacket update)
                {
                    foreach (ObjectUpdatePacket.ObjectDataBlock block in update.ObjectData)
                        seen[block.ID] = block.MediaURL;
                }
                return false;
            });
            return seen;
        }

        [Test]
        public void APrimWithMediaCarriesItsMediaVersionString()
        {
            string version = "x-mv:0000000003/" + UUID.Random();
            var seen = SentMediaUrls(Part(7101, version));

            Assert.That(Utils.BytesToString(seen[7101]), Is.EqualTo(version), "a viewer fetches the prim's media again when this string changes");
            Assert.That(seen[7101][seen[7101].Length - 1], Is.EqualTo((byte)0), "a variable string field of the message ends with a null");
        }

        [Test]
        public void APrimWithNoMediaSendsTheFieldEmpty()
        {
            var seen = SentMediaUrls(Part(7102, null));

            Assert.That(seen[7102], Is.Empty, "an empty field is a prim with no media: the viewer drops any media it held for it");
        }

        [Test]
        public void EachChangeOfMediaSendsANewVersionString()
        {
            SceneObjectPart part = Part(7103, "x-mv:0000000000/" + UUID.Zero);
            var before = SentMediaUrls(part);
            part.MediaUrl = "x-mv:0000000001/" + Ids.Id(3);
            var after = SentMediaUrls(part);

            Assert.That(Utils.BytesToString(after[7103]), Is.Not.EqualTo(Utils.BytesToString(before[7103])));
            Assert.That(Utils.BytesToString(after[7103]), Is.EqualTo("x-mv:0000000001/" + Ids.Id(3)));
        }
    }
}
