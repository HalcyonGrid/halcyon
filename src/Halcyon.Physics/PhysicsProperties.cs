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
using System.Linq;
using System.Text;
using Halcyon.Physics.Manager;
using ProtoBuf;

namespace Halcyon.Physics
{
    /// <summary>
    /// Physics properties (see IPhysicsProperties)
    /// </summary>
    [ProtoContract]
    class PhysicsProperties : IPhysicsProperties
    {
        private static readonly log4net.ILog m_log
            = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public PhysicsProperties()
        {
            PassCollisions = false;
            LockedAxes = LibreMetaverse.Vector3.Zero;
        }

        #region Deprecated Properties
        /// <summary>
        /// Deprecated. Retained only for backward compatibility
        /// </summary>
        [Obsolete]
        [ProtoMember(3)]
        private string ForcePbuf1Deprecated
        {
            get
            {
                return null;
            }

            set
            {
                if (value != null)
                {
                    Force = LibreMetaverse.Vector3.Parse(value);
                }
            }
        }

        /// <summary>
        /// Deprecated. Retained only for backward compatibility
        /// </summary>
        [Obsolete]
        [ProtoMember(5)]
        private string TorquePbuf1Deprecated
        {
            get
            {
                return null;
            }

            set
            {
                if (value != null)
                {
                    Torque = LibreMetaverse.Vector3.Parse(value);
                }
            }
        }

        /// <summary>
        /// Deprecated. Retained only for backward compatibility
        /// </summary>
        [Obsolete]
        [ProtoMember(9)]
        private string MoveTargetPbuf1Deprecated
        {
            get
            {
                return null;
            }

            set
            {
                if (value != null)
                {
                    MoveTarget = LibreMetaverse.Vector3.Parse(value);
                }
            }
        }

        /// <summary>
        /// Deprecated. Retained only for backward compatibility
        /// </summary>
        [Obsolete]
        [ProtoMember(11)]
        private string RotLookTargetPbuf1Deprecated
        {
            get
            {
                return null;
            }

            set
            {
                if (value != null)
                {
                    RotLookTarget = LibreMetaverse.Quaternion.Parse(value);
                }
            }
        }

        /// <summary>
        /// Deprecated. Retained only for backward compatibility
        /// </summary>
        [Obsolete]
        [ProtoMember(17)]
        private string AngularVelocityTargetPbuf1Deprecated
        {
            get
            {
                return null;
            }

            set
            {
                if (value != null)
                {
                    AngularVelocityTarget = LibreMetaverse.Vector3.Parse(value);
                }
            }
        }

        /// <summary>
        /// Obsolete field never used in main grid
        /// </summary>
#pragma warning disable PBN0022 // An initializer is the wire format's fallback for an absent field; IsRequired would change the bytes written.
        [Obsolete]
        [ProtoMember(29)]
        private LibreMetaverse.Vector3 Member29_deprecated = LibreMetaverse.Vector3.Zero;
#pragma warning restore PBN0022

        #endregion

        [ProtoMember(1, IsRequired = true)]
        public bool WantsCollisionNotification { get; set; }

        public bool ChildrenWantCollisionNotification { get; set; }

        [ProtoMember(2, IsRequired=true)]
        public bool PassCollisions { get; set; }

        [ProtoMember(19)]
        public LibreMetaverse.Vector3 Force { get; set; }
        [ProtoMember(4)]
        public bool ForceIsLocal { get; set; }

        [ProtoMember(20)]
        public LibreMetaverse.Vector3 Torque { get; set; }
        [ProtoMember(6)]
        public bool TorqueIsLocal { get; set; }

        [ProtoMember(7)]
        public float Buoyancy { get; set; }

        public IMaterial Material 
        {
            get
            {
                return MaterialImpl;
            }

            set
            {
                MaterialImpl = (Material)value;
            }
        }

        /// <summary>
        /// The actual material implementation actively used for this object
        /// </summary>
        [ProtoMember(8)]
        internal Material MaterialImpl { get; set; }

        [ProtoMember(21)]
        public LibreMetaverse.Vector3 MoveTarget { get; set; }
        [ProtoMember(10)]
        public float MoveTargetTau { get; set; }

        [ProtoMember(22)]
        public LibreMetaverse.Quaternion RotLookTarget { get; set; }
        [ProtoMember(12)]
        public float RotLookStrength { get; set; }
        [ProtoMember(13)]
        public float RotLookDamping { get; set; }

        [ProtoMember(14)]
        public PIDHoverFlag HoverType { get; set; }
        [ProtoMember(15)]
        public float HoverHeight { get; set; }
        [ProtoMember(16)]
        public float HoverTau { get; set; }
        [ProtoMember(25)]
        public float HoverDamping { get; set; }

        [ProtoMember(23)]
        public LibreMetaverse.Vector3 AngularVelocityTarget { get; set; }

        [ProtoMember(18)]
        public bool VolumeDetectActive { get; set; }

        /// <summary>
        /// Vehicle specific properties of this prim/group. Will be null if not specified
        /// </summary>
        [ProtoMember(24)]
        public Vehicle.VehicleProperties VehicleProps { get; set; }

        [ProtoMember(26)]
        public LibreMetaverse.Vector3 GrabTarget { get; set; }

        [ProtoMember(27)]
        public float GrabTargetTau { get; set; }

        [ProtoMember(28)]
        public bool BlockGrab { get; set; }

        [ProtoMember(31)]
        public bool BlockGrabObject { get; set; }

        [ProtoMember(30)]
        public LibreMetaverse.Vector3 LockedAxes { get; set; }

        // The per-object fine-tuning controls of the air and the sea (ADR physics/0007 item 6, brief 79c). Each is null while no script has set it, and a field that is absent in stored data
        // (everything stored before these existed) reads as null: the default. Nullable, because the default of a multiple is 1 and not what an absent protobuf number is. 32 to 37; the numbers
        // 3, 5, 9, 11, 17, 29 and 35 are retired and never reused. A reader that does not know these numbers ignores them (ADR 0047).

        /// <summary>
        /// The fluid model's bits (<see cref="FluidBits"/>: the wind, the faces' drag, buoyancy and Magnus in the air; the current, the faces' and Jolt's drag and buoyancy in the liquid) that a script has
        /// switched <b>off</b>. Null: none, which is what stored data without the member means; a bit that was never named, or that a later release adds, is on. The meaning of a stored bit never changes.
        /// It was a nullable boolean, "feels the wind", while the number was unreleased (brief 79c); brief 81 made it this mask.
        /// </summary>
        [ProtoMember(32)]
        public int? FluidOff { get; set; }

        /// <summary>A multiple of the pressure coefficient Cp of the air's faces; null: 1.</summary>
        [ProtoMember(33)]
        public float? AirPressureScale { get; set; }

        /// <summary>A multiple of the skin friction Cf of the air's faces; null: 1.</summary>
        [ProtoMember(34)]
        public float? AirSkinFrictionScale { get; set; }

        // 35 is retired (it was the Magnus switch, a bit of member 32 now) and never reused.

        /// <summary>A multiple of both of the liquid's drags (the faces' in seawater and Jolt's two terms); null: 1.</summary>
        [ProtoMember(36)]
        public float? LiquidDragScale { get; set; }

        /// <summary>The coefficient of rolling resistance C_rr this body rolls with, in place of the pair's; null: the pair's.</summary>
        [ProtoMember(37)]
        public float? RollingResistance { get; set; }


        /// <summary>
        /// Fills out the physics material implementation from the description. Used when
        /// deserializing a physics material
        /// </summary>
        internal void FillMaterialFromDesc()
        {
            MaterialImpl = MaterialImpl.ToLocalMaterial();
        }

        internal static PhysicsProperties DeserializeOrCreateNew(IMaterial fallbackMaterial, byte[] serializedProperties)
        {
            PhysicsProperties properties = null;
            if (serializedProperties != null)
            {
                try
                {
                    using (System.IO.MemoryStream ms = new System.IO.MemoryStream(serializedProperties))
                    {
                        properties = ProtoBuf.Serializer.Deserialize<PhysicsProperties>(ms);
                    }

                    properties.FillMaterialFromDesc();

                    return properties;
                }
                catch (Exception e)
                {
                    //unable to deserialize physics properties, fallthrough
                    m_log.ErrorFormat("[Halcyon.Physics] PhysicsProperties.DeserializeOrCreateNew: Deserialization failed, falling back to defaults: {0}", e);
                }
            }

            properties = new PhysicsProperties();
            properties.Material = fallbackMaterial;

            return properties;
        }
    }
}
