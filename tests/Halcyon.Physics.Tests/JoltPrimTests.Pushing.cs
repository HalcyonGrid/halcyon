/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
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
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// What an avatar does to a physical prim it walks into: it moves the prim at about the avatar's
    /// own speed (a heavy prim hardly at all), and turns it only a little, by an off-centre hit.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>A walking avatar's speed, m/s (the viewer's default walk is 3.2).</summary>
        private const float WalkSpeed = 3.2f;

        private void RecreateScene()
        {
            m_scene.Dispose();
            CreateScene(new ConfigSource());
        }

        private JoltPrim AddPhysicalSphere(Vector3 position, float diameter, Material material)
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateSphere();
            Vector3 size = new Vector3(diameter, diameter, diameter);
            pbs.Scale = size;

            BulkShapeData data = new BulkShapeData
            {
                Pbs = pbs,
                Position = position,
                Rotation = Quaternion.Identity,
                Size = size,
                Material = material,
            };

            System.Threading.Tasks.Task<JoltPrim> add = System.Threading.Tasks.Task.Run(() => m_scene.AddPrimShape("ball", JoltScene.AddPrimShapeFlags.Physical, data));
            Assert.That(add.Wait(10000), Is.True, "AddPrimShape did not finish");
            return add.Result;
        }

        /// <summary>Material of the given density, with the friction of wood.</summary>
        private static Material OfDensity(float density)
        {
            return new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0.1f, density);
        }

        private struct PushResult
        {
            public float PeakSpeed;
            /// <summary>For a ball: the most, at any step, of the speed its spin gives its surface relative to its centre (spin times radius). A ball rolling at v has v.</summary>
            public float PeakSurfaceSpeed;
            public float PeakSpin;
            public Vector3 PeakSpinAxes;
            public float Moved;
            public float MovedAcross;
            public float Mass;
        }

        /// <summary>
        /// An avatar walks from (baseX, 128) along +X into a physical prim (a ball of 0.3 m, or a 1 m box)
        /// two metres on, and goes on for 2.3 s. What the prim did is recorded. The avatar's moves and the physics steps
        /// are not in step, and what a walk does can depend a little on where they start, so <paramref name="phase"/> steps
        /// the scene that many times first. The tests run each of four.
        /// </summary>
        private PushResult WalkIntoPrim(bool ball, float density, float speed, float sideways = 0f, float baseX = 100f, float ballSize = 0.3f, int phase = 0)
        {
            Step(phase);
            float size = ball ? ballSize : 1f;
            Vector3 start = new Vector3(baseX + 2f, 128f + sideways, Ground + size / 2f);
            JoltPrim prim = ball
                ? AddPhysicalSphere(start, size, OfDensity(density))
                : AddPhysicalBox(start, new Vector3(size, size, size), OfDensity(density));
            // A ball lighter than the air (a gram at 0.6 m across is 0.009 kg/m^3: a soap bubble) would float up at 140 g under the air model's buoyancy, which is not what these tests ask about: a scripted
            // buoyancy (here a hair above none) is the object's whole buoyancy and leaves it its weight, as llSetBuoyancy does; the air's drag still acts.
            if (density < 2f) prim.Buoyancy = 1e-6f;
            JoltCharacter avatar = AddStandingAvatar(baseX, 128f);

            PushResult result = new PushResult { Mass = prim.Mass };
            avatar.Velocity = new Vector3(speed, 0f, 0f);
            for (int i = 0; i < 150; i++)
            {
                Step(1);
                Vector3 spin = Vector3.Zero;
                Vector3 velocity = Vector3.Zero;
                RunSync(scene =>
                {
                    spin = prim.BodyAngularVelocity;
                    velocity = prim.BodyLinearVelocity;
                });

                result.PeakSpeed = Math.Max(result.PeakSpeed, velocity.Length());
                result.PeakSurfaceSpeed = Math.Max(result.PeakSurfaceSpeed, spin.Length() * size / 2f);
                if (spin.Length() > result.PeakSpin)
                {
                    result.PeakSpin = spin.Length();
                    result.PeakSpinAxes = spin;
                }
            }

            Vector3 end = PositionOf(prim);
            result.Moved = end.X - start.X;
            result.MovedAcross = end.Y - start.Y;
            return result;
        }

        [Test]
        public void AnAvatarWalkingIntoALightBallMovesItAtAboutWalkingSpeed([Values(0, 1, 2, 3)] int phase)
        {
            // A beach ball, 0.6 m across and 2 kg: too big to be stepped onto.
            PushResult result = WalkIntoPrim(ball: true, density: 20f, speed: WalkSpeed, ballSize: 0.6f, phase: phase);

            Assert.That(result.PeakSpeed, Is.GreaterThan(0.8f * WalkSpeed), "it was moved");
            Assert.That(result.PeakSpeed, Is.LessThan(1.25f * WalkSpeed), "not launched: the speed the avatar walks at, not twice it");
            Assert.That(result.Moved, Is.GreaterThan(0.5f), "and it went along in front of the avatar (the avatar may walk over it instead, as it steps onto stairs)");

            // A ball shoved along the ground rolls: 3.2 m/s on a 0.3 m radius is 10.7 rad/s. Anything
            // far above that is a spin the shove put in.
            Assert.That(result.PeakSpin, Is.LessThan(1.2f * result.PeakSpeed / 0.3f), "it rolls, it is not spun hard");
        }

        /// <summary>The most a pushed ball's centre may move at, and its surface (from its spin) relative to the centre, as multiples of the avatar's own speed: see ADR physics/0005.</summary>
        private const float PushSpeedBound = 1.5f;

        [Test]
        public void NothingASwiftAvatarPushesIsGivenMoreThanOnePointFiveTimesItsSpeed(
            [Values(0.001f, 0.01f, 0.05f, 0.28f, 1f)] float kilograms,
            [Values(WalkSpeed, 2f * WalkSpeed)] float speed,
            [Values(0, 1, 2, 3)] int phase)
        {
            // A ball of 0.6 m from a gram to a kilo. What launched a gram ball at 38 m/s (and a 10 g one at 10) was
            // not the shove but the avatar's weight: the avatar stepping onto the ball pressed it down with an impulse
            // of its own weight (1.3 N s) whatever the ball's mass, a gram ball was driven into the ground at over a
            // thousand m/s and came out of it. The lever's spin, about 0.6 v / R at most, is bounded by the geometry
            // and is checked here too.
            const float Diameter = 0.6f;
            float volume = (float)(Math.PI / 6.0 * Diameter * Diameter * Diameter);
            PushResult result = WalkIntoPrim(ball: true, density: kilograms / volume, speed: speed, ballSize: Diameter, phase: phase);

            Assert.That(result.Mass, Is.EqualTo(kilograms).Within(2).Percent);
            string what = "a ball of " + kilograms + " kg: linear " + result.PeakSpeed + " m/s, spin " + result.PeakSpin + " rad/s";
            Assert.That(result.PeakSpeed, Is.LessThan(PushSpeedBound * speed), what);

            // A ball that rolls at the avatar's speed turns at v / R: its surface moves at v relative to its centre
            // (2 v relative to the world at the top, which is not a speed anything was given).
            Assert.That(result.PeakSurfaceSpeed, Is.LessThan(PushSpeedBound * speed), what);
        }

        [Test]
        public void AnAvatarWalkingIntoASmallBallNeverLaunchesIt([Values(0, 1, 2, 3)] int phase)
        {
            // A 0.3 m ball may be rolled along, or walked over, as stairs are. It is never thrown.
            PushResult result = WalkIntoPrim(ball: true, density: 20f, speed: WalkSpeed, ballSize: 0.3f, phase: phase);

            Assert.That(result.PeakSpeed, Is.LessThan(1.25f * WalkSpeed));
            Assert.That(result.PeakSpin, Is.LessThan(1.5f * WalkSpeed / 0.15f), "no faster than it rolls at the avatar's speed");
            Assert.That(result.Moved, Is.GreaterThan(0.05f), "touched and moved on, rolled along or stepped over (how far depends on where the avatar's moves fall against the steps)");
        }

        [Test]
        public void AnAvatarGrazingASmallBallAtTheSideDoesNotPressItIntoTheGround([Values(0.14f, 0.17f, 0.19f)] float centreDistance, [Values(0, 1)] int phase)
        {
            // The engine's controller counts a body it touches near its foot as stood on and adds its own weight to it. Given the
            // weight of an avatar it pressed a ball it brushed past into the ground at 6 to 26 m/s, and the ball came out of
            // it spinning at the engine's limit (28 rad/s); CONTROLLER_MASS is a token one, and the avatar's weight is KickOrRideOnPrim's.
            // The ball is touched at the side only (the avatar is 0.2 m in radius, and walks past with the ball's side 0.2 m from its axis, or a little in).
            Step(phase);
            JoltCharacter avatar = AddStandingAvatar(100f, 128f);
            const float BallSize = 0.3f;
            JoltPrim ball = AddPhysicalSphere(new Vector3(103f, 128f + centreDistance + BallSize / 2f, Ground + BallSize / 2f), BallSize, OfDensity(20f));
            Seconds(0.5f);

            avatar.Velocity = new Vector3(WalkSpeed, 0f, 0f);
            float peakSpeed = 0f, peakDown = 0f;
            for (int i = 0; i < 150; i++)
            {
                Step(1);
                Vector3 v = Vector3.Zero;
                RunSync(scene => v = ball.BodyLinearVelocity);
                peakSpeed = Math.Max(peakSpeed, v.Length());
                peakDown = Math.Min(peakDown, v.Z);
            }

            Assert.That(peakDown, Is.GreaterThan(-2f), "not pressed into the ground (the engine's controller with an avatar's weight: 6 to 26 m/s)");
            Assert.That(peakSpeed, Is.LessThan(1.25f * WalkSpeed), "and not thrown by it afterwards");
        }

        [Test]
        public void AnAvatarRunningIntoALightBoxMovesItAtAboutRunningSpeedWithoutSpinningIt([Values(0, 1, 2, 3)] int phase)
        {
            PushResult result = WalkIntoPrim(ball: false, density: 20f, speed: 2f * WalkSpeed, phase: phase);

            Assert.That(result.PeakSpeed, Is.GreaterThan(0.8f * 2f * WalkSpeed));
            Assert.That(result.PeakSpeed, Is.LessThan(1.15f * 2f * WalkSpeed), "not launched");
            Assert.That(result.PeakSpin, Is.LessThan(0.5f), "a hit through the middle does not turn a box");
        }

        [Test]
        public void APushNeverGivesABoxMoreThanTheAvatarsOwnSpeed([Values(20f, 100f, 300f)] float density, [Values(0, 1, 2, 3)] int phase)
        {
            PushResult result = WalkIntoPrim(ball: false, density: density, speed: WalkSpeed, phase: phase);

            Assert.That(result.PeakSpeed, Is.LessThan(1.1f * WalkSpeed), "a box of " + result.Mass + " kg");
            Assert.That(result.PeakSpin, Is.LessThan(0.5f));
        }

        [Test]
        public void AnAvatarWalkingIntoAHeavyCrateBarelyMovesIt([Values(0, 1, 2, 3)] int phase)
        {
            // A cubic metre of a tonne a cubic metre. An avatar's shove is about 1.6 kN at a walk; friction holds a tonne to the ground.
            PushResult result = WalkIntoPrim(ball: false, density: 1000f, speed: WalkSpeed, phase: phase);

            Assert.That(result.Mass, Is.EqualTo(1000f).Within(1).Percent);
            Assert.That(result.Moved, Is.LessThan(0.1f), "barely moved");
            Assert.That(result.PeakSpeed, Is.LessThan(0.2f));
            Assert.That(result.PeakSpin, Is.LessThan(0.1f), "and not turned");
        }

        [Test]
        public void ARunIntoAHeavyCrateDoesNotShiftItFarEither([Values(0, 1, 2, 3)] int phase)
        {
            PushResult result = WalkIntoPrim(ball: false, density: 1000f, speed: 2f * WalkSpeed, phase: phase);

            Assert.That(result.Moved, Is.LessThan(0.2f));
            Assert.That(result.PeakSpeed, Is.LessThan(0.5f));
            Assert.That(result.PeakSpin, Is.LessThan(0.2f));
        }

        [Test]
        public void ADeadCentreShoveGoesStraightAndAnOffCentreOneTurnsItALittle()
        {
            PushResult centre = WalkIntoPrim(ball: false, density: 20f, speed: WalkSpeed);
            Assert.That(Math.Abs(centre.MovedAcross), Is.LessThan(0.05f), "straight on");
            Assert.That(centre.PeakSpin, Is.LessThan(0.5f));

            // The avatar's capsule is 0.4 m wide and the box 1 m: the box is 0.4 m to the avatar's left of
            // its own middle, so the avatar hits its right-hand edge area.
            RecreateScene();
            PushResult edge = WalkIntoPrim(ball: false, density: 20f, speed: WalkSpeed, sideways: 0.4f);

            Assert.That(edge.PeakSpin, Is.GreaterThan(0.03f), "the box was turned (by a shove the foot's grip limits: a smaller spin than the old rule's 0.2)");
            Assert.That(edge.PeakSpin, Is.LessThan(3f), "a little: well under a turn in two seconds");
            Assert.That(edge.PeakSpinAxes.Z, Is.GreaterThan(0f), "the avatar hit the box's -Y side, so its -Y side is pushed back and it swings anticlockwise seen from above");
            Assert.That(Math.Abs(edge.PeakSpinAxes.X) + Math.Abs(edge.PeakSpinAxes.Y), Is.LessThan(0.1f), "about the vertical only: it is not tipped");
        }

        [Test]
        public void AShoveDoesNotDependOnWhereInTheWorldItHappens()
        {
            // The point the force acts at was passed in the world's frame where the prim expected its own, so
            // the spin grew with the distance from the region's corner.
            PushResult near = WalkIntoPrim(ball: false, density: 20f, speed: WalkSpeed, sideways: 0.25f, baseX: 20f);
            RecreateScene();
            PushResult far = WalkIntoPrim(ball: false, density: 20f, speed: WalkSpeed, sideways: 0.25f, baseX: 200f);

            Assert.That(far.PeakSpin, Is.EqualTo(near.PeakSpin).Within(0.3f));
            Assert.That(far.PeakSpeed, Is.EqualTo(near.PeakSpeed).Within(0.3f));
            Assert.That(far.PeakSpin, Is.LessThan(3f));
        }

        [Test]
        public void ATurnedBoxIsShovedAtTheSamePointInTheWorld()
        {
            // The same off-centre push on a box turned a quarter turn: the world's frame is what matters, not the box's.
            JoltPrim box = AddBox(new Vector3(102f, 128.4f, Ground + 0.5f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.Physical,
                OfDensity(20f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(Math.PI / 2)));
            JoltCharacter avatar = AddStandingAvatar(100f, 128f);
            avatar.Velocity = new Vector3(WalkSpeed, 0f, 0f);

            float peakSpinZ = 0f;
            for (int i = 0; i < 100; i++)
            {
                Step(1);
                Vector3 spin = Vector3.Zero;
                RunSync(scene => spin = box.BodyAngularVelocity);
                if (Math.Abs(spin.Z) > Math.Abs(peakSpinZ)) peakSpinZ = spin.Z;
            }

            Assert.That(peakSpinZ, Is.GreaterThan(0.03f), "turned the same way as the unturned box");
            Assert.That(peakSpinZ, Is.LessThan(3f));
        }
    }
}
