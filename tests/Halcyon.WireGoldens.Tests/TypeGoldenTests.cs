using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// The value types the region writes into packets, stored objects and LLSD, through the library's own code (D1 part 4): UUID, Vector3, Quaternion, Color4, the texture entry, texture animation and particle system
    /// blocks, the extra parameter blocks, the zero-coding and the number conversions. Golden/libremetaverse/types/.
    /// </summary>
    [TestFixture]
    public class TypeGoldenTests
    {
        [SetUp]
        public void SetUp()
        {
            Golden.UseTheProcessCulture();
        }

        private static string Hex(byte[] bytes)
        {
            return bytes == null ? "null\n" : "byte[" + bytes.Length + "]\n" + ObjectDump.Hex(bytes, bytes.Length);
        }

        private static string Try(Func<string> action)
        {
            try
            {
                return action();
            }
            catch (Exception e)
            {
                return "EXCEPTION " + e.GetType().FullName + "\n";
            }
        }

        [Test]
        public void BasicTypesAsBytesAndText()
        {
            StringBuilder text = new StringBuilder();
            UUID id = Ids.Id(0xabcdef);
            text.Append("uuid ToString ").Append(id).Append('\n');
            text.Append("uuid ToBytes ").Append(Hex(id.GetBytes()));
            text.Append("uuid from bytes at 3 ").Append(new UUID(new byte[] { 9, 9, 9, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 }, 3)).Append('\n');
            foreach (string s in new[] { "00000000-0000-4000-8000-000000abcdef", "{00000000-0000-4000-8000-000000abcdef}", "00000000000040008000000000abcdef", "00000000-0000-4000-8000-000000ABCDEF", "nonsense", "", "00000000-0000-4000-8000" })
            {
                text.Append("uuid TryParse \"").Append(s).Append("\" ").Append(Try(() => { bool ok = UUID.TryParse(s, out UUID parsed); return ok + " " + parsed + "\n"; }));
            }
            text.Append("uuid xor ").Append(Ids.Id(1) ^ Ids.Id(2)).Append('\n');
            text.Append("uuid combine ").Append(UUID.Combine(Ids.Id(1), Ids.Id(2))).Append('\n');
            text.Append("uuid zero is ").Append(UUID.Zero).Append(' ').Append(UUID.Zero == new UUID()).Append('\n');
            text.Append("uuid compare ").Append(Ids.Id(1).CompareTo(Ids.Id(2))).Append(' ').Append(Ids.Id(3).Equals(Ids.Id(3))).Append('\n');
            text.Append("uuid hash ").Append(Ids.Id(5).GetHashCode()).Append('\n');

            Vector3 v = new Vector3(1.5f, -2.25f, 3.0625f);
            text.Append("vector3 ").Append(v).Append(' ').Append(v.ToString()).Append('\n').Append(Hex(v.GetBytes()));
            byte[] big = new byte[20];
            v.ToBytes(big, 4);
            text.Append("vector3 ToBytes at 4 ").Append(Hex(big));
            text.Append("vector3 from bytes ").Append(new Vector3(big, 4)).Append('\n');
            text.Append("vector3 parse ").Append(Try(() => Vector3.Parse("<1, 2, 3>") + " " + Vector3.Parse("<1.5,2.5,3.5>") + "\n"));
            text.Append("vector3 tryparse ").Append(Try(() => { bool ok = Vector3.TryParse("<1,x,3>", out Vector3 p); return ok + " " + p + "\n"; }));
            text.Append("vector3 math ").Append(Vector3.Normalize(new Vector3(3, 4, 0))).Append(' ').Append(Vector3.Cross(Vector3.UnitX, Vector3.UnitY)).Append(' ').Append(Vector3.Distance(Vector3.Zero, new Vector3(1, 2, 2))).Append(' ')
                .Append(Vector3.Transform(new Vector3(1, 0, 0), Matrix4.CreateFromQuaternion(new Quaternion(0, 0, 0.7071068f, 0.7071068f)))).Append('\n');
            text.Append("vector4 ").Append(Hex(new Vector4(1, 2, 3, 4).GetBytes()));
            text.Append("vector3d ").Append(Hex(new Vector3d(1.5, 2.5, 3.5).GetBytes()));

            Quaternion q = new Quaternion(0.1f, 0.2f, 0.3f, 0.9273618f);
            byte[] qb = new byte[16];
            q.ToBytes(qb, 0);
            text.Append("quaternion ").Append(q).Append('\n').Append(Hex(q.GetBytes()));
            text.Append("quaternion from 12 bytes ").Append(Try(() => new Quaternion(q.GetBytes(), 0, true) + "\n"));
            text.Append("quaternion from 16 bytes ").Append(Try(() => new Quaternion(qb, 0, false) + "\n"));
            text.Append("quaternion ToBytes ").Append(Hex(qb));
            text.Append("quaternion normalize ").Append(Quaternion.Normalize(new Quaternion(1, 2, 3, 4))).Append(' ').Append(Quaternion.Normalize(new Quaternion(0, 0, 0, 0))).Append(' ').Append(Quaternion.Normalize(Quaternion.Identity)).Append('\n');
            text.Append("quaternion math ").Append(q * q).Append(' ').Append(Quaternion.Inverse(q)).Append(' ').Append(Quaternion.CreateFromEulers(0.1f, 0.2f, 0.3f)).Append(' ').Append(Quaternion.Slerp(Quaternion.Identity, q, 0.5f)).Append('\n');
            float roll, pitch, yaw;
            q.GetEulerAngles(out roll, out pitch, out yaw);
            text.Append("quaternion euler ").Append(roll.ToString("R", CultureInfo.InvariantCulture)).Append(' ').Append(pitch.ToString("R", CultureInfo.InvariantCulture)).Append(' ').Append(yaw.ToString("R", CultureInfo.InvariantCulture)).Append('\n');

            Color4 c = new Color4(0.25f, 0.5f, 0.75f, 1f);
            text.Append("color4 ").Append(c).Append('\n').Append(Hex(c.GetBytes()));
            text.Append("color4 inverse bytes ").Append(Hex(c.GetBytes(true)));
            text.Append("color4 from bytes ").Append(Try(() => new Color4(c.GetBytes(), 0, false) + " " + new Color4(new byte[] { 64, 128, 192, 255 }, 0, false) + "\n"));

            Golden.CheckText("libremetaverse/types/basic.txt", text.ToString());
        }

        [Test]
        public void ConversionsAndZeroCoding()
        {
            StringBuilder text = new StringBuilder();
            foreach (float f in new[] { -128f, -64.5f, -1f, -0.001f, 0f, 0.001f, 1f, 3.14159f, 64.5f, 127.99f, 128f, 200f, float.NaN })
            {
                ushort u = Utils.FloatToUInt16(f, -128f, 128f);
                text.Append("FloatToUInt16 ").Append(f.ToString("R", CultureInfo.InvariantCulture)).Append(" = ").Append(u).Append(" back ").Append(Utils.UInt16ToFloat(u, -128f, 128f).ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            }
            text.Append("FloatToByte ").Append(Utils.FloatToByte(0.5f, 0f, 1f)).Append(' ').Append(Utils.FloatToByte(2f, 0f, 1f)).Append(' ').Append(Utils.ByteToFloat(128, 0f, 1f).ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            text.Append("UIntsToLong ").Append(Utils.UIntsToLong(256000, 256256)).Append(' ').Append(Utils.UIntsToLong(uint.MaxValue, 1)).Append('\n');
            Utils.LongToUInts(1099511627776UL * 250 + 77, out uint x, out uint y);
            text.Append("LongToUInts ").Append(x).Append(' ').Append(y).Append('\n');
            text.Append("UInt64ToBytes ").Append(Hex(Utils.UInt64ToBytes(0x0102030405060708UL))).Append("UIntToBytes ").Append(Hex(Utils.UIntToBytes(0x01020304u))).Append("UIntToBytesBig ");
            byte[] big = new byte[4];
            Utils.UIntToBytesBig(0x01020304u, big, 0);
            text.Append(Hex(big)).Append("Int16ToBytes ").Append(Hex(Utils.Int16ToBytes(-2))).Append("FloatToBytes ").Append(Hex(Utils.FloatToBytes(1.5f))).Append("DoubleToBytes ").Append(Hex(Utils.DoubleToBytes(1.5)));
            text.Append("StringToBytes ").Append(Hex(Utils.StringToBytes("héllo 中 \U0001F600"))).Append("empty ").Append(Hex(Utils.StringToBytes(string.Empty))).Append("null ").Append(Hex(Utils.StringToBytes(null)));
            text.Append("BytesToString ").Append(Try(() => Utils.BytesToString(new byte[] { 104, 195, 169, 108, 108, 111, 0 }) + "|\n")).Append(Try(() => Utils.BytesToString(new byte[] { 104, 105, 0, 0 }) + "|\n"))
                .Append(Try(() => Utils.BytesToString(new byte[] { 0xff, 0xfe, 65 }) + "|\n")).Append(Try(() => Utils.BytesToString(new byte[0]) + "|\n"));
            text.Append("BytesToHexString ").Append(Utils.BytesToHexString(new byte[] { 1, 171, 255 }, null)).Append(' ').Append(Utils.BytesToHexString(new byte[] { 1, 171, 255 }, "hdr")).Append('\n');
            text.Append("HexStringToBytes ").Append(Hex(Utils.HexStringToBytes("01abff", true))).Append('\n');
            text.Append("Clamp/Lerp ").Append(Utils.Clamp(5, 0, 3)).Append(' ').Append(Utils.Lerp(0f, 10f, 0.25f).ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            text.Append("UnixTime ").Append(Utils.UnixTimeToDateTime(1700000000).ToString("o", CultureInfo.InvariantCulture)).Append(' ').Append(Utils.DateTimeToUnixTime(new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc))).Append('\n');

            byte[][] inputs =
            {
                new byte[] { 0x40, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 5 },
                new byte[] { 0x40, 0, 0, 0, 1, 0 }.Concat(new byte[255]).Concat(new byte[] { 7 }).ToArray(),
                new byte[] { 0x40, 0, 0, 0, 1, 0 }.Concat(new byte[256]).Concat(new byte[] { 7 }).ToArray(),
                new byte[] { 0x40, 0, 0, 0, 1, 0 }.Concat(new byte[1000]).ToArray(),
                new byte[] { 0x40, 0, 0, 0, 1, 0, 1, 2, 3 },
                new byte[] { 0x40, 0, 0, 0, 1, 0, 0, 1, 0, 2, 0, 0, 3 },
                new byte[] { 0x40, 0, 0, 0, 1, 0, 0 },
            };
            for (int i = 0; i < inputs.Length; i++)
            {
                byte[] input = inputs[i];
                byte[] coded = new byte[input.Length * 2 + 8];
                text.Append("ZeroEncode input ").Append(i).Append(' ').Append(Try(() =>
                {
                    int length = Helpers.ZeroEncode(input, input.Length, coded);
                    byte[] result = coded.Take(length).ToArray();
                    byte[] back = new byte[input.Length * 2 + 8];
                    int backLength = Helpers.ZeroDecode(coded, length, back);
                    return length + " " + BitConverter.ToString(result) + " decoded " + backLength + " same=" + back.Take(backLength).SequenceEqual(input) + "\n";
                }));
            }
            text.Append("ZeroDecode raw ").Append(Try(() =>
            {
                byte[] coded = { 0x40, 0, 0, 0, 1, 0, 0, 3, 5, 0, 255, 6 };
                byte[] back = new byte[64];
                int length = Helpers.ZeroDecode(coded, coded.Length, back);
                return length + " " + BitConverter.ToString(back.Take(length).ToArray()) + "\n";
            }));
            text.Append("InventoryCRC ").Append(Helpers.InventoryCRC(1700000000, 0, 5, 7, Ids.Id(1), Ids.Id(2), 100, Ids.Id(3), Ids.Id(4), Ids.Id(5), Ids.Id(6), 0x7fffffff, 1, 0x2000, 0x1000, 0x7ffff)).Append('\n');

            Golden.CheckText("libremetaverse/types/conversions.txt", text.ToString());
        }

        [Test]
        public void TextureEntries()
        {
            StringBuilder text = new StringBuilder();
            Primitive.TextureEntry many = Ids.ManyFaces();
            byte[] bytes = many.GetBytes();
            text.Append("many faces ").Append(Hex(bytes));
            Primitive.TextureEntry read = new Primitive.TextureEntry(bytes, 0, bytes.Length);
            text.Append("read back\n").Append(ObjectDump.Of(read));
            text.Append("written again ").Append(Hex(read.GetBytes())).Append("same bytes ").Append(read.GetBytes().SequenceEqual(bytes)).Append('\n');

            Primitive.TextureEntry plain = new Primitive.TextureEntry(Ids.Id(0x100));
            text.Append("default only ").Append(Hex(plain.GetBytes()));
            text.Append("white ").Append(Hex(new Primitive.TextureEntry(Primitive.TextureEntry.WHITE_TEXTURE).GetBytes()));
            text.Append("empty input ").Append(Try(() => ObjectDump.Of(new Primitive.TextureEntry(new byte[0], 0, 0))));
            text.Append("one byte input ").Append(Try(() => ObjectDump.Of(new Primitive.TextureEntry(new byte[] { 1 }, 0, 1))));
            text.Append("truncated input ").Append(Try(() => ObjectDump.Of(new Primitive.TextureEntry(bytes, 0, bytes.Length / 2))));
            text.Append("from a copy of the object ").Append(Hex(new Primitive.TextureEntry(many).GetBytes()));
            text.Append("osd ").Append(Try(() => LibreMetaverse.StructuredData.OSDParser.SerializeLLSDXmlString(many.GetOSD()) + "\n"));

            Primitive.TextureAnimation animation = new Primitive.TextureAnimation
            {
                Flags = Primitive.TextureAnimMode.ANIM_ON | Primitive.TextureAnimMode.LOOP | Primitive.TextureAnimMode.SMOOTH,
                Face = 3,
                SizeX = 8,
                SizeY = 2,
                Start = 0.5f,
                Length = 16f,
                Rate = 2.5f
            };
            text.Append("texture animation ").Append(Hex(animation.GetBytes()));
            text.Append("texture animation read ").Append(ObjectDump.Of(new Primitive.TextureAnimation(animation.GetBytes(), 0)));
            text.Append("texture animation default ").Append(Hex(new Primitive.TextureAnimation().GetBytes()));

            Golden.CheckText("libremetaverse/types/texture-entry.txt", text.ToString());
        }

        [Test]
        public void ParticleSystemsAndExtraParameters()
        {
            StringBuilder text = new StringBuilder();
            Primitive.ParticleSystem system = new Primitive.ParticleSystem
            {
                CRC = 7,
                PartFlags = 0x103,
                Pattern = Primitive.ParticleSystem.SourcePattern.AngleCone,
                MaxAge = 10f,
                StartAge = 1f,
                InnerAngle = 0.5f,
                OuterAngle = 1.5f,
                BurstRate = 0.25f,
                BurstRadius = 2f,
                BurstSpeedMin = 0.5f,
                BurstSpeedMax = 1.5f,
                BurstPartCount = 6,
                AngularVelocity = new Vector3(0.1f, 0.2f, 0.3f),
                PartAcceleration = new Vector3(0, 0, -0.5f),
                Texture = Ids.Id(0x301),
                Target = Ids.Id(0x302),
                PartDataFlags = Primitive.ParticleSystem.ParticleDataFlags.InterpColor | Primitive.ParticleSystem.ParticleDataFlags.InterpScale | Primitive.ParticleSystem.ParticleDataFlags.Wind
                   ,
                PartMaxAge = 4f,
                PartStartColor = new Color4(1, 0.5f, 0.25f, 1),
                PartEndColor = new Color4(0, 0, 1, 0),
                PartStartScaleX = 0.5f,
                PartStartScaleY = 0.75f,
                PartEndScaleX = 1f,
                PartEndScaleY = 1.25f,
                PartStartGlow = 0.5f,
                PartEndGlow = 0.25f,
                BlendFuncSource = 1,
                BlendFuncDest = 7,
            };
            byte[] extended = system.GetBytes();
            text.Append("particle system, extended ").Append(Hex(extended));
            text.Append("read back ").Append(ObjectDump.Of(new Primitive.ParticleSystem(extended, 0)));
            text.Append("particle system, default ").Append(Hex(new Primitive.ParticleSystem().GetBytes()));
            text.Append("read back, default ").Append(ObjectDump.Of(new Primitive.ParticleSystem(new Primitive.ParticleSystem().GetBytes(), 0)));
            text.Append("read at an offset ").Append(Try(() =>
            {
                byte[] shifted = new byte[extended.Length + 5];
                Buffer.BlockCopy(extended, 0, shifted, 5, extended.Length);
                return ObjectDump.Of(new Primitive.ParticleSystem(shifted, 5));
            }));
            text.Append("read, garbage ").Append(Try(() => ObjectDump.Of(new Primitive.ParticleSystem(new byte[] { 1, 2, 3 }, 0))));

            Primitive prim = new Primitive();
            prim.Flexible = new Primitive.FlexibleData { Softness = 2, Gravity = 1f, Drag = 0.5f, Wind = 2f, Tension = 1.5f, Force = new Vector3(0.5f, 0.25f, 0.125f) };
            prim.Light = new Primitive.LightData { Color = new Color4(1, 0.5f, 0.25f, 0.75f), Radius = 10f, Cutoff = 0.5f, Falloff = 0.75f, Intensity = 0.75f };
            prim.LightMap = new Primitive.LightImage { LightTexture = Ids.Id(0x303), Params = new Vector3(1.5f, 2f, 0.1f) };
            prim.Sculpt = new Primitive.SculptData { SculptTexture = Ids.Id(0x304), Type = SculptType.Mesh };
            text.Append("flexible ").Append(Hex(prim.Flexible.GetBytes())).Append("light ").Append(Hex(prim.Light.GetBytes())).Append("light image ").Append(Hex(prim.LightMap.GetBytes()))
                .Append("sculpt ").Append(Hex(prim.Sculpt.GetBytes()));
            byte[] all = prim.GetExtraParamsBytes();
            text.Append("extra params, all four ").Append(Hex(all));
            Primitive parsed = new Primitive();
            int used = parsed.SetExtraParamsFromBytes(all, 0);
            text.Append("extra params read back, ").Append(used).Append(" bytes\n")
                .Append(ObjectDump.Of(parsed.Flexible)).Append(ObjectDump.Of(parsed.Light)).Append(ObjectDump.Of(parsed.LightMap)).Append(ObjectDump.Of(parsed.Sculpt));
            text.Append("extra params, none ").Append(Hex(new Primitive().GetExtraParamsBytes()));
            text.Append("flexible read at 0, short ").Append(Try(() => ObjectDump.Of(new Primitive.FlexibleData(new byte[3], 0))));
            text.Append("light read, short ").Append(Try(() => ObjectDump.Of(new Primitive.LightData(new byte[3], 0))));

            Golden.CheckText("libremetaverse/types/particles-and-extra-params.txt", text.ToString());
        }
    }
}
