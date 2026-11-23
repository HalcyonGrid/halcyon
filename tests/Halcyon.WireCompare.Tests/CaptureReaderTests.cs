using System;
using System.Collections.Generic;
using System.IO;
using Halcyon.WireCompare.Capture;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The reader on hand-built bytes: both formats, both byte orders, both stamp resolutions, every link type, both IP versions, and the records it must skip without throwing.</summary>
    [TestFixture]
    public class CaptureReaderTests
    {
        private static readonly byte[] Payload = { 1, 2, 3, 4, 5, 6, 7 };
        private const string Viewer = "192.0.2.10";
        private const string Region = "198.51.100.7";

        private static byte[] V4Frame()
        {
            return Frames.Ethernet(Frames.IPv4Udp(Viewer, 13000, Region, 9000, Payload));
        }

        private static void AssertSingle(List<Datagram> datagrams, long micros)
        {
            Assert.That(datagrams, Has.Count.EqualTo(1));
            Assert.That(datagrams[0].Payload, Is.EqualTo(Payload));
            Assert.That(datagrams[0].Source, Is.EqualTo(new Endpoint(Frames.Address(Viewer), 13000)));
            Assert.That(datagrams[0].Destination, Is.EqualTo(new Endpoint(Frames.Address(Region), 9000)));
            Assert.That(datagrams[0].TimeMicros, Is.EqualTo(micros));
        }

        [TestCase(false, TestName = "Classic_LittleEndian_Microseconds")]
        [TestCase(true, TestName = "Classic_BigEndian_Microseconds")]
        public void Classic_microsecond_stamps_in_either_byte_order(bool bigEndian)
        {
            byte[] file = CaptureFiles.Classic(bigEndian, false, 1, new RawFrame(1700000000, 250000, V4Frame()));
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(file);
            AssertSingle(d, 1700000000L * 1_000_000 + 250000);
            Assert.That(s.Skipped, Is.Zero);
            Assert.That(s.Fragments, Is.Zero);
        }

        [TestCase(false, TestName = "Classic_LittleEndian_Nanoseconds")]
        [TestCase(true, TestName = "Classic_BigEndian_Nanoseconds")]
        public void Classic_nanosecond_stamps_in_either_byte_order(bool bigEndian)
        {
            byte[] file = CaptureFiles.Classic(bigEndian, true, 1, new RawFrame(1700000000, 250_123_456, V4Frame()));
            (List<Datagram> d, _) = ReaderHarness.Read(file);
            AssertSingle(d, 1700000000L * 1_000_000 + 250123);
        }

        [Test]
        public void Linux_cooked_v1_v2_loopback_and_raw_ip_link_types()
        {
            byte[] v4 = Frames.IPv4Udp(Viewer, 13000, Region, 9000, Payload);
            byte[] v6 = Frames.IPv6Udp("2001:db8::10", 13000, "2001:db8::7", 9000, Payload);

            AssertSingle(ReaderHarness.Read(CaptureFiles.Classic(false, false, 113, new RawFrame(5, 0, Frames.LinuxCooked(v4, 0x0800)))).datagrams, 5_000_000);
            AssertSingle(ReaderHarness.Read(CaptureFiles.Classic(false, false, 276, new RawFrame(5, 0, Frames.LinuxCooked2(v4, 0x0800)))).datagrams, 5_000_000);
            AssertSingle(ReaderHarness.Read(CaptureFiles.Classic(false, false, 0, new RawFrame(5, 0, Frames.Loopback(v4, 2, false)))).datagrams, 5_000_000);
            AssertSingle(ReaderHarness.Read(CaptureFiles.Classic(true, false, 0, new RawFrame(5, 0, Frames.Loopback(v4, 2, true)))).datagrams, 5_000_000);
            AssertSingle(ReaderHarness.Read(CaptureFiles.Classic(false, false, 101, new RawFrame(5, 0, v4))).datagrams, 5_000_000);
            AssertSingle(ReaderHarness.Read(CaptureFiles.Classic(false, false, 228, new RawFrame(5, 0, v4))).datagrams, 5_000_000);

            // IPv6 on the link types that carry it: the address is the 16 bytes as written.
            foreach (var (link, frame) in new[] { (101, v6), (229, v6), (113, Frames.LinuxCooked(v6, 0x86DD)), (276, Frames.LinuxCooked2(v6, 0x86DD)), (0, Frames.Loopback(v6, 30, false)) })
            {
                (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(CaptureFiles.Classic(false, false, link, new RawFrame(5, 0, frame)));
                Assert.That(d, Has.Count.EqualTo(1), "link type " + link);
                Assert.That(d[0].Source, Is.EqualTo(new Endpoint(Frames.Address("2001:db8::10"), 13000)));
                Assert.That(d[0].Payload, Is.EqualTo(Payload));
                Assert.That(s.Skipped, Is.Zero);
            }
        }

        [Test]
        public void Ethernet_ipv6_with_an_extension_header_and_a_vlan_tag()
        {
            byte[] hopByHop = new byte[6];
            byte[] ip6 = Frames.IPv6Udp("2001:db8::10", 13000, "2001:db8::7", 9000, Payload, (0, hopByHop));
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(CaptureFiles.Classic(false, false, 1, new RawFrame(5, 0, Frames.Ethernet(ip6, 0x86DD, vlanTags: 1))));
            Assert.That(d, Has.Count.EqualTo(1));
            Assert.That(d[0].Payload, Is.EqualTo(Payload));
            Assert.That(s.Skipped, Is.Zero);
        }

        [Test]
        public void Ipv4_with_options_is_read_from_the_header_length()
        {
            byte[] ip = Frames.IPv4(Viewer, Region, 17, Frames.Udp(13000, 9000, Payload), optionWords: 2);
            (List<Datagram> d, _) = ReaderHarness.Read(CaptureFiles.Classic(false, false, 1, new RawFrame(5, 0, Frames.Ethernet(ip))));
            AssertSingle(d, 5_000_000);
        }

        [Test]
        public void Fragments_are_counted_and_skipped_in_both_ip_versions()
        {
            byte[] more = Frames.IPv4(Viewer, Region, 17, Frames.Udp(13000, 9000, Payload), fragmentField: 0x2000);
            byte[] later = Frames.IPv4(Viewer, Region, 17, Frames.Udp(13000, 9000, Payload), fragmentField: 0x00B9);
            byte[] fragmentHeader = new byte[6];
            fragmentHeader[1] = 0x01; // offset 0, more fragments
            byte[] v6 = Frames.IPv6Udp("2001:db8::10", 13000, "2001:db8::7", 9000, Payload, (44, fragmentHeader));
            byte[] file = CaptureFiles.Classic(false, false, 1,
                new RawFrame(1, 0, Frames.Ethernet(more)),
                new RawFrame(2, 0, Frames.Ethernet(later)),
                new RawFrame(3, 0, Frames.Ethernet(v6, 0x86DD)),
                new RawFrame(4, 0, V4Frame()));
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(file);
            Assert.That(d, Has.Count.EqualTo(1));
            Assert.That(s.Fragments, Is.EqualTo(3));
            Assert.That(s.Skipped, Is.Zero);
            Assert.That(s.Records, Is.EqualTo(4));
        }

        [Test]
        public void Tcp_arp_and_unknown_link_types_are_counted_not_thrown()
        {
            byte[] tcp = Frames.Ethernet(Frames.IPv4(Viewer, Region, 6, new byte[20]));
            byte[] arp = Frames.Ethernet(new byte[28], 0x0806);
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(CaptureFiles.Classic(false, false, 1, new RawFrame(1, 0, tcp), new RawFrame(2, 0, arp), new RawFrame(3, 0, V4Frame())));
            Assert.That(d, Has.Count.EqualTo(1));
            Assert.That(s.NotUdp, Is.EqualTo(2));

            (d, s) = ReaderHarness.Read(CaptureFiles.Classic(false, false, 147, new RawFrame(1, 0, V4Frame())));
            Assert.That(d, Is.Empty);
            Assert.That(s.NotUdp, Is.EqualTo(1));
        }

        [Test]
        public void A_truncated_last_record_is_counted_and_the_earlier_ones_kept()
        {
            byte[] file = CaptureFiles.Classic(false, false, 1, new RawFrame(1, 0, V4Frame()), new RawFrame(2, 0, V4Frame()));
            byte[] cut = new byte[file.Length - 5];
            Array.Copy(file, cut, cut.Length);
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(cut);
            Assert.That(d, Has.Count.EqualTo(1));
            Assert.That(s.Corrupt, Is.EqualTo(1));
        }

        [Test]
        public void A_record_length_far_beyond_the_limit_is_corrupt_and_nothing_that_size_is_allocated()
        {
            byte[] file = CaptureFiles.Classic(false, false, 1, new RawFrame(1, 0, V4Frame()));
            byte[] evil = new byte[file.Length];
            Array.Copy(file, evil, evil.Length);
            // The record header starts at 24; its captured length is bytes 32..35.
            evil[32] = 0xFF;
            evil[33] = 0xFF;
            evil[34] = 0xFF;
            evil[35] = 0x7F;
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(evil);
            Assert.That(d, Is.Empty);
            Assert.That(s.Corrupt, Is.EqualTo(1));
        }

        [Test]
        public void A_datagram_cut_short_by_the_snapshot_length_is_corrupt()
        {
            byte[] frame = V4Frame();
            byte[] shortened = new byte[frame.Length - 3];
            Array.Copy(frame, shortened, shortened.Length);
            byte[] file = CaptureFiles.Ng(false,
                CaptureFiles.Interface(false, 1),
                CaptureFiles.EnhancedPacket(false, 0, 1_000_000, shortened, originalLength: frame.Length));
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(file);
            Assert.That(d, Is.Empty);
            Assert.That(s.Corrupt, Is.EqualTo(1));
        }

        [Test]
        public void A_header_length_shorter_than_twenty_bytes_and_a_udp_length_shorter_than_eight_are_corrupt()
        {
            byte[] badIhl = Frames.IPv4Udp(Viewer, 13000, Region, 9000, Payload);
            badIhl[0] = 0x43;
            byte[] badUdp = Frames.IPv4Udp(Viewer, 13000, Region, 9000, Payload);
            badUdp[20 + 4] = 0;
            badUdp[20 + 5] = 3;
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(CaptureFiles.Classic(false, false, 101, new RawFrame(1, 0, badIhl), new RawFrame(2, 0, badUdp)));
            Assert.That(d, Is.Empty);
            Assert.That(s.Corrupt, Is.EqualTo(2));
        }

        [Test]
        public void A_payload_above_the_limit_is_corrupt()
        {
            byte[] big = Frames.IPv4Udp(Viewer, 13000, Region, 9000, new byte[2000]);
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(CaptureFiles.Classic(false, false, 101, new RawFrame(1, 0, big)), new CaptureLimits { MaxPayloadBytes = 1500 });
            Assert.That(d, Is.Empty);
            Assert.That(s.Corrupt, Is.EqualTo(1));
        }

        [Test]
        public void Anything_that_is_not_a_capture_throws_invalid_data()
        {
            Assert.Throws<InvalidDataException>(() => ReaderHarness.Read(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24 }));
            Assert.Throws<InvalidDataException>(() => ReaderHarness.Read(Array.Empty<byte>()));
            Assert.Throws<InvalidDataException>(() => ReaderHarness.Read(new byte[] { 0xd4, 0xc3 }));
        }

        [TestCase(false, TestName = "Pcapng_LittleEndian")]
        [TestCase(true, TestName = "Pcapng_BigEndian")]
        public void Pcapng_enhanced_packets_in_either_byte_order(bool bigEndian)
        {
            byte[] file = CaptureFiles.Ng(bigEndian,
                CaptureFiles.Interface(bigEndian, 1),
                CaptureFiles.EnhancedPacket(bigEndian, 0, 1_700_000_000_250_000UL, V4Frame()));
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(file);
            AssertSingle(d, 1_700_000_000_250_000L);
            Assert.That(s.Skipped, Is.Zero);
        }

        [Test]
        public void Pcapng_time_resolution_is_per_interface()
        {
            byte[] file = CaptureFiles.Ng(false,
                CaptureFiles.Interface(false, 1),                 // microseconds by default
                CaptureFiles.Interface(false, 101, tsResol: 9),   // nanoseconds
                CaptureFiles.Interface(false, 101, tsResol: 3),   // milliseconds
                CaptureFiles.Interface(false, 101, tsResol: 0x80 | 10), // 2^-10 s
                CaptureFiles.EnhancedPacket(false, 0, 1_000_000UL, V4Frame()),
                CaptureFiles.EnhancedPacket(false, 1, 2_000_123_456UL, Frames.IPv4Udp(Viewer, 13000, Region, 9000, Payload)),
                CaptureFiles.EnhancedPacket(false, 2, 3_500UL, Frames.IPv4Udp(Viewer, 13000, Region, 9000, Payload)),
                CaptureFiles.EnhancedPacket(false, 3, 4 * 1024UL + 512, Frames.IPv4Udp(Viewer, 13000, Region, 9000, Payload)));
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(file);
            Assert.That(d, Has.Count.EqualTo(4));
            Assert.That(d[0].TimeMicros, Is.EqualTo(1_000_000));
            Assert.That(d[1].TimeMicros, Is.EqualTo(2_000_123));
            Assert.That(d[2].TimeMicros, Is.EqualTo(3_500_000));
            Assert.That(d[3].TimeMicros, Is.EqualTo(4_500_000));
            Assert.That(s.Skipped, Is.Zero);
        }

        [Test]
        public void Pcapng_simple_packets_unknown_blocks_and_a_second_section()
        {
            byte[] unknown = CaptureFiles.Block(false, 0x00000BAD, new byte[10]);
            byte[] file = CaptureFiles.Ng(false,
                CaptureFiles.Interface(false, 1),
                unknown,
                CaptureFiles.EnhancedPacket(false, 0, 10, V4Frame()),
                CaptureFiles.SimplePacket(false, V4Frame()),
                CaptureFiles.SectionHeader(true),
                CaptureFiles.Interface(true, 101, tsResol: 9),
                CaptureFiles.EnhancedPacket(true, 0, 5_000_000_000UL, Frames.IPv4Udp(Viewer, 13000, Region, 9000, Payload)));
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(file);
            Assert.That(d, Has.Count.EqualTo(3));
            Assert.That(d[0].TimeMicros, Is.EqualTo(10));
            Assert.That(d[1].TimeMicros, Is.EqualTo(10), "a simple packet has no time of its own: it takes the last one");
            Assert.That(d[2].TimeMicros, Is.EqualTo(5_000_000), "the second section's own byte order and interfaces apply");
            Assert.That(s.Skipped, Is.Zero);
        }

        [Test]
        public void Pcapng_packet_on_an_unknown_interface_and_a_bad_block_length_are_corrupt()
        {
            byte[] file = CaptureFiles.Ng(false,
                CaptureFiles.Interface(false, 1),
                CaptureFiles.EnhancedPacket(false, 7, 10, V4Frame()),
                CaptureFiles.EnhancedPacket(false, 0, 20, V4Frame()));
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(file);
            Assert.That(d, Has.Count.EqualTo(1));
            Assert.That(s.Corrupt, Is.EqualTo(1));

            byte[] bad = CaptureFiles.Ng(false, CaptureFiles.Interface(false, 1), CaptureFiles.EnhancedPacket(false, 0, 20, V4Frame()));
            // Make the last block claim a length far beyond the file: the reader stops and counts one.
            int lastBlock = bad.Length - (12 + 20 + V4Frame().Length + (4 - V4Frame().Length % 4) % 4);
            bad[lastBlock + 4] = 0xFF;
            bad[lastBlock + 5] = 0xFF;
            bad[lastBlock + 6] = 0xFF;
            bad[lastBlock + 7] = 0x7F;
            (d, s) = ReaderHarness.Read(bad);
            Assert.That(d, Is.Empty);
            Assert.That(s.Corrupt, Is.EqualTo(1));
        }

        [Test]
        public void Pcapng_interface_count_is_bounded()
        {
            List<byte[]> blocks = new List<byte[]>();
            for (int i = 0; i < 10; i++)
                blocks.Add(CaptureFiles.Interface(false, 1));
            (List<Datagram> d, CaptureStats s) = ReaderHarness.Read(CaptureFiles.Ng(false, blocks.ToArray()), new CaptureLimits { MaxInterfaces = 4 });
            Assert.That(d, Is.Empty);
            Assert.That(s.Corrupt, Is.GreaterThan(0));
        }

        [Test]
        public void The_reader_streams_and_a_file_of_many_records_does_not_need_them_all_at_once()
        {
            List<RawFrame> frames = new List<RawFrame>();
            for (int i = 0; i < 2000; i++)
                frames.Add(new RawFrame(i, 0, V4Frame()));
            int count = 0;
            CaptureStats s = CaptureReader.Read(new MemoryStream(CaptureFiles.Classic(false, false, 1, frames.ToArray())), _ => count++);
            Assert.That(count, Is.EqualTo(2000));
            Assert.That(s.Datagrams, Is.EqualTo(2000));
        }
    }
}
