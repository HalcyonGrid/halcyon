using System.Linq;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// A circuit's counters are absolute numbers that grow with the session's age: a capture that starts late shows how long the viewer has been in the region. The packet's sequence number, the numbers it
    /// acknowledges, <c>PacketAck.ID</c>, <c>StartPingCheck.OldestUnacked</c> and the animation sequence ids are written relative to their first value (second review, F5).
    /// </summary>
    [TestFixture]
    public class SessionAgeTests
    {
        private static readonly UUID Agent = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID Session = new UUID("66666666-7777-8888-9999-aaaaaaaaaaaa");

        [Test]
        public void The_sequence_number_is_relative_to_the_first_one_of_the_circuit_and_direction()
        {
            // A late-started capture: the viewer has sent 812345 packets and received 40011 on this circuit.
            SignatureFile f = new SessionBuilder()
                .Out(Msg.AgentUpdate(Agent, Session), sequence: 812_345)
                .In(Msg.AgentUpdate(Agent, Session), sequence: 40_011)
                .Out(Msg.AgentUpdate(Agent, Session), sequence: 812_346)
                .Out(Msg.AgentUpdate(Agent, Session), region: 2, sequence: 77_000)
                .In(Msg.AgentUpdate(Agent, Session), sequence: 40_015)
                .Reduce();
            Assert.That(ReducerTests.Packets(f).Select(p => (long)p.Sequence), Is.EqualTo(new long[] { 0, 0, 1, 0, 4 }));
            string text = SignatureWriter.ToText(f);
            foreach (string age in new[] { "812345", "812346", "40011", "40015", "77000" })
                Assert.That(text, Does.Not.Contain(age), age);
        }

        [Test]
        public void The_numbers_a_packet_acknowledges_are_relative_to_the_other_directions_first()
        {
            PacketAckPacket ack = (PacketAckPacket)Packet.BuildPacket(PacketType.PacketAck);
            ack.Packets = new[] { new PacketAckPacket.PacketsBlock { ID = 812_345 }, new PacketAckPacket.PacketsBlock { ID = 812_348 } };
            SignatureFile f = new SessionBuilder()
                .Out(Msg.AgentUpdate(Agent, Session), sequence: 812_345)
                .In(ack, sequence: 40_011, acks: new uint[] { 812_346 })
                .Reduce();
            PacketRecord[] p = ReducerTests.Packets(f);
            Assert.That(p[1].Acked, Is.EqualTo(new long[] { 1, 0, 3 }), "the appended ack and the ones in the PacketAck, relative to the first outbound sequence number");
            FieldShape id = ReducerTests.Field(p[1], "Packets", "ID");
            Assert.That(id.IntMin, Is.EqualTo(0m));
            Assert.That(id.IntMax, Is.EqualTo(3m));
            Assert.That(SignatureWriter.ToText(f), Does.Not.Contain("8123"));
        }

        [Test]
        public void A_circuit_whose_first_reference_is_an_acknowledgement_takes_the_acknowledged_number_as_its_base()
        {
            // The capture begins mid-session: the first thing seen is an inbound packet acknowledging outbound number 900000, before any outbound packet.
            SignatureFile f = new SessionBuilder()
                .In(Msg.AgentUpdate(Agent, Session), sequence: 5, acks: new uint[] { 900_000 })
                .Out(Msg.AgentUpdate(Agent, Session), sequence: 900_002)
                .Reduce();
            PacketRecord[] p = ReducerTests.Packets(f);
            Assert.That(p[0].Acked, Is.EqualTo(new long[] { 0 }));
            Assert.That((long)p[1].Sequence, Is.EqualTo(2));
        }

        [Test]
        public void The_oldest_unacked_of_a_ping_is_relative_to_the_senders_first_sequence_number()
        {
            StartPingCheckPacket ping = (StartPingCheckPacket)Packet.BuildPacket(PacketType.StartPingCheck);
            ping.PingID.PingID = 7;
            ping.PingID.OldestUnacked = 812_340;
            SignatureFile f = new SessionBuilder()
                .Out(Msg.AgentUpdate(Agent, Session), sequence: 812_345)
                .Out(ping, sequence: 812_346)
                .Reduce();
            FieldShape oldest = ReducerTests.Field(ReducerTests.Packets(f)[1], "PingID", "OldestUnacked");
            Assert.That(oldest.IntMin, Is.EqualTo(-5m), "five behind the first packet seen: a late capture may refer to numbers before its first packet");
            Assert.That(SignatureWriter.ToText(f), Does.Not.Contain("8123"));
        }

        private static AvatarAnimationPacket Animation(UUID sender, params int[] sequences)
        {
            AvatarAnimationPacket a = (AvatarAnimationPacket)Packet.BuildPacket(PacketType.AvatarAnimation);
            a.Sender.ID = sender;
            a.AnimationList = sequences.Select(s => new AvatarAnimationPacket.AnimationListBlock { AnimID = UUID.Random(), AnimSequenceID = s }).ToArray();
            a.AnimationSourceList = new AvatarAnimationPacket.AnimationSourceListBlock[0];
            a.PhysicalAvatarEventList = new AvatarAnimationPacket.PhysicalAvatarEventListBlock[0];
            return a;
        }

        [Test]
        public void An_animation_sequence_id_is_relative_to_the_first_one_of_that_message_and_avatar()
        {
            ObjectAnimationPacket oa = (ObjectAnimationPacket)Packet.BuildPacket(PacketType.ObjectAnimation);
            UUID thing = UUID.Random();
            oa.Sender.ID = thing;
            oa.AnimationList = new[] { new ObjectAnimationPacket.AnimationListBlock { AnimID = UUID.Random(), AnimSequenceID = 7_000_020 } };
            ObjectAnimationPacket oa2 = (ObjectAnimationPacket)Packet.BuildPacket(PacketType.ObjectAnimation);
            oa2.Sender.ID = thing;
            oa2.AnimationList = new[] { new ObjectAnimationPacket.AnimationListBlock { AnimID = UUID.Random(), AnimSequenceID = 7_000_023 } };

            SignatureFile f = new SessionBuilder()
                .Out(Msg.UseCircuitCode(1, Session, Agent))
                .In(Animation(Agent, 4_000_011, 4_000_013))
                .In(Animation(Agent, 4_000_019))
                .In(oa)
                .In(oa2)
                .Reduce();
            PacketRecord[] p = ReducerTests.Packets(f);
            Assert.That(ReducerTests.Field(p[1], "AnimationList", "AnimSequenceID").IntMin, Is.EqualTo(0m));
            Assert.That(ReducerTests.Field(p[1], "AnimationList", "AnimSequenceID").IntMax, Is.EqualTo(2m));
            Assert.That(ReducerTests.Field(p[2], "AnimationList", "AnimSequenceID").IntMin, Is.EqualTo(8m), "relative to the first value of the same avatar");
            Assert.That(p[3].Shape.Single(b => b.Name == "AnimationList").Fields.Where(x => x.Name == "AnimSequenceID"), Is.Empty, "another message, another base: its first value is 0, and a field at its default is absent");
            Assert.That(ReducerTests.Field(p[4], "AnimationList", "AnimSequenceID").IntMin, Is.EqualTo(3m));
            string text = SignatureWriter.ToText(f);
            foreach (string age in new[] { "4000011", "4000013", "4000019", "7000020", "7000023" })
                Assert.That(text, Does.Not.Contain(age), age);
        }

        [Test]
        public void The_viewers_generation_counters_and_pause_serial_numbers_are_relative_to_the_first_seen()
        {
            // Found while making the sequence numbers relative: these counters are the viewer's own and grow for the whole session too.
            AgentFOVPacket fov1 = (AgentFOVPacket)Packet.BuildPacket(PacketType.AgentFOV);
            fov1.FOVBlock.GenCounter = 3_000_100;
            AgentFOVPacket fov2 = (AgentFOVPacket)Packet.BuildPacket(PacketType.AgentFOV);
            fov2.FOVBlock.GenCounter = 3_000_105;
            AgentPausePacket pause = (AgentPausePacket)Packet.BuildPacket(PacketType.AgentPause);
            pause.AgentData.SerialNum = 5_000_040;
            AgentResumePacket resume = (AgentResumePacket)Packet.BuildPacket(PacketType.AgentResume);
            resume.AgentData.SerialNum = 5_000_040;
            SignatureFile f = new SessionBuilder().Out(fov1).Out(fov2).Out(pause).Out(resume).Reduce();
            PacketRecord[] p = ReducerTests.Packets(f);
            Assert.That(p[0].Shape.Single(b => b.Name == "FOVBlock").Fields.Where(x => x.Name == "GenCounter"), Is.Empty, "the first value is 0, and a field at its default is absent");
            Assert.That(ReducerTests.Field(p[1], "FOVBlock", "GenCounter").IntMin, Is.EqualTo(5m));
            Assert.That(p[2].Shape.Single(b => b.Name == "AgentData").Fields.Where(x => x.Name == "SerialNum"), Is.Empty);
            Assert.That(p[3].Shape.Single(b => b.Name == "AgentData").Fields.Where(x => x.Name == "SerialNum"), Is.Empty, "a pause and its resume share a number and so a base: the resume is 0 as well");
            string text = SignatureWriter.ToText(f);
            foreach (string age in new[] { "3000100", "3000105", "5000040" })
                Assert.That(text, Does.Not.Contain(age), age);
        }

        [Test]
        public void The_viewer_stats_and_the_texture_packet_number_are_not_on_the_allowlist()
        {
            // The viewer never sends ViewerStats over UDP today; a build that did would fingerprint the owner's machine and link signatures. RequestImage.Packet names where a texture request starts.
            foreach (string key in new[] { "ViewerStats.AgentData.SimFPS", "ViewerStats.AgentData.FPS", "ViewerStats.AgentData.Ping", "ViewerStats.FailStats.SendPacket", "ViewerStats.FailStats.Dropped",
                "ViewerStats.FailStats.Resent", "ViewerStats.FailStats.FailedResends", "RequestImage.RequestImage.Packet" })
                Assert.That(FieldPolicy.Allowlist.Select(a => a.Key), Does.Not.Contain(key), key);
            Assert.That(FieldPolicy.Allowlist, Has.Count.EqualTo(37));
        }
    }
}
