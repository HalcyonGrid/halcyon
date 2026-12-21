using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Region.ClientStack.LindenUDP;
using LibreMetaverse;
using LibreMetaverse.Packets;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using NUnit.Framework;
using ThrottleOutPacketType = Halcyon.Framework.ThrottleOutPacketType;
using ThrottleRates = Halcyon.Region.ClientStack.LindenUDP.ThrottleRates;
using TokenBucket = Halcyon.Region.ClientStack.LindenUDP.TokenBucket;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A circuit's outbound queue (handoff brief 123, a neighbouring region's content arriving minutes late): the limits it keeps, how each kind of drop is reported, and how long the Task queue takes to run
    /// empty at the throttles a viewer gives a root agent and a child agent. The queue holds reliable packets to 1.5 times <c>MAX_TOTAL_QUEUE_SIZE</c> (4 MiB) and drops every packet after that, an
    /// acknowledgement as much as an update, and a dropped reliable packet is never resent (it has no sequence number yet). <see cref="OverridePacingTests"/> is why a region's PBR messages no longer get there.
    /// </summary>
    [TestFixture]
    public class OutboundQueueTests
    {
        private const int MessageBytes = 1500;
        private const long SoftLimit = 4 * 1024 * 1024;
        private const long HardLimit = SoftLimit * 3 / 2;

        private static (LLUDPServer Server, LLUDPClient Client) NewCircuit()
        {
            ConfigSource config = new ConfigSource();
            uint port = 0;
            LLUDPServer server = new LLUDPServer(IPAddress.Loopback, ref port, 0, false, config);
            LLUDPClient client = new LLUDPClient(server, new ThrottleRates(config), new TokenBucket(null, 0, 0), 1, UUID.Random(), new IPEndPoint(IPAddress.Loopback, 9), 0, 0);
            return (server, client);
        }

        private static void SendReliable(LLUDPServer server, LLUDPClient client, int count)
        {
            for (int i = 0; i < count; i++)
            {
                GenericStreamingMessagePacket pack = new GenericStreamingMessagePacket();
                pack.MethodData = new GenericStreamingMessagePacket.MethodDataBlock { Method = 0x4175 };
                pack.DataBlock = new GenericStreamingMessagePacket.DataBlockBlock { Data = new byte[MessageBytes] };
                pack.Header.Reliable = true;
                server.SendPacket(client, pack, ThrottleOutPacketType.Task, true);
            }
        }

        private static void SendUnreliable(LLUDPServer server, LLUDPClient client)
        {
            StartPingCheckPacket ping = new StartPingCheckPacket();
            ping.PingID.PingID = 1;
            ping.Header.Reliable = false;
            server.SendPacket(client, ping, ThrottleOutPacketType.Task, true);
        }

        private sealed class Log : IDisposable
        {
            private readonly Hierarchy m_repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(LLUDPClient).Assembly);
            private readonly MemoryAppender m_appender = new MemoryAppender();
            private readonly Level m_previous;

            public Log()
            {
                m_previous = m_repository.Root.Level;
                m_appender.Threshold = Level.All;
                m_appender.ActivateOptions();
                m_repository.Root.AddAppender(m_appender);
                m_repository.Root.Level = Level.All;
                m_repository.Configured = true;
            }

            public List<LoggingEvent> Events { get { return m_appender.GetEvents().ToList(); } }

            public void Dispose()
            {
                m_repository.Root.RemoveAppender(m_appender);
                m_repository.Root.Level = m_previous;
            }
        }

        [Test]
        public void TheQueueTakesReliablePacketsToOneAndAHalfTimesItsLimitAndDropsEveryPacketAfterThat()
        {
            (LLUDPServer server, LLUDPClient client) = NewCircuit();

            SendReliable(server, client, 4373);   // what a region's override messages were, at a child agent's creation, before they were paced

            Assert.That(client.OutboundQueueSize, Is.GreaterThan(HardLimit).And.LessThan(HardLimit + 2 * MessageBytes), "the queue stops taking packets at its limit (the one that crosses it is taken)");

            int before = client.OutboundQueueSize;
            SendReliable(server, client, 1);
            Assert.That(client.OutboundQueueSize, Is.EqualTo(before), "a reliable packet after that is dropped, and nothing will resend it");
        }

        [Test]
        public void EachKindOfDropIsReportedOnItsOwnSoACriticalDropIsLoggedBesideAnEarlierUnreliableOne()
        {
            (LLUDPServer server, LLUDPClient client) = NewCircuit();
            using (Log log = new Log())
            {
                SendReliable(server, client, (int)(SoftLimit / (MessageBytes + 11)) + 5);   // past the soft limit
                SendUnreliable(server, client);                                              // dropped: reported
                SendReliable(server, client, 1);                                             // kept, though it should have been dropped: reported
                SendReliable(server, client, (int)((HardLimit - SoftLimit) / (MessageBytes + 11)) + 5);   // past the hard limit
                SendReliable(server, client, 1);                                             // dropped, reliable: reported

                List<string> messages = log.Events.Select(e => e.RenderedMessage).Where(m => m.Contains("overfilled outbound queue")).ToList();

                Assert.That(messages.Count(m => m.Contains("Packets are being dropped")), Is.EqualTo(1), string.Join("\n", messages));
                Assert.That(messages.Count(m => m.Contains("should've been dropped")), Is.EqualTo(1), string.Join("\n", messages));
                Assert.That(messages.Count(m => m.Contains("Reliable packets are being dropped")), Is.EqualTo(1), string.Join("\n", messages));
            }
        }

        [Test]
        public void ADropIsReportedTheFirstTimeItHappensWhateverTheAgeOfTheCircuit()
        {
            (LLUDPServer server, LLUDPClient client) = NewCircuit();
            using (Log log = new Log())
            {
                SendReliable(server, client, (int)(SoftLimit / (MessageBytes + 11)) + 5);
                SendUnreliable(server, client);

                Assert.That(log.Events.Count(e => e.RenderedMessage.Contains("Packets are being dropped")), Is.EqualTo(1), "a circuit's first drop is not kept quiet for the first minute of its life");
            }
        }

        /// <summary>
        /// How long the queue takes to run empty at the throttle a viewer gives it: the viewer's preset gives the task category 31 % of its bandwidth, and a child agent has a tenth to 60 % of the root's.
        /// The region's prim updates are made when the queue has run empty, so a region whose queue holds 6 MiB shows nothing for this long.
        /// </summary>
        [TestCase(3000, 54)]            // the root agent of a viewer set to its maximum bandwidth
        [TestCase(392, 7 * 60 + 6)]     // a child agent in the log of a large local grid
        [TestCase(269, 10 * 60 + 21)]   // and another
        public void TheSecondsTheTaskQueueTakesToRunEmptyAtTheThrottleOfAViewer(int totalKbps, int expectedSeconds)
        {
            (LLUDPServer server, LLUDPClient client) = NewCircuit();
            // The viewer's AgentThrottle of the preset (resend, land, wind, cloud, task, texture, asset: 100, 100, 20, 20, 310, 310, 140 of 1000 kbps), scaled to the total, with Linden Lab's 50 % on top
            // that SetThrottles takes off again.
            float[] kbps = { 100, 100, 20, 20, 310, 310, 140 };
            byte[] data = new byte[28];
            for (int i = 0; i < 7; i++)
                BitConverter.GetBytes(kbps[i] * (totalKbps / 1000f) * 1000f * 1.5f).CopyTo(data, i * 4);
            client.SetThrottles(data);

            TokenBucket[] buckets = (TokenBucket[])typeof(LLUDPClient).GetField("m_throttleCategories", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(client);
            double seconds = HardLimit / (double)buckets[(int)ThrottleOutPacketType.Task].DripRate;

            Assert.That(seconds, Is.EqualTo(expectedSeconds).Within(expectedSeconds * 0.05));
        }
    }
}
