/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using LibreMetaverse;
using Halcyon.Framework;

namespace Halcyon.Physics
{
    /// <summary>
    /// Conversions between LibreMetaverse math types (the simulator's) and System.Numerics (the
    /// engine binding's), and the rotation helpers the plugin has always used.
    /// </summary>
    internal static class PhysUtil
    {
        public static System.Numerics.Vector3[] OmvVectorArrayToJolt(Vector3[] omvArray)
        {
            System.Numerics.Vector3[] joltArray = new System.Numerics.Vector3[omvArray.Length];

            for (int i = 0; i < omvArray.Length; ++i)
            {
                Vector3 omvVec = omvArray[i];
                joltArray[i] = new System.Numerics.Vector3(omvVec.X, omvVec.Y, omvVec.Z);
            }

            return joltArray;
        }

        public static System.Numerics.Vector3[] FloatArrayToVectorArray(float[] floatArray)
        {
            if (floatArray.Length % 3 != 0)
                throw new InvalidOperationException("Float array size must be a multiple of 3 (X,Y,Z)");

            System.Numerics.Vector3[] ret = new System.Numerics.Vector3[floatArray.Length / 3];

            for (int i = 0, j = 0; i < floatArray.Length; i += 3, ++j)
            {
                ret[j] = new System.Numerics.Vector3(floatArray[i + 0], floatArray[i + 1], floatArray[i + 2]);
            }

            return ret;
        }

        /// <summary>
        /// To the engine. A non-finite component becomes zero: the engine must never see a NaN.
        /// </summary>
        public static System.Numerics.Vector3 OmvVectorToJolt(Vector3 vec)
        {
            vec = MakeFinite(vec);
            return new System.Numerics.Vector3(vec.X, vec.Y, vec.Z);
        }

        public static Vector3 JoltVectorToOmv(System.Numerics.Vector3 vec)
        {
            return new Vector3(vec.X, vec.Y, vec.Z);
        }

        /// <summary>
        /// To the engine. A rotation with any non-finite component becomes the identity.
        /// </summary>
        public static System.Numerics.Quaternion OmvRotationToJolt(Quaternion rot)
        {
            rot = MakeFinite(rot);
            return new System.Numerics.Quaternion(rot.X, rot.Y, rot.Z, rot.W);
        }

        public static Quaternion JoltRotationToOmv(System.Numerics.Quaternion rot)
        {
            return new Quaternion(rot.X, rot.Y, rot.Z, rot.W);
        }

        /// <summary>
        /// The farthest a placement (llSetPos, a kinematic move, a rebuilt body) may put a body from the origin on any axis, in metres.
        /// A region is 256 m on a side and the simulator's own limits are far inside this; it is
        /// there so that a body is never given a place where a 32-bit position has lost its millimetres
        /// (at 8192 m a float step is a millimetre), nor one a bug put at 1e30.
        /// </summary>
        public const float MaxPlacementCoordinate = 8192f;

        /// <summary>The length below which a rotation has no direction left to keep, and is the identity.</summary>
        private const double MinRotationLength = 1e-6;

        /// <summary>
        /// Whether a placement may put a body here: every component finite and no more than
        /// <see cref="MaxPlacementCoordinate"/> from the origin.
        /// </summary>
        public static bool IsSanePosition(Vector3 position)
        {
            return IsFinite(position.X) && IsFinite(position.Y) && IsFinite(position.Z) &&
                Math.Abs(position.X) <= MaxPlacementCoordinate &&
                Math.Abs(position.Y) <= MaxPlacementCoordinate &&
                Math.Abs(position.Z) <= MaxPlacementCoordinate;
        }

        /// <summary>
        /// A rotation a body can be given: normalised, which a placement does not leave to its callers
        /// (the engine turns an unnormalised or zero rotation into NaN). One of zero length (nearer
        /// than 1e-6) is the identity. False, and the rotation to be ignored, when a component is NaN or an infinity.
        /// </summary>
        public static bool TryNormalise(Quaternion rotation, out Quaternion normalised)
        {
            normalised = Quaternion.Identity;
            if (!IsFinite(rotation.X) || !IsFinite(rotation.Y) || !IsFinite(rotation.Z) || !IsFinite(rotation.W))
            {
                return false;
            }

            // In double, where the squares of components up to 3e38 do not overflow.
            double length = Math.Sqrt((double)rotation.X * rotation.X + (double)rotation.Y * rotation.Y +
                (double)rotation.Z * rotation.Z + (double)rotation.W * rotation.W);
            if (length < MinRotationLength)
            {
                return true;
            }

            normalised = new Quaternion((float)(rotation.X / length), (float)(rotation.Y / length), (float)(rotation.Z / length), (float)(rotation.W / length));
            return true;
        }

        private static bool IsFinite(float f)
        {
            return !float.IsNaN(f) && !float.IsInfinity(f);
        }

        public static Quaternion MakeFinite(Quaternion rotation)
        {
            if (!IsFinite(rotation.X) || !IsFinite(rotation.Y) || !IsFinite(rotation.Z) || !IsFinite(rotation.W))
            {
                return Quaternion.Identity;
            }

            return rotation;
        }

        public static Vector3 MakeFinite(Vector3 position)
        {
            if (!IsFinite(position.X))
            {
                position = position.WithX(0.0f);
            }

            if (!IsFinite(position.Y))
            {
                position = position.WithY(0.0f);
            }

            if (!IsFinite(position.Z))
            {
                position = position.WithZ(0.0f);
            }

            return position;
        }

        // This will make a 3rd version of the same algorithm (refactor later)
        public static float AngleBetween(Quaternion a, Quaternion b)
        {
            double aa   = (a.X * a.X + a.Y * a.Y + a.Z * a.Z + a.W * a.W);
            double bb   = (b.X * b.X + b.Y * b.Y + b.Z * b.Z + b.W * b.W);
            double aabb = aa * bb;
            if (aabb == 0) return 0.0f;

            double ab = (a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W);
            double quotient = (ab * ab) / aabb;
            if (quotient >= 1.0) return 0.0f;

            return (float)Math.Acos(2 * quotient - 1);
        }

        public static Quaternion RotBetween(Vector3 a, Vector3 b)
        {
            //A and B should both be normalized

            double dotProduct = Vector3.Dot(a, b);
            Vector3 crossProduct = Vector3.Cross(a, b);
            double magProduct = Vector3.Mag(a) * Vector3.Mag(b);
            double angle = Math.Acos(dotProduct / magProduct);
            Vector3 axis = Vector3.Normalize(crossProduct);
            double s = Math.Sin(angle / 2);

            double x = axis.X * s;
            double y = axis.Y * s;
            double z = axis.Z * s;
            double w = Math.Cos(angle / 2);

            if (Double.IsNaN(x) || Double.IsNaN(y) || Double.IsNaN(z) || Double.IsNaN(w))
                return new Quaternion(0.0f, 0.0f, 0.0f, 1.0f);

            return Quaternion.Normalize(new Quaternion((float)x, (float)y, (float)z, (float)w));
        }

        private static Quaternion NormalizeIfNeeded(Quaternion rot)
        {
            if (rot.W > 1) // normalization needed
            {
                float length = (float)Math.Sqrt(rot.X * rot.X + rot.Y * rot.Y +
                        rot.Z * rot.Z + rot.W * rot.W);

                rot = new Quaternion(rot.X / length, rot.Y / length, rot.Z / length, rot.W / length);
            }

            return rot;
        }

        // Returns the angle of a quaternion (see llRot2Axis for the axis)
        public static float Rot2Angle(Quaternion rot)
        {
            rot = NormalizeIfNeeded(rot);

            float angle = (float)(2 * Math.Acos(rot.W));

            return angle;
        }

        public static Quaternion AxisAngle2Rot(Vector3 axis, float angle)
        {
            double x, y, z, s, t;

            s = Math.Cos(angle / 2);
            t = Math.Sin(angle / 2); // temp value to avoid 2 more sin() calcs
            x = axis.X * t;
            y = axis.Y * t;
            z = axis.Z * t;

            return new Quaternion((float)x, (float)y, (float)z, (float)s);
        }

        public static Vector3 Rot2Axis(Quaternion rot)
        {
            double x, y, z;

            if (rot.W < 0f)
            {
                //negate to prevent NaN in sqrt after normalization is applied
                rot = Quaternion.Negate(rot);
            }

            rot = NormalizeIfNeeded(rot);

            // double angle = 2 * Math.Acos(rot.s);
            double s = Math.Sqrt(1 - rot.W * rot.W);
            if (s < 0.001)
            {
                x = 1;
                y = z = 0;
            }
            else
            {
                x = rot.X / s; // normalize axis
                y = rot.Y / s;
                z = rot.Z / s;
            }

            return new Vector3((float)x, (float)y, (float)z);
        }

        public static Vector3 Rot2Euler(Quaternion r)
        {
            Vector3 v = new Vector3(0.0f, 0.0f, 1.0f) * r;   // Z axis unit vector unaffected by Z rotation component of r.
            double m = Vector3.Mag(v);                       // Just in case v isn't normalized, need magnitude for Asin() operation later.
            if (m == 0.0) return new Vector3();
            double x = Math.Atan2(-v.Y, v.Z);
            double sin = v.X / m;
            if (sin < -0.999999 || sin > 0.999999) x = 0.0;     // Force X rotation to 0 at the singularities.
            double y = Math.Asin(sin);
            // Rotate X axis unit vector by r and unwind the X and Y rotations leaving only the Z rotation.
            // Each turn is applied to the vector in turn, as llRot2Euler's "<1,0,0> * r * qx * qy" does:
            // turning by the product of the three rotations, which this said before, is another thing.
            v = new Vector3(1.0f, 0.0f, 0.0f) * r;
            v = v * new Quaternion((float)Math.Sin(-x / 2.0), 0.0f, 0.0f, (float)Math.Cos(-x / 2.0));
            v = v * new Quaternion(0.0f, (float)Math.Sin(-y / 2.0), 0.0f, (float)Math.Cos(-y / 2.0));
            double z = Math.Atan2(v.Y, v.X);

            return new Vector3((float)x, (float)y, (float)z);
        }

        public static Quaternion Euler2Rot(Vector3 v)
        {
            float x, y, z, s;
            double c1 = Math.Cos(v.X / 2.0);
            double c2 = Math.Cos(v.Y / 2.0);
            double c3 = Math.Cos(v.Z / 2.0);
            double s1 = Math.Sin(v.X / 2.0);
            double s2 = Math.Sin(v.Y / 2.0);
            double s3 = Math.Sin(v.Z / 2.0);

            x = (float)(s1 * c2 * c3 + c1 * s2 * s3);
            y = (float)(c1 * s2 * c3 - s1 * c2 * s3);
            z = (float)(s1 * s2 * c3 + c1 * c2 * s3);
            s = (float)(c1 * c2 * c3 - s1 * s2 * s3);

            // Normalize the results to LL "lindle" precision format
            // (matching visual/viewer precision of 5 decimal places)
            Quaternion rot = Quaternion.Normalize(new Quaternion(x, y, z, s));
            return rot;
        }
    }
}
