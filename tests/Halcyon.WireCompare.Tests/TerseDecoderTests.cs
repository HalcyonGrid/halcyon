using System;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The own avatar's terse block. <see cref="RegionTerse"/> is a byte-identical copy of <c>LLClientView.CreateAvatarImprovedBlock</c> (a protected method of a class that needs a
    /// whole client stack to build, so the test cannot call it): if the region's layout changes, the copy and this test are updated with it.
    /// </summary>
    [TestFixture]
    public class TerseDecoderTests
    {
        [Test]
        public void An_avatar_block_decodes_to_what_the_region_put_in_within_the_quantisation()
        {
            Vector3 pos = new Vector3(131.25f, 77.5f, 24.125f);
            Vector3 vel = new Vector3(3.0f, -2.5f, 0.4f);
            Vector3 acc = new Vector3(1.5f, 0.25f, -9.8f);
            Quaternion rot = Quaternion.Normalize(new Quaternion(0.1f, -0.2f, 0.6f, 0.7f));
            byte[] data = RegionTerse.AvatarBlock(4242, pos, vel, acc, rot, Vector4.UnitW);

            TerseBlock b = TerseDecoder.Decode(data);
            Assert.That(b, Is.Not.Null);
            Assert.That(b.LocalId, Is.EqualTo(4242u));
            Assert.That(b.IsAvatar, Is.True);
            Assert.That(b.Position, Is.EqualTo(new[] { 131.25f, 77.5f, 24.125f }));
            Assert.That(b.Velocity[0], Is.EqualTo(3.0f).Within(0.01));
            Assert.That(b.Velocity[1], Is.EqualTo(-2.5f).Within(0.01));
            Assert.That(b.Velocity[2], Is.EqualTo(0.4f).Within(0.01));
            Assert.That(b.Acceleration[0], Is.EqualTo(1.5f).Within(0.01));
            Assert.That(b.Acceleration[1], Is.EqualTo(0.25f).Within(0.01));
            Assert.That(b.Acceleration[2], Is.EqualTo(-9.8f).Within(0.01));
            Assert.That(b.Rotation[0], Is.EqualTo(rot.X).Within(0.001));
            Assert.That(b.Rotation[1], Is.EqualTo(rot.Y).Within(0.001));
            Assert.That(b.Rotation[2], Is.EqualTo(rot.Z).Within(0.001));
            Assert.That(b.Rotation[3], Is.EqualTo(rot.W).Within(0.001));
            Assert.That(b.AngularVelocity, Has.All.EqualTo(0f).Within(0.01));
        }

        [Test]
        public void The_whole_velocity_and_acceleration_range_decodes()
        {
            byte[] data = RegionTerse.AvatarBlock(1, Vector3.Zero, new Vector3(-100f, 100f, 0f), new Vector3(-60f, 60f, 0f), Quaternion.Identity, Vector4.UnitW);
            TerseBlock b = TerseDecoder.Decode(data);
            Assert.That(b.Velocity[0], Is.EqualTo(-100f).Within(0.05));
            Assert.That(b.Velocity[1], Is.EqualTo(100f).Within(0.05));
            Assert.That(b.Acceleration[0], Is.EqualTo(-60f).Within(0.05));
            Assert.That(b.Acceleration[1], Is.EqualTo(60f).Within(0.05));
        }

        [Test]
        public void The_local_id_alone_is_little_endian_and_needs_four_bytes()
        {
            Assert.That(TerseDecoder.LocalId(new byte[] { 0x78, 0x56, 0x34, 0x12, 9 }), Is.EqualTo(0x12345678u));
            Assert.That(TerseDecoder.LocalId(new byte[] { 1, 2, 3 }), Is.Null);
            Assert.That(TerseDecoder.LocalId(null), Is.Null);
        }

        [Test]
        public void Data_too_short_for_its_flag_is_not_decoded()
        {
            byte[] data = RegionTerse.AvatarBlock(7, Vector3.One, Vector3.Zero, Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            byte[] cut = new byte[data.Length - 1];
            Array.Copy(data, cut, cut.Length);
            Assert.That(TerseDecoder.Decode(cut), Is.Null);
            Assert.That(TerseDecoder.Decode(new byte[3]), Is.Null);
            Assert.That(TerseDecoder.Decode(null), Is.Null);
        }

        [Test]
        public void A_block_without_the_agent_flag_has_no_collision_plane()
        {
            byte[] data = RegionTerse.AvatarBlock(9, new Vector3(1, 2, 3), Vector3.Zero, Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            // A prim's block: the same fields with the flag clear and no 16-byte plane.
            byte[] prim = new byte[data.Length - 16];
            Array.Copy(data, prim, 6);
            prim[5] = 0;
            Array.Copy(data, 22, prim, 6, data.Length - 22);
            TerseBlock b = TerseDecoder.Decode(prim);
            Assert.That(b, Is.Not.Null);
            Assert.That(b.IsAvatar, Is.False);
            Assert.That(b.Position, Is.EqualTo(new[] { 1f, 2f, 3f }));
        }
    }

    /// <summary>A byte-identical copy of the region's <c>LLClientView.CreateAvatarImprovedBlock</c> (the <c>Data</c> bytes it builds).</summary>
    internal static class RegionTerse
    {
        public static byte[] AvatarBlock(uint localID, Vector3 pos, Vector3 velocity, Vector3 acceleration, Quaternion rotation, Vector4 collisionPlane)
        {
            byte[] bytes = new byte[60];
            int i = 0;

            uint ID = localID;

            bytes[i++] = (byte)(ID % 256);
            bytes[i++] = (byte)((ID >> 8) % 256);
            bytes[i++] = (byte)((ID >> 16) % 256);
            bytes[i++] = (byte)((ID >> 24) % 256);

            bytes[i++] = 0;
            bytes[i++] = 1;

            if (collisionPlane == Vector4.Zero)
            {
                collisionPlane = Vector4.UnitW;
            }

            collisionPlane.ToBytes(bytes, i);
            i += 16;

            byte[] pb = pos.GetBytes();
            Array.Copy(pb, 0, bytes, i, pb.Length);
            i += 12;

            Vector3 internDirec = new Vector3(velocity.X, velocity.Y, velocity.Z);

            internDirec = internDirec / 128.0f;
            // The region writes this with its VectorExtensions (WithX and friends); the vector's components are read-only here, so build it whole.
            internDirec = new Vector3(internDirec.X + 1, internDirec.Y + 1, internDirec.Z + 1);

            ushort InternVelocityX = (ushort)(32768 * internDirec.X);
            ushort InternVelocityY = (ushort)(32768 * internDirec.Y);
            ushort InternVelocityZ = (ushort)(32768 * internDirec.Z);

            ushort ac = 32767;
            bytes[i++] = (byte)(InternVelocityX % 256);
            bytes[i++] = (byte)((InternVelocityX >> 8) % 256);
            bytes[i++] = (byte)(InternVelocityY % 256);
            bytes[i++] = (byte)((InternVelocityY >> 8) % 256);
            bytes[i++] = (byte)(InternVelocityZ % 256);
            bytes[i++] = (byte)((InternVelocityZ >> 8) % 256);

            Utils.UInt16ToBytes(Utils.FloatToUInt16(acceleration.X, -64.0f, 64.0f), bytes, i); i += 2;
            Utils.UInt16ToBytes(Utils.FloatToUInt16(acceleration.Y, -64.0f, 64.0f), bytes, i); i += 2;
            Utils.UInt16ToBytes(Utils.FloatToUInt16(acceleration.Z, -64.0f, 64.0f), bytes, i); i += 2;

            ushort rw, rx, ry, rz;
            rw = (ushort)(32768 * (rotation.W + 1));
            rx = (ushort)(32768 * (rotation.X + 1));
            ry = (ushort)(32768 * (rotation.Y + 1));
            rz = (ushort)(32768 * (rotation.Z + 1));

            bytes[i++] = (byte)(rx % 256);
            bytes[i++] = (byte)((rx >> 8) % 256);
            bytes[i++] = (byte)(ry % 256);
            bytes[i++] = (byte)((ry >> 8) % 256);
            bytes[i++] = (byte)(rz % 256);
            bytes[i++] = (byte)((rz >> 8) % 256);
            bytes[i++] = (byte)(rw % 256);
            bytes[i++] = (byte)((rw >> 8) % 256);

            bytes[i++] = (byte)(ac % 256);
            bytes[i++] = (byte)((ac >> 8) % 256);
            bytes[i++] = (byte)(ac % 256);
            bytes[i++] = (byte)((ac >> 8) % 256);
            bytes[i++] = (byte)(ac % 256);
            bytes[i++] = (byte)((ac >> 8) % 256);

            return bytes;
        }
    }
}
