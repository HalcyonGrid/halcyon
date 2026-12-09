using System.Collections.Generic;
using System.Net;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using LibreMetaverse.Messages.Linden;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;

namespace Halcyon.Region.Tests
{
    /// <summary>An event queue that keeps the <c>TeleportFinish</c> events it is asked to send and what is put on an agent's queue, and does nothing else (the redirect of a late viewer, ADR 0048 point 4).</summary>
    internal sealed class RecordingEventQueue : IEventQueue
    {
        public sealed class Finish
        {
            public ulong Handle;
            public IPEndPoint EndPoint;
            public uint Flags;
            public string CapsUrl;
            public UUID Agent;
        }

        private readonly object _lock = new object();
        private readonly List<Finish> _finished = new List<Finish>();

        public List<Finish> Finished
        {
            get { lock (_lock) return new List<Finish>(_finished); }
        }

        public bool TeleportFinishEvent(ulong regionHandle, byte simAccess, IPEndPoint regionExternalEndPoint, uint locationID, uint flags, string capsURL, UUID agentID)
        {
            lock (_lock)
                _finished.Add(new Finish { Handle = regionHandle, EndPoint = regionExternalEndPoint, Flags = flags, CapsUrl = capsURL, Agent = agentID });
            return true;
        }

        /// <summary>What was put on the queue of an agent's viewer, in order (<see cref="Enqueue"/>).</summary>
        public List<(OSD Event, UUID Agent)> Enqueued
        {
            get { lock (_lock) return new List<(OSD, UUID)>(_enqueued); }
        }

        private readonly List<(OSD Event, UUID Agent)> _enqueued = new List<(OSD, UUID)>();

        public bool Enqueue(OSD o, UUID avatarID)
        {
            lock (_lock)
                _enqueued.Add((o, avatarID));
            return true;
        }
        public void DisableSimulator(ulong handle, UUID avatarID) { }
        public bool EnableSimulator(ulong handle, IPEndPoint endPoint, UUID avatarID) { return true; }
        public bool EstablishAgentCommunication(UUID avatarID, IPEndPoint endPoint, string capsPath) { return true; }
        /// <summary>The viewers told to cross, in order; <see cref="OnCrossRegion"/> runs after each (a test says the region entered released the avatar).</summary>
        public List<(ulong Handle, UUID Agent)> Crossed
        {
            get { lock (_lock) return new List<(ulong, UUID)>(_crossed); }
        }

        private readonly List<(ulong Handle, UUID Agent)> _crossed = new List<(ulong, UUID)>();

        public System.Action<UUID> OnCrossRegion;

        public bool CrossRegion(ulong handle, Vector3 pos, Vector3 lookAt, IPEndPoint newRegionExternalEndPoint, string capsURL, UUID avatarID, UUID sessionID)
        {
            lock (_lock)
                _crossed.Add((handle, avatarID));
            OnCrossRegion?.Invoke(avatarID);
            return true;
        }
        public void ChatterboxInvitation(UUID sessionID, string sessionName, UUID fromAgent, string message, UUID toAgent, string fromName, byte dialog, uint timeStamp, bool offline, int parentEstateID, Vector3 position, uint ttl, UUID transactionID, bool fromGroup, byte[] binaryBucket) { }
        public void ChatterBoxSessionAgentListUpdates(UUID sessionID, UUID fromAgent, UUID toAgent, bool canVoiceChat, bool isModerator, bool textMute, byte dialog) { }
        public void ParcelProperties(ParcelPropertiesMessage parcelPropertiesMessage, UUID avatarID, int environmentVersion, bool allowEnvironmentOverride) { }
        public void GroupMembership(AgentGroupDataUpdatePacket groupUpdate, UUID avatarID) { }
        public void ScriptRunning(UUID objectID, UUID itemID, bool running, bool mono, UUID avatarID) { }
        public void QueryReply(PlacesReplyPacket groupUpdate, UUID avatarID) { }
        public void PartPhysicsProperties(uint localID, byte physhapetype, float density, float friction, float bounce, float gravmod, UUID avatarID) { }
        public OSD BuildEvent(string eventName, OSD eventBody) { return new OSD(); }
    }
}
