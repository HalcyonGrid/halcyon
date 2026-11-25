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
using System.Collections.Generic;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Meshing
{
    internal partial class MeshingStage
    {
        /// <summary>
        /// Command to retrieve a mesh from the meshing stage
        /// </summary>
        internal struct MeshingQueueItem : IMeshingQueueItem
        {
            public string PrimName;
            public Halcyon.Framework.PrimitiveBaseShape Shape;
            public LibreMetaverse.Vector3 Size;
            public float LOD;
            public MeshingCompleteDelegate CompletedDelegate;
            public bool IsDynamic;
            public byte[] SerializedShapes;
            public bool FromCrossing;

            public void Execute(MeshingStage meshingStage)
            {
                //short circuit null shapes
                if (Shape.PreferredPhysicsShape == LibreMetaverse.PhysicsShapeType.None)
                {
                    this.CompletedDelegate(PhysicsShape.Null);
                    return;
                }

                ulong meshHash = Shape.GetMeshKey(Size, MeshingStage.SCULPT_MESH_LOD);

                //check to see if we have this shape in the cache
                PhysicsShape phyShape;
                if (meshingStage.TryGetCachedShape(meshHash, Shape, IsDynamic, out phyShape))
                {
                    phyShape.AddRef();

                    //we are done here, call back to caller
                    this.CompletedDelegate(phyShape);

                    return;
                }

                int meshingBegan = Environment.TickCount;

                var bestShape = ShapeDeterminer.FindBestShape(Shape, IsDynamic);

                //first try to extract serialized shapes 
                if (!TryExtractSerializedShapes(meshingStage, meshHash, bestShape))
                {
                    //failure, generate
                    GenerateShapes(meshingStage, meshHash, bestShape);
                }

                if (Settings.Instance.InstrumentMeshing)
                {
                    m_log.InfoFormat("[STATS]: PHYSICS_MESHING_TIME,{0},{1}", bestShape, Environment.TickCount - meshingBegan);
                }
            }

            private bool TryExtractSerializedShapes(MeshingStage meshingStage, ulong meshHash, ShapeType bestShape)
            {
                if (SerializedShapes == null) return false;
                if (bestShape != ShapeType.TriMesh && bestShape != ShapeType.DecomposedConvexHulls && bestShape != ShapeType.SingleConvex) return false; //we only handle these types

                PhysicsShape phyShape;
                if (!PhysicsShape.TryDeserialize(SerializedShapes, bestShape, meshHash, out phyShape))
                {
                    // Includes shapes serialized by the PhysX engine, which are kept in stored
                    // objects and cannot be read here; the prim is meshed again.
                    m_log.Debug("[Halcyon.Physics]: Serialized shape not usable, meshing again");
                    return false;
                }

                meshingStage.SetMassVolume(phyShape, PrimName, Shape, Size);
                phyShape.AddRef();

                //complex shapes are cached
                meshingStage.CacheShape(meshHash, phyShape, bestShape);

                this.CompletedDelegate(phyShape);
                return true;
            }

            private void GenerateShapes(MeshingStage meshingStage, ulong meshHash, ShapeType bestShape)
            {
                //if we've gotten here, and this is from a crossing, we must have the 
                //serialized physics shape data. if for whatever reason we don't, we
                //need to fall back to a basic shape to prevent the crossing from 
                //trying to pull assets while we're trying to move an object to the
                //new region
                if (FromCrossing)
                {
                    bestShape = ShapeType.PrimitiveBox;
                }

                switch (bestShape)
                {
                    case ShapeType.PrimitiveBox:
                    case ShapeType.PrimitiveSphere:
                        this.GenerateBasicShapeAndComplete(meshingStage, meshHash);
                        break;

                    case ShapeType.DecomposedConvexHulls:
                        this.GenerateConvexSetAndComplete(meshingStage, meshHash);
                        break;

                    case ShapeType.TriMesh:
                        this.GenerateTrimeshAndComplete(meshingStage, meshHash);
                        break;

                    case ShapeType.SingleConvex:
                        this.GenerateSingleConvexAndComplete(meshingStage, meshHash);
                        break;

                    case ShapeType.Null:
                        this.CompletedDelegate(PhysicsShape.Null);
                        break;

                    default:
                        throw new ArgumentException("Unable to generate an appropriate physics shape for the given parameters");
                }
            }

            private void GenerateSingleConvexAndComplete(MeshingStage meshingStage, ulong meshHash)
            {
                PhysicsShape phyShape = meshingStage.GenerateBasicConvexHull(PrimName, Shape, Size, MeshingStage.SCULPT_MESH_LOD, IsDynamic, meshHash);

                CacheOrFallBackAndComplete(meshingStage, meshHash, phyShape, ShapeType.SingleConvex);
            }

            private void GenerateTrimeshAndComplete(MeshingStage meshingStage, ulong meshHash)
            {
                PhysicsShape phyShape = meshingStage.GenerateTrimeshShape(PrimName, Shape, Size, MeshingStage.SCULPT_MESH_LOD, IsDynamic, meshHash);

                CacheOrFallBackAndComplete(meshingStage, meshHash, phyShape, ShapeType.TriMesh);
            }

            private void GenerateConvexSetAndComplete(MeshingStage meshingStage, ulong meshHash)
            {
                //we need to mesh this object into convex hulls appropriate for dynamic objects
                PhysicsShape phyShape = meshingStage.GenerateComplexShape(meshHash, PrimName, Shape, Size, MeshingStage.SCULPT_MESH_LOD, IsDynamic);

                CacheOrFallBackAndComplete(meshingStage, meshHash, phyShape, ShapeType.DecomposedConvexHulls);
            }

            private void CacheOrFallBackAndComplete(MeshingStage meshingStage, ulong meshHash, PhysicsShape phyShape, ShapeType cachedAs)
            {
                if (phyShape == null)
                {
                    //meshing  or one of its prereq steps failed, generate a bounding box
                    //basic shapes are not cached
                    phyShape = meshingStage.GenerateBoxShape(Shape, meshHash);
                }
                else
                {
                    meshingStage.SetMassVolume(phyShape, PrimName, Shape, Size);
                    phyShape.AddRef();

                    //complex shapes are cached
                    meshingStage.CacheShape(meshHash, phyShape, cachedAs);
                }

                //we are done here, call back to caller
                this.CompletedDelegate(phyShape);
            }

            private void GenerateBasicShapeAndComplete(MeshingStage meshingStage, ulong meshHash)
            {
                PhysicsShape phyShape = meshingStage.GenerateBasicShape(Shape, meshHash);

                //basic shapes are not cached

                //we are done here, call back to caller
                this.CompletedDelegate(phyShape);
            }
        }



        /// <summary>
        /// Command to indicate to the meshing stage that the given shape is no longer referenced
        /// by a prim
        /// </summary>
        internal struct UnrefShapeItem : IMeshingQueueItem
        {
            public PhysicsShape Shape;
            public bool Dynamic;

            public void Execute(MeshingStage meshingStage)
            {
                if (Shape != null && Shape.DecRef() == 0)
                {
                    if (Shape.Type == ShapeType.PrimitiveBox || Shape.Type == ShapeType.PrimitiveSphere
                        || Shape.Type == ShapeType.Null)
                    {
                        //primitive shapes are not cached
                        Shape.Dispose();
                    }
                    else
                    {
                        meshingStage.UncacheShape(Shape.Hash, Shape, Shape.Type);
                    }
                }
            }
        }
    }
}
