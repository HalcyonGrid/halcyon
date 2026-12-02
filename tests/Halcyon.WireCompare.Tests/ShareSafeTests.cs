using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// <c>reduce --share-safe</c> (second review, F2): a signature is not location-anonymous (the object lists, packet sizes, terrain and overlay lengths, the handshake and the counts of avatars fingerprint a
    /// region), so a signature that leaves the owner's machine drops those, and says so in its header.
    /// </summary>
    [TestFixture]
    public class ShareSafeTests
    {
        private static readonly UUID Agent = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID Session = new UUID("66666666-7777-8888-9999-aaaaaaaaaaaa");

        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "wire-share-" + Path.GetRandomFileName());
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_dir, true);
        }

        /// <summary>A packet from the library with every byte field that BuildPacket leaves null made empty, so it can be written.</summary>
        private static T Built<T>(PacketType type)
            where T : Packet
        {
            T p = (T)Packet.BuildPacket(type);
            foreach (FieldInfo field in p.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                object value = field.GetValue(p);
                if (value is Array array)
                {
                    foreach (object block in array)
                        Blank(block);
                }
                else
                {
                    Blank(value);
                }
            }

            return p;
        }

        private static void Blank(object block)
        {
            if (block == null)
                return;
            foreach (FieldInfo f in block.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (f.FieldType == typeof(byte[]) && f.GetValue(block) == null)
                    f.SetValue(block, new byte[0]);
            }
        }

        private static byte[] Capture()
        {
            byte[] mine = RegionTerse.AvatarBlock(10, new Vector3(131.25f, 77.5f, 24.125f), new Vector3(2f, 0f, 0f), Vector3.Zero, Quaternion.Identity, Vector4.UnitW);
            byte[] theirs = RegionTerse.AvatarBlock(11, new Vector3(120.5f, 70.5f, 22.5f), Vector3.Zero, Vector3.Zero, Quaternion.Identity, Vector4.UnitW);

            LayerDataPacket layer = Built<LayerDataPacket>(PacketType.LayerData);
            layer.LayerID.Type = 76;
            layer.LayerData.Data = new byte[333];

            ParcelOverlayPacket overlay = Built<ParcelOverlayPacket>(PacketType.ParcelOverlay);
            overlay.ParcelData.SequenceID = 2;
            overlay.ParcelData.Data = new byte[1024];

            RegionHandshakePacket handshake = Built<RegionHandshakePacket>(PacketType.RegionHandshake);
            handshake.RegionInfo.SimName = Msg.Text("Some Region Name");

            CoarseLocationUpdatePacket coarse = Built<CoarseLocationUpdatePacket>(PacketType.CoarseLocationUpdate);
            coarse.Location = new[] { new CoarseLocationUpdatePacket.LocationBlock { X = 1, Y = 2, Z = 3 }, new CoarseLocationUpdatePacket.LocationBlock { X = 4, Y = 5, Z = 6 }, new CoarseLocationUpdatePacket.LocationBlock { X = 7, Y = 8, Z = 9 } };
            coarse.AgentData = new[] { new CoarseLocationUpdatePacket.AgentDataBlock { AgentID = UUID.Random() }, new CoarseLocationUpdatePacket.AgentDataBlock { AgentID = UUID.Random() }, new CoarseLocationUpdatePacket.AgentDataBlock { AgentID = UUID.Random() } };

            OnlineNotificationPacket online = Built<OnlineNotificationPacket>(PacketType.OnlineNotification);
            online.AgentBlock = new[] { new OnlineNotificationPacket.AgentBlockBlock { AgentID = UUID.Random() }, new OnlineNotificationPacket.AgentBlockBlock { AgentID = UUID.Random() } };

            AgentGroupDataUpdatePacket groups = Built<AgentGroupDataUpdatePacket>(PacketType.AgentGroupDataUpdate);
            groups.GroupData = new[]
            {
                new AgentGroupDataUpdatePacket.GroupDataBlock { GroupID = UUID.Random(), GroupName = Msg.Text("A Group"), GroupInsigniaID = UUID.Random() },
                new AgentGroupDataUpdatePacket.GroupDataBlock { GroupID = UUID.Random(), GroupName = Msg.Text("B Group"), GroupInsigniaID = UUID.Random() },
            };

            ChatFromSimulatorPacket chat = Built<ChatFromSimulatorPacket>(PacketType.ChatFromSimulator);
            chat.ChatData.FromName = Msg.Text("Somebody");
            chat.ChatData.Message = Msg.Text("hello there");

            KillObjectPacket kill = Built<KillObjectPacket>(PacketType.KillObject);
            kill.ObjectData = new[] { new KillObjectPacket.ObjectDataBlock { ID = 11 }, new KillObjectPacket.ObjectDataBlock { ID = 12 } };

            ObjectUpdateCachedPacket cached = Built<ObjectUpdateCachedPacket>(PacketType.ObjectUpdateCached);
            cached.ObjectData = new[] { new ObjectUpdateCachedPacket.ObjectDataBlock { ID = 13, UpdateFlags = 0x40 }, new ObjectUpdateCachedPacket.ObjectDataBlock { ID = 14, UpdateFlags = 0x41 } };

            return new SessionBuilder()
                .Out(Msg.UseCircuitCode(0xC0DE1234, Session, Agent), reliable: true)
                .Advance(1000)
                .In(handshake).In(layer).In(overlay).In(coarse).In(online).In(groups).In(chat)
                .In(Msg.ObjectUpdate(65535, (10u, Agent, (byte)47, 0x10u), (11u, UUID.Random(), (byte)47, 0x20u), (12u, UUID.Random(), (byte)9, 0x30u)))
                .In(Msg.Terse(65535, mine, theirs))
                .In(cached).In(kill)
                .ToPcapng();
        }

        private (int code, string text, string error) Reduce(params string[] more)
        {
            string capture = Path.Combine(_dir, "in.pcapng");
            File.WriteAllBytes(capture, Capture());
            string output = Path.Combine(_dir, "sig.jsonl");
            StringWriter o = new StringWriter();
            StringWriter e = new StringWriter();
            int code = Program.Run(new[] { "reduce", capture, "--scenario", "a", "--grid", "sl", "--run", "1", "-o", output }.Concat(more).ToArray(), o, e);
            return (code, File.Exists(output) ? File.ReadAllText(output) : null, e.ToString());
        }

        private static List<JsonElement> Packets(string text, params string[] names)
        {
            return text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).Where(r => r.GetProperty("k").GetString() == "pkt" && (names.Length == 0 || names.Contains(r.GetProperty("name").GetString()))).ToList();
        }

        [Test]
        public void The_header_says_whether_the_signature_is_share_safe()
        {
            (int code, string plain, string e1) = Reduce();
            Assert.That(code, Is.Zero, e1);
            Assert.That(JsonDocument.Parse(plain.Split('\n')[0]).RootElement.GetProperty("share_safe").GetBoolean(), Is.False);

            (code, string safe, string e2) = Reduce("--share-safe");
            Assert.That(code, Is.Zero, e2);
            Assert.That(JsonDocument.Parse(safe.Split('\n')[0]).RootElement.GetProperty("share_safe").GetBoolean(), Is.True);
        }

        [Test]
        public void Without_the_option_the_lengths_and_counts_are_kept_for_the_comparer()
        {
            (int code, string text, string e) = Reduce();
            Assert.That(code, Is.Zero, e);
            JsonElement layer = Packets(text, "LayerData").Single();
            Assert.That(layer.TryGetProperty("size", out _), Is.True);
            Assert.That(layer.GetProperty("shape").GetProperty("LayerData").GetProperty("f").GetProperty("Data").GetProperty("len")[0].GetInt32(), Is.EqualTo(333));
            Assert.That(Packets(text, "CoarseLocationUpdate").Single().GetProperty("shape").GetProperty("Location").GetProperty("n").GetInt32(), Is.EqualTo(3));
            Assert.That(Packets(text, "ObjectUpdate").Single().GetProperty("shape").GetProperty("ObjectData").GetProperty("o").GetArrayLength(), Is.EqualTo(3));
        }

        [Test]
        public void Terrain_overlay_and_handshake_lose_their_sizes_and_lengths()
        {
            (int code, string text, string e) = Reduce("--share-safe");
            Assert.That(code, Is.Zero, e);
            foreach (string name in new[] { "LayerData", "ParcelOverlay", "RegionHandshake" })
            {
                JsonElement p = Packets(text, name).Single();
                Assert.That(p.TryGetProperty("size", out _), Is.False, name + " packet size");
                Assert.That(p.GetRawText(), Does.Not.Contain("\"len\""), name + " lengths");
            }

            Assert.That(text, Does.Not.Contain("333"));
            Assert.That(text, Does.Not.Contain("1024"));
            // The kind of patch and the overlay's sequence number are on the allowlist, and stay.
            Assert.That(Packets(text, "LayerData").Single().GetProperty("shape").GetProperty("LayerID").GetProperty("f").GetProperty("Type").GetProperty("min").GetInt32(), Is.EqualTo(76));
        }

        [Test]
        public void The_avatar_counts_and_the_object_families_lose_their_block_counts_and_lists()
        {
            (int code, string text, string e) = Reduce("--share-safe");
            Assert.That(code, Is.Zero, e);
            foreach ((string message, string block) in new[] { ("CoarseLocationUpdate", "Location"), ("CoarseLocationUpdate", "AgentData"), ("OnlineNotification", "AgentBlock"), ("AgentGroupDataUpdate", "GroupData"),
                ("ObjectUpdateCached", "ObjectData"), ("KillObject", "ObjectData"), ("ImprovedTerseObjectUpdate", "ObjectData") })
            {
                JsonElement p = Packets(text, message).Single();
                JsonElement b = p.GetProperty("shape").GetProperty(block);
                Assert.That(b.TryGetProperty("n", out _), Is.False, message + "." + block + " count");
                Assert.That(b.TryGetProperty("f", out _), Is.False, message + "." + block + " fields (their set and d are counts)");
                Assert.That(p.TryGetProperty("size", out _), Is.False, message + " size (it says the count)");
                if (b.TryGetProperty("o", out JsonElement list))
                    Assert.That(list.EnumerateArray().Select(o => o.GetProperty("a").GetString()), Is.EqualTo(new[] { "self" }).Or.Empty, message + " keeps the owner's own entry and nobody else's");
            }

            JsonElement update = Packets(text, "ObjectUpdate").Single();
            JsonElement[] entries = update.GetProperty("shape").GetProperty("ObjectData").GetProperty("o").EnumerateArray().ToArray();
            Assert.That(entries.Select(o => o.GetProperty("a").GetString()), Is.EqualTo(new[] { "self" }));
            Assert.That(entries.Single().TryGetProperty("size", out _), Is.False);
            Assert.That(update.GetProperty("shape").GetProperty("ObjectData").TryGetProperty("n", out _), Is.False);
            Assert.That(update.GetProperty("shape").GetProperty("RegionData").GetProperty("f").GetProperty("TimeDilation").GetProperty("min").GetInt32(), Is.EqualTo(65535), "the dilation stays");
        }

        [Test]
        public void Everything_else_is_unchanged_and_the_own_samples_stay()
        {
            (int code, string plain, string e1) = Reduce();
            (int code2, string safe, string e2) = Reduce("--share-safe");
            Assert.That(code, Is.Zero, e1);
            Assert.That(code2, Is.Zero, e2);
            JsonElement chat = Packets(safe, "ChatFromSimulator").Single();
            Assert.That(chat.GetProperty("size").GetInt32(), Is.EqualTo(Packets(plain, "ChatFromSimulator").Single().GetProperty("size").GetInt32()));
            Assert.That(chat.GetProperty("shape").GetProperty("ChatData").GetProperty("f").GetProperty("Message").GetProperty("len")[0].GetInt32(), Is.GreaterThan(0), "the length of another person's chat line is still in it (stated in the guide)");
            Assert.That(Packets(safe, "ImprovedTerseObjectUpdate").Single().TryGetProperty("own", out _), Is.True);
            Assert.That(safe.Split('\n').Count(l => l.Contains("\"k\":\"pkt\"")), Is.EqualTo(plain.Split('\n').Count(l => l.Contains("\"k\":\"pkt\""))), "no packet is dropped, only what a region shows");
        }

        [Test]
        public void No_date_writes_an_unknown_date_and_the_default_keeps_the_day()
        {
            (int code, string with, string e1) = Reduce();
            (int code2, string without, string e2) = Reduce("--no-date");
            Assert.That(code, Is.Zero, e1);
            Assert.That(code2, Is.Zero, e2);
            Assert.That(JsonDocument.Parse(with.Split('\n')[0]).RootElement.GetProperty("date").GetString(), Is.EqualTo("2023-11-14"));
            Assert.That(JsonDocument.Parse(without.Split('\n')[0]).RootElement.GetProperty("date").GetString(), Is.EqualTo("unknown"));
            Assert.That(without, Does.Not.Contain("2023-11"));
        }

        [Test]
        public void A_time_resolution_quantises_every_time_and_the_header_says_so()
        {
            (int code, string exact, string e1) = Reduce();
            (int code2, string coarse, string e2) = Reduce("--time-resolution", "25");
            Assert.That(code, Is.Zero, e1);
            Assert.That(code2, Is.Zero, e2);
            long[] before = exact.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(l => JsonDocument.Parse(l).RootElement.GetProperty("t").GetInt64()).ToArray();
            long[] after = coarse.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(l => JsonDocument.Parse(l).RootElement.GetProperty("t").GetInt64()).ToArray();
            Assert.That(before.Any(t => t % 25_000 != 0), Is.True, "the capture's own times are not multiples of 25 ms");
            Assert.That(after, Has.All.Matches<long>(t => t % 25_000 == 0));
            Assert.That(after, Is.Ordered, "quantising never reorders");
            Assert.That(JsonDocument.Parse(coarse.Split('\n')[0]).RootElement.GetProperty("tres").GetInt32(), Is.EqualTo(25));
            Assert.That(JsonDocument.Parse(exact.Split('\n')[0]).RootElement.GetProperty("tres").GetInt32(), Is.Zero);
        }

        [TestCase("0")]
        [TestCase("10001")]
        [TestCase("ten")]
        [TestCase("-5")]
        public void A_time_resolution_outside_its_range_is_refused(string value)
        {
            (int code, string text, string error) = Reduce("--time-resolution", value);
            Assert.That(code, Is.EqualTo(2));
            Assert.That(text, Is.Null);
            Assert.That(error, Does.Contain("--time-resolution"));
        }

        [Test]
        public void A_share_safe_signature_reads_back_and_writes_the_same_bytes()
        {
            (int code, string safe, string e) = Reduce("--share-safe");
            Assert.That(code, Is.Zero, e);
            SignatureFile back = SignatureReader.Read(new StringReader(safe));
            Assert.That(back.Header.ShareSafe, Is.True);
            Assert.That(SignatureWriter.ToText(back), Is.EqualTo(safe));
        }
    }
}
