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
using Halcyon.Physics.Manager;
using ProtoBuf;

namespace Halcyon.Physics
{
    /// <summary>
    /// Describes a material that prims can be made out of
    /// </summary>
    /// <remarks>
    /// Under PhysX this wrapped a native material object. Jolt has no per-shape material that
    /// carries friction and restitution in the form the plugin needs, so the values live here and
    /// the contact callback combines the two touching parts' values itself
    /// (<see cref="CombineFriction"/>, <see cref="CombineRestitution"/>). Nothing native is
    /// held, so a material needs no disposal (the old IsShared and CheckedDispose are gone) and
    /// the presets can be built once, statically.
    ///
    /// The protobuf contract is part of a prim's stored physics properties and must not change.
    /// </remarks>
    [ProtoContract]
    public class Material : IMaterial
    {
        public const int NO_PRESET = -1;
        private const float GRAVITY_MULTIPLIER_DEFAULT = 1.0f;

        /// <summary>
        /// The density of every prim material, in kg/m^3: PRIM_MATERIAL does not change a prim's density or its mass. Measured on Second Life's beta grid (brief 74, 2026-11-24): a cube's mass
        /// is the same for all eight materials, physical and not, and the physics material's density is 1000 for every one of them. Only llSetPhysicsMaterial changes the density.
        /// </summary>
        public const float DEFAULT_DENSITY = 1000.0f;

        /// <summary>The range of density llSetPhysicsMaterial accepts, in kg/m^3 (Second Life's: 1.0 to 22587.0; a value outside it is refused, measured at 30000).</summary>
        public const float MIN_DENSITY = 1.0f;
        public const float MAX_DENSITY = 22587.0f;

        // PhysX collision forces are very strong, so the ground restitution needs to be lowered significantly.
        public static readonly Material GROUND = new Material(0.4f, 0.35f, 0.05f, 1200.0f);
        // For navigable roads, people need a preset that acts mostly like ground.
        public static readonly Material STONE = new Material(0.5f, 0.35f, 0.05f, DEFAULT_DENSITY, LibreMetaverse.Material.Stone);
        public static readonly Material METAL = new Material(0.3f, 0.25f, 0.4f, DEFAULT_DENSITY, LibreMetaverse.Material.Metal);
        public static readonly Material GLASS = new Material(0.2f, 0.15f, 0.7f, DEFAULT_DENSITY, LibreMetaverse.Material.Glass);
        public static readonly Material WOOD = new Material(0.6f, 0.55f, 0.5f, DEFAULT_DENSITY, LibreMetaverse.Material.Wood);
        public static readonly Material FLESH = new Material(0.9f, 0.8f, 0.3f, DEFAULT_DENSITY, LibreMetaverse.Material.Flesh);
        public static readonly Material PLASTIC = new Material(0.4f, 0.35f, 0.7f, DEFAULT_DENSITY, LibreMetaverse.Material.Plastic);
        public static readonly Material RUBBER = new Material(0.9f, 0.87f, 0.9f, DEFAULT_DENSITY, LibreMetaverse.Material.Rubber);
        // Light has glass's friction and restitution (measured: 0.2 and 0.7).
        public static readonly Material LIGHT = new Material(0.2f, 0.15f, 0.7f, DEFAULT_DENSITY, LibreMetaverse.Material.Light);

        private static readonly Material[] MaterialsByOMVEnum = new Material[]
        {
            STONE,  //0...
            METAL,
            GLASS,
            WOOD,
            FLESH,
            PLASTIC,
            RUBBER,
            LIGHT
        };

        [ProtoMember(1)]
        public int MaterialPreset { get; set; }

        [ProtoMember(2)]
        public float Density { get; set; }

        [ProtoMember(3)]
        public float StaticFriction { get; set; }

        [ProtoMember(4)]
        public float DynamicFriction { get; set; }

        [ProtoMember(5)]
        public float Restitution { get; set; }

        [ProtoMember(6)]
        public float GravityMultiplier { get; set; }

        internal static IMaterial FindImpl(LibreMetaverse.Material materialEnum)
        {
            return MaterialsByOMVEnum[Halcyon.Framework.Util.Clamp<int>((int)materialEnum, 0, MaterialsByOMVEnum.Length - 1)];
        }

        /// <summary>
        /// The friction of a contact between two materials.
        /// </summary>
        /// <remarks>
        /// PhysX combined each pair by averaging (its default combine mode, which the plugin never
        /// changed). Jolt's own default is the geometric mean, so the contact callback sets this
        /// value instead.
        /// </remarks>
        public static float CombineFriction(Material a, Material b)
        {
            // PHYSX DIFFERENCE: PhysX kept a static and a dynamic friction coefficient and used the
            // static one until a contact started sliding. Jolt has a single coefficient. The
            // dynamic value is used, so objects resting on a slope start sliding at a slightly
            // shallower angle than before (static friction was 0.05 to 0.1 higher in every preset).
            return (a.DynamicFriction + b.DynamicFriction) * 0.5f;
        }

        /// <summary>
        /// The restitution of a contact between two materials: the average, as PhysX did.
        /// Jolt's own default is the maximum.
        /// </summary>
        public static float CombineRestitution(Material a, Material b)
        {
            return (a.Restitution + b.Restitution) * 0.5f;
        }

        /// <summary>
        /// Used by serialization
        /// </summary>
        public Material()
        {
            //any defaults that may not end up getting set during deserialization of old data must
            //be set here or at their respective property initializer

            //set the GM default
            GravityMultiplier = GRAVITY_MULTIPLIER_DEFAULT;
        }

        public Material(float staticFriction, float dynamicFriction, float restitution, float density, float gravityMultiplier)
        {
            StaticFriction = staticFriction;
            DynamicFriction = dynamicFriction;
            Restitution = restitution;
            Density = density;
            GravityMultiplier = gravityMultiplier;
            MaterialPreset = NO_PRESET;
        }

        public Material(float staticFriction, float dynamicFriction, float restitution, float density)
            : this(staticFriction, dynamicFriction, restitution, density, GRAVITY_MULTIPLIER_DEFAULT)
        {
        }

        /// <summary>
        /// A built-in preset.
        /// </summary>
        private Material(float staticFriction, float dynamicFriction, float restitution, float density, LibreMetaverse.Material presetNumber)
            : this(staticFriction, dynamicFriction, restitution, density, GRAVITY_MULTIPLIER_DEFAULT)
        {
            MaterialPreset = (int)presetNumber;
        }

        /// <summary>
        /// The material to use for a deserialized or received description: the shared preset if
        /// it names one, otherwise this custom material.
        /// </summary>
        public Material ToLocalMaterial()
        {
            if (this.MaterialPreset != NO_PRESET)
            {
                return (Material)FindImpl((LibreMetaverse.Material)this.MaterialPreset);
            }
            else
            {
                return this;
            }
        }

        public Material Duplicate()
        {
            if (this.MaterialPreset != NO_PRESET)
            {
                return (Material)FindImpl((LibreMetaverse.Material)this.MaterialPreset);
            }
            else
            {
                return new Material(StaticFriction, DynamicFriction, Restitution, Density, GravityMultiplier);
            }
        }
    }
}
