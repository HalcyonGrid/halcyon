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

using System.Collections.Generic;
using System.Reflection;
using log4net;
using Nini.Config;
using OpenSim.Framework;
using LibreMetaverse;
using System;
using OpenSim.Region.Interfaces;

namespace OpenSim.Region.Physics.Manager
{
    public abstract class PhysicsScene
    {
        //private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        [Flags]
        public enum AddPrimShapeFlags
        {
            None = 0,
            Physical                    = (1 << 0),
            FromSceneStartup            = (1 << 1),
            Phantom                     = (1 << 2),
            WantsCollisionNotification  = (1 << 3),
            StartSuspended              = (1 << 4),
            Interpolate                 = (1 << 5),
            FromCrossing                = (1 << 6)
        }

        public abstract float SimulationFPS { get; }

        public abstract int SimulationFrameTimeAvg { get; }

        public abstract bool Simulating
        {
            get;
            set;
        }

        public abstract IMesher Mesher { get; }

        public abstract void Initialize(IMesher meshmerizer, IConfigSource config, UUID regionId);

        public abstract PhysicsActor AddAvatar(string avName, LibreMetaverse.Vector3 position, LibreMetaverse.Quaternion rotation, LibreMetaverse.Vector3 size, bool isFlying, LibreMetaverse.Vector3 initialVelocity);

        public abstract void RemoveAvatar(PhysicsActor actor);

        public abstract void RemovePrim(PhysicsActor prim);

        public abstract PhysicsActor AddPrimShape(string primName, AddPrimShapeFlags flags, BulkShapeData shapeData);

        /// <summary>
        /// Adds all the shapes for a prim and its children
        /// </summary>
        /// <param name="parent"></param>
        /// <param name="primName"></param>
        /// <param name="shapeData"></param>
        /// <param name="flags"></param>
        /// <returns></returns>
        public abstract void BulkAddPrimShapes(ICollection<BulkShapeData> shapeData, AddPrimShapeFlags flags);

        //public abstract ITerrainChannel


        public abstract void AddPhysicsActorTaint(PhysicsActor prim);

        public abstract void AddPhysicsActorTaint(PhysicsActor prim, TaintType taint);

        public abstract float Simulate(float timeStep, uint ticksSinceLastSimulate, uint frameNum, bool dilated);

        public abstract void GetResults();

        public abstract void SetTerrain(float[] heightMap, int revision);

        public virtual void SetStartupTerrain(float[] heightMap, int revision) { }

        public abstract void SetWaterLevel(float baseheight);

        public abstract void Dispose();

        public abstract Dictionary<uint, float> GetTopColliders();

        public abstract bool IsThreaded { get; }

        public abstract IMaterial FindMaterialImpl(Material materialEnum);

        public abstract ITerrainChannel TerrainChannel { get; set; }

        public abstract RegionSettings RegionSettings { get; set; }

        public abstract void DumpCollisionInfo();

        public abstract void SendPhysicsWindData(LibreMetaverse.Vector2[] sea, LibreMetaverse.Vector2[] gnd, LibreMetaverse.Vector2[] air,
                                                 float[] ranges, float[] maxheights);

        public abstract void RayCastWorld(LibreMetaverse.Vector3 start, LibreMetaverse.Vector3 direction,
            float distance, int hitAmounts, Action<List<ContactResult>> result);

        public abstract List<ContactResult> RayCastWorld(LibreMetaverse.Vector3 start, LibreMetaverse.Vector3 direction,
            float distance, int hitAmounts);
    }

    public struct ContactResult
    {
        public PhysicsActor CollisionActor;
        public Vector3 Normal;
        public Vector3 Position;
        public float Distance;
        public int FaceIndex;
    }

}
