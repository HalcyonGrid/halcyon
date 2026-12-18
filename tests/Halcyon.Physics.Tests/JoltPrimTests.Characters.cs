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
using System.Collections.Generic;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Avatars through the abstract API (brief 01, phase 6).
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>The simulator's default avatar height (ScenePresence); its width is always the 0.2 m minimum radius.</summary>
        private const float AvatarHeight = 1.56f;

        /// <summary>Where the centre of a standing avatar is above what it stands on.</summary>
        private const float StandingCentre = AvatarHeight / 2f;

        /// <summary>
        /// Platforms the tests move by hand, too heavy for the avatar's kicks to shift or tip them.
        /// </summary>
        private static readonly Material Heavy = new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0f, 1.0e6f);

        private JoltCharacter AddAvatar(Vector3 position, bool flying = false, float mass = 0f, float hipHeight = 0f)
        {
            // The simulator passes a size of (0, 0, height) and the mass of the sliders (0: the default appearance's).
            System.Threading.Tasks.Task<JoltCharacter> add = System.Threading.Tasks.Task.Run(
                () => m_scene.AddAvatar("Test Avatar", position, Quaternion.Identity, new Vector3(0f, 0f, AvatarHeight), flying, Vector3.Zero, mass, hipHeight));
            Assert.That(add.Wait(10000), Is.True, "AddAvatar did not finish");

            JoltCharacter avatar = add.Result;
            Assert.That(avatar, Is.InstanceOf<JoltCharacter>());
            avatar.LocalID = (uint)m_nextLocalId++;
            return avatar;
        }

        /// <summary>An avatar standing still on the ground at the given place, settled.</summary>
        private JoltCharacter AddStandingAvatar(float x, float y)
        {
            JoltCharacter avatar = AddAvatar(new Vector3(x, y, Ground + StandingCentre + 0.5f));
            Seconds(1.5f);
            return avatar;
        }

        private static Vector3 Where(JoltCharacter avatar)
        {
            return avatar.Position;
        }

        [Test]
        public void AnAvatarStandsOnTheTerrainAtItsHeight()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, Ground + 3f));
            Seconds(3f);

            Vector3 position = Where(avatar);
            Assert.That(position.Z, Is.EqualTo(Ground + StandingCentre).Within(0.03f), "the capsule's bottom rests on the ground");
            Assert.That(position.X, Is.EqualTo(128f).Within(0.001f));
            Assert.That(position.Y, Is.EqualTo(128f).Within(0.001f));
            Assert.That(avatar.CollidingGround, Is.True);
            Assert.That(avatar.Flying, Is.False);
            Assert.That(avatar.Velocity.Length(), Is.LessThan(0.05f), "standing still");
            Assert.That(avatar.CollisionPlane.Z, Is.EqualTo(1f).Within(0.001f), "the ground under it is flat");
            Assert.That(avatar.CollisionPlane.W, Is.EqualTo(Ground).Within(0.03f));
        }

        /// <summary>
        /// The physics character's mass is the avatar's mass from its sliders (brief 79b stage 1, ADR physics/0007 item 7: body mass index times the height squared), the one every other answer
        /// gives too; it replaces the capsule's 60 kg per cubic metre (about 10 kg) and the script's 94.43 kg a metre. An avatar not given one has the default appearance's.
        /// </summary>
        [Test]
        public void TheCharactersMassIsTheOneItIsGivenAndTheDefaultAppearancesWhenNone()
        {
            JoltCharacter given = AddAvatar(new Vector3(128f, 128f, Ground + 3f), mass: 82.5f);
            Assert.That(given.Mass, Is.EqualTo(82.5f));

            JoltCharacter none = AddAvatar(new Vector3(140f, 128f, Ground + 3f));
            Assert.That(none.Mass, Is.EqualTo(Halcyon.Framework.AvatarBody.DefaultMass));
            Assert.That(none.Mass, Is.InRange(40f, 90f), "a person's, not the capsule's 10 kg");
        }

        /// <summary>A shape changed in a session changes the mass at once: the weight, the push and llPushObject use the new one.</summary>
        [Test]
        public void TheCharactersMassCanChangeInASession()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, Ground + 3f), mass: 60f);
            avatar.Mass = 90f;
            Seconds(0.1f);
            Assert.That(avatar.Mass, Is.EqualTo(90f));
        }

        [Test]
        public void AnAvatarAddedInsideTheTerrainIsPushedOutOfIt()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(60f, 60f, Ground));

            Assert.That(Where(avatar).Z, Is.GreaterThanOrEqualTo(Ground + StandingCentre - 0.02f), "placed above the ground as it was added");

            Seconds(1f);
            Assert.That(Where(avatar).Z, Is.EqualTo(Ground + StandingCentre).Within(0.03f));
        }

        [Test]
        public void AnAvatarWalksAtItsTargetVelocity()
        {
            JoltCharacter avatar = AddStandingAvatar(100f, 128f);

            avatar.Velocity = new Vector3(2f, 0f, 0f);
            Seconds(3f);
            avatar.Velocity = Vector3.Zero;
            Seconds(0.5f);

            // 2 m/s for 3 s, less the 0.6 s ramp up to speed (0.6 m)
            Vector3 position = Where(avatar);
            Assert.That(position.X - 100f, Is.EqualTo(5.4f).Within(0.4f));
            Assert.That(position.Y, Is.EqualTo(128f).Within(0.01f));
            Assert.That(position.Z, Is.EqualTo(Ground + StandingCentre).Within(0.03f), "on the ground throughout");
            Assert.That(avatar.Velocity.Length(), Is.LessThan(0.05f), "stopped");

            // Running doubles the speed.
            avatar.SetAlwaysRun = true;
            avatar.Velocity = new Vector3(0f, 2f, 0f);
            Seconds(2f);
            Assert.That(Where(avatar).Y - 128f, Is.EqualTo(2f * 2f * 2f - 2f * 2f * 0.3f).Within(0.5f));
        }

        [Test]
        public void AnAvatarStopsAtAWall()
        {
            // A wall whose near face is at x = 104.
            AddBox(new Vector3(104.25f, 128f, Ground + 2f), new Vector3(0.5f, 10f, 4f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = AddStandingAvatar(100f, 128f);

            avatar.Velocity = new Vector3(2f, 0f, 0f);
            Seconds(4f);

            Vector3 position = Where(avatar);
            Assert.That(position.X, Is.EqualTo(104f - 0.2f).Within(0.05f), "against the wall, its radius away");
            Assert.That(position.Z, Is.EqualTo(Ground + StandingCentre).Within(0.03f), "did not climb it");
            Assert.That(avatar.IsColliding, Is.True);
        }

        [Test]
        public void AnAvatarClimbsASmallStep()
        {
            // A step 20 cm high from x = 102 to 106.
            AddBox(new Vector3(104f, 128f, Ground + 0.1f), new Vector3(4f, 10f, 0.2f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = AddStandingAvatar(100f, 128f);

            avatar.Velocity = new Vector3(1f, 0f, 0f);
            Seconds(4f);
            avatar.Velocity = Vector3.Zero;
            Seconds(0.5f);

            Vector3 position = Where(avatar);
            Assert.That(position.X, Is.GreaterThan(103f), "walked onto the step");
            Assert.That(position.X, Is.LessThan(106f));
            Assert.That(position.Z, Is.EqualTo(Ground + 0.2f + StandingCentre).Within(0.03f), "standing on it");
        }

        /// <summary>A ramp rising eastward from x = 103 at the given angle.</summary>
        private JoltPrim AddRamp(float degrees)
        {
            float angle = degrees * Utils.DEG_TO_RAD;
            const float length = 12f, thickness = 0.5f;

            // The top face's lower edge is on the ground at x = 103.
            Quaternion pitch = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -angle);
            Vector3 alongTop = new Vector3((float)Math.Cos(angle), 0f, (float)Math.Sin(angle));
            Vector3 up = new Vector3(-(float)Math.Sin(angle), 0f, (float)Math.Cos(angle));
            Vector3 centre = new Vector3(103f, 128f, Ground) + alongTop * (length / 2f) - up * (thickness / 2f);

            return AddBox(centre, new Vector3(length, 10f, thickness), JoltScene.AddPrimShapeFlags.FromSceneStartup, rotation: pitch);
        }

        [Test]
        public void AnAvatarWalksUpAWalkableSlope()
        {
            // The walkable limit has always been 65 degrees.
            AddRamp(45f);
            JoltCharacter avatar = AddStandingAvatar(101f, 128f);

            avatar.Velocity = new Vector3(1.5f, 0f, 0f);
            Seconds(4f);

            Vector3 position = Where(avatar);
            Assert.That(position.X, Is.GreaterThan(104.5f), "walked up the ramp");
            Assert.That(position.Z, Is.GreaterThan(Ground + StandingCentre + 1.5f), "and rose with it");
        }

        [Test]
        public void AnAvatarDoesNotClimbASlopeSteeperThanTheLimit()
        {
            AddRamp(75f);
            JoltCharacter avatar = AddStandingAvatar(101f, 128f);

            avatar.Velocity = new Vector3(1.5f, 0f, 0f);
            Seconds(4f);

            Vector3 position = Where(avatar);
            Assert.That(position.X, Is.LessThan(103.3f), "held at the foot of the slope");
            Assert.That(position.Z, Is.LessThan(Ground + StandingCentre + 0.5f), "no higher than a step");
        }

        [Test]
        public void AFlyingAvatarIgnoresGravity()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 90f, Ground + 10f), flying: true);
            Seconds(3f);

            Assert.That(Where(avatar).Z, Is.EqualTo(Ground + 10f).Within(0.001f), "hovering");
            Assert.That(avatar.Flying, Is.True);

            avatar.Velocity = new Vector3(0f, 3f, 0f);
            Seconds(2f);
            Assert.That(Where(avatar).Z, Is.EqualTo(Ground + 10f).Within(0.001f), "flying level");
            Assert.That(Where(avatar).Y, Is.GreaterThan(94f));

            // Stopping flight, it falls and lands, and is no longer flying.
            avatar.Velocity = Vector3.Zero;
            avatar.Flying = false;
            Seconds(3f);
            Assert.That(Where(avatar).Z, Is.EqualTo(Ground + StandingCentre).Within(0.03f));
            Assert.That(avatar.Flying, Is.False);
        }

        [Test]
        public void AFlyingAvatarSetOffWestGoesAsFarAsOneSetOffEast()
        {
            // Handoff brief 63a2: an avatar flying towards negative x went at twice its target speed (30.7 m/s for 15.36, in the region and on the viewer),
            // and one going towards positive x did not. The cause: an avatar is in the same place as its own inner body, which is a deep contact whose
            // direction the collision routine picks arbitrarily; towards -x it was listed among the controller's active contacts, and AddAvatarsTouched
            // took the inner body for another avatar, which the avatar had walked into and pushed by its own move, so it moved twice.
            float east = DistanceInTheFirstSecond(1f), west = DistanceInTheFirstSecond(-1f);

            Assert.That(west, Is.EqualTo(east).Within(0.15f), "metres flown in the first second, west against east (the ramp up to 15.36 m/s)");
        }

        [Test]
        public void ARunningAvatarSetOffWestGoesAsFarAsOneSetOffEast()
        {
            float east = DistanceInTheFirstSecond(1f, flying: false), west = DistanceInTheFirstSecond(-1f, flying: false);

            Assert.That(west, Is.EqualTo(east).Within(0.15f), "metres run in the first second, west against east");
        }

        private float DistanceInTheFirstSecond(float direction, bool flying = true)
        {
            JoltCharacter avatar = flying ? AddAvatar(new Vector3(128f, 128f + 8f * direction, Ground + 30f), flying: true) : AddStandingAvatar(128f, 128f + 8f * direction);
            avatar.SetAlwaysRun = !flying;
            Seconds(1f);

            float startX = Where(avatar).X;
            avatar.Velocity = new Vector3((flying ? 15.36f : 3.84f) * direction, 0f, 0f);
            Seconds(1f);
            float distance = (Where(avatar).X - startX) * direction;

            m_scene.RemoveAvatar(avatar);
            return distance;
        }

        [Test]
        public void AnAvatarIsHitByRayCasts()
        {
            JoltCharacter avatar = AddStandingAvatar(80f, 80f);

            List<ContactResult> hits = m_scene.RayCastWorld(new Vector3(80f, 80f, Ground + 10f), new Vector3(0f, 0f, -1f), 20f, 4);

            Assert.That(hits, Has.Count.EqualTo(2), "the avatar, then the ground");
            Assert.That(hits[0].CollisionActor, Is.SameAs(avatar));
            Assert.That(hits[0].Position.Z, Is.EqualTo(Ground + AvatarHeight).Within(0.03f), "the top of its head");
            Assert.That(hits[1].CollisionActor, Is.Null, "the terrain");

            // Sideways, at waist height.
            hits = m_scene.RayCastWorld(new Vector3(70f, 80f, Ground + 0.8f), new Vector3(1f, 0f, 0f), 20f, 1);
            Assert.That(hits, Has.Count.EqualTo(1));
            Assert.That(hits[0].CollisionActor, Is.SameAs(avatar));
            Assert.That(hits[0].Position.X, Is.EqualTo(80f - 0.2f).Within(0.01f));

            m_scene.RemoveAvatar(avatar);
            hits = m_scene.RayCastWorld(new Vector3(80f, 80f, Ground + 10f), new Vector3(0f, 0f, -1f), 20f, 4);
            Assert.That(hits, Has.Count.EqualTo(1), "removed: only the ground is left");
            Assert.That(avatar.Disposed, Is.True);
        }

        [Test]
        public void AnAvatarRidesAPhysicalPlatformItStandsOn()
        {
            // A large physical platform in the air, held level and moved east at 1 m/s. PhysX
            // carried an avatar on a physical prim (wider than 1.25 m) once it had stood there
            // for a second; until then the platform slides under it.
            JoltPrim platform = AddPhysicalBox(new Vector3(128f, 60f, Ground + 5f), new Vector3(6f, 6f, 0.5f), Heavy);
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 60f, Ground + 5.25f + StandingCentre + 0.3f));

            float platformStartX = 0f;
            float avatarStartX = Where(avatar).X;
            for (int i = 0; i < 400; i++)
            {
                RunSync(scene =>
                {
                    scene.World.Bodies.SetGravityFactor(platform.Body, 0f);
                    scene.World.Bodies.SetLinearAndAngularVelocity(platform.Body, new System.Numerics.Vector3(1f, 0f, 0f), System.Numerics.Vector3.Zero);
                    if (i == 0) platformStartX = scene.World.Bodies.GetPosition(platform.Body).X;
                });
                Step(1);
            }

            float platformMoved = 0f;
            RunSync(scene => platformMoved = scene.World.Bodies.GetPosition(platform.Body).X - platformStartX);
            float avatarMoved = Where(avatar).X - avatarStartX;

            Assert.That(platformMoved, Is.EqualTo(6f).Within(0.2f), "the platform moved 6 m in 6 s");
            Assert.That(avatarMoved, Is.GreaterThan(platformMoved - 2f), "carried for all but the first second or so");
            Assert.That(avatarMoved, Is.LessThan(platformMoved + 0.1f));
            Assert.That(Where(avatar).Z, Is.EqualTo(Ground + 5.25f + StandingCentre).Within(0.05f), "still standing on it");
        }

        [Test]
        public void AnAvatarDoesNotRideAPrimSmallerThanTheLimit()
        {
            JoltPrim platform = AddPhysicalBox(new Vector3(128f, 30f, Ground + 5f), new Vector3(1f, 1f, 0.5f), Heavy);
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 30f, Ground + 5.25f + StandingCentre + 0.3f));

            float avatarStartX = Where(avatar).X;
            for (int i = 0; i < 100; i++)
            {
                RunSync(scene =>
                {
                    scene.World.Bodies.SetGravityFactor(platform.Body, 0f);
                    scene.World.Bodies.SetLinearAndAngularVelocity(platform.Body, i < 80 ? System.Numerics.Vector3.Zero : new System.Numerics.Vector3(1f, 0f, 0f), System.Numerics.Vector3.Zero);
                });
                Step(1);
            }

            Assert.That(Where(avatar).X - avatarStartX, Is.LessThan(0.05f), "it stood there over a second, but the prim is too small to ride");
        }

        [Test]
        public void AnAvatarWalkingIntoAPrimIsReportedToBoth()
        {
            JoltPrim block = Named(AddBox(new Vector3(103f, 128f, Ground + 0.5f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup));
            CollisionLog blockLog = new CollisionLog(block);
            Subscribe(block);

            JoltCharacter avatar = AddStandingAvatar(100f, 128f);
            CollisionLog avatarLog = new CollisionLog(avatar);

            avatar.Velocity = new Vector3(1.5f, 0f, 0f);
            Seconds(3f);

            Assert.That(blockLog.Count(CollisionEventUpdateType.CharacterCollisionBegan, avatar.LocalID), Is.EqualTo(1), blockLog.Describe());
            Assert.That(avatarLog.Count(CollisionEventUpdateType.CollisionBegan, block.LocalID), Is.EqualTo(1), avatarLog.Describe());
            Assert.That(avatarLog.Count(CollisionEventUpdateType.CollisionContinues, block.LocalID), Is.GreaterThan(0), avatarLog.Describe());
            Assert.That(blockLog.Count(CollisionEventUpdateType.CharacterCollisionEnded), Is.EqualTo(0), blockLog.Describe());

            // Walking away ends it.
            avatar.Velocity = new Vector3(-1.5f, 0f, 0f);
            Seconds(1f);

            Assert.That(blockLog.Count(CollisionEventUpdateType.CharacterCollisionEnded, avatar.LocalID), Is.EqualTo(1), blockLog.Describe());
            Assert.That(avatarLog.Count(CollisionEventUpdateType.CollisionEnded, block.LocalID), Is.EqualTo(1), avatarLog.Describe());
            Assert.That(blockLog.Count(CollisionEventUpdateType.CharacterCollisionBegan), Is.EqualTo(1), blockLog.Describe());

            // The ground, all along.
            Assert.That(avatarLog.Count(CollisionEventUpdateType.LandCollisionEnded), Is.EqualTo(0), avatarLog.Describe());

            int simulationThread = SimulationThread();
            Assert.That(blockLog.Threads, Is.EqualTo(new[] { simulationThread }));
            Assert.That(avatarLog.Threads, Is.EqualTo(new[] { simulationThread }));
        }

        [Test]
        public void AnAvatarLandingReportsTheGround()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(30f, 30f, Ground + 3f));
            CollisionLog avatarLog = new CollisionLog(avatar);
            Seconds(2f);

            Assert.That(avatarLog.Count(CollisionEventUpdateType.LandCollisionBegan), Is.EqualTo(1), avatarLog.Describe());
            Assert.That(avatarLog.Count(CollisionEventUpdateType.LandCollisionContinues), Is.GreaterThan(0), avatarLog.Describe());
            Assert.That(avatarLog.Count(CollisionEventUpdateType.LandCollisionEnded), Is.EqualTo(0), avatarLog.Describe());
        }

        [Test]
        public void AVolumeDetectPrimReportsAnAvatarPassingThroughAndDoesNotBlockIt()
        {
            JoltPrim volume = Named(AddBox(new Vector3(103f, 128f, Ground + 1.5f), new Vector3(2f, 4f, 3f), JoltScene.AddPrimShapeFlags.FromSceneStartup));
            volume.SetVolumeDetect(true);
            CollisionLog volumeLog = new CollisionLog(volume);
            Subscribe(volume);

            JoltCharacter avatar = AddStandingAvatar(100f, 128f);
            CollisionLog avatarLog = new CollisionLog(avatar);

            avatar.Velocity = new Vector3(2f, 0f, 0f);
            Seconds(4f);

            Assert.That(Where(avatar).X, Is.GreaterThan(106f), "walked through it");
            Assert.That(volumeLog.Count(CollisionEventUpdateType.CharacterCollisionBegan, avatar.LocalID), Is.EqualTo(1), volumeLog.Describe());
            Assert.That(volumeLog.Count(CollisionEventUpdateType.CharacterCollisionEnded, avatar.LocalID), Is.EqualTo(1), volumeLog.Describe());
            Assert.That(avatarLog.Count(CollisionEventUpdateType.CollisionBegan), Is.EqualTo(0), "the avatar is not told of volumes: " + avatarLog.Describe());
        }

        [Test]
        public void APhantomPrimDoesNotBlockAnAvatar()
        {
            // A physical phantom (PhysX's group for it), standing on the ground.
            JoltPrim phantom = AddBox(new Vector3(103f, 128f, Ground + 1.5f), new Vector3(1f, 4f, 3f), JoltScene.AddPrimShapeFlags.Physical);
            phantom.SetPhantom(true);
            WaitFor(phantom);

            JoltCharacter avatar = AddStandingAvatar(100f, 128f);
            avatar.Velocity = new Vector3(2f, 0f, 0f);
            Seconds(4f);

            Assert.That(Where(avatar).X, Is.GreaterThan(106f), "walked through it");
        }

        [Test]
        public void APhysicalPrimFallingOnAnAvatarIsReportedToBoth()
        {
            JoltCharacter avatar = AddStandingAvatar(50f, 50f);
            CollisionLog avatarLog = new CollisionLog(avatar);

            // A little off the avatar's axis: dead above it, a box balances on the rounded head, which an avatar standing still does not shake.
            JoltPrim ball = AddDeadBox(new Vector3(50.04f, 50f, Ground + AvatarHeight + 1f), new Vector3(0.3f, 0.3f, 0.3f), JoltScene.AddPrimShapeFlags.Physical);
            CollisionLog ballLog = new CollisionLog(ball);
            Subscribe(ball);

            Seconds(3f);

            // It bounces off the rounded head and may touch it again on the way down.
            Assert.That(ballLog.Count(CollisionEventUpdateType.CharacterCollisionBegan, avatar.LocalID), Is.GreaterThanOrEqualTo(1), ballLog.Describe());
            Assert.That(avatarLog.Count(CollisionEventUpdateType.CollisionBegan, ball.LocalID), Is.GreaterThanOrEqualTo(1), avatarLog.Describe());

            // Each touch ended, but for one that is still going on: it came to rest against the avatar's side.
            int began = ballLog.Count(CollisionEventUpdateType.CharacterCollisionBegan, avatar.LocalID);
            int ended = ballLog.Count(CollisionEventUpdateType.CharacterCollisionEnded, avatar.LocalID);
            Vector3 ballAt = PositionOf(ball);
            float apart = (float)Math.Sqrt(Math.Pow(ballAt.X - Where(avatar).X, 2) + Math.Pow(ballAt.Y - Where(avatar).Y, 2));
            bool stillTouching = apart < 0.2f + 0.15f * (float)Math.Sqrt(2) + 0.02f;     // the capsule's radius and the box's corner, and a contact offset of 2 cm. Brief 111: the avatar the ball slides off now brakes and ends nearer where it was, so the ball came to rest 3.3 cm clear of its side (0.445 m off the axis against the 0.412 m of corner contact), which the old margin of 5 cm counted as still touching; the geometry of contact is unchanged, only the margin is no longer looser than the contact offset
            Assert.That(ended, Is.EqualTo(stillTouching ? began - 1 : began), "each touch ended (the ball is " + apart + " m off the avatar's axis): " + ballLog.Describe());
            Assert.That(PositionOf(ball).Z, Is.EqualTo(Ground + 0.15f).Within(0.02f), "it fell off, onto the ground");
            Assert.That(Where(avatar).Z, Is.EqualTo(Ground + StandingCentre).Within(0.03f), "the avatar was not knocked down");
        }

        [Test]
        public void RemovingAnAvatarEndsThePrimsTouches()
        {
            JoltPrim block = Named(AddBox(new Vector3(103f, 128f, Ground + 0.5f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup));
            CollisionLog blockLog = new CollisionLog(block);
            Subscribe(block);

            // Walking into the block and still pushing against it.
            JoltCharacter avatar = AddStandingAvatar(100f, 128f);
            avatar.Velocity = new Vector3(1.5f, 0f, 0f);
            Seconds(3f);
            Assert.That(blockLog.Count(CollisionEventUpdateType.CharacterCollisionBegan, avatar.LocalID), Is.EqualTo(1), blockLog.Describe());

            m_scene.RemoveAvatar(avatar);
            Seconds(0.5f);

            Assert.That(blockLog.Count(CollisionEventUpdateType.CharacterCollisionEnded, avatar.LocalID), Is.EqualTo(1), blockLog.Describe());

            // Nothing of it is left in the world: a box dropped where it stood reaches the ground.
            JoltPrim box = AddPhysicalBox(new Vector3(102.3f, 128f, Ground + 1f), new Vector3(0.3f, 0.3f, 0.3f));
            Seconds(1.5f);
            Assert.That(PositionOf(box).Z, Is.EqualTo(Ground + 0.15f).Within(0.02f));
        }

        [Test]
        public void AnAvatarWalkingIntoAPhysicalPrimPushesIt()
        {
            // 32 kg (a 0.6 m crate of light wood: the shove is limited by the foot's grip, 0.7 x the avatar's weight, so what the avatar's own friction on the ground could not move (a 130 kg
            // crate of wood) stays put, ADR physics/0007 item 9). (A smaller one is stepped onto, as stairs are, and not pushed.)
            JoltPrim crate = AddPhysicalBox(new Vector3(102f, 128f, Ground + 0.3f), new Vector3(0.6f, 0.6f, 0.6f), OfDensity(150f));
            JoltCharacter avatar = AddStandingAvatar(100f, 128f);
            float crateStartX = PositionOf(crate).X;

            avatar.Velocity = new Vector3(WalkSpeed, 0f, 0f);
            Seconds(3f);

            Assert.That(PositionOf(crate).X, Is.GreaterThan(crateStartX + 1f), "kicked out of the way");
            Assert.That(Where(avatar).X, Is.GreaterThan(102f), "and the avatar walked on");
        }

        [Test]
        public void TwoAvatarsCollideAndReportIt()
        {
            JoltCharacter walker = AddStandingAvatar(100f, 128f);
            JoltCharacter stander = AddStandingAvatar(102f, 128f);
            CollisionLog walkerLog = new CollisionLog(walker);
            CollisionLog standerLog = new CollisionLog(stander);

            walker.Velocity = new Vector3(1f, 0f, 0f);
            Seconds(3f);

            Assert.That(walkerLog.Count(CollisionEventUpdateType.CharacterCollisionBegan, stander.LocalID), Is.EqualTo(1), walkerLog.Describe());
            Assert.That(standerLog.Count(CollisionEventUpdateType.CharacterCollisionBegan, walker.LocalID), Is.EqualTo(1), standerLog.Describe());
            Assert.That(Where(stander).X, Is.GreaterThan(102.2f), "pushed along");
            Assert.That(Where(walker).X, Is.LessThan(Where(stander).X - 0.35f), "not through it");
        }
    }
}
