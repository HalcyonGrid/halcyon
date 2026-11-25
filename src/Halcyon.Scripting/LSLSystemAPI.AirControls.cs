// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Physics;
using Halcyon.Physics.Manager;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The per-object controls of the air and the sea (ADR physics/0007 item 6; names under ADR phlox/0010's amendment: <c>hal</c> only, no <c>iw</c> original, no alias). With the density
    /// (<c>llSetPhysicsMaterial</c>), the gravity multiplier and <c>llSetBuoyancy</c> they are the whole of a script's fine tuning of the physics (decision 11). Each is the object's, set from any prim of
    /// the linkset on the body the object falls as (as <c>llSetBuoyancy</c> does), stored with the object's physics data, and has a getter. Nothing here reads the wind: <c>llWind</c> keeps its one name.
    /// <para>
    /// The float multiples take 0 to 100 and <c>HAL_DEFAULT</c> (any negative number) to return to the default; the rolling resistance 0 to 1. A value that is not a number changes nothing. A prim that has no
    /// physics body (phantom) keeps nothing, as for <c>llSetBuoyancy</c>, and its getters answer the defaults.
    /// </para>
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>What <c>HAL_DEFAULT</c> is: the value of the constant, answered by <c>halGetRollingResistance</c> while the object has none of its own.</summary>
        private const float HalDefault = -1.0f;

        /// <summary>The body the object falls as: the root prim's. Null while the linkset has none (phantom) or is gone.</summary>
        private JoltPrim ObjectBody()
        {
            if (m_host.ParentGroup == null || m_host.ParentGroup.IsDeleted) return null;
            return m_host.ParentGroup.RootPart.PhysActor;
        }

        /// <summary>
        /// Switches the named <c>HAL_FLUID_*</c> bits of the object's fluid model on (<paramref name="on"/> TRUE) or off (FALSE) and leaves every other bit as it was, as <c>llSetStatus</c> does. Every bit is on
        /// until a script switches it off; a bit that is not defined is ignored. There is no "all" and no "none": a script names the bits it means, so a bit a later release adds is on for it.
        /// </summary>
        public void halSetFluidModel(int flags, int on)
        {
            JoltPrim body = ObjectBody();
            if (body != null) body.SetFluidModel(flags, on != 0);
        }

        /// <summary>TRUE when every named bit is on, else FALSE (also for no bit and for a bit that is not defined). A prim with no physics body answers for the defaults: every defined bit on.</summary>
        public int halGetFluidModel(int flags)
        {
            JoltPrim body = ObjectBody();
            if (body == null) return flags != 0 && FluidBits.Known(flags) == flags ? 1 : 0;
            return body.GetFluidModel(flags) ? 1 : 0;
        }

        public void halSetAirPressureCoefficient(float multiple)
        {
            JoltPrim body = ObjectBody();
            if (body != null) body.AirPressureScale = multiple;
        }

        public float halGetAirPressureCoefficient()
        {
            JoltPrim body = ObjectBody();
            return body == null ? 1.0f : body.AirPressureScale;
        }

        public void halSetAirSkinFriction(float multiple)
        {
            JoltPrim body = ObjectBody();
            if (body != null) body.AirSkinFrictionScale = multiple;
        }

        public float halGetAirSkinFriction()
        {
            JoltPrim body = ObjectBody();
            return body == null ? 1.0f : body.AirSkinFrictionScale;
        }

        public void halSetLiquidDrag(float multiple)
        {
            JoltPrim body = ObjectBody();
            if (body != null) body.LiquidDragScale = multiple;
        }

        public float halGetLiquidDrag()
        {
            JoltPrim body = ObjectBody();
            return body == null ? 1.0f : body.LiquidDragScale;
        }

        /// <summary>
        /// Sets the static friction of the calling prim's material apart from its dynamic friction, which stays (<c>llSetPhysicsMaterial</c> sets both from one number, as it always did). The material becomes
        /// a custom one, as <c>llSetPhysicsMaterial</c>'s does: a preset resolves to the code's table at every load, which would undo the value. Held to 0 to 255, the friction's own range.
        /// <c>HAL_DEFAULT</c> (any negative number) gives the override up, as for the other controls: the static friction is the dynamic one again (ADR physics/0007 item 6's table; brief 82, review
        /// finding F15). It used to be clamped to 0.
        /// </summary>
        public void halSetStaticFriction(float friction)
        {
            JoltPrim body = m_host.PhysActor;
            if (body == null || !float.IsFinite(friction)) return;

            IMaterial current = body.GetMaterial();
            body.SetMaterial(
                new MaterialDesc
                {
                    StaticFriction = friction < 0f ? current.DynamicFriction : friction,
                    DynamicFriction = current.DynamicFriction,
                    Restitution = current.Restitution,
                    Density = current.Density,
                    GravityMultiplier = current.GravityMultiplier,
                    MaterialPreset = MaterialDesc.NO_PRESET,
                },
                false,
                MaterialChanges.Friction);
        }

        /// <summary>The static friction of the calling prim's material (the friction <c>llGetPhysicsMaterial</c> answers); 0 for a prim with no physics body.</summary>
        public float halGetStaticFriction()
        {
            JoltPrim body = m_host.PhysActor;
            return body == null ? 0.0f : body.GetMaterial().StaticFriction;
        }

        public void halSetRollingResistance(float coefficient)
        {
            JoltPrim body = ObjectBody();
            if (body != null) body.RollingResistanceOverride = coefficient;
        }

        public float halGetRollingResistance()
        {
            JoltPrim body = ObjectBody();
            if (body == null) return HalDefault;
            float? own = body.RollingResistanceOverride;
            return own.HasValue ? own.Value : HalDefault;
        }
    }
}
