using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// A telehub's spawn points are stored as offsets from the telehub in the world frame. The viewer's telehub window draws a spawn point at
    /// <c>hub position + offset * hub rotation</c> (<c>LLFloaterTelehub</c>), so it is told <c>offset * conjugate(hub rotation)</c>, and a visitor lands at <c>hub position + offset</c>.
    /// </summary>
    [TestFixture]
    public class TelehubTests
    {
        private static readonly Quaternion QuarterTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(System.Math.PI / 2));

        private static void AssertSame(Vector3 actual, Vector3 expected)
        {
            Assert.That(Vector3.Distance(actual, expected), Is.LessThan(1e-4f), "expected " + expected + " but got " + actual);
        }

        [Test]
        public void ASpawnPointIsLandedAtTheTelehubPlusItsOffset()
        {
            Telehub hub = new Telehub { TelehubLoc = new Vector3(60f, 70f, 25f), TelehubRot = QuarterTurn };

            AssertSame(hub.SpawnRegionPosition(new Vector3(3f, -2f, 1f)), new Vector3(63f, 68f, 26f));
        }

        [Test]
        public void WithNoRotationTheViewerIsToldTheStoredOffset()
        {
            Telehub hub = new Telehub { TelehubLoc = new Vector3(60f, 70f, 25f), TelehubRot = Quaternion.Identity };

            AssertSame(hub.ViewerFrameOffset(new Vector3(3f, -2f, 1f)), new Vector3(3f, -2f, 1f));
        }

        [Test]
        public void AnAllZeroRotationIsNoRotation()
        {
            Telehub hub = new Telehub { TelehubLoc = new Vector3(60f, 70f, 25f), TelehubRot = new Quaternion(0f, 0f, 0f, 0f) };

            Assert.That(hub.EffectiveRotation, Is.EqualTo(Quaternion.Identity));
            AssertSame(hub.ViewerFrameOffset(new Vector3(3f, -2f, 1f)), new Vector3(3f, -2f, 1f));
        }

        [Test]
        public void ARotationThatIsSetIsKept()
        {
            Telehub hub = new Telehub { TelehubRot = QuarterTurn };

            Assert.That(hub.EffectiveRotation, Is.EqualTo(QuarterTurn));
        }

        [Test]
        public void ATelehubTurnedAQuarterAboutZIsToldTheOffsetTurnedBackAQuarter()
        {
            // The offset 1 m east in the world, from a hub turned 90 degrees anticlockwise: the viewer turns what it is given by +90 degrees (x, y -> -y, x),
            // so for it to land on 1 m east it must be given 1 m south.
            Telehub hub = new Telehub { TelehubLoc = new Vector3(100f, 100f, 30f), TelehubRot = QuarterTurn };

            AssertSame(hub.ViewerFrameOffset(new Vector3(1f, 0f, 0f)), new Vector3(0f, -1f, 0f));
            AssertSame(hub.ViewerFrameOffset(new Vector3(0f, 2f, 5f)), new Vector3(2f, 0f, 5f));
        }

        [Test]
        public void TheViewerDrawingFromElsewhereIsToldTheOffsetThatReachesTheLandingPlace()
        {
            // The telehub's object has been moved and turned since the telehub was connected: the viewer draws from where it is now.
            Telehub hub = new Telehub { TelehubLoc = new Vector3(100f, 100f, 30f), TelehubRot = Quaternion.Identity };
            Vector3 from = new Vector3(110f, 95f, 32f);
            Vector3 offset = new Vector3(5f, 0f, 1f);

            Vector3 told = hub.ViewerFrameOffset(offset, from, QuarterTurn);

            AssertSame(from + told * QuarterTurn, hub.SpawnRegionPosition(offset));
        }

        [Test]
        public void TheViewersOwnFormulaGivesBackTheRegionPosition()
        {
            Quaternion[] rotations = { Quaternion.Identity, QuarterTurn, Quaternion.CreateFromEulers(0.3f, -0.4f, 2.1f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)System.Math.PI) };
            Vector3[] offsets = { new Vector3(1f, 0f, 0f), new Vector3(-4f, 7.5f, 2f), new Vector3(0f, 0f, 0f) };
            foreach (Quaternion rotation in rotations)
            {
                Telehub hub = new Telehub { TelehubLoc = new Vector3(80f, 90f, 40f), TelehubRot = rotation };
                foreach (Vector3 offset in offsets)
                {
                    // LLFloaterTelehub: spawn_pos = hub_pos_region + (mSpawnPointPos[i] * hub_rot)
                    Vector3 drawn = hub.TelehubLoc + hub.ViewerFrameOffset(offset) * rotation;
                    AssertSame(drawn, hub.SpawnRegionPosition(offset));
                }
            }
        }
    }
}
