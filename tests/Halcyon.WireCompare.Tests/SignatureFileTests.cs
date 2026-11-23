using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Halcyon.WireCompare.Show;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The signature file: its lines, the round trip, the closed-schema check the writer makes on every string, and <c>show</c>.</summary>
    [TestFixture]
    public class SignatureFileTests
    {
        private static readonly UUID Agent = UUID.Random();
        private static readonly UUID Session = UUID.Random();

        private static SignatureFile Sample()
        {
            byte[] mine = RegionTerse.AvatarBlock(4242, new Vector3(131.25f, 77.5f, 24.125f), new Vector3(2f, 0f, 0f), Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            return new SessionBuilder()
                .Out(Msg.UseCircuitCode(0xC0DE1234, Session, Agent), reliable: true)
                .Advance(10_000)
                .In(Msg.ObjectUpdate(65535, (4242u, Agent, (byte)47, 0x10u)))
                .Advance(10_000)
                .Out(Msg.Chat(Agent, Session, "mark walk-start", 7041), reliable: true)
                .Advance(10_000)
                .In(Msg.Terse(65535, mine))
                .Advance(40_000)
                .In(Msg.Terse(65535, mine), reliable: true)
                .Advance(5_000)
                .Out(Msg.AgentUpdate(Agent, Session, 1), acks: new uint[] { 1 })
                .Reduce(o => o.Viewer = "Firestorm-private 7.3.0");
        }

        [Test]
        public void The_file_is_json_lines_with_the_header_first()
        {
            string text = SignatureWriter.ToText(Sample());
            string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.That(lines.Length, Is.EqualTo(1 + 6 + 1 + 1), "header, six packets, one marker and the record that says the own positions start an origin");
            foreach (string line in lines)
                Assert.DoesNotThrow(() => JsonDocument.Parse(line).Dispose(), line);
            using JsonDocument header = JsonDocument.Parse(lines[0]);
            Assert.That(header.RootElement.GetProperty("k").GetString(), Is.EqualTo("header"));
            Assert.That(header.RootElement.GetProperty("schema").GetInt32(), Is.EqualTo(3));
            Assert.That(header.RootElement.GetProperty("scenario").GetString(), Is.EqualTo("walk-wall"));
            using JsonDocument first = JsonDocument.Parse(lines[1]);
            Assert.That(first.RootElement.GetProperty("k").GetString(), Is.EqualTo("pkt"));
            Assert.That(first.RootElement.GetProperty("name").GetString(), Is.EqualTo("UseCircuitCode"));
            Assert.That(first.RootElement.GetProperty("dir").GetString(), Is.EqualTo("out"));
            Assert.That(first.RootElement.GetProperty("t").GetInt64(), Is.EqualTo(0));
            Assert.That(lines.Count(l => l.Contains("\"k\":\"mark\"")), Is.EqualTo(1));
        }

        [Test]
        public void A_signature_reads_back_as_written()
        {
            SignatureFile original = Sample();
            string text = SignatureWriter.ToText(original);
            SignatureFile back = SignatureReader.Read(new StringReader(text));
            Assert.That(back.Header.Scenario, Is.EqualTo(original.Header.Scenario));
            Assert.That(back.Header.Packets, Is.EqualTo(original.Header.Packets));
            Assert.That(back.Header.Viewer, Is.EqualTo("Firestorm-private 7.3.0"));
            Assert.That(back.Records, Has.Count.EqualTo(original.Records.Count));
            PacketRecord[] a = ReducerTests.Packets(original);
            PacketRecord[] b = ReducerTests.Packets(back);
            for (int i = 0; i < a.Length; i++)
            {
                Assert.That(b[i].Name, Is.EqualTo(a[i].Name));
                Assert.That(b[i].T, Is.EqualTo(a[i].T));
                Assert.That(b[i].Sequence, Is.EqualTo(a[i].Sequence));
                Assert.That(b[i].Size, Is.EqualTo(a[i].Size));
                Assert.That(b[i].Acked, Is.EqualTo(a[i].Acked));
                Assert.That(b[i].Shape.Count, Is.EqualTo(a[i].Shape.Count));
                Assert.That(b[i].Own?.Position, Is.EqualTo(a[i].Own?.Position));
            }
            Assert.That(SignatureWriter.ToText(back), Is.EqualTo(text), "writing what was read gives the same bytes");
        }

        [Test]
        public void The_start_time_is_kept_for_the_driver_records_and_is_never_written()
        {
            SignatureFile f = Sample();
            Assert.That(f.StartMicros, Is.EqualTo(1_700_000_000_000_000L));
            string text = SignatureWriter.ToText(f);
            Assert.That(text, Does.Not.Contain("1700000000"));
            Assert.That(text, Does.Contain("\"date\":\"2023-11-14\""));
        }

        [Test]
        public void The_reader_tolerates_garbage_lines_and_unknown_fields()
        {
            SignatureFile back = SignatureReader.Read(new StringReader("not json\n{\"k\":\"header\",\"schema\":1,\"scenario\":\"a\",\"grid\":\"b\",\"run\":1,\"extra\":5}\n{\"k\":\"nonsense\"}\n"));
            Assert.That(back.Header.Scenario, Is.EqualTo("a"));
            Assert.That(back.Records, Is.Empty);
        }

        [Test]
        public void A_hostile_signature_cannot_put_text_on_the_terminal_or_into_a_report()
        {
            string header = "{\"k\":\"header\",\"schema\":3,\"scenario\":\"s\",\"grid\":\"g\",\"run\":1,\"tool\":\"halcyon-wire\",\"viewer\":\"unknown\",\"halcyon\":\"none\",\"date\":\"2026-11-22\"}";
            string good = "{\"k\":\"pkt\",\"t\":5,\"dir\":\"in\",\"circ\":1,\"seq\":1,\"rel\":false,\"res\":false,\"zc\":false,\"acks\":0,\"size\":10,\"name\":\"AgentUpdate\",\"acked\":[],\"shape\":{}}";
            string[] hostile =
            {
                "{\"k\":\"pkt\",\"t\":1,\"dir\":\"in\",\"circ\":1,\"seq\":1,\"name\":\"\\u001b[31mRED\"}",
                "{\"k\":\"pkt\",\"t\":1,\"dir\":\"sideways\",\"circ\":1,\"seq\":1,\"name\":\"AgentUpdate\"}",
                "{\"k\":\"pkt\",\"t\":1,\"dir\":\"in\",\"circ\":1,\"seq\":1,\"name\":\"AgentUpdate\",\"shape\":{\"Alice Resident\":{\"n\":1}}}",
                "{\"k\":\"pkt\",\"t\":1,\"dir\":\"in\",\"circ\":1,\"seq\":1,\"name\":\"AgentUpdate\",\"shape\":{\"AgentData\":{\"n\":1,\"f\":{\"AgentID\":{\"set\":1,\"d\":1,\"a\":[\"11111111-2222-3333-4444-555555555555\"]}}}}}",
                "{\"k\":\"mark\",\"t\":1,\"name\":\"Alice Resident\"}",
            };
            SignatureFile read = SignatureReader.Read(new StringReader(header + "\n" + string.Join("\n", hostile) + "\n" + good + "\n"));
            Assert.That(read.Header.Scenario, Is.EqualTo("s"));
            Assert.That(read.Records, Has.Count.EqualTo(1), "only the line inside the schema was read");
            Assert.That(ShowReport.Render(read).Any(c => c < 32 && c != (char)10 && c != (char)13), Is.False, "no control character reaches the terminal");

            SignatureFile evilHeader = SignatureReader.Read(new StringReader("{\"k\":\"header\",\"schema\":1,\"scenario\":\"\\u001b]0;pwned\\u0007\",\"grid\":\"g\",\"run\":1}\n"));
            Assert.That(evilHeader.Header.Scenario, Is.Null, "a header outside the schema is not read");
        }

        [Test]
        public void The_writer_refuses_a_string_that_does_not_fit_its_slot()
        {
            SignatureFile Template() => new SignatureFile { Header = { Scenario = "s", Grid = "g", Run = 1, Tool = "halcyon-wire", Date = "2026-11-22" } };

            SignatureFile f = Template();
            f.Records.Add(new MarkerRecord { Name = "Alice Resident" });
            Assert.Throws<InvalidOperationException>(() => SignatureWriter.ToText(f));

            f = Template();
            f.Header.Scenario = "../../etc";
            Assert.Throws<InvalidOperationException>(() => SignatureWriter.ToText(f));

            f = Template();
            f.Header.HalcyonCommit = "not a commit";
            Assert.Throws<InvalidOperationException>(() => SignatureWriter.ToText(f));

            f = Template();
            f.Header.Date = "2026-11-22T10:11:12Z";
            Assert.Throws<InvalidOperationException>(() => SignatureWriter.ToText(f));

            f = Template();
            PacketRecord p = new PacketRecord { Name = "AgentUpdate", Dir = "in", Circuit = 1 };
            p.Name = "Chat: hello world";
            f.Records.Add(p);
            Assert.Throws<InvalidOperationException>(() => SignatureWriter.ToText(f));

            f = Template();
            p = new PacketRecord { Name = "AgentUpdate", Dir = "in", Circuit = 1 };
            BlockShape block = new BlockShape { Name = "AgentData", Count = 1 };
            FieldShape field = new FieldShape { Name = "AgentID", Kind = FieldKind.Alias, Set = 1, Distinct = 1 };
            field.Aliases.Add(new AliasRef { Name = "11111111-2222-3333-4444-555555555555" });
            block.Fields.Add(field);
            p.Shape.Add(block);
            f.Records.Add(p);
            Assert.Throws<InvalidOperationException>(() => SignatureWriter.ToText(f));

            field.Aliases[0].Name = "u7";
            Assert.DoesNotThrow(() => SignatureWriter.ToText(f));

            field.Name = "Some Field";
            Assert.Throws<InvalidOperationException>(() => SignatureWriter.ToText(f));
        }

        [Test]
        public void The_writer_accepts_every_alias_and_constant_the_reducer_makes()
        {
            foreach (string alias in new[] { "self", "session", "secure-session", "region-3", "u12", "o4", "u0", "null", "anim:WALK", "anim:SIT_GROUND_CONSTRAINED", "tex:plywood" })
                Assert.That(SignatureWriter.IsAlias(alias), Is.True, alias);
            foreach (string bad in new[] { "", "Alice", "u", "u-1", "anim:", "anim:walk", "self ", "a b", new string('u', 90) })
                Assert.That(SignatureWriter.IsAlias(bad), Is.False, bad);
        }

        [Test]
        public void Show_summarises_a_run_without_any_endpoint_or_id()
        {
            SignatureFile f = Sample();
            string show = ShowReport.Render(f);
            Assert.That(show, Does.Contain("walk-wall"));
            Assert.That(show, Does.Contain("halcyon"));
            Assert.That(show, Does.Contain("Firestorm-private 7.3.0"));
            Assert.That(show, Does.Contain("ImprovedTerseObjectUpdate"));
            Assert.That(show, Does.Contain("AgentUpdate"));
            Assert.That(show, Does.Contain("walk-start"));
            Assert.That(show, Does.Contain("own terse updates: 2"));
            Assert.That(show, Does.Not.Contain(SessionBuilder.ViewerAddress));
            Assert.That(show, Does.Not.Contain(SessionBuilder.RegionOne));
            Assert.That(show, Does.Not.Contain("13000"));
            Assert.That(show, Does.Not.Contain(Agent.ToString()));
        }

        [Test]
        public void Show_gives_the_message_table_by_direction_and_the_phases()
        {
            string show = ShowReport.Render(Sample());
            StringAssert.Contains("phase start", show);
            StringAssert.Contains("phase walk-start", show);
            // The two terse updates arrive 40 ms apart.
            StringAssert.Contains("interval ms: mean 40.0", show);
            StringAssert.Contains("reliable", show);
        }
    }
}
