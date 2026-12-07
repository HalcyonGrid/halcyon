using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// What a viewer sends the region and what the library's parser makes of it (D1 part 4), the way <c>LLUDPServer.PacketReceived</c> reads a datagram (<c>Packet.BuildPacket</c>, with a zero buffer when the
    /// packet is zero-coded). The input of each case is a file of bytes in Golden/libremetaverse/parse/ (<c>.input.hex</c>: what a viewer's encoder wrote, recorded from the library on 3.3.0), so that the parser is
    /// held to the same bytes whatever the library; the parse is a field-by-field dump and the packet written again by the library. A second test holds the library's own encoder to the input file.
    /// </summary>
    [TestFixture]
    public class ViewerPacketGoldenTests
    {
        private sealed class Case
        {
            public string Name;
            public Func<Packet> Build;
            public int[] AppendedAcks;
        }

        private static IEnumerable<Case> Cases()
        {
            yield return new Case { Name = "agent-update", Build = () => AgentUpdate() };
            yield return new Case { Name = "agent-update-with-acks", Build = () => AgentUpdate(), AppendedAcks = new[] { 7, 8, 100000 } };
            yield return new Case { Name = "object-add", Build = () => ObjectAdd() };
            yield return new Case { Name = "chat-from-viewer", Build = () =>
            {
                ChatFromViewerPacket p = new ChatFromViewerPacket();
                p.AgentData.AgentID = Ids.Id(1);
                p.AgentData.SessionID = Ids.Id(2);
                p.ChatData.Message = Utils.StringToBytes("Hello é中 \U0001F600");
                p.ChatData.Type = 1;
                p.ChatData.Channel = -5;
                return p;
            } };
            yield return new Case { Name = "instant-message-from-viewer", Build = () =>
            {
                ImprovedInstantMessagePacket p = new ImprovedInstantMessagePacket();
                p.AgentData.AgentID = Ids.Id(1);
                p.AgentData.SessionID = Ids.Id(2);
                p.MessageBlock.FromGroup = false;
                p.MessageBlock.ToAgentID = Ids.Id(3);
                p.MessageBlock.ParentEstateID = 1;
                p.MessageBlock.RegionID = Ids.Id(4);
                p.MessageBlock.Position = new Vector3(1, 2, 3);
                p.MessageBlock.Offline = 0;
                p.MessageBlock.Dialog = 0;
                p.MessageBlock.ID = Ids.Id(5);
                p.MessageBlock.Timestamp = 1700000000;
                p.MessageBlock.FromAgentName = Utils.StringToBytes("Test Resident");
                p.MessageBlock.Message = Utils.StringToBytes("psst ü");
                p.MessageBlock.BinaryBucket = new byte[] { 0, 0, 1 };
                return p;
            } };
            yield return new Case { Name = "agent-set-appearance", Build = () =>
            {
                AgentSetAppearancePacket p = new AgentSetAppearancePacket();
                p.AgentData.AgentID = Ids.Id(1);
                p.AgentData.SessionID = Ids.Id(2);
                p.AgentData.SerialNum = 5;
                p.AgentData.Size = new Vector3(0.45f, 0.6f, 1.8f);
                p.WearableData = new AgentSetAppearancePacket.WearableDataBlock[2];
                for (int i = 0; i < 2; i++)
                {
                    p.WearableData[i] = new AgentSetAppearancePacket.WearableDataBlock { CacheID = Ids.Id(0x40 + i), TextureIndex = (byte)(8 + i) };
                }
                p.ObjectData.TextureEntry = Ids.ManyFaces().GetBytes();
                p.VisualParam = new AgentSetAppearancePacket.VisualParamBlock[40];
                for (int i = 0; i < p.VisualParam.Length; i++)
                {
                    p.VisualParam[i] = new AgentSetAppearancePacket.VisualParamBlock { ParamValue = (byte)(i * 6) };
                }
                return p;
            } };
            yield return new Case { Name = "object-image", Build = () =>
            {
                ObjectImagePacket p = new ObjectImagePacket();
                p.AgentData.AgentID = Ids.Id(1);
                p.AgentData.SessionID = Ids.Id(2);
                p.ObjectData = new ObjectImagePacket.ObjectDataBlock[1];
                p.ObjectData[0] = new ObjectImagePacket.ObjectDataBlock { ObjectLocalID = 5001, MediaURL = Utils.StringToBytes("http://example.test/"), TextureEntry = Ids.ManyFaces().GetBytes() };
                return p;
            } };
            yield return new Case { Name = "object-extra-params", Build = () =>
            {
                ObjectExtraParamsPacket p = new ObjectExtraParamsPacket();
                p.AgentData.AgentID = Ids.Id(1);
                p.AgentData.SessionID = Ids.Id(2);
                p.ObjectData = new ObjectExtraParamsPacket.ObjectDataBlock[1];
                p.ObjectData[0] = new ObjectExtraParamsPacket.ObjectDataBlock { ObjectLocalID = 5001, ParamType = 0x30, ParamInUse = true, ParamSize = 16, ParamData = new byte[16] };
                return p;
            } };
            yield return new Case { Name = "use-circuit-code", Build = () =>
            {
                UseCircuitCodePacket p = new UseCircuitCodePacket();
                p.CircuitCode.Code = 123456;
                p.CircuitCode.SessionID = Ids.Id(2);
                p.CircuitCode.ID = Ids.Id(1);
                return p;
            } };
            yield return new Case { Name = "complete-agent-movement", Build = () =>
            {
                CompleteAgentMovementPacket p = new CompleteAgentMovementPacket();
                p.AgentData.AgentID = Ids.Id(1);
                p.AgentData.SessionID = Ids.Id(2);
                p.AgentData.CircuitCode = 123456;
                return p;
            } };
            yield return new Case { Name = "agent-throttle", Build = () =>
            {
                AgentThrottlePacket p = new AgentThrottlePacket();
                p.AgentData.AgentID = Ids.Id(1);
                p.AgentData.SessionID = Ids.Id(2);
                p.AgentData.CircuitCode = 123456;
                p.Throttle.GenCounter = 3;
                p.Throttle.Throttles = new byte[28];
                for (int i = 0; i < 28; i++) p.Throttle.Throttles[i] = (byte)(i * 3);
                return p;
            } };
            yield return new Case { Name = "packet-ack", Build = () =>
            {
                PacketAckPacket p = new PacketAckPacket();
                p.Packets = new[] { new PacketAckPacket.PacketsBlock { ID = 1 }, new PacketAckPacket.PacketsBlock { ID = 5000 } };
                return p;
            } };
        }

        private static AgentUpdatePacket AgentUpdate()
        {
            AgentUpdatePacket p = new AgentUpdatePacket();
            p.Header.Reliable = false;
            p.Header.Zerocoded = true;
            p.AgentData.AgentID = Ids.Id(1);
            p.AgentData.SessionID = Ids.Id(2);
            p.AgentData.BodyRotation = new Quaternion(0, 0, 0.7071068f, 0.7071068f);
            p.AgentData.HeadRotation = new Quaternion(0, 0.1f, 0.7f, 0.7f);
            p.AgentData.State = 2;
            p.AgentData.CameraCenter = new Vector3(128, 129, 31);
            p.AgentData.CameraAtAxis = new Vector3(1, 0, 0);
            p.AgentData.CameraLeftAxis = new Vector3(0, 1, 0);
            p.AgentData.CameraUpAxis = new Vector3(0, 0, 1);
            p.AgentData.Far = 128f;
            p.AgentData.ControlFlags = 0x00000041;
            p.AgentData.Flags = 1;
            return p;
        }

        private static ObjectAddPacket ObjectAdd()
        {
            ObjectAddPacket p = new ObjectAddPacket();
            p.AgentData.AgentID = Ids.Id(1);
            p.AgentData.SessionID = Ids.Id(2);
            p.AgentData.GroupID = Ids.Id(6);
            p.ObjectData.PCode = 9;
            p.ObjectData.Material = 3;
            p.ObjectData.AddFlags = 2;
            p.ObjectData.PathCurve = 16;
            p.ObjectData.ProfileCurve = 1;
            p.ObjectData.PathBegin = 0;
            p.ObjectData.PathEnd = 0;
            p.ObjectData.PathScaleX = 100;
            p.ObjectData.PathScaleY = 100;
            p.ObjectData.PathShearX = 0;
            p.ObjectData.PathShearY = 0;
            p.ObjectData.PathTwist = 0;
            p.ObjectData.PathTwistBegin = 0;
            p.ObjectData.PathRadiusOffset = 0;
            p.ObjectData.PathTaperX = 0;
            p.ObjectData.PathTaperY = 0;
            p.ObjectData.PathRevolutions = 0;
            p.ObjectData.PathSkew = 0;
            p.ObjectData.ProfileBegin = 0;
            p.ObjectData.ProfileEnd = 0;
            p.ObjectData.ProfileHollow = 0;
            p.ObjectData.BypassRaycast = 1;
            p.ObjectData.RayStart = new Vector3(128, 128, 30);
            p.ObjectData.RayEnd = new Vector3(128, 128, 24);
            p.ObjectData.RayTargetID = UUID.Zero;
            p.ObjectData.RayEndIsIntersection = 0;
            p.ObjectData.Scale = new Vector3(0.5f, 0.5f, 0.5f);
            p.ObjectData.Rotation = Quaternion.Identity;
            p.ObjectData.State = 0;
            return p;
        }

        private static byte[] Wire(Case c)
        {
            Packet packet = c.Build();
            byte[] data = packet.ToBytes();
            if (c.AppendedAcks != null)
            {
                List<byte> withAcks = new List<byte>(data);
                foreach (int ack in c.AppendedAcks)
                {
                    byte[] big = new byte[4];
                    Utils.UIntToBytesBig((uint)ack, big, 0);
                    withAcks.AddRange(big);
                }
                withAcks.Add((byte)c.AppendedAcks.Length);
                withAcks[0] = (byte)(withAcks[0] | Helpers.MSG_APPENDED_ACKS);
                data = withAcks.ToArray();
            }
            // a viewer numbers its packets
            Utils.UIntToBytesBig(77, data, 1);
            if ((data[0] & Helpers.MSG_ZEROCODED) != 0)
            {
                byte[] coded = new byte[data.Length * 2 + 16];
                int length = Helpers.ZeroEncode(data, data.Length, coded);
                Array.Resize(ref coded, length);
                return coded;
            }
            return data;
        }

        private static string Hex(byte[] bytes)
        {
            return ObjectDump.Hex(bytes, bytes.Length);
        }

        private static byte[] FromHex(string text)
        {
            List<byte> bytes = new List<byte>();
            foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (string token in line.Substring(line.IndexOf(':') + 1).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    bytes.Add(byte.Parse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                }
            }
            return bytes.ToArray();
        }

        private static string ReadInput(string name)
        {
            return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", "libremetaverse", "parse", name + ".input.hex"), new UTF8Encoding(false));
        }

        public static IEnumerable<string> Names()
        {
            return Cases().Select(c => c.Name);
        }

        [SetUp]
        public void SetUp()
        {
            Golden.UseTheProcessCulture();
        }

        [TestCaseSource(nameof(Names))]
        public void TheLibraryEncodesAsAViewerDoes(string name)
        {
            Case c = Cases().First(x => x.Name == name);
            Golden.CheckText("libremetaverse/parse/" + name + ".input.hex", Hex(Wire(c)));
        }

        [TestCaseSource(nameof(Names))]
        public void TheRegionParsesTheViewersBytes(string name)
        {
            if (Golden.Recording)
            {
                // the input files are written by the encoder test; a recording run of both writes them in either order, so read them from the source
                string source = Path.Combine(Path.GetDirectoryName(CallerFile()), "Golden", "libremetaverse", "parse", name + ".input.hex");
                if (!File.Exists(source))
                {
                    Golden.CheckText("libremetaverse/parse/" + name + ".input.hex", Hex(Wire(Cases().First(x => x.Name == name))));
                }
            }

            byte[] input = Golden.Recording
                ? FromHex(File.ReadAllText(Path.Combine(Path.GetDirectoryName(CallerFile()), "Golden", "libremetaverse", "parse", name + ".input.hex")))
                : FromHex(ReadInput(name));

            byte[] buffer = new byte[2048];
            Buffer.BlockCopy(input, 0, buffer, 0, input.Length);
            int end = input.Length - 1;
            byte[] zeroBuffer = (input[0] & Helpers.MSG_ZEROCODED) != 0 ? new byte[4096] : null;
            Packet packet = Packet.BuildPacket(buffer, ref end, zeroBuffer);

            StringBuilder text = new StringBuilder();
            text.Append("type ").Append(packet.Type).Append(" sequence ").Append(packet.Header.Sequence).Append(" end ").Append(end).Append('\n');
            text.Append(ObjectDump.Of(packet, "Length", "Header", "Type", "HasVariableBlocks", "UsesBufferPooling", "Frequency", "ID"));
            text.Append("header: reliable=").Append(packet.Header.Reliable).Append(" resent=").Append(packet.Header.Resent).Append(" zerocoded=").Append(packet.Header.Zerocoded)
                .Append(" appended acks=").Append(packet.Header.AppendedAcks).Append(" acks=").Append(string.Join(",", packet.Header.AckList ?? new uint[0])).Append('\n');
            byte[] again = packet.ToBytes();
            text.Append("written again, ").Append(again.Length).Append(" bytes\n").Append(Hex(again));
            Golden.CheckText("libremetaverse/parse/" + name + ".parsed.txt", text.ToString());
        }

        private static string CallerFile([System.Runtime.CompilerServices.CallerFilePath] string here = "")
        {
            return here;
        }
    }
}
