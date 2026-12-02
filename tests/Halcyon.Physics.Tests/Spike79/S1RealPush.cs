using System;
using System.Collections.Generic;
using System.Reflection;
using JoltPhysicsSharp;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79 part 1, spike S1: with a real avatar mass and Jolt's own push and weight, do ADR physics/0005's bounds hold
    /// without its four fixes? The avatar is the production <see cref="JoltCharacter"/>, changed from the test only:
    /// - Jolt's controller is given 70 kg and a MaxStrength of 0.7 m g (480 N), and may push what it touches
    ///   (CanReceiveImpulses), so Jolt's own push and weight act;
    /// - the four fixes are off: the shove of KickOrRideOnPrim (PUSH_FORCE_PER_SPEED, PUSH_LEVER_SCALE) never runs, because
    ///   the sideways contacts with dynamic prims are taken out of the character's hit list; its weight impulse
    ///   (WEIGHT_MAX_SPEED_CHANGE) is made nothing by giving the class's own mass a token value; CONTROLLER_MASS is replaced by 70;
    /// - the ride-on logic is kept: the vertical contacts still reach KickOrRideOnPrim, which records what the avatar stands on.
    /// Nothing is asserted: the numbers are printed for ADR physics/0007.
    /// </summary>
    public partial class JoltPrimTests
    {
        private const float S1AvatarMass = 70f;
        private const float S1Gravity = 9.8f;
        private const float S1MaxStrength = 0.7f * S1AvatarMass * S1Gravity;

        private static readonly FieldInfo s_characterField = typeof(JoltCharacter).GetField("_character", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s_massField = typeof(JoltCharacter).GetField("_mass", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s_hitsField = typeof(JoltCharacter).GetField("_hits", BindingFlags.NonPublic | BindingFlags.Instance);

        /// <summary>Makes a production avatar the spike's realistic candidate (see the class comment).</summary>
        private void MakeRealistic(JoltCharacter avatar)
        {
            if (s_candidateWeight)
            {
                // The candidate of what is needed instead: Jolt's push and weight stay off (token controller mass), and
                // Halcyon's own weight is the real mass's, through KickOrRideOnPrim with its speed-change guard.
                RunSync(scene => s_massField.SetValue(avatar, S1AvatarMass));
                return;
            }

            RunSync(scene =>
            {
                CharacterVirtual controller = (CharacterVirtual)s_characterField.GetValue(avatar);
                List<CharacterContact> hits = (List<CharacterContact>)s_hitsField.GetValue(avatar);
                controller.Mass = S1AvatarMass;
                controller.MaxStrength = S1MaxStrength;
                s_massField.SetValue(avatar, 1e-6f);

                float cosSlope = (float)Math.Cos(65.0 * Math.PI / 180.0);
                CharacterVirtual.ContactAddedPersistedHandler handler = (CharacterVirtual character, in CharacterContact contact, ref CharacterContactSettings settings) =>
                {
                    if (contact.MotionTypeB != MotionType.Dynamic) return;

                    // Jolt's own push and weight.
                    settings.CanReceiveImpulses = true;

                    // No shove of KickOrRideOnPrim: the class's own handler, which ran first, added this contact.
                    if (Math.Abs(contact.ContactNormal.Z) < cosSlope && hits.Count > 0)
                    {
                        hits.RemoveAt(hits.Count - 1);
                    }
                };
                controller.OnContactAdded += handler;
                controller.OnContactPersisted += handler;
            });
        }

        /// <summary>When set, <see cref="MakeRealistic"/> makes the candidate of what is needed instead (see there).</summary>
        private static bool s_candidateWeight;

        [Test, Explicit, Category("Spike79")]
        public void Spike79_S1_CandidateHalcyonsWeightAtTheRealMass()
        {
            s_candidateWeight = true;
            try
            {
                Spike79_S1_JoltsOwnWeightOnAHoveringBoard();
                RecreateScene();
                Spike79_S1_StandAndWalkOnAFreeBoard();
                Spike79_S1_StepOntoALightBall();
            }
            finally
            {
                s_candidateWeight = false;
            }
        }

        private JoltCharacter AddRealisticStandingAvatar(float x, float y)
        {
            JoltCharacter avatar = AddAvatar(new Vector3(x, y, Ground + StandingCentre + 0.5f));
            MakeRealistic(avatar);
            Seconds(1.5f);
            return avatar;
        }

        private PushResult S1WalkInto(bool ball, float kilograms, float speed, float ballSize, int phase)
        {
            Step(phase);
            float size = ball ? ballSize : 1f;
            float volume = ball ? (float)(Math.PI / 6.0 * size * size * size) : size * size * size;
            Vector3 start = new Vector3(102f, 128f, Ground + size / 2f);
            JoltPrim prim = ball ? AddPhysicalSphere(start, size, OfDensity(kilograms / volume)) : AddPhysicalBox(start, new Vector3(size, size, size), OfDensity(kilograms / volume));
            JoltCharacter avatar = AddRealisticStandingAvatar(100f, 128f);

            PushResult result = new PushResult { Mass = prim.Mass };
            avatar.Velocity = new Vector3(speed, 0f, 0f);
            for (int i = 0; i < 150; i++)
            {
                Step(1);
                Vector3 spin = Vector3.Zero, velocity = Vector3.Zero;
                RunSync(scene => { spin = prim.BodyAngularVelocity; velocity = prim.BodyLinearVelocity; });
                result.PeakSpeed = Math.Max(result.PeakSpeed, velocity.Length());
                result.PeakSurfaceSpeed = Math.Max(result.PeakSurfaceSpeed, spin.Length() * size / 2f);
                result.PeakSpin = Math.Max(result.PeakSpin, spin.Length());
            }

            Vector3 end = PositionOf(prim);
            result.Moved = end.X - start.X;
            result.MovedAcross = end.Y - start.Y;
            return result;
        }

        [Test, Explicit, Category("Spike79")]
        public void Spike79_S1_WalkAndRunIntoBallsAndBoxes()
        {
            // e: the combined restitution of the ball (0.1) and the avatar (0.15).
            const float E = 0.125f;
            float mu = Material.CombineDynamicFriction(OfDensity(1f), Material.GROUND);
            TestContext.Out.WriteLine("MaxStrength " + S1MaxStrength + " N; mu(wood, ground) " + mu + "; box held if heavier than " + (S1MaxStrength / (mu * S1Gravity)) + " kg");
            TestContext.Out.WriteLine("kind kg speed phase | peakSpeed/v peakSurface/v peakSpin moved");

            foreach (float speed in new[] { 1.4f, 3.2f, 6.4f })
            {
                foreach (float kg in new[] { 0.001f, 0.01f, 0.28f, 1f })
                {
                    for (int phase = 0; phase < 4; phase++)
                    {
                        RecreateScene();
                        PushResult r = S1WalkInto(true, kg, speed, 0.6f, phase);
                        TestContext.Out.WriteLine(string.Format("ball {0} {1} {2} | {3:F2} {4:F2} {5:F1} {6:F2}{7}", kg, speed, phase, r.PeakSpeed / speed, r.PeakSurfaceSpeed / speed, r.PeakSpin, r.Moved,
                            (r.PeakSpeed > (1 + E) * speed || r.PeakSurfaceSpeed > (1 + E) * speed) ? "  OVER" : ""));
                    }
                }

                foreach (float kg in new[] { 10f, 50f, 125f, 300f, 1000f })
                {
                    for (int phase = 0; phase < 4; phase++)
                    {
                        RecreateScene();
                        PushResult r = S1WalkInto(false, kg, speed, 0f, phase);
                        bool held = kg > S1MaxStrength / (mu * S1Gravity);
                        bool bad = held ? r.Moved > 0.05f : r.PeakSpeed > 1.05f * speed;
                        TestContext.Out.WriteLine(string.Format("box {0} {1} {2} | {3:F2} - {4:F2} {5:F2}{6}", kg, speed, phase, r.PeakSpeed / speed, r.PeakSpin, r.Moved, bad ? "  OVER" : ""));
                    }
                }
            }
        }

        [Test, Explicit, Category("Spike79")]
        public void Spike79_S1_StepOntoALightBall()
        {
            TestContext.Out.WriteLine("kg speed phase | peakSpeed peakDown peakSpin moved");
            foreach (float speed in new[] { 1.4f, 3.2f })
            {
                foreach (float kg in new[] { 0.001f, 0.01f })
                {
                    for (int phase = 0; phase < 4; phase++)
                    {
                        RecreateScene();
                        Step(phase);
                        const float Size = 0.3f;
                        float volume = (float)(Math.PI / 6.0 * Size * Size * Size);
                        JoltPrim ball = AddPhysicalSphere(new Vector3(102f, 128f, Ground + Size / 2f), Size, OfDensity(kg / volume));
                        JoltCharacter avatar = AddRealisticStandingAvatar(100f, 128f);
                        avatar.Velocity = new Vector3(speed, 0f, 0f);
                        float peak = 0f, down = 0f, spin = 0f;
                        for (int i = 0; i < 150; i++)
                        {
                            Step(1);
                            Vector3 v = Vector3.Zero, w = Vector3.Zero;
                            RunSync(scene => { v = ball.BodyLinearVelocity; w = ball.BodyAngularVelocity; });
                            peak = Math.Max(peak, v.Length());
                            down = Math.Min(down, v.Z);
                            spin = Math.Max(spin, w.Length());
                        }

                        float moved = PositionOf(ball).X - 102f;
                        TestContext.Out.WriteLine(string.Format("{0} {1} {2} | {3:F2} {4:F2} {5:F1} {6:F2}{7}", kg, speed, phase, peak, down, spin, moved, peak >= 1f ? "  OVER" : ""));
                    }
                }
            }
        }

        [Test, Explicit, Category("Spike79")]
        public void Spike79_S1_StandAndWalkOnAFreeBoard()
        {
            // A 2 kg board 1.4 x 1.4 x 0.02 m and a 50 kg platform 2 x 2 x 0.1 m, free on the ground; both wider than the
            // ride-on size (half extent 0.625 m).
            foreach ((string name, Vector3 size, float kg) in new[] { ("board 2 kg", new Vector3(1.4f, 1.4f, 0.02f), 2f), ("platform 50 kg", new Vector3(2f, 2f, 0.1f), 50f) })
            {
                RecreateScene();
                Vector3 at = new Vector3(128f, 128f, Ground + size.Z / 2f);
                JoltPrim board = AddPhysicalBox(at, size, OfDensity(kg / (size.X * size.Y * size.Z)));
                Seconds(1f);
                float rest = PositionOf(board).Z;

                JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, Ground + size.Z + StandingCentre + 0.3f));
                MakeRealistic(avatar);

                // Standing: 3 s.
                float minZ = float.MaxValue, maxZ = float.MinValue, peakV = 0f;
                for (int i = 0; i < 200; i++)
                {
                    Step(1);
                    Vector3 p = Vector3.Zero, v = Vector3.Zero;
                    RunSync(scene => { p = board.Position; v = board.BodyLinearVelocity; });
                    if (i > 30) { minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z); peakV = Math.Max(peakV, v.Length()); }
                }

                Vector3 standEnd = PositionOf(board);
                TestContext.Out.WriteLine(string.Format("{0} standing: board z from rest {1:F4} to {2:F4} (range {3:F4}), peak speed after 0.5 s {4:F3}, drift xy {5:F3}, avatar z above board {6:F3}",
                    name, minZ - rest, maxZ - rest, maxZ - minZ, peakV, new Vector3(standEnd.X - at.X, standEnd.Y - at.Y, 0f).Length(), Where(avatar).Z - standEnd.Z));

                // Walking across at 1.4 m/s.
                avatar.Velocity = new Vector3(1.4f, 0f, 0f);
                peakV = 0f; minZ = float.MaxValue; maxZ = float.MinValue;
                for (int i = 0; i < 100; i++)
                {
                    Step(1);
                    Vector3 p = Vector3.Zero, v = Vector3.Zero;
                    RunSync(scene => { p = board.Position; v = board.BodyLinearVelocity; });
                    minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z); peakV = Math.Max(peakV, v.Length());
                }

                Vector3 walkEnd = PositionOf(board);
                TestContext.Out.WriteLine(string.Format("{0} walking 1.4 m/s: board moved x {1:F3}, peak speed {2:F3}, z range {3:F4} (lowest {4:F4} from rest)", name, walkEnd.X - standEnd.X, peakV, maxZ - minZ, minZ - rest));
            }
        }

        [Test, Explicit, Category("Spike79")]
        public void Spike79_S1_JoltsOwnWeightOnAHoveringBoard()
        {
            // A 50 kg platform held up by llSetBuoyancy(1) (no gravity); does the controller's own weight press it down?
            Vector3 size = new Vector3(2f, 2f, 0.1f);
            JoltPrim board = AddPhysicalBox(new Vector3(128f, 128f, Ground + 5f), size, OfDensity(50f / (size.X * size.Y * size.Z)));
            board.Buoyancy = 1f;
            Seconds(0.5f);
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, Ground + 5f + size.Z / 2f + StandingCentre + 0.1f));
            MakeRealistic(avatar);
            float z0 = PositionOf(board).Z;
            Seconds(1f);
            Vector3 v = Vector3.Zero;
            RunSync(scene => v = board.BodyLinearVelocity);
            TestContext.Out.WriteLine(string.Format("hovering 50 kg board under a 70 kg avatar after 1 s: moved z {0:F3}, vz {1:F3} (70 g / 50 = 13.7 m/s^2 if the whole weight acts)", PositionOf(board).Z - z0, v.Z));
        }
    }
}
