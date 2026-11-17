using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml.Serialization;
using NUnit.Framework;
using Halcyon.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// What the offline-message exchange does with a <c>binaryBucket</c> that is not valid base64 (brief 33, hypothesis 4).
    /// The website toolkit's offline page returns the stored column text inside <c>&lt;binaryBucket&gt;</c>, and
    /// <c>OfflineMessageModule.RetrieveInstantMessages</c> reads the reply with <c>XmlSerializer</c> the way
    /// <c>SynchronousRestObjectPoster</c> does, which turns an <see cref="InvalidOperationException"/> into a null list.
    /// A grid whose database ran in non-strict mode kept only the first 45 characters of a group notice's bucket.
    /// </summary>
    [TestFixture]
    public class OfflineBucketTransportTests
    {
        // 48 bytes: FF 00 00 00, a notice id, then more; 64 characters.
        private const string BucketOf48Bytes = "/wAAAH2ZmvCI0EW4rSDw8mFiXVYBFAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

        private static string Reply(params string[] buckets)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?><ArrayOfGridInstantMessage xmlns:xsi=\"https://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"https://www.w3.org/2001/XMLSchema\">");
            foreach (string bucket in buckets)
            {
                sb.Append("<GridInstantMessage xmlns:xsd=\"https://www.w3.org/2001/XMLSchema\" xmlns:xsi=\"https://www.w3.org/2001/XMLSchema-instance\">")
                  .Append("<fromAgentID>11111111-1111-1111-1111-111111111111</fromAgentID><fromAgentName>A B</fromAgentName>")
                  .Append("<toAgentID>22222222-2222-2222-2222-222222222222</toAgentID><dialog>32</dialog><fromGroup>true</fromGroup>")
                  .Append("<message>Subject|Body</message><imSessionID>33333333-3333-3333-3333-333333333333</imSessionID><offline>1</offline>")
                  .Append("<Position><X>1</X><Y>2</Y><Z>3</Z></Position>")
                  .Append("<binaryBucket>").Append(bucket).Append("</binaryBucket>")
                  .Append("<ParentEstateID>1</ParentEstateID><RegionID>44444444-4444-4444-4444-444444444444</RegionID><timestamp>1700000000</timestamp>")
                  .Append("</GridInstantMessage>");
            }
            sb.Append("</ArrayOfGridInstantMessage>");
            return sb.ToString();
        }

        /// <summary>The call RetrieveInstantMessages makes, reduced to what it does with the reply.</summary>
        private static List<GridInstantMessage> Deserialize(string xml)
        {
            try
            {
                var serializer = new XmlSerializer(typeof(List<GridInstantMessage>));
                return (List<GridInstantMessage>)serializer.Deserialize(new StringReader(xml));
            }
            catch (InvalidOperationException)
            {
                return null; // what SynchronousRestObjectPoster does with a reply it cannot read
            }
        }

        [Test]
        public void AValidBase64BucketIsReadBack()
        {
            var list = Deserialize(Reply(BucketOf48Bytes));
            Assert.That(list, Is.Not.Null);
            Assert.That(list, Has.Count.EqualTo(1));
            Assert.That(list[0].binaryBucket, Has.Length.EqualTo(48));
        }

        [Test]
        public void ABucketCutToFortyFourCharactersIsReadBack()
        {
            var list = Deserialize(Reply(BucketOf48Bytes.Substring(0, 44)));
            Assert.That(list, Is.Not.Null);
            Assert.That(list[0].binaryBucket, Has.Length.EqualTo(33));
        }

        [Test]
        public void ABucketCutToFortyFiveCharactersIsStillReadBackAndTheRestOfTheReplyIsNotLost()
        {
            // Hypothesis 4 of brief 33, refuted: 45 characters is not a whole number of base64 quanta, and
            // XmlSerializer still reads it (the dangling character is dropped); nothing else in the reply is lost.
            var list = Deserialize(Reply(BucketOf48Bytes.Substring(0, 45), BucketOf48Bytes));
            Assert.That(list, Is.Not.Null);
            Assert.That(list, Has.Count.EqualTo(2));
            Assert.That(list[0].binaryBucket, Has.Length.EqualTo(33), "the dangling character is dropped");
            Assert.That(list[0].binaryBucket, Is.EqualTo(list[1].binaryBucket.AsSpan(0, 33).ToArray()));
            Assert.That(list[1].binaryBucket, Has.Length.EqualTo(48));
        }

        [TestCase(46)]
        [TestCase(47)]
        public void ALongerCutIsReadBackToo(int characters)
        {
            var list = Deserialize(Reply(BucketOf48Bytes.Substring(0, characters)));
            Assert.That(list, Is.Not.Null);
            Assert.That(list[0].binaryBucket.Length, Is.GreaterThanOrEqualTo(33));
        }

        [Test]
        public void AnUnescapedAmpersandInOneMessageMakesTheWholeReplyUnreadable()
        {
            // A finding about the website toolkit's offline page (brief 33), pinned so nobody is surprised: it stores the message
            // with "<" replaced by "&lt;" and writes it back into the reply as it is stored, so a "&" typed by the sender is
            // written raw and the reply is not well-formed XML. The region reads it with XmlSerializer, which throws, the
            // retrieval treats that as "nothing stored", and none of the agent's offline messages arrives.
            string reply = Reply(BucketOf48Bytes, BucketOf48Bytes).Replace("<message>Subject|Body</message>", "<message>Tom & Jerry</message>");

            Assert.That(Deserialize(reply), Is.Null);
            Assert.That(Deserialize(Reply(BucketOf48Bytes, BucketOf48Bytes).Replace("<message>Subject|Body</message>", "<message>Tom &amp; Jerry &lt;b></message>"))[0].message, Is.EqualTo("Tom & Jerry <b>"));
        }
    }
}
