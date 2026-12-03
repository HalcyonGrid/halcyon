using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using LibreMetaverse;
using LibreMetaverse.Interfaces;
using LibreMetaverse.Messages.Linden;
using LibreMetaverse.StructuredData;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// What a viewer does with the event queue that the headless client does not do for itself, and a record of every message it brought (ADR 0030, handoff brief 31 stage 2c).
    ///
    /// LibreMetaverse 3.3.0 reads <c>EnableSimulator</c> and <c>EstablishAgentCommunication</c> and does nothing with them: it does not connect a circuit to the neighbour, so
    /// the neighbour, which waits ten seconds for the viewer to arrive and tells the first region it did not (a 500, logged as <c>[REMOTEPRESENCE] Waiting for viewer connection</c>),
    /// never sees one. A real viewer connects. <see cref="Attach"/> with <c>connectNeighbours</c> does what the viewer does: it connects to the neighbour at the address
    /// <c>EnableSimulator</c> gave, with the seed capability <c>EstablishAgentCommunication</c> gave.
    /// </summary>
    internal sealed class EventQueueTap
    {
        private readonly object m_lock = new object();
        private readonly List<(string Name, OSDMap Body)> m_messages = new List<(string, OSDMap)>();
        private readonly Dictionary<string, ulong> m_handles = new Dictionary<string, ulong>();
        private readonly Dictionary<string, Uri> m_waiting = new Dictionary<string, Uri>();

        public static EventQueueTap Attach(GridClient client, bool connectNeighbours)
        {
            EventQueueTap tap = new EventQueueTap();

            // Registered before the login, so that nothing that arrives with the login is missed. An empty name fires for every event.
            client.Network.RegisterEventCallback("", (name, message, simulator) =>
            {
                lock (tap.m_lock)
                    tap.m_messages.Add((name, ((IMessage)message).Serialize()));
            });

            if (connectNeighbours)
            {
                client.Network.RegisterEventCallback("EnableSimulator", (name, message, simulator) =>
                {
                    foreach (EnableSimulatorMessage.SimulatorInfoBlock info in ((EnableSimulatorMessage)message).Simulators)
                    {
                        foreach ((IPAddress address, ushort port, ulong handle, Uri seed) in tap.Enabled(new IPEndPoint(info.IP, info.Port), info.RegionHandle))
                            client.Network.Connect(address, port, handle, false, seed);
                    }
                });
                client.Network.RegisterEventCallback("EstablishAgentCommunication", (name, message, simulator) =>
                {
                    EstablishAgentCommunicationMessage establish = (EstablishAgentCommunicationMessage)message;
                    (IPAddress, ushort, ulong, Uri)? connection = tap.Established(new IPEndPoint(establish.Address, establish.Port), establish.SeedCapability);
                    if (connection.HasValue)
                        client.Network.Connect(connection.Value.Item1, connection.Value.Item2, connection.Value.Item3, false, connection.Value.Item4);
                });
            }

            return tap;
        }

        /// <summary>
        /// An <c>EnableSimulator</c> named a region: records its handle, and returns the connection to make now if its <c>EstablishAgentCommunication</c> came first. The region
        /// queues <c>EnableSimulator</c> first, but LibreMetaverse does not promise to run the callbacks in the order the messages came, and on a busy machine the second ran
        /// before the first (both CI failures of brief 122 list the messages in that order); a viewer reads them in order and does not have the problem.
        /// </summary>
        internal (IPAddress Address, ushort Port, ulong Handle, Uri Seed)[] Enabled(IPEndPoint endpoint, ulong handle)
        {
            string key = endpoint.ToString();
            lock (m_lock)
            {
                m_handles[key] = handle;
                if (!m_waiting.TryGetValue(key, out Uri seed))
                    return Array.Empty<(IPAddress, ushort, ulong, Uri)>();

                m_waiting.Remove(key);
                return new[] { (endpoint.Address, (ushort)endpoint.Port, handle, seed) };
            }
        }

        /// <summary>
        /// An <c>EstablishAgentCommunication</c> gave a region's seed capability: the connection to make now when its <c>EnableSimulator</c> has been seen, else null and the seed is kept
        /// until <see cref="Enabled"/> is told the region.
        /// </summary>
        internal (IPAddress Address, ushort Port, ulong Handle, Uri Seed)? Established(IPEndPoint endpoint, Uri seed)
        {
            string key = endpoint.ToString();
            lock (m_lock)
            {
                if (m_handles.TryGetValue(key, out ulong handle))
                    return (endpoint.Address, (ushort)endpoint.Port, handle, seed);

                m_waiting[key] = seed;
                return null;
            }
        }

        /// <summary>
        /// Waits for the client to be connected to the named region (its circuit up and the region's handshake in, which gives the simulator its name); null when it is not within the time.
        /// A grid of this suite holds every region the other fixtures started, so a region may have more neighbours than the one a test made: wait for the one by name.
        /// </summary>
        public static async System.Threading.Tasks.Task<Simulator> WaitForSimulator(GridClient client, string name, int seconds = 40)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < deadline)
            {
                Simulator found = client.Network.Simulators.FirstOrDefault(s => s.Name == name);
                if (found != null)
                    return found;
                await System.Threading.Tasks.Task.Delay(100);
            }

            return null;
        }

        /// <summary>The address (<c>ip:port</c>) of every simulator an <c>EnableSimulator</c> message named, in order: a region the viewer was told about twice shows twice.</summary>
        public string[] EnabledEndpoints()
        {
            List<string> endpoints = new List<string>();
            foreach ((string name, OSDMap body) in Messages.Where(m => m.Name == "EnableSimulator"))
            {
                foreach (OSD info in (OSDArray)body["SimulatorInfo"])
                {
                    OSDMap block = (OSDMap)info;
                    endpoints.Add(new IPAddress(block["IP"].AsBinary()) + ":" + block["Port"].AsInteger());
                }
            }

            return endpoints.ToArray();
        }

        /// <summary>The event queue messages received so far, in order: the event's name and its body as the region wrote it.</summary>
        public (string Name, OSDMap Body)[] Messages
        {
            get
            {
                lock (m_lock)
                    return m_messages.ToArray();
            }
        }

        public string Names()
        {
            return string.Join(", ", Messages.Select(m => m.Name));
        }

        /// <summary>Every URL (a string that starts with http:// or https://) in the messages received so far, with the name of the message that carried it.</summary>
        public IEnumerable<(string Message, string Url)> Urls()
        {
            foreach ((string name, OSDMap body) in Messages)
                foreach (string url in UrlsIn(body))
                    yield return (name, url);
        }

        private static IEnumerable<string> UrlsIn(OSD value)
        {
            switch (value)
            {
                case OSDMap map:
                    foreach (OSD item in map.Values)
                        foreach (string url in UrlsIn(item))
                            yield return url;
                    break;
                case OSDArray array:
                    foreach (OSD item in array)
                        foreach (string url in UrlsIn(item))
                            yield return url;
                    break;
                default:
                    if (value != null)
                    {
                        string text = value.AsString();
                        if (text.StartsWith("http://", StringComparison.Ordinal) || text.StartsWith("https://", StringComparison.Ordinal))
                            yield return text;
                    }
                    break;
            }
        }
    }
}
