using System;
using System.Collections.Generic;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79d part 1, spike D5: the walk field's elevator (B 176, 118): a non-physical platform 2.5 x 2.5 x 0.2 m that the seed's mover script moves 3 m up in ten <c>llSetPos</c> steps of 0.3 m, one
    /// every 0.2 s (the function's script delay), and back down the same way. Each step is a placement (ADR physics/0005, Amendment 2026-11-18): the platform has no speed. The avatar's position against
    /// the floor's is recorded at every physics step, today and with the candidate: a still avatar standing on a placed platform takes the platform's displacement of the step as its own, with its next
    /// move (put on today's avatar from the test as <c>_pushedBy</c>, the displacement a move carries).
    /// </summary>
    public partial class JoltPrimTests
    {
        private struct ElevatorSample79d
        {
            public float Time, Floor, Feet, ReportedVz;
            public bool OnGround;
        }

        private List<ElevatorSample79d> RideElevator79d(bool candidate, out int terse)
        {
            Recreate79d();
            Vector3 home = new Vector3(128f, 128f, Ground + 0.1f);
            JoltPrim platform = AddBox(home, new Vector3(2.5f, 2.5f, 0.2f), JoltScene.AddPrimShapeFlags.None);
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, Ground + 0.2f + StandingCentre + 0.3f), false, Middle79d.Mass, Middle79d.Hip);
            int updates = 0;
            avatar.OnRequestTerseUpdate += () => updates++;
            Seconds79d(1.5f);
            updates = 0;

            Vector3 placedBy = Vector3.Zero;
            var samples = new List<ElevatorSample79d>();
            float t = 0f, floorZ = home.Z + 0.1f;
            // the script: ten steps out, 0.2 s apart, then wait (its 5 s timer) and ten steps back
            var schedule = new List<(float at, float z)>();
            for (int i = 1; i <= 10; i++) schedule.Add((0.2f * (i - 1), 0.3f * i));
            for (int i = 1; i <= 10; i++) schedule.Add((5f + 0.2f * (i - 1), 3f - 0.3f * i));
            int next = 0;
            for (int frame = 0; frame < (int)(8f / JoltScene.TIMESTEP_IN_SECONDS); frame++)
            {
                if (next < schedule.Count && t >= schedule[next].at - 1e-4f)
                {
                    float z = home.Z + schedule[next].z;
                    float delta = z - (platform.Position.Z);
                    platform.Position = new Vector3(home.X, home.Y, z);
                    floorZ = z + 0.1f;
                    if (candidate)
                    {
                        RunSync(scene =>
                        {
                            Vector3 at = avatar.Position;
                            bool onIt = avatar.CollidingGround && Math.Abs(at.X - home.X) < 1.25f && Math.Abs(at.Y - home.Y) < 1.25f
                                && Math.Abs(at.Z - StandingCentre - (floorZ - delta)) < 0.1f && Get79d(s79dVTarget, avatar) == Vector3.Zero;
                            if (onIt) Set79d(s79dPushedBy, avatar, Get79d(s79dPushedBy, avatar) + new Vector3(0f, 0f, delta));
                        });
                    }
                    next++;
                }
                Step79d(1);
                t += JoltScene.TIMESTEP_IN_SECONDS;
                Vector3 velocity = Vector3.Zero;
                RunSync(scene => velocity = avatar.Velocity);
                samples.Add(new ElevatorSample79d { Time = t, Floor = floorZ, Feet = Where(avatar).Z - StandingCentre, OnGround = avatar.CollidingGround, ReportedVz = velocity.Z });
            }
            terse = updates;
            return samples;
        }

        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D5_TheElevator()
        {
            foreach (bool candidate in new[] { false, true })
            {
                List<ElevatorSample79d> s = RideElevator79d(candidate, out int terse);
                // the rise (0 to 2.2 s) and the fall (5 to 7.2 s): the feet against the floor, the times the ground was lost, the reported vertical speed
                foreach ((string name, float from, float to) phase in new[] { ("up", 0f, 2.4f), ("top", 2.4f, 5f), ("down", 5f, 7.4f) })
                {
                    float lo = float.MaxValue, hi = float.MinValue, peakUp = 0f, peakDown = 0f;
                    int lost = 0;
                    bool was = true;
                    foreach (ElevatorSample79d x in s)
                    {
                        if (x.Time < phase.from || x.Time >= phase.to) continue;
                        float gap = x.Feet - x.Floor;
                        lo = Math.Min(lo, gap);
                        hi = Math.Max(hi, gap);
                        peakUp = Math.Max(peakUp, x.ReportedVz);
                        peakDown = Math.Min(peakDown, x.ReportedVz);
                        if (was && !x.OnGround) lost++;
                        was = x.OnGround;
                    }
                    TestContext.Out.WriteLine(string.Format("{0} {1}: feet less floor {2:F3} to {3:F3} m | ground lost {4} times | reported vz {5:F2} to {6:F2} m/s", candidate ? "candidate" : "today", phase.name, lo, hi, lost, peakDown, peakUp));
                }
                TestContext.Out.WriteLine((candidate ? "candidate" : "today") + ": terse updates asked in 8 s: " + terse);

                if (!candidate)
                {
                    // the first two steps up and down, step by step
                    foreach (ElevatorSample79d x in s)
                    {
                        if ((x.Time > 0f && x.Time < 0.45f) || (x.Time > 5f && x.Time < 5.45f))
                            TestContext.Out.WriteLine(string.Format("  t {0:F3} floor {1:F3} feet {2:F3} gap {3:F3} ground {4} vz {5:F2}", x.Time, x.Floor - Ground, x.Feet - Ground, x.Feet - x.Floor, x.OnGround, x.ReportedVz));
                    }
                }
            }
        }
    }
}
