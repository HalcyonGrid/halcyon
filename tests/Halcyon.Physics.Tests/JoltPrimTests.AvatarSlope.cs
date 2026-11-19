/*
 * Copyright (c) InWorldz Halcyon Developers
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
using System.Linq;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// An avatar walking up and down a gentle slope (the walk field's mesh ramp and a ramp of a
    /// prim of about the same angle): its height, the flags and the velocity the region reports.
    /// </summary>
    public partial class JoltPrimTests
    {
        public enum RampKind { Prim, Mesh }

        /// <summary>The slope a test walks, where it starts on the ground, its slope (rise per metre) and its top, in x.</summary>
        private sealed class Slope
        {
            public float FootX, Rise, TopX;

            public float HeightAt(float x)
            {
                return Math.Max(0f, Math.Min((x - FootX) * Rise, (TopX - FootX) * Rise));
            }
        }

        /// <summary>The walk field's gentle ramp: 10 m long and 0.8 m high (4.6 degrees), foot at x = 173, as a mesh; or a slab of a prim at the same slope.</summary>
        private Slope AddGentleRamp(RampKind kind)
        {
            const float length = 10f, rise = 0.8f;
            if (kind == RampKind.Mesh)
            {
                PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
                pbs.SculptEntry = true;
                pbs.SculptType = (byte)SculptType.Mesh;
                pbs.SculptTexture = UUID.Random();
                pbs.SculptData = Halcyon.SeedBuilder.RampMesh.Build();
                Vector3 size = new Vector3(length, 3f, rise);
                pbs.Scale = size;
                BulkShapeData data = new BulkShapeData
                {
                    Pbs = pbs,
                    Position = new Vector3(178f, 150f, Ground + rise / 2f),
                    Rotation = Quaternion.Identity,
                    Size = size,
                    Material = Material.WOOD,
                };
                System.Threading.Tasks.Task<JoltPrim> add = System.Threading.Tasks.Task.Run(() => m_scene.AddPrimShape("ramp", JoltScene.AddPrimShapeFlags.FromSceneStartup, data));
                Assert.That(add.Wait(10000), Is.True);
                Assert.That(add.Result.PhyShape.Type, Is.EqualTo(ShapeType.TriMesh));
                return new Slope { FootX = 173f, Rise = rise / length, TopX = 183f };
            }

            // A slab, its top face's lower edge on the ground at x = 173, rising at the same angle.
            float angle = (float)Math.Atan2(rise, length);
            float slabLength = 12f, thickness = 0.5f;
            Quaternion pitch = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -angle);
            Vector3 alongTop = new Vector3((float)Math.Cos(angle), 0f, (float)Math.Sin(angle));
            Vector3 up = new Vector3(-(float)Math.Sin(angle), 0f, (float)Math.Cos(angle));
            Vector3 centre = new Vector3(173f, 150f, Ground) + alongTop * (slabLength / 2f) - up * (thickness / 2f);
            AddBox(centre, new Vector3(slabLength, 3f, thickness), JoltScene.AddPrimShapeFlags.FromSceneStartup, rotation: pitch);
            return new Slope { FootX = 173f, Rise = rise / length, TopX = 173f + slabLength * (float)Math.Cos(angle) };
        }

        private List<Sample> WalkOverSlope(Slope slope, out List<Sample> down, int phase)
        {
            Step(phase);    // the avatar's moves are every other step: where they fall against the steps
            JoltCharacter avatar = AddStandingAvatar(170f, 150f);
            avatar.Velocity = new Vector3(WalkInput, 0f, 0f);
            List<Sample> up = Record(avatar, 3.3f);                  // 170 to about 179, with the ramp up
            avatar.Velocity = new Vector3(-WalkInput, 0f, 0f);
            down = Record(avatar, 3.3f);
            return up;
        }
    }
}
