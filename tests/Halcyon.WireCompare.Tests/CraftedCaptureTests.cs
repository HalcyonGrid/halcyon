using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.WireCompare.Capture;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>A capture file is untrusted input (the review's last question: an unbounded read of a crafted capture). Damaged and hostile files must end in counts, never in an exception or a large allocation.</summary>
    [TestFixture]
    public class CraftedCaptureTests
    {
        private static byte[] ValidCapture()
        {
            UUID agent = UUID.Random();
            UUID session = UUID.Random();
            byte[] mine = RegionTerse.AvatarBlock(7, new Vector3(1, 2, 3), new Vector3(1, 0, 0), Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            return new SessionBuilder()
                .Out(Msg.UseCircuitCode(1, session, agent), reliable: true)
                .In(Msg.ObjectUpdate(65535, (7u, agent, (byte)47, 0u)))
                .In(Msg.Terse(65535, mine), zerocoded: true)
                .Out(Msg.Chat(agent, session, "mark a", 7041))
                .Out(Msg.AgentUpdate(agent, session), acks: new uint[] { 1, 2, 3 })
                .ToPcapng();
        }

        [Test]
        public void Random_damage_to_a_valid_capture_never_throws_past_the_reader_contract()
        {
            byte[] valid = ValidCapture();
            Random random = new Random(7041);
            for (int i = 0; i < 400; i++)
            {
                byte[] damaged = (byte[])valid.Clone();
                int hits = 1 + random.Next(6);
                for (int h = 0; h < hits; h++)
                    damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
                if (i % 7 == 0)
                    Array.Resize(ref damaged, random.Next(1, damaged.Length));
                try
                {
                    SignatureFile f = Reducer.Reduce(new MemoryStream(damaged), new ReduceOptions { Scenario = "s", Grid = "g", Run = 1 });
                    // Whatever came out is still inside the closed schema: the writer accepts it.
                    Assert.DoesNotThrow(() => SignatureWriter.ToText(f), "iteration " + i);
                }
                catch (InvalidDataException)
                {
                    // The header itself was damaged: this is not a capture any more.
                }
            }
        }

        [Test]
        public void Random_bytes_after_a_valid_header_are_counted_not_thrown()
        {
            Random random = new Random(51);
            byte[] header = CaptureFiles.Classic(false, false, 1);
            for (int i = 0; i < 200; i++)
            {
                byte[] file = new byte[header.Length + random.Next(0, 600)];
                Array.Copy(header, file, header.Length);
                for (int k = header.Length; k < file.Length; k++)
                    file[k] = (byte)random.Next(256);
                Assert.DoesNotThrow(() => Reducer.Reduce(new MemoryStream(file), new ReduceOptions { Scenario = "s", Grid = "g", Run = 1 }), "iteration " + i);
            }
        }

        [Test]
        public void A_header_claiming_a_huge_snapshot_or_block_does_not_allocate_it()
        {
            // A pcapng section whose second block claims to be 1 GiB: the reader refuses it before reading, and stops.
            byte[] sectionHeader = CaptureFiles.SectionHeader(false);
            byte[] hostile = new byte[sectionHeader.Length + 12];
            Array.Copy(sectionHeader, hostile, sectionHeader.Length);
            hostile[sectionHeader.Length] = 6;
            hostile[sectionHeader.Length + 4] = 0x00;
            hostile[sectionHeader.Length + 5] = 0x00;
            hostile[sectionHeader.Length + 6] = 0x00;
            hostile[sectionHeader.Length + 7] = 0x40;
            long before = GC.GetAllocatedBytesForCurrentThread();
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(hostile);
            long after = GC.GetAllocatedBytesForCurrentThread();
            Assert.That(d, Is.Empty);
            Assert.That(s.Corrupt, Is.EqualTo(1));
            Assert.That(after - before, Is.LessThan(8 * 1024 * 1024));
        }

        /// <summary>A zero-coded packet whose body expands far past any packet (and a few other malformed bodies), as a datagram.</summary>
        private static byte[][] MalformedDatagrams()
        {
            byte[] bomb = new byte[1200];
            bomb[0] = 0x80;
            bomb[4] = 1;
            bomb[6] = 0x01;
            for (int i = 7; i + 1 < bomb.Length; i += 2)
            {
                bomb[i] = 0;
                bomb[i + 1] = 255;
            }

            byte[] shortBody = new byte[] { 0x80, 0, 0, 0, 2, 0, 0x01, 0, 7 };
            byte[] zeros = new byte[300];
            zeros[0] = 0x80;
            zeros[4] = 3;
            zeros[6] = 0xFF;
            zeros[7] = 0xFF;
            zeros[8] = 0;
            zeros[9] = 4;
            return new[] { bomb, shortBody, zeros };
        }

        [Test]
        public void A_zero_coded_bomb_prints_nothing_to_the_terminal_beyond_the_tools_own_lines()
        {
            // LibreMetaverse's static logger writes a decoding error, with the first bytes of the packet, to standard output from a thread of its own, so a redirect inside this process cannot see it: the tool
            // is run as a process, as an owner runs it. Packet bytes are a capture's content; none may reach the terminal.
            string dll = typeof(Program).Assembly.Location;
            // The dotnet that runs the tool: under dotnet test on Windows this process is testhost.exe, which cannot (ChildProcess.DotnetHost).
            string host = Halcyon.IntegrationTests.ChildProcess.DotnetHost();
            if (!File.Exists(dll) || !File.Exists(host))
                Assert.Ignore("the tool cannot be started as a process from here");

            string dir = Path.Combine(Path.GetTempPath(), "wire-compare-" + Path.GetRandomFileName());
            Directory.CreateDirectory(dir);
            try
            {
                SessionBuilder s = new SessionBuilder();
                foreach (byte[] datagram in MalformedDatagrams())
                    s.RawIn(datagram).Advance(10);
                string capture = Path.Combine(dir, "bomb.pcapng");
                File.WriteAllBytes(capture, s.ToPcapng());
                System.Diagnostics.ProcessStartInfo start = new System.Diagnostics.ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                foreach (string a in new[] { dll, "reduce", capture, "--scenario", "bomb", "--grid", "halcyon", "--run", "1", "--halcyon-commit", "abc1234", "-o", Path.Combine(dir, "sig.jsonl") })
                    start.ArgumentList.Add(a);
                using System.Diagnostics.Process p = System.Diagnostics.Process.Start(start);
                System.Threading.Tasks.Task<string> error = p.StandardError.ReadToEndAsync();
                string output = p.StandardOutput.ReadToEnd();
                Assert.That(p.WaitForExit(60_000), Is.True);
                Assert.That(p.ExitCode, Is.Zero, error.Result);
                string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                Assert.That(lines, Has.Length.EqualTo(2), "the tool's own two lines and nothing else: " + output);
                Assert.That(lines[0], Does.Contain("decode failures"));
                Assert.That(lines[1], Does.StartWith("The capture is a live credential"));
                Assert.That(error.Result, Is.Empty, "nothing on standard error");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public void A_zero_coded_bomb_is_bounded()
        {
            // A zero-coded packet whose body expands far past any packet: a run of zero-run markers each standing for 255 zero bytes.
            byte[] bomb = new byte[1200];
            bomb[0] = 0x80;
            bomb[4] = 1;
            bomb[6] = 0x01; // a high-frequency message
            for (int i = 7; i + 1 < bomb.Length; i += 2)
            {
                bomb[i] = 0;
                bomb[i + 1] = 255;
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            Lludp.LludpPacket p = Lludp.LludpDecoder.Decode(bomb);
            long after = GC.GetAllocatedBytesForCurrentThread();
            Assert.That(p.Name, Is.EqualTo("?"));
            Assert.That(after - before, Is.LessThan(2 * 1024 * 1024));
        }
    }
}
