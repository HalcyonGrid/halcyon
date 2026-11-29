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
    /// (<see cref="CombineStaticFriction"/>, <see cref="CombineDynamicFriction"/>, <see cref="CombineRestitution"/>). Nothing native is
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
        /// The range of density llSetPhysicsMaterial accepts, in kg/m^3: 0.1 to 22587 (a value outside it is refused). The maximum is Second Life's, measured at 30000; the minimum goes below Second Life's 1 so that
        /// a helium balloon is less dense than the air (1.225): a body of 0.1 is finite and stable under the air model (ADR physics/0007 item 2, tested in stage 4 of brief 79a).
        /// </summary>
        public const float MIN_DENSITY = 0.1f;
        public const float MAX_DENSITY = 22587.0f;

        // The presets, as ADR physics/0007 item 2 sets them: real densities (kg/m^3) and, per material, static friction, dynamic friction and restitution, which the pair table below
        // and the combine rule join for any two materials. The sources and the marks of the numbers that have none are in the record.
        // The terrain: soil and grass (unsourced). Its density is the old ground's and is only ever read for the mass of nothing.
        public static readonly Material GROUND = new Material(0.6f, 0.5f, 0.3f, 1200.0f);
        public static readonly Material STONE = new Material(0.6f, 0.5f, 0.6f, 2700.0f, LibreMetaverse.Material.Stone);       // granite, EN 1991-1-1 table A.2
        public static readonly Material METAL = new Material(0.74f, 0.42f, 0.8f, 7850.0f, LibreMetaverse.Material.Metal);    // steel on steel; steel, table A.4
        public static readonly Material GLASS = new Material(0.9f, 0.4f, 0.85f, 2500.0f, LibreMetaverse.Material.Glass);     // glass on glass; glass in sheets, table A.5
        public static readonly Material WOOD = new Material(0.5f, 0.4f, 0.5f, 600.0f, LibreMetaverse.Material.Wood);         // wood on wood; timber, table A.3
        public static readonly Material FLESH = new Material(0.8f, 0.6f, 0.2f, 1050.0f, LibreMetaverse.Material.Flesh);
        public static readonly Material PLASTIC = new Material(0.3f, 0.25f, 0.6f, 1200.0f, LibreMetaverse.Material.Plastic); // acrylic sheet, table A.5
        public static readonly Material RUBBER = new Material(1.0f, 0.8f, 0.85f, 1150.0f, LibreMetaverse.Material.Rubber);   // rubber on concrete; table A.12
        // Light is glass: a lamp is glass (the preset content uses for lamps and glowing prims).
        public static readonly Material LIGHT = new Material(0.9f, 0.4f, 0.85f, 2500.0f, LibreMetaverse.Material.Light);

        /// <summary>
        /// The avatar's row of the pair table: its shoes (static friction, dynamic friction, restitution). Kept here with the other rows so that the table is whole; the avatar's own contact
        /// takes it when the avatar brief applies the avatar's row (<see cref="JoltCharacter"/> still has the material it had).
        /// </summary>
        internal static readonly Material AVATAR_SHOES = new Material(0.7f, 0.6f, 0.15f, 0.0f);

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

        // A value that is not finite (a NaN a script made with (float)"nan", which Utils.Clamp lets through, a stored or received infinity) never stays in a material: it becomes the default (wood's),
        // so that no combine of friction or restitution, no mass and no gravity factor handed to Jolt can be NaN (brief 111, review: a NaN friction froze an avatar for good).
        private const float DEFAULT_DENSITY = 600.0f, DEFAULT_STATIC_FRICTION = 0.5f, DEFAULT_DYNAMIC_FRICTION = 0.4f, DEFAULT_RESTITUTION = 0.5f;

        private float _density, _staticFriction, _dynamicFriction, _restitution, _gravityMultiplier;

        private static float FiniteOr(float value, float fallback)
        {
            return float.IsFinite(value) ? value : fallback;
        }

        [ProtoMember(2)]
        public float Density { get { return _density; } set { _density = FiniteOr(value, DEFAULT_DENSITY); } }

        [ProtoMember(3)]
        public float StaticFriction { get { return _staticFriction; } set { _staticFriction = FiniteOr(value, DEFAULT_STATIC_FRICTION); } }

        [ProtoMember(4)]
        public float DynamicFriction { get { return _dynamicFriction; } set { _dynamicFriction = FiniteOr(value, DEFAULT_DYNAMIC_FRICTION); } }

        [ProtoMember(5)]
        public float Restitution { get { return _restitution; } set { _restitution = FiniteOr(value, DEFAULT_RESTITUTION); } }

        [ProtoMember(6)]
        public float GravityMultiplier { get { return _gravityMultiplier; } set { _gravityMultiplier = FiniteOr(value, GRAVITY_MULTIPLIER_DEFAULT); } }

        internal static IMaterial FindImpl(LibreMetaverse.Material materialEnum)
        {
            return MaterialsByOMVEnum[Halcyon.Framework.Util.Clamp<int>((int)materialEnum, 0, MaterialsByOMVEnum.Length - 1)];
        }

        /// <summary>The rolling resistance of a custom material (it has no preset to take one from, and no stored field: per-object coefficients are a later brief's), wood's.</summary>
        internal const float CUSTOM_ROLLING_RESISTANCE = 0.005f;

        /// <summary>
        /// The coefficient of rolling resistance C_rr of the material (ADR physics/0007 item 5): metal 0.0012 (hardened steel on steel, sourced), rubber 0.012 (tyres on concrete, sourced), glass and
        /// light 0.001, stone 0.002, wood 0.005, plastic 0.005, flesh 0.05, the terrain 0.05 (unsourced). A custom material has <see cref="CUSTOM_ROLLING_RESISTANCE"/>. Not stored: a function of the preset.
        /// </summary>
        public float RollingResistance
        {
            get
            {
                if (ReferenceEquals(this, GROUND)) return 0.05f;

                switch ((LibreMetaverse.Material)MaterialPreset)
                {
                    case LibreMetaverse.Material.Stone: return 0.002f;
                    case LibreMetaverse.Material.Metal: return 0.0012f;
                    case LibreMetaverse.Material.Glass: return 0.001f;
                    case LibreMetaverse.Material.Wood: return 0.005f;
                    case LibreMetaverse.Material.Flesh: return 0.05f;
                    case LibreMetaverse.Material.Plastic: return 0.005f;
                    case LibreMetaverse.Material.Rubber: return 0.012f;
                    case LibreMetaverse.Material.Light: return 0.001f;
                    default: return CUSTOM_ROLLING_RESISTANCE;
                }
            }
        }

        /// <summary>C_rr of a contact: the larger of the two sides' (the softer surface deforms; a modelling choice, unsourced).</summary>
        public static float CombineRollingResistance(Material a, Material b)
        {
            return Math.Max(a.RollingResistance, b.RollingResistance);
        }

        /// <summary>The key of a material in the pair table: a preset's number, the terrain's own, or none (a custom material has no explicit pair).</summary>
        private const int PAIR_TERRAIN = 100;

        private static int PairKeyOf(Material m)
        {
            if (ReferenceEquals(m, GROUND)) return PAIR_TERRAIN;
            return m.MaterialPreset;
        }

        /// <summary>
        /// The pairs the literature gives (ADR physics/0007 item 2), set explicitly: they override the combine rule. Static and dynamic friction; the restitution of these pairs
        /// has no sourced value and follows the rule. Keys are two preset numbers (or <see cref="PAIR_TERRAIN"/>), lower first.
        /// </summary>
        private static readonly Dictionary<(int, int), (float Static, float Dynamic)> ExplicitPairs = new Dictionary<(int, int), (float, float)>
        {
            { OrderedKey((int)LibreMetaverse.Material.Wood, (int)LibreMetaverse.Material.Metal), (0.6f, 0.49f) },       // wood on metal
            { OrderedKey((int)LibreMetaverse.Material.Rubber, PAIR_TERRAIN), (1.0f, 0.8f) },                              // rubber on terrain, as concrete
            { OrderedKey((int)LibreMetaverse.Material.Stone, (int)LibreMetaverse.Material.Wood), (0.62f, 0.5f) },       // concrete on wood; the dynamic value is unsourced
            { OrderedKey((int)LibreMetaverse.Material.Plastic, (int)LibreMetaverse.Material.Metal), (0.2f, 0.2f) },     // polyethylene on steel
        };

        private static (int, int) OrderedKey(int a, int b)
        {
            return a <= b ? (a, b) : (b, a);
        }

        private static bool TryExplicitPair(Material a, Material b, out (float Static, float Dynamic) pair)
        {
            int ka = PairKeyOf(a), kb = PairKeyOf(b);
            if (ka == NO_PRESET || kb == NO_PRESET)
            {
                pair = default;
                return false;
            }

            return ExplicitPairs.TryGetValue(OrderedKey(ka, kb), out pair);
        }

        /// <summary>The geometric mean of two coefficients: a slippery side dominates (PTFE on steel is far nearer PTFE on PTFE than the average of the two).</summary>
        private static float GeometricMean(float a, float b)
        {
            if (a <= 0f || b <= 0f) return 0f;
            return MathF.Sqrt(a * b);
        }

        /// <summary>
        /// The static friction of a contact between two materials: the explicit pair if the literature gives one, else the geometric mean of the two. For custom materials too.
        /// </summary>
        public static float CombineStaticFriction(Material a, Material b)
        {
            (float Static, float Dynamic) pair;
            return TryExplicitPair(a, b, out pair) ? pair.Static : GeometricMean(a.StaticFriction, b.StaticFriction);
        }

        /// <summary>
        /// The dynamic (sliding) friction of a contact between two materials: the explicit pair, else the geometric mean.
        /// </summary>
        public static float CombineDynamicFriction(Material a, Material b)
        {
            (float Static, float Dynamic) pair;
            return TryExplicitPair(a, b, out pair) ? pair.Dynamic : GeometricMean(a.DynamicFriction, b.DynamicFriction);
        }

        /// <summary>
        /// The restitution of a contact between two materials: the geometric mean (a modelling choice; restitution has no sourced rule).
        /// </summary>
        public static float CombineRestitution(Material a, Material b)
        {
            return GeometricMean(a.Restitution, b.Restitution);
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
