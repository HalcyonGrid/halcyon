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

using LibreMetaverse;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Halcyon.Framework
{
    public class Telehub
    {
        /// <summary>
        ///     Name of the teleHUB object
        /// </summary>
        public string Name = String.Empty;

        /// <summary>
        ///     UUID of the teleHUB object
        /// </summary>
        public UUID ObjectUUID = UUID.Zero;

        /// <summary>
        ///     Region UUID
        /// </summary>
        public UUID RegionID = UUID.Zero;

        /// <summary>
        ///     Positions users will spawn at in order of creation: each an offset from <see cref="TelehubLoc"/> in the world frame (the region's axes), as every release has stored them.
        ///     Use <see cref="SpawnRegionPosition"/> for where a visitor lands and <see cref="ViewerFrameOffset"/> for what the viewer is told.
        /// </summary>
        public List<Vector3> SpawnPos = new List<Vector3>();

        /// <summary>
        ///     Position of the telehub in the region
        /// </summary>
        public Vector3 TelehubLoc;

        /// <summary>
        ///     Rotation of the telehub's object in the region when it was connected
        /// </summary>
        public Quaternion TelehubRot;

        /// <summary>The telehub's rotation as the helpers use it: an all-zero quaternion (what a row with no rotation reads as) is no rotation.</summary>
        public Quaternion EffectiveRotation
        {
            get { return TelehubRot.X == 0f && TelehubRot.Y == 0f && TelehubRot.Z == 0f && TelehubRot.W == 0f ? Quaternion.Identity : TelehubRot; }
        }

        /// <summary>The region position of a stored spawn point. A stored offset is in the world frame: the offset from the telehub's position.</summary>
        public Vector3 SpawnRegionPosition(Vector3 offset)
        {
            return TelehubLoc + offset;
        }

        /// <summary>The offset the viewer's telehub window is told for a stored one, when it draws the telehub at <see cref="TelehubLoc"/> turned by <see cref="EffectiveRotation"/>.</summary>
        public Vector3 ViewerFrameOffset(Vector3 offset)
        {
            return ViewerFrameOffset(offset, TelehubLoc, EffectiveRotation);
        }

        /// <summary>
        ///     The offset the viewer's telehub window is told for a stored one. The viewer draws <c>position + told offset * rotation</c>, where the position and rotation are those of the telehub's object
        ///     when it knows it (and those in the message otherwise), so it is told <c>(landing place - position) * conjugate(rotation)</c>.
        /// </summary>
        public Vector3 ViewerFrameOffset(Vector3 offset, Vector3 drawnFrom, Quaternion drawnRotation)
        {
            return (SpawnRegionPosition(offset) - drawnFrom) * Quaternion.Conjugate(drawnRotation);
        }

        public string BuildFromList(List<Vector3> SpawnPos)
        {
            return SpawnPos.Aggregate(String.Empty, (current, Pos) => current + (Pos.ToString() + "\n"));
        }

        public static List<Vector3> BuildToList(string SpawnPos)
        {
            if (String.IsNullOrWhiteSpace(SpawnPos))
                return new List<Vector3>();
            return (from Pos in SpawnPos.Split('\n') where !String.IsNullOrEmpty(Pos) select Vector3.Parse(Pos)).ToList();
        }
    }
}
