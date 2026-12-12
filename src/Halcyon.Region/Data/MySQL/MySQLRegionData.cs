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

using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using log4net;
using MySqlConnector;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// A MySQL Interface for the Region Server
    /// </summary>
    public class MySQLDataStore : IRegionDataStore
    {
        //fron scriptbaseclass.  moved here so I dont have to create a circular reference
        private const int PERMISSION_DEBIT = 2;

        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private string m_ConnectionString;

        private object m_PrimDBLock = new object();

        public void Initialize(string connectionString)
        {
            m_ConnectionString = connectionString;
        }

        private int m_checkedCharacterSet;

        private MySqlConnection GetConnection()
        {
            var conn = new MySqlConnection(m_ConnectionString);
            conn.Open();

            // Once, on the connection this first use already opened (Initialize opens none: a region starts on a database that is not up yet).
            if (Interlocked.Exchange(ref m_checkedCharacterSet, 1) == 0)
                WarnIfTextIsThreeBytes(conn);

            return conn;
        }

        /// <summary>
        /// A resident's text in this region's database is utf8mb4 since region upgrade 1 (brief 42). On a database that has not had it an
        /// emoji in a prim's or a parcel's text is stored as a question mark (or the write is refused in a strict sql_mode): nothing refuses
        /// to start, the operator is told once. Any failure of the check is ignored; it must never fail a region.
        /// </summary>
        private void WarnIfTextIsThreeBytes(MySqlConnection conn)
        {
            try
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'prims' " +
                        "AND column_name = 'Name' AND character_set_name <> 'utf8mb4'";
                    if (Convert.ToInt64(cmd.ExecuteScalar()) != 0)
                    {
                        m_log.Warn("[REGION DB]: Residents' text in this region's database is stored three bytes a character: an emoji in an object's or a parcel's text is replaced by '?' " +
                            "(or the write is refused in a strict sql_mode). Run `hc-database --upgrade --type rdb --schema NAME` on this database with an administrative account (docs/database.md).");
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>For the tests: what runs a statement instead of the command's own execute, to make a statement fail without a server. Null in a running region.</summary>
        internal Func<MySqlCommand, IDataReader> ReaderExecutor;

        /// <summary>For the tests: as <see cref="ReaderExecutor"/>, for a statement that returns no rows.</summary>
        internal Action<MySqlCommand> NonQueryExecutor;

        private IDataReader ExecuteReader(MySqlCommand c)
        {
            IDataReader r = null;
            bool errorSeen = false;

            while (true)
            {
                try
                {
                    r = ReaderExecutor != null ? ReaderExecutor(c) : c.ExecuteReader();
                }
                catch (Exception)
                {
                    if (!errorSeen)
                    {
                        errorSeen = true;
                        continue;
                    }
                    throw;
                }

                break;
            }

            return r;
        }

        private void ExecuteNonQuery(MySqlCommand c)
        {
            bool errorSeen = false;

            while (true)
            {
                try
                {
                    if (NonQueryExecutor != null)
                        NonQueryExecutor(c);
                    else
                        c.ExecuteNonQuery();
                }
                catch (Exception)
                {
                    if (!errorSeen)
                    {
                        errorSeen = true;
                        continue;
                    }
                    throw;
                }

                break;
            }
        }

        public void Dispose() {}

        // The prims insert and its update list: the damage, damage type and health columns are last in each (handoff brief 123 item B6 stage 1; the linkset data column came with brief 105 batch S2-1).
        internal const string PrimInsertPrefix =
            "INSERT INTO prims (" +
                "UUID, CreationDate, " +
                "Name, Text, Description, " +
                "SitName, TouchName, ObjectFlags, " +
                "OwnerMask, NextOwnerMask, GroupMask, " +
                "EveryoneMask, BaseMask, PositionX, " +
                "PositionY, PositionZ, GroupPositionX, " +
                "GroupPositionY, GroupPositionZ, VelocityX, " +
                "VelocityY, VelocityZ, AngularVelocityX, " +
                "AngularVelocityY, AngularVelocityZ, " +
                "AccelerationX, AccelerationY, " +
                "AccelerationZ, RotationX, " +
                "RotationY, RotationZ, " +
                "RotationW, SitTargetOffsetX, " +
                "SitTargetOffsetY, SitTargetOffsetZ, " +
                "SitTargetOrientW, SitTargetOrientX, " +
                "SitTargetOrientY, SitTargetOrientZ, " +
                "RegionUUID, CreatorID, " +
                "OwnerID, GroupID, " +
                "LastOwnerID, SceneGroupID, " +
                "PayPrice, PayButton1, " +
                "PayButton2, PayButton3, " +
                "PayButton4, LoopedSound, " +
                "LoopedSoundGain, TextureAnimation, " +
                "OmegaX, OmegaY, OmegaZ, " +
                "CameraEyeOffsetX, CameraEyeOffsetY, " +
                "CameraEyeOffsetZ, CameraAtOffsetX, " +
                "CameraAtOffsetY, CameraAtOffsetZ, " +
                "ForceMouselook, ScriptAccessPin, " +
                "AllowedDrop, DieAtEdge, " +
                "SalePrice, SaleType, " +
                "ColorR, ColorG, ColorB, ColorA, " +
                "ParticleSystem, ClickAction, Material, " +
                "CollisionSound, CollisionSoundVolume, " +
                "LinkNumber, PassTouches, " +
                "ServerWeight, StreamingCost, KeyframeAnimation, ServerFlags, LinksetData, RezzerKey, StartString, Damage, DamageType, Health) VALUES ";

        internal const string PrimUpsertSuffix =
            " ON DUPLICATE KEY UPDATE " +
                "CreationDate=VALUES(CreationDate), " +
                "Name=VALUES(Name), Text=VALUES(Text), Description=VALUES(Description), " +
                "SitName=VALUES(SitName), TouchName=VALUES(TouchName), ObjectFlags=VALUES(ObjectFlags), " +
                "OwnerMask=VALUES(OwnerMask), NextOwnerMask=VALUES(NextOwnerMask), GroupMask=VALUES(GroupMask), " +
                "EveryoneMask=VALUES(EveryoneMask), BaseMask=VALUES(BaseMask), PositionX=VALUES(PositionX), " +
                "PositionY=VALUES(PositionY), PositionZ=VALUES(PositionZ), GroupPositionX=VALUES(GroupPositionX), " +
                "GroupPositionY=VALUES(GroupPositionY), GroupPositionZ=VALUES(GroupPositionZ), VelocityX=VALUES(VelocityX), " +
                "VelocityY=VALUES(VelocityY), VelocityZ=VALUES(VelocityZ), AngularVelocityX=VALUES(AngularVelocityX), " +
                "AngularVelocityY=VALUES(AngularVelocityY), AngularVelocityZ=VALUES(AngularVelocityZ), " +
                "AccelerationX=VALUES(AccelerationX), AccelerationY=VALUES(AccelerationY), " +
                "AccelerationZ=VALUES(AccelerationZ), RotationX=VALUES(RotationX), " +
                "RotationY=VALUES(RotationY), RotationZ=VALUES(RotationZ), " +
                "RotationW=VALUES(RotationW), SitTargetOffsetX=VALUES(SitTargetOffsetX), " +
                "SitTargetOffsetY=VALUES(SitTargetOffsetY), SitTargetOffsetZ=VALUES(SitTargetOffsetZ), " +
                "SitTargetOrientW=VALUES(SitTargetOrientW), SitTargetOrientX=VALUES(SitTargetOrientX), " +
                "SitTargetOrientY=VALUES(SitTargetOrientY), SitTargetOrientZ=VALUES(SitTargetOrientZ), " +
                "RegionUUID=VALUES(RegionUUID), CreatorID=VALUES(CreatorID), " +
                "OwnerID=VALUES(OwnerID), GroupID=VALUES(GroupID), " +
                "LastOwnerID=VALUES(LastOwnerID), SceneGroupID=VALUES(SceneGroupID), " +
                "PayPrice=VALUES(PayPrice), PayButton1=VALUES(PayButton1), " +
                "PayButton2=VALUES(PayButton2), PayButton3=VALUES(PayButton3), " +
                "PayButton4=VALUES(PayButton4), LoopedSound=VALUES(LoopedSound), " +
                "LoopedSoundGain=VALUES(LoopedSoundGain), TextureAnimation=VALUES(TextureAnimation), " +
                "OmegaX=VALUES(OmegaX), OmegaY=VALUES(OmegaY), OmegaZ=VALUES(OmegaZ), " +
                "CameraEyeOffsetX=VALUES(CameraEyeOffsetX), CameraEyeOffsetY=VALUES(CameraEyeOffsetY), " +
                "CameraEyeOffsetZ=VALUES(CameraEyeOffsetZ), CameraAtOffsetX=VALUES(CameraAtOffsetX), " +
                "CameraAtOffsetY=VALUES(CameraAtOffsetY), CameraAtOffsetZ=VALUES(CameraAtOffsetZ), " +
                "ForceMouselook=VALUES(ForceMouseLook), ScriptAccessPin=VALUES(ScriptAccessPin), " +
                "AllowedDrop=VALUES(AllowedDrop), DieAtEdge=VALUES(DieAtEdge), " +
                "SalePrice=VALUES(SalePrice), SaleType=VALUES(SaleType), " +
                "ColorR=VALUES(ColorR), ColorG=VALUES(ColorG), ColorB=VALUES(ColorB), ColorA=VALUES(ColorA), " +
                "ParticleSystem=VALUES(ParticleSystem), ClickAction=VALUES(ClickAction), Material=VALUES(Material), " +
                "CollisionSound=VALUES(CollisionSound), CollisionSoundVolume=VALUES(CollisionSoundVolume), " +
                "LinkNumber=VALUES(LinkNumber), PassTouches=VALUES(PassTouches), " +
                "ServerWeight=VALUES(ServerWeight), StreamingCost=VALUES(StreamingCost), KeyframeAnimation=VALUES(KeyframeAnimation), ServerFlags=VALUES(ServerFlags), LinksetData=VALUES(LinksetData), " +
                "RezzerKey=VALUES(RezzerKey), StartString=VALUES(StartString), " +
                "Damage=VALUES(Damage), DamageType=VALUES(DamageType), Health=VALUES(Health)";

        public void BulkStoreObjects(IEnumerable<SceneObjectGroup> groups)
        {
            const string baseShapesQuery =
                "INSERT INTO primshapes (" +
                "UUID, Shape, ScaleX, ScaleY, " +
                "ScaleZ, PCode, PathBegin, PathEnd, " +
                "PathScaleX, PathScaleY, PathShearX, " +
                "PathShearY, PathSkew, PathCurve, " +
                "PathRadiusOffset, PathRevolutions, " +
                "PathTaperX, PathTaperY, PathTwist, " +
                "PathTwistBegin, ProfileBegin, ProfileEnd, " +
                "ProfileCurve, ProfileHollow, Texture, " +
                "ExtraParams, Media, Materials, State, PhysicsData, " +
                "PreferredPhysicsShape, VertexCount, HighLODBytes, " +
                "MidLODBytes, LowLODBytes, LowestLODBytes) values ";

            const string shapeQueryEpilogue =
                " ON DUPLICATE KEY UPDATE " +
                "UUID=VALUES(UUID), Shape=VALUES(Shape), ScaleX=VALUES(ScaleX), ScaleY=VALUES(ScaleY), " +
                "ScaleZ=VALUES(ScaleZ), PCode=VALUES(PCode), PathBegin=VALUES(PathBegin), PathEnd=VALUES(PathEnd), " +
                "PathScaleX=VALUES(PathScaleX), PathScaleY=VALUES(PathScaleY), PathShearX=VALUES(PathShearX), " +
                "PathShearY=VALUES(PathShearY), PathSkew=VALUES(PathSkew), PathCurve=VALUES(PathCurve), " +
                "PathRadiusOffset=VALUES(PathRadiusOffset), PathRevolutions=VALUES(PathRevolutions), " +
                "PathTaperX=VALUES(PathTaperX), PathTaperY=VALUES(PathTaperY), PathTwist=VALUES(PathTwist), " +
                "PathTwistBegin=VALUES(PathTwistBegin), ProfileBegin=VALUES(ProfileBegin), ProfileEnd=VALUES(ProfileEnd), " +
                "ProfileCurve=VALUES(ProfileCurve), ProfileHollow=VALUES(ProfileHollow), Texture=VALUES(Texture), " +
                "ExtraParams=VALUES(ExtraParams), Media=VALUES(Media), Materials=VALUES(Materials), State=VALUES(State), " +
                "PhysicsData=VALUES(PhysicsData), PreferredPhysicsShape=VALUES(PreferredPhysicsShape), VertexCount=VALUES(VertexCount), " +
                "HighLODBytes=VALUES(HighLODBytes), MidLODBytes=VALUES(MidLODBytes), LowLODBytes=VALUES(LowLODBytes), LowestLODBytes=VALUES(LowestLODBytes);";

            StringBuilder currentPrimQuery = new StringBuilder(PrimInsertPrefix);
            StringBuilder currentShapesQuery = new StringBuilder(baseShapesQuery);

            int i = 0;
            long storeBytes = 0;   // the linkset data in the statement being built: it is closed at 8 MiB, so that 128 full stores never make one statement of 32 MiB

            lock (m_PrimDBLock)
            {
                using (MySqlConnection conn = GetConnection())
                {
                    using (MySqlCommand primCommand = conn.CreateCommand(),
                                         shapeCommand = conn.CreateCommand())
                    {
                        foreach (SceneObjectGroup group in groups)
                        {
                            foreach (SceneObjectPart prim in group.GetParts())
                            {
                                currentPrimQuery.Append(PrimValuesBlock(i));
                                byte[] linksetData = LinksetDataColumn.ValueFor(group, prim);   // the root's row only; every other row is NULL
                                if (linksetData != null)
                                    storeBytes += linksetData.Length;
                                this.FillPrimCommandNumbered(primCommand, prim, group.UUID, group.RegionUUID, i, linksetData, RezOriginColumns.RezzerValueFor(group, prim), RezOriginColumns.StartStringValueFor(group, prim));

                                currentShapesQuery.Append(this.GenerateShapeValuesBlock(i));
                                this.FillShapeCommandNumbered(shapeCommand, prim, i);

                                if (LinksetDataColumn.StatementIsFull(i + 1, storeBytes))
                                {
                                    currentPrimQuery.Append(PrimUpsertSuffix);
                                    currentShapesQuery.Append(shapeQueryEpilogue);
                                    primCommand.CommandText = currentPrimQuery.ToString();
                                    shapeCommand.CommandText = currentShapesQuery.ToString();

                                    ExecuteNonQuery(primCommand);
                                    ExecuteNonQuery(shapeCommand);

                                    primCommand.Parameters.Clear();
                                    shapeCommand.Parameters.Clear();

                                    currentPrimQuery.Length = 0;
                                    currentPrimQuery.Append(PrimInsertPrefix);

                                    currentShapesQuery.Length = 0;
                                    currentShapesQuery.Append(baseShapesQuery);

                                    i = 0;
                                    storeBytes = 0;
                                }
                                else
                                {
                                    i++;
                                }
                            }
                        }

                        if (i != 0)
                        {
                            currentPrimQuery.Append(PrimUpsertSuffix);
                            currentShapesQuery.Append(shapeQueryEpilogue);
                            primCommand.CommandText = currentPrimQuery.ToString();
                            shapeCommand.CommandText = currentShapesQuery.ToString();

                            ExecuteNonQuery(primCommand);
                            ExecuteNonQuery(shapeCommand);
                        }
                    }
                }
            }
        }

        private float FixFloat(float number)
        {
            if (float.IsNaN(number) || float.IsInfinity(number))
            {
                return 0.0f;
            }
            else
            {
                return number;
            }
        }

        private void FillShapeCommandNumbered(MySqlCommand cmd, SceneObjectPart prim, int number)
        {
            string numString = Convert.ToString(number);

            PrimitiveBaseShape s = prim.Shape;
            cmd.Parameters.AddValue("UUID" + numString, prim.UUID.ToString());
            // shape is an enum
            cmd.Parameters.AddValue("Shape" + numString, 0);
            // vectors
            cmd.Parameters.AddValue("ScaleX" + numString, (double)FixFloat(s.Scale.X));
            cmd.Parameters.AddValue("ScaleY" + numString, (double)FixFloat(s.Scale.Y));
            cmd.Parameters.AddValue("ScaleZ" + numString, (double)FixFloat(s.Scale.Z));
            // paths
            cmd.Parameters.AddValue("PCode" + numString, s.PCode);
            cmd.Parameters.AddValue("PathBegin" + numString, s.PathBegin);
            cmd.Parameters.AddValue("PathEnd" + numString, s.PathEnd);
            cmd.Parameters.AddValue("PathScaleX" + numString, s.PathScaleX);
            cmd.Parameters.AddValue("PathScaleY" + numString, s.PathScaleY);
            cmd.Parameters.AddValue("PathShearX" + numString, s.PathShearX);
            cmd.Parameters.AddValue("PathShearY" + numString, s.PathShearY);
            cmd.Parameters.AddValue("PathSkew" + numString, s.PathSkew);
            cmd.Parameters.AddValue("PathCurve" + numString, s.PathCurve);
            cmd.Parameters.AddValue("PathRadiusOffset" + numString, s.PathRadiusOffset);
            cmd.Parameters.AddValue("PathRevolutions" + numString, s.PathRevolutions);
            cmd.Parameters.AddValue("PathTaperX" + numString, s.PathTaperX);
            cmd.Parameters.AddValue("PathTaperY" + numString, s.PathTaperY);
            cmd.Parameters.AddValue("PathTwist" + numString, s.PathTwist);
            cmd.Parameters.AddValue("PathTwistBegin" + numString, s.PathTwistBegin);
            // profile
            cmd.Parameters.AddValue("ProfileBegin" + numString, s.ProfileBegin);
            cmd.Parameters.AddValue("ProfileEnd" + numString, s.ProfileEnd);
            cmd.Parameters.AddValue("ProfileCurve" + numString, s.ProfileCurve);
            cmd.Parameters.AddValue("ProfileHollow" + numString, s.ProfileHollow);
            cmd.Parameters.AddValue("Texture" + numString, s.TextureEntryBytes);
            cmd.Parameters.AddValue("ExtraParams" + numString, s.ExtraParams);
            cmd.Parameters.AddValue("Media" + numString, s.Media == null ? null : s.Media.ToXml());
            cmd.Parameters.AddValue("Materials" + numString, s.RenderMaterials == null ? null : s.RenderMaterials.ToBytes());
            cmd.Parameters.AddValue("State" + numString, s.State);
            cmd.Parameters.AddValue("PhysicsData" + numString, prim.SerializedPhysicsData);
            cmd.Parameters.AddValue("PreferredPhysicsShape" + numString, s.PreferredPhysicsShape);
            cmd.Parameters.AddValue("VertexCount" + numString, s.VertexCount);
            cmd.Parameters.AddValue("HighLODBytes" + numString, s.HighLODBytes);
            cmd.Parameters.AddValue("MidLODBytes" + numString, s.MidLODBytes);
            cmd.Parameters.AddValue("LowLODBytes" + numString, s.LowLODBytes);
            cmd.Parameters.AddValue("LowestLODBytes" + numString, s.LowestLODBytes);
        }

        private void FillPrimCommandNumbered(MySqlCommand cmd, SceneObjectPart prim, UUID sceneGroupID, UUID regionUUID, int number, byte[] linksetData, byte[] rezzerKey, byte[] startString)
        {
            string numString = Convert.ToString(number);

            cmd.Parameters.AddValue("UUID" + numString, prim.UUID.ToString());
            cmd.Parameters.AddValue("RegionUUID" + numString, regionUUID.ToString());
            cmd.Parameters.AddValue("CreationDate" + numString, prim.CreationDate);
            cmd.Parameters.AddValue("Name" + numString, prim.Name);
            cmd.Parameters.AddValue("SceneGroupID" + numString, sceneGroupID.ToString());
            // the UUID of the root part for this SceneObjectGroup
            // various text fields
            cmd.Parameters.AddValue("Text" + numString, prim.Text);
            cmd.Parameters.AddValue("ColorR" + numString, prim.TextColor.R);
            cmd.Parameters.AddValue("ColorG" + numString, prim.TextColor.G);
            cmd.Parameters.AddValue("ColorB" + numString, prim.TextColor.B);
            cmd.Parameters.AddValue("ColorA" + numString, prim.TextColor.A);
            cmd.Parameters.AddValue("Description" + numString, prim.Description);
            cmd.Parameters.AddValue("SitName" + numString, prim.SitName);
            cmd.Parameters.AddValue("TouchName" + numString, prim.TouchName);
            // permissions
            cmd.Parameters.AddValue("ObjectFlags" + numString, prim.ObjectFlags);
            cmd.Parameters.AddValue("CreatorID" + numString, prim.CreatorID.ToString());
            cmd.Parameters.AddValue("OwnerID" + numString, prim.OwnerID.ToString());
            cmd.Parameters.AddValue("GroupID" + numString, prim.GroupID.ToString());
            cmd.Parameters.AddValue("LastOwnerID" + numString, prim.LastOwnerID.ToString());
            cmd.Parameters.AddValue("OwnerMask" + numString, prim.OwnerMask);
            cmd.Parameters.AddValue("NextOwnerMask" + numString, prim.NextOwnerMask);
            cmd.Parameters.AddValue("GroupMask" + numString, prim.GroupMask);
            cmd.Parameters.AddValue("EveryoneMask" + numString, prim.EveryoneMask);
            cmd.Parameters.AddValue("BaseMask" + numString, prim.BaseMask);
            // vectors
            cmd.Parameters.AddValue("PositionX" + numString, (double)FixFloat(prim.OffsetPosition.X));
            cmd.Parameters.AddValue("PositionY" + numString, (double)FixFloat(prim.OffsetPosition.Y));
            cmd.Parameters.AddValue("PositionZ" + numString, (double)FixFloat(prim.OffsetPosition.Z));
            cmd.Parameters.AddValue("GroupPositionX" + numString, (double)FixFloat(prim.GroupPosition.X));
            cmd.Parameters.AddValue("GroupPositionY" + numString, (double)FixFloat(prim.GroupPosition.Y));
            cmd.Parameters.AddValue("GroupPositionZ" + numString, (double)FixFloat(prim.GroupPosition.Z));
            cmd.Parameters.AddValue("VelocityX" + numString, (double)FixFloat(prim.SerializedVelocity.X));
            cmd.Parameters.AddValue("VelocityY" + numString, (double)FixFloat(prim.SerializedVelocity.Y));
            cmd.Parameters.AddValue("VelocityZ" + numString, (double)FixFloat(prim.SerializedVelocity.Z));
            cmd.Parameters.AddValue("AngularVelocityX" + numString, (double)FixFloat(prim.PhysicalAngularVelocity.X));
            cmd.Parameters.AddValue("AngularVelocityY" + numString, (double)FixFloat(prim.PhysicalAngularVelocity.Y));
            cmd.Parameters.AddValue("AngularVelocityZ" + numString, (double)FixFloat(prim.PhysicalAngularVelocity.Z));
            cmd.Parameters.AddValue("AccelerationX" + numString, (double)FixFloat(prim.Acceleration.X));
            cmd.Parameters.AddValue("AccelerationY" + numString, (double)FixFloat(prim.Acceleration.Y));
            cmd.Parameters.AddValue("AccelerationZ" + numString, (double)FixFloat(prim.Acceleration.Z));
            // quaternions
            cmd.Parameters.AddValue("RotationX" + numString, (double)FixFloat(prim.RotationOffset.X));
            cmd.Parameters.AddValue("RotationY" + numString, (double)FixFloat(prim.RotationOffset.Y));
            cmd.Parameters.AddValue("RotationZ" + numString, (double)FixFloat(prim.RotationOffset.Z));
            cmd.Parameters.AddValue("RotationW" + numString, (double)FixFloat(prim.RotationOffset.W));

            // Sit target
            SitTargetInfo sitInfo = prim.ParentGroup.SitTargetForPart(prim.UUID);
            Vector3 sitTargetPos = sitInfo.Offset;
            cmd.Parameters.AddValue("SitTargetOffsetX" + numString, (double)FixFloat(sitTargetPos.X));
            cmd.Parameters.AddValue("SitTargetOffsetY" + numString, (double)FixFloat(sitTargetPos.Y));
            cmd.Parameters.AddValue("SitTargetOffsetZ" + numString, (double)FixFloat(sitTargetPos.Z));

            Quaternion sitTargetOrient = sitInfo.Rotation;
            cmd.Parameters.AddValue("SitTargetOrientW" + numString, (double)FixFloat(sitTargetOrient.W));
            cmd.Parameters.AddValue("SitTargetOrientX" + numString, (double)FixFloat(sitTargetOrient.X));
            cmd.Parameters.AddValue("SitTargetOrientY" + numString, (double)FixFloat(sitTargetOrient.Y));
            cmd.Parameters.AddValue("SitTargetOrientZ" + numString, (double)FixFloat(sitTargetOrient.Z));

            cmd.Parameters.AddValue("PayPrice" + numString, prim.PayPrice[0]);
            cmd.Parameters.AddValue("PayButton1" + numString, prim.PayPrice[1]);
            cmd.Parameters.AddValue("PayButton2" + numString, prim.PayPrice[2]);
            cmd.Parameters.AddValue("PayButton3" + numString, prim.PayPrice[3]);
            cmd.Parameters.AddValue("PayButton4" + numString, prim.PayPrice[4]);

            if ((prim.SoundOptions & (byte)SoundFlags.Loop) == (byte)SoundFlags.Loop)
            {
                cmd.Parameters.AddValue("LoopedSound" + numString, prim.Sound.ToString());
                cmd.Parameters.AddValue("LoopedSoundGain" + numString, FixFloat(prim.SoundGain));
            }
            else
            {
                cmd.Parameters.AddValue("LoopedSound" + numString, UUID.Zero);
                cmd.Parameters.AddValue("LoopedSoundGain" + numString, 0.0f);
            }

            cmd.Parameters.AddValue("TextureAnimation" + numString, prim.TextureAnimation);
            cmd.Parameters.AddValue("ParticleSystem" + numString, prim.ParticleSystem);

            cmd.Parameters.AddValue("OmegaX" + numString, (double)FixFloat(prim.AngularVelocity.X));
            cmd.Parameters.AddValue("OmegaY" + numString, (double)FixFloat(prim.AngularVelocity.Y));
            cmd.Parameters.AddValue("OmegaZ" + numString, (double)FixFloat(prim.AngularVelocity.Z));

            cmd.Parameters.AddValue("CameraEyeOffsetX" + numString, (double)FixFloat(prim.GetCameraEyeOffset().X));
            cmd.Parameters.AddValue("CameraEyeOffsetY" + numString, (double)FixFloat(prim.GetCameraEyeOffset().Y));
            cmd.Parameters.AddValue("CameraEyeOffsetZ" + numString, (double)FixFloat(prim.GetCameraEyeOffset().Z));

            cmd.Parameters.AddValue("CameraAtOffsetX" + numString, (double)FixFloat(prim.GetCameraAtOffset().X));
            cmd.Parameters.AddValue("CameraAtOffsetY" + numString, (double)FixFloat(prim.GetCameraAtOffset().Y));
            cmd.Parameters.AddValue("CameraAtOffsetZ" + numString, (double)FixFloat(prim.GetCameraAtOffset().Z));

            if (prim.GetForceMouselook())
                cmd.Parameters.AddValue("ForceMouselook" + numString, 1);
            else
                cmd.Parameters.AddValue("ForceMouselook" + numString, 0);

            cmd.Parameters.AddValue("ScriptAccessPin" + numString, prim.ScriptAccessPin);

            if (prim.AllowedDrop)
                cmd.Parameters.AddValue("AllowedDrop" + numString, 1);
            else
                cmd.Parameters.AddValue("AllowedDrop" + numString, 0);

            if (prim.DIE_AT_EDGE)
                cmd.Parameters.AddValue("DieAtEdge" + numString, 1);
            else
                cmd.Parameters.AddValue("DieAtEdge" + numString, 0);

            cmd.Parameters.AddValue("SalePrice" + numString, prim.SalePrice);
            cmd.Parameters.AddValue("SaleType" + numString, Convert.ToInt16(prim.ObjectSaleType));

            byte clickAction = prim.ClickAction;
            cmd.Parameters.AddValue("ClickAction" + numString, clickAction);

            cmd.Parameters.AddValue("Material" + numString, prim.Material);

            cmd.Parameters.AddValue("CollisionSound" + numString, prim.CollisionSound.ToString());
            cmd.Parameters.AddValue("CollisionSoundVolume" + numString, FixFloat(prim.CollisionSoundVolume));
            cmd.Parameters.AddValue("LinkNumber" + numString, prim.LinkNum);

            byte passTouches = prim.PassTouches ? (byte)1 : (byte)0;
            cmd.Parameters.AddValue("PassTouches" + numString, passTouches);

            cmd.Parameters.AddValue("ServerWeight" + numString, prim.ServerWeight);
            cmd.Parameters.AddValue("StreamingCost" + numString, prim.StreamingCost);

            ISerializationEngine engine;
            ProviderRegistry.Instance.TryGet<ISerializationEngine>(out engine);
            cmd.Parameters.AddValue("KeyframeAnimation" + numString, 
                engine.MiscObjectSerializer.SerializeKeyframeAnimationToBytes(prim.KeyframeAnimation));

            // Server-use flags (per-prim persistence storage): the sit flags (handoff brief 123 item B7, ADR scripting/0008 point 8) and any bit a later minor defines. The sit target bits are not written, as before: they are
            // derived on load. The column is a signed int, so the number goes in as its bit pattern (a high bit is not out of range) and comes back the same way.
            cmd.Parameters.AddValue("ServerFlags" + numString, unchecked((int)prim.ServerFlagsForTheDatabase));

            // The linkset's key-value store, on the root's row only (null on every other row).
            cmd.Parameters.AddValue(LinksetDataColumn.Name + numString, linksetData);

            // How the group was rezzed (batch S1-4): the rezzer's key and the start string, on the root's row only (null on every other row).
            cmd.Parameters.AddValue(RezOriginColumns.RezzerName + numString, rezzerKey);
            cmd.Parameters.AddValue(RezOriginColumns.StartStringName + numString, startString);

            // The prim's own damage, damage type and health (region upgrade 8): NULL while 0, on every row.
            cmd.Parameters.AddValue(PrimDamageColumns.DamageName + numString, PrimDamageColumns.DamageValueFor(prim));
            cmd.Parameters.AddValue(PrimDamageColumns.DamageTypeName + numString, PrimDamageColumns.DamageTypeValueFor(prim));
            cmd.Parameters.AddValue(PrimDamageColumns.HealthName + numString, PrimDamageColumns.HealthValueFor(prim));
        }

        private StringBuilder GenerateShapeValuesBlock(int number)
        {
            const string template = " (?UUID, " +
                                "?Shape, ?ScaleX, ?ScaleY, ?ScaleZ, " +
                                "?PCode, ?PathBegin, ?PathEnd, " +
                                "?PathScaleX, ?PathScaleY, " +
                                "?PathShearX, ?PathShearY, " +
                                "?PathSkew, ?PathCurve, ?PathRadiusOffset, " +
                                "?PathRevolutions, ?PathTaperX, " +
                                "?PathTaperY, ?PathTwist, " +
                                "?PathTwistBegin, ?ProfileBegin, " +
                                "?ProfileEnd, ?ProfileCurve, " +
                                "?ProfileHollow, ?Texture, ?ExtraParams, " +
                                "?Media, ?Materials, ?State, ?PhysicsData, ?PreferredPhysicsShape, ?VertexCount, " +
                                "?HighLODBytes, ?MidLODBytes, ?LowLODBytes, ?LowestLODBytes)";

            const int SZ_PAD = 100;
            StringBuilder values = new StringBuilder(template, template.Length + SZ_PAD);

            values.Replace(",", Convert.ToString(number) + ",").Replace(")", Convert.ToString(number) + ")");

            if (number != 0) values[0] = ',';

            return values;
        }

        internal static StringBuilder PrimValuesBlock(int number)
        {

            const string VALUES_INIT = 
                            " (?UUID, " +
                             "?CreationDate, ?Name, ?Text, " +
                             "?Description, ?SitName, ?TouchName, " +
                             "?ObjectFlags, ?OwnerMask, ?NextOwnerMask, " +
                             "?GroupMask, ?EveryoneMask, ?BaseMask, " +
                             "?PositionX, ?PositionY, ?PositionZ, " +
                             "?GroupPositionX, ?GroupPositionY, " +
                             "?GroupPositionZ, ?VelocityX, " +
                             "?VelocityY, ?VelocityZ, ?AngularVelocityX, " +
                             "?AngularVelocityY, ?AngularVelocityZ, " +
                             "?AccelerationX, ?AccelerationY, " +
                             "?AccelerationZ, ?RotationX, " +
                             "?RotationY, ?RotationZ, " +
                             "?RotationW, ?SitTargetOffsetX, " +
                             "?SitTargetOffsetY, ?SitTargetOffsetZ, " +
                             "?SitTargetOrientW, ?SitTargetOrientX, " +
                             "?SitTargetOrientY, ?SitTargetOrientZ, " +
                             "?RegionUUID, ?CreatorID, ?OwnerID, " +
                             "?GroupID, ?LastOwnerID, ?SceneGroupID, " +
                             "?PayPrice, ?PayButton1, ?PayButton2, " +
                             "?PayButton3, ?PayButton4, ?LoopedSound, " +
                             "?LoopedSoundGain, ?TextureAnimation, " +
                             "?OmegaX, ?OmegaY, ?OmegaZ, " +
                             "?CameraEyeOffsetX, ?CameraEyeOffsetY, " +
                             "?CameraEyeOffsetZ, ?CameraAtOffsetX, " +
                             "?CameraAtOffsetY, ?CameraAtOffsetZ, " +
                             "?ForceMouselook, ?ScriptAccessPin, " +
                             "?AllowedDrop, ?DieAtEdge, ?SalePrice, " +
                             "?SaleType, ?ColorR, ?ColorG, " +
                             "?ColorB, ?ColorA, ?ParticleSystem, " +
                             "?ClickAction, ?Material, ?CollisionSound, " +
                             "?CollisionSoundVolume, ?LinkNumber, ?PassTouches, " +
                             "?ServerWeight, ?StreamingCost, ?KeyframeAnimation, ?ServerFlags, ?LinksetData, ?RezzerKey, ?StartString, ?Damage, ?DamageType, ?Health)";

            const int SZ_PAD = 250;
            StringBuilder values = new StringBuilder(VALUES_INIT, VALUES_INIT.Length + SZ_PAD);

            values.Replace(",", Convert.ToString(number) + ",").Replace(")", Convert.ToString(number) + ")");

            if (number != 0) values[0] = ',';

            return values;
        }

        public void RemoveObject(UUID obj, UUID regionUUID)
        {
            // Formerly, this used to check the region UUID.
            // That makes no sense, as we remove the contents of a prim
            // unconditionally, but the prim dependent on the region ID.
            // So, we would destroy an object and cause hard to detect
            // issues if we delete the contents only. Deleting it all may
            // cause the loss of a prim, but is cleaner.
            // It's also faster because it uses the primary key.
            //
            lock (m_PrimDBLock)
            {
                using (MySqlConnection conn = GetConnection())
                {
                    List<UUID> uuids = new List<UUID>();

                    using (MySqlCommand cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "select UUID from prims where " +
                                "SceneGroupID= ?UUID";
                        cmd.Parameters.AddValue("UUID", obj.ToString());

                        IDataReader reader = ExecuteReader(cmd);
                        try
                        {
                            while (reader.Read())
                            {
                                uuids.Add(new UUID(reader["UUID"].ToString()));
                            }
                        }
                        finally
                        {
                            reader.Close();
                        }

                        // delete the main prims
                        cmd.CommandText = "delete from prims where SceneGroupID= ?UUID";
                        ExecuteNonQuery(cmd);
                    }

                    // there is no way this should be < 1 unless there is
                    // a very corrupt database, but in that case be extra
                    // safe anyway.
                if (uuids.Count > 0) 
                    {
                        RemoveShapes(uuids);
                        RemoveItems(uuids);
                    }
                }
            }
        }

        public void BulkRemoveObjects(IEnumerable<SceneObjectGroup> groups)
        {
            // Formerly, this used to check the region UUID.
            // That makes no sense, as we remove the contents of a prim
            // unconditionally, but the prim dependent on the region ID.
            // So, we would destroy an object and cause hard to detect
            // issues if we delete the contents only. Deleting it all may
            // cause the loss of a prim, but is cleaner.
            // It's also faster because it uses the primary key.
            //
            lock (m_PrimDBLock)
            {
                using (MySqlConnection conn = GetConnection())
                {
                    List<UUID> uuids = new List<UUID>();

                    using (MySqlCommand cmd = conn.CreateCommand())
                    {
                        string getPrimIdQuery = "SELECT UUID FROM prims WHERE SceneGroupID IN ";

                        StringBuilder groupIdList = new StringBuilder("(");
                        bool first = true;
                        foreach (SceneObjectGroup group in groups)
                        {
                            if (first)
                            {
                                first = false;
                            }
                            else
                            {
                                groupIdList.Append(",");
                            }

                            groupIdList.Append("'" + group.UUID.ToString() + "'");
                        }


                        groupIdList.Append(")");

                        cmd.CommandText = getPrimIdQuery + groupIdList.ToString();
                        IDataReader reader = ExecuteReader(cmd);

                        try
                        {
                            while (reader.Read())
                            {
                                uuids.Add(new UUID(reader["UUID"].ToString()));
                            }
                        }
                        finally
                        {
                            reader.Close();
                        }

                        // delete the main prims
                        cmd.CommandText = "DELETE FROM prims WHERE SceneGroupID IN " + groupIdList.ToString();
                        ExecuteNonQuery(cmd);
                    }

                    // there is no way this should be < 1 unless there is
                    // a very corrupt database, but in that case be extra
                    // safe anyway.
                    if (uuids.Count > 0)
                    {
                        RemoveShapes(uuids);
                        RemoveItems(uuids);
                    }
                }
            }
        }


        /// <summary>
        /// Remove all persisted shapes for a list of prims
        /// The caller must acquire the necessrary synchronization locks
        /// </summary>
        /// <param name="uuids">the list of UUIDs</param>
        private void RemoveShapes(List<UUID> uuids)
        {
            lock (m_PrimDBLock)
            {
                using (MySqlConnection conn = GetConnection())
                {
                    string sql = "delete from primshapes where ";
                    using (MySqlCommand cmd = conn.CreateCommand())
                    {
                        for (int i = 0; i < uuids.Count; i++)
                        {
                            if ((i + 1) == uuids.Count)
                            {// end of the list
                                sql += "(UUID = ?UUID" + i + ")";
                            }
                            else
                            {
                                sql += "(UUID = ?UUID" + i + ") or ";
                            }
                        }
                        cmd.CommandText = sql;

                        for (int i = 0; i < uuids.Count; i++)
                        {
                            cmd.Parameters.AddValue("UUID" + i, uuids[i].ToString());
                        }

                        ExecuteNonQuery(cmd);
                    }
                }
            }
        }

        /// <summary>
        /// Remove all persisted items for a list of prims
        /// The caller must acquire the necessrary synchronization locks
        /// </summary>
        /// <param name="uuids">the list of UUIDs</param>
        private void RemoveItems(List<UUID> uuids)
        {
            lock (m_PrimDBLock)
            {
                using (MySqlConnection conn = GetConnection())
                {
                    string sql = "delete from primitems where ";
                    using (MySqlCommand cmd = conn.CreateCommand())
                    {
                        for (int i = 0; i < uuids.Count; i++)
                        {
                            if ((i + 1) == uuids.Count)
                            {// end of the list
                                sql += "(PrimID = ?PrimID" + i + ")";
                            }
                            else
                            {
                                sql += "(PrimID = ?PrimID" + i + ") or ";
                            }
                        }
                        cmd.CommandText = sql;

                        for (int i = 0; i < uuids.Count; i++)
                        {
                            cmd.Parameters.AddValue("PrimID" + i, uuids[i].ToString());
                        }

                        ExecuteNonQuery(cmd);
                    }
                }
            }
        }

        private class PartLoadingComparer : IComparer<TaggedPart>
        {
            #region IComparer<SceneObjectPart> Members

            public int Compare(TaggedPart x, TaggedPart y)
            {
                const int CHILD_PART_BURDEN = 65535;

                //the first thing we use to compare is whether or not the UUID
                //of the part matches the group. If it does we do not add the
                //burden to the calculated comparison value this insures
                //that the root part is sorted at the top

                int xCompareVal = 0;
                int yCompareVal = 0;

                if (! x.IsConfirmedRoot)
                {
                    xCompareVal += CHILD_PART_BURDEN;
                }

                if (! y.IsConfirmedRoot)
                {
                    yCompareVal += CHILD_PART_BURDEN;
                }

                xCompareVal += x.Part.LinkNum;
                yCompareVal += y.Part.LinkNum;

                return xCompareVal.CompareTo(yCompareVal);
            }

            #endregion
        }

        private class TaggedPart
        {
            public SceneObjectPart Part;
            public UUID GroupId;
            public bool IsConfirmedRoot;
        }

        public List<SceneObjectGroup> LoadObjects(UUID regionUUID)
        {
            //SceneObjectGroup grp = null;

            Dictionary<UUID, List<TaggedPart>> rawGroups = new Dictionary<UUID, List<TaggedPart>>();
            Dictionary<UUID, SceneObjectPart> allParts = new Dictionary<UUID, SceneObjectPart>();
            Dictionary<UUID, byte[]> linksetStores = new Dictionary<UUID, byte[]>();   // the stores of the roots' rows, by group
            Dictionary<UUID, (object Rezzer, object Start)> rezOrigins = new Dictionary<UUID, (object, object)>();   // how the roots' rows say their groups were rezzed

            lock (m_PrimDBLock)
            {
                using (MySqlConnection conn = GetConnection())
                {
                    // the column of linkset data, once: a database made before it was added to the unreleased region upgrade 4 is refused here with a clear message
                    using (MySqlCommand check = conn.CreateCommand())
                    {
                        check.CommandText = LinksetDataColumn.PresenceQuery;
                        LinksetDataColumn.RequirePresent(Convert.ToInt64(check.ExecuteScalar()));
                    }

                    // and the two columns of the rez origin, once, the same way
                    using (MySqlCommand check = conn.CreateCommand())
                    {
                        check.CommandText = RezOriginColumns.PresenceQuery;
                        RezOriginColumns.RequirePresent(Convert.ToInt64(check.ExecuteScalar()));
                    }

                    //Clean dropped attachments
                    using (MySqlCommand attachmentDeleteCmd = conn.CreateCommand())
                    {
                        attachmentDeleteCmd.CommandText =
                            "delete from prims, primshapes using prims " +
                            "left join primshapes on prims.uuid = primshapes.uuid " +
                            "where PCode = 9 and State <> 0 AND prims.regionUUID = '" + regionUUID.ToString() + "'";

                        attachmentDeleteCmd.ExecuteNonQuery();
                        attachmentDeleteCmd.Dispose();

                        for (int i = 0; ; i += 500)
                        {
                            using (MySqlCommand cmd = conn.CreateCommand())
                            {
                                cmd.CommandTimeout = 45;
                                cmd.CommandText = "select *, " +
                                        "case when prims.UUID = SceneGroupID " +
                                        "then 0 else 1 end as sort from prims " +
                                        "left join primshapes on prims.UUID = primshapes.UUID " +
                                        "where RegionUUID = ?RegionUUID " +
                                        "LIMIT " + Convert.ToString(i) + ", 500";

                                cmd.Parameters.AddValue("RegionUUID", regionUUID.ToString());

                                using (IDataReader reader = ExecuteReader(cmd))
                                {
                                    bool hadRecord = false;
                                    while (reader.Read())
                                    {
                                        hadRecord = true;

                                        SceneObjectPart prim = BuildPrim(reader);
                                        if (reader["Shape"] is DBNull)
                                        {
                                            prim.Shape = PrimitiveBaseShape.Default;
                                        }
                                        else
                                        {
                                            prim.Shape = BuildShape(reader);
                                        }

                                        UUID SceneGroupID = new UUID(Convert.ToString(reader["SceneGroupID"]));

                                        List<TaggedPart> partList;
                                        if (!rawGroups.TryGetValue(SceneGroupID, out partList))
                                        {
                                            partList = new List<TaggedPart>();
                                            rawGroups[SceneGroupID] = partList;
                                        }

                                        // the store is read from the row of the root only: a value on any other row (one that was a root under another build) is ignored
                                        if (LinksetDataColumn.IsRootRow(prim.UUID, SceneGroupID) && reader[LinksetDataColumn.Name] is byte[] storeBytes)
                                            linksetStores[SceneGroupID] = storeBytes;
                                        if (LinksetDataColumn.IsRootRow(prim.UUID, SceneGroupID))
                                            rezOrigins[SceneGroupID] = (reader[RezOriginColumns.RezzerName], reader[RezOriginColumns.StartStringName]);

                                        partList.Add(new TaggedPart { GroupId = SceneGroupID, IsConfirmedRoot = (prim.UUID == SceneGroupID), Part = prim });
                                        allParts.Add(prim.UUID, prim);
                                    }

                                    if (!hadRecord)
                                    {
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }
            }

            //sort prims in each group
            PartLoadingComparer compare = new PartLoadingComparer();
            foreach (List<TaggedPart> partList in rawGroups.Values)
            {
                partList.Sort(compare);
            }

            List<SceneObjectGroup> finalGroups = new List<SceneObjectGroup>();
            foreach (KeyValuePair<UUID, List<TaggedPart>> rawParts in rawGroups)
            {
                List<TaggedPart> partList = rawParts.Value;

                // There sometimes exist bugs that 'orphan groups' so that none of the prims are
                // recorded as the root prim (for which the UUID must equal the persisted group UUID).  In
                // this case, force the UUID to be the same as the group UUID so that at least these can be
                // deleted (we need to change the UUID so that any other prims in the linkset can also be 
                // deleted).
                if (partList[0].Part.UUID != rawParts.Key && rawParts.Key != UUID.Zero)
                {
                    m_log.WarnFormat(
                        "[REGION DB]: Found root prim {0} {1} at {2} where group was actually {3}.  Forcing UUID to group UUID",
                        partList[0].Part.Name, partList[0].Part.UUID, partList[0].Part.GroupPosition, rawParts.Key);

                    partList[0].Part.UUID = rawParts.Key;
                }

                //create the group and add the remaining parts
                SceneObjectGroup grp = new SceneObjectGroup(partList[0].Part);
                for (int i = 1; i < partList.Count; i++)
                {
                    // Black magic to preserve link numbers
                    // (this is an opensim artifact Im not even sure it's needed)
                    SceneObjectPart prim = partList[i].Part;
                    int link = prim.LinkNum;

                    grp.AddPart(prim);

                    if (link != 0)
                    {
                        prim.LinkNum = link;
                    }
                }

                if (linksetStores.TryGetValue(rawParts.Key, out byte[] store))
                    LinksetDataColumn.Restore(grp, store);
                if (rezOrigins.TryGetValue(rawParts.Key, out var origin))
                    RezOriginColumns.Restore(grp, origin.Rezzer, origin.Start);

                finalGroups.Add(grp);
            }


            m_log.DebugFormat("[REGION DB]: Loading inventory items for region", finalGroups.Count, allParts.Count);
            List<TaskInventoryItem> items = LoadItemsForRegion(regionUUID);

            foreach (TaskInventoryItem item in items)
            {
                SceneObjectPart prim;
                if (allParts.TryGetValue(item.ParentPartID, out prim))
                {
                    prim.Inventory.RestoreSingleInventoryItem(item);
                }
            }

            m_log.DebugFormat("[REGION DB]: Loaded {0} objects using {1} prims, {2} items", finalGroups.Count, allParts.Count, items.Count);

            return finalGroups;
        }

        private List<TaskInventoryItem> LoadItemsForRegion(UUID regionUUID)
        {
            lock (m_PrimDBLock)
            {
                using (MySqlConnection conn = GetConnection())
                {
                    List<TaskInventoryItem> inventory = new List<TaskInventoryItem>();

                    for (int i = 0; ; i += 100)
                    {
                        using (MySqlCommand cmd = conn.CreateCommand())
                        {
                            cmd.CommandTimeout = 45;
                            cmd.CommandText = "SELECT primitems.* FROM primitems " +
                                                "INNER JOIN prims ON primitems.primID = prims.UUID " +
                                                    "AND prims.RegionUUID = ?RegionID " +
                                                    "LIMIT " + Convert.ToString(i) + ", 100";

                            cmd.Parameters.AddValue("RegionID", regionUUID.ToString());

                            using (IDataReader reader = ExecuteReader(cmd))
                            {
                                bool hadRow = false;
                                while (reader.Read())
                                {
                                    hadRow = true;
                                    TaskInventoryItem item = BuildItem(reader);
                                    inventory.Add(item);
                                }

                                if (!hadRow)
                                {
                                    break;
                                }
                            }
                        }
                    }

                    return inventory;
                }
            }
        }

        public void StoreTerrain(double[,] ter, UUID regionID, int revision)
        {
            m_log.Info("[REGION DB]: Storing terrain");

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "delete from terrain where RegionUUID = ?RegionUUID";
                    cmd.Parameters.AddValue("RegionUUID", regionID.ToString());

                    ExecuteNonQuery(cmd);
                }

                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "insert into terrain (RegionUUID, Revision, Heightfield) values (?RegionUUID, " +
                            "?Revision, ?Heightfield)";
                    cmd.Parameters.AddValue("RegionUUID", regionID.ToString());
                    cmd.Parameters.AddValue("Revision", revision);
                    cmd.Parameters.AddValue("Heightfield", SerializeTerrain(ter));

                    ExecuteNonQuery(cmd);
                }
            }
        }

        public Tuple<double[,], int> LoadTerrain(UUID regionID)
        {
            double[,] terrain = null;
            int rev = 0;

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "select RegionUUID, Revision, Heightfield " +
                            "from terrain where RegionUUID = ?RegionUUID " +
                            "order by Revision desc limit 1";
                    cmd.Parameters.AddValue("RegionUUID", regionID.ToString());

                    using (IDataReader reader = ExecuteReader(cmd))
                    {
                        try
                        {
                            while (reader.Read())
                            {
                                terrain = new double[256, 256];
                                terrain.Initialize();

                                MemoryStream mstr = new MemoryStream((byte[])reader["Heightfield"]);

                                BinaryReader br = new BinaryReader(mstr);
                                for (int x = 0; x < 256; x++)
                                {
                                    for (int y = 0; y < 256; y++)
                                    {
                                        terrain[x, y] = br.ReadDouble();
                                    }
                                    rev = Convert.ToInt32(reader["Revision"]);
                                }
                                m_log.InfoFormat("[REGION DB]: Loaded terrain revision r{0}", rev);
                            }
                        }
                        finally
                        {
                            reader.Close();
                        }
                    }
                }
            }

            return new Tuple<double[,], int>(terrain, rev);
        }

        public void RemoveLandObject(UUID globalID)
        {
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "delete from land where UUID = ?UUID";
                    cmd.Parameters.AddValue("UUID", globalID.ToString());
                    ExecuteNonQuery(cmd);
                }

                // The parcel's privacy settings go with the parcel (a join, a clear of the land).
                RemoveParcelPrivacy(conn, globalID);
            }
        }

        /// <summary>The columns of <c>land</c>, all of them: a parcel's whole row is written, each parameter named as its column (handoff brief 123 item G4).</summary>
        internal static readonly string[] LandColumns =
        {
            "UUID", "RegionUUID", "LocalLandID", "Bitmap", "Name", "Description", "OwnerUUID", "IsGroupOwned", "Area", "AuctionID",
            "Category", "ClaimDate", "ClaimPrice", "GroupUUID", "SalePrice", "LandStatus", "LandFlags", "LandingType",
            "MediaAutoScale", "MediaTextureUUID", "MediaURL", "MusicURL", "PassHours", "PassPrice", "SnapshotUUID",
            "UserLocationX", "UserLocationY", "UserLocationZ", "UserLookAtX", "UserLookAtY", "UserLookAtZ",
            "AuthbuyerID", "OtherCleanTime", "Dwell"
        };

        /// <summary>
        /// The statement that writes a parcel's whole land row, keyed by the parcel's id. It used to be <c>replace into land</c>, which a region of 10.0.x still sends: that one deletes the row and
        /// inserts it again, and knows no table of the privacy settings and leaves their rows alone. This one changes the columns it names, so a column a later minor adds to <c>land</c> keeps its value (ADR 0047).
        /// </summary>
        internal static readonly string UpsertLandSql = NamedColumnUpsert.Build("land", LandColumns, new[] { "UUID" });

        public void StoreLandObject(ILandObject parcel)
        {
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = UpsertLandSql;

                    FillLandCommand(cmd, parcel.landData, parcel.regionUUID);

                    ExecuteNonQuery(cmd);

                    cmd.CommandText = "delete from landaccesslist where " +
                            "LandUUID = ?UUID";

                    ExecuteNonQuery(cmd);

                    cmd.Parameters.Clear();
                    // Expires (region upgrade 7) is the time the entry stops counting, in seconds since 1970 UTC; NULL is for good. A region of 10.0.x names the three old columns and leaves it NULL (ADR 0047).
                    cmd.CommandText = "insert into landaccesslist (LandUUID, " +
                            "AccessUUID, Flags, Expires) values (?LandUUID, ?AccessUUID, " +
                            "?Flags, ?Expires)";

                    DateTime now = DateTime.UtcNow;
                    foreach (ParcelAccessEntry entry in
                            parcel.landData.ParcelAccessList)
                    {
                        if (LandData.IsExpired(entry, now))
                            continue;   // it stopped counting: it is not kept

                        FillLandAccessCommand(cmd, entry, parcel.landData.GlobalID);
                        ExecuteNonQuery(cmd);
                        cmd.Parameters.Clear();
                    }
                }

                StoreParcelPrivacy(conn, parcel.landData, parcel.regionUUID);
            }
        }

        #region Parcel privacy: parcel_privacy (region upgrade 6, handoff brief 123 item P1, ADR 0047)

        // The settings a parcel's holder chooses for who may see and hear the avatars on it (LandData.SeeAVs, AnyAVSounds, GroupAVSounds) are kept in a table of their own, keyed by the parcel's id: land is
        // written a whole row at a time by a region of 10.0.x (replace into land), which a later column would be reset by, so it gains no column until 10.2 (the 10.1 writer names its columns). A parcel has a row only when a setting is off; a parcel with none is open in every way, which is how every parcel stored
        // before the table reads. A failed read or write is never swallowed: a region that read nothing would load every parcel open, and storing them again would then delete the rows of the closed ones.
        // The statements go through ExecuteReader and ExecuteNonQuery, which retry once as the land statements do, and then throw.

        /// <summary>Writes the row of a parcel with a setting off, or removes the row of one with all three on. A failure (after one retry) is thrown, as the land row's own is.</summary>
        internal void StoreParcelPrivacy(MySqlConnection conn, LandData land, UUID regionUUID)
        {
            using (MySqlCommand cmd = conn.CreateCommand())
            {
                if (land.SeeAVs && land.AnyAVSounds && land.GroupAVSounds)
                {
                    cmd.CommandText = "DELETE FROM parcel_privacy WHERE parcel_id = ?parcelID";
                    cmd.Parameters.AddValue("parcelID", land.GlobalID.ToString());
                }
                else
                {
                    cmd.CommandText =
                        "INSERT INTO parcel_privacy (parcel_id, region_id, see_avs, any_av_sounds, group_av_sounds, updated) " +
                        "VALUES (?parcelID, ?regionID, ?seeAvs, ?anyAvSounds, ?groupAvSounds, UNIX_TIMESTAMP()) " +
                        "ON DUPLICATE KEY UPDATE region_id = VALUES(region_id), see_avs = VALUES(see_avs), any_av_sounds = VALUES(any_av_sounds), " +
                        "group_av_sounds = VALUES(group_av_sounds), updated = VALUES(updated)";
                    cmd.Parameters.AddValue("parcelID", land.GlobalID.ToString());
                    cmd.Parameters.AddValue("regionID", regionUUID.ToString());
                    cmd.Parameters.AddValue("seeAvs", land.SeeAVs ? 1 : 0);
                    cmd.Parameters.AddValue("anyAvSounds", land.AnyAVSounds ? 1 : 0);
                    cmd.Parameters.AddValue("groupAvSounds", land.GroupAVSounds ? 1 : 0);
                }
                ExecuteNonQuery(cmd);
            }
        }

        /// <summary>Removes a parcel's row with the parcel. A failure is thrown like the removal of the land row beside it (a row that stays is an orphan, which the next load of the region's land sweeps).</summary>
        private void RemoveParcelPrivacy(MySqlConnection conn, UUID parcelID)
        {
            using (MySqlCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM parcel_privacy WHERE parcel_id = ?parcelID";
                cmd.Parameters.AddValue("parcelID", parcelID.ToString());
                ExecuteNonQuery(cmd);
            }
        }

        /// <summary>
        /// Gives each loaded parcel the settings its row holds (a parcel with no row keeps the open defaults), and removes the region's rows that no loaded parcel has: a region of 10.0.x that joins parcels
        /// deletes the land row of the one that goes and does not know this table, so its row stays; it is never read, and it is swept here. <b>A failed read is thrown</b>, like the read of the land beside
        /// it: the region must not load with the open defaults, because storing the parcels again would delete the row of every closed one.
        /// </summary>
        internal void LoadParcelPrivacy(MySqlConnection conn, UUID regionUUID, List<LandData> parcels)
        {
            Dictionary<string, bool[]> rows = new Dictionary<string, bool[]>(StringComparer.OrdinalIgnoreCase);
            using (MySqlCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT parcel_id, see_avs, any_av_sounds, group_av_sounds FROM parcel_privacy WHERE region_id = ?regionID";
                cmd.Parameters.AddValue("regionID", regionUUID.ToString());
                using (IDataReader reader = ExecuteReader(cmd))
                {
                    while (reader.Read())
                    {
                        // Only a zero is off: a value the code never writes is read as on, which is how a parcel has always behaved.
                        rows[Convert.ToString(reader["parcel_id"])] = new[]
                        {
                            Convert.ToInt32(reader["see_avs"]) != 0, Convert.ToInt32(reader["any_av_sounds"]) != 0, Convert.ToInt32(reader["group_av_sounds"]) != 0,
                        };
                    }
                }
            }

            foreach (LandData land in parcels)
            {
                if (rows.Remove(land.GlobalID.ToString(), out bool[] settings))
                {
                    land.SeeAVs = settings[0];
                    land.AnyAVSounds = settings[1];
                    land.GroupAVSounds = settings[2];
                }
            }

            foreach (string orphan in rows.Keys)
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM parcel_privacy WHERE parcel_id = ?parcelID AND region_id = ?regionID";
                    cmd.Parameters.AddValue("parcelID", orphan);
                    cmd.Parameters.AddValue("regionID", regionUUID.ToString());
                    ExecuteNonQuery(cmd);
                }
            }
            if (rows.Count > 0)
                m_log.DebugFormat("[REGION DB]: {0} privacy row(s) of region {1} belonged to parcels that are gone (removed by a region of an older release) and were removed", rows.Count, regionUUID);
        }

        #endregion

        public string LoadRegionEnvironmentString(UUID regionUUID)
        {
            string result = null;

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    string sql = "SELECT regionUUID,llsd_text FROM regionenvironment where regionUUID = ?regionUUID";

                    cmd.CommandText = sql;
                    cmd.Parameters.AddValue("regionUUID", regionUUID.ToString());

                    using (IDataReader reader = ExecuteReader(cmd))
                    {
                        try
                        {
                            if (reader.Read())
                            {
                                result = Convert.ToString(reader["llsd_text"]);
                            }
                        }
                        finally
                        {
                            reader.Close();
                        }
                    }
                }
            }

            return result;  // caller handles null and string.empty
        }

        public void StoreRegionEnvironmentString(UUID regionID, string llsd_text)
        {
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    string sql = "INSERT INTO regionenvironment (regionUUID,llsd_text) VALUES (?regionUUID,?llsd_text)" +
                                    "ON DUPLICATE KEY UPDATE llsd_text=?llsd_text";

                    cmd.CommandText = sql;
                    cmd.Parameters.AddValue("regionUUID", regionID.ToString());
                    cmd.Parameters.AddValue("llsd_text", llsd_text);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        public void RemoveRegionEnvironment(UUID regionID)
        {
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    string sql = "DELETE FROM regionenvironment WHERE regionUUID = ?regionUUID";

                    cmd.CommandText = sql;
                    cmd.Parameters.AddValue("regionUUID", regionID.ToString());

                    ExecuteNonQuery(cmd);
                }
            }
        }

        #region Extended (EEP) environments: region_environment and parcel_environment (region upgrade 2, brief 16)

        private const string RegionEnvironmentColumns =
            "region_id, env_version, day_cycle, day_asset_id, day_name, day_length, day_offset, track_alt1, track_alt2, track_alt3, flags, allow_parcel_override, source, script_overrides";

        private const string ParcelEnvironmentColumns =
            "parcel_id, region_id, env_version, day_cycle, day_asset_id, day_name, day_length, day_offset, flags, script_overrides";

        private static StoredEnvironment ReadRegionExtEnvironment(IDataReader reader)
        {
            return new StoredEnvironment
            {
                RegionId = new UUID(Convert.ToString(reader["region_id"])),
                ParcelId = UUID.Zero,
                Version = Convert.ToInt32(reader["env_version"]),
                DayCycle = reader["day_cycle"] is DBNull ? null : Convert.ToString(reader["day_cycle"]),
                DayAssetId = new UUID(Convert.ToString(reader["day_asset_id"])),
                DayName = Convert.ToString(reader["day_name"]),
                DayLength = Convert.ToInt32(reader["day_length"]),
                DayOffset = Convert.ToInt32(reader["day_offset"]),
                Altitudes = new double[] { Convert.ToDouble(reader["track_alt1"]), Convert.ToDouble(reader["track_alt2"]), Convert.ToDouble(reader["track_alt3"]) },
                Flags = Convert.ToUInt32(reader["flags"]),
                AllowParcelOverride = Convert.ToInt32(reader["allow_parcel_override"]) != 0,
                Source = Convert.ToByte(reader["source"]),
                ScriptOverrides = reader["script_overrides"] is DBNull ? null : Convert.ToString(reader["script_overrides"]),
            };
        }

        private static StoredEnvironment ReadParcelExtEnvironment(IDataReader reader)
        {
            return new StoredEnvironment
            {
                ParcelId = new UUID(Convert.ToString(reader["parcel_id"])),
                RegionId = new UUID(Convert.ToString(reader["region_id"])),
                Version = Convert.ToInt32(reader["env_version"]),
                DayCycle = reader["day_cycle"] is DBNull ? null : Convert.ToString(reader["day_cycle"]),
                DayAssetId = new UUID(Convert.ToString(reader["day_asset_id"])),
                DayName = Convert.ToString(reader["day_name"]),
                DayLength = Convert.ToInt32(reader["day_length"]),
                DayOffset = Convert.ToInt32(reader["day_offset"]),
                Flags = Convert.ToUInt32(reader["flags"]),
                ScriptOverrides = reader["script_overrides"] is DBNull ? null : Convert.ToString(reader["script_overrides"]),
            };
        }

        public StoredEnvironment LoadRegionExtEnvironment(UUID regionID)
        {
            using (MySqlConnection conn = GetConnection())
            using (MySqlCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT " + RegionEnvironmentColumns + " FROM region_environment WHERE region_id = ?regionID";
                cmd.Parameters.AddValue("regionID", regionID.ToString());
                using (IDataReader reader = cmd.ExecuteReader())
                    return reader.Read() ? ReadRegionExtEnvironment(reader) : null;
            }
        }

        public void StoreRegionExtEnvironment(StoredEnvironment e)
        {
            using (MySqlConnection conn = GetConnection())
            using (MySqlCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText =
                    "INSERT INTO region_environment (region_id, env_version, day_cycle, day_asset_id, day_name, day_length, day_offset, track_alt1, track_alt2, track_alt3, flags, allow_parcel_override, source, script_overrides, updated) " +
                    "VALUES (?regionID, ?version, ?dayCycle, ?dayAsset, ?dayName, ?dayLength, ?dayOffset, ?alt1, ?alt2, ?alt3, ?flags, ?allow, ?source, ?scriptOverrides, UNIX_TIMESTAMP()) " +
                    "ON DUPLICATE KEY UPDATE env_version = VALUES(env_version), day_cycle = VALUES(day_cycle), day_asset_id = VALUES(day_asset_id), day_name = VALUES(day_name), " +
                    "day_length = VALUES(day_length), day_offset = VALUES(day_offset), track_alt1 = VALUES(track_alt1), track_alt2 = VALUES(track_alt2), track_alt3 = VALUES(track_alt3), " +
                    "flags = VALUES(flags), allow_parcel_override = VALUES(allow_parcel_override), source = VALUES(source), script_overrides = VALUES(script_overrides), updated = VALUES(updated)";
                cmd.Parameters.AddValue("regionID", e.RegionId.ToString());
                cmd.Parameters.AddValue("version", e.Version);
                cmd.Parameters.AddValue("dayCycle", e.DayCycle);
                cmd.Parameters.AddValue("dayAsset", e.DayAssetId.ToString());
                cmd.Parameters.AddValue("dayName", e.DayName ?? string.Empty);
                cmd.Parameters.AddValue("dayLength", e.DayLength);
                cmd.Parameters.AddValue("dayOffset", e.DayOffset);
                cmd.Parameters.AddValue("alt1", e.Altitudes[0]);
                cmd.Parameters.AddValue("alt2", e.Altitudes[1]);
                cmd.Parameters.AddValue("alt3", e.Altitudes[2]);
                cmd.Parameters.AddValue("flags", e.Flags);
                cmd.Parameters.AddValue("allow", e.AllowParcelOverride ? 1 : 0);
                cmd.Parameters.AddValue("source", e.Source);
                cmd.Parameters.AddValue("scriptOverrides", e.ScriptOverrides);
                cmd.ExecuteNonQuery();
            }
        }

        public List<StoredEnvironment> LoadParcelExtEnvironments(UUID regionID)
        {
            List<StoredEnvironment> found = new List<StoredEnvironment>();
            using (MySqlConnection conn = GetConnection())
            using (MySqlCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT " + ParcelEnvironmentColumns + " FROM parcel_environment WHERE region_id = ?regionID";
                cmd.Parameters.AddValue("regionID", regionID.ToString());
                using (IDataReader reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                        found.Add(ReadParcelExtEnvironment(reader));
                }
            }
            return found;
        }

        public void StoreParcelExtEnvironment(StoredEnvironment e)
        {
            using (MySqlConnection conn = GetConnection())
            using (MySqlCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText =
                    "INSERT INTO parcel_environment (parcel_id, region_id, env_version, day_cycle, day_asset_id, day_name, day_length, day_offset, flags, script_overrides, updated) " +
                    "VALUES (?parcelID, ?regionID, ?version, ?dayCycle, ?dayAsset, ?dayName, ?dayLength, ?dayOffset, ?flags, ?scriptOverrides, UNIX_TIMESTAMP()) " +
                    "ON DUPLICATE KEY UPDATE region_id = VALUES(region_id), env_version = VALUES(env_version), day_cycle = VALUES(day_cycle), day_asset_id = VALUES(day_asset_id), " +
                    "day_name = VALUES(day_name), day_length = VALUES(day_length), day_offset = VALUES(day_offset), flags = VALUES(flags), script_overrides = VALUES(script_overrides), updated = VALUES(updated)";
                cmd.Parameters.AddValue("parcelID", e.ParcelId.ToString());
                cmd.Parameters.AddValue("regionID", e.RegionId.ToString());
                cmd.Parameters.AddValue("version", e.Version);
                cmd.Parameters.AddValue("dayCycle", e.DayCycle);
                cmd.Parameters.AddValue("dayAsset", e.DayAssetId.ToString());
                cmd.Parameters.AddValue("dayName", e.DayName ?? string.Empty);
                cmd.Parameters.AddValue("dayLength", e.DayLength);
                cmd.Parameters.AddValue("dayOffset", e.DayOffset);
                cmd.Parameters.AddValue("flags", e.Flags);
                cmd.Parameters.AddValue("scriptOverrides", e.ScriptOverrides);
                cmd.ExecuteNonQuery();
            }
        }

        public void RemoveParcelExtEnvironment(UUID parcelID)
        {
            using (MySqlConnection conn = GetConnection())
            using (MySqlCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM parcel_environment WHERE parcel_id = ?parcelID";
                cmd.Parameters.AddValue("parcelID", parcelID.ToString());
                cmd.ExecuteNonQuery();
            }
        }

        #region Terrain PBR materials: region_terrain_materials (region upgrade 4, brief 61, ADR 0043)

        public StoredTerrainMaterials LoadTerrainMaterials(UUID regionID)
        {
            using (MySqlConnection conn = GetConnection())
            using (MySqlCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT material_1, material_2, material_3, material_4, overrides FROM region_terrain_materials WHERE region_id = ?regionID";
                cmd.Parameters.AddValue("regionID", regionID.ToString());
                using (IDataReader reader = cmd.ExecuteReader())
                {
                    if (!reader.Read())
                        return null;

                    StoredTerrainMaterials found = new StoredTerrainMaterials();
                    UUID[] ids = new UUID[StoredTerrainMaterials.Slots];
                    bool all = true;
                    for (int i = 0; i < ids.Length; i++)
                    {
                        if (!UUID.TryParse(Convert.ToString(reader["material_" + (i + 1)]), out ids[i]) || ids[i] == UUID.Zero)
                            all = false;
                    }

                    // A row with a null (or unreadable) id is no set; its overrides are kept.
                    if (all)
                        found.Materials = ids;
                    else
                        m_log.DebugFormat("[REGION DB]: the terrain materials of region {0} are not four ids: read as no material set", regionID);

                    byte[] blob = reader["overrides"] is DBNull ? null : (byte[])reader["overrides"];
                    found.Overrides = StoredTerrainMaterials.DecodeOverrides(blob, out Exception corrupt);
                    if (corrupt != null)
                        m_log.DebugFormat("[REGION DB]: the terrain material overrides of region {0} could not be read ({1}): read as none", regionID, corrupt.GetType().Name);
                    return found;
                }
            }
        }

        public void StoreTerrainMaterials(UUID regionID, StoredTerrainMaterials value)
        {
            UUID[] ids = value.HasMaterials ? value.Materials : new UUID[StoredTerrainMaterials.Slots];
            using (MySqlConnection conn = GetConnection())
            using (MySqlCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText =
                    "INSERT INTO region_terrain_materials (region_id, material_1, material_2, material_3, material_4, overrides, updated) " +
                    "VALUES (?regionID, ?m1, ?m2, ?m3, ?m4, ?overrides, UNIX_TIMESTAMP()) " +
                    "ON DUPLICATE KEY UPDATE material_1 = VALUES(material_1), material_2 = VALUES(material_2), material_3 = VALUES(material_3), material_4 = VALUES(material_4), " +
                    "overrides = VALUES(overrides), updated = VALUES(updated)";
                cmd.Parameters.AddValue("regionID", regionID.ToString());
                cmd.Parameters.AddValue("m1", ids[0].ToString());
                cmd.Parameters.AddValue("m2", ids[1].ToString());
                cmd.Parameters.AddValue("m3", ids[2].ToString());
                cmd.Parameters.AddValue("m4", ids[3].ToString());
                cmd.Parameters.AddValue("overrides", StoredTerrainMaterials.EncodeOverrides(value.Overrides));
                cmd.ExecuteNonQuery();
            }
        }

        public void ClearTerrainMaterials(UUID regionID)
        {
            using (MySqlConnection conn = GetConnection())
            using (MySqlCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM region_terrain_materials WHERE region_id = ?regionID";
                cmd.Parameters.AddValue("regionID", regionID.ToString());
                cmd.ExecuteNonQuery();
            }
        }

        #endregion

        #region Combat settings: regioncombat (region upgrade 8, handoff brief 123 item B6, ADR scripting/0010 point 13)

        public RegionCombatSettings LoadRegionCombat(UUID regionID)
        {
            using (MySqlConnection conn = GetConnection())
            using (MySqlCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText =
                    "SELECT entire_region_damage, allow_damage_adjust, restrict_combat_log, restore_health, invulnerability_time, damage_throttle, health_regen_rate, death_action, damage_limit, " +
                    "hal_damage_adjust_floor, hal_damage_adjust_ceiling, hal_heal_throttle, hal_impact_damage FROM regioncombat WHERE region_id = ?regionID";
                cmd.Parameters.AddValue("regionID", regionID.ToString());
                using (IDataReader reader = cmd.ExecuteReader())
                {
                    if (!reader.Read())
                        return null;

                    return new RegionCombatSettings
                    {
                        EntireRegionDamage = Convert.ToBoolean(reader["entire_region_damage"]),
                        AllowDamageAdjust = Convert.ToBoolean(reader["allow_damage_adjust"]),
                        RestrictCombatLog = Convert.ToBoolean(reader["restrict_combat_log"]),
                        RestoreHealth = Convert.ToBoolean(reader["restore_health"]),
                        InvulnerabilityTime = Convert.ToDouble(reader["invulnerability_time"]),
                        DamageThrottle = Convert.ToDouble(reader["damage_throttle"]),
                        HealthRegenRate = Convert.ToDouble(reader["health_regen_rate"]),
                        DeathAction = Convert.ToInt32(reader["death_action"]),
                        DamageLimit = Convert.ToDouble(reader["damage_limit"]),
                        DamageAdjustFloor = reader["hal_damage_adjust_floor"] is DBNull ? (double?)null : Convert.ToDouble(reader["hal_damage_adjust_floor"]),
                        DamageAdjustCeiling = reader["hal_damage_adjust_ceiling"] is DBNull ? (double?)null : Convert.ToDouble(reader["hal_damage_adjust_ceiling"]),
                        HealThrottle = reader["hal_heal_throttle"] is DBNull ? (double?)null : Convert.ToDouble(reader["hal_heal_throttle"]),
                        ImpactDamage = Convert.ToBoolean(reader["hal_impact_damage"]),
                    };
                }
            }
        }

        public void StoreRegionCombat(UUID regionID, RegionCombatSettings settings)
        {
            using (MySqlConnection conn = GetConnection())
            using (MySqlCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText =
                    "INSERT INTO regioncombat (region_id, entire_region_damage, allow_damage_adjust, restrict_combat_log, restore_health, invulnerability_time, damage_throttle, health_regen_rate, death_action, " +
                    "damage_limit, hal_damage_adjust_floor, hal_damage_adjust_ceiling, hal_heal_throttle, hal_impact_damage, updated) " +
                    "VALUES (?regionID, ?entire, ?adjust, ?restrict, ?restore, ?invulnerability, ?throttle, ?regen, ?action, ?limit, ?floor, ?ceiling, ?heal, ?impact, UNIX_TIMESTAMP()) " +
                    "ON DUPLICATE KEY UPDATE entire_region_damage = VALUES(entire_region_damage), allow_damage_adjust = VALUES(allow_damage_adjust), restrict_combat_log = VALUES(restrict_combat_log), " +
                    "restore_health = VALUES(restore_health), invulnerability_time = VALUES(invulnerability_time), damage_throttle = VALUES(damage_throttle), health_regen_rate = VALUES(health_regen_rate), " +
                    "death_action = VALUES(death_action), damage_limit = VALUES(damage_limit), hal_damage_adjust_floor = VALUES(hal_damage_adjust_floor), " +
                    "hal_damage_adjust_ceiling = VALUES(hal_damage_adjust_ceiling), hal_heal_throttle = VALUES(hal_heal_throttle), hal_impact_damage = VALUES(hal_impact_damage), updated = VALUES(updated)";
                cmd.Parameters.AddValue("regionID", regionID.ToString());
                cmd.Parameters.AddValue("entire", settings.EntireRegionDamage);
                cmd.Parameters.AddValue("adjust", settings.AllowDamageAdjust);
                cmd.Parameters.AddValue("restrict", settings.RestrictCombatLog);
                cmd.Parameters.AddValue("restore", settings.RestoreHealth);
                cmd.Parameters.AddValue("invulnerability", settings.InvulnerabilityTime);
                cmd.Parameters.AddValue("throttle", settings.DamageThrottle);
                cmd.Parameters.AddValue("regen", settings.HealthRegenRate);
                cmd.Parameters.AddValue("action", settings.DeathAction);
                cmd.Parameters.AddValue("limit", settings.DamageLimit);
                cmd.Parameters.AddValue("floor", settings.DamageAdjustFloor.HasValue ? (object)settings.DamageAdjustFloor.Value : DBNull.Value);
                cmd.Parameters.AddValue("ceiling", settings.DamageAdjustCeiling.HasValue ? (object)settings.DamageAdjustCeiling.Value : DBNull.Value);
                cmd.Parameters.AddValue("heal", settings.HealThrottle.HasValue ? (object)settings.HealThrottle.Value : DBNull.Value);
                cmd.Parameters.AddValue("impact", settings.ImpactDamage);
                cmd.ExecuteNonQuery();
            }
        }

        #endregion

        #endregion

        public RegionSettings LoadRegionSettings(UUID regionUUID)
        {
            RegionSettings rs = null;

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "select * from regionsettings where regionUUID = ?RegionUUID";
                    cmd.Parameters.AddValue("regionUUID", regionUUID);

                    using (IDataReader reader = ExecuteReader(cmd))
                    {
                        if (reader.Read())
                        {
                            rs = BuildRegionSettings(reader);
                            rs.OnSave += StoreRegionSettings;

                            reader.Close();
                        }
                        else
                        {
                            reader.Close();

                            rs = new RegionSettings();
                            rs.RegionUUID = regionUUID;
                            rs.OnSave += StoreRegionSettings;

                            StoreRegionSettings(rs);
                        }
                    }
                }
            }

            return rs;
        }

        /// <summary>The columns of <c>regionsettings</c>, all of them, and the parameter of each (handoff brief 123 item G4).</summary>
        internal static readonly string[][] RegionSettingsColumns =
        {
            new[] { "regionUUID", "?RegionUUID" }, new[] { "block_terraform", "?BlockTerraform" }, new[] { "block_fly", "?BlockFly" },
            new[] { "allow_damage", "?AllowDamage" }, new[] { "restrict_pushing", "?RestrictPushing" }, new[] { "allow_land_resell", "?AllowLandResell" },
            new[] { "allow_land_join_divide", "?AllowLandJoinDivide" }, new[] { "block_show_in_search", "?BlockShowInSearch" },
            new[] { "agent_limit", "?AgentLimit" }, new[] { "object_bonus", "?ObjectBonus" }, new[] { "maturity", "?Maturity" },
            new[] { "disable_scripts", "?DisableScripts" }, new[] { "disable_collisions", "?DisableCollisions" }, new[] { "disable_physics", "?DisablePhysics" },
            new[] { "terrain_texture_1", "?TerrainTexture1" }, new[] { "terrain_texture_2", "?TerrainTexture2" },
            new[] { "terrain_texture_3", "?TerrainTexture3" }, new[] { "terrain_texture_4", "?TerrainTexture4" },
            new[] { "elevation_1_nw", "?Elevation1NW" }, new[] { "elevation_2_nw", "?Elevation2NW" }, new[] { "elevation_1_ne", "?Elevation1NE" },
            new[] { "elevation_2_ne", "?Elevation2NE" }, new[] { "elevation_1_se", "?Elevation1SE" }, new[] { "elevation_2_se", "?Elevation2SE" },
            new[] { "elevation_1_sw", "?Elevation1SW" }, new[] { "elevation_2_sw", "?Elevation2SW" },
            new[] { "water_height", "?WaterHeight" }, new[] { "terrain_raise_limit", "?TerrainRaiseLimit" }, new[] { "terrain_lower_limit", "?TerrainLowerLimit" },
            new[] { "use_estate_sun", "?UseEstateSun" }, new[] { "fixed_sun", "?FixedSun" }, new[] { "sun_position", "?SunPosition" },
            new[] { "covenant", "?Covenant" }, new[] { "Sandbox", "?Sandbox" },
            new[] { "sunvectorx", "?SunVectorX" }, new[] { "sunvectory", "?SunVectorY" }, new[] { "sunvectorz", "?SunVectorZ" },
            new[] { "covenantTimeStamp", "?CovenantTimeStamp" }
        };

        /// <summary>
        /// The statement that writes a region's whole settings row, keyed by the region's id. A region of 10.0.x still sends <c>replace into regionsettings</c>; this one changes the columns it names,
        /// so a column a later minor adds to <c>regionsettings</c> keeps its value (ADR 0047).
        /// </summary>
        internal static readonly string UpsertRegionSettingsSql = NamedColumnUpsert.Build("regionsettings",
            RegionSettingsColumns.Select(c => c[0]).ToArray(), RegionSettingsColumns.Select(c => c[1]).ToArray(), new[] { "regionUUID" });

        public void StoreRegionSettings(RegionSettings rs)
        {
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = UpsertRegionSettingsSql;

                    FillRegionSettingsCommand(cmd, rs);

                    ExecuteNonQuery(cmd);
                }
            }
        }

        public List<LandData> LoadLandObjects(UUID regionUUID)
        {
            List<LandData> landData = new List<LandData>();

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "select * from land where RegionUUID = ?RegionUUID";

                    cmd.Parameters.AddValue("RegionUUID", regionUUID.ToString());

                    using (IDataReader reader = ExecuteReader(cmd))
                    {
                        try
                        {
                            while (reader.Read())
                            {
                                LandData newLand = BuildLandData(reader);
                                landData.Add(newLand);
                            }
                        }
                        finally
                        {
                            reader.Close();
                        }
                    }

                    foreach (LandData land in landData)
                    {
                        cmd.Parameters.Clear();

                        cmd.CommandText = "select * from landaccesslist " +
                                "where LandUUID = ?LandUUID";

                        cmd.Parameters.AddValue("LandUUID", land.GlobalID.ToString());

                        using (IDataReader reader = ExecuteReader(cmd))
                        {
                            try
                            {
                                DateTime now = DateTime.UtcNow;
                                while (reader.Read())
                                {
                                    ParcelAccessEntry entry = BuildLandAccessData(reader);
                                    if (!LandData.IsExpired(entry, now))
                                        land.ParcelAccessList.Add(entry);   // one that ran out while the region was down is not loaded, and the next write of the parcel leaves it out
                                }
                            }
                            finally
                            {
                                reader.Close();
                            }
                        }
                    }
                }

                LoadParcelPrivacy(conn, regionUUID, landData);
            }

            return landData;
        }

        public void Shutdown()
        {
        }

        private SceneObjectPart BuildPrim(IDataReader row)
        {
            SceneObjectPart prim = new SceneObjectPart();
            prim.UUID = new UUID(Convert.ToString(row["UUID"]));
            // explicit conversion of integers is required, which sort
            // of sucks.  No idea if there is a shortcut here or not.
            prim.CreationDate = Convert.ToInt32(row["CreationDate"]);
            prim.Name = (String) row["Name"];
            // various text fields
            prim.Text = (String) row["Text"];
            prim.TextColor = Color.FromArgb(Convert.ToInt32(row["ColorA"]),
                                        Convert.ToInt32(row["ColorR"]),
                                        Convert.ToInt32(row["ColorG"]),
                                        Convert.ToInt32(row["ColorB"]));
            prim.Description = (String) row["Description"];
            prim.SitName = (String) row["SitName"];
            prim.TouchName = (String) row["TouchName"];
            // permissions
            prim.ObjectFlags = Convert.ToUInt32(row["ObjectFlags"]);
            prim.CreatorID = new UUID(Convert.ToString(row["CreatorID"]));
            prim.OwnerID = new UUID(Convert.ToString(row["OwnerID"]));
            prim.GroupID = new UUID(Convert.ToString(row["GroupID"]));
            prim.LastOwnerID = new UUID(Convert.ToString(row["LastOwnerID"]));
            prim.OwnerMask = Convert.ToUInt32(row["OwnerMask"]);
            prim.NextOwnerMask = Convert.ToUInt32(row["NextOwnerMask"]);
            prim.GroupMask = Convert.ToUInt32(row["GroupMask"]);
            prim.EveryoneMask = Convert.ToUInt32(row["EveryoneMask"]);
            prim.BaseMask = Convert.ToUInt32(row["BaseMask"]);
            // vectors
            prim.OffsetPosition = new Vector3(
                Convert.ToSingle(row["PositionX"]),
                Convert.ToSingle(row["PositionY"]),
                Convert.ToSingle(row["PositionZ"])
                );
            prim.GroupPosition = new Vector3(
                Convert.ToSingle(row["GroupPositionX"]),
                Convert.ToSingle(row["GroupPositionY"]),
                Convert.ToSingle(row["GroupPositionZ"])
                );
            prim.Velocity = new Vector3(
                Convert.ToSingle(row["VelocityX"]),
                Convert.ToSingle(row["VelocityY"]),
                Convert.ToSingle(row["VelocityZ"])
                );
            prim.PhysicalAngularVelocity = new Vector3(
                Convert.ToSingle(row["AngularVelocityX"]),
                Convert.ToSingle(row["AngularVelocityY"]),
                Convert.ToSingle(row["AngularVelocityZ"])
                );
            // quaternions
            prim.RotationOffset = new Quaternion(
                Convert.ToSingle(row["RotationX"]),
                Convert.ToSingle(row["RotationY"]),
                Convert.ToSingle(row["RotationZ"]),
                Convert.ToSingle(row["RotationW"])
                );

            // We need ServerFlags first, in order to set all the SitTarget data.
            prim.ServerFlags = unchecked((uint)Convert.ToInt32(row["ServerFlags"]));

            Vector3 sitTargetPos = new Vector3(
                Convert.ToSingle(row["SitTargetOffsetX"]),
                Convert.ToSingle(row["SitTargetOffsetY"]),
                Convert.ToSingle(row["SitTargetOffsetZ"])
            );
            Quaternion sitTargetRot = new Quaternion(
                Convert.ToSingle(row["SitTargetOrientX"]),
                Convert.ToSingle(row["SitTargetOrientY"]),
                Convert.ToSingle(row["SitTargetOrientZ"]),
                Convert.ToSingle(row["SitTargetOrientW"])
            );

            // Now the sit target info itself.

            // This function must be called on asset load (inventory rez) or database load (rezzed)
            // with SOP.ServerFlags initialized, which may be updated before return.
            bool sitTargetActive = prim.PrepSitTargetFromStorage(sitTargetPos, sitTargetRot);
            // Even though the prim is set, we need to call this to update the SceneObjectGroup.
            prim.SetSitTarget(sitTargetActive, sitTargetPos, sitTargetRot, false);

            prim.PayPrice[0] = Convert.ToInt32(row["PayPrice"]);
            prim.PayPrice[1] = Convert.ToInt32(row["PayButton1"]);
            prim.PayPrice[2] = Convert.ToInt32(row["PayButton2"]);
            prim.PayPrice[3] = Convert.ToInt32(row["PayButton3"]);
            prim.PayPrice[4] = Convert.ToInt32(row["PayButton4"]);

            prim.Sound = new UUID(row["LoopedSound"].ToString());
            if (prim.Sound == UUID.Zero)
            {
                prim.SoundGain = 0.0f;
                prim.SoundOptions = (byte)SoundFlags.None;
            }
            else
            {
                prim.SoundGain = Convert.ToSingle(row["LoopedSoundGain"]);   // the setter makes a stored NaN (an old database) 0 and holds the rest to 0..1
                // There is no SoundFlags persistence in the MySQL data. Fabricate one. (Another Thoosa improvement.)
                prim.SoundOptions = (byte)SoundFlags.Loop; // If it's persisted at all, it's looped
            }

            if (!(row["TextureAnimation"] is DBNull))
                prim.TextureAnimation = (Byte[])row["TextureAnimation"];
            if (!(row["ParticleSystem"] is DBNull))
                prim.ParticleSystem = (Byte[])row["ParticleSystem"];

            prim.AngularVelocity = new Vector3(
                Convert.ToSingle(row["OmegaX"]),
                Convert.ToSingle(row["OmegaY"]),
                Convert.ToSingle(row["OmegaZ"])
                );

            prim.SetCameraEyeOffset(new Vector3(
                Convert.ToSingle(row["CameraEyeOffsetX"]),
                Convert.ToSingle(row["CameraEyeOffsetY"]),
                Convert.ToSingle(row["CameraEyeOffsetZ"])
                ));

            prim.SetCameraAtOffset(new Vector3(
                Convert.ToSingle(row["CameraAtOffsetX"]),
                Convert.ToSingle(row["CameraAtOffsetY"]),
                Convert.ToSingle(row["CameraAtOffsetZ"])
                ));

            if (Convert.ToInt16(row["ForceMouselook"]) != 0)
                prim.SetForceMouselook(true);

            prim.ScriptAccessPin = Convert.ToInt32(row["ScriptAccessPin"]);

            if (Convert.ToInt16(row["AllowedDrop"]) != 0)
                prim.AllowedDrop = true;

            if (Convert.ToInt16(row["DieAtEdge"]) != 0)
                prim.DIE_AT_EDGE = true;

            prim.SalePrice = Convert.ToInt32(row["SalePrice"]);
            prim.ObjectSaleType = Convert.ToByte(row["SaleType"]);

            prim.Material = Convert.ToByte(row["Material"]);

            if (!(row["ClickAction"] is DBNull))
                prim.ClickAction = (byte)Convert.ToByte(row["ClickAction"]);

            prim.CollisionSound = new UUID(row["CollisionSound"].ToString());
            prim.CollisionSoundVolume = Convert.ToSingle(row["CollisionSoundVolume"]);   // as the sound gain: a stored NaN loads as 0
            prim.LinkNum = Convert.ToInt32(row["LinkNumber"]);

            prim.PassTouches = Convert.ToInt32(row["PassTouches"]) != 0;

            prim.SerializedPhysicsData = null;
            
            if (!(row["PhysicsData"] is System.DBNull))
            {
                byte[] phyData = (byte[])row["PhysicsData"];
                prim.SerializedPhysicsData = phyData;
            }

            prim.ServerWeight = Convert.ToSingle(row["ServerWeight"]);
            prim.StreamingCost = Convert.ToSingle(row["StreamingCost"]);

            PrimDamageColumns.Restore(prim, row[PrimDamageColumns.DamageName], row[PrimDamageColumns.DamageTypeName], row[PrimDamageColumns.HealthName]);

            if (!(row["KeyframeAnimation"] is DBNull))
            {
                ISerializationEngine engine;
                ProviderRegistry.Instance.TryGet<ISerializationEngine>(out engine);
                prim.KeyframeAnimation = engine.MiscObjectSerializer.DeserializeKeyframeAnimationFromBytes((Byte[])row["KeyframeAnimation"]);
                
                //prim.KeyframAnimation could be null if the deserialization failed
                if (prim.KeyframeAnimation != null)
                {
                    // Avoid reloading exception seen on Eagle Aerie
                    if (prim.KeyframeAnimation.TimeList == null)
                    {
                        m_log.ErrorFormat("[KeyframeAnimation]: Invalid time list for '{0}' at {1}", prim.Name, prim.AbsolutePosition);
                        prim.KeyframeAnimation.TimeList = new TimeSpan[0]; // repair it
                        prim.KeyframeAnimation.CurrentAnimationPosition = 0;
                    }
                    else // Avoid reloading persisted data that has out-of-range errors (seen on IB5).
                    if (prim.KeyframeAnimation.CurrentAnimationPosition >= prim.KeyframeAnimation.TimeList.Length)
                    {
                        m_log.ErrorFormat("[KeyframeAnimation]: Invalid current anim position {0} for '{1}' at {2}", prim.KeyframeAnimation.CurrentAnimationPosition, prim.Name, prim.AbsolutePosition);
                        prim.KeyframeAnimation.CurrentAnimationPosition = 0;    // repair by starting over since it wrapped anyway
                    }
                }
            }

            return prim;
        }


        /// <summary>
        /// Build a prim inventory item from the persisted data.
        /// </summary>
        /// <param name="row"></param>
        /// <returns></returns>
        private static TaskInventoryItem BuildItem(IDataReader row)
        {
            TaskInventoryItem taskItem = new TaskInventoryItem();

            taskItem.ItemID = new UUID(Convert.ToString(row["itemID"]));
            taskItem.ParentPartID = new UUID(Convert.ToString(row["primID"]));
            taskItem.AssetID = new UUID(Convert.ToString(row["assetID"]));
            taskItem.ParentID = new UUID(Convert.ToString(row["parentFolderID"]));

            taskItem.InvType       = Convert.ToInt32(row["invType"]);
            taskItem.Type          = Convert.ToInt32(row["assetType"]);

            taskItem.Name          = (String)row["name"];
            taskItem.Description   = (String)row["description"];
            taskItem.CreationDate  = Convert.ToUInt32(row["creationDate"]);
            taskItem.CreatorID = new UUID(Convert.ToString(row["creatorID"]));
            taskItem.OwnerID = new UUID(Convert.ToString(row["ownerID"]));
            taskItem.LastOwnerID = new UUID(Convert.ToString(row["lastOwnerID"]));
            taskItem.GroupID = new UUID(Convert.ToString(row["groupID"]));

            taskItem.NextPermissions = Convert.ToUInt32(row["nextPermissions"]);
            taskItem.CurrentPermissions     = Convert.ToUInt32(row["currentPermissions"]);
            taskItem.BasePermissions      = Convert.ToUInt32(row["basePermissions"]);
            taskItem.EveryonePermissions  = Convert.ToUInt32(row["everyonePermissions"]);
            taskItem.GroupPermissions     = Convert.ToUInt32(row["groupPermissions"]);
            taskItem.Flags         = Convert.ToUInt32(row["flags"]);

            if (Convert.ToInt32(row["canDebitOwner"]) == 1)
            {
                taskItem.PermsGranter = taskItem.OwnerID;
                taskItem.PermsMask |= PERMISSION_DEBIT;
            }

            // NULL is no time: an item stored before 10.1, or last saved by a region of 10.0.x. A value that is not a time of this century in 32 bits is no time either.
            object acquired = row["acquiredDate"];
            if (acquired != DBNull.Value)
            {
                long seconds = Convert.ToInt64(acquired);
                if (seconds > 0 && seconds <= uint.MaxValue)
                    taskItem.AcquiredDate = (uint)seconds;
            }

            return taskItem;
        }

        private static RegionSettings BuildRegionSettings(IDataReader row)
        {
            RegionSettings newSettings = new RegionSettings();

            newSettings.RegionUUID = new UUID(Convert.ToString(row["regionUUID"]));
            newSettings.BlockTerraform = Convert.ToBoolean(row["block_terraform"]);
            newSettings.AllowDamage = Convert.ToBoolean(row["allow_damage"]);
            newSettings.BlockFly = Convert.ToBoolean(row["block_fly"]);
            newSettings.RestrictPushing = Convert.ToBoolean(row["restrict_pushing"]);
            newSettings.AllowLandResell = Convert.ToBoolean(row["allow_land_resell"]);
            newSettings.AllowLandJoinDivide = Convert.ToBoolean(row["allow_land_join_divide"]);
            newSettings.BlockShowInSearch = Convert.ToBoolean(row["block_show_in_search"]);
            newSettings.AgentLimit = Convert.ToInt32(row["agent_limit"]);
            newSettings.ObjectBonus = Convert.ToDouble(row["object_bonus"]);
            newSettings.Maturity = Convert.ToInt32(row["maturity"]);
            newSettings.DisableScripts = Convert.ToBoolean(row["disable_scripts"]);
            newSettings.DisableCollisions = Convert.ToBoolean(row["disable_collisions"]);
            newSettings.DisablePhysics = Convert.ToBoolean(row["disable_physics"]);
            newSettings.TerrainTexture1 = new UUID(Convert.ToString(row["terrain_texture_1"]));
            newSettings.TerrainTexture2 = new UUID(Convert.ToString(row["terrain_texture_2"]));
            newSettings.TerrainTexture3 = new UUID(Convert.ToString(row["terrain_texture_3"]));
            newSettings.TerrainTexture4 = new UUID(Convert.ToString(row["terrain_texture_4"]));
            newSettings.Elevation1NW = Convert.ToDouble(row["elevation_1_nw"]);
            newSettings.Elevation2NW = Convert.ToDouble(row["elevation_2_nw"]);
            newSettings.Elevation1NE = Convert.ToDouble(row["elevation_1_ne"]);
            newSettings.Elevation2NE = Convert.ToDouble(row["elevation_2_ne"]);
            newSettings.Elevation1SE = Convert.ToDouble(row["elevation_1_se"]);
            newSettings.Elevation2SE = Convert.ToDouble(row["elevation_2_se"]);
            newSettings.Elevation1SW = Convert.ToDouble(row["elevation_1_sw"]);
            newSettings.Elevation2SW = Convert.ToDouble(row["elevation_2_sw"]);
            newSettings.WaterHeight = Convert.ToDouble(row["water_height"]);
            newSettings.TerrainRaiseLimit = Convert.ToDouble(row["terrain_raise_limit"]);
            newSettings.TerrainLowerLimit = Convert.ToDouble(row["terrain_lower_limit"]);
            newSettings.UseEstateSun = Convert.ToBoolean(row["use_estate_sun"]);
            newSettings.Sandbox = Convert.ToBoolean(row["sandbox"]);
            newSettings.SunVector = new Vector3 (
                                                 Convert.ToSingle(row["sunvectorx"]),
                                                 Convert.ToSingle(row["sunvectory"]),
                                                 Convert.ToSingle(row["sunvectorz"])
                                                 );
            newSettings.FixedSun = Convert.ToBoolean(row["fixed_sun"]);
            newSettings.SunPosition = Convert.ToDouble(row["sun_position"]);
            newSettings.Covenant = new UUID(Convert.ToString(row["covenant"]));
            newSettings.CovenantLastUpdated = uint.Parse(Convert.ToString(row["covenantTimeStamp"]));

            return newSettings;
        }

        // region land parcel bitmap array with all bits on
        private static byte[] DefaultRegionBitmap()
        {
            byte[] tempBitmap = new byte[512];
            tempBitmap.Initialize();
            for (int x = 0; x < 512; x++)
                tempBitmap[x] = (byte)0xFF;
            return tempBitmap;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="row"></param>
        /// <returns></returns>
        private static LandData BuildLandData(IDataReader row)
        {
            LandData newData = new LandData();

            newData.GlobalID = new UUID(Convert.ToString(row["UUID"]));
            newData.LocalID = Convert.ToInt32(row["LocalLandID"]);

            // Bitmap is a byte[512]
            newData.Bitmap = (row["Bitmap"] is DBNull) ? DefaultRegionBitmap() : (Byte[])row["Bitmap"];
            newData.Name = (String) row["Name"];
            newData.Description = (String) row["Description"];
            newData.OwnerID = new UUID(Convert.ToString(row["OwnerUUID"]));
            newData.IsGroupOwned = Convert.ToBoolean(row["IsGroupOwned"]);
            newData.Area = Convert.ToInt32(row["Area"]);
            newData.AuctionID = Convert.ToUInt32(row["AuctionID"]); //Unimplemented
            newData.Category = (ParcelCategory) Convert.ToInt32(row["Category"]);
                //Enum libsecondlife.Parcel.ParcelCategory
            newData.ClaimDate = Convert.ToInt32(row["ClaimDate"]);
            newData.ClaimPrice = Convert.ToInt32(row["ClaimPrice"]);
            newData.GroupID = new UUID(Convert.ToString(row["GroupUUID"]));
            newData.SalePrice = Convert.ToInt32(row["SalePrice"]);
            newData.Status = (ParcelStatus) Convert.ToInt32(row["LandStatus"]);
                //Enum. libsecondlife.Parcel.ParcelStatus
            newData.Flags = Convert.ToUInt32(row["LandFlags"]);

            newData.LandingType = Convert.ToByte(row["LandingType"]);
            newData.MediaAutoScale = Convert.ToByte(row["MediaAutoScale"]);
            newData.MediaID = new UUID(Convert.ToString(row["MediaTextureUUID"]));
            newData.MediaURL = (String) row["MediaURL"];
            newData.MusicURL = (String) row["MusicURL"];
            newData.PassHours = Convert.ToSingle(row["PassHours"]);
            newData.PassPrice = Convert.ToInt32(row["PassPrice"]);
            UUID authedbuyer = UUID.Zero;
            UUID snapshotID = UUID.Zero;

            UUID.TryParse(Convert.ToString(row["AuthBuyerID"]), out authedbuyer);
            UUID.TryParse(Convert.ToString(row["SnapshotUUID"]), out snapshotID);
            newData.OtherCleanTime = Convert.ToInt32(row["OtherCleanTime"]);
            newData.Dwell = Convert.ToInt32(row["Dwell"]);

            newData.AuthBuyerID = authedbuyer;
            newData.SnapshotID = snapshotID;
            try
            {
                newData.UserLocation =
                    new Vector3(Convert.ToSingle(row["UserLocationX"]), Convert.ToSingle(row["UserLocationY"]),
                                  Convert.ToSingle(row["UserLocationZ"]));
                newData.UserLookAt =
                    new Vector3(Convert.ToSingle(row["UserLookAtX"]), Convert.ToSingle(row["UserLookAtY"]),
                                  Convert.ToSingle(row["UserLookAtZ"]));
            }
            catch (InvalidCastException)
            {
                newData.UserLocation = Vector3.Zero;
                newData.UserLookAt = Vector3.Zero;
                m_log.ErrorFormat("[PARCEL]: unable to get parcel telehub settings for {1}", newData.Name);
            }

            newData.ParcelAccessList = new List<ParcelAccessEntry>();

            return newData;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="row"></param>
        /// <returns></returns>
        internal static ParcelAccessEntry BuildLandAccessData(IDataReader row)
        {
            ParcelAccessEntry entry = new ParcelAccessEntry();
            entry.AgentID = new UUID(Convert.ToString(row["AccessUUID"]));
            entry.Flags = (AccessList) Convert.ToInt32(row["Flags"]);
            // NULL (an entry stored before 10.1, or by a region of 10.0.x, or one that never expires) is no time: for good.
            object expires = row["Expires"];
            entry.Time = expires is DBNull || expires == null
                ? new DateTime()
                : DateTime.UnixEpoch.AddSeconds(Convert.ToInt64(expires));
            return entry;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="val"></param>
        /// <returns></returns>
        private static Array SerializeTerrain(double[,] val)
        {
            MemoryStream str = new MemoryStream(65536*sizeof(double));
            BinaryWriter bw = new BinaryWriter(str);

            // TODO: COMPATIBILITY - Add byte-order conversions
            for (int x = 0; x < 256; x++)
                for (int y = 0; y < 256; y++)
                {
                    double height = val[x, y];
                    if (height == 0.0)
                        height = double.Epsilon;

                    bw.Write(height);
                }

            return str.ToArray();
        }

        /// <summary>
        ///
        /// </summary>
        private static void FillRegionSettingsCommand(MySqlCommand cmd, RegionSettings settings)
        {
            cmd.Parameters.AddValue("RegionUUID", settings.RegionUUID.ToString());
            cmd.Parameters.AddValue("BlockTerraform", settings.BlockTerraform);
            cmd.Parameters.AddValue("BlockFly", settings.BlockFly);
            cmd.Parameters.AddValue("AllowDamage", settings.AllowDamage);
            cmd.Parameters.AddValue("RestrictPushing", settings.RestrictPushing);
            cmd.Parameters.AddValue("AllowLandResell", settings.AllowLandResell);
            cmd.Parameters.AddValue("AllowLandJoinDivide", settings.AllowLandJoinDivide);
            cmd.Parameters.AddValue("BlockShowInSearch", settings.BlockShowInSearch);
            cmd.Parameters.AddValue("AgentLimit", settings.AgentLimit);
            cmd.Parameters.AddValue("ObjectBonus", settings.ObjectBonus);
            cmd.Parameters.AddValue("Maturity", settings.Maturity);
            cmd.Parameters.AddValue("DisableScripts", settings.DisableScripts);
            cmd.Parameters.AddValue("DisableCollisions", settings.DisableCollisions);
            cmd.Parameters.AddValue("DisablePhysics", settings.DisablePhysics);
            cmd.Parameters.AddValue("TerrainTexture1", settings.TerrainTexture1.ToString());
            cmd.Parameters.AddValue("TerrainTexture2", settings.TerrainTexture2.ToString());
            cmd.Parameters.AddValue("TerrainTexture3", settings.TerrainTexture3.ToString());
            cmd.Parameters.AddValue("TerrainTexture4", settings.TerrainTexture4.ToString());
            cmd.Parameters.AddValue("Elevation1NW", settings.Elevation1NW);
            cmd.Parameters.AddValue("Elevation2NW", settings.Elevation2NW);
            cmd.Parameters.AddValue("Elevation1NE", settings.Elevation1NE);
            cmd.Parameters.AddValue("Elevation2NE", settings.Elevation2NE);
            cmd.Parameters.AddValue("Elevation1SE", settings.Elevation1SE);
            cmd.Parameters.AddValue("Elevation2SE", settings.Elevation2SE);
            cmd.Parameters.AddValue("Elevation1SW", settings.Elevation1SW);
            cmd.Parameters.AddValue("Elevation2SW", settings.Elevation2SW);
            cmd.Parameters.AddValue("WaterHeight", settings.WaterHeight);
            cmd.Parameters.AddValue("TerrainRaiseLimit", settings.TerrainRaiseLimit);
            cmd.Parameters.AddValue("TerrainLowerLimit", settings.TerrainLowerLimit);
            cmd.Parameters.AddValue("UseEstateSun", settings.UseEstateSun);
            cmd.Parameters.AddValue("Sandbox", settings.Sandbox);
            cmd.Parameters.AddValue("SunVectorX", settings.SunVector.X);
            cmd.Parameters.AddValue("SunVectorY", settings.SunVector.Y);
            cmd.Parameters.AddValue("SunVectorZ", settings.SunVector.Z);
            cmd.Parameters.AddValue("FixedSun", settings.FixedSun);
            cmd.Parameters.AddValue("SunPosition", settings.SunPosition);
            cmd.Parameters.AddValue("Covenant", settings.Covenant.ToString());
            cmd.Parameters.AddValue("CovenantTimeStamp", settings.CovenantLastUpdated.ToString());
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="row"></param>
        /// <param name="land"></param>
        /// <param name="regionUUID"></param>
        internal static void FillLandCommand(MySqlCommand cmd, LandData land, UUID regionUUID)
        {
            cmd.Parameters.AddValue("UUID", land.GlobalID.ToString());
            cmd.Parameters.AddValue("RegionUUID", regionUUID.ToString());
            cmd.Parameters.AddValue("LocalLandID", land.LocalID);

            // Bitmap is a byte[512]
            cmd.Parameters.AddValue("Bitmap", land.Bitmap);

            cmd.Parameters.AddValue("Name", land.Name);
            cmd.Parameters.AddValue("Description", land.Description);
            cmd.Parameters.AddValue("OwnerUUID", land.OwnerID.ToString());
            cmd.Parameters.AddValue("IsGroupOwned", land.IsGroupOwned);
            cmd.Parameters.AddValue("Area", land.Area);
            cmd.Parameters.AddValue("AuctionID", land.AuctionID); //Unemplemented
            cmd.Parameters.AddValue("Category", land.Category); //Enum libsecondlife.Parcel.ParcelCategory
            cmd.Parameters.AddValue("ClaimDate", land.ClaimDate);
            cmd.Parameters.AddValue("ClaimPrice", land.ClaimPrice);
            cmd.Parameters.AddValue("GroupUUID", land.GroupID.ToString());
            cmd.Parameters.AddValue("SalePrice", land.SalePrice);
            cmd.Parameters.AddValue("LandStatus", land.Status); //Enum. libsecondlife.Parcel.ParcelStatus
            cmd.Parameters.AddValue("LandFlags", land.Flags);
            cmd.Parameters.AddValue("LandingType", land.LandingType);
            cmd.Parameters.AddValue("MediaAutoScale", land.MediaAutoScale);
            cmd.Parameters.AddValue("MediaTextureUUID", land.MediaID.ToString());
            cmd.Parameters.AddValue("MediaURL", land.MediaURL);
            cmd.Parameters.AddValue("MusicURL", land.MusicURL);
            cmd.Parameters.AddValue("PassHours", land.PassHours);
            cmd.Parameters.AddValue("PassPrice", land.PassPrice);
            cmd.Parameters.AddValue("SnapshotUUID", land.SnapshotID.ToString());
            cmd.Parameters.AddValue("UserLocationX", land.UserLocation.X);
            cmd.Parameters.AddValue("UserLocationY", land.UserLocation.Y);
            cmd.Parameters.AddValue("UserLocationZ", land.UserLocation.Z);
            cmd.Parameters.AddValue("UserLookAtX", land.UserLookAt.X);
            cmd.Parameters.AddValue("UserLookAtY", land.UserLookAt.Y);
            cmd.Parameters.AddValue("UserLookAtZ", land.UserLookAt.Z);
            cmd.Parameters.AddValue("AuthBuyerID", land.AuthBuyerID);
            cmd.Parameters.AddValue("OtherCleanTime", land.OtherCleanTime);
            cmd.Parameters.AddValue("Dwell", land.Dwell);
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="row"></param>
        /// <param name="entry"></param>
        /// <param name="parcelID"></param>
        internal static void FillLandAccessCommand(MySqlCommand cmd, ParcelAccessEntry entry, UUID parcelID)
        {
            cmd.Parameters.AddValue("LandUUID", parcelID.ToString());
            cmd.Parameters.AddValue("AccessUUID", entry.AgentID.ToString());
            cmd.Parameters.AddValue("Flags", entry.Flags);
            cmd.Parameters.AddValue("Expires", entry.Time.Ticks == 0
                ? null
                : (object)(long)(LandData.AccessExpiryUtc(entry) - DateTime.UnixEpoch).TotalSeconds);
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="row"></param>
        /// <returns></returns>
        private PrimitiveBaseShape BuildShape(IDataReader row)
        {
            PrimitiveBaseShape s = new PrimitiveBaseShape();
            s.Scale = new Vector3(
                Convert.ToSingle(row["ScaleX"]),
                Convert.ToSingle(row["ScaleY"]),
                Convert.ToSingle(row["ScaleZ"])
                );
            // paths
            s.PCode = Convert.ToByte(row["PCode"]);
            s.PathBegin = Convert.ToUInt16(row["PathBegin"]);
            s.PathEnd = Convert.ToUInt16(row["PathEnd"]);
            s.PathScaleX = Convert.ToByte(row["PathScaleX"]);
            s.PathScaleY = Convert.ToByte(row["PathScaleY"]);
            s.PathShearX = Convert.ToByte(row["PathShearX"]);
            s.PathShearY = Convert.ToByte(row["PathShearY"]);
            s.PathSkew = Convert.ToSByte(row["PathSkew"]);
            s.PathCurve = Convert.ToByte(row["PathCurve"]);
            s.PathRadiusOffset = Convert.ToSByte(row["PathRadiusOffset"]);
            s.PathRevolutions = Convert.ToByte(row["PathRevolutions"]);
            s.PathTaperX = Convert.ToSByte(row["PathTaperX"]);
            s.PathTaperY = Convert.ToSByte(row["PathTaperY"]);
            s.PathTwist = Convert.ToSByte(row["PathTwist"]);
            s.PathTwistBegin = Convert.ToSByte(row["PathTwistBegin"]);
            // profile
            s.ProfileBegin = Convert.ToUInt16(row["ProfileBegin"]);
            s.ProfileEnd = Convert.ToUInt16(row["ProfileEnd"]);
            s.ProfileCurve = Convert.ToByte(row["ProfileCurve"]);
            s.ProfileHollow = Convert.ToUInt16(row["ProfileHollow"]);

            s.TextureEntryBytes = (byte[])row["Texture"];   // also updates Textures
            s.ExtraParams = (byte[]) row["ExtraParams"];

            s.Media = null;
            if (!(row["Media"] is System.DBNull))
            {
                byte[] media = (byte[])row["Media"];
                s.Media = PrimitiveBaseShape.PrimMedia.FromXml(UTF8Encoding.UTF8.GetString(media, 0, media.Length));
            }

            if (!(row["Materials"] is System.DBNull))
            {
                byte[] materials = (byte[])row["Materials"];
                s.RenderMaterials = RenderMaterials.FromBytes(materials, 0);
            }

            s.State = Convert.ToByte(row["State"]);

            s.PreferredPhysicsShape = (LibreMetaverse.PhysicsShapeType) Convert.ToByte(row["PreferredPhysicsShape"]);

            s.VertexCount = (row["VertexCount"] is System.DBNull) ? 0 : Convert.ToInt32(row["VertexCount"]);
            s.HighLODBytes = (row["HighLODBytes"] is System.DBNull) ? 0 : Convert.ToInt32(row["HighLODBytes"]);
            s.MidLODBytes = (row["MidLODBytes"] is System.DBNull) ? 0 : Convert.ToInt32(row["MidLODBytes"]);
            s.LowLODBytes = (row["LowLODBytes"] is System.DBNull) ? 0 : Convert.ToInt32(row["LowLODBytes"]);
            s.LowestLODBytes = (row["LowestLODBytes"] is System.DBNull) ? 0 : Convert.ToInt32(row["LowestLODBytes"]);

            return s;
        }

        private string GenerateInList(IEnumerable<UUID> ids)
        {
            StringBuilder groupIdList = new StringBuilder("(");
            bool first = true;
            foreach (UUID id in ids)
            {
                if (first)
                {
                    first = false;
                }
                else
                {
                    groupIdList.Append(",");
                }

                groupIdList.Append("'" + id.ToString() + "'");
            }


            groupIdList.Append(")");

            return groupIdList.ToString();
        }

        public void CleanObjectInventories(List<UUID> primIds, List<UUID> deletedItems)
        {
            if (deletedItems.Count > 0)
            {
                string query = "DELETE FROM primitems WHERE primID IN ";
                query += this.GenerateInList(primIds);
                query += " AND itemID IN ";
                query += this.GenerateInList(deletedItems);

                lock (m_PrimDBLock)
                {
                    using (MySqlConnection conn = GetConnection())
                    {
                        using (MySqlCommand cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = query;
                            cmd.ExecuteNonQuery();
                        }
                    }
                }
            }
        }

        private string GenerateNumberedInventoryValues(int number)
        {
            string numberString = Convert.ToString(number);

            string valueSet = 
                "(?invType, " +
                "?assetType, ?name, ?description, " +
                "?creationDate, ?nextPermissions, " +
                "?currentPermissions, ?basePermissions, " +
                "?everyonePermissions, ?groupPermissions, " +
                "?flags, ?itemID, ?primID, ?assetID, " +
                "?parentFolderID, ?creatorID, ?ownerID, " +
                "?groupID, ?lastOwnerID, ?canDebitOwner, ?acquiredDate)";

            valueSet = valueSet.Replace(",", numberString + ",").Replace(")", numberString + ")");
            if (number != 0) valueSet = "," + valueSet;

            return valueSet;
        }

        private static void FillItemCommandNumbered(MySqlCommand cmd, TaskInventoryItem taskItem, int number)
        {
            string numString = Convert.ToString(number);

            cmd.Parameters.AddValue("itemID" + numString, taskItem.ItemID);
            cmd.Parameters.AddValue("primID" + numString, taskItem.ParentPartID);
            cmd.Parameters.AddValue("assetID" + numString, taskItem.AssetID);
            cmd.Parameters.AddValue("parentFolderID" + numString, taskItem.ParentID);

            cmd.Parameters.AddValue("invType" + numString, taskItem.InvType);
            cmd.Parameters.AddValue("assetType" + numString, taskItem.Type);

            cmd.Parameters.AddValue("name" + numString, taskItem.Name);
            cmd.Parameters.AddValue("description" + numString, taskItem.Description);
            cmd.Parameters.AddValue("creationDate" + numString, taskItem.CreationDate);
            cmd.Parameters.AddValue("creatorID" + numString, taskItem.CreatorID);
            cmd.Parameters.AddValue("ownerID" + numString, taskItem.OwnerID);
            cmd.Parameters.AddValue("lastOwnerID" + numString, taskItem.LastOwnerID);
            cmd.Parameters.AddValue("groupID" + numString, taskItem.GroupID);
            cmd.Parameters.AddValue("nextPermissions" + numString, taskItem.NextPermissions);
            cmd.Parameters.AddValue("currentPermissions" + numString, taskItem.CurrentPermissions);
            cmd.Parameters.AddValue("basePermissions" + numString, taskItem.BasePermissions);
            cmd.Parameters.AddValue("everyonePermissions" + numString, taskItem.EveryonePermissions);
            cmd.Parameters.AddValue("groupPermissions" + numString, taskItem.GroupPermissions);
            cmd.Parameters.AddValue("flags" + numString, taskItem.Flags);

            // One bit and no granter is stored, and a row read back names the item's owner as the granter: so the bit is written only for a grant the owner made. A script may ask any avatar for the
            // debit permission; written for a stranger's grant, it would read back after a restart as the owner's own and the script would pay from the owner's account with no question asked.
            // (The column and its meaning are unchanged: this writes less, never more.)
            int debitOwner = 0;
            if ((taskItem.PermsMask & PERMISSION_DEBIT) != 0 && taskItem.PermsGranter == taskItem.OwnerID && taskItem.PermsGranter != UUID.Zero)
            {
                debitOwner = 1;
            }

            cmd.Parameters.AddValue("canDebitOwner" + numString, debitOwner);

            // NULL for an item with no recorded time: none is made up (ADR scripting/0005). The statement is an upsert that names its columns, as a region of 10.0.x writes it without this one.
            cmd.Parameters.AddValue("acquiredDate" + numString, taskItem.AcquiredDate != 0 ? (long)taskItem.AcquiredDate : null);
        }

        public void BulkStoreObjectInventories(IEnumerable<KeyValuePair<UUID, IEnumerable<TaskInventoryItem>>> items,
            IEnumerable<KeyValuePair<UUID, IEnumerable<UUID>>> deletedItems)
        {
            lock (m_PrimDBLock)
            {
                using (MySqlConnection conn = GetConnection())
                {
                    //collect prim ids and item ids
                    //BOTH deleted items AND items will have all the prim IDs, so it's safe to use either for 
                    //a list of prim ids
                    List<UUID> primIds = new List<UUID>();
                    List<UUID> deletedItemIds = new List<UUID>();
                    List<UUID> existingItems = new List<UUID>();

                    foreach (KeyValuePair<UUID, IEnumerable<UUID>> prims in deletedItems)
                    {
                        primIds.Add(prims.Key);

                        foreach (UUID item in prims.Value)
                        {
                            deletedItemIds.Add(item);
                        }
                    }

                    foreach (KeyValuePair<UUID, IEnumerable<TaskInventoryItem>> prims in items)
                    {
                        foreach (TaskInventoryItem item in prims.Value)
                        {
                            existingItems.Add(item.ItemID);
                        }
                    }

                    if (primIds.Count == 0) return;

                    this.CleanObjectInventories(primIds, deletedItemIds);

                    if (existingItems.Count == 0) return;


                string primItemsQueryHeader = 
                    "INSERT INTO primitems ("+
                        "invType, assetType, name, "+
                        "description, creationDate, nextPermissions, "+
                        "currentPermissions, basePermissions, "+
                        "everyonePermissions, groupPermissions, "+
                        "flags, itemID, primID, assetID, "+
                        "parentFolderID, creatorID, ownerID, "+
                            "groupID, lastOwnerID, canDebitOwner, acquiredDate) values ";

                    string primItemsQueryEpilogue =
                        " ON DUPLICATE KEY UPDATE " +
                        "invType=VALUES(invType), assetType=VALUES(assetType), " +
                        "name=VALUES(name), description=VALUES(description), " +
                        "creationDate=VALUES(creationDate), nextPermissions=VALUES(nextPermissions), " +
                        "currentPermissions=VALUES(currentPermissions), basePermissions=VALUES(basePermissions), " +
                        "everyonePermissions=VALUES(everyonePermissions), groupPermissions=VALUES(groupPermissions), " +
                        "flags=VALUES(flags), primID=VALUES(primID), assetID=VALUES(assetID), " +
                        "parentFolderID=VALUES(parentFolderID), creatorID=VALUES(creatorID), ownerID=VALUES(ownerID), " +
                        "groupID=VALUES(groupID), lastOwnerID=VALUES(lastOwnerID), canDebitOwner=VALUES(canDebitOwner), " +
                        "acquiredDate=VALUES(acquiredDate) ";

                    int MAX_ITEMS_PER_QUERY = 128;

                    using (MySqlCommand cmd = conn.CreateCommand())
                    {
                        StringBuilder primItemsQuery = new StringBuilder(primItemsQueryHeader);

                        int i = 0;
                        foreach (KeyValuePair<UUID, IEnumerable<TaskInventoryItem>> prims in items)
                        {
                            foreach (TaskInventoryItem item in prims.Value)
                            {
                                primItemsQuery.Append(GenerateNumberedInventoryValues(i));
                                FillItemCommandNumbered(cmd, item, i);

                                if (i == MAX_ITEMS_PER_QUERY)
                                {
                                    cmd.CommandText = primItemsQuery.ToString() + primItemsQueryEpilogue;
                                    cmd.ExecuteNonQuery();

                                    cmd.Parameters.Clear();
                                    primItemsQuery = new StringBuilder(primItemsQueryHeader);

                                    i = 0;
                                }
                                else
                                {
                                    i++;
                                }
                            }
                        }

                        if (i != 0)
                        {
                            cmd.CommandText = primItemsQuery.ToString() + primItemsQueryEpilogue;
                            cmd.ExecuteNonQuery();
                        }
                    }
                }
            }
        }
    }
}
