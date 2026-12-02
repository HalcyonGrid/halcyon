using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Brief 112: the pitch of the viewer's body rotation (the camera's up and down in mouselook, with the left button held, or in a third-person turn) steers nothing: a walk, a run and a flight take their
    /// horizontal direction from the yaw alone, and the vertical part comes from the jump, up and down keys alone, in the world's vertical (the Second Life behaviour). The pose table is the yaws 0, 90 and
    /// 200 degrees with the pitches 0, +30, +60, -30, -60, -89 and +89 degrees (positive looks down) and the rolls 0 and 20 degrees. The one exception (owner card 38): a flight in mouselook follows the look direction,
    /// the pitch included (the second half of the fixture); the same flight with a third-person camera, and every other state, stays yaw-only.
    /// </summary>
    [TestFixture]
    public class CameraPitchMovementTests
    {
        private const float Eps = 2e-4f;

        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_presence;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19161, 1000, 1000);
            m_client = new MockClientAPI { AgentId = UUID.Random() };
            m_presence = new ScenePresence(m_scene, 256f, m_client) { UUID = m_client.AgentId, IsChildAgent = false };
            m_presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            m_presence.AbsolutePosition = new Vector3(100f, 128f, 30f);
            m_presence.AddToPhysicalScene(false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private static float G { get { return JoltCharacter.GravityMagnitude; } }

        private float Walk { get { return AvatarBody.WalkSpeed(m_presence.AvatarHipHeight, G); } }

        private float JumpSpeed { get { return AvatarBody.JumpSpeed(m_presence.AvatarHipHeight, G); } }

        /// <summary>The body rotation of a viewer facing the compass yaw (counter-clockwise from +X), pitched down by pitch (negative is up) and rolled; the angles in degrees.</summary>
        private static Quaternion Pose(float yawDegrees, float pitchDegrees, float rollDegrees = 0f)
        {
            double y = yawDegrees * Math.PI / 180.0, p = pitchDegrees * Math.PI / 180.0, r = rollDegrees * Math.PI / 180.0;
            Vector3 at = new Vector3((float)(Math.Cos(p) * Math.Cos(y)), (float)(Math.Cos(p) * Math.Sin(y)), (float)-Math.Sin(p));
            Vector3 left = new Vector3((float)-Math.Sin(y), (float)Math.Cos(y), 0f);
            Vector3 up = Vector3.Cross(at, left);
            Vector3 rolledLeft = left * (float)Math.Cos(r) + up * (float)Math.Sin(r);
            Vector3 rolledUp = up * (float)Math.Cos(r) - left * (float)Math.Sin(r);
            return Util.Axes2Rot(at, rolledLeft, rolledUp);
        }

        private static Vector3 Heading(float yawDegrees)
        {
            double y = yawDegrees * Math.PI / 180.0;
            return new Vector3((float)Math.Cos(y), (float)Math.Sin(y), 0f);
        }

        public static IEnumerable<TestCaseData> Poses()
        {
            foreach (float yaw in new[] { 0f, 90f, 200f })
                foreach (float pitch in new[] { 0f, 30f, 60f, -30f, -60f, -89f, 89f })
                    foreach (float roll in new[] { 0f, 20f })
                        yield return new TestCaseData(yaw, pitch, roll);
        }

        private static void AssertNear(Vector3 actual, Vector3 expected, string message = null, float eps = Eps)
        {
            Assert.That(actual.X, Is.EqualTo(expected.X).Within(eps), "X " + message);
            Assert.That(actual.Y, Is.EqualTo(expected.Y).Within(eps), "Y " + message);
            Assert.That(actual.Z, Is.EqualTo(expected.Z).Within(eps), "Z " + message);
        }

        /// <summary>The tolerance near the poles: the single-precision quaternion of a pose within 0.2 degrees of straight up leaves the heading a few thousandths of a degree uncertain, 1e-3 m/s at a flight's speed.</summary>
        private const float PoleEps = 2e-3f;

        [Test]
        public void ThePoseBuilderPutsTheAvatarsForwardWhereTheViewerLooks()
        {
            Quaternion pose = Pose(90f, 60f);
            AssertNear(Vector3.UnitX * pose, new Vector3(0f, 0.5f, -0.8660254f), "forward");
            AssertNear(Vector3.UnitY * pose, new Vector3(-1f, 0f, 0f), "left");
        }

        private void OnGround()
        {
            JoltCharacter pa = m_presence.PhysicsActor;
            typeof(JoltCharacter).GetField("_collidingGround", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(pa, true);
            typeof(JoltCharacter).GetField("_colliding", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(pa, true);
        }

        private void DrainPhysics()
        {
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                ((JoltScene)m_scene.PhysicsScene).QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene => done.Set()));
                Assert.That(done.Wait(10000), Is.True, "the physics queue did not drain");
            }
        }

        private void Update(AgentManager.ControlFlags flags, Quaternion rotation, bool cameraFollowsBody = true)
        {
            Vector3 at = Vector3.UnitX * rotation, left = Vector3.UnitY * rotation, up = Vector3.UnitZ * rotation;
            m_presence.HandleAgentUpdate(m_client, new AgentUpdateArgs
            {
                AgentID = m_client.AgentId,
                BodyRotation = rotation,
                HeadRotation = rotation,
                ControlFlags = (uint)flags,
                Far = 64f,
                CameraAtAxis = cameraFollowsBody ? at : Vector3.UnitX,
                CameraLeftAxis = cameraFollowsBody ? left : Vector3.UnitY,
                CameraUpAxis = cameraFollowsBody ? up : Vector3.UnitZ,
            });
        }

        // What the presence last asked of its character, the velocity a held key would set.
        private Vector3 Pushed()
        {
            m_presence.UpdateMovement();
            return (Vector3)typeof(ScenePresence).GetField("movementvector", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(m_presence);
        }

        // ---- the gait: what a movement asks of the character, for a body rotation

        [TestCaseSource(nameof(Poses))]
        public void AWalkIsHorizontalAtTheWalkSpeedInTheYawsDirection(float yaw, float pitch, float roll)
        {
            Vector3 target = m_presence.GaitTarget(new Vector3(1f, 0f, 0f), Pose(yaw, pitch, roll), flying: false, onGround: true, out float jump);

            AssertNear(target, Heading(yaw) * Walk);
            Assert.That(jump, Is.EqualTo(0f), "a forward key is not a jump, whatever the pitch");
        }

        [TestCaseSource(nameof(Poses))]
        public void AStrafeAndABackstepFollowTheYawToo(float yaw, float pitch, float roll)
        {
            Quaternion pose = Pose(yaw, pitch, roll);
            Vector3 left = new Vector3(-Heading(yaw).Y, Heading(yaw).X, 0f);

            AssertNear(m_presence.GaitTarget(new Vector3(0f, 1f, 0f), pose, false, true, out float j1), left * Walk, "left");
            AssertNear(m_presence.GaitTarget(new Vector3(-1f, 0f, 0f), pose, false, true, out float j2), Heading(yaw) * -Walk, "back");
            AssertNear(m_presence.GaitTarget(new Vector3(1f, 1f, 0f), pose, false, true, out float j3), (Heading(yaw) + left) * (Walk / (float)Math.Sqrt(2.0)), "forward and left");
            Assert.That(j1 + j2 + j3, Is.EqualTo(0f));
        }

        [TestCaseSource(nameof(Poses))]
        public void TheJumpKeyAloneIsAJumpStraightUp(float yaw, float pitch, float roll)
        {
            Vector3 target = m_presence.GaitTarget(new Vector3(0f, 0f, 1f), Pose(yaw, pitch, roll), false, true, out float jump);

            Assert.That(jump, Is.EqualTo(JumpSpeed).Within(1e-4f), "the key is a jump at every pitch");
            Assert.That(target, Is.EqualTo(Vector3.Zero), "no horizontal part and nothing held up");
        }

        [TestCaseSource(nameof(Poses))]
        public void ForwardAndJumpIsHorizontalByTheYawAndAJump(float yaw, float pitch, float roll)
        {
            Vector3 target = m_presence.GaitTarget(new Vector3(1f, 0f, 1f), Pose(yaw, pitch, roll), false, true, out float jump);

            Assert.That(jump, Is.EqualTo(JumpSpeed).Within(1e-4f));
            AssertNear(target, Heading(yaw) * Walk);
        }

        [TestCaseSource(nameof(Poses))]
        public void FlyingForwardIsHorizontalWhateverThePitch(float yaw, float pitch, float roll)
        {
            Vector3 target = m_presence.GaitTarget(new Vector3(1f, 0f, 0f), Pose(yaw, pitch, roll), flying: true, onGround: false, out float jump);

            AssertNear(target, Heading(yaw) * AvatarBody.FlySpeed);
            Assert.That(jump, Is.EqualTo(0f));
        }

        [TestCaseSource(nameof(Poses))]
        public void FlyingUpAndDownAreTheWorldsVerticalAlone(float yaw, float pitch, float roll)
        {
            Quaternion pose = Pose(yaw, pitch, roll);

            AssertNear(m_presence.GaitTarget(new Vector3(0f, 0f, 1f), pose, true, false, out float j1), new Vector3(0f, 0f, AvatarBody.FlySpeed), "up");
            AssertNear(m_presence.GaitTarget(new Vector3(0f, 0f, -1f), pose, true, false, out float j2), new Vector3(0f, 0f, -AvatarBody.FlySpeed), "down");
            Assert.That(j1 + j2, Is.EqualTo(0f));
        }

        [TestCaseSource(nameof(Poses))]
        public void FlyingForwardAndUpIsTheYawsHorizontalAndTheUnrotatedVerticalNormalised(float yaw, float pitch, float roll)
        {
            Vector3 target = m_presence.GaitTarget(new Vector3(1f, 0f, 1f), Pose(yaw, pitch, roll), true, false, out float jump);

            float share = AvatarBody.FlySpeed / (float)Math.Sqrt(2.0);
            AssertNear(target, new Vector3(Heading(yaw).X * share, Heading(yaw).Y * share, share));
        }

        [Test]
        public void ABotsSpeedModifierStillMultipliesAPitchedWalkAndFlight()
        {
            m_presence.SpeedModifier = 2f;
            Quaternion pose = Pose(200f, 60f, 20f);

            AssertNear(m_presence.GaitTarget(new Vector3(1f, 0f, 0f), pose, false, true, out float j1), Heading(200f) * (2f * Walk), "walk");
            AssertNear(m_presence.GaitTarget(new Vector3(1f, 0f, 0f), pose, true, false, out float j2), Heading(200f) * (2f * AvatarBody.FlySpeed), "fly");
        }

        // ---- straight up and straight down: the forward axis is no yaw source there

        [TestCase(0f)]
        [TestCase(90f)]
        [TestCase(200f)]
        [TestCase(300f)]
        public void NearStraightUpAndDownTheDirectionIsTheYawWithNoFlipAndNoNaN(float yaw)
        {
            // from 80 degrees to the pole and a little more than 0.1 radian either side, in steps of a hundredth of a degree: the walk and the flight stay on the yaw's heading
            for (float pitch = 79.5f; pitch <= 90.0f; pitch += 0.01f)
            {
                foreach (float signed in new[] { pitch, -pitch })
                {
                    Quaternion pose = Pose(yaw, signed);
                    Vector3 walk = m_presence.GaitTarget(new Vector3(1f, 0f, 0f), pose, false, true, out float j1);
                    Vector3 fly = m_presence.GaitTarget(new Vector3(1f, 0f, 1f), pose, true, false, out float j2);

                    Assert.That(float.IsFinite(walk.X) && float.IsFinite(walk.Y) && float.IsFinite(walk.Z), Is.True, "NaN at pitch " + signed);
                    AssertNear(walk, Heading(yaw) * Walk, "walk at pitch " + signed, PoleEps);
                    float share = AvatarBody.FlySpeed / (float)Math.Sqrt(2.0);
                    AssertNear(fly, new Vector3(Heading(yaw).X * share, Heading(yaw).Y * share, share), "fly at pitch " + signed, PoleEps);
                }
            }
        }

        [TestCase(0f)]
        [TestCase(90f)]
        [TestCase(200f)]
        public void ExactlyStraightUpOrDownTheLeftAxisGivesTheYaw(float yaw)
        {
            foreach (float pitch in new[] { 90f, -90f, 89.99f, -89.99f, 89.999f, -89.999f })
            {
                Vector3 walk = m_presence.GaitTarget(new Vector3(1f, 0f, 0f), Pose(yaw, pitch), false, true, out float j1);
                AssertNear(walk, Heading(yaw) * Walk, "pitch " + pitch, PoleEps);
            }
        }

        [Test]
        public void ARotationThatIsNoDirectionKeepsTheLastHeadingAndNeverTurnsAround()
        {
            m_presence.GaitTarget(new Vector3(1f, 0f, 0f), Pose(90f, 0f), false, true, out float j0);

            foreach (Quaternion broken in new[] { new Quaternion(0f, 0f, 0f, 0f), new Quaternion(float.NaN, 0f, 0f, 1f) })
            {
                Vector3 walk = m_presence.GaitTarget(new Vector3(1f, 0f, 0f), broken, false, true, out float j1);
                AssertNear(walk, Heading(90f) * Walk, "the last heading");
            }
        }

        // ---- the viewer's updates through the presence: the character, the take-off and the animations

        [TestCaseSource(nameof(Poses))]
        public void AWalkingUpdateAsksForTheYawsHorizontalAndNoCrouchOrJump(float yaw, float pitch, float roll)
        {
            OnGround();

            Update(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS, Pose(yaw, pitch, roll));

            AssertNear(Pushed(), Heading(yaw) * Walk);
            Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("WALK"));
        }

        [TestCaseSource(nameof(Poses))]
        public void ARunningUpdateAsksForTheSameHorizontalAndTheRunAnimation(float yaw, float pitch, float roll)
        {
            OnGround();
            m_presence.SetAlwaysRun = true;

            Update(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS | AgentManager.ControlFlags.AGENT_CONTROL_FAST_AT, Pose(yaw, pitch, roll));

            AssertNear(Pushed(), Heading(yaw) * Walk);
            Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("RUN"));
        }

        [TestCase(AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK)]
        [TestCase(AgentManager.ControlFlags.AGENT_CONTROL_LBUTTON_DOWN)]
        [TestCase(AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK | AgentManager.ControlFlags.AGENT_CONTROL_LBUTTON_DOWN)]
        public void MouselookAndTheHeldLeftButtonWalkTheSameAsThirdPerson(AgentManager.ControlFlags mode)
        {
            foreach (float pitch in new[] { 0f, 30f, 60f, -30f, -60f, -89f, 89f })
            {
                OnGround();
                Update(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS | mode, Pose(200f, pitch, 20f));

                AssertNear(Pushed(), Heading(200f) * Walk, "pitch " + pitch);
                Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("WALK"), "pitch " + pitch);
            }
        }

        [TestCaseSource(nameof(Poses))]
        public void TheJumpKeyAloneTakesOffStraightUpInThirdPerson(float yaw, float pitch, float roll)
        {
            AssertTakeOffIsStraightUp(AgentManager.ControlFlags.AGENT_CONTROL_UP_POS, Pose(yaw, pitch, roll), yaw);
        }

        [TestCaseSource(nameof(Poses))]
        public void TheJumpKeyAloneTakesOffStraightUpInMouselook(float yaw, float pitch, float roll)
        {
            AssertTakeOffIsStraightUp(AgentManager.ControlFlags.AGENT_CONTROL_UP_POS | AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK, Pose(yaw, pitch, roll), yaw);
        }

        /// <summary>
        /// The jump key asks the character for a jump or a climb (brief 113: the character decides it at its next move, where a ledge is looked for). The ask is the take-off speed of brief 112's jump and the avatar's
        /// heading, the yaw alone: a climb never follows the camera's pitch. The jump's own rise is straight up at any pitch (<c>AvatarJumpPhysicsTests</c>, through the real character).
        /// </summary>
        private void AssertTakeOffIsStraightUp(AgentManager.ControlFlags flags, Quaternion pose, float yaw)
        {
            OnGround();

            Update(flags, pose);
            DrainPhysics();

            JoltCharacter pa = m_presence.PhysicsActor;
            BindingFlags any = BindingFlags.NonPublic | BindingFlags.Instance;
            Assert.That((bool)typeof(JoltCharacter).GetField("_jumpPending", any).GetValue(pa), Is.True, "the key asked for a jump or a climb");
            Assert.That((float)typeof(JoltCharacter).GetField("_pendingTakeOff", any).GetValue(pa), Is.EqualTo(JumpSpeed).Within(1e-4f), "with the take-off of the designed jump");
            AssertNear((Vector3)typeof(JoltCharacter).GetField("_pendingHeading", any).GetValue(pa), Heading(yaw), "the heading is the yaw's", PoleEps);
            Assert.That(Pushed(), Is.EqualTo(Vector3.Zero), "and no walking asked for");
        }

        [TestCaseSource(nameof(Poses))]
        public void AFlyingForwardUpdateIsHorizontal(float yaw, float pitch, float roll)
        {
            Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_AT_POS, Pose(yaw, pitch, roll));

            AssertNear(Pushed(), Heading(yaw) * AvatarBody.FlySpeed);
        }

        [TestCaseSource(nameof(Poses))]
        public void AFlyingUpUpdateIsVerticalOnly(float yaw, float pitch, float roll)
        {
            Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_UP_POS, Pose(yaw, pitch, roll));

            AssertNear(Pushed(), new Vector3(0f, 0f, AvatarBody.FlySpeed));
        }

        [Test]
        public void FlyingTheAnimationsFollowTheKeysNotThePitch()
        {
            foreach (float pitch in new[] { 0f, 60f, -60f, 89f, -89f })
            {
                Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_AT_POS, Pose(0f, pitch));
                Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("FLY"), "forward, pitch " + pitch);

                Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_UP_POS, Pose(0f, pitch));
                Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("HOVER_UP"), "up, pitch " + pitch);

                Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG, Pose(0f, pitch));
                Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("HOVER_DOWN"), "down, pitch " + pitch);

                Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY, Pose(0f, pitch));
                Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("HOVER"), "no key, pitch " + pitch);
            }
        }

        [Test]
        public void OnTheGroundTheAnimationsFollowTheKeysNotThePitch()
        {
            foreach (float pitch in new[] { 0f, 60f, -60f, 89f, -89f })
            {
                OnGround();
                Update(0, Pose(0f, pitch));
                Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("STAND"), "no key, pitch " + pitch);

                OnGround();
                Update(AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG, Pose(0f, pitch));
                Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("CROUCH"), "the down key crouches, pitch " + pitch);

                OnGround();
                Update(AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG | AgentManager.ControlFlags.AGENT_CONTROL_AT_POS, Pose(0f, pitch));
                Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("CROUCHWALK"), "the down key and forward, pitch " + pitch);

                OnGround();
                Update(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS, Pose(0f, pitch));
                Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("WALK"), "forward, pitch " + pitch);

                OnGround();
                Update(0, Pose(0f, pitch));
            }
        }

        /// <summary>The move-to-position path (a bot's or a script's walk to a spot, the viewer's autopilot message) converts the world direction with the heading, so that the gait turns it back whatever the body's pitch.</summary>
        [TestCaseSource(nameof(Poses))]
        public void AMoveToPositionWalksToTheTargetWhateverThePitchOfTheBody(float yaw, float pitch, float roll)
        {
            OnGround();
            string x = (256000.0 + 150.0).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string y = (256000.0 + 128.0).ToString(System.Globalization.CultureInfo.InvariantCulture);
            m_presence.DoMoveToPosition(m_client, "autopilot", new List<string> { x, y, "30" });   // due east of (100, 128, 30)

            // the arrival test reads the avatar's box, which looks for the ground-sit animation in the table the test run does not load
            bool added = AnimationSet.Animations.AnimsUUID.TryAdd("SIT_GROUND_CONSTRAINED", UUID.Random());
            try
            {
                Update(0, Pose(yaw, pitch, roll));
            }
            finally
            {
                if (added) AnimationSet.Animations.AnimsUUID.Remove("SIT_GROUND_CONSTRAINED");
            }

            AssertNear(Pushed(), new Vector3(Walk, 0f, 0f), "toward +X");
            Assert.That(m_presence.GetMovementAnimation(), Is.Not.EqualTo("JUMP").And.Not.EqualTo("PREJUMP"), "a level target is no jump");
        }

        [Test]
        public void AClickToWalkKeepsItsWorldDirectionWhateverThePitchOfTheViewersBody()
        {
            OnGround();
            m_presence.HandleAutopilotMessage(m_client, "autopilot", new List<string> { (256000.0 + 150.0).ToString(System.Globalization.CultureInfo.InvariantCulture), (256000.0 + 128.0).ToString(System.Globalization.CultureInfo.InvariantCulture), "30" });

            foreach (float pitch in new[] { 0f, 60f, -60f, 89f, -89f })
            {
                Update(0, Pose(200f, pitch));

                Vector3 pushed = Pushed();
                Assert.That(pushed.X, Is.GreaterThan(1f), "east at pitch " + pitch + ": " + pushed);
                Assert.That(Math.Abs(pushed.Y), Is.LessThan(0.2f), "not north or south at pitch " + pitch + ": " + pushed);
                Assert.That(Math.Abs(pushed.Z), Is.LessThan(0.2f), "level at pitch " + pitch + ": " + pushed);
            }
        }

        // ---- owner card 38: a flight in mouselook follows where the avatar looks

        /// <summary>The unit look direction of a pose: the heading turned up or down by the pitch (positive pitch looks down).</summary>
        private static Vector3 Look(float yawDegrees, float pitchDegrees)
        {
            double y = yawDegrees * Math.PI / 180.0, p = pitchDegrees * Math.PI / 180.0;
            return new Vector3((float)(Math.Cos(p) * Math.Cos(y)), (float)(Math.Cos(p) * Math.Sin(y)), (float)-Math.Sin(p));
        }

        private static Vector3 Unit(Vector3 v)
        {
            return v / v.Length();
        }

        [TestCaseSource(nameof(Poses))]
        public void MouselookFlyingForwardFollowsTheLookDirectionAtTheFlightSpeed(float yaw, float pitch, float roll)
        {
            Vector3 target = m_presence.GaitTarget(new Vector3(1f, 0f, 0f), Pose(yaw, pitch, roll), flying: true, onGround: false, out float jump, followLook: true);

            AssertNear(target, Look(yaw, pitch) * AvatarBody.FlySpeed, "forward");
            Assert.That(target.Length(), Is.EqualTo(AvatarBody.FlySpeed).Within(Eps), "the pitch adds no speed");
            Assert.That(jump, Is.EqualTo(0f));
        }

        [TestCaseSource(nameof(Poses))]
        public void MouselookFlyingBackIsOppositeAndAStrafeStaysHorizontal(float yaw, float pitch, float roll)
        {
            Quaternion pose = Pose(yaw, pitch, roll);
            Vector3 left = new Vector3(-Heading(yaw).Y, Heading(yaw).X, 0f);
            float fly = AvatarBody.FlySpeed;

            AssertNear(m_presence.GaitTarget(new Vector3(-1f, 0f, 0f), pose, true, false, out float j1, followLook: true), Look(yaw, pitch) * -fly, "back");
            AssertNear(m_presence.GaitTarget(new Vector3(0f, 1f, 0f), pose, true, false, out float j2, followLook: true), left * fly, "left");
            AssertNear(m_presence.GaitTarget(new Vector3(0f, -1f, 0f), pose, true, false, out float j3, followLook: true), left * -fly, "right");
            Assert.That(j1 + j2 + j3, Is.EqualTo(0f));
        }

        [TestCaseSource(nameof(Poses))]
        public void MouselookFlyingUpAndDownAreTheWorldsVerticalAlone(float yaw, float pitch, float roll)
        {
            Quaternion pose = Pose(yaw, pitch, roll);

            AssertNear(m_presence.GaitTarget(new Vector3(0f, 0f, 1f), pose, true, false, out float j1, followLook: true), new Vector3(0f, 0f, AvatarBody.FlySpeed), "up");
            AssertNear(m_presence.GaitTarget(new Vector3(0f, 0f, -1f), pose, true, false, out float j2, followLook: true), new Vector3(0f, 0f, -AvatarBody.FlySpeed), "down");
            Assert.That(j1 + j2, Is.EqualTo(0f));
        }

        [TestCaseSource(nameof(Poses))]
        public void MouselookFlyingForwardAndUpAddTheVerticalAndAreNormalised(float yaw, float pitch, float roll)
        {
            Vector3 target = m_presence.GaitTarget(new Vector3(1f, 0f, 1f), Pose(yaw, pitch, roll), true, false, out float jump, followLook: true);

            AssertNear(target, Unit(Look(yaw, pitch) + Vector3.UnitZ) * AvatarBody.FlySpeed);
            Assert.That(target.Length(), Is.EqualTo(AvatarBody.FlySpeed).Within(Eps));
        }

        [Test]
        public void ABotsSpeedModifierMultipliesAMouselookFlightToo()
        {
            m_presence.SpeedModifier = 2f;

            AssertNear(m_presence.GaitTarget(new Vector3(1f, 0f, 0f), Pose(200f, 60f, 20f), true, false, out float j, followLook: true), Look(200f, 60f) * (2f * AvatarBody.FlySpeed));
        }

        [Test]
        public void TheLookFlagChangesNothingForAWalkOrAJump()
        {
            Quaternion pose = Pose(200f, -60f, 20f);

            AssertNear(m_presence.GaitTarget(new Vector3(1f, 0f, 0f), pose, false, true, out float j1, followLook: true), Heading(200f) * Walk, "walk");
            Assert.That(j1, Is.EqualTo(0f));
            m_presence.GaitTarget(new Vector3(0f, 0f, 1f), pose, false, true, out float j2, followLook: true);
            Assert.That(j2, Is.EqualTo(JumpSpeed).Within(1e-4f), "the plain jump is the same");
        }

        [TestCase(0f)]
        [TestCase(90f)]
        [TestCase(200f)]
        [TestCase(300f)]
        public void MouselookFlightNearTheStraightUpAndDownPolesHasNoFlipAndNoNaN(float yaw)
        {
            for (float pitch = 79.5f; pitch <= 90.0f; pitch += 0.01f)
            {
                foreach (float signed in new[] { pitch, -pitch })
                {
                    Vector3 fly = m_presence.GaitTarget(new Vector3(1f, 0f, 0f), Pose(yaw, signed), true, false, out float j, followLook: true);
                    Vector3 strafe = m_presence.GaitTarget(new Vector3(0f, 1f, 0f), Pose(yaw, signed), true, false, out float j2, followLook: true);

                    Assert.That(float.IsFinite(fly.X) && float.IsFinite(fly.Y) && float.IsFinite(fly.Z), Is.True, "NaN at pitch " + signed);
                    AssertNear(fly, Look(yaw, signed) * AvatarBody.FlySpeed, "forward at pitch " + signed, PoleEps);
                    AssertNear(strafe, new Vector3(-Heading(yaw).Y, Heading(yaw).X, 0f) * AvatarBody.FlySpeed, "strafe at pitch " + signed, PoleEps);
                }
            }

            foreach (float pitch in new[] { 90f, -90f })
            {
                Vector3 fly = m_presence.GaitTarget(new Vector3(1f, 0f, 0f), Pose(yaw, pitch), true, false, out float j, followLook: true);
                AssertNear(fly, new Vector3(0f, 0f, -Math.Sign(pitch) * AvatarBody.FlySpeed), "straight " + pitch, PoleEps);
            }
        }

        [Test]
        public void ARotationThatIsNoDirectionGivesALevelMouselookFlightOnTheLastHeading()
        {
            m_presence.GaitTarget(new Vector3(1f, 0f, 0f), Pose(90f, 0f), true, false, out float j0);

            foreach (Quaternion broken in new[] { new Quaternion(0f, 0f, 0f, 0f), new Quaternion(float.NaN, 0f, 0f, 1f) })
            {
                Vector3 fly = m_presence.GaitTarget(new Vector3(1f, 0f, 0f), broken, true, false, out float j1, followLook: true);
                AssertNear(fly, Heading(90f) * AvatarBody.FlySpeed, "the last heading, level");
            }
        }

        private const AgentManager.ControlFlags FlyForward = AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;

        [TestCaseSource(nameof(Poses))]
        public void AMouselookFlyingForwardUpdateFollowsTheLook(float yaw, float pitch, float roll)
        {
            Update(FlyForward | AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK, Pose(yaw, pitch, roll));

            AssertNear(Pushed(), Look(yaw, pitch) * AvatarBody.FlySpeed);
        }

        [TestCaseSource(nameof(Poses))]
        public void AMouselookFlyingStrafeUpdateIsHorizontalAndTheUpKeyIsVertical(float yaw, float pitch, float roll)
        {
            Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_LEFT_POS | AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK, Pose(yaw, pitch, roll));
            AssertNear(Pushed(), new Vector3(-Heading(yaw).Y, Heading(yaw).X, 0f) * AvatarBody.FlySpeed, "left");

            Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_UP_POS | AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK, Pose(yaw, pitch, roll));
            AssertNear(Pushed(), new Vector3(0f, 0f, AvatarBody.FlySpeed), "up");
        }

        [TestCaseSource(nameof(Poses))]
        public void AThirdPersonFlyingForwardUpdateIsStillLevel(float yaw, float pitch, float roll)
        {
            Update(FlyForward, Pose(yaw, pitch, roll));
            AssertNear(Pushed(), Heading(yaw) * AvatarBody.FlySpeed, "no camera flag");

            Update(FlyForward | AgentManager.ControlFlags.AGENT_CONTROL_LBUTTON_DOWN, Pose(yaw, pitch, roll));
            AssertNear(Pushed(), Heading(yaw) * AvatarBody.FlySpeed, "the left button held is no mouselook");
        }

        [Test]
        public void AStaleMouselookFlagDoesNotKeepThePitchSteering()
        {
            Quaternion pose = Pose(0f, 60f);

            Update(FlyForward | AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK, pose);
            Assert.That(Pushed().Z, Is.LessThan(-1f), "steered down while in mouselook");

            Update(FlyForward, pose);   // the viewer left mouselook: its next update has no flag
            AssertNear(Pushed(), Heading(0f) * AvatarBody.FlySpeed, "level at once");
        }

        [Test]
        public void MouselookWalkingAndCrouchingStayLevelWhateverThePitch()
        {
            foreach (float pitch in new[] { 60f, -60f, 89f, -89f })
            {
                OnGround();
                Update(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS | AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK, Pose(200f, pitch));
                AssertNear(Pushed(), Heading(200f) * Walk, "walk, pitch " + pitch);

                OnGround();
                Update(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS | AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG | AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK, Pose(200f, pitch));
                Assert.That(Pushed().Z, Is.EqualTo(0f).Within(Eps), "crouch walk, pitch " + pitch);
            }
        }

        [Test]
        public void AMouselookFlightKeepsItsAnimationsByTheKeys()
        {
            foreach (float pitch in new[] { 0f, 60f, -60f })
            {
                Update(FlyForward | AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK, Pose(0f, pitch));
                Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("FLY"), "forward, pitch " + pitch);

                Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK, Pose(0f, pitch));
                Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("HOVER"), "no key, pitch " + pitch);
            }
        }

        [Test]
        public void AClickToWalkInMouselookFlightKeepsItsWorldDirection()
        {
            m_presence.HandleAutopilotMessage(m_client, "autopilot", new List<string> { (256000.0 + 150.0).ToString(System.Globalization.CultureInfo.InvariantCulture), (256000.0 + 128.0).ToString(System.Globalization.CultureInfo.InvariantCulture), "30" });

            foreach (float pitch in new[] { 0f, 60f, -60f, 89f, -89f })
            {
                Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK, Pose(200f, pitch));

                Vector3 pushed = Pushed();
                Assert.That(pushed.X, Is.GreaterThan(1f), "east at pitch " + pitch + ": " + pushed);
                Assert.That(Math.Abs(pushed.Y), Is.LessThan(0.2f), "not north or south at pitch " + pitch + ": " + pushed);
                Assert.That(Math.Abs(pushed.Z), Is.LessThan(0.2f), "level at pitch " + pitch + ": " + pushed);
            }
        }
    }
}
