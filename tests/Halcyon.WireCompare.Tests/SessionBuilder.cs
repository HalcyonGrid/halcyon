using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using LibreMetaverse.Packets;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>A synthetic viewer session as a pcapng file: the viewer on one address and port, each region on its own. Every byte is made here; nothing is a real viewer's.</summary>
    internal sealed class SessionBuilder
    {
        public const string ViewerAddress = "192.0.2.10";
        public const ushort ViewerPort = 13000;
        public const string RegionOne = "198.51.100.7";
        public const ushort RegionOnePort = 9000;
        public const string RegionTwo = "198.51.100.8";
        public const ushort RegionTwoPort = 9001;

        private readonly List<byte[]> _blocks = new List<byte[]>();
        private readonly Dictionary<int, uint> _sequence = new Dictionary<int, uint>();
        private long _micros = 1_700_000_000_000_000L;

        public SessionBuilder()
        {
            _blocks.Add(CaptureFiles.Interface(false, 1));
        }

        public SessionBuilder At(long microsSinceStart)
        {
            _micros = 1_700_000_000_000_000L + microsSinceStart;
            return this;
        }

        public SessionBuilder Advance(long micros)
        {
            _micros += micros;
            return this;
        }

        /// <summary>A packet from the viewer to the region (circuit 1 or 2).</summary>
        public SessionBuilder Out(Packet p, int region = 1, bool reliable = false, bool resent = false, bool zerocoded = false, uint[] acks = null, uint? sequence = null)
        {
            return Add(p, region, outbound: true, reliable, resent, zerocoded, acks, sequence);
        }

        public SessionBuilder In(Packet p, int region = 1, bool reliable = false, bool resent = false, bool zerocoded = false, uint[] acks = null, uint? sequence = null)
        {
            return Add(p, region, outbound: false, reliable, resent, zerocoded, acks, sequence);
        }

        public SessionBuilder RawIn(byte[] udpPayload, int region = 1)
        {
            return AddRaw(udpPayload, region, outbound: false);
        }

        public SessionBuilder RawOut(byte[] udpPayload, int region = 1)
        {
            return AddRaw(udpPayload, region, outbound: true);
        }

        public SessionBuilder Foreign(byte[] udpPayload)
        {
            byte[] ip = Frames.IPv4Udp("203.0.113.5", 5555, "203.0.113.6", 6666, udpPayload);
            _blocks.Add(CaptureFiles.EnhancedPacket(false, 0, (ulong)_micros, Frames.Ethernet(ip)));
            return this;
        }

        private SessionBuilder Add(Packet p, int region, bool outbound, bool reliable, bool resent, bool zerocoded, uint[] acks, uint? sequence)
        {
            int key = region * 2 + (outbound ? 1 : 0);
            uint seq = sequence ?? (_sequence.TryGetValue(key, out uint last) ? last + 1 : 1);
            _sequence[key] = seq;
            return AddRaw(WireBytes.Of(p, seq, reliable, resent, zerocoded, acks), region, outbound);
        }

        private SessionBuilder AddRaw(byte[] udpPayload, int region, bool outbound)
        {
            string regionIp = region == 1 ? RegionOne : RegionTwo;
            ushort regionPort = region == 1 ? RegionOnePort : RegionTwoPort;
            byte[] ip = outbound
                ? Frames.IPv4Udp(ViewerAddress, ViewerPort, regionIp, regionPort, udpPayload)
                : Frames.IPv4Udp(regionIp, regionPort, ViewerAddress, ViewerPort, udpPayload);
            _blocks.Add(CaptureFiles.EnhancedPacket(false, 0, (ulong)_micros, Frames.Ethernet(ip)));
            return this;
        }

        public byte[] ToPcapng()
        {
            return CaptureFiles.Ng(false, _blocks.ToArray());
        }

        public SignatureFile Reduce(Action<ReduceOptionsBuilder> configure = null)
        {
            ReduceOptionsBuilder o = new ReduceOptionsBuilder();
            configure?.Invoke(o);
            return Reducer.Reduce(new MemoryStream(ToPcapng()), o.Build());
        }
    }

    /// <summary>
    /// A packet as it goes on the wire. <c>Packet.ToBytes</c> only sets the zero-coded flag; the region zero-encodes in <c>LLUDPServer.SendPacketData</c> with <c>Helpers.ZeroEncode</c> and
    /// appends acknowledgements in <c>SendPacketFinal</c> (after the body, four bytes each and a count byte), and so does this.
    /// </summary>
    internal static class WireBytes
    {
        public static byte[] Of(Packet p, uint sequence, bool reliable = false, bool resent = false, bool zerocoded = false, uint[] acks = null)
        {
            p.Header.Sequence = sequence;
            p.Header.Reliable = reliable;
            p.Header.Resent = resent;
            p.Header.Zerocoded = zerocoded;
            p.Header.AppendedAcks = false;
            p.Header.AckList = null;
            byte[] wire = p.ToBytes();
            if (zerocoded)
            {
                byte[] encoded = new byte[wire.Length * 2 + 16];
                int n = Helpers.ZeroEncode(wire, wire.Length, encoded);
                wire = encoded.AsSpan(0, n).ToArray();
            }

            if (acks != null && acks.Length > 0)
            {
                byte[] withAcks = new byte[wire.Length + acks.Length * 4 + 1];
                Array.Copy(wire, withAcks, wire.Length);
                for (int i = 0; i < acks.Length; i++)
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(withAcks.AsSpan(wire.Length + i * 4), acks[i]);
                withAcks[^1] = (byte)acks.Length;
                withAcks[0] |= 0x10;
                wire = withAcks;
            }

            return wire;
        }
    }

    internal sealed class ReduceOptionsBuilder
    {
        public string Scenario = "walk-wall";
        public string Grid = "halcyon";
        public int Run = 1;
        public int Port = SessionBuilder.ViewerPort;
        public string Commit = "abc1234";
        public string Viewer = "unknown";
        public int TimeResolutionMs;
        public int MaxPackets = Limits.MaxPackets;
        public int MaxAliasSlots = Limits.MaxAliasSlots;

        public ReduceOptions Build()
        {
            return new ReduceOptions { Scenario = Scenario, Grid = Grid, Run = Run, Port = Port, HalcyonCommit = Commit, Viewer = Viewer, MaxPackets = MaxPackets, MaxAliasSlots = MaxAliasSlots, TimeResolutionMs = TimeResolutionMs };
        }
    }

    /// <summary>Packets with their fields filled the way the tests need them.</summary>
    internal static class Msg
    {
        public static byte[] Text(string s)
        {
            return Encoding.UTF8.GetBytes(s + "\0");
        }

        public static UseCircuitCodePacket UseCircuitCode(uint code, UUID session, UUID agent)
        {
            UseCircuitCodePacket p = (UseCircuitCodePacket)Packet.BuildPacket(PacketType.UseCircuitCode);
            p.CircuitCode.Code = code;
            p.CircuitCode.SessionID = session;
            p.CircuitCode.ID = agent;
            return p;
        }

        public static AgentUpdatePacket AgentUpdate(UUID agent, UUID session, uint controlFlags = 0, float far = 128f)
        {
            AgentUpdatePacket p = (AgentUpdatePacket)Packet.BuildPacket(PacketType.AgentUpdate);
            p.AgentData.AgentID = agent;
            p.AgentData.SessionID = session;
            p.AgentData.BodyRotation = Quaternion.Identity;
            p.AgentData.HeadRotation = Quaternion.Identity;
            p.AgentData.ControlFlags = controlFlags;
            p.AgentData.Far = far;
            p.AgentData.CameraCenter = new Vector3(91.25f, 40.5f, 30f);
            return p;
        }

        public static ChatFromViewerPacket Chat(UUID agent, UUID session, string text, int channel)
        {
            ChatFromViewerPacket p = (ChatFromViewerPacket)Packet.BuildPacket(PacketType.ChatFromViewer);
            p.AgentData.AgentID = agent;
            p.AgentData.SessionID = session;
            p.ChatData.Message = Text(text);
            p.ChatData.Type = 1;
            p.ChatData.Channel = channel;
            return p;
        }

        public static ObjectUpdatePacket ObjectUpdate(ushort dilation, params (uint local, UUID full, byte pcode, uint flags)[] objects)
        {
            ObjectUpdatePacket p = (ObjectUpdatePacket)Packet.BuildPacket(PacketType.ObjectUpdate);
            p.RegionData.RegionHandle = 1099511628032UL;
            p.RegionData.TimeDilation = dilation;
            p.ObjectData = objects.Select(o => new ObjectUpdatePacket.ObjectDataBlock
            {
                ID = o.local,
                FullID = o.full,
                PCode = o.pcode,
                UpdateFlags = o.flags,
                ObjectData = new byte[76],
                TextureEntry = new byte[0],
                NameValue = new byte[0],
                Data = new byte[0],
                Text = new byte[0],
                TextColor = new byte[4],
                MediaURL = new byte[0],
                PSBlock = new byte[0],
                ExtraParams = new byte[0],
                Sound = UUID.Zero,
                OwnerID = UUID.Zero,
                JointAxisOrAnchor = Vector3.Zero,
                JointPivot = Vector3.Zero,
                Scale = Vector3.One,
            }).ToArray();
            return p;
        }

        public static ImprovedTerseObjectUpdatePacket Terse(ushort dilation, params byte[][] blocks)
        {
            ImprovedTerseObjectUpdatePacket p = (ImprovedTerseObjectUpdatePacket)Packet.BuildPacket(PacketType.ImprovedTerseObjectUpdate);
            p.RegionData.RegionHandle = 1099511628032UL;
            p.RegionData.TimeDilation = dilation;
            p.ObjectData = blocks.Select(b => new ImprovedTerseObjectUpdatePacket.ObjectDataBlock { Data = b, TextureEntry = new byte[0] }).ToArray();
            return p;
        }
    }
}
