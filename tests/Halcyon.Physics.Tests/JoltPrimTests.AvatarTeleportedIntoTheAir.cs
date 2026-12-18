using System;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// A known limit, ADR physics/0008 note of 2026-12-18 (brief 123 item A9; present since 10.0.0, left for the avatar rebuild of 10.2): an avatar that stood on a slope and is put in the air by a position set (here 5 m away
    /// and 2.75 m up), or whose tilted prim is removed from under it, stays where it is, for as long as it is watched, with no update sent. The slope's hold takes gravity's step away, and an avatar with nothing to move makes no move,
    /// so the ground state of its last move is never refreshed. These tests pin what happens now; the flat control falls. When the avatar is rebuilt they are the cases to turn into guards (the avatar falls and lands).
    /// </summary>
    public partial class JoltPrimTests
    {
        private const string HangingAvatarLimit = "Characterisation of a known limit, ADR physics/0008 note of 2026-12-18: an avatar put in the air above a slope, or whose tilted ground is removed, hangs there (left for the 10.2 avatar rebuild)";

        [Test]
        [Explicit(HangingAvatarLimit)]
        public void AnAvatarPutInTheAirAfterStandingOnFlatGroundFalls()
        {
            JoltCharacter avatar = AvatarOnSlope(true, 0f);
            Seconds(2f);
            Vector3 put = new Vector3(110f, 128f, Ground + StandingCentre + 2.75f);
            avatar.Position = put;
            Seconds(3f);

            Assert.That(Where(avatar).Z, Is.EqualTo(Ground + StandingCentre).Within(0.05f), "the control: on the flat it falls onto the ground");
        }

        [TestCase(3f)]
        [TestCase(10f)]
        [Explicit(HangingAvatarLimit)]
        public void AnAvatarPutInTheAirAfterStandingOnAGroundSlopeHangsWhereItWasPut(float degrees)
        {
            JoltCharacter avatar = AvatarOnSlope(true, degrees);
            Seconds(2f);
            Assert.That(avatar.CollidingGround, Is.True, "the setup: it stands");

            float x = 110f;
            float ground = Ground + (float)Math.Tan(degrees * Math.PI / 180.0) * (x - 100f);
            Vector3 put = new Vector3(x, 128f, ground + StandingCentre + 2.75f);
            avatar.Position = put;
            Seconds(3f);

            Assert.That(Where(avatar).Z, Is.EqualTo(put.Z).Within(0.01f), "the limit: it stays where it was put (a fall would end near " + (ground + StandingCentre) + ")");
            Assert.That(avatar.CollidingGround, Is.True, "and is still taken for standing");
        }

        [TestCase(3f)]
        [TestCase(10f)]
        [Explicit(HangingAvatarLimit)]
        public void AnAvatarStandingOnATiltedPrimThatIsRemovedHangsWhereItStood(float degrees)
        {
            JoltPrim ramp = AddRamp(degrees);
            float rad = degrees * (float)Math.PI / 180f;
            JoltCharacter avatar = AddAvatar(new Vector3(103f + 6f * (float)Math.Cos(rad), 128f, Ground + 6f * (float)Math.Sin(rad) + StandingCentre + 0.4f));
            Seconds(3f);
            Assert.That(avatar.CollidingGround, Is.True, "the setup: it stands");
            float top = Where(avatar).Z;

            m_scene.RemovePrim(ramp);
            Step(1);
            Seconds(3f);

            Assert.That(Where(avatar).Z, Is.EqualTo(top).Within(0.01f), "the limit: it stays where it stood (a fall would end at " + (Ground + StandingCentre) + ")");
        }
    }
}
