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
                        lock (tap.m_lock)
                            tap.m_handles[new IPEndPoint(info.IP, info.Port).ToString()] = info.RegionHandle;
                    }
                });
                client.Network.RegisterEventCallback("EstablishAgentCommunication", (name, message, simulator) =>
                {
                    EstablishAgentCommunicationMessage establish = (EstablishAgentCommunicationMessage)message;
                    ulong handle;
                    lock (tap.m_lock)
                    {
                        if (!tap.m_handles.TryGetValue(new IPEndPoint(establish.Address, establish.Port).ToString(), out handle))
                            return;
                    }

                    client.Network.Connect(establish.Address, (ushort)establish.Port, handle, false, establish.SeedCapability);
                });
            }

            return tap;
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
