using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Halcyon.Framework;
using Halcyon.Region.ClientStack.LindenUDP;
using LibreMetaverse;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// The region's real outgoing path with no socket: an <see cref="LLClientView"/>, its <see cref="LLUDPServer"/> and its <see cref="LLUDPClient"/> built without a constructor (a view needs
    /// a circuit to be built the usual way), so that every packet a <c>Send...</c> method builds goes through <c>LLUDPServer.SendPacket</c>, the library's <c>ToBytes</c> and the zero-coding,
    /// and ends as a datagram on a loopback socket (the server's own <c>SendPacketFinal</c>, which writes the sequence number), received here: the bytes a viewer would receive.
    /// A packet the circuit throttles waits in an outbox; the tap sends it as the outgoing loop would, after the action, in the order of the throttle categories.
    /// </summary>
    internal sealed class PacketTap : IDisposable
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        public readonly LLClientView View;
        private readonly LLUDPClient m_circuit;
        private readonly LocklessQueue<OutgoingPacket>[] m_outboxes;
        private readonly LLUDPServer m_server;
        private readonly Socket m_sender;
        private readonly Socket m_receiver;

        public PacketTap(object scene, UUID agentId, UUID sessionId)
        {
            LLUDPServer server = (LLUDPServer)RuntimeHelpers.GetUninitializedObject(typeof(LLUDPServer));
            FieldInfo pool = typeof(LLUDPServer).GetField("_bufferPool", Instance);
            Set(server, "_bufferPool", Activator.CreateInstance(pool.FieldType, 50 * 1024 * 1024, new int[] { 64, 128, 256, 512, LLUDPServer.MTU }));
            Set(server, "MAX_PACKET_SIZE", 100L * 1024 * 1024);
            m_server = server;

            m_receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            m_receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            m_receiver.ReceiveTimeout = 250;
            m_sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            m_sender.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            Set(server, "m_udpSocket", m_sender);
            Set(server, "m_shutdownFlag", false);

            m_circuit = (LLUDPClient)RuntimeHelpers.GetUninitializedObject(typeof(LLUDPClient));
            m_outboxes = new LocklessQueue<OutgoingPacket>[LLUDPClient.THROTTLE_CATEGORY_COUNT];
            for (int i = 0; i < m_outboxes.Length; i++)
            {
                m_outboxes[i] = new LocklessQueue<OutgoingPacket>();
            }
            Set(m_circuit, "m_packetOutboxes", m_outboxes);
            Set(m_circuit, "m_nextPackets", new OutgoingPacket[LLUDPClient.THROTTLE_CATEGORY_COUNT]);
            Set(m_circuit, "m_udpServer", server);
            Set(m_circuit, "RemoteEndPoint", (IPEndPoint)m_receiver.LocalEndPoint);
            Set(m_circuit, "IsConnected", true);
            Set(m_circuit, "PendingAcks", new LocklessQueue<uint>());
            Set(m_circuit, "NeedAcks", Activator.CreateInstance(typeof(LLUDPClient).GetField("NeedAcks", Instance).FieldType, server.ByteBufferPool));

            View = (LLClientView)RuntimeHelpers.GetUninitializedObject(typeof(LLClientView));
            Set(View, "m_udpServer", server);
            Set(View, "m_udpClient", m_circuit);
            Set(View, "m_agentId", agentId);
            Set(View, "m_sessionId", sessionId);
            Set(View, "m_scene", scene);
            Set(View, "m_channelVersion", Utils.StringToBytes("Halcyon golden"));
            Set(View, "m_avatarTerseUpdates", new C5.HashedLinkedList<LibreMetaverse.Packets.ImprovedTerseObjectUpdatePacket.ObjectDataBlock>());
        }

        public static void Set(object target, string field, object value)
        {
            FieldInfo info = null;
            for (Type type = target.GetType(); type != null && info == null; type = type.BaseType)
            {
                info = type.GetField(field, Instance | BindingFlags.DeclaredOnly);
            }
            if (info == null)
            {
                throw new InvalidOperationException(target.GetType().Name + " has no field " + field);
            }
            info.SetValue(target, value);
        }

        public object Call(string method, params object[] arguments)
        {
            MethodInfo info = typeof(LLClientView).GetMethod(method, Instance);
            if (info == null)
            {
                throw new InvalidOperationException("LLClientView has no method " + method);
            }
            try
            {
                return info.Invoke(View, arguments);
            }
            catch (TargetInvocationException e)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }

        public void Dispose()
        {
            m_sender.Dispose();
            m_receiver.Dispose();
        }

        /// <summary>Runs the action and writes what went out as text: for each datagram its type (as the library's parser reads it), size and bytes, sequence number included.</summary>
        public string Capture(Action action)
        {
            return Capture(action, null);
        }

        /// <summary>
        /// As above; <paramref name="normalize"/> may change a field of a received packet that holds the time or a random number (it returns true when it did), and the packet is then written again by the library
        /// (only for a packet that is not zero-coded) before it is recorded: a field no golden can hold is zeroed, and every other byte is still the library's.
        /// </summary>
        public string Capture(Action action, Func<LibreMetaverse.Packets.Packet, bool> normalize)
        {
            action();

            MethodInfo sendFinal = typeof(LLUDPServer).GetMethod("SendPacketFinal", Instance);
            foreach (LocklessQueue<OutgoingPacket> box in m_outboxes)
            {
                while (box.Dequeue(out OutgoingPacket queued))
                {
                    sendFinal.Invoke(m_server, new object[] { queued });
                }
            }

            StringBuilder text = new StringBuilder();
            byte[] datagram = new byte[2048];
            int number = 0;
            while (true)
            {
                int length;
                try
                {
                    length = m_receiver.Receive(datagram);
                }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.TimedOut)
                {
                    break;
                }

                string type;
                try
                {
                    int end = length - 1;
                    byte[] zeroBuffer = (datagram[0] & Helpers.MSG_ZEROCODED) != 0 ? new byte[4096] : null;
                    LibreMetaverse.Packets.Packet packet = LibreMetaverse.Packets.Packet.BuildPacket((byte[])datagram.Clone(), ref end, zeroBuffer);
                    type = packet.Type.ToString();
                    if (normalize != null && normalize(packet))
                    {
                        if ((datagram[0] & Helpers.MSG_ZEROCODED) != 0)
                        {
                            throw new InvalidOperationException("a zero-coded packet is not normalised");
                        }
                        byte[] again = packet.ToBytes();
                        Array.Clear(datagram, 0, datagram.Length);
                        Buffer.BlockCopy(again, 0, datagram, 0, again.Length);
                        length = again.Length;
                    }
                }
                catch (Exception e)
                {
                    type = "(not parsed: " + e.GetType().Name + ")";
                }

                byte flags = datagram[0];
                text.Append("datagram ").Append(++number).Append(' ').Append(type)
                    .Append(" size=").Append(length)
                    .Append(" reliable=").Append((flags & Helpers.MSG_RELIABLE) != 0)
                    .Append(" zerocoded=").Append((flags & Helpers.MSG_ZEROCODED) != 0)
                    .Append(" appended-acks=").Append((flags & Helpers.MSG_APPENDED_ACKS) != 0)
                    .Append('\n').Append(ObjectDump.Hex(datagram, length));
            }
            return text.ToString();
        }
    }
}
