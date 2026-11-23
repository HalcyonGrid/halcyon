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

        public int Skipped { get; private set; }

        public List<string> SkippedNames { get; } = new List<string>();

        public int Built { get; private set; }

        public byte[] Bytes { get; private set; }

        private int _counter;
        private readonly Random _random = new Random(4101);

        /// <summary>
        /// The numeric fields the brief names as never kept (the circuit code, every address and port) and the ones that carry a place, a handle, a chat channel or the owner's money. Written here
        /// on its own, not read from the reducer's list, so the canary does not check the reducer against itself.
        /// </summary>
        public static string DeniedFieldPattern => @"(IP|Port|Address)$|^(Code|CircuitCode|ViewerCircuitCode|Handle|RegionHandle|Channel|ChatChannel|GridX|GridY|RegionX|RegionY|GlobalX|GlobalY|GlobalZ|LocationX|LocationY|LocationZ|Balance|MoneyBalance|Amount|Hash)$";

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
                try
                {
                    p = Packet.BuildPacket(type);
                    Fill(p);
                    // The packet as the region puts it on the wire: zero-encoded when its header says so.
                    wire = WireBytes.Of(p, (uint)(1000 + index), reliable: p.Header.Reliable, zerocoded: p.Header.Zerocoded);
                }
                catch (Exception)
                {
                    Skipped++;
                    SkippedNames.Add(type.ToString());
                    continue;
                }

                string reason = Unfaithful(p, wire);
                if (reason != null)
                {
                    // LibreMetaverse's own codec does not read back what it wrote for this class, so a value seeded in one field would surface in another and say nothing about the reducer.
                    Skipped++;
                    SkippedNames.Add(type + " (not faithful: " + reason + ")");
                    continue;
                }

                if (wire.Length > 16000)
                {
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

        private bool Denied(string name)
        {
            return System.Text.RegularExpressions.Regex.IsMatch(name, DeniedFieldPattern);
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

            if (t == typeof(bool))
                return true;
            if (t == typeof(byte))
                return (byte)(1 + _counter % 200);
            if (t == typeof(sbyte))
                return (sbyte)(1 + _counter % 100);
            if (t == typeof(short))
                return (short)(1 + _counter % 3000);
            if (t == typeof(ushort))
            {
                if (Denied(f.Name))
                {
                    ushort v = (ushort)(61000 + _counter % 4000);
                    Numbers.Add(v);
                    return v;
                }
                return (ushort)(1 + _counter % 3000);
            }

            if (t == typeof(int))
            {
                if (Denied(f.Name))
                {
                    int v = 1_900_000_000 + _counter;
                    Numbers.Add(v);
                    return v;
                }
                return 1 + _counter % 30000;
            }

            if (t == typeof(uint))
            {
                if (Denied(f.Name))
                {
                    uint v = 3_100_000_000u + (uint)_counter;
                    Numbers.Add(v);
                    return v;
                }
                return (uint)(1 + _counter % 60000);
            }

            if (t == typeof(ulong))
            {
                if (Denied(f.Name))
                {
                    ulong v = 9_100_000_000_000_000_000UL + (ulong)_counter;
                    Numbers.Add(v);
                    return v;
                }
                return (ulong)(1 + _counter);
            }

            if (t == typeof(float))
            {
                if (Denied(f.Name))
                {
                    float v = 4321.0625f + _counter;
                    Numbers.Add((decimal)v);
                    return v;
                }
                return 7.5f + _counter % 50;
            }

            if (t == typeof(double))
            {
                if (Denied(f.Name))
                {
                    double v = 8765.03125 + _counter;
                    Numbers.Add((decimal)v);
                    return v;
                }
                return 3.25 + _counter % 50;
            }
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
}
