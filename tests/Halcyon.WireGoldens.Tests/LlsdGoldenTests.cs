using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using Halcyon.Region.CoreModules.Capabilities;
using LibreMetaverse;
using LibreMetaverse.Messages.Linden;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// LLSD as the region writes it and reads it (D1 part 4): every value type in the four formats the code uses (XML for the capabilities and the event queue, binary, notation and JSON), what the parsers
    /// make of documents a viewer or a script sends, and the event queue messages <see cref="EventQueueHelper"/> builds, serialised as the event queue serialises them. Golden/libremetaverse/llsd/.
    /// </summary>
    [TestFixture]
    public class LlsdGoldenTests
    {
        [SetUp]
        public void SetUp()
        {
            Golden.UseTheProcessCulture();
        }

        private static OSDMap EveryType()
        {
            OSDMap map = new OSDMap();
            map["undef"] = new OSD();
            map["true"] = OSD.FromBoolean(true);
            map["false"] = OSD.FromBoolean(false);
            map["integer zero"] = OSD.FromInteger(0);
            map["integer"] = OSD.FromInteger(-123456789);
            map["integer max"] = OSD.FromInteger(int.MaxValue);
            map["uinteger"] = OSD.FromUInteger(4000000000u);
            map["long"] = OSD.FromLong(-9000000000000L);
            map["ulong"] = OSD.FromULong(18000000000000000000UL);
            map["real zero"] = OSD.FromReal(0.0);
            map["real"] = OSD.FromReal(3.14159265358979);
            map["real small"] = OSD.FromReal(1e-300);
            map["real big"] = OSD.FromReal(1.5e300);
            map["real nan"] = OSD.FromReal(double.NaN);
            map["real inf"] = OSD.FromReal(double.PositiveInfinity);
            map["real negative zero"] = OSD.FromReal(-0.0);
            map["float"] = OSD.FromReal(0.1f);
            map["string"] = OSD.FromString("plain");
            map["string empty"] = OSD.FromString(string.Empty);
            map["string special"] = OSD.FromString("<tag attr=\"x\">&amp; 'q' \\ \n\t end</tag>");
            map["string unicode"] = OSD.FromString("\u00e9 \u4e2d\u6587 \u2603 \U0001F600");
            map["string control"] = OSD.FromString("a\u0001b\u007fc");
            map["uuid"] = OSD.FromUUID(Ids.Id(0xabc));
            map["uuid zero"] = OSD.FromUUID(UUID.Zero);
            map["date"] = OSD.FromDate(new DateTime(2026, 12, 7, 13, 14, 15, 123, DateTimeKind.Utc));
            map["date epoch"] = OSD.FromDate(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            map["uri"] = OSD.FromUri(new Uri("http://example.test/a%20b?c=d&e=f"));
            map["binary"] = OSD.FromBinary(new byte[] { 0, 1, 2, 3, 250, 255 });
            map["binary empty"] = OSD.FromBinary(new byte[0]);
            map["vector3"] = OSD.FromVector3(new Vector3(1.5f, -2.25f, 3f));
            map["vector4"] = OSD.FromVector4(new Vector4(1, 2, 3, 4));
            map["quaternion"] = OSD.FromQuaternion(new Quaternion(0, 0, 0.7071068f, 0.7071068f));
            map["color4"] = OSD.FromColor4(new Color4(0.25f, 0.5f, 0.75f, 1f));
            map["implicit uint"] = (OSD)(uint)7;
            map["implicit float"] = (OSD)1.5f;
            map["array empty"] = new OSDArray();
            map["map empty"] = new OSDMap();
            OSDArray nested = new OSDArray();
            nested.Add(OSD.FromInteger(1));
            nested.Add(new OSDArray { OSD.FromString("x"), new OSDMap { ["k"] = OSD.FromBoolean(true) } });
            nested.Add(new OSD());
            map["array"] = nested;
            map["key with <special> & \"chars\""] = OSD.FromString("v");
            return map;
        }

        private static string Describe(OSD osd)
        {
            return osd == null ? "null" : ObjectDump.Of(osd, "Type");
        }

        private static string Try(Func<string> action)
        {
            try
            {
                return action();
            }
            catch (Exception e)
            {
                return "EXCEPTION " + e.GetType().FullName + "\n";
            }
        }

        private static string Hexed(byte[] bytes)
        {
            return ObjectDump.Hex(bytes, bytes.Length);
        }

        private static readonly (string Name, Func<OSD, string> Write, Func<string, OSD> Read)[] Formats =
        {
            ("xml", osd => OSDParser.SerializeLLSDXmlString(osd) + "\n", text => OSDParser.DeserializeLLSDXml(text)),
            ("xml bytes", osd => Hexed(OSDParser.SerializeLLSDXmlBytes(osd)), null),
            ("xml inner", osd => OSDParser.SerializeLLSDInnerXmlString(osd) + "\n", null),
            ("binary with header", osd => Hexed(OSDParser.SerializeLLSDBinary(osd)), null),
            ("binary without header", osd => Hexed(OSDParser.SerializeLLSDBinary(osd, false)), null),
            ("notation", osd => OSDParser.SerializeLLSDNotation(osd) + "\n", text => OSDParser.DeserializeLLSDNotation(text)),
            ("notation formatted", osd => OSDParser.SerializeLLSDNotationFormatted(osd) + "\n", null),
            ("json", osd => OSDParser.SerializeJsonString(osd) + "\n", text => OSDParser.DeserializeJson(text)),
        };

        [Test]
        public void EveryValueTypeIsWrittenInEveryFormat()
        {
            OSDMap tree = EveryType();
            StringBuilder text = new StringBuilder();
            foreach (var format in Formats)
            {
                text.Append("--- ").Append(format.Name).Append(", the whole tree\n").Append(Try(() => format.Write(tree)));
                foreach (string key in tree.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    OSDMap one = new OSDMap { [key] = tree[key] };
                    text.Append("--- ").Append(format.Name).Append(", ").Append(key).Append('\n').Append(Try(() => format.Write(one)));
                }
            }
            Golden.CheckText("libremetaverse/llsd/every-type.written.txt", text.ToString());
        }

        [Test]
        public void EveryValueTypeIsReadBackAsRecorded()
        {
            OSDMap tree = EveryType();
            StringBuilder text = new StringBuilder();
            foreach (var format in Formats.Where(f => f.Read != null))
            {
                text.Append("--- ").Append(format.Name).Append(", the whole tree\n").Append(Try(() => Describe(format.Read(format.Write(tree)))));
                foreach (string key in tree.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    OSDMap one = new OSDMap { [key] = tree[key] };
                    text.Append("--- ").Append(format.Name).Append(", ").Append(key).Append('\n').Append(Try(() => Describe(format.Read(format.Write(one)))));
                }
            }
            text.Append("--- binary, the whole tree\n").Append(Try(() => Describe(OSDParser.DeserializeLLSDBinary(OSDParser.SerializeLLSDBinary(tree)))));
            text.Append("--- by the format sniffer, xml\n").Append(Try(() => Describe(OSDParser.Deserialize(OSDParser.SerializeLLSDXmlBytes(tree)))));
            text.Append("--- by the format sniffer, binary\n").Append(Try(() => Describe(OSDParser.Deserialize(OSDParser.SerializeLLSDBinary(tree)))));
            foreach (string key in tree.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                OSDMap one = new OSDMap { [key] = tree[key] };
                text.Append("--- binary, ").Append(key).Append('\n').Append(Try(() => Describe(OSDParser.DeserializeLLSDBinary(OSDParser.SerializeLLSDBinary(one)))));
            }
            Golden.CheckText("libremetaverse/llsd/every-type.read.txt", text.ToString());
        }

        private static readonly string[] Documents =
        {
            "<llsd><undef/></llsd>",
            "<llsd><map><key>a</key><integer>5</integer><key>b</key><integer/><key>c</key><string/><key>d</key><real/><key>e</key><uuid/><key>f</key><date/><key>g</key><binary/><key>h</key><uri/><key>i</key><boolean/></map></llsd>",
            "<llsd><array><boolean>true</boolean><boolean>1</boolean><boolean>false</boolean><boolean>0</boolean><boolean>TRUE</boolean><boolean>yes</boolean></array></llsd>",
            "<llsd><array><real>nan</real><real>NaN</real><real>inf</real><real>-inf</real><real>1e3</real><real>1,5</real><real> 2.5 </real><real>abc</real></array></llsd>",
            "<llsd><array><integer>2147483648</integer><integer>-2147483649</integer><integer>1.9</integer><integer> 7 </integer><integer>0x10</integer><integer>abc</integer></array></llsd>",
            "<llsd><array><date>2026-12-07T13:14:15.5Z</date><date>2026-12-07T13:14:15</date><date>2026-12-07</date><date>garbage</date><date>1970-01-01T00:00:00Z</date></array></llsd>",
            "<llsd><array><uuid>00000000-0000-4000-8000-000000000abc</uuid><uuid>not-a-uuid</uuid><uuid>{00000000-0000-4000-8000-000000000abc}</uuid></array></llsd>",
            "<llsd><array><binary encoding=\"base64\">AAECA/r/</binary><binary>AAECA/r/</binary><binary encoding=\"base64\">!!!</binary><binary encoding=\"base16\">0001</binary></array></llsd>",
            "<llsd><string>entity &amp; &lt; &gt; &quot; &#233; &#x4e2d; &#x1F600;</string></llsd>",
            "<llsd><string><![CDATA[<raw> & text]]></string></llsd>",
            "<llsd><map><key>dup</key><integer>1</integer><key>dup</key><integer>2</integer></map></llsd>",
            "<llsd><map><key/><integer>1</integer></map></llsd>",
            "<llsd><array><integer>1</integer><unknown>x</unknown></array></llsd>",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<llsd>\n  <map>\n    <key>x</key>\n    <integer> 3 </integer>\n  </map>\n</llsd>\n",
            "\ufeff<llsd><integer>1</integer></llsd>",
            "<llsd/>",
            "<llsd></llsd>",
            "<notllsd><integer>1</integer></notllsd>",
            "not xml at all",
            "",
            "<llsd><map><key>a</key><map><key>b</key><array><integer>1</integer></array></map></map></llsd>",
            "<!DOCTYPE llsd [<!ENTITY x \"boom\">]><llsd><string>&x;</string></llsd>",
        };

        public static IEnumerable<int> DocumentNumbers()
        {
            return Enumerable.Range(0, Documents.Length);
        }

        [Test]
        public void XmlDocumentsAreReadAsRecorded()
        {
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < Documents.Length; i++)
            {
                text.Append("=== ").Append(i).Append(": ").Append(Documents[i].Replace("\n", "\\n")).Append('\n');
                try
                {
                    text.Append(Describe(OSDParser.DeserializeLLSDXml(Documents[i])));
                }
                catch (Exception e)
                {
                    text.Append("EXCEPTION ").Append(e.GetType().FullName).Append('\n');
                }
            }
            Golden.CheckText("libremetaverse/llsd/xml-documents.read.txt", text.ToString());
        }

        [Test]
        public void NotationAndJsonDocumentsAreReadAsRecorded()
        {
            string[] notation =
            {
                "!", "true", "false", "i5", "i-7", "r3.5", "r1e3", "rnan", "u00000000-0000-4000-8000-000000000abc", "'single'", "\"double \\\" quote\"", "s(5)\"hello\"",
                "b64\"AAECA/r/\"", "b16\"0001ff\"", "d\"2026-12-07T13:14:15.5Z\"", "l\"http://example.test/\"", "[i1,i2,[i3]]", "{'a':i1,'b':[!,'x'],'c':{'d':r2.5}}", "[", "{'a'}", "x", "",
                "\"unicode \u00e9\u4e2d\"", "{'':i1}", "[i1,]", "i99999999999",
            };
            string[] json =
            {
                "null", "true", "false", "5", "-7", "3.5", "1e3", "\"text\"", "\"\\u00e9\\u4e2d\\ud83d\\ude00\"", "[1,2,[3]]", "{\"a\":1,\"b\":[null,\"x\"],\"c\":{\"d\":2.5}}", "[", "{\"a\"}", "", "5000000000", "{\"a\":1,\"a\":2}",
                "  { \"x\" : [ 1 , 2 ] }  ", "01", "'single'",
            };
            StringBuilder text = new StringBuilder();
            foreach (string item in notation)
            {
                text.Append("=== notation: ").Append(item).Append('\n');
                try { text.Append(Describe(OSDParser.DeserializeLLSDNotation(item))); }
                catch (Exception e) { text.Append("EXCEPTION ").Append(e.GetType().FullName).Append('\n'); }
            }
            foreach (string item in json)
            {
                text.Append("=== json: ").Append(item).Append('\n');
                try { text.Append(Describe(OSDParser.DeserializeJson(item))); }
                catch (Exception e) { text.Append("EXCEPTION ").Append(e.GetType().FullName).Append('\n'); }
            }
            Golden.CheckText("libremetaverse/llsd/notation-and-json.read.txt", text.ToString());
        }

        [Test]
        public void BinaryDocumentsAreReadAsRecorded()
        {
            byte[][] documents =
            {
                new byte[0],
                Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n!"),
                Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n{\0\0\0\x01k\0\0\0\x01ai\0\0\0\x05}"),
                Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n["),
                Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n[\0\0\0\x02i\0\0\0\x01i\0\0\0\x02]"),
                Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\ns\0\0\0\x05hi"),
                Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\nz"),
                new byte[] { 0x69, 0, 0, 0, 5 },
                Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\nb\xff\xff\xff\xffxx"),
                Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\nr\x40\x09\x21\xfb\x54\x44\x2d\x18"),
                Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\nd\0\0\0\0\0\0\xf0\x3f"),
                Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\nu0123456789abcdef"),
                Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n1"),
                Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n0"),
            };
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < documents.Length; i++)
            {
                text.Append("=== ").Append(i).Append(": ").Append(BitConverter.ToString(documents[i])).Append('\n');
                try { text.Append(Describe(OSDParser.DeserializeLLSDBinary(documents[i]))); }
                catch (Exception e) { text.Append("EXCEPTION ").Append(e.GetType().FullName).Append('\n'); }
            }
            Golden.CheckText("libremetaverse/llsd/binary-documents.read.txt", text.ToString());
        }

        private static string Envelope(params OSD[] events)
        {
            // EventQueueGetModule: { events: [...], id: n }, as XML
            OSDArray array = new OSDArray();
            foreach (OSD one in events) array.Add(one);
            OSDMap response = new OSDMap();
            response.Add("events", array);
            response.Add("id", new OSDInteger(42));
            return OSDParser.SerializeLLSDXmlString(response);
        }

        [Test]
        public void EventQueueMessages()
        {
            IPEndPoint sim = new IPEndPoint(IPAddress.Parse("192.0.2.17"), 9101);
            Vector3 position = new Vector3(255.5f, 128f, 40.125f);
            StringBuilder text = new StringBuilder();
            void Add(string name, params OSD[] events)
            {
                text.Append("=== ").Append(name).Append('\n').Append(Envelope(events)).Append('\n');
            }

            Add("EnableSimulator", EventQueueHelper.EnableSimulator(Utils.UIntsToLong(256000, 256256), sim));
            Add("DisableSimulator", EventQueueHelper.DisableSimulator(Utils.UIntsToLong(256000, 256256)));
            Add("CrossedRegion", EventQueueHelper.CrossRegion(Utils.UIntsToLong(256256, 256000), position, new Vector3(1, 0, 0), sim, "https://sim.example.test:9101/CAPS/0123456789/", Ids.Id(1), Ids.Id(2)));
            Add("TeleportFinish", EventQueueHelper.TeleportFinishEvent(Utils.UIntsToLong(256256, 256000), 21, sim, 4, 16, "https://sim.example.test:9101/CAPS/0123456789/", Ids.Id(1)));
            Add("EstablishAgentCommunication", EventQueueHelper.EstablishAgentCommunication(Ids.Id(1), "192.0.2.17:9101", "https://sim.example.test:9101/CAPS/0123456789/"));
            Add("ScriptRunningReply", EventQueueHelper.ScriptRunningReplyEvent(Ids.Id(3), Ids.Id(4), true, false));
            Add("InstantMessage", EventQueueHelper.InstantMessage(Ids.Id(1), "hi \u00e9", Ids.Id(2), "Test Resident", 0, 1700000000, false, 1, position, 0, Ids.Id(5), false, new byte[] { 1, 2, 3 }, true, 0, true));
            Add("ChatterBoxInvitation", EventQueueHelper.ChatterboxInvitation(Ids.Id(6), "Group \u4e2d", Ids.Id(1), "welcome", Ids.Id(2), "Test Resident", 15, 1700000000, false, 1, position, 0, Ids.Id(5), true, new byte[0]));
            Add("ChatterBoxSessionAgentListUpdates", EventQueueHelper.ChatterBoxSessionAgentListUpdates(Ids.Id(6), Ids.Id(1), true, false, true, (byte)InstantMessageDialog.SessionGroupStart),
                EventQueueHelper.ChatterBoxSessionAgentListUpdates(Ids.Id(6), Ids.Id(2), false, true, false, (byte)InstantMessageDialog.SessionDrop),
                EventQueueHelper.ChatterBoxSessionAgentListUpdates(Ids.Id(6), Ids.Id(3), true, true, true, 0));
            Add("ObjectPhysicsProperties", EventQueueHelper.PartPhysicsProperties(5001, 2, 1000f, 0.5f, 0.25f, 1f));

            AgentGroupDataUpdatePacket groups = new AgentGroupDataUpdatePacket();
            groups.AgentData.AgentID = Ids.Id(1);
            groups.GroupData = new AgentGroupDataUpdatePacket.GroupDataBlock[2];
            for (int i = 0; i < 2; i++)
            {
                groups.GroupData[i] = new AgentGroupDataUpdatePacket.GroupDataBlock
                {
                    GroupID = Ids.Id(0x60 + i),
                    GroupPowers = 0x7fffffffffffffffUL - (ulong)i,
                    AcceptNotices = i == 0,
                    GroupInsigniaID = Ids.Id(0x70 + i),
                    Contribution = 10 * i,
                    GroupName = Utils.StringToBytes("Group " + i)
                };
            }
            Add("AgentGroupDataUpdate", EventQueueHelper.GroupMembership(groups));

            ParcelPropertiesMessage parcel = (ParcelPropertiesMessage)new Filler(FillMode.Full, Filler.PublicMembers).Make(typeof(ParcelPropertiesMessage));
            parcel.Bitmap = new byte[512];
            for (int i = 0; i < parcel.Bitmap.Length; i++) parcel.Bitmap[i] = (byte)(i % 3 == 0 ? 255 : 0);
            parcel.AABBMin = new Vector3(0, 0, 0);
            parcel.AABBMax = new Vector3(64, 64, 100);
            parcel.RequestResult = ParcelResult.Single;
            parcel.Status = ParcelStatus.Leased;
            parcel.ParcelFlags = ParcelFlags.AllowFly | ParcelFlags.AllowOtherScripts | ParcelFlags.UseBanList;
            parcel.LandingType = LandingType.LandingPoint;
            parcel.Category = ParcelCategory.Educational;
            parcel.ClaimDate = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            Add("ParcelProperties", EventQueueHelper.ParcelProperties(parcel, 7, true));

            Golden.CheckText("libremetaverse/llsd/event-queue.txt", text.ToString());
        }

        [Test]
        public void LindenMessagesTheRegionReads()
        {
            StringBuilder text = new StringBuilder();

            ParcelPropertiesUpdateMessage update = (ParcelPropertiesUpdateMessage)new Filler(FillMode.Full, Filler.PublicMembers).Make(typeof(ParcelPropertiesUpdateMessage));
            update.Landing = LandingType.Direct;
            update.Category = ParcelCategory.Gaming;
            OSDMap serialized = update.Serialize();
            text.Append("--- ParcelPropertiesUpdate written\n").Append(OSDParser.SerializeLLSDXmlString(serialized)).Append('\n');
            ParcelPropertiesUpdateMessage read = new ParcelPropertiesUpdateMessage();
            read.Deserialize(serialized);
            text.Append("--- ParcelPropertiesUpdate read back\n").Append(ObjectDump.Of(read));

            ObjectMediaNavigateMessage navigate = new ObjectMediaNavigateMessage { PrimID = Ids.Id(3), Face = 2, URL = "http://example.test/page?x=1&y=2" };
            OSDMap navigateMap = navigate.Serialize();
            text.Append("--- ObjectMediaNavigate written\n").Append(OSDParser.SerializeLLSDXmlString(navigateMap)).Append('\n');
            ObjectMediaNavigateMessage navigateRead = new ObjectMediaNavigateMessage();
            navigateRead.Deserialize(navigateMap);
            text.Append("--- ObjectMediaNavigate read back\n").Append(ObjectDump.Of(navigateRead));

            ObjectMediaMessage request = new ObjectMediaMessage { Request = new ObjectMediaRequest { PrimID = Ids.Id(3), Verb = "GET" } };
            OSDMap requestMap = request.Serialize();
            text.Append("--- ObjectMedia request written\n").Append(OSDParser.SerializeLLSDXmlString(requestMap)).Append('\n');
            ObjectMediaMessage requestRead = new ObjectMediaMessage();
            requestRead.Deserialize(requestMap);
            text.Append("--- ObjectMedia request read back\n").Append(ObjectDump.Of(requestRead));

            MediaEntry entry = (MediaEntry)new Filler(FillMode.Full, Filler.PublicMembers).Make(typeof(MediaEntry));
            ObjectMediaResponse response = new ObjectMediaResponse { PrimID = Ids.Id(3), Version = "x-mv:0000000016/" + Ids.Id(1), FaceMedia = new MediaEntry[] { entry, null, new MediaEntry() } };
            OSDMap responseMap = response.Serialize();
            text.Append("--- ObjectMedia response written\n").Append(OSDParser.SerializeLLSDXmlString(responseMap)).Append('\n');
            ObjectMediaResponse responseRead = new ObjectMediaResponse();
            responseRead.Deserialize(responseMap);
            text.Append("--- ObjectMedia response read back\n").Append(ObjectDump.Of(responseRead));

            ObjectMediaUpdate mediaUpdate = new ObjectMediaUpdate { PrimID = Ids.Id(3), Verb = "UPDATE", FaceMedia = new MediaEntry[] { entry, null } };
            OSDMap updateMap = new ObjectMediaMessage { Request = mediaUpdate }.Serialize();
            text.Append("--- ObjectMedia update written\n").Append(OSDParser.SerializeLLSDXmlString(updateMap)).Append('\n');
            ObjectMediaMessage updateRead = new ObjectMediaMessage();
            updateRead.Deserialize(updateMap);
            text.Append("--- ObjectMedia update read back\n").Append(ObjectDump.Of(updateRead));

            Golden.CheckText("libremetaverse/llsd/linden-messages.txt", text.ToString());
        }
    }
}
