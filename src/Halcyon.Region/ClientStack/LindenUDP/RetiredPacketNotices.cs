// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using LibreMetaverse.Packets;

namespace Halcyon.Region.ClientStack.LindenUDP
{
    /// <summary>
    /// What a circuit does with the UDP inventory messages that were retired (<c>FetchInventoryDescendents</c>, <c>FetchInventory</c>, <c>LinkInventoryItem</c>, <c>RemoveInventoryObjects</c>,
    /// and the five writers <c>UpdateInventoryItem</c>, <c>UpdateInventoryFolder</c>, <c>RemoveInventoryItem</c>, <c>RemoveInventoryFolder</c> and <c>PurgeInventoryDescendents</c>;
    /// docs/legacy-viewer-paths.md item 3): nothing, but not in silence and not in a flood. A viewer that still sends one (Firestorm with its HTTP inventory or AIS setting off) sends them
    /// by the hundred, and the generic "unhandled packet" warning, which names no agent, was written for each. Now: one Debug line per message type per circuit, naming the agent, and for a
    /// fetch, which the viewer waits on, or one of the five writes, which the viewer believes succeeded, one alert to the agent saying what to turn on. Both are per circuit, never per packet.
    /// </summary>
    public sealed class RetiredPacketNotices
    {
        /// <summary>
        /// What the one alert says, for a fetch or a write: the grid reads and changes inventory only through its inventory service. The settings are the debug settings that switch a viewer's
        /// HTTP inventory and AIS on (Firestorm's UseHTTPInventory and FSUseAis3Api, Cool VL Viewer's UseAISForInventory).
        /// </summary>
        public const string FetchAlert = "This grid reads and changes your inventory through its inventory service; your viewer is using a legacy path. If these settings are already on, relog; otherwise turn on HTTP inventory (UseHTTPInventory / FSUseAis3Api / UseAISForInventory) in your viewer.";

        private readonly Func<string> m_who;
        private readonly Action<string> m_debug;
        private readonly Action<string> m_alert;
        private static readonly HashSet<PacketType> s_alerted = new HashSet<PacketType>
        {
            PacketType.FetchInventoryDescendents, PacketType.FetchInventory,
            PacketType.UpdateInventoryItem, PacketType.UpdateInventoryFolder, PacketType.RemoveInventoryItem,
            PacketType.RemoveInventoryFolder, PacketType.PurgeInventoryDescendents,
        };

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
                if (s_alerted.Contains(type) && !m_alerted)
                    alert = m_alerted = true;
            }

            if (log)
                m_debug(m_who() + " sent the retired UDP message " + type + "; it is not answered (docs/legacy-viewer-paths.md)");
            if (alert)
                m_alert(FetchAlert);
        }
    }
}
