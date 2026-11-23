using System;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>A terse object block's <c>Data</c> bytes, decoded.</summary>
    internal sealed class TerseBlock
    {
        public uint LocalId { get; init; }

        public byte State { get; init; }

        /// <summary>The "agent" flag: set for an avatar, which carries a collision plane.</summary>
        public bool IsAvatar { get; init; }

        public float[] Position { get; init; }

        public float[] Velocity { get; init; }

        public float[] Acceleration { get; init; }

        public float[] Rotation { get; init; }

        public float[] AngularVelocity { get; init; }
    }

    /// <summary>
    /// The compressed terse form (<c>LLClientView.CreateAvatarImprovedBlock</c>; the viewer's <c>processUpdateMessage</c>, case OUT_TERSE_IMPROVED): local id 4 bytes, state 1,
    /// the agent flag 1, a collision plane of 16 when the flag is set, the position as three 32-bit floats, then 16-bit velocity (plus or minus 128), acceleration (plus or minus 64),
    /// rotation (four, plus or minus 1) and angular velocity (plus or minus 64).
    /// </summary>
    internal static class TerseDecoder
    {
        /// <summary>The local id alone (the first four bytes), or null when the data is shorter than that. Enough to tell whose block it is.</summary>
        public static uint? LocalId(byte[] data)
        {
            throw new NotImplementedException();
        }

        /// <summary>The whole block, or null when the data is too short for what its flag says.</summary>
        public static TerseBlock Decode(byte[] data)
        {
            throw new NotImplementedException();
        }
    }
}
