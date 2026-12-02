using System;
using System.Buffers.Binary;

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
        private const int HeaderLength = 6;
        private const int CollisionPlaneLength = 16;
        private const int FieldsLength = 12 + 6 + 6 + 8 + 6;

        /// <summary>The local id alone (the first four bytes), or null when the data is shorter than that. Enough to tell whose block it is.</summary>
        public static uint? LocalId(byte[] data)
        {
            if (data == null || data.Length < 4)
                return null;
            return BinaryPrimitives.ReadUInt32LittleEndian(data);
        }

        /// <summary>The whole block, or null when the data is too short for what its flag says.</summary>
        public static TerseBlock Decode(byte[] data)
        {
            if (data == null || data.Length < HeaderLength)
                return null;

            bool avatar = data[5] != 0;
            int at = HeaderLength + (avatar ? CollisionPlaneLength : 0);
            if (data.Length < at + FieldsLength)
                return null;

            float[] position =
            {
                BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at)),
                BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at + 4)),
                BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at + 8)),
            };
            at += 12;
            float[] velocity = Sixteens(data, ref at, 3, 128f);
            float[] acceleration = Sixteens(data, ref at, 3, 64f);
            float[] rotation = Sixteens(data, ref at, 4, 1f);
            float[] angular = Sixteens(data, ref at, 3, 64f);

            return new TerseBlock
            {
                LocalId = BinaryPrimitives.ReadUInt32LittleEndian(data),
                State = data[4],
                IsAvatar = avatar,
                Position = position,
                Velocity = velocity,
                Acceleration = acceleration,
                Rotation = rotation,
                AngularVelocity = angular,
            };
        }

        private static float[] Sixteens(byte[] data, ref int at, int count, float range)
        {
            float[] result = new float[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = U16ToFloat(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)), -range, range);
                at += 2;
            }

            return result;
        }

        /// <summary>The viewer's <c>U16_to_F32</c>: the 16-bit value spread over the range, with a value within one step of zero read as zero.</summary>
        private static float U16ToFloat(ushort value, float lower, float upper)
        {
            float delta = upper - lower;
            float v = value / 65535f * delta + lower;
            return MathF.Abs(v) < delta / 65535f ? 0f : v;
        }
    }
}
