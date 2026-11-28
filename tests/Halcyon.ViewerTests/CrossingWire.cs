using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using LibreMetaverse;
using LibreMetaverse.Interfaces;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A record of every message the rider's viewer gets about the platform and about itself (handoff brief 63d, stage A, docs/crossings.md "Riding a platform across a border"): the object updates in their three forms
    /// (the full update, the compressed one and the terse one) with the local id, the parent id, the position, the velocity and the region that sent them, the kills, the avatar's animations, the sit response, the
    /// <c>CrossedRegion</c> of the event queue and the <c>AgentMovementComplete</c>. Each carries the time it arrived on the viewer's clock (<see cref="CrossingMeasurement.Recorder.Arrival"/>, with the one-way delay of a latency run), so
    /// that the sequence of one crossing reads in order: which region spoke last, whether a kill or a wrong velocity came after the new region's first update, whether the rider's own update changed its seat.
    /// <para>Only what concerns the platform and the avatar is kept: an update of another object is dropped, and a local id is attributed to the platform or the avatar only by what the full updates of that region said
    /// (a terse update carries a local id and no key). A message whose subject is not known yet is kept with the subject "?".</para>
    /// </summary>
    internal sealed class CrossingWire : IDisposable
    {
        /// <summary>One message: when it arrived, the region that sent it, what kind it was and what it said.</summary>
        public readonly record struct Message(double T, string Region, string Kind, string Detail);

        private readonly GridClient m_client;
        private readonly Func<double> m_arrival;
        private readonly UUID m_self;
        private readonly object m_lock = new object();
        private readonly List<Message> m_messages = new List<Message>();
        private readonly Dictionary<(ulong Handle, uint LocalId), string> m_subjects = new Dictionary<(ulong, uint), string>();
        private UUID m_platform = UUID.Zero;

        public CrossingWire(GridClient client, Func<double> arrival)
        {
            m_client = client;
            m_arrival = arrival;
            m_self = client.Self.AgentID;

            client.Network.RegisterCallback(PacketType.ObjectUpdate, OnObjectUpdate);
            client.Network.RegisterCallback(PacketType.ObjectUpdateCompressed, OnObjectUpdateCompressed);
            client.Network.RegisterCallback(PacketType.ImprovedTerseObjectUpdate, OnTerse);
            client.Network.RegisterCallback(PacketType.KillObject, OnKill);
            client.Network.RegisterCallback(PacketType.AvatarAnimation, OnAnimation);
            client.Network.RegisterCallback(PacketType.AvatarSitResponse, OnSitResponse);
            client.Network.RegisterCallback(PacketType.AgentMovementComplete, OnMovementComplete);
            client.Network.RegisterEventCallback("CrossedRegion", OnCrossedRegion);
        }

        /// <summary>The platform's key: from now on its updates are kept.</summary>
        public void TrackPlatform(UUID id)
        {
            lock (m_lock)
                m_platform = id;
        }

        /// <summary>Says which subject a local id of a region is, before the first full update of it has: the platform's and the avatar's as the harness knows them at the start.</summary>
        public void Learn(Simulator simulator, uint localId, string subject)
        {
            Remember(simulator, localId, subject);
        }

        public Message[] Messages
        {
            get
            {
                lock (m_lock)
                    return m_messages.OrderBy(m => m.T).ToArray();
            }
        }

        public void Dispose()
        {
            m_client.Network.UnregisterCallback(PacketType.ObjectUpdate, OnObjectUpdate);
            m_client.Network.UnregisterCallback(PacketType.ObjectUpdateCompressed, OnObjectUpdateCompressed);
            m_client.Network.UnregisterCallback(PacketType.ImprovedTerseObjectUpdate, OnTerse);
            m_client.Network.UnregisterCallback(PacketType.KillObject, OnKill);
            m_client.Network.UnregisterCallback(PacketType.AvatarAnimation, OnAnimation);
            m_client.Network.UnregisterCallback(PacketType.AvatarSitResponse, OnSitResponse);
            m_client.Network.UnregisterCallback(PacketType.AgentMovementComplete, OnMovementComplete);
            m_client.Network.UnregisterEventCallback("CrossedRegion", OnCrossedRegion);
        }

        private static string V(Vector3 v)
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:0.000}, {1:0.000}, {2:0.000})", v.X, v.Y, v.Z);
        }

        // The subject of a full update: the platform, the avatar or neither (null).
        private string SubjectOf(UUID fullId)
        {
            lock (m_lock)
                return fullId == m_self ? "avatar" : m_platform != UUID.Zero && fullId == m_platform ? "platform" : null;
        }

        private void Add(Simulator sim, string kind, string detail)
        {
            double t = m_arrival();
            lock (m_lock)
                m_messages.Add(new Message(t, sim?.Name ?? "?", kind, detail));
        }

        private void Remember(Simulator sim, uint localId, string subject)
        {
            lock (m_lock)
                m_subjects[(sim.Handle, localId)] = subject;
        }

        private string Known(Simulator sim, uint localId)
        {
            lock (m_lock)
                return m_subjects.TryGetValue((sim.Handle, localId), out string subject) ? subject : null;
        }

        // The position and velocity of a full update's ObjectData: a prim's 60 bytes are position, velocity, acceleration, rotation and angular velocity; an avatar's 76 have a collision plane (16 bytes) in front.
        private static (Vector3 Position, Vector3 Velocity) Motion(byte[] data)
        {
            int at = data.Length >= 76 ? 16 : 0;
            if (data.Length < at + 24)
                return (Vector3.Zero, Vector3.Zero);
            return (new Vector3(data, at), new Vector3(data, at + 12));
        }

        private void OnObjectUpdate(object sender, PacketReceivedEventArgs e)
        {
            ObjectUpdatePacket packet = (ObjectUpdatePacket)e.Packet;
            foreach (ObjectUpdatePacket.ObjectDataBlock block in packet.ObjectData)
            {
                string subject = SubjectOf(block.FullID);
                if (subject == null)
                    continue;
                Remember(e.Simulator, block.ID, subject);
                (Vector3 position, Vector3 velocity) = Motion(block.ObjectData);
                Add(e.Simulator, "ObjectUpdate", string.Format(CultureInfo.InvariantCulture, "{0} local {1} parent {2} pos {3} vel {4} flags {5:X}", subject, block.ID, block.ParentID, V(position), V(velocity), block.UpdateFlags));
            }
        }

        // The compressed form: the key (16 bytes), the local id (4), the type (1), the state (1), a CRC (4), the material (1), the click action (1), the scale (12), the position (12), the rotation (12), the flags (4), the owner (16),
        // then the angular velocity (12) when the flags say so and the parent id (4) when they say so. No velocity: the compressed form of a prim has none.
        private void OnObjectUpdateCompressed(object sender, PacketReceivedEventArgs e)
        {
            ObjectUpdateCompressedPacket packet = (ObjectUpdateCompressedPacket)e.Packet;
            foreach (ObjectUpdateCompressedPacket.ObjectDataBlock block in packet.ObjectData)
            {
                byte[] data = block.Data;
                if (data == null || data.Length < 84)
                    continue;
                UUID fullId = new UUID(data, 0);
                string subject = SubjectOf(fullId);
                if (subject == null)
                    continue;
                uint localId = BitConverter.ToUInt32(data, 16);
                Remember(e.Simulator, localId, subject);
                Vector3 position = new Vector3(data, 40);
                uint flags = BitConverter.ToUInt32(data, 64);
                int at = 84;
                if ((flags & 0x80) != 0)
                    at += 12;
                string parent = (flags & 0x20) != 0 && data.Length >= at + 4 ? BitConverter.ToUInt32(data, at).ToString(CultureInfo.InvariantCulture) : "0";
                Add(e.Simulator, "ObjectUpdateCompressed", string.Format(CultureInfo.InvariantCulture, "{0} local {1} parent {2} pos {3} (no velocity in this form)", subject, localId, parent, V(position)));
            }
        }

        private void OnTerse(object sender, PacketReceivedEventArgs e)
        {
            ImprovedTerseObjectUpdatePacket packet = (ImprovedTerseObjectUpdatePacket)e.Packet;
            foreach (ImprovedTerseObjectUpdatePacket.ObjectDataBlock block in packet.ObjectData)
            {
                byte[] data = block.Data;
                if (data == null || data.Length < 22)
                    continue;
                uint localId = BitConverter.ToUInt32(data, 0);
                string subject = Known(e.Simulator, localId);
                if (subject == null)
                    continue;
                bool avatar = data[5] != 0;
                int at = 6 + (avatar ? 16 : 0);
                if (data.Length < at + 18)
                    continue;
                Vector3 position = new Vector3(data, at);
                at += 12;
                Vector3 velocity = new Vector3(Utils.UInt16ToFloat(data, at, -128f, 128f), Utils.UInt16ToFloat(data, at + 2, -128f, 128f), Utils.UInt16ToFloat(data, at + 4, -128f, 128f));
                Add(e.Simulator, "TerseUpdate", string.Format(CultureInfo.InvariantCulture, "{0} local {1} pos {2} vel {3}", subject, localId, V(position), V(velocity)));
            }
        }

        private void OnKill(object sender, PacketReceivedEventArgs e)
        {
            KillObjectPacket packet = (KillObjectPacket)e.Packet;
            foreach (KillObjectPacket.ObjectDataBlock block in packet.ObjectData)
                Add(e.Simulator, "KillObject", string.Format(CultureInfo.InvariantCulture, "local {0} ({1})", block.ID, Known(e.Simulator, block.ID) ?? "not the platform or the avatar, or not known"));
        }

        private void OnAnimation(object sender, PacketReceivedEventArgs e)
        {
            AvatarAnimationPacket packet = (AvatarAnimationPacket)e.Packet;
            if (packet.Sender.ID != m_self)
                return;
            IReadOnlyDictionary<UUID, string> names = Animations.ToDictionary();
            Add(e.Simulator, "AvatarAnimation", "avatar: " + string.Join(", ", packet.AnimationList.Select(a => (names.TryGetValue(a.AnimID, out string name) ? name : a.AnimID.ToString()) + "#" + a.AnimSequenceID)));
        }

        private void OnSitResponse(object sender, PacketReceivedEventArgs e)
        {
            AvatarSitResponsePacket packet = (AvatarSitResponsePacket)e.Packet;
            Add(e.Simulator, "AvatarSitResponse", string.Format(CultureInfo.InvariantCulture, "object {0} autopilot {1} sit position {2} force mouselook {3}", packet.SitObject.ID, packet.SitTransform.AutoPilot, V(packet.SitTransform.SitPosition), packet.SitTransform.ForceMouselook));
        }

        private void OnMovementComplete(object sender, PacketReceivedEventArgs e)
        {
            AgentMovementCompletePacket packet = (AgentMovementCompletePacket)e.Packet;
            Add(e.Simulator, "AgentMovementComplete", string.Format(CultureInfo.InvariantCulture, "position {0}", V(packet.Data.Position)));
        }

        // Only the keys of the event's body and the position and look-at it holds: the seed capability in it is not written down.
        private void OnCrossedRegion(string name, IMessage message, Simulator simulator)
        {
            string detail;
            try
            {
                OSDMap body = message.Serialize();
                OSDMap info = body.ContainsKey("Info") && body["Info"] is OSDArray array && array.Count > 0 ? (OSDMap)array[0] : null;
                detail = info == null ? "keys " + string.Join(", ", body.Keys) : string.Format(CultureInfo.InvariantCulture, "position {0} look at {1}", info.ContainsKey("Position") ? info["Position"].AsVector3().ToString() : "-", info.ContainsKey("LookAt") ? info["LookAt"].AsVector3().ToString() : "-");
            }
            catch (Exception e)
            {
                detail = "(body not read: " + e.GetType().Name + ")";
            }
            Add(simulator, "CrossedRegion", detail);
        }

        /// <summary>The messages from <paramref name="from"/> to <paramref name="to"/> (seconds on the viewer's clock), one to a line, with the time relative to <paramref name="zero"/> (the moment the platform passed the border).</summary>
        public static string Format(IEnumerable<Message> messages, double from, double to, double zero)
        {
            StringBuilder text = new StringBuilder();
            foreach (Message m in messages.Where(m => m.T >= from && m.T <= to))
                text.AppendFormat(CultureInfo.InvariantCulture, "{0,8:+0.000;-0.000} s  {1,-12} {2,-24} {3}\n", m.T - zero, m.Region, m.Kind, m.Detail);
            return text.ToString();
        }
    }
}
