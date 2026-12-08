using LibreMetaverse;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Halcyon.Framework
{
    /// <summary>
    ///     Specifies the fields that have been changed when sending a prim or
    ///     avatar update
    /// </summary>
    [Flags]
    public enum PrimUpdateFlags : uint
    {
        None = 0,
        AttachmentPoint = 1 << 0,
        Material = 1 << 1,
        ClickAction = 1 << 2,
        Shape = 1 << 3,
        ParentID = 1 << 4,
        PrimFlags = 1 << 5,
        PrimData = 1 << 6,
        MediaURL = 1 << 7,
        ScratchPad = 1 << 8,
        Textures = 1 << 9,
        TextureAnim = 1 << 10,
        NameValue = 1 << 11,
        Position = 1 << 12,
        Rotation = 1 << 13,
        Velocity = 1 << 14,
        Acceleration = 1 << 15,
        AngularVelocity = 1 << 16,
        CollisionPlane = 1 << 17,
        Text = 1 << 18,
        Particles = 1 << 19,
        ExtraData = 1 << 20,
        Sound = 1 << 21,
        Joint = 1 << 22,
        FindBest = 1 << 23,
        /// <summary>
        /// Set by the scene, for one viewer, on the update of an attachment's prim with a looping sound that the viewer may not hear (ADR 0049 point 7): the object update is written with no sound. It is the one bit
        /// that is not a property of the prim, and so it is not in <see cref="FullUpdate"/> and <see cref="ForcedFullUpdate"/>, which stand for "everything changed" and never take a sound away.
        /// </summary>
        WithoutSound = 1u << 31,
        ForcedFullUpdate = (UInt32.MaxValue >> 1) - 1,
        FullUpdate = UInt32.MaxValue >> 1,

        TerseUpdate = Position | Rotation | Velocity
                      | Acceleration | AngularVelocity
    }

    public static class PrimUpdateFlagsExtensions
    {
        public static bool HasFlag(this PrimUpdateFlags updateFlags, PrimUpdateFlags flag)
        {
            return (updateFlags & flag) == flag;
        }
    }
}
