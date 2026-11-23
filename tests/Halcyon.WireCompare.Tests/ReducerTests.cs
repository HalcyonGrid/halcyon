using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The reducer on synthetic sessions: the header, the packet records, the aliases, the shape, the own avatar and the markers.</summary>
    [TestFixture]
    public class ReducerTests
    {
        private static readonly UUID Agent = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID Session = new UUID("66666666-7777-8888-9999-aaaaaaaaaaaa");

        internal static PacketRecord[] Packets(SignatureFile f)
        {
            return f.Records.OfType<PacketRecord>().ToArray();
        }

        internal static FieldShape Field(PacketRecord r, string block, string field)
        {
            return r.Shape.Single(b => b.Name == block).Fields.Single(x => x.Name == field);
        }

        private static SessionBuilder Login()
        {
            return new SessionBuilder()
                .Out(Msg.UseCircuitCode(0xC0DE1234, Session, Agent), reliable: true)
                .Advance(1000);
        }

        [Test]
        public void The_header_says_what_ran_and_counts_what_was_skipped()
        {
            SessionBuilder s = Login().In(Msg.AgentUpdate(Agent, Session)).Foreign(new byte[] { 1, 2, 3 }).RawIn(new byte[] { 0, 0, 0, 0, 1, 0, 0xC8, 1 });
            SignatureFile f = s.Reduce(o => { o.Scenario = "walk-wall"; o.Grid = "halcyon"; o.Run = 2; o.Commit = "9ca87e85"; o.Viewer = "Firestorm-private 7.3.0"; });
            SignatureHeader h = f.Header;
            Assert.That(h.Schema, Is.EqualTo(3));
            Assert.That(h.Scenario, Is.EqualTo("walk-wall"));
            Assert.That(h.Grid, Is.EqualTo("halcyon"));
            Assert.That(h.Run, Is.EqualTo(2));
            Assert.That(h.HalcyonCommit, Is.EqualTo("9ca87e85"));
            Assert.That(h.Viewer, Is.EqualTo("Firestorm-private 7.3.0"));
            Assert.That(h.Date, Is.EqualTo("2023-11-14"));
            Assert.That(h.Packets, Is.EqualTo(3));
            Assert.That(h.DecodeFailures, Is.EqualTo(1));
            Assert.That(h.OtherTraffic, Is.EqualTo(1));
            Assert.That(h.OtherCircuits, Is.Zero);
        }

        [Test]
        public void A_packet_record_carries_the_framing()
        {
            SignatureFile f = new SessionBuilder()
                .Out(Msg.AgentUpdate(Agent, Session, 3), reliable: true, acks: new uint[] { 7, 8 })
                .Advance(2500)
                .In(Msg.AgentUpdate(Agent, Session), resent: true, zerocoded: true)
                .Reduce();
            PacketRecord[] p = Packets(f);
            Assert.That(p, Has.Length.EqualTo(2));
            Assert.That(p[0].T, Is.EqualTo(0));
            Assert.That(p[0].Dir, Is.EqualTo("out"));
            Assert.That(p[0].Circuit, Is.EqualTo(1));
            Assert.That(p[0].Sequence, Is.Zero, "sequence numbers are relative to the first of the circuit and direction");
            Assert.That(p[0].Reliable, Is.True);
            Assert.That(p[0].Acks, Is.EqualTo(2));
            Assert.That(p[0].Acked, Is.EqualTo(new long[] { 0, 1 }), "relative to the first number of the other direction seen");
            Assert.That(p[0].Name, Is.EqualTo("AgentUpdate"));
            Assert.That(p[0].Size, Is.GreaterThan(40));
            Assert.That(p[1].T, Is.EqualTo(2500));
            Assert.That(p[1].Dir, Is.EqualTo("in"));
            Assert.That(p[1].Resent, Is.True);
            Assert.That(p[1].Zerocoded, Is.True);
            Assert.That(p[1].Acks, Is.Zero);
        }

        [Test]
        public void A_packet_ack_lists_the_sequence_numbers_it_acknowledges()
        {
            PacketAckPacket ack = (PacketAckPacket)Packet.BuildPacket(PacketType.PacketAck);
            ack.Packets = new[] { new PacketAckPacket.PacketsBlock { ID = 40 }, new PacketAckPacket.PacketsBlock { ID = 41 } };
            SignatureFile f = new SessionBuilder().In(ack, acks: new uint[] { 3 }).Reduce();
            PacketRecord p = Packets(f).Single();
            Assert.That(p.Name, Is.EqualTo("PacketAck"));
            Assert.That(p.Acked, Is.EquivalentTo(new long[] { 0, 37, 38 }), "3 is the first number of the other direction, so 40 and 41 are 37 and 38 after it");
            Assert.That(p.Shape.Single(b => b.Name == "Packets").Count, Is.EqualTo(2));
        }

        [Test]
        public void Circuits_are_numbered_in_order_of_appearance_and_counted()
        {
            SignatureFile f = new SessionBuilder()
                .Out(Msg.AgentUpdate(Agent, Session), region: 2)
                .Out(Msg.AgentUpdate(Agent, Session), region: 1)
                .In(Msg.AgentUpdate(Agent, Session), region: 2)
                .Reduce();
            Assert.That(Packets(f).Select(p => p.Circuit), Is.EqualTo(new[] { 1, 2, 1 }));
            Assert.That(f.Header.OtherCircuits, Is.EqualTo(1));
        }

        [Test]
        public void Roles_come_from_the_circuit_code_and_the_agent_data_and_other_ids_get_ordinals()
        {
            UUID other = UUID.Random();
            UUID another = UUID.Random();
            SessionBuilder s = Login()
                .Out(Msg.AgentUpdate(Agent, Session))
                .Out(Msg.Chat(Agent, Session, "hello", 0));
            // An id the viewer never mentions as itself, twice, and a second one.
            AvatarAnimationPacket a1 = (AvatarAnimationPacket)Packet.BuildPacket(PacketType.AvatarAnimation);
            a1.Sender.ID = other;
            a1.AnimationList = new AvatarAnimationPacket.AnimationListBlock[0];
            a1.AnimationSourceList = new AvatarAnimationPacket.AnimationSourceListBlock[0];
            a1.PhysicalAvatarEventList = new AvatarAnimationPacket.PhysicalAvatarEventListBlock[0];
            s.In(a1);
            ChatFromSimulatorPacket c = (ChatFromSimulatorPacket)Packet.BuildPacket(PacketType.ChatFromSimulator);
            c.ChatData.SourceID = another;
            c.ChatData.OwnerID = other;
            c.ChatData.FromName = Msg.Text("A Name");
            c.ChatData.Message = Msg.Text("words");
            s.In(c);
            SignatureFile f = s.Reduce();
            PacketRecord[] p = Packets(f);

            Assert.That(Field(p[0], "CircuitCode", "ID").Aliases.Single().Name, Is.EqualTo("self"));
            Assert.That(Field(p[0], "CircuitCode", "SessionID").Aliases.Single().Name, Is.EqualTo("session"));
            Assert.That(Field(p[1], "AgentData", "AgentID").Aliases.Single().Name, Is.EqualTo("self"));
            Assert.That(Field(p[1], "AgentData", "SessionID").Aliases.Single().Name, Is.EqualTo("session"));
            Assert.That(Field(p[3], "Sender", "ID").Aliases.Single().Name, Is.EqualTo("u1"));
            Assert.That(Field(p[4], "ChatData", "SourceID").Aliases.Single().Name, Is.EqualTo("u2"));
            Assert.That(Field(p[4], "ChatData", "OwnerID").Aliases.Single().Name, Is.EqualTo("u1"), "the same id twice is the same alias");
        }

        [Test]
        public void A_role_learned_late_names_an_id_seen_early()
        {
            // The region speaks first (an in packet naming the agent), the viewer's own packet comes later.
            AgentMovementCompletePacket amc = (AgentMovementCompletePacket)Packet.BuildPacket(PacketType.AgentMovementComplete);
            amc.AgentData.AgentID = Agent;
            amc.AgentData.SessionID = Session;
            amc.SimData.ChannelVersion = Msg.Text("channel");
            SignatureFile f = new SessionBuilder().In(amc).Advance(10).Out(Msg.AgentUpdate(Agent, Session)).Reduce();
            PacketRecord[] p = Packets(f);
            Assert.That(Field(p[0], "AgentData", "AgentID").Aliases.Single().Name, Is.EqualTo("self"));
            Assert.That(Field(p[0], "AgentData", "SessionID").Aliases.Single().Name, Is.EqualTo("session"));
        }

        [Test]
        public void The_null_id_a_known_animation_and_a_default_texture_are_written_as_values()
        {
            UUID walk = PublicConstants.AnimationIdByName("WALK");
            Assert.That(walk, Is.Not.EqualTo(UUID.Zero));
            AgentAnimationPacket aa = (AgentAnimationPacket)Packet.BuildPacket(PacketType.AgentAnimation);
            aa.AgentData.AgentID = Agent;
            aa.AgentData.SessionID = Session;
            aa.AnimationList = new[]
            {
                new AgentAnimationPacket.AnimationListBlock { AnimID = walk, StartAnim = true },
                new AgentAnimationPacket.AnimationListBlock { AnimID = UUID.Random(), StartAnim = true },
            };
            aa.PhysicalAvatarEventList = new AgentAnimationPacket.PhysicalAvatarEventListBlock[0];
            SignatureFile f = Login().Out(aa).Reduce();
            FieldShape anim = Field(Packets(f)[1], "AnimationList", "AnimID");
            Assert.That(anim.Aliases.Select(a => a.Name), Is.EqualTo(new[] { "anim:WALK", "u1" }));

            Assert.That(PublicConstants.NameOf(UUID.Zero), Is.EqualTo("null"));
            Assert.That(PublicConstants.NameOf(new UUID("89556747-24cb-43ed-920b-47caed15465f")), Is.EqualTo("tex:plywood"));
            Assert.That(PublicConstants.NameOf(new UUID("5748decc-f629-461c-9a36-a35a221fe21f")), Is.EqualTo("tex:blank"));
            Assert.That(PublicConstants.NameOf(UUID.Random()), Is.Null);
        }

        [Test]
        public void Variable_length_fields_become_their_length_and_numbers_are_kept()
        {
            SignatureFile f = Login().Out(Msg.Chat(Agent, Session, "a secret sentence", 0)).Out(Msg.AgentUpdate(Agent, Session, controlFlags: 0x1234, far: 96.5f)).Reduce();
            PacketRecord[] p = Packets(f);
            FieldShape message = Field(p[1], "ChatData", "Message");
            Assert.That(message.Kind, Is.EqualTo(FieldKind.Bytes));
            Assert.That(message.LengthMin, Is.EqualTo(Msg.Text("a secret sentence").Length));
            Assert.That(message.LengthMax, Is.EqualTo(message.LengthMin));

            FieldShape flags = Field(p[2], "AgentData", "ControlFlags");
            Assert.That(flags.Kind, Is.EqualTo(FieldKind.Number));
            Assert.That(flags.IsConstant, Is.True);
            Assert.That(flags.IntMin, Is.EqualTo(4660m));
            Assert.That(flags.IntMax, Is.EqualTo(4660m));
            // The draw distance is the viewer's setting and not on the allowlist: it is counted, and its value is not in the shape at all.
            FieldShape far = Field(p[2], "AgentData", "Far");
            Assert.That(far.Kind, Is.EqualTo(FieldKind.Count));
            Assert.That(far.Distinct, Is.EqualTo(1));
            Assert.That(far.FloatMin, Is.Null);
            Assert.That(far.FloatMax, Is.Null);
            string text = SignatureWriter.ToText(f);
            Assert.That(text, Does.Not.Contain("secret"));
            Assert.That(text, Does.Not.Contain("sentence"));
            Assert.That(text, Does.Not.Contain("96.5"));
        }

        [Test]
        public void A_float_on_the_allowlist_is_written_with_its_shortest_form()
        {
            // No float is on the allowlist any more (the viewer's own statistics were taken off it); the number path for floats is exercised with a policy that allows two.
            ViewerStatsPacket stats = (ViewerStatsPacket)Packet.BuildPacket(PacketType.ViewerStats);
            stats.AgentData.AgentID = Agent;
            stats.AgentData.SessionID = Session;
            stats.AgentData.FPS = 59.5f;
            stats.AgentData.Ping = 31.25f;
            stats.AgentData.RunTime = 4321.75f;
            stats.AgentData.SysRAM = 31_999_001;
            stats.FailStats = new ViewerStatsPacket.FailStatsBlock { Dropped = 3 };
            NumberPolicy policy = new NumberPolicy(FieldPolicy.Allowlist.Concat(new[]
            {
                new AllowedNumber("ViewerStats", "AgentData", "FPS", "a test policy"),
                new AllowedNumber("ViewerStats", "FailStats", "Dropped", "a test policy"),
            }), FieldPolicy.IsDenied);
            SignatureFile f = Reducer.Reduce(new System.IO.MemoryStream(Login().Out(stats).ToPcapng()), new ReduceOptions { Scenario = "a", Grid = "halcyon", Run = 1, HalcyonCommit = "abc1234", Policy = policy });
            PacketRecord p = Packets(f)[1];
            FieldShape fps = Field(p, "AgentData", "FPS");
            Assert.That(fps.Kind, Is.EqualTo(FieldKind.Number));
            Assert.That(fps.IsFloat, Is.True);
            Assert.That(fps.FloatMin, Is.EqualTo(59.5));
            Assert.That(Field(p, "FailStats", "Dropped").IntMin, Is.EqualTo(3m));
            Assert.That(Field(p, "AgentData", "RunTime").Kind, Is.EqualTo(FieldKind.Count), "the session's run time is not on the allowlist");

            // And with the reviewed allowlist the viewer's statistics are counted, never valued.
            SignatureFile reviewed = Login().Out(stats).Reduce();
            Assert.That(Field(Packets(reviewed)[1], "AgentData", "FPS").Kind, Is.EqualTo(FieldKind.Count));
            Assert.That(SignatureWriter.ToText(reviewed), Does.Not.Contain("59.5"));
            string text = SignatureWriter.ToText(f);
            Assert.That(text, Does.Contain("59.5"));
            Assert.That(text, Does.Not.Contain("4321.75"));
            Assert.That(text, Does.Not.Contain("31999001"));
        }

        [Test]
        public void A_number_that_is_not_on_the_allowlist_is_written_as_set_and_distinct_only()
        {
            MapBlockRequestPacket map = (MapBlockRequestPacket)Packet.BuildPacket(PacketType.MapBlockRequest);
            map.AgentData.AgentID = Agent;
            map.AgentData.SessionID = Session;
            map.AgentData.Flags = 2;
            map.AgentData.EstateID = 1_001_111;
            map.PositionData.MinX = 61_237;
            map.PositionData.MaxX = 61_299;
            map.PositionData.MinY = 62_347;
            map.PositionData.MaxY = 62_399;
            SignatureFile f = Login().Out(map).Reduce();
            PacketRecord p = Packets(f)[1];
            foreach (string name in new[] { "MinX", "MaxX", "MinY", "MaxY" })
                Assert.That(Field(p, "PositionData", name).Kind, Is.EqualTo(FieldKind.Opaque), name + " is a grid coordinate: denied by name too");
            Assert.That(Field(p, "AgentData", "Flags").Kind, Is.EqualTo(FieldKind.Count));
            string text = SignatureWriter.ToText(f);
            foreach (string leak in new[] { "61237", "61299", "62347", "62399", "1001111" })
                Assert.That(text, Does.Not.Contain(leak), leak);
            Assert.That(text, Does.Contain("\"Flags\":{\"set\":1,\"d\":1}"));
        }

        [Test]
        public void The_circuit_code_is_never_a_value_and_a_vector_is_set_or_default_only()
        {
            SignatureFile f = Login().Out(Msg.AgentUpdate(Agent, Session)).Reduce();
            PacketRecord[] p = Packets(f);
            FieldShape code = Field(p[0], "CircuitCode", "Code");
            Assert.That(code.Kind, Is.EqualTo(FieldKind.Opaque));
            Assert.That(code.Set, Is.EqualTo(1));
            FieldShape camera = Field(p[1], "AgentData", "CameraCenter");
            Assert.That(camera.Kind, Is.EqualTo(FieldKind.Opaque));
            Assert.That(camera.Set, Is.EqualTo(1));
            string text = SignatureWriter.ToText(f);
            Assert.That(text, Does.Not.Contain(0xC0DE1234.ToString()));
            Assert.That(text, Does.Not.Contain("91.25"));
        }

        [Test]
        public void Blocks_that_differ_are_summarised_by_range_and_distinct_count()
        {
            PacketAckPacket ack = (PacketAckPacket)Packet.BuildPacket(PacketType.PacketAck);
            ack.Packets = new[] { new PacketAckPacket.PacketsBlock { ID = 40 }, new PacketAckPacket.PacketsBlock { ID = 41 }, new PacketAckPacket.PacketsBlock { ID = 40 } };
            SignatureFile f = new SessionBuilder().In(ack).Reduce();
            FieldShape id = Field(Packets(f).Single(), "Packets", "ID");
            Assert.That(id.Set, Is.EqualTo(1), "relative numbers: only the second block is not zero");
            Assert.That(id.Distinct, Is.EqualTo(2));
            Assert.That(id.IsConstant, Is.False);
            Assert.That(id.IntMin, Is.EqualTo(0m), "relative to the first number seen");
            Assert.That(id.IntMax, Is.EqualTo(1m));
        }

        [Test]
        public void The_own_avatar_is_learned_from_its_full_update_and_its_terse_blocks_are_decoded()
        {
            byte[] mine = RegionTerse.AvatarBlock(4242, new Vector3(131.25f, 77.5f, 24.125f), new Vector3(2f, 0f, 0f), Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            byte[] theirs = RegionTerse.AvatarBlock(5151, new Vector3(123.4567f, 78.9012f, 25.5555f), new Vector3(1f, 1f, 0f), Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            UUID otherAvatar = UUID.Random();
            SignatureFile f = Login()
                .In(Msg.ObjectUpdate(65535, (4242u, Agent, (byte)47, 0x10u), (5151u, otherAvatar, (byte)47, 0x20u), (6000u, UUID.Random(), (byte)9, 0x30u)))
                .Advance(22_000)
                .In(Msg.Terse(32768, mine, theirs))
                .Reduce();
            PacketRecord[] p = Packets(f);
            PacketRecord full = p[1];
            BlockShape fullObjects = full.Shape.Single(b => b.Name == "ObjectData");
            Assert.That(fullObjects.Objects.Select(o => o.Alias.Name), Is.EqualTo(new[] { "self", "o1", "o2" }));
            Assert.That(fullObjects.Objects.Select(o => o.Kind), Is.EqualTo(new int?[] { 47, 47, 9 }));
            Assert.That(fullObjects.Objects.Select(o => o.Flags), Is.EqualTo(new uint?[] { 0x10, 0x20, 0x30 }));
            Assert.That(full.Own, Is.Null, "stage A decodes the terse form only");

            PacketRecord terse = p[2];
            Assert.That(terse.Own, Is.Not.Null);
            Assert.That(terse.Own.Position, Is.EqualTo(new[] { 0f, 0f, 0f }), "the first own sample is the origin: positions are relative to it");
            Assert.That(terse.Own.Velocity[0], Is.EqualTo(2f).Within(0.01));
            Assert.That(terse.Own.TimeDilation, Is.EqualTo(32768 / 65535.0).Within(1e-9));
            BlockShape tobjects = terse.Shape.Single(b => b.Name == "ObjectData");
            Assert.That(tobjects.Objects.Select(o => o.Alias.Name), Is.EqualTo(new[] { "self", "o1" }));
            Assert.That(tobjects.Objects[1].Size, Is.EqualTo(60));

            string text = SignatureWriter.ToText(f);
            foreach (string leak in new[] { "123.45", "78.90", "25.55", "123.46", "25.56" })
                Assert.That(text, Does.Not.Contain(leak), leak);
        }

        [Test]
        public void The_owners_positions_are_relative_to_his_first_one_and_no_absolute_position_is_written()
        {
            // The first own sample of a run is a home or a landing point, and a sky platform's altitude names a place: only the differences are written.
            byte[] first = RegionTerse.AvatarBlock(4242, new Vector3(131.25f, 77.5f, 24.125f), new Vector3(2f, 0f, 0f), Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            byte[] second = RegionTerse.AvatarBlock(4242, new Vector3(133.75f, 77.5f, 26.125f), new Vector3(2f, 0f, 0f), Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            byte[] third = RegionTerse.AvatarBlock(4242, new Vector3(120.25f, 79.5f, 24.125f), new Vector3(0f, 0f, 0f), Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            SignatureFile f = Login()
                .In(Msg.ObjectUpdate(65535, (4242u, Agent, (byte)47, 0u)))
                .In(Msg.Terse(65535, first))
                .In(Msg.Terse(65535, second))
                .In(Msg.Terse(65535, third))
                .Reduce();
            PacketRecord[] own = Packets(f).Where(p => p.Own != null).ToArray();
            Assert.That(own.Select(p => p.Own.Position), Is.EqualTo(new[] { new[] { 0f, 0f, 0f }, new[] { 2.5f, 0f, 2f }, new[] { -11f, 2f, 0f } }));
            string text = SignatureWriter.ToText(f);
            foreach (string absolute in new[] { "131.25", "133.75", "120.25", "77.5", "79.5", "24.125", "26.125" })
                Assert.That(text, Does.Not.Contain(absolute), absolute);
            Assert.That(text, Does.Contain("\"pos\":[2.5,0,2]"));
            Assert.That(text, Does.Contain("\"positions\":\"relative-per-circuit\""), "the header says so");
        }

        [Test]
        public void The_origin_is_the_first_own_position_of_the_stay_on_each_circuit_and_not_one_for_the_run()
        {
            byte[] one = RegionTerse.AvatarBlock(10, new Vector3(250f, 10f, 22f), Vector3.Zero, Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            byte[] two = RegionTerse.AvatarBlock(20, new Vector3(2f, 10f, 22f), Vector3.Zero, Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            SignatureFile f = Login()
                .In(Msg.ObjectUpdate(65535, (10u, Agent, (byte)47, 0u)), region: 1)
                .In(Msg.Terse(65535, one), region: 1)
                .In(Msg.ObjectUpdate(65535, (20u, Agent, (byte)47, 0u)), region: 2)
                .In(Msg.Terse(65535, two), region: 2)
                .Reduce();
            PacketRecord[] own = Packets(f).Where(p => p.Own != null).ToArray();
            Assert.That(own.Select(p => p.Own.Position), Is.EqualTo(new[] { new[] { 0f, 0f, 0f }, new[] { 0f, 0f, 0f } }), "a jump of minus 248 would be the region's width");
        }

        [Test]
        public void The_own_local_id_is_per_circuit()
        {
            byte[] mine = RegionTerse.AvatarBlock(100, new Vector3(1, 2, 3), Vector3.Zero, Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            SignatureFile f = Login()
                .In(Msg.ObjectUpdate(65535, (100u, Agent, (byte)47, 0u)), region: 1)
                .In(Msg.Terse(65535, mine), region: 2)
                .In(Msg.Terse(65535, mine), region: 1)
                .Reduce();
            PacketRecord[] p = Packets(f);
            Assert.That(p[2].Own, Is.Null, "local id 100 on the second circuit is somebody else's");
            Assert.That(p[3].Own, Is.Not.Null);
        }

        private static Packet LeavingEvent(string kind, UUID agent, UUID session)
        {
            switch (kind)
            {
                case "KillObject":
                    KillObjectPacket k = (KillObjectPacket)Packet.BuildPacket(PacketType.KillObject);
                    k.ObjectData = new[] { new KillObjectPacket.ObjectDataBlock { ID = 4242 } };
                    return k;
                case "DisableSimulator":
                    return Packet.BuildPacket(PacketType.DisableSimulator);
                case "TeleportFinish":
                    TeleportFinishPacket tf = (TeleportFinishPacket)Packet.BuildPacket(PacketType.TeleportFinish);
                    tf.Info.SeedCapability = Msg.Text("http://sim.example/cap/x");
                    return tf;
                case "CrossedRegion":
                    CrossedRegionPacket cr = (CrossedRegionPacket)Packet.BuildPacket(PacketType.CrossedRegion);
                    cr.RegionData.SeedCapability = Msg.Text("http://sim.example/cap/x");
                    return cr;
                default:
                    AgentMovementCompletePacket amc = (AgentMovementCompletePacket)Packet.BuildPacket(PacketType.AgentMovementComplete);
                    amc.AgentData.AgentID = agent;
                    amc.AgentData.SessionID = session;
                    amc.SimData.ChannelVersion = Msg.Text("channel");
                    return amc;
            }
        }

        [TestCase("KillObject")]
        [TestCase("DisableSimulator")]
        [TestCase("TeleportFinish")]
        [TestCase("CrossedRegion")]
        [TestCase("AgentMovementComplete")]
        public void A_local_id_that_was_the_owners_is_not_the_owners_after_the_owner_has_left_and_another_avatar_has_it(string kind)
        {
            // The owner is local id 4242 in a region, leaves it, and comes back: the region may give 4242 to somebody else. That avatar's terse block must not be written as the owner's own.
            byte[] mine = RegionTerse.AvatarBlock(4242, new Vector3(131.25f, 77.5f, 24.125f), new Vector3(2f, 0f, 0f), Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            byte[] someoneElse = RegionTerse.AvatarBlock(4242, new Vector3(201.5f, 33.25f, 40.75f), new Vector3(1f, 0f, 0f), Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            UUID other = UUID.Random();
            SignatureFile f = Login()
                .In(Msg.ObjectUpdate(65535, (4242u, Agent, (byte)47, 0x10u)))
                .In(Msg.Terse(65535, mine))
                .In(LeavingEvent(kind, Agent, Session))
                .In(Msg.ObjectUpdate(65535, (4242u, other, (byte)47, 0x20u)))
                .In(Msg.Terse(65535, someoneElse))
                .Reduce();
            PacketRecord[] p = Packets(f);
            Assert.That(p[2].Own, Is.Not.Null, "the owner's own block before it left");
            Assert.That(p[^1].Own, Is.Null, "somebody else's block under the same local id after it left");
            Assert.That(p[^2].Shape.Single(b => b.Name == "ObjectData").Objects.Single().Alias.Name, Is.Not.EqualTo("self"), "and the id is no longer called self");
            Assert.That(p[1].Shape.Single(b => b.Name == "ObjectData").Objects.Single().Alias.Name, Is.EqualTo("self"), "what was written for the owner stays the owner's");
            Assert.That(SignatureWriter.ToText(f), Does.Not.Contain("201.5"));
        }

        [Test]
        public void The_owner_is_learned_only_from_an_inbound_avatar_and_the_own_block_must_be_an_avatar_block_from_the_region()
        {
            byte[] block = RegionTerse.AvatarBlock(4242, new Vector3(131.25f, 77.5f, 24.125f), new Vector3(2f, 0f, 0f), Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            byte[] notAvatar = (byte[])block.Clone();
            notAvatar[5] = 0;

            // An update with the owner's id and the avatar's local id that is not an avatar (a prim with the id) does not make the owner known; the viewer sending one does not either.
            SignatureFile prim = Login().In(Msg.ObjectUpdate(65535, (4242u, Agent, (byte)9, 0u))).In(Msg.Terse(65535, block)).Reduce();
            Assert.That(Packets(prim).Select(p => p.Own), Has.All.Null, "the owner's id on a prim is not the owner's avatar");

            SignatureFile outbound = Login().Out(Msg.ObjectUpdate(65535, (4242u, Agent, (byte)47, 0u))).In(Msg.Terse(65535, block)).Reduce();
            Assert.That(Packets(outbound).Select(p => p.Own), Has.All.Null, "the region sends objects; an outbound one is nobody's say");

            SignatureFile fromViewer = Login().In(Msg.ObjectUpdate(65535, (4242u, Agent, (byte)47, 0u))).Out(Msg.Terse(65535, block)).Reduce();
            Assert.That(Packets(fromViewer).Select(p => p.Own), Has.All.Null, "a terse block going out is not the region's account of the owner");

            SignatureFile flagOff = Login().In(Msg.ObjectUpdate(65535, (4242u, Agent, (byte)47, 0u))).In(Msg.Terse(65535, notAvatar)).Reduce();
            Assert.That(Packets(flagOff).Select(p => p.Own), Has.All.Null, "a block without the avatar flag is not an avatar's");
        }

        [Test]
        public void Coarse_locations_keep_only_counts()
        {
            CoarseLocationUpdatePacket c = (CoarseLocationUpdatePacket)Packet.BuildPacket(PacketType.CoarseLocationUpdate);
            c.Location = new[] { new CoarseLocationUpdatePacket.LocationBlock { X = 17, Y = 33, Z = 9 }, new CoarseLocationUpdatePacket.LocationBlock { X = 18, Y = 34, Z = 10 } };
            c.Index = new CoarseLocationUpdatePacket.IndexBlock { You = 1, Prey = -1 };
            c.AgentData = new[] { new CoarseLocationUpdatePacket.AgentDataBlock { AgentID = UUID.Random() }, new CoarseLocationUpdatePacket.AgentDataBlock { AgentID = UUID.Random() } };
            SignatureFile f = Login().In(c).Reduce();
            PacketRecord p = Packets(f)[1];
            Assert.That(p.Shape.Single(b => b.Name == "Location").Count, Is.EqualTo(2));
            Assert.That(p.Shape.Single(b => b.Name == "AgentData").Count, Is.EqualTo(2));
            Assert.That(p.Shape.SelectMany(b => b.Fields), Is.Empty);
            Assert.That(p.Shape.SelectMany(b => b.Objects), Is.Empty);
        }

        [Test]
        public void An_avatar_animation_for_someone_else_keeps_no_ids_and_for_the_owner_keeps_names()
        {
            UUID walk = PublicConstants.AnimationIdByName("WALK");
            UUID custom = UUID.Random();
            AvatarAnimationPacket Anim(UUID who)
            {
                AvatarAnimationPacket a = (AvatarAnimationPacket)Packet.BuildPacket(PacketType.AvatarAnimation);
                a.Sender.ID = who;
                a.AnimationList = new[] { new AvatarAnimationPacket.AnimationListBlock { AnimID = walk, AnimSequenceID = 3 }, new AvatarAnimationPacket.AnimationListBlock { AnimID = custom, AnimSequenceID = 4 } };
                a.AnimationSourceList = new[] { new AvatarAnimationPacket.AnimationSourceListBlock { ObjectID = UUID.Random() }, new AvatarAnimationPacket.AnimationSourceListBlock { ObjectID = UUID.Random() } };
                a.PhysicalAvatarEventList = new AvatarAnimationPacket.PhysicalAvatarEventListBlock[0];
                return a;
            }

            SignatureFile f = Login().In(Anim(Agent)).In(Anim(UUID.Random())).Reduce();
            PacketRecord[] p = Packets(f);
            FieldShape mine = Field(p[1], "AnimationList", "AnimID");
            Assert.That(mine.Aliases.Select(a => a.Name), Is.EqualTo(new[] { "anim:WALK", "u1" }));
            Assert.That(p[1].Shape.Single(b => b.Name == "AnimationSourceList").Fields, Is.Empty);

            BlockShape theirs = p[2].Shape.Single(b => b.Name == "AnimationList");
            Assert.That(theirs.Count, Is.EqualTo(2));
            Assert.That(theirs.Fields, Is.Empty);
            Assert.That(p[2].Shape.Single(b => b.Name == "Sender").Fields.Single(x => x.Name == "ID").Aliases.Single().Name, Does.StartWith("u"));
        }

        private static AvatarAppearancePacket Appearance(UUID who)
        {
            AvatarAppearancePacket a = (AvatarAppearancePacket)Packet.BuildPacket(PacketType.AvatarAppearance);
            a.Sender.ID = who;
            a.ObjectData.TextureEntry = new byte[40];
            a.VisualParam = Enumerable.Range(0, 218).Select(i => new AvatarAppearancePacket.VisualParamBlock { ParamValue = (byte)(i % 7) }).ToArray();
            a.AppearanceData = new AvatarAppearancePacket.AppearanceDataBlock[0];
            a.AppearanceHover = new AvatarAppearancePacket.AppearanceHoverBlock[0];
            a.AttachmentBlock = new AvatarAppearancePacket.AttachmentBlockBlock[0];
            return a;
        }

        [Test]
        public void The_visual_parameters_of_another_avatar_keep_only_their_count()
        {
            // One byte per parameter: how many are set and how many differ is a fingerprint of somebody's appearance, so it is the owner's own and nobody else's.
            SignatureFile f = Login().In(Appearance(UUID.Random())).In(Appearance(Agent)).Reduce();
            PacketRecord[] p = Packets(f);
            BlockShape theirs = p[1].Shape.Single(b => b.Name == "VisualParam");
            Assert.That(theirs.Count, Is.EqualTo(218), "the length is kept");
            Assert.That(theirs.Fields, Is.Empty, "and neither the non-zero count nor the distinct count");
            Assert.That(SignatureWriter.ToText(f).Split('\n')[2], Does.Not.Contain("ParamValue"));

            BlockShape mine = p[2].Shape.Single(b => b.Name == "VisualParam");
            Assert.That(mine.Fields.Single(x => x.Name == "ParamValue").Distinct, Is.EqualTo(7));
        }

        [Test]
        public void Kill_object_aliases_the_local_ids_and_never_shows_one()
        {
            KillObjectPacket k = (KillObjectPacket)Packet.BuildPacket(PacketType.KillObject);
            k.ObjectData = new[] { new KillObjectPacket.ObjectDataBlock { ID = 4242 }, new KillObjectPacket.ObjectDataBlock { ID = 9999 } };
            SignatureFile f = Login().In(Msg.ObjectUpdate(65535, (4242u, Agent, (byte)47, 0u))).In(k).Reduce();
            BlockShape b = Packets(f)[2].Shape.Single(x => x.Name == "ObjectData");
            Assert.That(b.Objects.Select(o => o.Alias.Name), Is.EqualTo(new[] { "self", "o1" }));
            Assert.That(SignatureWriter.ToText(f), Does.Not.Contain("9999"));
        }

        [Test]
        public void Region_ids_and_handles_are_region_aliases()
        {
            SignatureFile f = Login().In(Msg.ObjectUpdate(65535)).Reduce();
            FieldShape handle = Field(Packets(f)[1], "RegionData", "RegionHandle");
            Assert.That(handle.Kind, Is.EqualTo(FieldKind.Alias));
            Assert.That(handle.Aliases.Single().Name, Is.EqualTo("region-1"));
            Assert.That(SignatureWriter.ToText(f), Does.Not.Contain("1099511628032"));
        }

        [Test]
        public void A_marker_on_the_marker_channel_is_kept_and_nothing_else_is()
        {
            SignatureFile f = Login()
                .Out(Msg.Chat(Agent, Session, "mark walk-start", 7041))
                .Out(Msg.Chat(Agent, Session, "mark on-zero", 0))
                .Out(Msg.Chat(Agent, Session, "mark on-other", 7042))
                .Out(Msg.Chat(Agent, Session, "mark Bad-Case", 7041))
                .Out(Msg.Chat(Agent, Session, "mark two words", 7041))
                .Out(Msg.Chat(Agent, Session, "mark " + new string('a', 33), 7041))
                .Out(Msg.Chat(Agent, Session, "hello there", 7041))
                .Out(Msg.Chat(Agent, Session, "mark end-1", 7041))
                .Reduce();
            Assert.That(f.Records.OfType<MarkerRecord>().Select(m => m.Name), Is.EqualTo(new[] { "walk-start", "end-1" }));
            string text = SignatureWriter.ToText(f);
            Assert.That(text, Does.Contain("walk-start"));
            foreach (string absent in new[] { "on-zero", "on-other", "Bad-Case", "two words", "hello", new string('a', 33) })
                Assert.That(text, Does.Not.Contain(absent), absent);
        }

        [Test]
        public void A_marker_follows_its_packet_in_the_records_and_a_marker_without_a_trailing_nul_still_counts()
        {
            ChatFromViewerPacket c = Msg.Chat(Agent, Session, "mark x", 7041);
            c.ChatData.Message = System.Text.Encoding.ASCII.GetBytes("mark no-nul");
            SignatureFile f = Login().Out(c).Reduce();
            Assert.That(f.Records[^2], Is.InstanceOf<PacketRecord>());
            Assert.That(f.Records[^1], Is.InstanceOf<MarkerRecord>());
            Assert.That(((MarkerRecord)f.Records[^1]).Name, Is.EqualTo("no-nul"));
            Assert.That(f.Records[^1].T, Is.EqualTo(f.Records[^2].T));
        }

        [Test]
        public void A_viewer_packet_limit_stops_the_records_and_says_so()
        {
            SessionBuilder s = new SessionBuilder();
            for (int i = 0; i < 10; i++)
                s.Out(Msg.AgentUpdate(Agent, Session)).Advance(100);
            SignatureFile f = s.Reduce(o => o.MaxPackets = 4);
            Assert.That(Packets(f), Has.Length.EqualTo(4));
            Assert.That(f.Header.OverLimit, Is.EqualTo(6));
        }

        [Test]
        public void A_flood_of_distinct_ids_cannot_grow_the_alias_table_past_its_limit()
        {
            SessionBuilder s = new SessionBuilder();
            for (int i = 0; i < 20; i++)
            {
                ChatFromSimulatorPacket c = (ChatFromSimulatorPacket)Packet.BuildPacket(PacketType.ChatFromSimulator);
                c.ChatData.SourceID = UUID.Random();
                c.ChatData.OwnerID = UUID.Random();
                c.ChatData.FromName = new byte[0];
                c.ChatData.Message = new byte[0];
                s.In(c);
            }
            SignatureFile f = s.Reduce(o => o.MaxAliasSlots = 5);
            string text = SignatureWriter.ToText(f);
            Assert.That(text, Does.Contain("\"u0\""), "past the limit every new id shares one alias");
            Assert.That(text, Does.Not.Contain("\"u6\""));
        }

        [Test]
        public void An_empty_capture_gives_a_header_and_no_records()
        {
            SignatureFile f = new SessionBuilder().Reduce();
            Assert.That(f.Records, Is.Empty);
            Assert.That(f.Header.Packets, Is.Zero);
            Assert.That(f.Header.Date, Is.EqualTo("unknown"));
        }
    }
}
