using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Owner card 37, check 64, amended by Second Life's check 112: the rotation sent to viewers for an avatar that is not seated is the yaw alone, upright, except while the avatar is in mouselook, where it is
    /// the yaw plus the look pitch, with no roll (what Second Life reports to a script). The viewer's own body rotation arrives with the pitch and roll of its third-person frame or its mouselook (the region keeps
    /// it as received for the mouselook flight rule), and the viewer builds an upright body from the yaw, so a pitched rotation reported back starts the Standing Up landing motion tilted: in third person the rotation
    /// stays level. The same rotation is what the character uses for a local force and the falling drag box. A seated avatar's rotation is the seat's and is not touched. The pose table is the one of
    /// <see cref="CameraPitchMovementTests"/>; the mouselook flag is the update's own control flag (the one the mouselook flight rule uses).
    /// </summary>
    [TestFixture]
    public class AvatarRotationUprightTests
    {
        private const float Eps = 2e-4f;

        /// <summary>The tolerance for a pose within a degree of straight up or down, where the single-precision quaternion leaves the heading a few thousandths uncertain.</summary>
        private const float PoleEps = 2e-3f;

        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_presence;
        private SceneView m_view;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19162, 1000, 1000);
            m_client = new MockClientAPI { AgentId = UUID.Random() };
            m_presence = new ScenePresence(m_scene, 256f, m_client) { UUID = m_client.AgentId, IsChildAgent = false };
            m_presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            m_presence.AbsolutePosition = new Vector3(100f, 128f, 30f);
            m_presence.AddToPhysicalScene(false);
            new SceneViewModule().AddRegion(m_scene);
            m_view = new SceneView(m_presence, false);
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m_presence, m_view);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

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
                foreach (float pitch in new[] { 0f, 30f, -30f, 60f, -60f, 89f, -89f })
                    foreach (float roll in new[] { 0f, 20f })
                        yield return new TestCaseData(yaw, pitch, roll);
        }

        private void Update(AgentManager.ControlFlags flags, Quaternion rotation)
        {
            m_presence.HandleAgentUpdate(m_client, new AgentUpdateArgs
            {
                AgentID = m_client.AgentId,
                BodyRotation = rotation,
                HeadRotation = rotation,
                ControlFlags = (uint)flags,
                Far = 64f,
                CameraAtAxis = Vector3.UnitX * rotation,
                CameraLeftAxis = Vector3.UnitY * rotation,
                CameraUpAxis = Vector3.UnitZ * rotation,
            });
        }

        private static float Tolerance(float pitch)
        {
            return Math.Abs(pitch) > 85f ? PoleEps : Eps;
        }

        /// <summary>The rotation turns the avatar about the world's vertical alone: its up axis is up, its forward axis is horizontal and points along the heading.</summary>
        private static void AssertUprightAt(Quaternion actual, float yaw, float eps, string what)
        {
            Assert.That(float.IsFinite(actual.X) && float.IsFinite(actual.Y) && float.IsFinite(actual.Z) && float.IsFinite(actual.W), Is.True, what + ": not a number");
            Vector3 up = Vector3.UnitZ * actual, forward = Vector3.UnitX * actual, left = Vector3.UnitY * actual;
            Assert.That(up.X, Is.EqualTo(0f).Within(eps), what + ": up.X");
            Assert.That(up.Y, Is.EqualTo(0f).Within(eps), what + ": up.Y");
            Assert.That(up.Z, Is.EqualTo(1f).Within(eps), what + ": up.Z");
            Assert.That(forward.Z, Is.EqualTo(0f).Within(eps), what + ": forward.Z");
            Assert.That(left.Z, Is.EqualTo(0f).Within(eps), what + ": left.Z");
            Vector3 heading = Heading(yaw);
            Assert.That(forward.X, Is.EqualTo(heading.X).Within(eps), what + ": heading X");
            Assert.That(forward.Y, Is.EqualTo(heading.Y).Within(eps), what + ": heading Y");
        }

        private Quaternion TerseRotation()
        {
            m_view.SendAvatarTerseUpdate(m_presence);
            return m_client.LastAvatarTerseRotation;
        }

        private Quaternion FullUpdateRotation()
        {
            m_presence.SendAvatarData(m_client, false);
            return m_client.LastAvatarDataRotation;
        }

        [TestCaseSource(nameof(Poses))]
        public void TheTerseUpdateCarriesTheYawAlone(float yaw, float pitch, float roll)
        {
            Update(0, Pose(yaw, pitch, roll));

            AssertUprightAt(TerseRotation(), yaw, Tolerance(pitch), "terse update");
        }

        [TestCaseSource(nameof(Poses))]
        public void TheFullUpdateCarriesTheYawAlone(float yaw, float pitch, float roll)
        {
            Update(0, Pose(yaw, pitch, roll));

            AssertUprightAt(FullUpdateRotation(), yaw, Tolerance(pitch), "full update");
        }

        [TestCaseSource(nameof(Poses))]
        public void TheReportedRotationIsTheYawAlone(float yaw, float pitch, float roll)
        {
            Update(0, Pose(yaw, pitch, roll));

            AssertUprightAt(m_presence.Rotation, yaw, Tolerance(pitch), "Rotation");
        }

        [TestCaseSource(nameof(Poses))]
        public void TheCharactersRotationIsTheYawAlone(float yaw, float pitch, float roll)
        {
            Update(0, Pose(yaw, pitch, roll));

            AssertUprightAt(m_presence.PhysicsActor.Rotation, yaw, Tolerance(pitch), "character rotation");
        }

        [TestCaseSource(nameof(Poses))]
        public void AMovingAvatarsUpdateIsUprightToo(float yaw, float pitch, float roll)
        {
            // walking, running and flying in third person send the same rotation (Second Life's check 112: level)
            foreach (AgentManager.ControlFlags flags in new[]
            {
                AgentManager.ControlFlags.AGENT_CONTROL_AT_POS,
                AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_AT_POS,
            })
            {
                Update(flags, Pose(yaw, pitch, roll));

                AssertUprightAt(TerseRotation(), yaw, Tolerance(pitch), "terse update with " + flags);
                AssertUprightAt(FullUpdateRotation(), yaw, Tolerance(pitch), "full update with " + flags);
            }
        }

        [TestCaseSource(nameof(Poses))]
        public void TheRotationTheRegionKeepsIsTheOneReceived(float yaw, float pitch, float roll)
        {
            Quaternion pose = Pose(yaw, pitch, roll);
            Update(0, pose);

            // m_bodyRot is the mouselook flight rule's source (its pitch is the look pitch) and what a crossing carries to the next region
            Quaternion kept = (Quaternion)typeof(ScenePresence).GetField("m_bodyRot", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(m_presence);
            Assert.That(kept, Is.EqualTo(pose));
        }

        [Test]
        public void AnUprightRotationIsSentAsReceived()
        {
            foreach (float yaw in new[] { 0f, 90f, 200f, 300f })
            {
                Quaternion pose = Pose(yaw, 0f);
                Update(0, pose);

                Assert.That(TerseRotation(), Is.EqualTo(pose), "terse update at yaw " + yaw);
                Assert.That(FullUpdateRotation(), Is.EqualTo(pose), "full update at yaw " + yaw);
                Assert.That(m_presence.PhysicsActor.Rotation, Is.EqualTo(pose), "character at yaw " + yaw);
                Assert.That(m_presence.Rotation, Is.EqualTo(pose), "Rotation at yaw " + yaw);
            }
        }

        [Test]
        public void AssigningTheRotationKeepsTheCharacterAndTheUpdatesUpright()
        {
            m_presence.Rotation = Pose(200f, 60f, 20f);

            AssertUprightAt(m_presence.PhysicsActor.Rotation, 200f, Eps, "character rotation");
            AssertUprightAt(TerseRotation(), 200f, Eps, "terse update");
            AssertUprightAt(m_presence.Rotation, 200f, Eps, "Rotation");
        }

        // ---- in mouselook the rotation is the yaw plus the look pitch, no roll (Second Life's check 112)

        private const AgentManager.ControlFlags Mouselook = AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK;

        /// <summary>
        /// The rotation is the heading turned by the look pitch (<paramref name="poseDegrees"/> is the Pose's pitch: positive looks down): the forward axis has the look's height, the up axis is cos(pitch) high, the left
        /// axis is horizontal (no roll) and the forward axis's horizontal part is along the heading.
        /// </summary>
        private static void AssertLookAt(Quaternion actual, float yaw, float poseDegrees, float eps, string what)
        {
            Assert.That(float.IsFinite(actual.X) && float.IsFinite(actual.Y) && float.IsFinite(actual.Z) && float.IsFinite(actual.W), Is.True, what + ": not a number");
            double p = Math.Clamp(poseDegrees, -89.99f, 89.99f) * Math.PI / 180.0;
            Vector3 forward = Vector3.UnitX * actual, left = Vector3.UnitY * actual, up = Vector3.UnitZ * actual;
            Assert.That(forward.Z, Is.EqualTo((float)-Math.Sin(p)).Within(1e-4f), what + ": forward.Z");
            Assert.That(up.Z, Is.EqualTo((float)Math.Cos(p)).Within(1e-4f), what + ": up.Z");
            Assert.That(left.Z, Is.EqualTo(0f).Within(eps), what + ": no roll (left.Z)");
            float horizontal = (float)Math.Sqrt(forward.X * forward.X + forward.Y * forward.Y);
            Vector3 heading = Heading(yaw);
            Assert.That(forward.X / horizontal, Is.EqualTo(heading.X).Within(eps), what + ": heading X");
            Assert.That(forward.Y / horizontal, Is.EqualTo(heading.Y).Within(eps), what + ": heading Y");
        }

        [TestCaseSource(nameof(Poses))]
        public void InMouselookTheTerseUpdateCarriesTheYawAndTheLookPitch(float yaw, float pitch, float roll)
        {
            Update(Mouselook, Pose(yaw, pitch, roll));

            AssertLookAt(TerseRotation(), yaw, pitch, Tolerance(pitch), "terse update");
        }

        [TestCaseSource(nameof(Poses))]
        public void InMouselookTheFullUpdateCarriesTheYawAndTheLookPitch(float yaw, float pitch, float roll)
        {
            Update(Mouselook, Pose(yaw, pitch, roll));

            AssertLookAt(FullUpdateRotation(), yaw, pitch, Tolerance(pitch), "full update");
        }

        [TestCaseSource(nameof(Poses))]
        public void InMouselookTheReportedRotationIsTheYawAndTheLookPitch(float yaw, float pitch, float roll)
        {
            Update(Mouselook, Pose(yaw, pitch, roll));

            AssertLookAt(m_presence.Rotation, yaw, pitch, Tolerance(pitch), "Rotation");
        }

        [TestCaseSource(nameof(Poses))]
        public void InMouselookTheCharactersRotationIsTheYawAndTheLookPitch(float yaw, float pitch, float roll)
        {
            Update(Mouselook, Pose(yaw, pitch, roll));

            AssertLookAt(m_presence.PhysicsActor.Rotation, yaw, pitch, Tolerance(pitch), "character rotation");
        }

        [TestCaseSource(nameof(Poses))]
        public void InMouselookAMovingAvatarsRotationKeepsThePitchToo(float yaw, float pitch, float roll)
        {
            foreach (AgentManager.ControlFlags flags in new[]
            {
                Mouselook | AgentManager.ControlFlags.AGENT_CONTROL_AT_POS,
                Mouselook | AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_AT_POS,
            })
            {
                Update(flags, Pose(yaw, pitch, roll));

                AssertLookAt(TerseRotation(), yaw, pitch, Tolerance(pitch), "terse update with " + flags);
                AssertLookAt(FullUpdateRotation(), yaw, pitch, Tolerance(pitch), "full update with " + flags);
            }
        }

        [TestCaseSource(nameof(Poses))]
        public void InMouselookTheRegionStillKeepsTheRotationReceived(float yaw, float pitch, float roll)
        {
            Quaternion pose = Pose(yaw, pitch, roll);
            Update(Mouselook, pose);

            Quaternion kept = (Quaternion)typeof(ScenePresence).GetField("m_bodyRot", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(m_presence);
            Assert.That(kept, Is.EqualTo(pose));
        }

        [TestCaseSource(nameof(Poses))]
        public void InMouselookALocalForceOnTheAvatarFollowsTheLookPitch(float yaw, float pitch, float roll)
        {
            Update(Mouselook, Pose(yaw, pitch, roll));

            // the character turns a local force by its rotation: along the avatar's x is the look direction, along z is up turned by the pitch
            Vector3 x = Vector3.UnitX * m_presence.PhysicsActor.Rotation;
            double p = pitch * Math.PI / 180.0;
            Assert.That(x.Z, Is.EqualTo((float)-Math.Sin(p)).Within(1e-4f));
        }

        [Test]
        public void InMouselookAnUprightLookIsSentAsReceived()
        {
            foreach (float yaw in new[] { 0f, 90f, 200f, 300f })
            {
                Quaternion pose = Pose(yaw, 0f);
                Update(Mouselook, pose);

                Assert.That(TerseRotation(), Is.EqualTo(pose), "terse update at yaw " + yaw);
                Assert.That(FullUpdateRotation(), Is.EqualTo(pose), "full update at yaw " + yaw);
                Assert.That(m_presence.PhysicsActor.Rotation, Is.EqualTo(pose), "character at yaw " + yaw);
                Assert.That(m_presence.Rotation, Is.EqualTo(pose), "Rotation at yaw " + yaw);
            }
        }

        [TestCase(0f)]
        [TestCase(90f)]
        [TestCase(200f)]
        [TestCase(300f)]
        public void InMouselookNearStraightUpAndDownThereIsNoFlipAndNoNaN(float yaw)
        {
            List<float> pitches = new List<float> { 90f, -90f };
            for (float pitch = 79.5f; pitch < 90.0f; pitch += 0.01f)
            {
                pitches.Add(pitch);
                pitches.Add(-pitch);
            }

            foreach (float pitch in pitches)
            {
                Update(Mouselook, Pose(yaw, pitch));

                // the pitch is clamped to what a viewer can send (89.99 degrees); the heading is the yaw, never flipped
                AssertLookAt(TerseRotation(), yaw, pitch, PoleEps, "terse update at pitch " + pitch);
                AssertLookAt(FullUpdateRotation(), yaw, pitch, PoleEps, "full update at pitch " + pitch);
                AssertLookAt(m_presence.PhysicsActor.Rotation, yaw, pitch, PoleEps, "character at pitch " + pitch);
            }
        }

        [Test]
        public void InMouselookARotationThatIsNoDirectionSendsTheLastHeadingAndNoPitchNeverNaN()
        {
            Update(Mouselook, Pose(90f, 30f));
            AssertLookAt(TerseRotation(), 90f, 30f, Eps, "before");

            foreach (Quaternion broken in new[] { new Quaternion(0f, 0f, 0f, 0f), new Quaternion(float.NaN, 0f, 0f, 1f) })
            {
                m_presence.Rotation = broken;

                AssertLookAt(TerseRotation(), 90f, 0f, Eps, "terse update");
                AssertLookAt(FullUpdateRotation(), 90f, 0f, Eps, "full update");
                AssertLookAt(m_presence.PhysicsActor.Rotation, 90f, 0f, Eps, "character");
            }
        }

        [TestCase(0f, 45f)]
        [TestCase(200f, -45f)]
        public void LeavingMouselookIsLevelFromTheNextUpdate(float yaw, float pitch)
        {
            Quaternion pose = Pose(yaw, pitch, 20f);
            Update(Mouselook, pose);
            AssertLookAt(TerseRotation(), yaw, pitch, Eps, "in mouselook");

            // the viewer leaves mouselook with the same body rotation: the next update is level
            Update(0, pose);

            AssertUprightAt(TerseRotation(), yaw, Eps, "terse update");
            AssertUprightAt(FullUpdateRotation(), yaw, Eps, "full update");
            AssertUprightAt(m_presence.Rotation, yaw, Eps, "Rotation");
            AssertUprightAt(m_presence.PhysicsActor.Rotation, yaw, Eps, "character");

            // and back
            Update(Mouselook, pose);
            AssertLookAt(TerseRotation(), yaw, pitch, Eps, "in mouselook again");
        }

        [Test]
        public void EnteringOrLeavingMouselookWithoutTurningSendsAnUpdate()
        {
            m_scene.SceneContents.AddScenePresence(m_presence);   // the scene's presences are who a terse update is broadcast to
            Quaternion pose = Pose(90f, -30f);
            Update(0, Pose(0f, 0f));   // the first update of a presence is taken up by its new character
            Update(0, pose);
            AssertUprightAt(m_client.LastAvatarTerseRotation, 90f, Eps, "sent when the body turned");

            Update(Mouselook, pose);

            AssertLookAt(m_client.LastAvatarTerseRotation, 90f, -30f, Eps, "sent on entering mouselook");

            Update(0, pose);

            AssertUprightAt(m_client.LastAvatarTerseRotation, 90f, Eps, "sent on leaving mouselook");
        }

        // ---- Second Life's check 112, beta grid 2026-12-01: what a script read for the avatar

        /// <summary>The measured forward z of the avatar's rotation in each pose of the check (the Euler roll it printed is a decomposition artefact of a pure pitch).</summary>
        public static IEnumerable<TestCaseData> SecondLifeMeasurements()
        {
            yield return new TestCaseData("pose 4 mouselook level", true, 0.0f, 1.0000f).SetName("SL pose 4: mouselook level");
            yield return new TestCaseData("pose 5 mouselook looking up", true, 0.5500f, 0.8340f).SetName("SL pose 5: mouselook up, forward z 0.55, up z 0.834");
            yield return new TestCaseData("pose 6 mouselook looking down", true, -0.4720f, 0.8810f).SetName("SL pose 6: mouselook down, forward z -0.472, up z 0.881");
            yield return new TestCaseData("pose 8 flying in mouselook looking up", true, 0.6490f, 0.7600f).SetName("SL pose 8: flying in mouselook up, forward z 0.649, up z 0.76");
            yield return new TestCaseData("pose 3 third person camera orbited up", false, 0.5500f, 1.0f).SetName("SL pose 3: third person, camera up: level");
            yield return new TestCaseData("pose 2 third person camera orbited down", false, -0.4720f, 1.0f).SetName("SL pose 2: third person, camera down: level");
        }

        [TestCaseSource(nameof(SecondLifeMeasurements))]
        public void TheRotationMatchesWhatSecondLifeReportedToAScript(string pose, bool mouselook, float cameraForwardZ, float expectedUpZ)
        {
            // the viewer's body rotation looks along forward z = cameraForwardZ (a pitch of asin of it, up) at yaw 75 degrees
            float pitchUp = (float)(Math.Asin(cameraForwardZ) * 180.0 / Math.PI);
            Update(mouselook ? Mouselook : 0, Pose(75f, -pitchUp));

            Quaternion rotation = m_presence.Rotation;
            Assert.That((Vector3.UnitX * rotation).Z, Is.EqualTo(mouselook ? cameraForwardZ : 0f).Within(1e-3f), pose + ": forward z");
            Assert.That((Vector3.UnitZ * rotation).Z, Is.EqualTo(expectedUpZ).Within(3e-3f), pose + ": up z");
            Assert.That((Vector3.UnitY * rotation).Z, Is.EqualTo(0f).Within(1e-4f), pose + ": no roll");
            AssertLookAt(TerseRotation(), 75f, mouselook ? -pitchUp : 0f, Eps, pose + ": terse update");
        }

        // ---- the local force on the avatar does not follow the camera's pitch

        [TestCaseSource(nameof(Poses))]
        public void ALocalForceOnTheAvatarIsTurnedByTheYawAlone(float yaw, float pitch, float roll)
        {
            Update(0, Pose(yaw, pitch, roll));

            // the character turns a local force (and a local impulse) by its rotation: a unit along the avatar's x is the heading and along z is up, whatever the camera's pitch
            Vector3 x = Vector3.UnitX * m_presence.PhysicsActor.Rotation;
            Vector3 z = Vector3.UnitZ * m_presence.PhysicsActor.Rotation;
            float eps = Tolerance(pitch);
            Assert.That(x.X, Is.EqualTo(Heading(yaw).X).Within(eps));
            Assert.That(x.Y, Is.EqualTo(Heading(yaw).Y).Within(eps));
            Assert.That(x.Z, Is.EqualTo(0f).Within(eps));
            Assert.That(z.X, Is.EqualTo(0f).Within(eps));
            Assert.That(z.Y, Is.EqualTo(0f).Within(eps));
            Assert.That(z.Z, Is.EqualTo(1f).Within(eps));
        }

        // ---- straight up and straight down

        [TestCase(0f)]
        [TestCase(90f)]
        [TestCase(200f)]
        [TestCase(300f)]
        public void NearStraightUpAndDownTheRotationIsUprightWithNoFlipAndNoNaN(float yaw)
        {
            // from 79.5 degrees to the pole in steps of a hundredth, both ways, and the poles themselves
            List<float> pitches = new List<float> { 90f, -90f };
            for (float pitch = 79.5f; pitch < 90.0f; pitch += 0.01f)
            {
                pitches.Add(pitch);
                pitches.Add(-pitch);
            }

            foreach (float pitch in pitches)
            {
                Update(0, Pose(yaw, pitch));

                AssertUprightAt(TerseRotation(), yaw, PoleEps, "terse update at pitch " + pitch);
                AssertUprightAt(FullUpdateRotation(), yaw, PoleEps, "full update at pitch " + pitch);
                AssertUprightAt(m_presence.PhysicsActor.Rotation, yaw, PoleEps, "character at pitch " + pitch);
            }
        }

        [Test]
        public void ARotationThatIsNoDirectionSendsTheLastHeadingNeverNaN()
        {
            Update(0, Pose(90f, 0f));
            AssertUprightAt(TerseRotation(), 90f, Eps, "before");

            foreach (Quaternion broken in new[] { new Quaternion(0f, 0f, 0f, 0f), new Quaternion(float.NaN, 0f, 0f, 1f) })
            {
                m_presence.Rotation = broken;

                AssertUprightAt(TerseRotation(), 90f, Eps, "terse update");
                AssertUprightAt(FullUpdateRotation(), 90f, Eps, "full update");
                AssertUprightAt(m_presence.PhysicsActor.Rotation, 90f, Eps, "character");
            }
        }

        // ---- a mouselook flight still follows the look pitch (the rule reads the rotation as received), and the update carries the pitch too

        [TestCase(0f, 60f)]
        [TestCase(200f, -30f)]
        public void AMouselookFlightStillFollowsTheLookWhileTheUpdatesAreUpright(float yaw, float pitch)
        {
            Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_AT_POS | AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK, Pose(yaw, pitch, 20f));

            m_presence.UpdateMovement();
            Vector3 pushed = (Vector3)typeof(ScenePresence).GetField("movementvector", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(m_presence);
            double y = yaw * Math.PI / 180.0, p = pitch * Math.PI / 180.0;
            Vector3 look = new Vector3((float)(Math.Cos(p) * Math.Cos(y)), (float)(Math.Cos(p) * Math.Sin(y)), (float)-Math.Sin(p)) * AvatarBody.FlySpeed;
            Assert.That(pushed.X, Is.EqualTo(look.X).Within(Eps));
            Assert.That(pushed.Y, Is.EqualTo(look.Y).Within(Eps));
            Assert.That(pushed.Z, Is.EqualTo(look.Z).Within(Eps));
            // the flight in mouselook is reported with the look pitch, as Second Life's check 112 measured (pose 8)
            AssertLookAt(TerseRotation(), yaw, pitch, Eps, "terse update");
        }

        // ---- a seated avatar's rotation is the seat's: nothing changes

        private SceneObjectPart SeatWithTarget(Quaternion sitRotation)
        {
            SceneObjectPart part = new SceneObjectPart(m_client.AgentId, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, 25f), Quaternion.Identity, Vector3.Zero, false) { Name = "seat" };
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_scene.AddNewSceneObject(group, false);
            group.SetSitTarget(part, true, new Vector3(0f, 0f, 0.5f), sitRotation, false);
            m_presence.SetAgentPositionInfo(null, true, new Vector3(0f, 0f, 0.5f), part, part.AbsolutePosition, Vector3.Zero);
            return part;
        }

        [TestCaseSource(nameof(Poses))]
        public void ASeatedAvatarsUpdatesCarryTheSeatsRotationAsBefore(float yaw, float pitch, float roll)
        {
            Quaternion sitRotation = Pose(yaw, pitch, roll);
            SeatWithTarget(sitRotation);

            Assert.That(TerseRotation(), Is.EqualTo(sitRotation), "terse update");
            Assert.That(FullUpdateRotation(), Is.EqualTo(sitRotation), "full update");
        }

        [TestCaseSource(nameof(Poses))]
        public void ASeatedAvatarInMouselookKeepsTheSeatsRotationToo(float yaw, float pitch, float roll)
        {
            Quaternion sitRotation = Pose(yaw, pitch, roll);
            SeatWithTarget(sitRotation);
            typeof(ScenePresence).GetField("m_mouseLook", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m_presence, true);

            Assert.That(TerseRotation(), Is.EqualTo(sitRotation), "terse update");
            Assert.That(FullUpdateRotation(), Is.EqualTo(sitRotation), "full update");
        }

        [Test]
        public void ASeatedAvatarOnAnAvatarAsAPrimSeatKeepsItsBodyRotationAsBefore()
        {
            SeatWithTarget(Quaternion.Identity);
            m_presence.AvatarMovesWithPart = false;
            Quaternion tilted = Pose(200f, 60f, 20f);
            m_presence.Rotation = tilted;

            Assert.That(m_presence.Rotation, Is.EqualTo(tilted), "Rotation");
            Assert.That(TerseRotation(), Is.EqualTo(tilted), "terse update");
            Assert.That(FullUpdateRotation(), Is.EqualTo(tilted), "full update");

            typeof(ScenePresence).GetField("m_mouseLook", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m_presence, true);

            Assert.That(m_presence.Rotation, Is.EqualTo(tilted), "Rotation in mouselook");
            Assert.That(TerseRotation(), Is.EqualTo(tilted), "terse update in mouselook");
        }
    }
}
