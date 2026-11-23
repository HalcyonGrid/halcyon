using System.Linq;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// Own positions have one origin per stay on a circuit, never one for the run (the second review's E1, E3): a run that crosses a border shows no jump of about the region width, nothing from which the
    /// login spot or the region's size can be read, and a teleport shows no landing point minus the first sample. A stream that changes circuit says so with an origin record.
    /// </summary>
    [TestFixture]
    public class OwnOriginTests
    {
        private static readonly UUID Agent = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID Session = new UUID("66666666-7777-8888-9999-aaaaaaaaaaaa");

        private static byte[] Block(uint local, float x, float y, float z, float speed = 0f)
        {
            return RegionTerse.AvatarBlock(local, new Vector3(x, y, z), new Vector3(speed, 0f, 0f), Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
        }

        private static SessionBuilder Login()
        {
            return new SessionBuilder().Out(Msg.UseCircuitCode(0xC0DE1234, Session, Agent), reliable: true).Advance(1000);
        }

        private static AgentMovementCompletePacket Arrival()
        {
            AgentMovementCompletePacket amc = (AgentMovementCompletePacket)Packet.BuildPacket(PacketType.AgentMovementComplete);
            amc.AgentData.AgentID = Agent;
            amc.AgentData.SessionID = Session;
            amc.SimData.ChannelVersion = Msg.Text("channel");
            return amc;
        }

        private static SessionBuilder WalkAcrossTheEastBorder()
        {
            // Logs in at x 200 of the first region, walks east to its edge, and arrives at x 1 of the neighbour (local ids differ, as regions give them).
            return Login()
                .In(Msg.ObjectUpdate(65535, (10u, Agent, (byte)47, 0u)), region: 1)
                .In(Msg.Terse(65535, Block(10, 200f, 100f, 25f, 3f)), region: 1)
                .In(Msg.Terse(65535, Block(10, 230f, 100f, 25f, 3f)), region: 1)
                .In(Msg.Terse(65535, Block(10, 255.5f, 100f, 25f, 3f)), region: 1)
                .In(Arrival(), region: 2)
                .In(Msg.ObjectUpdate(65535, (20u, Agent, (byte)47, 0u)), region: 2)
                .In(Msg.Terse(65535, Block(20, 0.5f, 100f, 25f, 3f)), region: 2)
                .In(Msg.Terse(65535, Block(20, 3.5f, 100f, 25f, 3f)), region: 2);
        }

        [Test]
        public void A_border_crossing_shows_no_jump_of_the_regions_width_and_nothing_to_read_the_login_spot_from()
        {
            SignatureFile f = WalkAcrossTheEastBorder().Reduce();
            PacketRecord[] own = ReducerTests.Packets(f).Where(p => p.Own != null).ToArray();
            Assert.That(own.Select(p => p.Circuit), Is.EqualTo(new[] { 1, 1, 1, 2, 2 }));
            Assert.That(own.Select(p => p.Own.Position[0]), Is.EqualTo(new[] { 0f, 30f, 55.5f, 0f, 3f }), "each circuit's first own sample is the origin of that circuit");
            Assert.That(own.Select(p => p.Own.Position[0]), Has.All.GreaterThanOrEqualTo(0f), "no value of about minus the region width");
            string text = SignatureWriter.ToText(f);
            foreach (string absolute in new[] { "200", "230", "255.5", "-254", "-255", "0.5", "3.5" })
                Assert.That(text, Does.Not.Contain("\"pos\":[" + absolute), absolute);
        }

        [Test]
        public void A_teleport_to_another_region_shows_no_landing_point_minus_the_first_sample()
        {
            // The viewer is teleported (TeleportFinish travels on the event queue: it is never in a UDP capture); the new region's circuit starts with an arrival and the owner's full update.
            SignatureFile f = Login()
                .In(Msg.ObjectUpdate(65535, (10u, Agent, (byte)47, 0u)), region: 1)
                .In(Msg.Terse(65535, Block(10, 131.25f, 77.5f, 24.125f)), region: 1)
                .In(Arrival(), region: 2)
                .In(Msg.ObjectUpdate(65535, (20u, Agent, (byte)47, 0u)), region: 2)
                .In(Msg.Terse(65535, Block(20, 30f, 40f, 1500f)), region: 2)
                .In(Msg.Terse(65535, Block(20, 31f, 40f, 1500f)), region: 2)
                .Reduce();
            PacketRecord[] own = ReducerTests.Packets(f).Where(p => p.Own != null).ToArray();
            Assert.That(own.Select(p => p.Own.Position), Is.EqualTo(new[] { new[] { 0f, 0f, 0f }, new[] { 0f, 0f, 0f }, new[] { 1f, 0f, 0f } }));
            string text = SignatureWriter.ToText(f);
            foreach (string landing in new[] { "-101", "-37", "1475", "1500", "30", "131.25" })
                Assert.That(text, Does.Not.Contain("\"pos\":[" + landing), landing);
        }

        [Test]
        public void A_local_teleport_starts_a_new_origin_in_the_same_circuit()
        {
            TeleportLocalPacket local = (TeleportLocalPacket)Packet.BuildPacket(PacketType.TeleportLocal);
            SignatureFile f = Login()
                .In(Msg.ObjectUpdate(65535, (10u, Agent, (byte)47, 0u)))
                .In(Msg.Terse(65535, Block(10, 131.25f, 77.5f, 24.125f)))
                .In(Msg.Terse(65535, Block(10, 133.25f, 77.5f, 24.125f)))
                .In(local)
                .In(Msg.Terse(65535, Block(10, 20f, 30f, 40f)))
                .In(Msg.Terse(65535, Block(10, 22f, 30f, 40f)))
                .Reduce();
            PacketRecord[] own = ReducerTests.Packets(f).Where(p => p.Own != null).ToArray();
            Assert.That(own.Select(p => p.Own.Position[0]), Is.EqualTo(new[] { 0f, 2f, 0f, 2f }), "the landing is not written as a distance from where the run began");
        }

        [Test]
        public void A_repeated_full_update_of_the_owner_does_not_start_a_new_origin()
        {
            SignatureFile f = Login()
                .In(Msg.ObjectUpdate(65535, (10u, Agent, (byte)47, 0u)))
                .In(Msg.Terse(65535, Block(10, 100f, 50f, 25f)))
                .In(Msg.ObjectUpdate(65535, (10u, Agent, (byte)47, 0u)))
                .In(Msg.Terse(65535, Block(10, 104f, 50f, 25f)))
                .Reduce();
            Assert.That(ReducerTests.Packets(f).Where(p => p.Own != null).Select(p => p.Own.Position[0]), Is.EqualTo(new[] { 0f, 4f }));
        }

        [Test]
        public void After_the_owner_arrives_on_another_circuit_the_old_circuits_local_id_is_nobodys_own()
        {
            // E3: self is local 7 on circuit 1; the owner arrives on circuit 2; circuit 1 later sends an avatar with local 7 (somebody else). Nothing of that avatar is written as own.
            SignatureFile f = Login()
                .In(Msg.ObjectUpdate(65535, (7u, Agent, (byte)47, 0u)), region: 1)
                .In(Msg.Terse(65535, Block(7, 100f, 50f, 25f)), region: 1)
                .In(Arrival(), region: 2)
                .In(Msg.ObjectUpdate(65535, (20u, Agent, (byte)47, 0u)), region: 2)
                .In(Msg.Terse(65535, Block(20, 5f, 5f, 25f)), region: 2)
                .In(Msg.Terse(65535, Block(7, 222.5f, 33.25f, 41.75f, 1f)), region: 1)
                .Reduce();
            PacketRecord[] p = ReducerTests.Packets(f);
            Assert.That(p[^1].Circuit, Is.EqualTo(1));
            Assert.That(p[^1].Own, Is.Null, "somebody else's block under the old circuit's local id");
            Assert.That(p[^1].Shape.Single(b => b.Name == "ObjectData").Objects.Single().Alias.Name, Is.Not.EqualTo("self"));
            Assert.That(SignatureWriter.ToText(f), Does.Not.Contain("222.5"));
        }

        [Test]
        public void The_stream_says_where_the_circuit_that_carries_own_changes_and_where_an_origin_begins()
        {
            SignatureFile f = WalkAcrossTheEastBorder().Reduce();
            string[] kinds = f.Records.Select(r => r is OwnOriginRecord o ? "origin" + o.Circuit : r is PacketRecord p && p.Own != null ? "own" + p.Circuit : null).Where(x => x != null).ToArray();
            Assert.That(kinds, Is.EqualTo(new[] { "origin1", "own1", "own1", "own1", "origin2", "own2", "own2" }));

            // The marker goes just before the packet that starts the origin, at its time.
            int at = f.Records.FindIndex(r => r is OwnOriginRecord o && o.Circuit == 2);
            Assert.That(f.Records[at + 1], Is.InstanceOf<PacketRecord>());
            Assert.That(f.Records[at].T, Is.EqualTo(f.Records[at + 1].T));

            string text = SignatureWriter.ToText(f);
            Assert.That(text.Split('\n').Count(l => l.Contains("\"k\":\"ownorigin\"")), Is.EqualTo(2));
            Assert.That(text, Does.Contain("\"positions\":\"relative-per-circuit\""));
            SignatureFile back = SignatureReader.Read(new System.IO.StringReader(text));
            Assert.That(back.Records.OfType<OwnOriginRecord>().Select(o => o.Circuit), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(SignatureWriter.ToText(back), Is.EqualTo(text), "the marker survives a round trip");
        }

        [Test]
        public void The_streaming_reducer_writes_the_same_markers_as_the_one_in_memory()
        {
            byte[] capture = WalkAcrossTheEastBorder().ToPcapng();
            System.IO.StringWriter streamed = new System.IO.StringWriter();
            Reducer.ReduceTo(new System.IO.MemoryStream(capture), new ReduceOptions { Scenario = "walk-wall", Grid = "halcyon", Run = 1, HalcyonCommit = "abc1234" }, streamed);
            string inMemory = SignatureWriter.ToText(Reducer.Reduce(new System.IO.MemoryStream(capture), new ReduceOptions { Scenario = "walk-wall", Grid = "halcyon", Run = 1, HalcyonCommit = "abc1234" }));
            Assert.That(streamed.ToString(), Is.EqualTo(inMemory));
        }

        [Test]
        public void The_reader_refuses_a_signature_of_another_schema_and_show_says_so()
        {
            string text = SignatureWriter.ToText(WalkAcrossTheEastBorder().Reduce());
            string older = text.Replace("\"schema\":3", "\"schema\":2");
            SignatureFile file = SignatureReader.Read(new System.IO.StringReader(older));
            Assert.That(file.UnsupportedSchema, Is.EqualTo(2));
            Assert.That(file.Records, Is.Empty, "a file of another schema is not half read");

            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wire-schema-" + System.IO.Path.GetRandomFileName());
            System.IO.File.WriteAllText(path, older);
            try
            {
                System.IO.StringWriter o = new System.IO.StringWriter();
                System.IO.StringWriter e = new System.IO.StringWriter();
                int code = Program.Run(new[] { "show", path }, o, e);
                Assert.That(code, Is.EqualTo(1));
                Assert.That(e.ToString(), Does.Contain("schema 2").And.Contain("schema 3"));
                Assert.That(o.ToString(), Is.Empty);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        [Test]
        public void Show_measures_a_distance_inside_one_origin_and_never_across_two()
        {
            SignatureFile f = WalkAcrossTheEastBorder().Reduce();
            string report = Halcyon.WireCompare.Show.ShowReport.Render(f);
            Assert.That(report, Does.Contain("comparable only within one circuit index"));
            Assert.That(report, Does.Contain("in 2 origin(s)"));
            Assert.That(report, Does.Contain("origin 1 (circuit 1): 3 updates, furthest horizontal distance from its first own position 55.5 m"));
            Assert.That(report, Does.Contain("origin 2 (circuit 2): 2 updates, furthest horizontal distance from its first own position 3.0 m"));
        }

        [Test]
        public void After_the_owner_is_learned_on_another_circuit_the_old_circuits_local_id_is_forgotten_even_without_an_arrival()
        {
            // The grid may send the owner's full update on the new circuit before (or without) an AgentMovementComplete.
            SignatureFile f = Login()
                .In(Msg.ObjectUpdate(65535, (7u, Agent, (byte)47, 0u)), region: 1)
                .In(Msg.Terse(65535, Block(7, 100f, 50f, 25f)), region: 1)
                .In(Msg.ObjectUpdate(65535, (20u, Agent, (byte)47, 0u)), region: 2)
                .In(Msg.Terse(65535, Block(7, 222.5f, 33.25f, 41.75f, 1f)), region: 1)
                .Reduce();
            PacketRecord[] p = ReducerTests.Packets(f);
            Assert.That(p[^1].Own, Is.Null);
            Assert.That(p.Count(x => x.Own != null), Is.EqualTo(1), "only the first sample, before the owner was learned elsewhere");
        }
    }
}
