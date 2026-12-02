using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The LLSD codec of the LEAP driver (brief 51 stage C): binary in (what the viewer writes to the child, with its header) and notation out (what the viewer's parser requires of the child). It is written here rather
    /// than taken from LibreMetaverse's serializers for two reasons that are tested below: it is bounded (the viewer is untrusted input: a depth, a node count and a declared size are limits, never an allocation) and
    /// its notation is exactly the form the viewer's notation parser reads. The bytes are built by hand in <see cref="LeapBytes"/>, independently.
    /// </summary>
    [TestFixture]
    public class LlsdCodecTests
    {
        /// <summary>A value as plain CLR types, for comparing: maps become dictionaries, arrays lists.</summary>
        internal static object Plain(object v)
        {
            return v switch
            {
                LlsdMap m => m.ToDictionary(p => p.Key, p => Plain(p.Value)),
                List<object> l => l.Select(Plain).ToList(),
                _ => v,
            };
        }

        [Test]
        public void A_map_with_many_distinct_keys_is_read_in_linear_time()
        {
            // The duplicate check of a map was a scan of the keys so far: 20k keys took 1.2 s and 80k 17 s, so one frame of a few megabytes held the driver for minutes. A hash index makes it linear.
            (string, byte[])[] pairs = Enumerable.Range(0, 60_000).Select(i => ("k" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), LeapBytes.Int(i))).ToArray();
            byte[] bytes = LeapBytes.Cat(LeapBytes.Header, LeapBytes.Map(pairs));
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            LlsdMap map = (LlsdMap)Llsd.ParseBinary(bytes);
            clock.Stop();
            Assert.That(map.Count, Is.EqualTo(60_000));
            Assert.That(map["k59999"], Is.EqualTo(59_999));
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)), "60,000 keys: quadratic code takes ten seconds and more");
        }

        [Test]
        public void A_key_given_twice_keeps_the_last_value_and_its_first_place()
        {
            byte[] bytes = LeapBytes.Cat(LeapBytes.Header, LeapBytes.Map(("a", LeapBytes.Int(1)), ("b", LeapBytes.Int(2)), ("a", LeapBytes.Int(3))));
            LlsdMap map = (LlsdMap)Llsd.ParseBinary(bytes);
            Assert.That(map.Select(p => p.Key + "=" + p.Value), Is.EqualTo(new[] { "a=3", "b=2" }));
        }

        [Test]
        public void The_first_message_the_viewer_writes_is_read_from_its_bytes()
        {
            // <? LLSD/Binary ?>\n {pump: "4f7c0d1e-reply", data: {command: "9a8b-leap", features: {}}}
            byte[] bytes = LeapBytes.FromHex(
                "3c3f204c4c53442f42696e617279203f3e0a"                                  // <? LLSD/Binary ?>\n
                + "7b00000002"                                                  // { 2 keys
                + "6b00000004" + "70756d70" + "73" + "0000000e" + "34663763306431652d7265706c79"   // k "pump" s "4f7c0d1e-reply"
                + "6b00000004" + "64617461" + "7b00000002"                      // k "data" { 2 keys
                + "6b00000007" + "636f6d6d616e64" + "73" + "00000009" + "396138622d6c656170"      // k "command" s "9a8b-leap"
                + "6b00000008" + "6665617475726573" + "7b00000000" + "7d"       // k "features" {}
                + "7d" + "7d");
            LlsdMap message = (LlsdMap)Llsd.ParseBinary(bytes);
            Assert.That(Plain(message), Is.EqualTo(new Dictionary<string, object>
            {
                ["pump"] = "4f7c0d1e-reply",
                ["data"] = new Dictionary<string, object> { ["command"] = "9a8b-leap", ["features"] = new Dictionary<string, object>() },
            }));
        }

        [Test]
        public void Every_type_the_viewer_writes_reads_back_as_its_value()
        {
            Guid id = new Guid("01234567-89ab-cdef-0123-456789abcdef");
            byte[] idBytes = new byte[] { 0x01, 0x23, 0x45, 0x67, 0x89, 0xab, 0xcd, 0xef, 0x01, 0x23, 0x45, 0x67, 0x89, 0xab, 0xcd, 0xef };
            byte[] date = new byte[9];
            date[0] = (byte)'d';
            BitConverter.GetBytes(86400.0).CopyTo(date, 1);
            byte[] bytes = LeapBytes.Array(
                new[] { (byte)'!' }, new[] { (byte)'1' }, new[] { (byte)'0' }, LeapBytes.Int(-7), LeapBytes.Real(0.25), LeapBytes.Cat(new[] { (byte)'u' }, idBytes), LeapBytes.Str("café"), LeapBytes.Str("http://x/", 'l'),
                LeapBytes.Cat(new[] { (byte)'b', (byte)0, (byte)0, (byte)0, (byte)3 }, new byte[] { 0, 1, 2 }), date, LeapBytes.Array());
            List<object> read = (List<object>)Llsd.ParseBinary(bytes);
            Assert.That(read[0], Is.Null);
            Assert.That(read[1], Is.True);
            Assert.That(read[2], Is.False);
            Assert.That(read[3], Is.EqualTo(-7));
            Assert.That(read[4], Is.EqualTo(0.25));
            Assert.That(read[5], Is.EqualTo(id), "a UUID in its bytes");
            Assert.That(read[6], Is.EqualTo("café"));
            Assert.That(read[7], Is.EqualTo("http://x/"));
            Assert.That((byte[])read[8], Is.EqualTo(new byte[] { 0, 1, 2 }));
            Assert.That(read[9], Is.EqualTo(86400.0), "a date, written in host order by the viewer, as seconds");
            Assert.That(read[10], Is.EqualTo(new List<object>()));
        }

        [Test]
        public void A_value_with_no_header_is_read_too_and_a_header_that_says_another_format_is_not()
        {
            Assert.That(Llsd.ParseBinary(LeapBytes.Int(5)), Is.EqualTo(5));
            Assert.Throws<LlsdException>(() => Llsd.ParseBinary(Encoding.ASCII.GetBytes("<? LLSD/XML ?>\n!")));
            Assert.Throws<LlsdException>(() => Llsd.ParseBinary(Encoding.ASCII.GetBytes("<? llsd/notation ?>\n!")));
        }

        [Test]
        public void Truncated_and_malformed_binary_is_refused_and_never_an_exception_of_another_kind()
        {
            foreach (byte[] bad in new[]
            {
                new byte[] { (byte)'i', 0, 0 },
                LeapBytes.FromHex("7b00000001" + "6b"),
                LeapBytes.FromHex("7300000009" + "616263"),
                LeapBytes.FromHex("5b00000000"),
                new byte[] { (byte)'?' },
                Array.Empty<byte>(),
                LeapBytes.FromHex("7b00000001" + "6b0000000161" + "21" + "5d"),
                LeapBytes.FromHex("7b00000001" + "7300000001" + "61"),
                LeapBytes.FromHex("5b00000001" + "21" + "7d"),
                LeapBytes.Cat(LeapBytes.Int(1), LeapBytes.Int(2)),
            })
                Assert.Throws<LlsdException>(() => Llsd.ParseBinary(bad), LeapBytes.Hex(bad));
        }

        [Test]
        public void A_declared_size_larger_than_the_bytes_there_is_refused_before_anything_is_allocated_for_it()
        {
            // An array of 4 billion items and a string of 4 billion bytes, in a dozen bytes.
            Assert.Throws<LlsdException>(() => Llsd.ParseBinary(LeapBytes.FromHex("5bffffffff" + "21")));
            Assert.Throws<LlsdException>(() => Llsd.ParseBinary(LeapBytes.FromHex("73ffffffff" + "6162")));
            Assert.Throws<LlsdException>(() => Llsd.ParseBinary(LeapBytes.FromHex("7bffffffff" + "6b0000000161" + "21")));
            Assert.Throws<LlsdException>(() => Llsd.ParseBinary(LeapBytes.FromHex("62ffffffff" + "00")));
        }

        [Test]
        public void Nesting_deeper_than_the_limit_is_refused_and_does_not_overflow_the_stack()
        {
            List<byte> deep = new List<byte>();
            for (int i = 0; i < 100_000; i++)
                deep.AddRange(new byte[] { (byte)'[', 0, 0, 0, 1 });
            Assert.Throws<LlsdException>(() => Llsd.ParseBinary(deep.ToArray()));
            List<byte> ok = new List<byte>();
            for (int i = 0; i < Llsd.MaxDepth - 1; i++)
                ok.AddRange(new byte[] { (byte)'[', 0, 0, 0, 1 });
            ok.Add((byte)'!');
            for (int i = 0; i < Llsd.MaxDepth - 1; i++)
                ok.Add((byte)']');
            Assert.DoesNotThrow(() => Llsd.ParseBinary(ok.ToArray()));
        }

        [Test]
        public void A_message_of_more_nodes_than_the_limit_is_refused()
        {
            List<byte> many = new List<byte> { (byte)'[', 0, 0x10, 0, 0 };
            for (int i = 0; i < 0x100000; i++)
                many.Add((byte)'!');
            many.Add((byte)']');
            Assert.Throws<LlsdException>(() => Llsd.ParseBinary(many.ToArray()));
        }

        [Test]
        public void A_request_is_written_as_the_notation_the_viewers_parser_reads_and_nothing_else()
        {
            LlsdMap request = new LlsdMap
            {
                ["pump"] = "FSTest",
                ["data"] = new LlsdMap { ["op"] = "move", ["at"] = 1, ["yaw"] = -1, ["seconds"] = 2.0, ["on"] = true, ["off"] = false, ["none"] = null, ["reply"] = "4f7c0d1e-reply", ["reqid"] = 3 },
            };
            string text = Encoding.UTF8.GetString(Llsd.ToNotation(request));
            Assert.That(text, Is.EqualTo("{'pump':'FSTest','data':{'op':'move','at':i1,'yaw':i-1,'seconds':r2.0,'on':true,'off':false,'none':!,'reply':'4f7c0d1e-reply','reqid':i3}}"));
        }

        [Test]
        public void Text_is_quoted_and_escaped_and_reads_back_whatever_it_holds()
        {
            string text = "it's a \\ and a\nnewline, café, a \u0001 and a \u007f";
            byte[] notation = Llsd.ToNotation(text);
            Assert.That(Encoding.UTF8.GetString(notation), Is.EqualTo("'it\\'s a \\\\ and a\\x0anewline, café, a \\x01 and a \\x7f'"));
            Assert.That(LeapBytes.ParseNotation(notation), Is.EqualTo(text));
        }

        [Test]
        public void Notation_round_trips_through_an_independent_reader()
        {
            LlsdMap value = new LlsdMap { ["a"] = new List<object> { 1, -2, 0.5, 1e-05, "x", 123456.789 }, ["b"] = new LlsdMap { ["c"] = true }, ["d"] = new List<object>() };
            object back = LeapBytes.ParseNotation(Llsd.ToNotation(value));
            Dictionary<string, object> map = (Dictionary<string, object>)back;
            Assert.That(map["a"], Is.EqualTo(new List<object> { 1, -2, 0.5, 1e-05, "x", 123456.789 }));
            Assert.That(((Dictionary<string, object>)map["b"])["c"], Is.True);
            Assert.That(map["d"], Is.EqualTo(new List<object>()));
        }

        [Test]
        public void A_value_the_notation_cannot_carry_is_refused_and_not_written_as_something_else()
        {
            foreach (object bad in new object[] { 2_147_483_648L, double.NaN, double.PositiveInfinity, new object(), new LlsdMap { ["k"] = new Uri("http://x/") } })
                Assert.Throws<LlsdException>(() => Llsd.ToNotation(bad));
        }

        [Test]
        public void A_whole_number_written_as_a_real_keeps_a_decimal_point()
        {
            Assert.That(Encoding.UTF8.GetString(Llsd.ToNotation(2.0)), Is.EqualTo("r2.0"));
            Assert.That(Encoding.UTF8.GetString(Llsd.ToNotation(0.05)), Is.EqualTo("r0.05"));
            Assert.That(Encoding.UTF8.GetString(Llsd.ToNotation(60.0)), Is.EqualTo("r60.0"));
        }
    }
}
