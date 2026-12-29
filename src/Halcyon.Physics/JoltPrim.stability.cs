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

//
// This file contains functions that ensure simulation stability and limits
//

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using JoltPhysicsSharp;
using Halcyon.Framework;

namespace Halcyon.Physics
{
    public partial class JoltPrim
    {
        private const uint CONTACTS_STAY_DEAD_FRAMES = 320; //5 seconds
        private const uint CCD_STAY_DEAD_FRAMES = 320; //5 seconds

        /// <summary>
        /// Tests for a violation of limits that can be checked before an actor has been built
        /// </summary>
        /// <param name="newPrimaryShape"></param>
        /// <param name="newChildShapes"></param>
        /// <returns></returns>
        internal bool DynamicsPrecheck(PhysicsShape newPrimaryShape, Dictionary<JoltPrim, RelatedShapes> newChildShapes)
        {
            int totalComplexity = newPrimaryShape.Complexity;

            if (newChildShapes != null)
            {
                foreach (var shape in newChildShapes)
                {
                    totalComplexity += shape.Value.ChildShape.Complexity;
                }
            }

            //check to make sure it is ok to make this physical
            if (totalComplexity > JoltPrim.MAX_DYNAMIC_COMPLEXITY)
            {
                //too complex, back out
                newPrimaryShape.DecRef();

                if (newChildShapes != null)
                {
                    foreach (var shape in newChildShapes)
                    {
                        shape.Value.ChildShape.DecRef();
                    }
                }

                this.TriggerComplexityError(String.Format("({0} of {1} convex hulls)", totalComplexity, JoltPrim.MAX_DYNAMIC_COMPLEXITY));
                return false;
            }

            return true;
        }

        /// <summary>
        /// Tests for the violation of limits that can only be determined after the actor has been built, and sees to it that the actor does not start in the ground or in something else
        /// </summary>
        /// <param name="arrived">
        /// Whether the object comes from a neighbour. It goes on from the pose it had there, on the ground as it was: it is moved only if it is in the ground here, and then onto it and no higher. Any other
        /// object that touches the ground starts 0.1 m over it.
        /// </param>
        internal void DynamicsPostcheck(bool arrived = false)
        {
            if (HasDynActor && _isPhysical)
            {
                EnforceMinimumDynamicDimensions();  //this can turn off the physical flag
                EnforceMaximumDynamicDimensions();  //this can turn off the physical flag

                if (_isPhysical)    //the above can disable the physical flag, so recheck here
                {
                    if (arrived) PutArrivalOnTheGround();
                    else EnsureObjectAboveGround();

                    PenetrationStatus penStatus = TryRezDepenetrate(!arrived);

                    switch (penStatus)
                    {
                        case PenetrationStatus.AcceptablePenetration:
                            //temporarily disable CCD to allow natural depenetration
                            TempDisableCCD();
                            break;

                        case PenetrationStatus.CriticalPenetration:
                            //kill all non-ground contacts
                            KillCurrentContacts();
                            break;
                    }
                }
            }
        }

        /// <summary>Puts an object that arrived in the ground on it (<see cref="KeepOutOfTheGround"/>); one that is only in contact with it stays where it is.</summary>
        private void PutArrivalOnTheGround()
        {
            if (KeepOutOfTheGround()) _position = PhysUtil.JoltVectorToOmv(Bodies.GetPosition(_body));
        }

        public float GetTerrainHeightAt(float x, float y)
        {
            // X/Y is Interpolated
            return _scene.TerrainChannel.CalculateHeightAt(x, y);
        }

        /// <summary>
        /// Lifts the prim to 0.1 m over the ground when it touches the ground, is in it or is under it. The ground is the physics terrain the prim collides with. A prim whose bounding box is over every
        /// heightmap vertex round it is over the ground and is not looked at further; otherwise its shape is tested against the terrain, so a prim beside a cliff or on a slope, whose box reaches
        /// over higher ground than the prim itself is on, stays where it is.
        /// </summary>
        private void EnsureObjectAboveGround()
        {
            WorldBounds bounds = GetWorldBounds();
            float bottom = bounds.Center.Z - bounds.Extents.Z;
            float highestVertex = HighestVertexAround(bounds);
            if (bottom > highestVertex) return;

            if (!InOrUnderGround(0f)) return;

            // Lifted so that its box's bottom is at the highest vertex round it, the prim is at most touching the ground; the least lift that clears it is found between none and that, and is that
            // lift exactly when the prim needs all of it (a box on level ground).
            float low = 0f;
            float high = highestVertex - bottom;
            while (high - low > 0.001f)
            {
                float mid = (low + high) * 0.5f;
                if (InOrUnderGround(mid)) low = mid;
                else high = mid;
            }

            _position = _position.WithZ(_position.Z + high + 0.1f);
            SetBodyPose();
        }

        /// <summary>How close over the terrain a prim counts as touching it: a prim set exactly on the ground is not reported as meeting it by the physics' overlap test.</summary>
        private const float TOUCHING_GROUND = 0.001f;

        /// <summary>The highest heightmap vertex of the cells the bounding box stands over: no ground under the box is higher.</summary>
        private float HighestVertexAround(WorldBounds bounds)
        {
            int yCoordMin = (int)Math.Floor(bounds.Center.Y - bounds.Extents.Y);
            int yCoordMax = (int)Math.Ceiling(bounds.Center.Y + bounds.Extents.Y);
            int xCoordMin = (int)Math.Floor(bounds.Center.X - bounds.Extents.X);
            int xCoordMax = (int)Math.Ceiling(bounds.Center.X + bounds.Extents.X);
            float highest = -100.0f;

            for (int x = xCoordMin; x <= xCoordMax; x++)
            {
                for (int y = yCoordMin; y <= yCoordMax; y++)
                {
                    highest = Math.Max(highest, (float)_scene.TerrainChannel[x, y]);
                }
            }

            return highest;
        }

        /// <summary>
        /// Whether the prim, raised by <paramref name="lift"/>, touches the terrain (is within <see cref="TOUCHING_GROUND"/> of it), is in it or is under it. A prim that does not meet the terrain
        /// is wholly over it or wholly under it, and its centre says which.
        /// </summary>
        private bool InOrUnderGround(float lift)
        {
            System.Numerics.Quaternion rotation = PhysUtil.OmvRotationToJolt(_rotation);
            System.Numerics.Vector3 position = PhysUtil.OmvVectorToJolt(_position) + new System.Numerics.Vector3(0f, 0f, lift - TOUCHING_GROUND);
            System.Numerics.Vector3 centerOfMass = position + System.Numerics.Vector3.Transform(_compound.CenterOfMass, rotation);

            List<CollideShapeResult> overlapping = new List<CollideShapeResult>();
            _scene.World.Overlap(_compound, centerOfMass, rotation, overlapping);
            foreach (CollideShapeResult hit in overlapping)
            {
                if (_scene.World.IsTerrain(hit.BodyID2)) return true;
            }

            return position.Z < PhysicsGroundAt(position.X, position.Y, position.Z);
        }

        /// <summary>The height of the physics terrain at (<paramref name="x"/>, <paramref name="y"/>), found by a ray down from well over it; <paramref name="z"/> when the ray finds none.</summary>
        private float PhysicsGroundAt(float x, float y, float z)
        {
            const float Above = 10000f;
            List<RayHit> hits = new List<RayHit>();
            _scene.World.RayCastAll(new System.Numerics.Vector3(x, y, Above), new System.Numerics.Vector3(0f, 0f, -2f * Above), hits);
            foreach (RayHit hit in hits)
            {
                if (_scene.World.IsTerrain(hit.Body)) return hit.Point.Z;
            }

            return z;
        }

        /// <summary>
        /// Temprarily turns of CCD. This is necessary to ensure the stability of the simulation
        /// when there are many prims made physical while interpenetrating
        /// </summary>
        private void TempDisableCCD()
        {
            //PhysX's filter word1 = DisableCCD
            Bodies.SetMotionQuality(_body, MotionQuality.Discrete);

            _ccdSuspendedFor = CCD_STAY_DEAD_FRAMES;
        }

        /// <summary>
        /// Turns CCD back on after being disabled due to the above disable call
        /// </summary>
        private void EnableCCD()
        {
            if (HasDynActor)
            {
                Bodies.SetMotionQuality(_body, Settings.Instance.UseCCD ? MotionQuality.LinearCast : MotionQuality.Discrete);
            }

            _ccdSuspendedFor = 0;
        }

        /// <summary>
        /// sets a flag on the shape to kill all current contacts until the next physics step
        /// </summary>
        private void KillCurrentContacts()
        {
            //the contact callback rejects them
            //while KillingNonGroundContacts is set
            if (HasActor) Bodies.InvalidateContactCache(_body);

            _contactsKilledFor = CONTACTS_STAY_DEAD_FRAMES;
        }

        /// <summary>
        /// Unsets a flag to allow contact creation to resume
        /// </summary>
        private void RestoreContactProcessing()
        {
            if (HasActor) Bodies.InvalidateContactCache(_body);

            _contactsKilledFor = 0;
        }

        /// <summary>
        /// Whether contacts of this object with anything but the ground are being rejected,
        /// for a few frames after it was made physical inside something
        /// </summary>
        internal bool KillingNonGroundContacts
        {
            get { return _contactsKilledFor != 0; }
        }

        enum PenetrationStatus
        {
            Ok,
            AcceptablePenetration,
            CriticalPenetration
        }

        /// <summary>
        /// Attempts to push an object up out of the ground to prevent
        /// physics explosions
        /// </summary>
        /// <param name="ground">Whether the ground counts as something the object is in: not for one that arrived lying on it.</param>
        /// <returns></returns>
        private PenetrationStatus TryRezDepenetrate(bool ground)
        {
            const float PUSH_FACTOR_START = 0.01f;
            float pushFactor = PUSH_FACTOR_START;
            bool foundOverlap = false;
            bool foundCriticalOverlap = false;

            RunDepenetrateCycle(ground, ref pushFactor, ref foundOverlap, ref foundCriticalOverlap);

            if (!foundOverlap && !foundCriticalOverlap)
            {
                return PenetrationStatus.Ok;
            }

            if (foundCriticalOverlap)
            {
                return PenetrationStatus.CriticalPenetration;
            }

            return PenetrationStatus.AcceptablePenetration;
        }

        private void RunDepenetrateCycle(bool ground, ref float pushFactor, ref bool foundOverlap, ref bool foundCriticalOverlap)
        {
            const int MAX_ITERATIONS = 6;
            const int MAX_OVERLAPS = 32;

            LibreMetaverse.Vector3 offset = LibreMetaverse.Vector3.Zero;

            int iterOverlaps = 0;

            for (int i = 0; i < MAX_ITERATIONS; i++)
            {
                iterOverlaps = 0;
                foundOverlap = false;
                foundCriticalOverlap = false;
                // PhysX tested each shape of the object in turn; Jolt tests the compound, and
                // reports a hit per pair of overlapping sub-shapes, which counts the same way.
                // PHYSX DIFFERENCE: PhysX gave up (a critical penetration) when an overlap was
                // too deep for it to compute; Jolt always computes one, so that case is gone and
                // a deeply buried object is pushed up like any other.
                System.Numerics.Quaternion rotation = PhysUtil.OmvRotationToJolt(_rotation);
                System.Numerics.Vector3 centerOfMass = PhysUtil.OmvVectorToJolt(_position + offset)
                    + System.Numerics.Vector3.Transform(_compound.CenterOfMass, rotation);

                List<CollideShapeResult> overlapping = new List<CollideShapeResult>();
                _scene.World.Overlap(_compound, centerOfMass, rotation, overlapping);

                foreach (var oshape in overlapping)
                {
                    if (oshape.BodyID2 != _body && (ground || !_scene.World.IsTerrain(oshape.BodyID2)))
                    {
                        iterOverlaps++;
                        foundOverlap = true;
                        if (iterOverlaps > MAX_OVERLAPS)
                        {
                            foundCriticalOverlap = true;
                            break;
                        }
                    }
                }

                if (iterOverlaps > 0 && i + 1 < MAX_ITERATIONS)
                {
                    offset += new LibreMetaverse.Vector3(0f, 0f, pushFactor);
                    pushFactor *= 2.0f;
                }
                else
                {
                    break;
                }
            }

            if (iterOverlaps == 0 && offset != LibreMetaverse.Vector3.Zero)
            {
                _position = _position + offset;
                SetBodyPose();
                foundOverlap = false;
            }
            else if (iterOverlaps == 0 && offset == LibreMetaverse.Vector3.Zero)
            {
                foundOverlap = false;
            }
            else if (iterOverlaps < MAX_OVERLAPS)
            {
                foundOverlap = true;
                foundCriticalOverlap = false;
            }
            else
            {
                foundOverlap = true;
                foundCriticalOverlap = true;
            }

        }

        private void EnforceMinimumDynamicDimensions()
        {
            WorldBounds bounds = GetWorldBounds();

            float xsz = bounds.Extents.X * 2.0f;
            float ysz = bounds.Extents.Y * 2.0f;
            float zsz = bounds.Extents.Z * 2.0f;

            //prevent the creation of esentially 1 dimensional physicals
            int dimsTooSmall = 0;
            if (xsz < MIN_SIZE_FOR_DYNAMIC)
            {
                dimsTooSmall++;
            }

            if (ysz < MIN_SIZE_FOR_DYNAMIC)
            {
                dimsTooSmall++;
            }

            if (zsz < MIN_SIZE_FOR_DYNAMIC)
            {
                dimsTooSmall++;
            }

            if (dimsTooSmall >= 2)
            {
                //object is too small to be dynamic. set kinematic
                _isPhysical = false;
                SetKinematicFlag(true);
            }
        }

        private void EnforceMaximumDynamicDimensions()
        {
            WorldBounds bounds = GetWorldBounds();

            float xsz = bounds.Extents.X * 2.0f;
            float ysz = bounds.Extents.Y * 2.0f;
            float zsz = bounds.Extents.Z * 2.0f;

            //prevent ridiculous sized dynamics
            if (xsz > MAX_PHSYICAL_DIMENSION * 2.0f ||
                ysz > MAX_PHSYICAL_DIMENSION * 2.0f ||
                zsz > MAX_PHSYICAL_DIMENSION * 2.0f)
            {
                //object is too large to be dynamic. set kinematic
                _isPhysical = false;
                SetKinematicFlag(true);
                return;
            }

            int dimsTooLarge = 0;
            if (xsz > MAX_PHSYICAL_DIMENSION)
            {
                dimsTooLarge++;
            }

            if (ysz > MAX_PHSYICAL_DIMENSION)
            {
                dimsTooLarge++;
            }

            if (zsz > MAX_PHSYICAL_DIMENSION)
            {
                dimsTooLarge++;
            }

            if (dimsTooLarge >= 2)
            {
                //object is too large to be dynamic. set kinematic
                _isPhysical = false;
                SetKinematicFlag(true);
                return;
            }
        }
    }
}
