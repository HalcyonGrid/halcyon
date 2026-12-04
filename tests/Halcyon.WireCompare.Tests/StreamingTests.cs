using System;
using System.IO;
using System.Linq;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The signature is written as it is produced, not held in memory and written at the end (the review: about 4 KB of objects per AgentUpdate and 9 KB per ObjectUpdate, so the default packet
    /// limit meant gigabytes). A large synthetic capture is reduced by the tool as a process whose managed heap is capped, and the same capture reduced in memory and written at the end gives the same bytes.
    /// </summary>
    [TestFixture]
    public class StreamingTests
    {
        private static readonly UUID Agent = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID Session = new UUID("66666666-7777-8888-9999-aaaaaaaaaaaa");

        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "wire-compare-" + Path.GetRandomFileName());
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_dir, true);
        }

        private static SessionBuilder Session_(int packets)
        {
            SessionBuilder s = new SessionBuilder().Out(Msg.UseCircuitCode(1, Session, Agent), reliable: true);
            AgentUpdatePacket update = Msg.AgentUpdate(Agent, Session, 3);
            ObjectUpdatePacket objects = Msg.ObjectUpdate(65535, (4242u, Agent, (byte)47, 0x10u), (5151u, UUID.Random(), (byte)47, 0x20u), (6000u, UUID.Random(), (byte)9, 0x30u));
            for (int i = 0; i < packets; i++)
            {
                s.Advance(22_000);
                if (i % 5 == 4)
                    s.In(objects, sequence: (uint)(i + 10));
                else
                    s.Out(update, sequence: (uint)(i + 10));
            }

            return s;
        }

        [Test]
        public void A_large_capture_is_reduced_by_the_tool_within_a_capped_heap_and_the_signature_is_all_there()
        {
            const int Packets = 60_000;
            string capture = Path.Combine(_dir, "big.pcapng");
            File.WriteAllBytes(capture, Session_(Packets).ToPcapng());
            string output = Path.Combine(_dir, "big.jsonl");

            string dll = typeof(Program).Assembly.Location;
            // The dotnet that runs the tool: under dotnet test on Windows this process is testhost.exe, which cannot (ChildProcess.DotnetHost).
            string host = Halcyon.IntegrationTests.ChildProcess.DotnetHost();
            if (!File.Exists(dll) || !File.Exists(host))
                Assert.Ignore("the tool cannot be started as a process from here");

            System.Diagnostics.ProcessStartInfo start = new System.Diagnostics.ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            // The managed heap of the tool is capped at 64 MiB. 60000 packets held as records take about 4 KB each: a tool that holds the signature before writing it cannot finish inside the cap.
            start.Environment["DOTNET_GCHeapHardLimit"] = "0x4000000";
            foreach (string a in new[] { dll, "reduce", capture, "--scenario", "big", "--grid", "halcyon", "--run", "1", "--halcyon-commit", "abc1234", "-o", output })
                start.ArgumentList.Add(a);
            using System.Diagnostics.Process p = System.Diagnostics.Process.Start(start);
            System.Threading.Tasks.Task<string> error = p.StandardError.ReadToEndAsync();
            string text = p.StandardOutput.ReadToEnd();
            Assert.That(p.WaitForExit(240_000), Is.True);
            Assert.That(p.ExitCode, Is.Zero, "the tool ran out of memory or failed: " + error.Result);
            Assert.That(text, Does.Contain(Packets + 1 + " packets"));

            string[] lines = File.ReadLines(output).Take(3).ToArray();
            Assert.That(lines[0], Does.StartWith("{\"k\":\"header\""));
            Assert.That(File.ReadLines(output).Count(), Is.EqualTo(Packets + 2), "the header and every packet, written");
            TestContext.Out.WriteLine("signature bytes per packet: " + new FileInfo(output).Length / (Packets + 1));
        }

        private static string Streamed(byte[] pcapng, ReduceOptions options, bool seekable = true)
        {
            StringWriter w = new StringWriter();
            Stream input = seekable ? new MemoryStream(pcapng) : new NonSeekable(new MemoryStream(pcapng));
            Reducer.ReduceTo(input, options, w);
            return w.ToString();
        }

        private sealed class NonSeekable : Stream
        {
            private readonly Stream _inner;

            public NonSeekable(Stream inner)
            {
                _inner = inner;
            }

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                return _inner.Read(buffer, offset, count);
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                throw new NotSupportedException();
            }

            public override void SetLength(long value)
            {
                throw new NotSupportedException();
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException();
            }
        }

        [Test]
        public void Streaming_writes_the_same_bytes_as_holding_the_whole_signature()
        {
            // The owner's own block comes before the update that announces him, so the alias of that local id is "self" only once the whole capture has been read: a single streaming pass would have
            // written it as an ordinal. Markers, a neighbour circuit and an undecodable packet are in it too.
            byte[] mine = RegionTerse.AvatarBlock(4242, new Vector3(131.25f, 77.5f, 24.125f), new Vector3(2f, 0f, 0f), Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            byte[] session = new SessionBuilder()
                .Out(Msg.UseCircuitCode(1, Session, Agent), reliable: true)
                .In(Msg.Terse(65535, mine))
                .In(Msg.ObjectUpdate(65535, (4242u, Agent, (byte)47, 0x10u), (5151u, UUID.Random(), (byte)47, 0x20u)))
                .Out(Msg.Chat(Agent, Session, "mark one", 7041))
                .In(Msg.ObjectUpdate(65535, (9u, UUID.Random(), (byte)9, 0u)), region: 2)
                .RawIn(new byte[] { 0, 0, 0, 0, 1, 0, 0xC8, 1 })
                .In(Msg.Terse(65535, mine))
                .ToPcapng();
            ReduceOptions options = new ReduceOptions { Scenario = "s", Grid = "halcyon", Run = 1, HalcyonCommit = "abc1234" };
            string whole = SignatureWriter.ToText(Reducer.Reduce(new MemoryStream(session), options));
            Assert.That(whole, Does.Contain("\"a\":\"self\""));
            Assert.That(Streamed(session, options), Is.EqualTo(whole));
            Assert.That(Streamed(session, options, seekable: false), Is.EqualTo(whole), "a stream that cannot be read twice is reduced in memory, with the same result");

            CanaryCapture canary = new CanaryCapture();
            ReduceOptions canaryOptions = new ReduceOptions { Scenario = "canary", Grid = "halcyon", Run = 1, HalcyonCommit = "abc1234" };
            Assert.That(Streamed(canary.Bytes, canaryOptions), Is.EqualTo(SignatureWriter.ToText(Reducer.Reduce(new MemoryStream(canary.Bytes), canaryOptions))));
        }

        [Test]
        public void An_empty_capture_streams_a_header_alone()
        {
            string text = Streamed(new SessionBuilder().ToPcapng(), new ReduceOptions { Scenario = "s", Grid = "g", Run = 1 });
            Assert.That(text.TrimEnd('\n').Split('\n'), Has.Length.EqualTo(1));
            Assert.That(text, Does.StartWith("{\"k\":\"header\""));
        }

        [Test]
        public void A_second_read_that_does_not_match_the_first_is_refused()
        {
            AliasTable first = new AliasTable(100);
            first.Alias(UUID.Random());
            first.Resolve();
            AliasTable second = new AliasTable(100);
            second.AdoptNames(first);
            second.Alias(UUID.Random());
            Assert.That(second.SameShapeAs(first), Is.True);
            Assert.Throws<CaptureChangedException>(() => second.Alias(UUID.Random()), "a slot the first read never made");
            Assert.Throws<CaptureChangedException>(() =>
            {
                AliasTable other = new AliasTable(100);
                other.AdoptNames(first);
                other.LocalAlias(1, 5);
            }, "a slot of another kind");
        }
    }
}
