using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.Chat;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>The numbers and the wire of chat relayed between regions (handoff brief 110 part 2): who a speaker reaches, and what a message may be.</summary>
    [TestFixture]
    public class ChatRelayRulesTests
    {
        [Test]
        public void AMiddleOfTheRegionSayReachesNoNeighbour()
        {
            Assert.That(ChatRelayRules.NeighboursInRange(1000 * 256 + 128, 1000 * 256 + 128, 1000, 1000, 30), Is.Empty);
        }

        [Test]
        public void ASpeakerBesideABorderReachesTheOneNeighbour()
        {
            Assert.That(ChatRelayRules.NeighboursInRange(1000 * 256 + 251, 1000 * 256 + 128, 1000, 1000, 30), Is.EqualTo(new[] { (1, 0) }));
            Assert.That(ChatRelayRules.NeighboursInRange(1000 * 256 + 3, 1000 * 256 + 128, 1000, 1000, 30), Is.EqualTo(new[] { (-1, 0) }));
        }

        [Test]
        public void ASpeakerNearACornerReachesThreeNeighbours()
        {
            List<(int Dx, int Dy)> reached = ChatRelayRules.NeighboursInRange(1000 * 256 + 254, 1000 * 256 + 254, 1000, 1000, 30);

            Assert.That(reached, Is.EquivalentTo(new[] { (1, 0), (0, 1), (1, 1) }));
        }

        [Test]
        public void ADistanceBeyondTheRegionWidthReachesTheEightNeighboursAndNeverFurther()
        {
            List<(int Dx, int Dy)> reached = ChatRelayRules.NeighboursInRange(1000 * 256 + 128, 1000 * 256 + 128, 1000, 1000, 5000);

            Assert.That(reached, Has.Count.EqualTo(8));
            Assert.That(reached.Select(r => Math.Max(Math.Abs(r.Dx), Math.Abs(r.Dy))), Has.All.EqualTo(1));
        }

        [Test]
        public void TheDistanceToANeighbourIsMeasuredToItsSquareHorizontally()
        {
            // 10 m from the border: a whisper (10 m) reaches it, 9.9 m of range does not
            double x = 1000 * 256 + 246, y = 1000 * 256 + 128;

            Assert.That(ChatRelayRules.NeighboursInRange(x, y, 1000, 1000, 10), Is.EqualTo(new[] { (1, 0) }));
            Assert.That(ChatRelayRules.NeighboursInRange(x, y, 1000, 1000, 9.9), Is.Empty);
            // diagonally: 10 m east of the corner's line and 10 m north makes 14.1 m
            Assert.That(ChatRelayRules.NeighboursInRange(1000 * 256 + 246, 1000 * 256 + 246, 1000, 1000, 14.0), Is.EquivalentTo(new[] { (1, 0), (0, 1) }));
            Assert.That(ChatRelayRules.NeighboursInRange(1000 * 256 + 246, 1000 * 256 + 246, 1000, 1000, 14.2), Is.EquivalentTo(new[] { (1, 0), (0, 1), (1, 1) }));
        }

        [Test]
        public void TheEdgeOfTheGridHasNoNeighbourBeyondIt()
        {
            Assert.That(ChatRelayRules.NeighboursInRange(250, 250, 0, 0, 100), Is.EquivalentTo(new[] { (1, 0), (0, 1), (1, 1) }));
        }

        [Test]
        public void NothingNotANumberOrNotRangedReachesAnyone()
        {
            Assert.That(ChatRelayRules.NeighboursInRange(double.NaN, 5, 1000, 1000, 100), Is.Empty);
            Assert.That(ChatRelayRules.NeighboursInRange(5, double.PositiveInfinity, 1000, 1000, 100), Is.Empty);
            Assert.That(ChatRelayRules.NeighboursInRange(256000 + 255, 256000 + 128, 1000, 1000, 0), Is.Empty);
            Assert.That(ChatRelayRules.NeighboursInRange(256000 + 255, 256000 + 128, 1000, 1000, -5), Is.Empty);
        }

        [TestCase(0, true)]
        [TestCase(1, true)]
        [TestCase(2, true)]
        [TestCase(3, true)]
        [TestCase(4, false)]    // typing
        [TestCase(5, false)]
        [TestCase(6, false)]    // debug
        [TestCase(7, false)]    // region
        [TestCase(8, false)]    // owner
        [TestCase(9, false)]    // direct
        [TestCase(255, false)]  // broadcast
        [TestCase(-1, false)]
        public void OnlyWhisperSayAndShoutCrossARegion(int type, bool carried)
        {
            Assert.That(ChatRelayRules.CarriesType(type), Is.EqualTo(carried));
        }

        private static ChatRelayMessage Good()
        {
            return new ChatRelayMessage
            {
                SenderRegion = Util.RegionHandleFromLocation(1000, 1000), TargetRegion = Util.RegionHandleFromLocation(1001, 1000), Type = 1, Channel = 0, Source = 1,
                Name = "Sally Speaker", Id = UUID.Random().ToString(), Owner = UUID.Random().ToString(), X = 256251, Y = 256128, Z = 30, Text = "hello",
            };
        }

        [Test]
        public void AGoodMessageGoesThroughTheWireAndComesBack()
        {
            ChatRelayMessage sent = Good();
            sent.Text = "héllo 世界 \U0001F600";
            sent.Destination = UUID.Random().ToString();

            ChatRelayMessage read = ChatRelayMessage.Parse(Encoding.UTF8.GetString(sent.ToBytes()));

            Assert.That(read, Is.Not.Null);
            Assert.That(read.Problem(), Is.Null);
            Assert.That(read.Text, Is.EqualTo(sent.Text));
            Assert.That(read.Destination, Is.EqualTo(sent.Destination));
            Assert.That(read.SenderRegion, Is.EqualTo(sent.SenderRegion));
            Assert.That(read.X, Is.EqualTo(sent.X));
        }

        [Test]
        public void AMemberALaterMinorAddsIsIgnored()
        {
            string body = Encoding.UTF8.GetString(Good().ToBytes()).TrimEnd('}') + ",\"sound\":{\"volume\":1}}";

            Assert.That(ChatRelayMessage.Parse(body)?.Problem(), Is.Null);
        }

        [TestCase("")]
        [TestCase("not json")]
        [TestCase("[]")]
        [TestCase("null")]
        [TestCase("{}")]
        [TestCase("{\"sender_region\":1}")]
        [TestCase("{\"sender_region\":\"x\",\"target_region\":2,\"type\":1,\"channel\":0,\"source\":1,\"name\":\"n\",\"id\":\"i\",\"owner\":\"o\",\"x\":1,\"y\":1,\"z\":1,\"text\":\"t\"}")]
        [TestCase("{\"sender_region\":1,\"target_region\":2,\"type\":1,\"channel\":0,\"source\":1,\"name\":\"n\",\"id\":\"i\",\"owner\":\"o\",\"x\":1e999,\"y\":1,\"z\":1,\"text\":\"t\"}")]
        [TestCase("{\"sender_region\":1,\"target_region\":2,\"type\":1,\"channel\":0,\"source\":1,\"name\":\"n\",\"id\":\"i\",\"owner\":\"o\",\"x\":\"NaN\",\"y\":1,\"z\":1,\"text\":\"t\"}")]
        [TestCase("{\"sender_region\":1,\"target_region\":2,\"type\":1,\"channel\":0,\"source\":1,\"name\":null,\"id\":\"i\",\"owner\":\"o\",\"x\":1,\"y\":1,\"z\":1,\"text\":\"t\"}")]
        public void ABodyThatIsNotAMessageIsNotRead(string body)
        {
            ChatRelayMessage read = ChatRelayMessage.Parse(body);

            Assert.That(read == null || read.Problem() != null, Is.True);
        }

        [Test]
        public void ABodyNestedTooDeepIsNotRead()
        {
            string deep = new string('[', 200) + new string(']', 200);
            string body = Encoding.UTF8.GetString(Good().ToBytes()).TrimEnd('}') + ",\"extra\":" + deep + "}";

            Assert.That(ChatRelayMessage.Parse(body), Is.Null);
        }

        [Test]
        public void EveryFieldIsBounded()
        {
            ChatRelayMessage m = Good();
            Assert.That(m.Problem(), Is.Null);

            m = Good(); m.Type = 4; Assert.That(m.Problem(), Is.EqualTo("type"));
            m = Good(); m.Type = 255; Assert.That(m.Problem(), Is.EqualTo("type"));
            m = Good(); m.Channel = 2147483647; Assert.That(m.Problem(), Is.EqualTo("channel"));
            m = Good(); m.Source = 0; Assert.That(m.Problem(), Is.EqualTo("source"));
            m = Good(); m.Source = 3; Assert.That(m.Problem(), Is.EqualTo("source"));
            m = Good(); m.Text = ""; Assert.That(m.Problem(), Is.EqualTo("text"));
            m = Good(); m.Text = new string('a', ChatRelayRules.TextBytes); Assert.That(m.Problem(), Is.Null);
            m = Good(); m.Text = new string('a', ChatRelayRules.TextBytes + 1); Assert.That(m.Problem(), Is.EqualTo("text"));
            // fewer characters than the limit, more bytes
            m = Good(); m.Text = new string('世', ChatRelayRules.TextBytes / 3 + 1); Assert.That(m.Problem(), Is.EqualTo("text"));
            m = Good(); m.Name = new string('n', ChatRelayRules.NameBytes + 1); Assert.That(m.Problem(), Is.EqualTo("name"));
            m = Good(); m.Id = "nope"; Assert.That(m.Problem(), Is.EqualTo("id"));
            m = Good(); m.Owner = ""; Assert.That(m.Problem(), Is.EqualTo("id"));
            m = Good(); m.Destination = "nope"; Assert.That(m.Problem(), Is.EqualTo("destination"));
            m = Good(); m.X = double.NaN; Assert.That(m.Problem(), Is.EqualTo("position"));
            m = Good(); m.Y = double.PositiveInfinity; Assert.That(m.Problem(), Is.EqualTo("position"));
            m = Good(); m.Z = double.NegativeInfinity; Assert.That(m.Problem(), Is.EqualTo("position"));
            m = Good(); m.X = 1e300; Assert.That(m.Problem(), Is.EqualTo("position"));
        }

        [Test]
        public void TheLongestLegitimateBodyIsAtMostHalfTheBound()
        {
            // 1,023 control characters (each six bytes in JSON), the longest name of three-byte characters, an ordinary position
            ChatRelayMessage m = Good();
            m.Text = new string('\u0001', 1023);
            m.Name = new string('世', ChatRelayRules.NameBytes / 3);
            m.Destination = UUID.Random().ToString();
            int worst = m.ToBytes().Length;
            // the longest text the module itself sends: 4,096 UTF-8 bytes of three-byte characters
            m.Text = new string('世', ChatRelayRules.TextBytes / 3);
            int longestText = m.ToBytes().Length;

            Assert.That(m.Problem(), Is.Null);
            Assert.That(worst * 2, Is.LessThanOrEqualTo(InterregionBounds.ChatBytes), "the largest body a sound sender writes (" + worst + " bytes), twice, within the bound");
            Assert.That(longestText * 2, Is.LessThanOrEqualTo(InterregionBounds.ChatBytes));
            TestContext.Out.WriteLine("The longest sound body: " + worst + " bytes (1,023 control characters), " + longestText + " bytes (the longest text); the bound: " + InterregionBounds.ChatBytes);
        }
    }

    /// <summary>
    /// The endpoint of chat relayed from a neighbouring region (handoff brief 110 part 2; ADR 0045 point 8): <c>POST /chat/</c> on a real region's HTTP server and a raw socket, checked in the order the ADR gives:
    /// the key from the headers before the body, the body bound refused unread as 413, the key again in the handler, and the sender a registered neighbour by handle. A hostile or wrong neighbour cannot make
    /// the region deliver what it should not, deliver without limit, or take the claimed range for its own.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ChatRelayEndpointTests
    {
        private const long Huge = 10L * 1024 * 1024 * 1024;

        private ChatProcess _west;   // (1000, 1000), the sender
        private ChatProcess _east;   // (1001, 1000), the receiver
        private MockClientAPI _listener;
        private int _port;

        private static readonly Vector3 EastOfTheBorder = new Vector3(5f, 128f, 30f);

        [SetUp]
        public void SetUp()
        {
            _west = new ChatProcess((1000, 1000));
            _east = new ChatProcess((1001, 1000));
            ChatProcess.BecomeNeighbours(_west, _east);
            _listener = _east.AddAvatar(EastOfTheBorder, "Lena Listener");
            _port = (int)ChatProcess.Port(_east.Scene);
        }

        [TearDown]
        public void TearDown()
        {
            _west.Dispose();
            _east.Dispose();
        }

        internal static ChatRelayMessage Message(Scene from, Scene to, string text = "hello", int type = 1, int channel = 0)
        {
            return new ChatRelayMessage
            {
                SenderRegion = from.RegionInfo.RegionHandle, TargetRegion = to.RegionInfo.RegionHandle, Type = type, Channel = channel, Source = 1,
                Name = "Sally Speaker", Id = UUID.Random().ToString(), Owner = UUID.Random().ToString(),
                X = from.RegionInfo.RegionLocX * 256.0 + 251, Y = from.RegionInfo.RegionLocY * 256.0 + 128, Z = 30, Text = text,
            };
        }

        private static string[] Headers(string key, long length)
        {
            string type = "Content-Type: application/json";
            string len = "Content-Length: " + length;
            return key == null ? new[] { type, len } : new[] { "Authorization: " + Util.GenerateHttpAuthorization(key), type, len };
        }

        private Task<(int Status, string Body)> Post(string key, byte[] body)
        {
            return RawHttp.Send(_port, "POST", ChatRelayEndpoint.Path, Headers(key, body.Length), body);
        }

        private Task<(int Status, string Body)> Post(ChatRelayMessage message, string key = ChatProcess.GridKey)
        {
            return Post(key, message.ToBytes());
        }

        // ---- the order of the checks

        [Test]
        public async Task AMissingKeyIsRefusedFromTheHeadersBeforeTheBodyIsRead()
        {
            // the body is declared and never sent: a handler that read it first would hang
            (int status, _) = await RawHttp.Send(_port, "POST", ChatRelayEndpoint.Path, Headers(null, Huge), null);

            Assert.That(status, Is.EqualTo(401));
        }

        [Test]
        public async Task AWrongKeyIsRefusedFromTheHeadersBeforeTheBodyIsRead()
        {
            (int status, _) = await RawHttp.Send(_port, "POST", ChatRelayEndpoint.Path, Headers("not-the-key", Huge), null);

            Assert.That(status, Is.EqualTo(401));
        }

        [Test]
        public async Task ABodyOverTheBoundIsRefusedUnreadAsTooLargeOnceTheKeyIsRight()
        {
            (int status, _) = await RawHttp.Send(_port, "POST", ChatRelayEndpoint.Path, Headers(ChatProcess.GridKey, InterregionBounds.ChatBytes + 1), null);

            Assert.That(status, Is.EqualTo(413));
        }

        [Test]
        public async Task ABodyUnderTheBoundButNotAMessageIsRefusedAsInvalid()
        {
            (int status, _) = await Post(ChatProcess.GridKey, Encoding.UTF8.GetBytes("{\"sender_region\":1}"));

            Assert.That(status, Is.EqualTo(400));
        }

        [Test]
        public void TheHandlerChecksTheKeyItselfAndTheLengthOfTheBodyItWasGiven()
        {
            ChatRelayEndpoint endpoint = _east.Chat.RelayEndpoint;
            string body = Encoding.UTF8.GetString(Message(_west.Scene, _east.Scene).ToBytes());

            Hashtable noKey = endpoint.Handle(Request(new Hashtable(), body));
            Hashtable wrongKey = endpoint.Handle(Request(new Hashtable { { "authorization", Util.GenerateHttpAuthorization("not-the-key") } }, body));
            Hashtable tooLong = endpoint.Handle(Request(new Hashtable { { "authorization", Util.GenerateHttpAuthorization(ChatProcess.GridKey) } }, new string('x', (int)InterregionBounds.ChatBytes + 1)));
            Hashtable wrongVerb = endpoint.Handle(Request(new Hashtable { { "authorization", Util.GenerateHttpAuthorization(ChatProcess.GridKey) } }, body, "PUT"));

            Assert.That(noKey["int_response_code"], Is.EqualTo(401));
            Assert.That(wrongKey["int_response_code"], Is.EqualTo(401));
            Assert.That(tooLong["int_response_code"], Is.EqualTo(413));
            Assert.That(wrongVerb["int_response_code"], Is.EqualTo(405));
            Assert.That(_listener.ChatLines, Is.Empty);
        }

        private static Hashtable Request(Hashtable headers, string body, string method = "POST")
        {
            return new Hashtable { { "headers", headers }, { "body", body }, { "http-method", method }, { "uri", ChatRelayEndpoint.Path } };
        }

        // ---- the sender

        [Test]
        public async Task AMessageFromARegisteredNeighbourIsDelivered()
        {
            (int status, _) = await Post(Message(_west.Scene, _east.Scene, "hello over there"));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_listener.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "hello over there" }));
            Assert.That(_east.Scene.StatsReporter.Measurements.ChatRelayedIn, Is.EqualTo(1));
        }

        [Test]
        public async Task ADeliveredMessageSendsThePositionInTheReceivingRegionsFrame()
        {
            await Post(Message(_west.Scene, _east.Scene));

            // the speaker stood at x = 251 in the region to the west: that is -5 in this one
            Assert.That(_listener.ChatLines.Single().FromPos.X, Is.EqualTo(-5f).Within(0.01f));
            Assert.That(_listener.ChatLines.Single().FromPos.Y, Is.EqualTo(128f).Within(0.01f));
        }

        [Test]
        public async Task AHandleTheGridDoesNotKnowIsRefused()
        {
            // an adjacent location the grid has not registered
            ChatRelayMessage message = Message(_west.Scene, _east.Scene);
            message.SenderRegion = Util.RegionHandleFromLocation(1002, 1000);
            message.X = 1002 * 256.0 + 3;

            (int status, _) = await Post(message);

            Assert.That(status, Is.EqualTo(403));
            Assert.That(_listener.ChatLines, Is.Empty);
            Assert.That(_east.Scene.StatsReporter.Measurements.ChatRelayDropped, Is.EqualTo(1));
        }

        [Test]
        public async Task ARegisteredRegionThatIsNotANeighbourIsRefused()
        {
            // registered with the grid, a neighbour of nobody here
            using (ChatProcess far = new ChatProcess((1005, 1000)))
            {
                ChatProcess.BecomeNeighbours(far, _east);
                ChatRelayMessage message = Message(far.Scene, _east.Scene);

                (int status, _) = await Post(message);

                Assert.That(status, Is.EqualTo(403));
                Assert.That(_listener.ChatLines, Is.Empty);
            }
        }

        [Test]
        public async Task TheRegionItselfIsNotANeighbour()
        {
            ChatRelayMessage message = Message(_east.Scene, _east.Scene);
            message.X = 1001 * 256.0 + 3;

            (int status, _) = await Post(message);

            Assert.That(status, Is.EqualTo(403));
            Assert.That(_listener.ChatLines, Is.Empty);
        }

        [Test]
        public async Task AMessageForARegionThisProcessDoesNotHostIsMisdirected()
        {
            ChatRelayMessage message = Message(_west.Scene, _east.Scene);
            message.TargetRegion = Util.RegionHandleFromLocation(1002, 1000);

            (int status, _) = await Post(message);

            Assert.That(status, Is.EqualTo(421));
            Assert.That(_listener.ChatLines, Is.Empty);
        }

        [Test]
        public async Task ASpeakerClaimedInsideTheReceivingRegionIsRefused()
        {
            // a neighbour cannot speak from the middle of this region: the claimed position must be inside the sender's own square
            ChatRelayMessage message = Message(_west.Scene, _east.Scene);
            message.X = 1001 * 256.0 + 20;

            (int status, _) = await Post(message);

            Assert.That(status, Is.EqualTo(403));
            Assert.That(_listener.ChatLines, Is.Empty);
        }

        [Test]
        public async Task ASpeakerTheSlackAllowsIsHeardAndOneBeyondItIsNot()
        {
            ChatRelayMessage justOver = Message(_west.Scene, _east.Scene);
            justOver.X = 1001 * 256.0 + ChatRelayRules.SenderSlackMetres - 0.5;
            ChatRelayMessage tooFar = Message(_west.Scene, _east.Scene);
            tooFar.X = 1001 * 256.0 + ChatRelayRules.SenderSlackMetres + 0.5;

            (int allowed, _) = await Post(justOver);
            (int refused, _) = await Post(tooFar);

            Assert.That(allowed, Is.EqualTo(200));
            Assert.That(refused, Is.EqualTo(403));
        }

        [TestCase(4)]
        [TestCase(9)]
        [TestCase(255)]
        public async Task ATypeThatStaysInItsRegionIsRefused(int type)
        {
            (int status, _) = await Post(Message(_west.Scene, _east.Scene, "typing", type));

            Assert.That(status, Is.EqualTo(400));
            Assert.That(_listener.ChatLines, Is.Empty);
        }

        [Test]
        public async Task TheDebugChannelIsRefused()
        {
            (int status, _) = await Post(Message(_west.Scene, _east.Scene, "an error", 1, 2147483647));

            Assert.That(status, Is.EqualTo(400));
        }

        // ---- the receiver applies its own range rule

        [TestCase(1, 36f, 0)]   // a say is heard at 30 m (the speaker is 5 m west of the border: the avatar must be within 25 m of it)
        [TestCase(1, 24f, 1)]
        [TestCase(0, 4f, 1)]    // a whisper at 10 m
        [TestCase(0, 8f, 0)]
        [TestCase(2, 94f, 1)]   // a shout at 100 m
        [TestCase(2, 96f, 0)]
        [TestCase(3, 36f, 0)]   // the obsolete say is a say
        [TestCase(3, 24f, 1)]
        public async Task TheReceivingRegionAppliesItsOwnDistanceToItsOwnAvatars(int type, float x, int heard)
        {
            // the speaker stands 5 m from the border (x = 251 over there); the listener stands x metres inside this region
            MockClientAPI far = _east.AddAvatar(new Vector3(x, 128f, 30f), "Far Away");

            (int status, _) = await Post(Message(_west.Scene, _east.Scene, "in range?", type));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(far.ChatLines.Count, Is.EqualTo(heard));
        }

        [Test]
        public async Task AMessageAddressedToOneAvatarReachesOnlyThatAvatar()
        {
            MockClientAPI other = _east.AddAvatar(new Vector3(6f, 128f, 30f), "Other");
            ChatRelayMessage message = Message(_west.Scene, _east.Scene);
            message.Destination = _listener.AgentId.ToString();

            await Post(message);

            Assert.That(_listener.ChatLines.Count, Is.EqualTo(1));
            Assert.That(other.ChatLines, Is.Empty);
        }

        [Test]
        public async Task ANonZeroChannelReachesListensAndNoViewer()
        {
            SceneObjectPart host = _east.AddPrim(EastOfTheBorder, "Hearer");
            _east.AddListen(_east.Scene, host, 5);

            (int status, _) = await Post(Message(_west.Scene, _east.Scene, "psst", 1, 5));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_listener.ChatLines, Is.Empty);
            Assert.That(_east.HeardBy(_east.Scene).Select(h => h.Message), Is.EqualTo(new[] { "psst" }));
        }

        [Test]
        public async Task EveryListenFilterAppliesToARelayedMessage()
        {
            SceneObjectPart host = _east.AddPrim(EastOfTheBorder, "Hearer");
            ChatRelayMessage message = Message(_west.Scene, _east.Scene, "open sesame", 1, 7);
            _east.AddListen(_east.Scene, host, 7, name: "Sally Speaker", message: "open sesame");   // the right channel, name and text
            _east.AddListen(_east.Scene, host, 7, name: "Somebody Else");                           // the wrong name
            _east.AddListen(_east.Scene, host, 7, id: UUID.Random());                               // the wrong id
            _east.AddListen(_east.Scene, host, 7, message: "something else");                       // the wrong text
            _east.AddListen(_east.Scene, host, 8);                                                  // the wrong channel

            await Post(message);

            Assert.That(_east.HeardBy(_east.Scene), Has.Count.EqualTo(1));
        }

        [Test]
        public void ARelayedMessageIsNotRelayedOnward()
        {
            // a row of three processes whose shout reaches 1,000 m; a message the middle one took and then passed on would reach the third (the first sends only to its own neighbours)
            Action<Halcyon.Configuration.IConfigSource> far = c => c.Configs["Chat"].Set("shout_distance", "1000");
            using (ChatProcess first = new ChatProcess(far, (1000, 1000)))
            using (ChatProcess middle = new ChatProcess(far, (1001, 1000)))
            using (ChatProcess third = new ChatProcess(far, (1002, 1000)))
            {
                ChatProcess.BecomeNeighbours(first, middle);
                ChatProcess.BecomeNeighbours(middle, third);
                int posted = 0;
                middle.Chat.Relay.Post = (target, body) => { Interlocked.Increment(ref posted); return Task.FromResult(200); };
                MockClientAPI middleListener = middle.AddAvatar(EastOfTheBorder, "Middle Listener");
                MockClientAPI thirdListener = third.AddAvatar(EastOfTheBorder, "Third Listener");

                Hashtable answer = middle.Chat.RelayEndpoint.Handle(Request(
                    new Hashtable { { "authorization", Util.GenerateHttpAuthorization(ChatProcess.GridKey) } },
                    Encoding.UTF8.GetString(Message(first.Scene, middle.Scene, "shout", 2).ToBytes())));

                Assert.That(answer["int_response_code"], Is.EqualTo(200));
                Assert.That(middleListener.ChatLines.Count, Is.EqualTo(1));
                Assert.That(posted, Is.EqualTo(0), "the receiving region sent nothing on");
                Assert.That(thirdListener.ChatLines, Is.Empty);
            }
        }

        // ---- limits

        [Test]
        public void ARegionTakesOnlyItsRateFromOneNeighbourAndCountsTheRest()
        {
            long clock = 0;
            List<ChatRelayMessage> delivered = new List<ChatRelayMessage>();
            ChatRelayEndpoint endpoint = new ChatRelayEndpoint(ChatProcess.GridKey, h => h == _east.Scene.RegionInfo.RegionHandle ? _east.Scene : null, (s, m) => delivered.Add(m), () => clock);
            string body = Encoding.UTF8.GetString(Message(_west.Scene, _east.Scene).ToBytes());
            Hashtable headers = new Hashtable { { "authorization", Util.GenerateHttpAuthorization(ChatProcess.GridKey) } };

            // a burst
            int accepted = 0, slowed = 0;
            for (int i = 0; i < ChatRelayRules.InboundBurst + 50; i++)
            {
                int status = (int)endpoint.Handle(Request(headers, body))["int_response_code"];
                if (status == 200) accepted++; else if (status == 429) slowed++;
            }
            Assert.That(accepted, Is.EqualTo(ChatRelayRules.InboundBurst));
            Assert.That(slowed, Is.EqualTo(50));
            Assert.That(delivered, Has.Count.EqualTo(ChatRelayRules.InboundBurst));

            // and the rate, a second later
            clock += 1000;
            int later = 0;
            for (int i = 0; i < ChatRelayRules.InboundPerSecond + 50; i++)
                if ((int)endpoint.Handle(Request(headers, body))["int_response_code"] == 200)
                    later++;
            Assert.That(later, Is.EqualTo(ChatRelayRules.InboundPerSecond));
            Assert.That(_east.Scene.StatsReporter.Measurements.ChatRelayDropped, Is.EqualTo(100), "every refusal counted");
        }

        [Test]
        public void SeveralNeighboursTogetherAreHeldToTheRegionsTotal()
        {
            using (ChatProcess south = new ChatProcess((1001, 999)))
            using (ChatProcess north = new ChatProcess((1001, 1001)))
            {
                ChatProcess.BecomeNeighbours(south, _east);
                ChatProcess.BecomeNeighbours(north, _east);
                long clock = 0;
                int delivered = 0;
                ChatRelayEndpoint endpoint = new ChatRelayEndpoint(ChatProcess.GridKey, h => h == _east.Scene.RegionInfo.RegionHandle ? _east.Scene : null, (s, m) => delivered++, () => clock);
                Hashtable headers = new Hashtable { { "authorization", Util.GenerateHttpAuthorization(ChatProcess.GridKey) } };
                string[] bodies =
                {
                    Encoding.UTF8.GetString(Message(_west.Scene, _east.Scene).ToBytes()),
                    Encoding.UTF8.GetString(Message(south.Scene, _east.Scene).ToBytes()),
                    Encoding.UTF8.GetString(Message(north.Scene, _east.Scene).ToBytes()),
                };

                // each neighbour sends as much as it may at once
                int accepted = 0;
                for (int i = 0; i < ChatRelayRules.InboundBurst; i++)
                    foreach (string body in bodies)
                        if ((int)endpoint.Handle(Request(headers, body))["int_response_code"] == 200)
                            accepted++;

                Assert.That(accepted, Is.EqualTo(ChatRelayRules.InboundTotalBurst), "three neighbours could have had 600; the region's total is 400");
                Assert.That(delivered, Is.EqualTo(ChatRelayRules.InboundTotalBurst));
            }
        }

        [Test]
        public void ASenderIsNotChargedForALineTheRegionsTotalRefused()
        {
            using (ChatProcess south = new ChatProcess((1001, 999)))
            using (ChatProcess north = new ChatProcess((1001, 1001)))
            {
                ChatProcess.BecomeNeighbours(south, _east);
                ChatProcess.BecomeNeighbours(north, _east);
                long clock = 0;
                int delivered = 0;
                ChatRelayEndpoint endpoint = new ChatRelayEndpoint(ChatProcess.GridKey, h => h == _east.Scene.RegionInfo.RegionHandle ? _east.Scene : null, (s, m) => delivered++, () => clock);
                Hashtable headers = new Hashtable { { "authorization", Util.GenerateHttpAuthorization(ChatProcess.GridKey) } };
                string west = Encoding.UTF8.GetString(Message(_west.Scene, _east.Scene).ToBytes());
                string southBody = Encoding.UTF8.GetString(Message(south.Scene, _east.Scene).ToBytes());
                string northBody = Encoding.UTF8.GetString(Message(north.Scene, _east.Scene).ToBytes());

                // two neighbours use the region's whole total at once; the third, whose own bucket is full, is refused for the total
                for (int i = 0; i < ChatRelayRules.InboundBurst; i++)
                {
                    endpoint.Handle(Request(headers, southBody));
                    endpoint.Handle(Request(headers, northBody));
                }
                for (int i = 0; i < ChatRelayRules.InboundBurst; i++)
                    Assert.That(endpoint.Handle(Request(headers, west))["int_response_code"], Is.EqualTo(429));

                // half a second later the total has 200 again: the third neighbour's own bucket is as full as it was (what was refused cost it nothing), so it may use them all
                clock += 500;
                int accepted = 0;
                for (int i = 0; i < ChatRelayRules.InboundBurst + 50; i++)
                    if ((int)endpoint.Handle(Request(headers, west))["int_response_code"] == 200)
                        accepted++;

                Assert.That(accepted, Is.EqualTo(ChatRelayRules.InboundBurst));
            }
        }

        [Test]
        public void ASenderTheGridHasNotRegisteredCostsTheGridAFewQueriesAndNoMore()
        {
            long clock = 0;
            ChatRelayEndpoint endpoint = new ChatRelayEndpoint(ChatProcess.GridKey, h => h == _east.Scene.RegionInfo.RegionHandle ? _east.Scene : null, (s, m) => { }, () => clock);
            Hashtable headers = new Hashtable { { "authorization", Util.GenerateHttpAuthorization(ChatProcess.GridKey) } };
            RegisteredRegions registered = _east.Scene.SurroundingRegions.Registered;
            int before = registered.Queries;
            int refused = 0, slowed = 0;

            // invented neighbours: adjacent locations, each a new handle
            for (int i = 0; i < 100; i++)
            {
                ChatRelayMessage message = Message(_west.Scene, _east.Scene);
                message.SenderRegion = Util.RegionHandleFromLocation(1002, (uint)(999 + i % 3));
                message.X = 1002 * 256.0 + 3;
                message.Y = (999 + i % 3) * 256.0 + 128;
                int status = (int)endpoint.Handle(Request(headers, Encoding.UTF8.GetString(message.ToBytes())))["int_response_code"];
                if (status == 403) refused++; else if (status == 429) slowed++;
            }

            Assert.That(registered.Queries - before, Is.LessThanOrEqualTo(ChatRelayRules.UnknownSenderLookupsPerSecond));
            Assert.That(refused, Is.EqualTo(ChatRelayRules.UnknownSenderLookupsPerSecond), "the lookups made were answered: the grid does not know the region (403)");
            Assert.That(slowed, Is.EqualTo(100 - ChatRelayRules.UnknownSenderLookupsPerSecond), "the rest were turned away for the budget with the retryable code (429)");
        }

        // ---- type 3

        [Test]
        public async Task TheObsoleteTypeIsASayAndHasNoReachOfItsOwn()
        {
            // as a say (30 m) it does not reach an avatar 100 m away; unlimited, as the old loop would have it, it would
            MockClientAPI far = _east.AddAvatar(new Vector3(100f, 128f, 30f), "Far Away");

            await Post(Message(_west.Scene, _east.Scene, "old", 3));

            Assert.That(far.ChatLines, Is.Empty);
        }
    }

    /// <summary>
    /// The sending side (handoff brief 110 part 2): one ordered, bounded queue per neighbour, the oldest message dropped and counted when it is full, a neighbour that answers 404 left alone for 60 s (ADR 0047), one
    /// request per message per neighbour. The network is a recorder here (the real HTTP is in the end-to-end tests).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ChatRelaySenderTests
    {
        private ChatProcess _west;
        private ChatProcess _east;
        private MockClientAPI _speaker;
        private readonly List<(ulong Target, string Text)> _posted = new List<(ulong, string)>();
        private long _clock = 1000000;

        [SetUp]
        public void SetUp()
        {
            _posted.Clear();
            _clock = 1000000;
            _west = new ChatProcess((1000, 1000));
            _east = new ChatProcess((1001, 1000));
            ChatProcess.BecomeNeighbours(_west, _east);
            _speaker = _west.AddAvatar(new Vector3(251f, 128f, 30f), "Sally Speaker");
            _west.Chat.Relay.NowMilliseconds = () => Interlocked.Read(ref _clock);
        }

        [TearDown]
        public void TearDown()
        {
            _west.Dispose();
            _east.Dispose();
        }

        private ChatRelayMessage Message(string text)
        {
            return ChatRelayEndpointTests.Message(_west.Scene, _east.Scene, text);
        }

        private void Answer(Func<int> status)
        {
            _west.Chat.Relay.Post = (target, body) =>
            {
                ChatRelayMessage message = ChatRelayMessage.Parse(Encoding.UTF8.GetString(body));
                lock (_posted)
                    _posted.Add((message.TargetRegion, message.Text));
                return Task.FromResult(status());
            };
        }

        private int PostedCount()
        {
            lock (_posted)
                return _posted.Count;
        }

        private RegionMeasurements Measured
        {
            get { return _west.Scene.StatsReporter.Measurements; }
        }

        [Test]
        public void TwoLinesFromOneSpeakerArriveInOrder()
        {
            Answer(() => 200);

            // an avatar's burst: more lines than that at once are the speaker's own limit's business (ChatRelaySpeakerLimitTests)
            int lines = ChatRelayRules.AvatarBurst;
            for (int i = 0; i < lines; i++)
                _west.AvatarSays(_speaker, "line " + i);

            Assert.That(ChatProcess.Eventually(() => PostedCount() == lines), Is.True);
            lock (_posted)
                Assert.That(_posted.Select(p => p.Text), Is.EqualTo(Enumerable.Range(0, lines).Select(i => "line " + i)));
            Assert.That(Measured.ChatRelayedOut, Is.EqualTo(lines));
            Assert.That(Measured.ChatRelayDropped, Is.EqualTo(0));
        }

        [Test]
        public void AFullQueueDropsItsOldestMessageAndCountsIt()
        {
            ManualResetEventSlim release = new ManualResetEventSlim(false);
            int calls = 0;
            _west.Chat.Relay.Post = (target, body) =>
            {
                string text = ChatRelayMessage.Parse(Encoding.UTF8.GetString(body)).Text;
                lock (_posted)
                    _posted.Add((target.RegionHandle, text));
                Interlocked.Increment(ref calls);
                release.Wait();
                return Task.FromResult(200);
            };
            ulong from = _west.Scene.RegionInfo.RegionHandle, to = _east.Scene.RegionInfo.RegionHandle;

            _west.AvatarSays(_speaker, "in flight");
            Assert.That(ChatProcess.Eventually(() => Volatile.Read(ref calls) == 1), Is.True, "the first message is on its way");
            ChatRelayMessage Line(string text) { return Message(text); }
            for (int i = 0; i < ChatRelayRules.QueueLength + 20; i++)
                _west.Chat.Relay.Send(_west.Scene, to, Line("queued " + i).ToBytes());

            Assert.That(_west.Chat.Relay.Waiting(from, to), Is.EqualTo(ChatRelayRules.QueueLength));
            Assert.That(Measured.ChatRelayDropped, Is.EqualTo(20), "the twenty oldest went");

            release.Set();
            Assert.That(ChatProcess.Eventually(() => PostedCount() == 1 + ChatRelayRules.QueueLength), Is.True);
            lock (_posted)
            {
                Assert.That(_posted[0].Text, Is.EqualTo("in flight"));
                Assert.That(_posted[1].Text, Is.EqualTo("queued 20"), "the oldest queued were dropped, not the newest");
                Assert.That(_posted.Last().Text, Is.EqualTo("queued " + (ChatRelayRules.QueueLength + 19)));
            }
        }

        [Test]
        public void ANeighbourThatAnswers404IsNotAskedAgainFor60Seconds()
        {
            Answer(() => 404);
            _west.AvatarSays(_speaker, "first");
            Assert.That(ChatProcess.Eventually(() => Measured.ChatRelayDropped == 1), Is.True, "the first is dropped, and counted");

            _west.AvatarSays(_speaker, "second");
            _west.AvatarSays(_speaker, "third");
            Interlocked.Add(ref _clock, 59000);
            _west.AvatarSays(_speaker, "fourth");

            Assert.That(PostedCount(), Is.EqualTo(1), "nothing more was sent in the 60 seconds");
            Assert.That(Measured.ChatRelayDropped, Is.EqualTo(4), "every message dropped is counted");
            Assert.That(Measured.ChatRelayedOut, Is.EqualTo(0));

            Interlocked.Add(ref _clock, 2000);   // 61 s since the 404
            _west.AvatarSays(_speaker, "fifth");
            Assert.That(ChatProcess.Eventually(() => PostedCount() == 2), Is.True, "asked again after the minute");
        }

        [Test]
        public void ANeighbourThatSaysItIsUpAgainIsAskedAgainAtOnce()
        {
            // a neighbour restarted on the new minor within the minute: its up message ends the silence its 404 earned (the manager takes an up message within 5 s of the last as a heartbeat)
            Answer(() => 404);
            _west.AvatarSays(_speaker, "first");
            Assert.That(ChatProcess.Eventually(() => Measured.ChatRelayDropped == 1), Is.True);
            ulong from = _west.Scene.RegionInfo.RegionHandle, to = _east.Scene.RegionInfo.RegionHandle;
            Assert.That(_west.Chat.Relay.BackoffLeft(from, to), Is.GreaterThan(50000));

            Thread.Sleep(5300);
            _west.Introduce(_west.Scene, _east.Scene);

            Assert.That(_west.Chat.Relay.BackoffLeft(from, to), Is.EqualTo(0), "the silence ended with its up message");
            Answer(() => 200);
            _west.AvatarSays(_speaker, "second");
            Assert.That(ChatProcess.Eventually(() => PostedCount() == 2), Is.True, "and the next line was sent");
        }

        [Test]
        public void ANeighbourThatDoesNotAnswerIsLeftAloneForFiveSeconds()
        {
            Answer(() => 0);
            _west.AvatarSays(_speaker, "first");
            Assert.That(ChatProcess.Eventually(() => Measured.ChatRelayDropped == 1), Is.True);

            _west.AvatarSays(_speaker, "second");
            Assert.That(PostedCount(), Is.EqualTo(1));
            Interlocked.Add(ref _clock, 5100);
            _west.AvatarSays(_speaker, "third");
            Assert.That(ChatProcess.Eventually(() => PostedCount() == 2), Is.True);
        }

        [TestCase(400)]
        [TestCase(401)]
        [TestCase(403)]
        [TestCase(413)]
        [TestCase(429)]
        [TestCase(500)]
        public void AnAnswerThatRefusesDropsTheMessageAndAsksAgainAtOnce(int status)
        {
            Answer(() => status);

            _west.AvatarSays(_speaker, "one");
            Assert.That(ChatProcess.Eventually(() => Measured.ChatRelayDropped == 1), Is.True);
            _west.AvatarSays(_speaker, "two");

            Assert.That(ChatProcess.Eventually(() => PostedCount() == 2), Is.True);
            Assert.That(Measured.ChatRelayedOut, Is.EqualTo(0));
        }

        [Test]
        public void ASpeakerNearACornerCostsOneRequestPerNeighbourAndNoMore()
        {
            using (ChatProcess north = new ChatProcess((1000, 1001)))
            using (ChatProcess northEast = new ChatProcess((1001, 1001)))
            {
                ChatProcess.BecomeNeighbours(_west, north);
                ChatProcess.BecomeNeighbours(_west, northEast);
                Answer(() => 200);
                MockClientAPI corner = _west.AddAvatar(new Vector3(254f, 254f, 30f), "Corner Speaker");

                _west.AvatarSays(corner, "hello corner");

                Assert.That(ChatProcess.Eventually(() => PostedCount() == 3), Is.True);
                Thread.Sleep(100);
                lock (_posted)
                    Assert.That(_posted.Select(p => p.Target), Is.EquivalentTo(new[]
                    {
                        _east.Scene.RegionInfo.RegionHandle, north.Scene.RegionInfo.RegionHandle, northEast.Scene.RegionInfo.RegionHandle,
                    }));
            }
        }

        [Test]
        public void ANeighbourThatIsNotKnownToBeUpIsSentNothing()
        {
            // a region with no neighbours known: nothing is queued and nothing is asked
            using (ChatProcess alone = new ChatProcess((1100, 1100)))
            {
                int calls = 0;
                alone.Chat.Relay.Post = (target, body) => { Interlocked.Increment(ref calls); return Task.FromResult(200); };
                MockClientAPI speaker = alone.AddAvatar(new Vector3(251f, 128f, 30f));

                alone.AvatarSays(speaker, "anybody there");

                Thread.Sleep(100);
                Assert.That(calls, Is.EqualTo(0));
                Assert.That(alone.Scene.StatsReporter.Measurements.ChatRelayDropped, Is.EqualTo(0));
            }
        }

        [Test]
        public void ChatThatDoesNotReachTheBorderIsNeverSent()
        {
            Answer(() => 200);
            MockClientAPI inTheMiddle = _west.AddAvatar(new Vector3(128f, 128f, 30f), "Middle");

            _west.AvatarSays(inTheMiddle, "say");
            _west.AvatarSays(inTheMiddle, "shout", ChatTypeEnum.Shout);   // 100 m: the border is 128 m away
            _west.AvatarSays(_speaker, "whisper", ChatTypeEnum.Whisper);  // 5 m from the border, a whisper is 10 m: sent
            _west.AvatarSays(_west.AddAvatar(new Vector3(240f, 128f, 30f)), "whisper too far", ChatTypeEnum.Whisper);   // 16 m from the border: not sent

            Assert.That(ChatProcess.Eventually(() => PostedCount() == 1), Is.True);
            Thread.Sleep(100);
            lock (_posted)
                Assert.That(_posted.Select(p => p.Text), Is.EqualTo(new[] { "whisper" }));
        }

        [Test]
        public void AScriptThatShoutsInALoopIsHeldToItsOwnBucketAndCostsOneRequestPerLineSent()
        {
            Answer(() => 200);
            SceneObjectPart shouter = _west.AddPrim(new Vector3(251f, 128f, 30f), "Shouter");

            for (int i = 0; i < 200; i++)
                _west.ObjectSays(shouter, "n" + i, ChatTypeEnum.Shout, 5);

            Assert.That(ChatProcess.Eventually(() => PostedCount() >= ChatRelayRules.ObjectBurst), Is.True);
            Thread.Sleep(200);
            Assert.That(PostedCount(), Is.InRange(ChatRelayRules.ObjectBurst, ChatRelayRules.ObjectBurst + 5), "its burst, and what the bucket refilled while the loop ran");
            Assert.That(Measured.ChatRelayDropped, Is.EqualTo(200 - PostedCount()), "every other line counted, once");
            lock (_posted)
                Assert.That(_posted.Select(p => p.Text), Is.EqualTo(Enumerable.Range(0, PostedCount()).Select(i => "n" + i)), "the first lines went, in order");
        }
    }

    /// <summary>
    /// Chat across a real border, in two processes that talk over the loopback HTTP (handoff brief 110 part 2): the operator's switch, no double delivery between regions of one process, the order, the metrics.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ChatRelayEndToEndTests
    {
        private static readonly Vector3 WestOfTheBorder = new Vector3(251f, 128f, 30f);
        private static readonly Vector3 EastOfTheBorder = new Vector3(5f, 128f, 30f);

        private static Action<Halcyon.Configuration.IConfigSource> RelayOff()
        {
            return c => c.Configs["Chat"].Set("relay_across_borders", "false");
        }

        [Test]
        public void ARelayOfTheLinesKeepsTheirOrderOverTheWire()
        {
            using (ChatProcess west = new ChatProcess((1000, 1000)))
            using (ChatProcess east = new ChatProcess((1001, 1000)))
            {
                ChatProcess.BecomeNeighbours(west, east);
                MockClientAPI speaker = west.AddAvatar(WestOfTheBorder);
                MockClientAPI listener = east.AddAvatar(EastOfTheBorder);
                // an avatar's burst: lines at once inside it are all sent
                int lines = ChatRelayRules.AvatarBurst;

                for (int i = 0; i < lines; i++)
                    west.AvatarSays(speaker, "line " + i);

                Assert.That(ChatProcess.Eventually(() => listener.ChatLines.Count == lines), Is.True);
                Assert.That(listener.ChatLines.Select(l => l.Message), Is.EqualTo(Enumerable.Range(0, lines).Select(i => "line " + i)));
                Assert.That(west.Scene.StatsReporter.Measurements.ChatRelayedOut, Is.EqualTo(lines));
                Assert.That(east.Scene.StatsReporter.Measurements.ChatRelayedIn, Is.EqualTo(lines));
                Assert.That(west.Scene.StatsReporter.Measurements.ChatRelayDropped, Is.EqualTo(0));
            }
        }

        [Test]
        public void AnAvatarsLinesReachListensOnBothChannelsWithTheirNamesAndViewersOnChannelZeroOnly()
        {
            using (ChatProcess west = new ChatProcess((1000, 1000)))
            using (ChatProcess east = new ChatProcess((1001, 1000)))
            {
                ChatProcess.BecomeNeighbours(west, east);
                MockClientAPI speaker = west.AddAvatar(WestOfTheBorder, "Sally Speaker");
                MockClientAPI viewer = east.AddAvatar(EastOfTheBorder);
                SceneObjectPart host = east.AddPrim(EastOfTheBorder, "Hearer");
                east.AddListen(east.Scene, host, 0);
                east.AddListen(east.Scene, host, 5);

                west.AvatarSays(speaker, "to the zero channel");
                west.AvatarSays(speaker, "to channel five", ChatTypeEnum.Say, 5);

                List<ChatProcess.Heard> heard = new List<ChatProcess.Heard>();
                Assert.That(ChatProcess.Eventually(() => { heard.AddRange(east.HeardBy(east.Scene)); return heard.Count >= 2; }), Is.True);
                Assert.That(heard.Select(h => (h.Channel, h.Name, h.Message)), Is.EquivalentTo(new[] { (0, "Sally Speaker", "to the zero channel"), (5, "Sally Speaker", "to channel five") }));
                Assert.That(heard.Select(h => h.Id).Distinct().Single(), Is.EqualTo(speaker.AgentId));
                Assert.That(viewer.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "to the zero channel" }));
            }
        }

        [Test]
        public void ARegionOfTheSameProcessIsNotSentToOverTheNetworkAndHearsOnce()
        {
            using (ChatProcess near = new ChatProcess((1000, 1000), (1001, 1000)))
            using (ChatProcess far = new ChatProcess((1000, 1001)))
            {
                int posted = 0;
                near.Chat.Relay.Post = (target, body) => { Interlocked.Increment(ref posted); return Task.FromResult(200); };
                ChatProcess.BecomeNeighbours(near, far);
                // the region next door in this process is also on the neighbour list, as a region that is up: a sender that did not tell it from one in another process would post to it
                near.Introduce(near.Scenes[0], near.Scenes[1]);
                near.Introduce(near.Scenes[1], near.Scenes[0]);
                MockClientAPI speaker = near.AddAvatar(near.Scenes[0], WestOfTheBorder);
                MockClientAPI neighbour = near.AddAvatar(near.Scenes[1], EastOfTheBorder);
                SceneObjectPart host = near.AddPrim(near.Scenes[1], EastOfTheBorder, "Hearer");
                near.AddListen(near.Scenes[1], host, 0);

                near.AvatarSays(speaker, "once only");

                Assert.That(neighbour.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "once only" }));
                Assert.That(near.HeardBy(near.Scenes[1]).Select(h => h.Message), Is.EqualTo(new[] { "once only" }));
                Thread.Sleep(200);
                Assert.That(posted, Is.EqualTo(0), "the neighbour in this process is not sent anything over the network");
                Assert.That(near.Scenes[0].StatsReporter.Measurements.ChatRelayedOut, Is.EqualTo(0));
            }
        }

        [Test]
        public void WithTheRelayOffNothingIsSentAndTheEndpointIsNotThere()
        {
            using (ChatProcess west = new ChatProcess(RelayOff(), (1000, 1000)))
            using (ChatProcess east = new ChatProcess(RelayOff(), (1001, 1000)))
            {
                ChatProcess.BecomeNeighbours(west, east);
                MockClientAPI speaker = west.AddAvatar(WestOfTheBorder);
                MockClientAPI listener = east.AddAvatar(EastOfTheBorder);

                west.AvatarSays(speaker, "hello");
                Thread.Sleep(300);

                Assert.That(west.Chat.RelayAcrossBorders, Is.False);
                Assert.That(west.Chat.Relay, Is.Null);
                Assert.That(listener.ChatLines, Is.Empty);

                // and a neighbour that tries anyway is answered "not there"
                byte[] body = ChatRelayEndpointTests.Message(west.Scene, east.Scene).ToBytes();
                (int status, _) = RawHttp.Send((int)ChatProcess.Port(east.Scene), "POST", ChatRelayEndpoint.Path,
                    new[] { "Authorization: " + Util.GenerateHttpAuthorization(ChatProcess.GridKey), "Content-Type: application/json", "Content-Length: " + body.Length }, body).GetAwaiter().GetResult();
                Assert.That(status, Is.EqualTo(404));
                Assert.That(listener.ChatLines, Is.Empty);
            }
        }

        [Test]
        public void TheListensOfAnotherRegionOfTheProcessHearWithNoGridKeyToo()
        {
            // no key: nothing can be sent to another process, and nothing is asked of the key for a region of this one
            using (ChatProcess process = new ChatProcess(c => c.Configs["Network"].Set("grid_send_key", ""), (1000, 1000), (1001, 1000)))
            {
                SceneObjectPart speaker = process.AddPrim(process.Scenes[0], WestOfTheBorder, "Talker");
                SceneObjectPart host = process.AddPrim(process.Scenes[1], EastOfTheBorder, "Hearer");
                process.AddListen(process.Scenes[1], host, 5);
                MockClientAPI speakerAvatar = process.AddAvatar(process.Scenes[0], WestOfTheBorder, "Sally Speaker");

                process.ObjectSays(speaker, "psst", ChatTypeEnum.Say, 5);
                process.AvatarSays(speakerAvatar, "and me", ChatTypeEnum.Say, 5);

                Assert.That(process.Chat.Relay, Is.Null, "no sender without a key");
                Assert.That(process.HeardBy(process.Scenes[1]).Select(h => h.Message), Is.EqualTo(new[] { "psst", "and me" }));
            }
        }

        [Test]
        public void WithTheRelayOffTheListensOfAnotherRegionOfTheProcessHearNothingAsBefore()
        {
            using (ChatProcess process = new ChatProcess(RelayOff(), (1000, 1000), (1001, 1000)))
            {
                SceneObjectPart speaker = process.AddPrim(process.Scenes[0], WestOfTheBorder, "Talker");
                SceneObjectPart host = process.AddPrim(process.Scenes[1], EastOfTheBorder, "Hearer");
                process.AddListen(process.Scenes[1], host, 0);
                MockClientAPI neighbour = process.AddAvatar(process.Scenes[1], EastOfTheBorder);

                process.ObjectSays(speaker, "psst");

                Assert.That(process.HeardBy(process.Scenes[1]), Is.Empty, "listens hear their own region only, as before");
                Assert.That(neighbour.ChatLines.Count, Is.EqualTo(1), "avatars of the process hear across the border, as before");
            }
        }

        [Test]
        public void ARelayOnHereAndOffThereCostsTheSenderOneAnswerAndAMinuteOfSilence()
        {
            using (ChatProcess west = new ChatProcess((1000, 1000)))
            using (ChatProcess east = new ChatProcess(RelayOff(), (1001, 1000)))
            {
                ChatProcess.BecomeNeighbours(west, east);
                MockClientAPI speaker = west.AddAvatar(WestOfTheBorder);
                MockClientAPI listener = east.AddAvatar(EastOfTheBorder);

                west.AvatarSays(speaker, "first");
                Assert.That(ChatProcess.Eventually(() => west.Scene.StatsReporter.Measurements.ChatRelayDropped == 1), Is.True);
                Assert.That(west.Chat.Relay.BackoffLeft(west.Scene.RegionInfo.RegionHandle, east.Scene.RegionInfo.RegionHandle), Is.GreaterThan(50000));

                west.AvatarSays(speaker, "second");

                Assert.That(west.Scene.StatsReporter.Measurements.ChatRelayDropped, Is.EqualTo(2));
                Assert.That(listener.ChatLines, Is.Empty);
            }
        }

        [Test]
        public void ANeighbourThatIsGoneIsCountedAsDroppedAndTheSenderGoesOn()
        {
            using (ChatProcess west = new ChatProcess((1000, 1000)))
            {
                ChatProcess east = new ChatProcess((1001, 1000));
                ChatProcess.BecomeNeighbours(west, east);
                east.Dispose();   // its HTTP server stops: the connection is refused
                MockClientAPI speaker = west.AddAvatar(WestOfTheBorder);

                west.AvatarSays(speaker, "anybody");

                Assert.That(ChatProcess.Eventually(() => west.Scene.StatsReporter.Measurements.ChatRelayDropped == 1), Is.True);
                Assert.That(west.Scene.StatsReporter.Measurements.ChatRelayedOut, Is.EqualTo(0));
            }
        }
    }

    /// <summary>A line whose JSON is longer than the receiver's bound (review of handoff brief 110, finding 4): the sender cuts it until it fits, so that a line heard here is not refused next door.</summary>
    [TestFixture]
    [NonParallelizable]
    public class ChatRelayBodyFitTests
    {
        [TestCase(1, 3000)]
        [TestCase(1, 4096)]
        [TestCase(34, 4000)]
        [TestCase(92, 4000)]
        public void ALineWhoseBodyWouldBeTooLongIsCutToFitAndHeardNextDoor(int code, int count)
        {
            char c = (char)code;
            using (ChatProcess west = new ChatProcess((1000, 1000)))
            using (ChatProcess east = new ChatProcess((1001, 1000)))
            {
                ChatProcess.BecomeNeighbours(west, east);
                MockClientAPI speaker = west.AddAvatar(new Vector3(251f, 128f, 30f), "Sally Speaker");
                MockClientAPI listener = east.AddAvatar(new Vector3(5f, 128f, 30f), "Lena Listener");
                List<int> sizes = new List<int>();
                Func<SimpleRegionInfo, byte[], Task<int>> real = west.Chat.Relay.Post;
                west.Chat.Relay.Post = (target, body) => { lock (sizes) sizes.Add(body.Length); return real(target, body); };

                west.AvatarSays(speaker, new string(c, count));

                Assert.That(ChatProcess.Eventually(() => listener.ChatLines.Count == 1), Is.True, "heard next door, as here");
                lock (sizes)
                    Assert.That(sizes.Single(), Is.LessThanOrEqualTo(InterregionBounds.ChatBytes), "no body over the receiver's bound");
                string heard = listener.ChatLines[0].Message;
                Assert.That(heard, Is.Not.Empty);
                Assert.That(heard, Is.EqualTo(new string(c, heard.Length)), "the start of the line");
                Assert.That(heard.Length, Is.LessThanOrEqualTo(count));
            }
        }

        [Test]
        public void ALineThatFitsIsNotCut()
        {
            using (ChatProcess west = new ChatProcess((1000, 1000)))
            using (ChatProcess east = new ChatProcess((1001, 1000)))
            {
                ChatProcess.BecomeNeighbours(west, east);
                MockClientAPI speaker = west.AddAvatar(new Vector3(251f, 128f, 30f), "Sally Speaker");
                MockClientAPI listener = east.AddAvatar(new Vector3(5f, 128f, 30f), "Lena Listener");
                string line = new string('\u0001', 1023);   // 6,138 bytes in JSON: the longest an object can say

                west.AvatarSays(speaker, line);

                Assert.That(ChatProcess.Eventually(() => listener.ChatLines.Count == 1), Is.True);
                Assert.That(listener.ChatLines[0].Message, Is.EqualTo(line));
            }
        }
    }

    /// <summary>
    /// One speaker cannot fill a neighbour's lane, and avatar chat is not lost to object chat (review of handoff brief 110, finding 2). All channels share one queue and one receiver limit, so five prims
    /// shouting on a channel nobody listens to once made half of an avatar's lines vanish across the border.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ChatRelaySpeakerLimitTests
    {
        private static readonly Vector3 WestOfTheBorder = new Vector3(251f, 128f, 30f);
        private static readonly Vector3 EastOfTheBorder = new Vector3(5f, 128f, 30f);

        [Test]
        public void FiveObjectsSpammingAChannelNobodyListensToDoNotCostAnAvatarALine()
        {
            using (ChatProcess west = new ChatProcess((1000, 1000)))
            using (ChatProcess east = new ChatProcess((1001, 1000)))
            {
                ChatProcess.BecomeNeighbours(west, east);
                MockClientAPI speaker = west.AddAvatar(WestOfTheBorder, "Sally Speaker");
                MockClientAPI listener = east.AddAvatar(EastOfTheBorder, "Lena Listener");
                List<SceneObjectPart> spammers = Enumerable.Range(0, 5).Select(i => west.AddPrim(WestOfTheBorder, "Spammer " + i)).ToList();

                for (int i = 0; i < 400; i++)
                {
                    foreach (SceneObjectPart spammer in spammers)
                        west.ObjectSays(spammer, "spam " + i, ChatTypeEnum.Shout, -42);
                    if (i % 13 == 0 && i / 13 < 30)
                        west.AvatarSays(speaker, "avatar line " + i / 13);
                }
                for (int line = (400 - 1) / 13 + 1; line < 30; line++)
                    west.AvatarSays(speaker, "avatar line " + line);

                Assert.That(ChatProcess.Eventually(() => listener.ChatLines.Count >= 30, 15000), Is.True, "the avatar's lines arrived: " + listener.ChatLines.Count);
                Thread.Sleep(300);
                Assert.That(listener.ChatLines.Select(l => l.Message), Is.EqualTo(Enumerable.Range(0, 30).Select(i => "avatar line " + i)), "all thirty, in order");
                Assert.That(west.Scene.StatsReporter.Measurements.ChatRelayDropped, Is.GreaterThan(0), "the spam was dropped, and counted");
            }
        }

        [Test]
        public void ADisposedRelaySendsNothingMore()
        {
            using (ChatProcess west = new ChatProcess((1000, 1000)))
            using (ChatProcess east = new ChatProcess((1001, 1000)))
            {
                ChatProcess.BecomeNeighbours(west, east);
                ManualResetEventSlim release = new ManualResetEventSlim(false);
                int calls = 0;
                west.Chat.Relay.Post = (target, body) => { Interlocked.Increment(ref calls); release.Wait(); return Task.FromResult(200); };
                Scene from = west.Scene;
                ulong to = east.Scene.RegionInfo.RegionHandle;
                byte[] body = ChatRelayEndpointTests.Message(from, east.Scene).ToBytes();

                west.Chat.Relay.Send(from, to, body);
                Assert.That(ChatProcess.Eventually(() => Volatile.Read(ref calls) == 1), Is.True);
                for (int i = 0; i < 5; i++)
                    west.Chat.Relay.Send(from, to, body);
                west.Chat.Close();
                release.Set();
                Thread.Sleep(300);

                Assert.That(Volatile.Read(ref calls), Is.EqualTo(1), "what was queued when the module closed is not sent");
            }
        }

        [Test]
        public void ASpeakerHasABurstAndARateOfItsOwn()
        {
            using (ChatProcess west = new ChatProcess((1000, 1000)))
            {
                long clock = 1000000;
                ChatRelay relay = west.Chat.Relay;
                relay.NowMilliseconds = () => Interlocked.Read(ref clock);
                UUID object1 = UUID.Random(), object2 = UUID.Random(), avatar = UUID.Random();

                int first = 0;
                while (first < 1000 && relay.AdmitSpeaker(object1, false))
                    first++;
                Assert.That(first, Is.EqualTo(ChatRelayRules.ObjectBurst), "an object's burst");
                Assert.That(relay.AdmitSpeaker(object2, false), Is.True, "another object has its own");

                Interlocked.Add(ref clock, 1000);
                int later = 0;
                while (later < 1000 && relay.AdmitSpeaker(object1, false))
                    later++;
                Assert.That(later, Is.EqualTo(ChatRelayRules.ObjectPerSecond), "a second later, the rate");

                int lines = 0;
                while (lines < 1000 && relay.AdmitSpeaker(avatar, true))
                    lines++;
                Assert.That(lines, Is.EqualTo(ChatRelayRules.AvatarBurst), "an avatar's burst is larger");
                Assert.That(ChatRelayRules.AvatarBurst, Is.GreaterThan(ChatRelayRules.ObjectBurst));
            }
        }

        [Test]
        public void TheTableOfSpeakersIsBounded()
        {
            using (ChatProcess west = new ChatProcess((1000, 1000)))
            {
                long clock = 1000000;
                ChatRelay relay = west.Chat.Relay;
                relay.NowMilliseconds = () => Interlocked.Read(ref clock);

                // a flood of one-line objects (a region that rezzes and drops them): the table does not grow with them for ever
                for (int i = 0; i < ChatRelayRules.SpeakerTable * 5; i++)
                {
                    relay.AdmitSpeaker(UUID.Random(), false);
                    if (i % 100 == 0)
                        Interlocked.Add(ref clock, 1500);
                }

                Assert.That(relay.SpeakersTracked, Is.LessThanOrEqualTo(ChatRelayRules.SpeakerTable));
            }
        }

        [Test]
        public void AFullQueueDropsAnObjectsLineBeforeAnAvatarsAndKeepsTheOrder()
        {
            using (ChatProcess west = new ChatProcess((1000, 1000)))
            using (ChatProcess east = new ChatProcess((1001, 1000)))
            {
                ChatProcess.BecomeNeighbours(west, east);
                ManualResetEventSlim release = new ManualResetEventSlim(false);
                List<string> posted = new List<string>();
                int calls = 0;
                west.Chat.Relay.Post = (target, body) =>
                {
                    lock (posted)
                        posted.Add(ChatRelayMessage.Parse(Encoding.UTF8.GetString(body)).Text);
                    Interlocked.Increment(ref calls);
                    release.Wait();
                    return Task.FromResult(200);
                };
                Scene from = west.Scene;
                ulong to = east.Scene.RegionInfo.RegionHandle;
                Func<string, byte[]> body = text =>
                {
                    ChatRelayMessage m = ChatRelayEndpointTests.Message(from, east.Scene, text);
                    return m.ToBytes();
                };

                west.Chat.Relay.Send(from, to, body("in flight"), false);
                Assert.That(ChatProcess.Eventually(() => Volatile.Read(ref calls) == 1), Is.True);
                for (int i = 0; i < ChatRelayRules.QueueLength - 6; i++)
                    west.Chat.Relay.Send(from, to, body("object " + i), false);
                for (int i = 0; i < 10; i++)
                    west.Chat.Relay.Send(from, to, body("avatar " + i), true);
                for (int i = 0; i < 20; i++)
                    west.Chat.Relay.Send(from, to, body("object late " + i), false);

                Assert.That(west.Chat.Relay.Waiting(from.RegionInfo.RegionHandle, to), Is.EqualTo(ChatRelayRules.QueueLength));
                release.Set();
                Assert.That(ChatProcess.Eventually(() => { lock (posted) return posted.Count == 1 + ChatRelayRules.QueueLength; }), Is.True);
                lock (posted)
                {
                    Assert.That(posted.Where(t => t.StartsWith("avatar")), Is.EqualTo(Enumerable.Range(0, 10).Select(i => "avatar " + i)), "every avatar line survived, in order");
                    Assert.That(posted.Count(t => t.StartsWith("object ") && !t.StartsWith("object late")) + posted.Count(t => t.StartsWith("object late")), Is.EqualTo(ChatRelayRules.QueueLength - 10));
                    Assert.That(posted.Last(), Is.EqualTo("object late 19"), "the newest object lines kept");
                    Assert.That(posted.IndexOf("avatar 0"), Is.LessThan(posted.IndexOf("object late 0")), "arrival order kept between the kinds");
                }
                Assert.That(from.StatsReporter.Measurements.ChatRelayDropped, Is.EqualTo(24), "the 24 oldest object lines went: the queue had room for 6 of the 10 avatar lines and 0 of the 20 late ones");
            }
        }
    }

    /// <summary>
    /// A region that leaves a process and one that comes back (review of handoff brief 110, finding 1). The chat module is shared by the regions of a process and is not told when one closes (the simulator's
    /// <c>CloseRegion</c> tells no module), so a region that was closed must not be taken for a region of this process, and a region that returns must not be spoken for by its dead scene.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ChatRelayRegionLifecycleTests
    {
        private static readonly Vector3 WestOfTheBorder = new Vector3(251f, 128f, 30f);
        private static readonly Vector3 EastOfTheBorder = new Vector3(5f, 128f, 30f);

        [Test]
        public void ARegionMovedToAnotherProcessIsSentToOverTheNetwork()
        {
            using (ChatProcess p = new ChatProcess((1000, 1000), (1001, 1000)))
            using (ChatProcess q = new ChatProcess((1001, 1000)))
            {
                p.CloseRegion(p.Scenes[1]);
                p.Introduce(p.Scenes[0], q.Scene);
                q.Introduce(q.Scene, p.Scenes[0]);
                MockClientAPI speaker = p.AddAvatar(p.Scenes[0], WestOfTheBorder, "Sally Speaker");
                MockClientAPI listener = q.AddAvatar(EastOfTheBorder, "Lena Listener");

                p.AvatarSays(speaker, "after the move");

                Assert.That(ChatProcess.Eventually(() => listener.ChatLines.Count == 1), Is.True, "the line arrived in the other process");
                Assert.That(listener.ChatLines[0].Message, Is.EqualTo("after the move"));
            }
        }

        [Test]
        public void ARegionThatReturnsInTheSameProcessIsServedByItsNewSceneAndNotTheDeadOne()
        {
            using (ChatProcess p = new ChatProcess((1000, 1000), (1001, 1000)))
            {
                SceneObjectPart deadHost = p.AddPrim(p.Scenes[1], EastOfTheBorder, "Old Hearer");
                p.AddListen(p.Scenes[1], deadHost, 0);
                Scene dead = p.Scenes[1];
                p.CloseRegion(dead);
                Scene back = p.AddRegion(1001, 1000);
                SceneObjectPart host = p.AddPrim(back, EastOfTheBorder, "New Hearer");
                p.AddListen(back, host, 0);
                MockClientAPI speaker = p.AddAvatar(p.Scenes[0], WestOfTheBorder, "Sally Speaker");
                MockClientAPI neighbour = p.AddAvatar(back, EastOfTheBorder, "Lena Listener");

                p.AvatarSays(speaker, "welcome back");

                Assert.That(neighbour.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "welcome back" }));
                Assert.That(p.HeardBy(back).Select(h => h.Message), Is.EqualTo(new[] { "welcome back" }), "the new scene's listen heard it");

                // and the other way
                MockClientAPI west = p.AddAvatar(p.Scenes[0], new Vector3(250f, 128f, 30f), "West Listener");
                p.AvatarSays(neighbour, "and back again");
                Assert.That(west.ChatLines.Select(l => l.Message), Is.EqualTo(new[] { "and back again" }));
            }
        }

        [Test]
        public void ARegionThatReturnsKeepsItsQueueToANeighbourInAnotherProcess()
        {
            using (ChatProcess p = new ChatProcess((1000, 1000)))
            using (ChatProcess q = new ChatProcess((1001, 1000)))
            {
                ChatProcess.BecomeNeighbours(p, q);
                MockClientAPI listener = q.AddAvatar(EastOfTheBorder, "Lena Listener");
                MockClientAPI first = p.AddAvatar(WestOfTheBorder, "Sally Speaker");
                p.AvatarSays(first, "before");
                Assert.That(ChatProcess.Eventually(() => listener.ChatLines.Count == 1), Is.True);

                p.CloseRegion(p.Scenes[0]);
                Scene back = p.AddRegion(1000, 1000);
                p.Introduce(back, q.Scene);
                q.Introduce(q.Scene, back);
                MockClientAPI second = p.AddAvatar(back, WestOfTheBorder, "Sally Again");
                p.AvatarSays(second, "after");

                Assert.That(ChatProcess.Eventually(() => listener.ChatLines.Count == 2), Is.True, "the returned region's line arrived");
                Assert.That(listener.ChatLines[1].Message, Is.EqualTo("after"));
                Assert.That(back.StatsReporter.Measurements.ChatRelayedOut, Is.EqualTo(1), "counted on the region that sent it");
            }
        }
    }

    /// <summary>
    /// How fast one queue sends (handoff brief 110 part 2: "measure the rate a queue sustains"). An explicit measurement, not a test of a number: it prints messages a second for one queue over the loopback,
    /// against an endpoint with no rate limit (the real one takes <see cref="ChatRelayRules.InboundPerSecond"/> a second from one neighbour). The figure goes in docs/crossings.md.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ChatRelayRateMeasurement
    {
        [Test]
        [Explicit("A measurement: prints the messages a second one queue sustains over the loopback")]
        public void OneQueueSustains()
        {
            using (ChatProcess west = new ChatProcess((1000, 1000)))
            using (ChatProcess east = new ChatProcess(c => c.Configs["Chat"].Set("relay_across_borders", "false"), (1001, 1000)))
            {
                ChatProcess.BecomeNeighbours(west, east);
                int received = 0;
                ChatRelayEndpoint open = new ChatRelayEndpoint(ChatProcess.GridKey, h => h == east.Scene.RegionInfo.RegionHandle ? east.Scene : null,
                    (s, m) => Interlocked.Increment(ref received), null, 1e9, 1e9);
                ((BaseHttpServer)east.Scene.CommsManager.HttpServer).AddHTTPHandler(ChatRelayEndpoint.Path, open.Handle,
                    new HttpHandlerGuard { Authorize = h => Util.CheckHttpAuthorization(ChatProcess.GridKey, h), MaxRequestBytes = InterregionBounds.ChatBytes });

                // lines straight onto the queue (a speaker's own limit would hold a script to its bucket: ChatRelaySpeakerLimitTests)
                ulong toHandle = east.Scene.RegionInfo.RegionHandle;
                byte[] line = ChatRelayEndpointTests.Message(west.Scene, east.Scene, "a line of chat, as long as one usually is", 1, 5).ToBytes();
                west.Chat.Relay.Send(west.Scene, toHandle, line);
                Assert.That(ChatProcess.Eventually(() => Volatile.Read(ref received) == 1), Is.True);

                foreach (int count in new[] { 2000, 2000, 2000 })
                {
                    Volatile.Write(ref received, 0);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    // fill the queue as fast as it takes them and wait for what arrives (the queue drops its oldest when it is full: the count is what arrived)
                    int sent = 0;
                    while (sent < count)
                    {
                        if (west.Chat.Relay.Waiting(west.Scene.RegionInfo.RegionHandle, east.Scene.RegionInfo.RegionHandle) < ChatRelayRules.QueueLength / 2)
                        {
                            west.Chat.Relay.Send(west.Scene, toHandle, line);
                            sent++;
                        }
                        else
                            Thread.Yield();
                    }
                    Assert.That(ChatProcess.Eventually(() => Volatile.Read(ref received) == count, 60000), Is.True);
                    clock.Stop();
                    TestContext.Out.WriteLine("Rate: " + (count / clock.Elapsed.TotalSeconds).ToString("F0") + " messages a second (" + count + " in " + clock.Elapsed.TotalSeconds.ToString("F2") + " s)");
                }
            }
        }
    }
}
