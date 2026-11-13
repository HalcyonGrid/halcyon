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

using System.Numerics;
using ProtoBuf;

namespace Halcyon.Physics.Meshing
{
    /// <summary>
    /// One convex hull of a convex decomposition: its points, unscaled until <see cref="Scale"/>
    /// is applied. The protobuf contract is the format of the on-disk hull cache.
    /// </summary>
    /// <remarks>
    /// This was HacdConvexHull, next to the P/Invokes of the native HACD decomposer
    /// (FlatHACD.dll, Windows only). The decomposer is gone (ADR physics/0002); every
    /// decomposition is done by the managed one in ConvexDecompositionDotNet
    /// (<see cref="RatcliffACD"/>). Hulls HACD left in an existing cache file are still valid
    /// points and are used as they are.
    /// </remarks>
    [ProtoContract]
    internal class ConvexHull
    {
        [ProtoMember(1, IsRequired = true)]
        public float[] _rawVerts;

        public Vector3[] Vertices;

        [ProtoMember(2, IsRequired=true)]
        public int[] Indicies;

        public static void Scale(LibreMetaverse.Vector3 scale, ConvexHull[] hulls)
        {
            Vector3 factor = new Vector3(scale.X, scale.Y, scale.Z);

            foreach (ConvexHull hull in hulls)
            {
                Vector3[] vertices = hull.Vertices;
                for (int i = 0; i < vertices.Length; ++i)
                {
                    vertices[i] = vertices[i] * factor;
                }
            }
        }

        public void FillVerticesFromRaw()
        {
            Vertices = PhysUtil.FloatArrayToVectorArray(_rawVerts);
            _rawVerts = null;
        }

        public static ConvexHull[] CloneHullArray(ConvexHull[] hulls)
        {
            ConvexHull[] retHulls = new ConvexHull[hulls.Length];
            for (int i = 0; i < hulls.Length; ++i)
            {
                ConvexHull nextHull = hulls[i];

                ConvexHull newHull = new ConvexHull();
                newHull.Indicies = nextHull.Indicies == null ? null : (int[])nextHull.Indicies.Clone();
                newHull.Vertices = (Vector3[])nextHull.Vertices.Clone();

                retHulls[i] = newHull;
            }

            return retHulls;
        }
    }
}
