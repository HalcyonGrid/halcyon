// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

namespace Halcyon.Physics
{
    /// <summary>
    /// The bits of a body's fluid model (<c>halSetFluidModel</c> / <c>halGetFluidModel</c>, in the pattern of <c>llSetStatus</c>; ADR physics/0007 item 6, as amended by brief 81): one group of bits per medium,
    /// the same effects in each, so that a later medium needs bits and not a function. Each bit switches only its own effect. The values are the script constants <c>HAL_FLUID_*</c>
    /// (<c>Halcyon.Phlox.Compiler.DefaultConstants</c>, which depends on nothing here; a test holds the two equal). What is stored (member 32 of <see cref="PhysicsProperties"/>) is the mask of the
    /// bits switched <b>off</b>, so a bit that was never touched, or that did not exist when the object was stored, is on.
    /// </summary>
    public static class FluidBits
    {
        /// <summary>The wind's push: the air's own velocity is the wind (clear: still air). It acts through the faces, so it needs <see cref="AirDrag"/> to push anything.</summary>
        public const int AirWind = 1;

        /// <summary>The faces' pressure and skin friction in the air (drag, lift, the torque that turns an arrow). Clear, Jolt's own air damping applies instead, so drag is never counted twice and never missing.</summary>
        public const int AirDrag = 2;

        /// <summary>The air's buoyancy (a change of the body's gravity factor).</summary>
        public const int AirBuoyancy = 4;

        /// <summary>The Magnus force on a round body that spins.</summary>
        public const int AirMagnus = 8;

        /// <summary>Drifting with the liquid's own velocity, the sea's current (clear: still water). It acts through the drag, so it needs <see cref="LiquidDrag"/> to carry anything.</summary>
        public const int LiquidCurrent = 16;

        /// <summary>The faces' drag in the liquid and Jolt's own liquid drag terms.</summary>
        public const int LiquidDrag = 32;

        /// <summary>The physical buoyancy in the liquid.</summary>
        public const int LiquidBuoyancy = 64;

        /// <summary>
        /// The bits this code defines (a mask, not a setting: there is no "all" for a script to set, so a bit added in a later release is on for every object and script that came before it). Bits
        /// are only ever added; a bit's value and meaning never change and are never reused.
        /// </summary>
        public const int Defined = AirWind | AirDrag | AirBuoyancy | AirMagnus | LiquidCurrent | LiquidDrag | LiquidBuoyancy;

        /// <summary>The bits that belong to the air.</summary>
        public const int Air = AirWind | AirDrag | AirBuoyancy | AirMagnus;

        /// <summary>The bits that belong to the liquid.</summary>
        public const int Liquid = LiquidCurrent | LiquidDrag | LiquidBuoyancy;

        /// <summary>
        /// The bits that are on, given the stored bits that are switched off (null: none) and the bits the reader defines: every defined bit not switched off. A bit the stored data never heard of is on,
        /// which is what lets a later release add one. <paramref name="defined"/> is a parameter so that a test can define one more bit than this release does.
        /// </summary>
        public static int OnBits(int? off, int defined = Defined)
        {
            return defined & ~(off ?? 0);
        }

        /// <summary>The bits a script named that this code defines (the others are ignored).</summary>
        public static int Known(int flags)
        {
            return flags & Defined;
        }
    }
}
