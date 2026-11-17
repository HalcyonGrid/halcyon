using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Serialization;
using Halcyon.ImBridge.Offline;
using NUnit.Framework;
using Halcyon.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// The wire of the region's two offline URLs (brief 41 stage 0 hypothesis H5, stage 1 item 4). The fixtures are the exact bytes the region's offline client
    /// (<c>LegacyOfflineClient</c>, what <c>OfflineMessageModule</c> uses for <c>OfflineMessageURL</c>) writes for <c>SaveMessage</c> and <c>RetrieveMessages</c>, captured by
    /// running that client against a listener: <c>text/xml</c>, a UTF-8 byte order mark, <c>XmlSerializer</c>'s element names and namespace declarations, the id of an
    /// agent as <c>&lt;UUID&gt;&lt;Guid&gt;</c>, a base64 <c>binaryBucket</c>, a <c>Position</c> with <c>X</c>, <c>Y</c> and <c>Z</c> children. The replies are what the module accepts: it deserialises
    /// <c>bool</c> and <c>List&lt;GridInstantMessage&gt;</c> with <c>XmlSerializer</c>, so the tests read the bridge's reply back the same way.
    /// </summary>
    [TestFixture]
    public class GridImXmlTests
    {
        private static byte[] Fixture(string name)
        {
            return File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", name));
        }

        [Test]
        public void TheBytesARegionWritesForSaveMessageAreParsedByteOrderMarkAndAll()
        {
            byte[] body = Fixture("SaveMessage.body");
            Assert.That(body[..3], Is.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }), "the fixture is the real bytes: they start with a UTF-8 byte order mark");

            Assert.That(GridImXml.TryParse(body, out SavedIm im), Is.True);
            Assert.That(im.FromAgentId, Is.EqualTo(Guid.Parse("11111111-2222-3333-4444-555555555555")));
            Assert.That(im.ToAgentId, Is.EqualTo(Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")));
            Assert.That(im.FromAgentName, Is.EqualTo("Bob Builder"));
            Assert.That(im.Dialog, Is.EqualTo(0));
            Assert.That(im.FromGroup, Is.False);
            Assert.That(im.Message, Is.EqualTo("hi & <you> \U0001F600 \"q\""), "entities come out unescaped and an emoji comes out whole");
            Assert.That(im.ImSessionId, Is.EqualTo(Guid.Parse("bbbbbbbb-9999-ffff-9999-bbbbbbbbbbbb")));
        }

        [Test]
        public void TheFixtureIsWhatTheRegionsOwnSerialiserReadsBackSoTheParserAndTheRegionAgreeOnTheFields()
        {
            using (MemoryStream stream = new MemoryStream(Fixture("SaveMessage.body")))
            {
                GridInstantMessage im = (GridInstantMessage)new XmlSerializer(typeof(GridInstantMessage)).Deserialize(stream);
                Assert.That(GridImXml.TryParse(Fixture("SaveMessage.body"), out SavedIm ours), Is.True);
                Assert.That(ours.FromAgentId, Is.EqualTo(im.fromAgentID));
                Assert.That(ours.ToAgentId, Is.EqualTo(im.toAgentID));
                Assert.That(ours.Message, Is.EqualTo(im.message));
                Assert.That(ours.FromAgentName, Is.EqualTo(im.fromAgentName));
                Assert.That(ours.Dialog, Is.EqualTo(im.dialog));
            }
        }

        [Test]
        public void ARetrieveMessagesBodyIsTheAgentIdTheRegionWritesAndTheBridgeNeverNeedsToReadIt()
        {
            string text = Encoding.UTF8.GetString(Fixture("RetrieveMessages.body"));
            Assert.That(text, Does.Contain("<UUID").And.Contain("<Guid>aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</Guid>"));
        }

        [TestCase("a DTD with an entity", "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e \"boom\">]><GridInstantMessage><fromAgentID>11111111-2222-3333-4444-555555555555</fromAgentID><toAgentID>aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</toAgentID><dialog>0</dialog><message>&e;</message></GridInstantMessage>")]
        [TestCase("a missing message", "<GridInstantMessage><fromAgentID>11111111-2222-3333-4444-555555555555</fromAgentID><toAgentID>aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</toAgentID><dialog>0</dialog></GridInstantMessage>")]
        [TestCase("a missing sender", "<GridInstantMessage><toAgentID>aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</toAgentID><dialog>0</dialog><message>x</message></GridInstantMessage>")]
        [TestCase("an id that is not a UUID", "<GridInstantMessage><fromAgentID>not-an-id</fromAgentID><toAgentID>aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</toAgentID><dialog>0</dialog><message>x</message></GridInstantMessage>")]
        [TestCase("a dialog out of range", "<GridInstantMessage><fromAgentID>11111111-2222-3333-4444-555555555555</fromAgentID><toAgentID>aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</toAgentID><dialog>300</dialog><message>x</message></GridInstantMessage>")]
        [TestCase("another root element", "<Other><fromAgentID>11111111-2222-3333-4444-555555555555</fromAgentID></Other>")]
        [TestCase("not XML", "this is not xml at all")]
        [TestCase("an empty body", "")]
        [TestCase("two roots", "<GridInstantMessage/><GridInstantMessage/>")]
        public void AHostileOrBrokenBodyIsRefusedAndNeverThrows(string what, string xml)
        {
            Assert.That(GridImXml.TryParse(Encoding.UTF8.GetBytes(xml), out SavedIm im), Is.False, what);
            Assert.That(im, Is.Null);
        }

        [Test]
        public void ABodyOverTheLimitIsRefusedWithoutBeingParsed()
        {
            string xml = "<GridInstantMessage><fromAgentID>11111111-2222-3333-4444-555555555555</fromAgentID><toAgentID>aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</toAgentID><dialog>0</dialog><message>"
                + new string('x', GridImXml.MaxBodyBytes) + "</message></GridInstantMessage>";
            Assert.That(GridImXml.TryParse(Encoding.UTF8.GetBytes(xml), out SavedIm _), Is.False);
        }

        [Test]
        public void BytesThatAreNotUtf8AreRefused()
        {
            byte[] bad = Encoding.UTF8.GetBytes("<GridInstantMessage><fromAgentID>11111111-2222-3333-4444-555555555555</fromAgentID><toAgentID>aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</toAgentID><dialog>0</dialog><message>ab</message></GridInstantMessage>");
            int at = Array.IndexOf(bad, (byte)'a');
            bad[at] = 0xFF;
            bad[at + 1] = 0xFE;
            Assert.That(GridImXml.TryParse(bad, out SavedIm _), Is.False);
        }

        [Test]
        public void ADeeplyNestedBodyIsRefusedNotLoadedWhole()
        {
            string nest = String.Concat(new string('<', 1)) + "GridInstantMessage>" + new StringBuilder().Insert(0, "<a>", 5000) + new StringBuilder().Insert(0, "</a>", 5000) + "</GridInstantMessage>";
            Assert.That(GridImXml.TryParse(Encoding.UTF8.GetBytes(nest), out SavedIm _), Is.False);
        }

        [Test]
        public void TheBooleanReplyIsWhatTheRegionsSerialiserReadsAsTrueAndAsFalse()
        {
            foreach (bool value in new[] { true, false })
            {
                using (MemoryStream reply = new MemoryStream(GridImXml.BooleanReply(value)))
                    Assert.That((bool)new XmlSerializer(typeof(bool)).Deserialize(reply), Is.EqualTo(value));
            }
        }

        [Test]
        public void TheEmptyListReplyIsWhatTheRegionsSerialiserReadsAsNoMessages()
        {
            using (MemoryStream reply = new MemoryStream(GridImXml.EmptyMessageList()))
            {
                List<GridInstantMessage> list = (List<GridInstantMessage>)new XmlSerializer(typeof(List<GridInstantMessage>)).Deserialize(reply);
                Assert.That(list, Is.Empty);
            }
        }

        // ---- the whole message (stage 2: the service upstream and a phone's message to an offline avatar) ------------------------------------------------------------

        [Test]
        public void TheWholeOfTheFixtureIsReadFieldByField()
        {
            Assert.That(GridImXml.TryParseFull(Fixture("SaveMessage.body"), out OfflineIm im), Is.True);

            Assert.That(im.FromAgentId, Is.EqualTo(Guid.Parse("11111111-2222-3333-4444-555555555555")));
            Assert.That(im.FromAgentName, Is.EqualTo("Bob Builder"));
            Assert.That(im.ToAgentId, Is.EqualTo(Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")));
            Assert.That(im.Dialog, Is.EqualTo((byte)0));
            Assert.That(im.FromGroup, Is.False);
            Assert.That(im.Message, Is.EqualTo("hi & <you> \U0001F600 \"q\""));
            Assert.That(im.ImSessionId, Is.EqualTo(Guid.Parse("bbbbbbbb-9999-ffff-9999-bbbbbbbbbbbb")));
            Assert.That(im.Offline, Is.EqualTo((byte)1));
            Assert.That(im.BinaryBucket, Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(im.ParentEstateId, Is.EqualTo(1u));
            Assert.That(im.RegionId, Is.EqualTo(Guid.Parse("99999999-8888-7777-6666-555555555555")));
            Assert.That(im.Timestamp, Is.EqualTo(1700000000u));
            Assert.That((im.X, im.Y, im.Z), Is.EqualTo((1f, 2f, 3f)));
        }

        [Test]
        public void AnIMWithOnlyTheRequiredFieldsGetsDefaultsForTheRest()
        {
            string xml = "<GridInstantMessage><fromAgentID>11111111-2222-3333-4444-555555555555</fromAgentID><toAgentID>aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</toAgentID><dialog>0</dialog><message>x</message></GridInstantMessage>";

            Assert.That(GridImXml.TryParseFull(Encoding.UTF8.GetBytes(xml), out OfflineIm im), Is.True);
            Assert.That(im.BinaryBucket, Is.Empty);
            Assert.That(im.Timestamp, Is.EqualTo(0u));
            Assert.That(im.RegionId, Is.EqualTo(Guid.Empty));
            Assert.That(im.FromAgentName, Is.EqualTo(String.Empty));
        }

        [TestCase("a bucket that is not base64", "<binaryBucket>***</binaryBucket>")]
        [TestCase("a timestamp that is not a number", "<timestamp>soon</timestamp>")]
        [TestCase("a timestamp out of range", "<timestamp>99999999999</timestamp>")]
        [TestCase("an estate id that is negative", "<ParentEstateID>-1</ParentEstateID>")]
        [TestCase("an offline byte out of range", "<offline>256</offline>")]
        [TestCase("a region id that is not a UUID", "<RegionID>nope</RegionID>")]
        [TestCase("a position that is not a number", "<Position><X>x</X><Y>2</Y><Z>3</Z></Position>")]
        public void AMalformedOptionalFieldRefusesTheWholeMessageForTheServiceInsteadOfStoringAGuess(string what, string field)
        {
            string xml = "<GridInstantMessage><fromAgentID>11111111-2222-3333-4444-555555555555</fromAgentID><toAgentID>aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</toAgentID><dialog>0</dialog><message>x</message>" + field + "</GridInstantMessage>";

            Assert.That(GridImXml.TryParseFull(Encoding.UTF8.GetBytes(xml), out OfflineIm im), Is.False, what);
            Assert.That(im, Is.Null);
        }

        [Test]
        public void ANonFiniteNumberInAPositionIsZeroNotAnErrorTheServiceCouldNotCarry()
        {
            string xml = "<GridInstantMessage><fromAgentID>11111111-2222-3333-4444-555555555555</fromAgentID><toAgentID>aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</toAgentID><dialog>0</dialog><message>x</message><Position><X>NaN</X><Y>Infinity</Y><Z>4</Z></Position></GridInstantMessage>";

            Assert.That(GridImXml.TryParseFull(Encoding.UTF8.GetBytes(xml), out OfflineIm im), Is.True);
            Assert.That((im.X, im.Y, im.Z), Is.EqualTo((0f, 0f, 4f)));
        }

        [Test]
        public void TheAgentOfARetrieveMessagesBodyIsReadFromTheFixtureAndAnythingElseIsRefused()
        {
            Assert.That(GridImXml.TryParseRetrieve(Fixture("RetrieveMessages.body"), out Guid agent), Is.True);
            Assert.That(agent, Is.EqualTo(Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")));

            foreach (string bad in new[] { "", "<UUID/>", "<UUID><Guid>not-a-guid</Guid></UUID>", "<UUID><Guid>00000000-0000-0000-0000-000000000000</Guid></UUID>", "<Other><Guid>aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</Guid></Other>",
                "<!DOCTYPE x [<!ENTITY e \"boom\">]><UUID><Guid>&e;</Guid></UUID>", "garbage" })
            {
                Assert.That(GridImXml.TryParseRetrieve(Encoding.UTF8.GetBytes(bad), out Guid none), Is.False, bad);
                Assert.That(none, Is.EqualTo(Guid.Empty));
            }
        }

        private static OfflineIm Sample(string text, string name = "Bob Builder")
        {
            return new OfflineIm(Guid.Parse("11111111-2222-3333-4444-555555555555"), name, Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"), 0, false, text, Guid.Parse("bbbbbbbb-9999-ffff-9999-bbbbbbbbbbbb"), 1,
                new byte[] { 1, 2, 3 }, 7, Guid.Parse("99999999-8888-7777-6666-555555555555"), 1700000000, 1.5f, 2.5f, 3.5f);
        }

        [Test]
        public void AListOfMessagesIsWhatTheRegionsSerialiserReadsBackWithEveryFieldAndAnAwkwardTextUnchanged()
        {
            string awkward = "Cafe & Co <b>\"hi\"</b> &amp; \U0001F600 é";
            byte[] reply = GridImXml.MessageList(new[] { Sample(awkward), Sample("second", "Carol É") });

            using (MemoryStream stream = new MemoryStream(reply))
            {
                List<GridInstantMessage> list = (List<GridInstantMessage>)new XmlSerializer(typeof(List<GridInstantMessage>)).Deserialize(stream);
                Assert.That(list.Select(m => m.message), Is.EqualTo(new[] { awkward, "second" }));
                Assert.That(list[1].fromAgentName, Is.EqualTo("Carol É"));
                Assert.That(list[0].fromAgentID, Is.EqualTo(Guid.Parse("11111111-2222-3333-4444-555555555555")));
                Assert.That(list[0].toAgentID, Is.EqualTo(Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")));
                Assert.That(list[0].imSessionID, Is.EqualTo(Guid.Parse("bbbbbbbb-9999-ffff-9999-bbbbbbbbbbbb")));
                Assert.That(list[0].offline, Is.EqualTo((byte)1));
                Assert.That(list[0].binaryBucket, Is.EqualTo(new byte[] { 1, 2, 3 }));
                Assert.That(list[0].ParentEstateID, Is.EqualTo(7u));
                Assert.That(list[0].RegionID, Is.EqualTo(Guid.Parse("99999999-8888-7777-6666-555555555555")));
                Assert.That(list[0].timestamp, Is.EqualTo(1700000000u));
                Assert.That(list[0].Position.X, Is.EqualTo(1.5f));
                Assert.That(list[0].Position.Z, Is.EqualTo(3.5f));
            }
        }

        [Test]
        public void ACharacterXmlCannotCarryInAStoredTextIsDroppedNotAnErrorThatLosesTheWholeList()
        {
            byte[] reply = GridImXml.MessageList(new[] { Sample("a\u0001b\ud800c"), Sample("fine") });

            using (MemoryStream stream = new MemoryStream(reply))
            {
                List<GridInstantMessage> list = (List<GridInstantMessage>)new XmlSerializer(typeof(List<GridInstantMessage>)).Deserialize(stream);
                Assert.That(list.Select(m => m.message), Is.EqualTo(new[] { "abc", "fine" }));
            }
        }

        [Test]
        public void ASaveBodyIsWhatTheRegionsSerialiserReadsAndTheBridgesOwnParserReadsBackAndTheAmpersandAsEntityOptionIsTheRegionsCompatRule()
        {
            OfflineIm im = Sample("Tom & Jerry <3");

            byte[] plain = GridImXml.SaveBody(im, false);
            byte[] compat = GridImXml.SaveBody(im, true);

            using (MemoryStream stream = new MemoryStream(plain))
            {
                GridInstantMessage read = (GridInstantMessage)new XmlSerializer(typeof(GridInstantMessage)).Deserialize(stream);
                Assert.That(read.message, Is.EqualTo("Tom & Jerry <3"));
                Assert.That(read.fromAgentID, Is.EqualTo(im.FromAgentId));
                Assert.That(read.Position.Y, Is.EqualTo(2.5f));
            }

            Assert.That(GridImXml.TryParseFull(plain, out OfflineIm back), Is.True);
            Assert.That(back.Message, Is.EqualTo("Tom & Jerry <3"));
            Assert.That(back.BinaryBucket, Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(GridImXml.TryParseFull(compat, out OfflineIm entity), Is.True);
            Assert.That(entity.Message, Is.EqualTo("Tom &amp; Jerry <3"), "what the region's OfflineMessageURLCompat = toolkit sends");
        }

        [Test]
        public void ABooleanReplyIsReadAsTheRegionReadsItAndAnythingElseIsNotAYes()
        {
            Assert.That(GridImXml.TryReadBooleanReply(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><boolean>true</boolean>"), out bool yes), Is.True);
            Assert.That(yes, Is.True);
            Assert.That(GridImXml.TryReadBooleanReply(Encoding.UTF8.GetBytes("<boolean>false</boolean>"), out bool no), Is.True);
            Assert.That(no, Is.False);

            foreach (string bad in new[] { "", "<boolean>maybe</boolean>", "<html>the page is down</html>", "<!DOCTYPE x [<!ENTITY e \"true\">]><boolean>&e;</boolean>", "not xml" })
            {
                Assert.That(GridImXml.TryReadBooleanReply(Encoding.UTF8.GetBytes(bad), out bool value), Is.False, bad);
                Assert.That(value, Is.False);
            }
        }
    }
}
