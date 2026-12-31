using System;
using System.Linq;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// ADR 0049 point 4: a kill drops the updates of the same local ids still waiting in the client's queues (prim full and terse updates, avatar terse updates), so nothing checked before the kill leaves after it, and a
    /// kill of several ids kills each of them (the block of each id carries its own id). Run on the real outgoing path with no socket (<see cref="PacketTap"/>).
    /// </summary>
    [TestFixture]
    public class KillDropsQueuedUpdatesTests
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private Halcyon.Region.Framework.Scenes.Scene m_scene;
        private PacketTap m_tap;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            Golden.UseTheProcessCulture();
            m_scene = SceneHelper.CreateScene(19302, 1000, 1000);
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
            PacketTap.Set(view, "m_pendingOverrides", Activator.CreateInstance(viewType.GetField("m_pendingOverrides", Instance).FieldType));
            PacketTap.Set(view, "m_pendingOverrideIds", Activator.CreateInstance(viewType.GetField("m_pendingOverrideIds", Instance).FieldType));
            PacketTap.Set(view, "m_avatarTerseUpdates", Activator.CreateInstance(
                viewType.GetField("m_avatarTerseUpdates", Instance).FieldType,
                Activator.CreateInstance(viewType.GetNestedType("AvatarUpdateComparer", BindingFlags.NonPublic), true)));
            PacketTap.Set(view, "m_avatarTerseUpdatesPerPacket", 5);
        }

        [TearDown]
        public void TearDown()
        {
            m_tap?.Dispose();
            m_tap = null;
        }

        private int Queued(string field)
        {
            object queue = typeof(LLClientView).GetField(field, Instance).GetValue(m_tap.View);
            return (int)queue.GetType().GetProperty("Count").GetValue(queue);
        }

        private void AvatarTerse(uint localId)
        {
            m_tap.View.SendAvatarTerseUpdate(m_scene.RegionInfo.RegionHandle, 65535, localId, new Vector3(128, 129, 30), Vector3.Zero, Vector3.Zero, Quaternion.Identity, Ids.Id((int)localId), Vector4.UnitW);
        }

        private static SceneObjectPart Part(uint localId)
        {
            SceneObjectPart part = SceneUtil.RandomSOP("part " + localId, localId);
            part.Shape.PCode = (byte)PCode.Prim;
            new SceneObjectGroup(part);
            return part;
        }

        [Test]
        public void AKillDropsTheQueuedAvatarTerseUpdatesOfItsIdsAndOnlyThose()
        {
            AvatarTerse(4001);
            AvatarTerse(4002);
            AvatarTerse(4003);

            m_tap.View.SendNonPermanentKillObjects(m_scene.RegionInfo.RegionHandle, new uint[] { 4001, 4003 });

            Assert.That(Queued("m_avatarTerseUpdates"), Is.EqualTo(1), "4002 stays");
        }

        [Test]
        public void AKillDropsTheQueuedPrimUpdatesOfItsIds()
        {
            SceneObjectPart one = Part(5001), two = Part(5002), three = Part(5003);
            m_tap.View.SendPrimitiveToClient(one, 0, Vector3.Zero, PrimUpdateFlags.FullUpdate);
            m_tap.View.SendPrimitiveToClient(two, 0, Vector3.Zero, PrimUpdateFlags.FullUpdate);
            m_tap.View.SendPrimTerseUpdate(one);
            m_tap.View.SendPrimTerseUpdate(three);
            Assert.That(Queued("m_primFullUpdates"), Is.EqualTo(2));
            Assert.That(Queued("m_primTerseUpdates"), Is.EqualTo(2));

            m_tap.View.SendNonPermanentKillObject(m_scene.RegionInfo.RegionHandle, 5001);

            Assert.That(Queued("m_primFullUpdates"), Is.EqualTo(1), "5002 stays");
            Assert.That(Queued("m_primTerseUpdates"), Is.EqualTo(1), "5003 stays");
        }

        [Test]
        public void ThePermanentKillDropsThemToo()
        {
            AvatarTerse(4001);
            SceneObjectPart one = Part(5001);
            m_tap.View.SendPrimTerseUpdate(one);

            m_tap.View.SendKillObjects(m_scene.RegionInfo.RegionHandle, new uint[] { 4001, 5001 });

            Assert.That(Queued("m_avatarTerseUpdates"), Is.EqualTo(0));
            Assert.That(Queued("m_primTerseUpdates"), Is.EqualTo(0));
        }

        [Test]
        public void NothingQueuedBeforeTheKillLeavesAfterIt()
        {
            AvatarTerse(4001);

            string sent = m_tap.Capture(() =>
            {
                m_tap.View.SendNonPermanentKillObjects(m_scene.RegionInfo.RegionHandle, new uint[] { 4001, 4002 });
                m_tap.View.FlushPrimUpdates();
            });

            Assert.That(sent, Does.Contain("KillObject"));
            Assert.That(sent, Does.Not.Contain("ImprovedTerseObjectUpdate"), "the avatar's terse update waiting in the queue was dropped by the kill");
        }

        [Test]
        public void AKillOfSeveralIdsIsSentTenToAMessage()
        {
            uint[] ids = Enumerable.Range(0, 23).Select(i => (uint)(6000 + i)).ToArray();

            string sent = m_tap.Capture(() => m_tap.View.SendNonPermanentKillObjects(m_scene.RegionInfo.RegionHandle, ids));

            Assert.That(Count(sent, "KillObject"), Is.EqualTo(3), "ten, ten and three");
        }

        private static int Count(string text, string what)
        {
            int count = 0;
            for (int at = text.IndexOf(what, StringComparison.Ordinal); at >= 0; at = text.IndexOf(what, at + what.Length, StringComparison.Ordinal))
                count++;
            return count;
        }
    }
}
