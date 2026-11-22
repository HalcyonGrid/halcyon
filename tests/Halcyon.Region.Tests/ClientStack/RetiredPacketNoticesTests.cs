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

        private static readonly PacketType[] s_writes =
        {
            PacketType.UpdateInventoryItem, PacketType.UpdateInventoryFolder, PacketType.RemoveInventoryItem,
            PacketType.RemoveInventoryFolder, PacketType.PurgeInventoryDescendents,
        };

        /// <summary>
        /// The five UDP inventory writers retired after brief 19 (docs/inventory/udp-writers-migration.md): a viewer with its AIS setting off sends them for every change, and the
        /// change is lost, so each type gets its Debug line and the circuit one alert (a rename that silently does not stick is worse than a fetch that gets no answer).
        /// </summary>
        [Test]
        public void EachRetiredWriteMakesOneDebugLineAndTheCircuitOneAlert()
        {
            RetiredPacketNotices notices = Make();

            for (int i = 0; i < 1000; i++)
            {
                foreach (PacketType write in s_writes)
                    notices.Seen(write);
            }

            Assert.That(m_debug, Has.Count.EqualTo(5), "one line per type, however many packets");
            foreach (PacketType write in s_writes)
                Assert.That(m_debug.Count(d => d.Contains(write.ToString())), Is.EqualTo(1), write.ToString());
            Assert.That(m_debug, Has.All.Contain("Test Resident"));
            Assert.That(m_alerts, Has.Count.EqualTo(1), "one alert for the circuit, however many writes");
        }

        [Test]
        public void ARetiredWriteIsAlertedAloneAndAFetchAfterItAddsNoSecondAlert()
        {
            RetiredPacketNotices notices = Make();

            notices.Seen(PacketType.UpdateInventoryItem);
            Assert.That(m_alerts, Has.Count.EqualTo(1));

            notices.Seen(PacketType.FetchInventoryDescendents);
            notices.Seen(PacketType.PurgeInventoryDescendents);
            Assert.That(m_alerts, Has.Count.EqualTo(1), "the one alert is for the circuit, whichever message came first");
            Assert.That(m_debug, Has.Count.EqualTo(3));
        }

        [Test]
        public void TheAlertIsAccurateForAWriteAndNamesTheSettingsThatSwitchTheViewersAisOn()
        {
            RetiredPacketNotices notices = Make();

            notices.Seen(PacketType.RemoveInventoryFolder);

            Assert.That(m_alerts, Has.Count.EqualTo(1));
            Assert.That(m_alerts[0], Does.Contain("HTTP inventory"));
            Assert.That(m_alerts[0], Does.Contain("FSUseAis3Api").And.Contain("UseAISForInventory").And.Contain("UseHTTPInventory"), "Firestorm's and Cool VL's settings");
            Assert.That(m_alerts[0], Does.Contain("changes"), "the alert says the service takes changes as well as reads");
        }
    }
}
