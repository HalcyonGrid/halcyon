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

using LibreMetaverse;

namespace Halcyon.Framework
{
    /// <summary>
    /// Copy-with-one-component-changed helpers for the LibreMetaverse math and colour types.
    /// </summary>
    /// <remarks>
    /// The vector, quaternion and colour structs became immutable in LibreMetaverse 3, so a
    /// component is changed by <c>v = v.WithX(n);</c>, not <c>v.X = n;</c>.
    /// </remarks>
    public static class VectorExtensions
    {
        public static Vector2 WithX(this Vector2 v, float x) => new Vector2(x, v.Y);
        public static Vector2 WithY(this Vector2 v, float y) => new Vector2(v.X, y);

        public static Vector3 WithX(this Vector3 v, float x) => new Vector3(x, v.Y, v.Z);
        public static Vector3 WithY(this Vector3 v, float y) => new Vector3(v.X, y, v.Z);
        public static Vector3 WithZ(this Vector3 v, float z) => new Vector3(v.X, v.Y, z);

        public static Vector3d WithX(this Vector3d v, double x) => new Vector3d(x, v.Y, v.Z);
        public static Vector3d WithY(this Vector3d v, double y) => new Vector3d(v.X, y, v.Z);
        public static Vector3d WithZ(this Vector3d v, double z) => new Vector3d(v.X, v.Y, z);

        public static Vector4 WithX(this Vector4 v, float x) => new Vector4(x, v.Y, v.Z, v.W);
        public static Vector4 WithY(this Vector4 v, float y) => new Vector4(v.X, y, v.Z, v.W);
        public static Vector4 WithZ(this Vector4 v, float z) => new Vector4(v.X, v.Y, z, v.W);
        public static Vector4 WithW(this Vector4 v, float w) => new Vector4(v.X, v.Y, v.Z, w);

        public static Quaternion WithX(this Quaternion q, float x) => new Quaternion(x, q.Y, q.Z, q.W);
        public static Quaternion WithY(this Quaternion q, float y) => new Quaternion(q.X, y, q.Z, q.W);
        public static Quaternion WithZ(this Quaternion q, float z) => new Quaternion(q.X, q.Y, z, q.W);
        public static Quaternion WithW(this Quaternion q, float w) => new Quaternion(q.X, q.Y, q.Z, w);

        public static Color4 WithR(this Color4 c, float r) => new Color4(r, c.G, c.B, c.A);
        public static Color4 WithG(this Color4 c, float g) => new Color4(c.R, g, c.B, c.A);
        public static Color4 WithB(this Color4 c, float b) => new Color4(c.R, c.G, b, c.A);
        public static Color4 WithA(this Color4 c, float a) => new Color4(c.R, c.G, c.B, a);
    }
}
