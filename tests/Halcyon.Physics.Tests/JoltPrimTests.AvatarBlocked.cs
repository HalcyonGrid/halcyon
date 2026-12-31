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
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// What the region reports about an avatar that keeps pushing against something. A viewer
    /// walks its copy of an avatar on the last velocity it was told, between updates, so a
    /// commanded velocity reported through a wall makes the viewer run into it and snap back
    /// (rubber-banding); the velocity that is reported must be the one the avatar achieves.
    /// </summary>
    public partial class JoltPrimTests
    {
        private sealed class Sample
        {
            public float T;
            public Vector3 Position, Velocity;
            public bool Terse, Colliding, Ground, Flying;
        }

        /// <summary>
        /// Steps one frame at a time for the given time, recording what the terse update would
        /// carry (the avatar's position and velocity, as the scene presence reads them from the
        /// physics actor) and whether one was requested in that frame.
        /// </summary>
        private List<Sample> Record(JoltCharacter avatar, float seconds)
        {
            List<Sample> samples = new List<Sample>();
            int terse = 0;
            PhysicsActor.RequestTerseUpdate handler = () => terse++;
            avatar.OnRequestTerseUpdate += handler;
            try
            {
                int frames = (int)Math.Ceiling(seconds / JoltScene.TIMESTEP_IN_SECONDS);
                for (int i = 0; i < frames; i++)
                {
                    terse = 0;
                    Step(1);
                    Vector3 p = Vector3.Zero, v = Vector3.Zero;
                    bool colliding = false, ground = false, flying = false;
                    RunSync(scene =>
                    {
                        avatar.GatherTerseUpdate(out p, out _, out v, out _, out _);
                        colliding = avatar.IsColliding;
                        ground = avatar.CollidingGround;
                        flying = avatar.Flying;
                    });
                    samples.Add(new Sample { T = (i + 1) * JoltScene.TIMESTEP_IN_SECONDS, Position = p, Velocity = v, Terse = terse > 0, Colliding = colliding, Ground = ground, Flying = flying });
                }
            }
            finally
            {
                avatar.OnRequestTerseUpdate -= handler;
            }

            return samples;
        }

        /// <summary>What the last part of a recording looked like.</summary>
        private sealed class Settled
        {
            public float MaxSpeed, PositionSpan;
            public int TerseFrames, FlagChanges;
        }

        private static Settled Tail(List<Sample> samples, float seconds)
        {
            List<Sample> tail = samples.Where(x => x.T > samples.Last().T - seconds).ToList();
            Settled result = new Settled { MaxSpeed = tail.Max(x => x.Velocity.Length()) };
            result.PositionSpan = Math.Max(
                tail.Max(x => x.Position.X) - tail.Min(x => x.Position.X),
                Math.Max(tail.Max(x => x.Position.Y) - tail.Min(x => x.Position.Y), tail.Max(x => x.Position.Z) - tail.Min(x => x.Position.Z)));
            result.TerseFrames = tail.Count(x => x.Terse);
            for (int i = 1; i < tail.Count; i++)
            {
                if (tail[i].Ground != tail[i - 1].Ground || tail[i].Flying != tail[i - 1].Flying || tail[i].Colliding != tail[i - 1].Colliding)
                    result.FlagChanges++;
            }

            return result;
        }

        /// <summary>
        /// The velocity the avatar really moved at over a window of frames (the controller moves on
        /// every other frame, so one frame's displacement is not a rate).
        /// </summary>
        private static Vector3 AchievedVelocity(List<Sample> samples, int from, int frames)
        {
            Vector3 d = samples[from + frames].Position - samples[from].Position;
            return d / (samples[from + frames].T - samples[from].T);
        }

        /// <summary>What the simulator commands for a walk: 0.03 * 128 m/s; a run doubles it.</summary>
        private const float WalkInput = 3.84f;

        /// <summary>A viewer holds the key: the avatar runs (double a walk's velocity) or walks for the given time.</summary>
        private List<Sample> RunInto(Vector3 start, Vector3 direction, float seconds, bool run = true)
        {
            JoltCharacter avatar = AddStandingAvatar(start.X, start.Y);
            avatar.SetAlwaysRun = run;
            avatar.Velocity = Vector3.Normalize(direction) * WalkInput;
            return Record(avatar, seconds);
        }

        private void AddWallFacingWest(float faceX)
        {
            AddBox(new Vector3(faceX + 0.25f, 128f, Ground + 2f), new Vector3(0.5f, 100f, 4f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
        }

        [Test]
        public void ARunIntoAWallReportsZeroVelocityOnceBlockedNotTheCommandedOne([Values(false, true)] bool run)
        {
            AddWallFacingWest(104f);
            List<Sample> samples = RunInto(new Vector3(100f, 128f, 0f), Vector3.UnitX, 3f, run);

            Settled settled = Tail(samples, 1.5f);
            Assert.That(samples.Last().Position.X, Is.EqualTo(104f - 0.2f).Within(0.05f), "against the wall");
            Assert.That(settled.PositionSpan, Is.LessThan(0.001f), "does not jitter against the wall");

            // The viewer walks its copy of the avatar on this velocity: it must not be the commanded 7.7 m/s.
            Assert.That(settled.MaxSpeed, Is.LessThan(0.05f), "the achieved velocity, zero, is reported");
            Assert.That(settled.TerseFrames, Is.EqualTo(0), "nothing changes, so nothing is sent");
            Assert.That(settled.FlagChanges, Is.EqualTo(0), "no flicker between on the ground and not");
            Assert.That(samples.Last().Ground, Is.True);
            Assert.That(samples.Last().Flying, Is.False);
        }

        [Test]
        public void TheReportedVelocityIsWhatTheAvatarReallyDoes([Values(false, true)] bool run)
        {
            AddWallFacingWest(104f);
            List<Sample> samples = RunInto(new Vector3(100f, 128f, 0f), Vector3.UnitX, 3f, run);

            // Over each 0.12 s the reported velocity matches the movement within the ramp's own change in that
            // time: in the ramp up, at speed, and as it reaches the wall.
            for (int i = 4; i + 8 < samples.Count; i += 8)
            {
                Vector3 achieved = AchievedVelocity(samples, i, 8);
                Vector3 reportedHere = samples[i].Velocity;
                Vector3 reportedThere = samples[i + 8].Velocity;
                float low = Math.Min(reportedHere.X, reportedThere.X) - 0.5f;
                float high = Math.Max(reportedHere.X, reportedThere.X) + 0.5f;
                Assert.That(achieved.X, Is.InRange(low, high), "at t=" + samples[i].T + " reported " + reportedHere + " then " + reportedThere + ", moved at " + achieved);
            }

            // From a few frames after it reached the wall on, zero.
            int hit = samples.FindIndex(x => x.Position.X > 103.7f);
            Assert.That(hit, Is.GreaterThan(0));
            Assert.That(samples.Skip(hit + 4).All(x => x.Velocity.Length() < 0.05f), Is.True, "zero from just after the hit on");
        }

        [Test]
        public void ARunIntoAWallSendsAnUpdateWithZeroVelocityWithinAFewFramesOfStopping([Values(false, true)] bool run)
        {
            AddWallFacingWest(104f);
            List<Sample> samples = RunInto(new Vector3(100f, 128f, 0f), Vector3.UnitX, 3f, run);

            int stopped = samples.FindIndex(x => x.Position.X > 103.7f);
            Assert.That(stopped, Is.GreaterThan(0));
            int firstZero = samples.FindIndex(stopped, x => x.Velocity.Length() < 0.05f);
            Assert.That(firstZero, Is.GreaterThan(0), "the velocity became zero");
            Assert.That(firstZero - stopped, Is.LessThanOrEqualTo(4), "within about 60 ms of reaching the wall the reported velocity is zero");
            Assert.That(samples.Skip(stopped).Take(firstZero - stopped + 1).Any(x => x.Terse), Is.True, "and an update was requested then, not at some later heartbeat");
        }

        [Test]
        public void ARunIntoAHeavyCrateStandsStillWithZeroVelocity()
        {
            AddPhysicalBox(new Vector3(103f, 128f, Ground + 0.5f), new Vector3(1f, 1f, 1f), OfDensity(1000f));   // a heavy crate: a tonne
            List<Sample> samples = RunInto(new Vector3(100f, 128f, 0f), Vector3.UnitX, 4f, false);

            Settled settled = Tail(samples, 2f);
            Assert.That(settled.PositionSpan, Is.LessThan(0.001f));
            Assert.That(settled.MaxSpeed, Is.LessThan(0.05f));
            Assert.That(settled.TerseFrames, Is.EqualTo(0));
            Assert.That(settled.FlagChanges, Is.EqualTo(0));
        }

        [Test]
        public void ARunIntoALightBoxReportsTheSpeedItPushesAtNotTheCommandedOne()
        {
            AddPhysicalBox(new Vector3(103f, 128f, Ground + 0.15f), new Vector3(0.3f, 0.3f, 0.3f), OfDensity(300f));
            List<Sample> samples = RunInto(new Vector3(100f, 128f, 0f), Vector3.UnitX, 3f, true);

            // A box is pushed along at about the avatar's speed; whatever speed the avatar has is what is reported.
            int from = samples.Count - 90;
            Vector3 achieved = AchievedVelocity(samples, from, 60);
            Assert.That(samples[from + 30].Velocity.X, Is.EqualTo(achieved.X).Within(0.8f), "what is reported is what it did");
            Assert.That(Tail(samples, 1f).FlagChanges, Is.EqualTo(0));
        }

        /// <summary>
        /// A run into a wall at 45 degrees slides along it. The slide is south: sliding north along a wall facing west, the avatar's contact with the land, whose cells are split from south-west to
        /// north-east, sends a few updates for float noise (a known limit of 10.1, in the release notes, until the avatar is rebuilt); sliding south it does not.
        /// </summary>
        [Test]
        public void ARunIntoAWallAtAnAngleReportsTheSlideAlongItAndTheSlideIsSteady([Values(false, true)] bool run)
        {
            AddWallFacingWest(104f);
            List<Sample> samples = RunInto(new Vector3(100f, 128f, 0f), new Vector3(1f, -1f, 0f), 3f, run);

            // It slides along the wall (south) and does not go into it.
            Settled settled = Tail(samples, 1f);
            Vector3 achieved = AchievedVelocity(samples, samples.Count - 60, 45);
            Vector3 reported = samples[samples.Count - 30].Velocity;
            Assert.That(achieved.Y, Is.LessThan(-2f), "slides along the wall");
            Assert.That(Math.Abs(achieved.X), Is.LessThan(0.2f), "and does not go into it");
            Assert.That(reported.X, Is.EqualTo(0f).Within(0.1f), "the reported velocity has no part into the wall");
            Assert.That(reported.Y, Is.EqualTo(achieved.Y).Within(0.15f));

            // Steady: updates for noise in the last digits of a float would be a flood.
            Assert.That(settled.TerseFrames, Is.LessThanOrEqualTo(2), "no updates for float noise while sliding at a steady speed");
            Assert.That(settled.FlagChanges, Is.EqualTo(0));
        }

        [Test]
        public void ARunIntoACornerEndsStillWithZeroVelocity([Values(false, true)] bool run)
        {
            AddWallFacingWest(104f);
            AddBox(new Vector3(100f, 132.25f, Ground + 2f), new Vector3(20f, 0.5f, 4f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            List<Sample> samples = RunInto(new Vector3(100f, 128f, 0f), new Vector3(1f, 1f, 0f), 4f, run);

            Settled settled = Tail(samples, 1.5f);
            Assert.That(samples.Last().Position.X, Is.EqualTo(104f - 0.2f).Within(0.06f));
            Assert.That(samples.Last().Position.Y, Is.EqualTo(132f - 0.2f).Within(0.06f));
            Assert.That(settled.MaxSpeed, Is.LessThan(0.05f));
            Assert.That(settled.PositionSpan, Is.LessThan(0.001f));
            Assert.That(settled.TerseFrames, Is.EqualTo(0));
            Assert.That(settled.FlagChanges, Is.EqualTo(0));
        }

        [Test]
        public void AWalkHeadOnIntoAWallThatIsNotSquareToTheAxesStopsStillAndQuiet([Values(false, true)] bool run)
        {
            // A static wall turned 0.5 rad about the vertical, walked at along its normal.
            const float turn = 0.5f;
            Vector3 along = new Vector3((float)Math.Cos(turn), (float)Math.Sin(turn), 0f);
            AddBox(new Vector3(100f, 128f, Ground + 2f) + along * 4.25f, new Vector3(0.5f, 60f, 4f), JoltScene.AddPrimShapeFlags.FromSceneStartup, null,
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, turn));
            List<Sample> samples = RunInto(new Vector3(100f, 128f, 0f), along, 3f, run);

            Settled settled = Tail(samples, 1.5f);
            Assert.That(settled.MaxSpeed, Is.LessThan(0.05f));
            Assert.That(settled.PositionSpan, Is.LessThan(0.001f));
            Assert.That(settled.TerseFrames, Is.EqualTo(0));
            Assert.That(settled.FlagChanges, Is.EqualTo(0));
        }

        [Test]
        public void ARunThroughADoorwayAtAnAngleHasNoFlickerAndNoStreamOfUpdates()
        {
            // A 1.2 m gap in a wall at x = 104, approached at about 14 degrees.
            AddBox(new Vector3(104.25f, 128f - 0.6f - 10f, Ground + 2f), new Vector3(0.5f, 20f, 4f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            AddBox(new Vector3(104.25f, 128f + 0.6f + 10f, Ground + 2f), new Vector3(0.5f, 20f, 4f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            List<Sample> samples = RunInto(new Vector3(100f, 127.4f, 0f), new Vector3(1f, 0.25f, 0f), 2.5f);

            Assert.That(samples.Last().Position.X, Is.GreaterThan(106f), "through the gap");
            Assert.That(Tail(samples, 2.5f).FlagChanges, Is.EqualTo(0));
            Assert.That(samples.Count(x => x.Terse), Is.LessThan(20), "the updates are for the start and the touches of the doorframe, not a stream");
        }

        [Test]
        public void AFreeRunIsReportedAtExactlyTheCommandedVelocityAndSendsNothingAtASteadySpeed()
        {
            List<Sample> samples = RunInto(new Vector3(100f, 128f, 0f), Vector3.UnitX, 3f, true);

            Settled settled = Tail(samples, 2f);
            Assert.That(samples.Last().Velocity.X, Is.EqualTo(2f * WalkInput).Within(0.01f));
            Assert.That(Math.Abs(samples.Last().Velocity.Y) + Math.Abs(samples.Last().Velocity.Z), Is.LessThan(0.01f));
            Assert.That(settled.TerseFrames, Is.EqualTo(0));
            Assert.That(settled.FlagChanges, Is.EqualTo(0));
        }
    }
}
