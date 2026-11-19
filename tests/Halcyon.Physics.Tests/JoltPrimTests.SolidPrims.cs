using System;
using System.Collections.Generic;
using System.Linq;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Avatars against solid prims that are not boxes: whether a body can get into the volume of a
    /// closed solid (the visual mesh is the oracle), how it climbs a twisted side, and whether the
    /// hole of a hollow prim is a hole.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>Where the solid prims of these tests stand, and how big they are.</summary>
        private static readonly Vector3 SolidAt = new Vector3(100f, 100f, Ground + 1f);

        private JoltPrim AddStaticPrim(PrimitiveBaseShape pbs, Vector3 position, Quaternion? rotation = null, byte[] serializedShape = null)
        {
            BulkShapeData data = new BulkShapeData
            {
                Pbs = pbs,
                Position = position,
                Rotation = rotation ?? Quaternion.Identity,
                Size = pbs.Scale,
                Material = Material.WOOD,
                SerializedShapes = serializedShape,
            };

            System.Threading.Tasks.Task<JoltPrim> add = System.Threading.Tasks.Task.Run(() => m_scene.AddPrimShape("solid", JoltScene.AddPrimShapeFlags.FromSceneStartup, data));
            Assert.That(add.Wait(10000), Is.True, "AddPrimShape did not finish");
            WaitFor(add.Result);
            return add.Result;
        }

        private static System.Numerics.Vector3 Num(Vector3 v) { return new System.Numerics.Vector3(v.X, v.Y, v.Z); }

        /// <summary>What one avatar did against a solid prim: how high it got, and whether its centre was ever inside the volume.</summary>
        private sealed class WalkResult
        {
            public float HighestCentre = float.MinValue;
            public float FinalZ;
            public int FramesInside;
            public Vector3 FirstInside;
            public Vector3 Final;
        }

        /// <summary>
        /// An avatar standing on the ground <paramref name="startDistance"/> metres from the prim's centre
        /// at <paramref name="degrees"/> round it walks at its centre for <paramref name="seconds"/>, then
        /// at the prim's edge, sampling the capsule's centre every frame against the visual mesh.
        /// </summary>
        private WalkResult WalkAt(PrimOracle oracle, Vector3 primAt, Quaternion primRotation, float degrees, float startDistance, float seconds, bool run = false, float aimOffset = 0f)
        {
            float rad = degrees * Utils.DEG_TO_RAD;
            Vector3 toward = new Vector3(-(float)Math.Cos(rad), -(float)Math.Sin(rad), 0f);
            Vector3 side = new Vector3(-toward.Y, toward.X, 0f);
            Vector3 start = new Vector3(primAt.X - toward.X * startDistance, primAt.Y - toward.Y * startDistance, Ground + StandingCentre + 0.05f) + side * aimOffset;

            JoltCharacter avatar = AddAvatar(start);
            avatar.SetAlwaysRun = run;
            Seconds(1f);
            avatar.Velocity = toward * 2f;

            // The mesh is in the prim's frame; bring the sample into it.
            System.Numerics.Quaternion inverse = System.Numerics.Quaternion.Inverse(new System.Numerics.Quaternion(primRotation.X, primRotation.Y, primRotation.Z, primRotation.W));

            WalkResult result = new WalkResult();
            int frames = (int)(seconds / JoltScene.TIMESTEP_IN_SECONDS);
            for (int i = 0; i < frames; i++)
            {
                Step(1);
                Vector3 p = Where(avatar);
                result.HighestCentre = Math.Max(result.HighestCentre, p.Z);
                if (Trace && i % 12 == 0) TestContext.Out.WriteLine("  t {0:F2} r {1:F2} z {2:F2}", i * JoltScene.TIMESTEP_IN_SECONDS, Math.Sqrt((p.X - primAt.X) * (p.X - primAt.X) + (p.Y - primAt.Y) * (p.Y - primAt.Y)), p.Z - Ground);
                System.Numerics.Vector3 local = System.Numerics.Vector3.Transform(Num(p - primAt), inverse);
                if (oracle.Contains(local))
                {
                    if (result.FramesInside++ == 0) result.FirstInside = p;
                }
            }

            result.Final = Where(avatar);
            result.FinalZ = result.Final.Z;
            m_scene.RemoveAvatar(avatar);
            Seconds(0.2f);
            return result;
        }

        private bool Trace;

        private void Report(string what, WalkResult r)
        {
            TestContext.Out.WriteLine("{0,-28} highest centre {1,6:F2} above ground, final {2}, frames inside {3} first {4}", what, r.HighestCentre - Ground, r.Final, r.FramesInside, r.FirstInside);
        }

    }
}
