using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Halcyon.WireCompare;
using LibreMetaverse;
using LibreMetaverse.Packets;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// A synthetic capture seeded with distinctive secrets and other people's data, for the canary test (ADR 0041, "Security and privacy" point 3): one packet of every message class
    /// LibreMetaverse defines, every field filled by type with values the test knows, plus the packets that carry what matters most (a circuit code and session, simulator addresses and
    /// ports, chat, an instant message, a name reply, another avatar's terse update). Nothing in it is a real session.
    /// </summary>
    internal sealed class CanaryCapture
    {
        public const string IpOne = "203.0.113.77";
        public const string IpTwo = "198.51.100.200";
        public const uint CircuitCode = 3_235_827_252;
        public const ushort SimPort = 13333;
        public const ulong RegionHandle = 1_234_567_890_123_456_789UL;

        public UUID Agent { get; } = UUID.Random();

        public UUID Session { get; } = UUID.Random();

        public UUID SecureSession { get; } = UUID.Random();

        public UUID OtherAvatar { get; } = UUID.Random();

        /// <summary>Every UUID the capture holds, other than the own agent id and session id (which get roles, and must not appear either).</summary>
        public HashSet<UUID> Uuids { get; } = new HashSet<UUID>();

        /// <summary>Text tokens that must not appear (byte array canaries, chat, names, capability paths).</summary>
        public HashSet<string> Texts { get; } = new HashSet<string>();

        /// <summary>Numbers that must not appear as values: the denied fields' canaries.</summary>
        public HashSet<decimal> Numbers { get; } = new HashSet<decimal>();

        /// <summary>Components of another person's position, which must not appear as text at any rounding of two decimals or more.</summary>
        public List<float> OtherPositions { get; } = new List<float>();

        /// <summary>
        /// The floats the canary put into the byte fields that hold another avatar's motion in the full forms: <c>ObjectUpdate.ObjectData</c> and the bytes of <c>ObjectUpdateCompressed.Data</c>. The canary's other byte
        /// arrays are ASCII, so a reducer that started decoding these would not be caught by them; these are real floats, and they are also in <see cref="OtherPositions"/>.
        /// </summary>
        public List<float> ObjectDataFloats { get; } = new List<float>();

        /// <summary>The owner's own absolute position, which is the origin of the relative ones a signature writes and must not appear either.</summary>
        public List<float> OwnPositions { get; } = new List<float> { 131.25f, 77.5f, 24.125f };

        /// <summary>
        /// The absolute positions the viewer patch's record events carry (brief 57: region coordinates as decoded), seeded by the viewer-record canary: the origin of the stay is the first of them, and no
        /// one of them may appear in a signature or a report at any rounding.
        /// </summary>
        public List<float> ViewerPositions { get; } = new List<float> { 203.4375f, 118.8125f, 36.6875f };

        /// <summary>
        /// An absolute place near the region's corner where the canary's avatar sits down (the reviewer's case: a seat within 50 m of the corner, whose frame puts the avatar's position next to zero). Not a member of <see cref="ViewerPositions"/>
        /// so that the first part of the canary is untouched; the canary checks it with them.
        /// </summary>
        public float[] SeatOrigin { get; } = { 21.4375f, 17.8125f, 24.6875f };

        /// <summary>
        /// Every numeric field of every message gets a value of its own, recorded here by message, block and field name (the names LibreMetaverse gave them; written without any list of the reducer's). The test
        /// then fails if a value shows up in the signature for a field that is not on the reviewed allowlist, whatever the field is called.
        /// </summary>
        public List<Seed> Seeds { get; } = new List<Seed>();

        public int Skipped { get; private set; }

        public List<string> SkippedNames { get; } = new List<string>();

        public int Built { get; private set; }

        public byte[] Bytes { get; private set; }

        private int _counter;
        private readonly Random _random = new Random(4101);
        private string _message;
        private string _block;

        public CanaryCapture()
        {
            Build();
        }

        private UUID NextUuid()
        {
            UUID u = UUID.Random();
            Uuids.Add(u);
            return u;
        }

        private void Build()
        {
            SessionBuilder s = new SessionBuilder();
            Uuids.Add(Agent);
            Uuids.Add(Session);
            Uuids.Add(SecureSession);
            Uuids.Add(OtherAvatar);

            s.Out(Msg.UseCircuitCode(CircuitCode, Session, Agent), reliable: true).Advance(1000);
            Numbers.Add(CircuitCode);

            // Simulator addresses and ports, as the region sends them: the address is four bytes in the order the viewer reads them.
            EnableSimulatorPacket es = (EnableSimulatorPacket)Packet.BuildPacket(PacketType.EnableSimulator);
            es.SimulatorInfo.Handle = RegionHandle;
            es.SimulatorInfo.IP = IpValue(IpOne);
            es.SimulatorInfo.Port = SimPort;
            s.In(es, reliable: true).Advance(1000);
            Numbers.Add(RegionHandle);
            Numbers.Add(IpValue(IpOne));
            Numbers.Add(Swapped(IpValue(IpOne)));
            Numbers.Add(SimPort);

            TeleportFinishPacket tf = (TeleportFinishPacket)Packet.BuildPacket(PacketType.TeleportFinish);
            tf.Info.AgentID = Agent;
            tf.Info.SimIP = IpValue(IpTwo);
            tf.Info.SimPort = 13334;
            tf.Info.RegionHandle = RegionHandle + 5;
            tf.Info.SeedCapability = Text("http://sim.example/cap/SEEDCAPABILITYSECRET");
            tf.Info.TeleportFlags = 4;
            Texts.Add("SEEDCAPABILITYSECRET");
            Texts.Add("sim.example");
            s.In(tf, reliable: true).Advance(1000);
            Numbers.Add(IpValue(IpTwo));
            Numbers.Add(Swapped(IpValue(IpTwo)));
            Numbers.Add(13334);
            Numbers.Add(RegionHandle + 5);

            // Chat, an instant message, a name reply: other people's words and names.
            string chat = Token("CHATLINE");
            s.Out(Msg.Chat(Agent, Session, chat, 0));
            ChatFromSimulatorPacket cfs = (ChatFromSimulatorPacket)Packet.BuildPacket(PacketType.ChatFromSimulator);
            cfs.ChatData.FromName = Text(Token("FROMNAME"));
            cfs.ChatData.SourceID = OtherAvatar;
            cfs.ChatData.OwnerID = NextUuid();
            cfs.ChatData.Message = Text(Token("SIMCHAT"));
            cfs.ChatData.Position = new Vector3(Other(), Other(), Other());
            s.In(cfs);

            ImprovedInstantMessagePacket im = (ImprovedInstantMessagePacket)Packet.BuildPacket(PacketType.ImprovedInstantMessage);
            im.AgentData.AgentID = Agent;
            im.AgentData.SessionID = Session;
            im.MessageBlock.FromGroup = false;
            im.MessageBlock.ToAgentID = OtherAvatar;
            im.MessageBlock.ID = NextUuid();
            im.MessageBlock.RegionID = NextUuid();
            im.MessageBlock.Position = new Vector3(Other(), Other(), Other());
            im.MessageBlock.FromAgentName = Text(Token("IMFROMNAME"));
            im.MessageBlock.Message = Text(Token("IMTEXT"));
            im.MessageBlock.BinaryBucket = Text(Token("IMBUCKET"));
            im.MessageBlock.Timestamp = 1_700_000_123;
            Numbers.Add(1_700_000_123);
            s.Out(im, reliable: true);

            UUIDNameReplyPacket nr = (UUIDNameReplyPacket)Packet.BuildPacket(PacketType.UUIDNameReply);
            nr.UUIDNameBlock = new[]
            {
                new UUIDNameReplyPacket.UUIDNameBlockBlock { ID = OtherAvatar, FirstName = Text(Token("FIRSTNAME")), LastName = Text(Token("LASTNAME")) },
                new UUIDNameReplyPacket.UUIDNameBlockBlock { ID = NextUuid(), FirstName = Text(Token("FIRSTNAME")), LastName = Text(Token("LASTNAME")) },
            };
            s.In(nr);

            // The own avatar is announced, then another avatar's terse update and the own avatar's.
            Vector3 theirs = new Vector3(123.4567f, 78.9012f, 25.5555f);
            OtherPositions.AddRange(new[] { theirs.X, theirs.Y, theirs.Z });
            s.In(Msg.ObjectUpdate(65535, (4242u, Agent, (byte)47, 0x10u), (5151u, OtherAvatar, (byte)47, 0x20u)));
            s.In(Msg.Terse(65535,
                RegionTerse.AvatarBlock(4242, new Vector3(131.25f, 77.5f, 24.125f), new Vector3(2f, 0f, 0f), Vector3.Zero, Quaternion.Identity, Vector4.UnitW),
                RegionTerse.AvatarBlock(5151, theirs, new Vector3(1.5f, 1.5f, 0f), new Vector3(0.5f, 0f, 0f), Quaternion.Identity, Vector4.UnitW)));

            // The same other avatar's motion in the two full forms, as the region writes them: floats inside a byte field.
            // ObjectUpdate.ObjectData of an avatar: collision plane (16), position, velocity, acceleration, rotation, angular velocity (12 each).
            ObjectUpdatePacket full = Msg.ObjectUpdate(65535, (5252u, NextUuid(), (byte)47, 0x20u));
            full.ObjectData[0].ObjectData = Blob(new byte[16], 5);
            s.In(full);

            // ObjectUpdateCompressed.Data: full id, local id, PCode, state, CRC, material, click action, scale, position, rotation.
            UUID compressedId = NextUuid();
            byte[] compressed = new byte[96];
            compressedId.GetBytes().CopyTo(compressed, 0);
            BitConverter.GetBytes(5353u).CopyTo(compressed, 16);
            compressed[20] = 47;
            Blob(null, 3).CopyTo(compressed, 28);
            ObjectUpdateCompressedPacket oc = (ObjectUpdateCompressedPacket)Packet.BuildPacket(PacketType.ObjectUpdateCompressed);
            oc.RegionData.RegionHandle = 1099511628032UL;
            oc.RegionData.TimeDilation = 65535;
            oc.ObjectData = new[] { new ObjectUpdateCompressedPacket.ObjectDataBlock { UpdateFlags = 0x40, Data = compressed } };
            s.In(oc);

            // The marker on the marker channel, and the same text elsewhere.
            s.Out(Msg.Chat(Agent, Session, "mark canary-on-7041", 7041));
            s.Out(Msg.Chat(Agent, Session, "mark canary-on-0", 0));
            s.Out(Msg.Chat(Agent, Session, "mark canary-on-7042", 7042));
            Texts.Add("canary-on-0");
            Texts.Add("canary-on-7042");

            // One packet of every message class, every field filled.
            int index = 0;
            foreach (PacketType type in Enum.GetValues<PacketType>())
            {
                if (type == PacketType.Default)
                    continue;
                Packet p;
                byte[] wire;
                int seedsBefore = Seeds.Count;
                try
                {
                    p = Packet.BuildPacket(type);
                    _message = type.ToString();
                    Fill(p);
                    // The packet as the region puts it on the wire: zero-encoded when its header says so.
                    wire = WireBytes.Of(p, (uint)(1000 + index), reliable: p.Header.Reliable, zerocoded: p.Header.Zerocoded);
                }
                catch (Exception)
                {
                    Seeds.RemoveRange(seedsBefore, Seeds.Count - seedsBefore);
                    Skipped++;
                    SkippedNames.Add(type.ToString());
                    continue;
                }

                string reason = Unfaithful(p, wire);
                if (reason != null)
                {
                    // LibreMetaverse's own codec does not read back what it wrote for this class, so a value seeded in one field would surface in another and say nothing about the reducer.
                    Seeds.RemoveRange(seedsBefore, Seeds.Count - seedsBefore);
                    Skipped++;
                    SkippedNames.Add(type + " (not faithful: " + reason + ")");
                    continue;
                }

                if (wire.Length > 16000)
                {
                    Seeds.RemoveRange(seedsBefore, Seeds.Count - seedsBefore);
                    Skipped++;
                    SkippedNames.Add(type + " (too large)");
                    continue;
                }

                if (index++ % 2 == 0)
                    s.RawIn(wire);
                else
                    s.RawOut(wire);
                s.Advance(100);
                Built++;
            }

            Bytes = s.ToPcapng();
        }

        /// <summary>Null when decoding the bytes gives back the very field values that were written (byte arrays compared on the length the wire kept); otherwise what differed.</summary>
        private static string Unfaithful(Packet original, byte[] wire)
        {
            Packet decoded = Lludp.LludpDecoder.Decode(wire).Message;
            if (decoded == null || decoded.GetType() != original.GetType())
                return "decoded as another type";
            foreach (FieldInfo field in original.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                object a = field.GetValue(original);
                object b = field.GetValue(decoded);
                Array[] pair = a is Array aa ? new[] { aa, b as Array } : new[] { new[] { a }, new[] { b } };
                if (pair[1] == null || pair[0].Length != pair[1].Length)
                    return field.Name + " block count";
                for (int i = 0; i < pair[0].Length; i++)
                {
                    foreach (FieldInfo f in pair[0].GetValue(i).GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                    {
                        object x = f.GetValue(pair[0].GetValue(i));
                        object y = f.GetValue(pair[1].GetValue(i));
                        if (x is byte[] bx)
                        {
                            byte[] by = y as byte[];
                            if (by == null || by.Length > bx.Length || !bx.AsSpan(0, by.Length).SequenceEqual(by))
                                return field.Name + "." + f.Name + " bytes";
                        }
                        else if (!Equals(x, y))
                        {
                            return field.Name + "." + f.Name + " " + x + " != " + y;
                        }
                    }
                }
            }

            return null;
        }

        private static uint IpValue(string dotted)
        {
            byte[] b = System.Net.IPAddress.Parse(dotted).GetAddressBytes();
            return (uint)(b[0] | b[1] << 8 | b[2] << 16 | b[3] << 24);
        }

        private static uint Swapped(uint v)
        {
            return (v >> 24) | ((v >> 8) & 0xFF00) | ((v << 8) & 0xFF0000) | (v << 24);
        }

        private float Other()
        {
            float v = 100f + (float)(_random.NextDouble() * 900.0);
            v = (float)Math.Round(v, 4);
            OtherPositions.Add(v);
            return v;
        }

        /// <summary>The prefix and <paramref name="floats"/> floats of positions and motion of somebody else, little endian, as a region writes them; every one is remembered.</summary>
        private byte[] Blob(byte[] prefix, int floats)
        {
            List<byte> bytes = new List<byte>(prefix ?? Array.Empty<byte>());
            for (int i = 0; i < floats * 3; i++)
            {
                float v = Other();
                ObjectDataFloats.Add(v);
                bytes.AddRange(BitConverter.GetBytes(v));
            }

            return bytes.ToArray();
        }

        private string Token(string kind)
        {
            string t = "CANARY-" + kind + "-" + (++_counter).ToString("D4");
            Texts.Add(t);
            return t;
        }

        private static byte[] Text(string s)
        {
            return Encoding.UTF8.GetBytes(s + "\0");
        }

        private void Fill(Packet packet)
        {
            foreach (FieldInfo field in packet.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                Type t = field.FieldType;
                _block = field.Name;
                if (t.IsArray)
                {
                    Type blockType = t.GetElementType();
                    Array array = Array.CreateInstance(blockType, 2);
                    for (int i = 0; i < 2; i++)
                    {
                        object block = Activator.CreateInstance(blockType);
                        FillBlock(block);
                        array.SetValue(block, i);
                    }
                    field.SetValue(packet, array);
                }
                else
                {
                    object block = Activator.CreateInstance(t);
                    FillBlock(block);
                    field.SetValue(packet, block);
                }
            }
        }

        private void FillBlock(object block)
        {
            foreach (FieldInfo f in block.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                f.SetValue(block, Value(f));
            }
        }

        private object Seed(FieldInfo f, object value)
        {
            Seeds.Add(new Seed(_message, _block, f.Name, f.FieldType, value));
            return value;
        }

        private object Value(FieldInfo f)
        {
            Type t = f.FieldType;
            _counter++;
            if (t == typeof(UUID))
                return NextUuid();
            if (t == typeof(byte[]))
            {
                string token = "CANARY-BYTES-" + _counter.ToString("D5") + "-";
                Texts.Add(token);
                return Encoding.ASCII.GetBytes(token.PadRight(48, 'x'));
            }

            // Every numeric field gets a value of its own. The wide types take values that cannot turn up by chance in a signature (nine or ten digits, or a mantissa of seven or more),
            // the narrow ones (a byte, a short) cannot be unique and are checked by where they appear instead (the test reads the shape of each field). Values end in 7 so they are not
            // a multiple of ten: a time stamp or a size in a signature never equals one.
            int c = _counter;
            if (t == typeof(bool))
                return Seed(f, true);
            if (t == typeof(byte))
                return Seed(f, (byte)(1 + c % 200));
            if (t == typeof(sbyte))
                return Seed(f, (sbyte)(1 + c % 100));
            if (t == typeof(short))
                return Seed(f, (short)(12_007 + 10 * (c % 2000)));
            if (t == typeof(ushort))
                return Seed(f, (ushort)(16_007 + 10 * (c % 4900)));
            if (t == typeof(int))
                return Seed(f, 100_000_007 + c * 70_001);
            if (t == typeof(uint))
                return Seed(f, 1_000_003_001u + (uint)(c * 99_991));
            if (t == typeof(long))
                return Seed(f, 4_100_000_000_000_007L + c * 1_000_003L);
            if (t == typeof(ulong))
                return Seed(f, 9_100_000_000_000_000_007UL + (ulong)c * 1_000_003UL);
            if (t == typeof(float))
            {
                // Seven or eight digits, several magnitudes: 0.xxxxxxx, xxx.xxxx, xxxxxx.x.
                float scale = (c % 3) switch { 0 => 0.0001f, 1 => 1f, _ => 1000f };
                return Seed(f, (float)((1234.5671 + c * 1.2345671) * scale));
            }

            if (t == typeof(double))
                return Seed(f, 98765.4321012345 + c * 0.000123456789);
            if (t == typeof(Vector3))
                return new Vector3(Other(), Other(), Other());
            if (t == typeof(Vector3d))
                return new Vector3d(Other(), Other(), Other());
            if (t == typeof(Vector4))
                return new Vector4(Other(), Other(), Other(), Other());
            if (t == typeof(Quaternion))
                return new Quaternion(0.5f, 0.5f, 0.5f, 0.5f);
            return Activator.CreateInstance(t);
        }
    }

    /// <summary>A value the canary put in one field of one message: the names are LibreMetaverse's.</summary>
    internal sealed record Seed(string Message, string Block, string Field, Type FieldType, object Value)
    {
        public string Key => Message + "." + Block + "." + Field;

        /// <summary>True for the types whose values are wide enough to be unique and so to be searched for as text.</summary>
        public bool IsWide => FieldType != typeof(bool) && FieldType != typeof(byte) && FieldType != typeof(sbyte) && FieldType != typeof(short);
    }
}
