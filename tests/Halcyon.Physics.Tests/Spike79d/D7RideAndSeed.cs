using System;
using System.Reflection;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79d part 1, for the ADR's "What a crossing needs": a riding avatar, and a new character made on a moving platform as a crossing makes one. A physical platform 6 x 6 x 0.5 m of the given mass,
    /// held level and moved east at 1 m/s (as <c>AnAvatarRidesAPhysicalPlatformItStandsOn</c>). Today a character rides only after standing on a prim for a second (<c>CharacterRideOnBehavior</c>), and a
    /// new character is given the old one's velocity as a command, which the next agent update (no keys) replaces with nothing. The candidate rides from the first touch (the one-second rule gone: put on
    /// today's avatar by back-dating the rule's clock) and is seeded with the old one's velocity as its own (<c>_vForces</c>), not as a command.
    /// </summary>
    public partial class JoltPrimTests
    {
        private static readonly FieldInfo s79dRideOn = typeof(JoltCharacter).GetField("_rideOnBehavior", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s79dRideSince = typeof(CharacterRideOnBehavior).GetField("_timeBeganStandingOnPrim", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s79dRideOnPrim = typeof(CharacterRideOnBehavior).GetField("_standingOnPrim", BindingFlags.NonPublic | BindingFlags.Instance);

        /// <summary>Back-dates the one-second rule's clock before each move, so the avatar rides from the first touch.</summary>
        private void RideAtOnce79d(JoltCharacter avatar)
        {
            Action<JoltScene, uint> before = m79dBeforeStep;
            m79dBeforeStep = (scene, frame) =>
            {
                before?.Invoke(scene, frame);
                object ride = s79dRideOn.GetValue(avatar);
                if (s79dRideOnPrim.GetValue(ride) != null) s79dRideSince.SetValue(ride, (ulong)0);
            };
        }

        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D7_RidingAndANewCharacterOnAMovingPlatform()
        {
            TestContext.Out.WriteLine("mode platform kg case | avatar's lag behind the platform after 0.5 s, 1 s, 1.5 s, 3 s (m) | avatar's height above the deck at the end");
            foreach (bool candidate in new[] { false, true })
            {
                foreach (float kg in new[] { 1000f, 50f, 2f })
                {
                    foreach (bool newCharacter in new[] { false, true })
                    {
                        Recreate79d();
                        float density = kg / (6f * 6f * 0.5f);
                        JoltPrim platform = AddPhysicalBox(new Vector3(128f, 60f, Ground + 5f), new Vector3(6f, 6f, 0.5f), new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0f, density));
                        Vector3 velocity = new Vector3(1f, 0f, 0f);
                        m79dAfterStep = (scene, frame) =>
                        {
                            scene.World.Bodies.SetGravityFactor(platform.Body, 0f);
                            scene.World.Bodies.SetLinearAndAngularVelocity(platform.Body, PhysUtil.OmvVectorToJolt(velocity), System.Numerics.Vector3.Zero);
                        };
                        JoltCharacter avatar = AddAvatar(new Vector3(128f, 60f, Ground + 5.25f + StandingCentre + 0.05f), false, Middle79d.Mass, Middle79d.Hip);
                        if (newCharacter)
                        {
                            // the platform has been moving and the avatar riding when the new character is made (as at a border): seeded with the platform's speed
                            Seconds79d(0.2f);
                            m_scene.RemoveAvatar(avatar);
                            Vector3 at = Vector3.Zero;
                            RunSync(scene => at = PhysUtil.JoltVectorToOmv(scene.World.Bodies.GetPosition(platform.Body)));
                            System.Threading.Tasks.Task<JoltCharacter> add = System.Threading.Tasks.Task.Run(() => m_scene.AddAvatar("Test Avatar", new Vector3(at.X, at.Y, Ground + 5.25f + StandingCentre + 0.01f),
                                Quaternion.Identity, new Vector3(0f, 0f, AvatarHeight), false, candidate ? Vector3.Zero : velocity, Middle79d.Mass, Middle79d.Hip));
                            Assert.That(add.Wait(10000), Is.True);
                            avatar = add.Result;
                            if (candidate) RunSync(scene => Set79d(s79dVForces, avatar, velocity));
                            else { Step79d(2); avatar.Velocity = Vector3.Zero; }     // the first agent update with no keys
                        }
                        if (candidate) RideAtOnce79d(avatar);

                        float startPlatform = 0f, startAvatar = Where(avatar).X;
                        RunSync(scene => startPlatform = scene.World.Bodies.GetPosition(platform.Body).X);
                        var lags = new System.Collections.Generic.List<string>();
                        float t = 0f;
                        foreach (float mark in new[] { 0.5f, 1f, 1.5f, 3f })
                        {
                            while (t < mark - 1e-4f) { Step79d(1); t += JoltScene.TIMESTEP_IN_SECONDS; }
                            float p = 0f;
                            RunSync(scene => p = scene.World.Bodies.GetPosition(platform.Body).X);
                            lags.Add(((p - startPlatform) - (Where(avatar).X - startAvatar)).ToString("F2"));
                        }
                        float deck = 0f;
                        RunSync(scene => deck = scene.World.Bodies.GetPosition(platform.Body).Z + 0.25f);
                        TestContext.Out.WriteLine(string.Format("{0} {1} {2} | {3} | {4:F3}", candidate ? "candidate" : "today", kg, newCharacter ? "new character" : "standing on", string.Join(" ", lags), Where(avatar).Z - StandingCentre - deck));
                    }
                }
            }
        }
    }
}
