using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml.Serialization;
using Halcyon.ImBridge.Offline;
using NUnit.Framework;
using OpenSim.Framework;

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
    }
}
