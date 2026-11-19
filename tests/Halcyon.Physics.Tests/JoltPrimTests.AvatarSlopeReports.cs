/*
 * Copyright (c) InWorldz Halcyon Developers
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    public partial class JoltPrimTests
    {
        [Test]
        public void WalkingUpAndDownAGentleRampKeepsTheAvatarOnItsSurfaceWithoutFlickerOrJumps([Values(RampKind.Prim, RampKind.Mesh)] RampKind kind, [Values(0, 1)] int phase)
        {
            Slope slope = AddGentleRamp(kind);
            List<Sample> up = WalkOverSlope(slope, out List<Sample> down, phase);

            foreach (List<Sample> walk in new[] { up, down })
            {
                Assert.That(Tail(walk, 100f).FlagChanges, Is.EqualTo(0), "on the ground the whole way: no flicker between standing and falling");
                Assert.That(walk.All(x => !x.Flying), Is.True);

                // Its height above the surface under it, on the ramp: a step up at the foot is a centimetre or two.
                foreach (Sample s in walk.Where(x => x.Position.X > slope.FootX + 0.5f && x.Position.X < slope.TopX - 0.5f))
                {
                    float above = s.Position.Z - Ground - StandingCentre - slope.HeightAt(s.Position.X);
                    Assert.That(above, Is.InRange(-0.02f, 0.03f), "at x=" + s.Position.X);
                }

                // A smooth trace: no sample is a jump from the one before.
                for (int i = 1; i < walk.Count; i++)
                    Assert.That(Math.Abs(walk[i].Position.Z - walk[i - 1].Position.Z), Is.LessThan(0.03f), "at t=" + walk[i].T);
            }
        }

        [Test]
        public void TheRegionReportsTheVerticalSpeedOfAClimbSoAViewerFollowsTheRamp([Values(RampKind.Prim, RampKind.Mesh)] RampKind kind, [Values(0, 1)] int phase)
        {
            Slope slope = AddGentleRamp(kind);
            List<Sample> up = WalkOverSlope(slope, out List<Sample> down, phase);

            float climb = WalkInput * slope.Rise;
            foreach (Sample s in up.Where(x => x.Position.X > slope.FootX + 1f && x.Position.X < slope.TopX - 1f))
            {
                Assert.That(s.Velocity.X, Is.EqualTo(WalkInput).Within(0.05f));
                Assert.That(s.Velocity.Z, Is.EqualTo(climb).Within(0.03f), "up the ramp at x=" + s.Position.X);
            }

            foreach (Sample s in down.Where(x => x.T > 0.2f && x.Position.X > slope.FootX + 1f && x.Position.X < slope.TopX - 1f))
            {
                Assert.That(s.Velocity.X, Is.EqualTo(-WalkInput).Within(0.05f));
                Assert.That(s.Velocity.Z, Is.EqualTo(-climb).Within(0.03f), "down the ramp at x=" + s.Position.X);
            }

            // On the way it was not a stream of updates: the velocity is steady, so a viewer's guess holds.
            Assert.That(up.Skip(100).Count(x => x.Terse), Is.LessThanOrEqualTo(6), "updates on the way up after the foot, over about 2 s");
        }

        [Test]
        public void AViewerWalkingTheAvatarOnTheUpdatesItGetsStaysWithinAHandfulOfCentimetresOnARamp([Values(RampKind.Prim, RampKind.Mesh)] RampKind kind, [Values(0, 1)] int phase)
        {
            Slope slope = AddGentleRamp(kind);
            List<Sample> up = WalkOverSlope(slope, out List<Sample> down, phase);

            Assert.That(ViewerError(up), Is.LessThan(0.2f), "up");
            Assert.That(ViewerError(down), Is.LessThan(0.2f), "down");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AViewerWalkingTheAvatarOnTheUpdatesItGetsStaysCloseOnTheFlatAndAtAWall(bool run)
        {
            AddWallFacingWest(104f);
            List<Sample> samples = RunInto(new Vector3(100f, 128f, 0f), Vector3.UnitX, 3f, run);

            // The viewer carries on at the last velocity it was told: the error is how far from the avatar that puts it.
            Assert.That(ViewerError(samples), Is.LessThan(0.25f));
        }

        [Test]
        public void AnAvatarWalkingOffALedgeStopsReportingStandingWithinAFewTenthsOfASecond()
        {
            // The ground-contact grace for a slope's seams must not hide a real fall.
            AddBox(new Vector3(100f, 128f, Ground + 1f), new Vector3(8f, 8f, 2f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + 2f + StandingCentre + 0.2f));
            Seconds(1.5f);
            Assert.That(avatar.CollidingGround, Is.True, "standing on the box");

            avatar.Velocity = new Vector3(WalkInput, 0f, 0f);
            List<Sample> samples = Record(avatar, 2f);

            Sample off = samples.First(x => !x.Ground);
            Sample edge = samples.First(x => x.Position.X > 104.2f);
            Assert.That(off.T - edge.T, Is.LessThan(0.4f), "reports it is no longer on the ground");
            Assert.That(samples.Last().Position.Z, Is.LessThan(Ground + 2f), "it fell");
        }

        /// <summary>
        /// A viewer places an avatar by the last update it had, plus its velocity for the time since:
        /// the largest distance of that from where the avatar was, over a walk.
        /// </summary>
        private static float ViewerError(List<Sample> samples)
        {
            Sample last = samples[0];
            float worst = 0f;
            foreach (Sample s in samples)
            {
                if (s.Terse) last = s;
                Vector3 predicted = last.Position + last.Velocity * (s.T - last.T);
                worst = Math.Max(worst, Vector3.Distance(predicted, s.Position));
            }

            return worst;
        }
    }
}
