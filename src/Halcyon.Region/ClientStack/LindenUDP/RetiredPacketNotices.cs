// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using LibreMetaverse.Packets;

namespace Halcyon.Region.ClientStack.LindenUDP
{
    /// <summary>
    /// What a circuit does with the UDP inventory messages brief 19 retired (<c>FetchInventoryDescendents</c>, <c>FetchInventory</c>, <c>LinkInventoryItem</c>, <c>RemoveInventoryObjects</c>;
    /// docs/legacy-viewer-paths.md item 3): nothing, but not in silence and not in a flood. A viewer that still sends one (Firestorm with its HTTP inventory setting off) sends them
    /// by the hundred, and the generic "unhandled packet" warning, which names no agent, was written for each. Now: one Debug line per message type per circuit, naming the agent, and for a
    /// fetch, which the viewer waits on, one alert to the agent saying what to turn on. Both are per circuit, never per packet.
    /// </summary>
    public sealed class RetiredPacketNotices
    {
        /// <summary>What the one alert says. The settings are Firestorm's debug settings (the viewer that still sends a fetch).</summary>
        public const string FetchAlert = "This grid serves your inventory through its inventory service; your viewer is using a legacy path. Turn on HTTP inventory (UseHTTPInventory / FSUseAis3Api) in your viewer.";

        private readonly Func<string> m_who;
        private readonly Action<string> m_debug;
        private readonly Action<string> m_alert;
        private readonly HashSet<PacketType> m_logged = new HashSet<PacketType>();
        private bool m_alerted;

        /// <param name="who">The agent's name and ID, as it is written in the line (read when a line is written: the name is not known when the circuit is made).</param>
        /// <param name="debug">Writes a Debug line.</param>
        /// <param name="alert">Sends the agent an alert.</param>
        public RetiredPacketNotices(Func<string> who, Action<string> debug, Action<string> alert)
        {
            m_who = who;
            m_debug = debug;
            m_alert = alert;
        }

        /// <summary>A retired message arrived on the circuit.</summary>
        public void Seen(PacketType type)
        {
            bool log;
            bool alert = false;
            lock (m_logged)
            {
                log = m_logged.Add(type);
                if ((type == PacketType.FetchInventoryDescendents || type == PacketType.FetchInventory) && !m_alerted)
                    alert = m_alerted = true;
            }

            if (log)
                m_debug(m_who() + " sent the retired UDP message " + type + "; it is not answered (docs/legacy-viewer-paths.md)");
            if (alert)
                m_alert(FetchAlert);
        }
    }
}
