using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Avatars push avatars by mass (brief 79d stage 4, ADR physics/0008 item 7; the spike D4's numbers). The walker's shove brings the other avatar to the walker's speed and no faster, by at most
    /// the walker's grip mu_s m g over the move; a stander with a key down is braced and holds while that is within its static grip, one with no key down resists with its sliding grip mu_k m g, a
    /// ground-sitter is held. A heavier avatar moves a lighter one more easily and a lighter cannot move a heavier. Check 18: two avatars of the middle sliders at a walk push one along.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>A walker at x = 100 walks east into a stander at x = 102 for 4 s; returns how far the stander and the walker went.</summary>
        private (float stander, float walker, float top) WalkerPushesStander((float mass, float hip) walkerBody, (float mass, float hip) standerBody, bool run, bool standerSits = false, bool standerBraced = false)
        {
            JoltCharacter stander = AddAvatar(new Vector3(102f, 128f, Ground + StandingCentre + 0.3f), false, standerBody.mass, standerBody.hip);
            JoltCharacter walker = AddAvatar(new Vector3(100f, 128f, Ground + StandingCentre + 0.3f), false, walkerBody.mass, walkerBody.hip);
            Seconds(1.5f);
            stander.GroundSitHeld = standerSits;
            float s0 = Where(stander).X, w0 = Where(walker).X, top = 0f;
            walker.SetAlwaysRun = run;
            walker.Velocity = new Vector3(AvatarBody.WalkSpeed(walkerBody.hip, Hit79Gravity), 0f, 0f);
            // a braced stander has a key down that moves it nowhere (it walks at the walker: head on)
            if (standerBraced) stander.Velocity = new Vector3(-0.001f, 0f, 0f);
            for (int i = 0; i < (int)(4f / JoltScene.TIMESTEP_IN_SECONDS); i++)
            {
                Step(1);
                top = Math.Max(top, HorizontalSpeed(stander.Velocity));
            }

            return (Where(stander).X - s0, Where(walker).X - w0, top);
        }

        /// <summary>Check 18 holds: two avatars of the middle sliders at a walk push one along (2.79 m in 4 s), and faster at a run (5.07 m).</summary>
        [TestCase(false, 2.79f, 0.6f)]
        [TestCase(true, 5.07f, 0.9f)]
        public void AWalkerPushesAnAvatarOfTheSameMassAlong(bool run, float expected, float tolerance)
        {
            var r = WalkerPushesStander(MiddleBody, MiddleBody, run);

            Assert.That(r.stander, Is.EqualTo(expected).Within(tolerance));
            Assert.That(r.walker, Is.GreaterThan(r.stander - 0.5f), "the walker went with it");
        }

        private static (float mass, float hip) BodyNamed(string name)
        {
            return name == "light" ? LightBody : name == "heavy" ? HeavyBody : MiddleBody;
        }

        /// <summary>A heavier avatar moves a lighter one more easily and a lighter cannot move a heavier (spike D4: 4.82, 1.99, 3.42 m in 4 s and none).</summary>
        [TestCase("heavy", "light", 4.82f, 1.0f)]
        [TestCase("light", "light", 1.99f, 0.5f)]
        [TestCase("heavy", "heavy", 3.42f, 0.8f)]
        [TestCase("light", "heavy", 0f, 0.2f)]
        public void AHeavierAvatarMovesALighterOneMoreEasilyAndALighterCannotMoveAHeavier(string walker, string stander, float expected, float tolerance)
        {
            var r = WalkerPushesStander(BodyNamed(walker), BodyNamed(stander), false);

            Assert.That(r.stander, Is.EqualTo(expected).Within(tolerance));
        }

        /// <summary>A stander with a key down is braced: its static grip holds it against a walker of its own mass.</summary>
        [Test]
        public void AStanderWithAKeyDownIsBracedAndHolds()
        {
            var r = WalkerPushesStander(MiddleBody, MiddleBody, false, standerBraced: true);

            Assert.That(r.stander, Is.LessThan(0.2f), "grip against grip pushes no equal avatar");
        }

        /// <summary>A ground-sitter is held whatever walks into it, a heavier avatar or a run.</summary>
        [Test]
        public void AnAvatarSittingOnTheGroundIsNotPushedByAnAvatar()
        {
            var r = WalkerPushesStander(HeavyBody, LightBody, true, standerSits: true);

            Assert.That(r.stander, Is.LessThan(0.05f));
            Assert.That(r.top, Is.LessThan(0.05f), "and llGetVel of the sitter is zero");
        }
    }
}
