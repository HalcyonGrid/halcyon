using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.ClientStack.LindenUDP;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.Region.Tests.ClientStack
{
    /// <summary>
    /// The UDP inventory messages brief 19 retired (FetchInventoryDescendents, FetchInventory, LinkInventoryItem, RemoveInventoryObjects) are no-ops that must not flood the log (the unhandled-packet
    /// warning was written for each one, with no agent) and that tell a viewer which still sends them, once, what to switch on.
    /// </summary>
    [TestFixture]
    public class RetiredPacketNoticesTests
    {
        private readonly List<string> m_debug = new List<string>();
        private readonly List<string> m_alerts = new List<string>();

        private RetiredPacketNotices Make()
        {
            m_debug.Clear();
            m_alerts.Clear();
            return new RetiredPacketNotices(() => "Test Resident (00000000-0000-0000-0000-000000000001)", m_debug.Add, m_alerts.Add);
        }

        [Test]
        public void ThousandsOfRetiredPacketsFromOneCircuitMakeOneDebugLinePerTypeAndOneAlert()
        {
            RetiredPacketNotices notices = Make();

            for (int i = 0; i < 1000; i++)
            {
                notices.Seen(PacketType.FetchInventoryDescendents);
                notices.Seen(PacketType.FetchInventory);
                notices.Seen(PacketType.LinkInventoryItem);
                notices.Seen(PacketType.RemoveInventoryObjects);
            }

            Assert.That(m_debug, Has.Count.EqualTo(4), "one line per type, however many packets");
            Assert.That(m_debug.Select(d => d).Distinct().Count(), Is.EqualTo(4));
            Assert.That(m_debug, Has.All.Contain("Test Resident"), "the agent is named");
            Assert.That(m_alerts, Has.Count.EqualTo(1), "one alert per circuit, however many fetches");
            Assert.That(m_alerts[0], Does.Contain("HTTP inventory"));
        }

        [Test]
        public void OnlyAFetchIsAlertedAndALinkOrRemoveIsNot()
        {
            RetiredPacketNotices notices = Make();

            notices.Seen(PacketType.LinkInventoryItem);
            notices.Seen(PacketType.RemoveInventoryObjects);

            Assert.That(m_alerts, Is.Empty, "a link and a remove carry no reply the viewer waits for; the debug line is all they get");
            Assert.That(m_debug, Has.Count.EqualTo(2));
        }
    }
}
