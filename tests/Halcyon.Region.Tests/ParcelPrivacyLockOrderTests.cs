using System.Reflection;
using System.Threading;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The lock order of ADR 0049's zone look: <b>nothing refreshes an avatar's privacy, or sweeps, while that avatar's position lock is held</b>. The look reads the land (it takes the land list's lock), and the prim recount
    /// holds the land list and reads a bot's position (the bot's position lock): a send under the position lock closes the circle. The Rotation setter sent a terse update (which looks at the zone) from inside its lock.
    /// </summary>
    [TestFixture]
    public class ParcelPrivacyLockOrderTests
    {
        private static readonly FieldInfo LandListField = typeof(LandManagementModule).GetField("m_landList", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo PosInfoField = typeof(EntityBase).GetField("m_posInfo", BindingFlags.NonPublic | BindingFlags.Instance);

        private static bool BlockedOnALock(Thread thread)
        {
            return SpinWait.SpinUntil(() => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0 || !thread.IsAlive, 5000);
        }

        private static PrivacyWorld.Avatar ABotBesideAClosedParcel(PrivacyWorld world, bool landChanged)
        {
            ILandObject parcel = world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar bot = world.AddAvatar(new Vector3(100f, 128f, 30f), "Bot");
            bot.Presence.IsBot = true;

            // the land changes (the epoch moves) and the bot's frame has not looked again yet: the next look reads the land
            if (landChanged)
                world.Scene.EventManager.TriggerLandObjectAdded(parcel);
            return bot;
        }

        [Test]
        public void TheRotationSetterDoesNotHoldThePositionLockWhileItLooksAtTheLand()
        {
            using PrivacyWorld world = new PrivacyWorld();
            PrivacyWorld.Avatar bot = ABotBesideAClosedParcel(world, landChanged: true);
            object landList = LandListField.GetValue(world.Land);
            object posInfo = PosInfoField.GetValue(bot.Presence);

            bool positionLockWasFree = false;
            Thread rotation = new Thread(() => bot.Presence.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1f)) { IsBackground = true };
            lock (landList)   // another thread is in the land list: the setter's look has to wait for it
            {
                rotation.Start();
                Assert.That(BlockedOnALock(rotation), Is.True, "setup: the setter waits for the land list");
                Thread.Sleep(100);

                Thread probe = new Thread(() =>
                {
                    if (Monitor.TryEnter(posInfo, 3000))
                    {
                        positionLockWasFree = true;
                        Monitor.Exit(posInfo);
                    }
                }) { IsBackground = true };
                probe.Start();
                probe.Join();
            }
            rotation.Join(5000);

            Assert.That(positionLockWasFree, Is.True, "the Rotation setter waits for the land list while it holds the avatar's position lock: the prim recount, which holds the land list and reads the position, would deadlock with it");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ABotRotationDoesNotDeadlockWithThePrimRecount(bool landChanged)
        {
            using PrivacyWorld world = new PrivacyWorld();
            PrivacyWorld.Avatar bot = ABotBesideAClosedParcel(world, landChanged);
            object landList = LandListField.GetValue(world.Land);

            ManualResetEventSlim recountHoldsLand = new ManualResetEventSlim();
            ManualResetEventSlim rotationStarted = new ManualResetEventSlim();
            Thread rotation = null;
            Thread recount = new Thread(() =>
            {
                lock (landList)   // where UpdateLandPrimCounts takes it, a moment early
                {
                    recountHoldsLand.Set();
                    rotationStarted.Wait(5000);
                    BlockedOnALock(rotation);   // the rotation is as far as it gets
                    Thread.Sleep(100);
                    world.Land.UpdateLandPrimCounts();   // reads the bot's position under the land list
                }
            }) { IsBackground = true };
            rotation = new Thread(() => bot.Presence.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1f)) { IsBackground = true };   // botSetRotation: the setter sends a terse update

            recount.Start();
            recountHoldsLand.Wait(5000);
            rotation.Start();
            rotationStarted.Set();

            bool done = recount.Join(10000) & rotation.Join(10000);
            Assert.That(done, Is.True, "the prim recount (the land list, then the bot's position lock) and a bot's rotation (the position lock, then the land list through the zone look) deadlock");
        }
    }
}
