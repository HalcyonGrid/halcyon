using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Xml.Serialization;
using Halcyon.ImBridge.Data;
using Halcyon.ImBridge.Offline;
using Halcyon.ServiceHost;
using Halcyon.ServiceHost.Tests.Contract;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using Halcyon.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// The <c>service</c> offline upstream (brief 41 stage 2 item 1, decision 5): the region's <c>SaveMessage</c> becomes the offline message service's <c>store</c>, and its
    /// <c>RetrieveMessages</c> becomes <c>claim</c> followed by <c>ack</c> of what the reply held. The service is a test class (<see cref="FakeOfflineService"/>) that keeps the protocol's
    /// lease: a claimed row is not handed out again until the lease lapses, an acknowledgement deletes exactly the rows of its claim. The guarantee is at least the legacy page's, and
    /// the one place it is better is tested here: <b>nothing is acknowledged before the reply has been written to the region</b>, and a reply that could not be written releases the claim.
    /// </summary>
    [TestFixture]
    public class OfflineServiceUpstreamTests
    {
        private static readonly Guid Alice = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
        private static readonly Guid Bob = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
        private static readonly Guid Carol = Guid.Parse("cccccccc-0000-0000-0000-00000000000c");
        private static readonly string Secret = ImBridgeContractTests.Secret;

        private FakeGrid m_grid;
        private FakeImStore m_store;
        private FakeOfflineService m_service;
        private List<XElement> m_sent;
        private ServiceApp m_app;
        private ImBridgeSettings m_settings;

        [SetUp]
        public void SetUp()
        {
            m_grid = new FakeGrid();
            m_store = new FakeImStore();
            m_store.AddActiveLink(Alice, "a-abc12345");
            m_store.Accounts[Alice] = new AccountInfo(Alice, "Alice", "Liddell", false);
            m_service = new FakeOfflineService();
            m_sent = new List<XElement>();
            m_app = Start(m_service.Url);
        }

        [TearDown]
        public void TearDown()
        {
            m_app?.Dispose();
            m_service.Dispose();
            m_grid.Dispose();
        }

        private ServiceApp Start(string url, string token = FakeOfflineService.Token)
        {
            ImBridgeSettings settings = ImBridgeContractTests.Valid();
            settings.ListenAddress = "127.0.0.1";
            settings.Port = 0;
            settings.OfflineUpstream = "service";
            settings.OfflineUpstreamUrl = url;
            settings.OfflineUpstreamToken = token;
            Assert.That(settings.Problems(), Is.Empty);
            m_settings = settings;

            ServiceApp app = ServiceProgram.CreateApp(ImBridgeService.CreateDefinition(s =>
            {
                Halcyon.ImBridge.Grid.GridClient grid = new Halcyon.ImBridge.Grid.GridClient(m_grid.Url, m_grid.Url, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1));
                OfflineUpstream upstream = new OfflineUpstream(s);
                var messenger = new Halcyon.ImBridge.Messaging.BridgeMessenger(s, m_store, grid, stanza =>
                {
                    lock (m_sent)
                        m_sent.Add(stanza);
                    return Task.FromResult(true);
                }, TimeProvider.System, upstream: upstream);
                return new ImBridgeRuntime(s, m_store, grid, null, messenger, upstream);
            }), settings);
            app.Start();
            return app;
        }

        private string Url(string path)
        {
            return m_app.Addresses.First().Replace("[::]", "127.0.0.1").Replace("0.0.0.0", "127.0.0.1").TrimEnd('/') + path;
        }

        private static async Task<(int Status, byte[] Body)> Post(string url, byte[] body)
        {
            using (HttpClient client = new HttpClient())
            using (ByteArrayContent content = new ByteArrayContent(body))
            {
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/xml");
                using (HttpResponseMessage response = await client.PostAsync(url, content))
                    return ((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync());
            }
        }

        private Task<(int Status, byte[] Body)> Save(byte[] body)
        {
            return Post(Url(ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/"), body);
        }

        private Task<(int Status, byte[] Body)> Retrieve(Guid agent)
        {
            return Post(Url(ImBridgeSettings.HookPrefix + Secret + "/RetrieveMessages/"), Encoding.UTF8.GetBytes("<UUID><Guid>" + agent + "</Guid></UUID>"));
        }

        private static bool Boolean(byte[] reply)
        {
            using (MemoryStream stream = new MemoryStream(reply))
                return (bool)new XmlSerializer(typeof(bool)).Deserialize(stream);
        }

        private static List<GridInstantMessage> Messages(byte[] reply)
        {
            using (MemoryStream stream = new MemoryStream(reply))
                return (List<GridInstantMessage>)new XmlSerializer(typeof(List<GridInstantMessage>)).Deserialize(stream);
        }

        private static async Task<bool> Eventually(Func<bool> done)
        {
            for (int i = 0; i < 100 && !done(); i++)
                await Task.Delay(50);
            return done();
        }

        // ---- SaveMessage becomes store -------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task SaveMessageBecomesAStoreWithEveryFieldTheBearerTokenAndTheServicesAnswerIsTheAnswer()
        {
            byte[] body = File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "SaveMessage.body"));

            var reply = await Save(body);

            Assert.That(Boolean(reply.Body), Is.True);
            FakeOfflineService.Seen store = m_service.Calls("/offline/v1/store").Single();
            Assert.That(store.Authorization, Is.EqualTo("Bearer " + FakeOfflineService.Token));
            JsonObject sent = store.Body;
            Assert.That((string)sent["fromAgentId"], Is.EqualTo("11111111-2222-3333-4444-555555555555"));
            Assert.That((string)sent["fromAgentName"], Is.EqualTo("Bob Builder"));
            Assert.That((string)sent["toAgentId"], Is.EqualTo("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"));
            Assert.That((int)sent["dialog"], Is.EqualTo(0));
            Assert.That((bool)sent["fromGroup"], Is.False);
            Assert.That((string)sent["message"], Is.EqualTo("hi & <you> \U0001F600 \"q\""), "the text as it was sent: the service stores raw text and the serialiser escapes");
            Assert.That((string)sent["imSessionId"], Is.EqualTo("bbbbbbbb-9999-ffff-9999-bbbbbbbbbbbb"));
            Assert.That((int)sent["offline"], Is.EqualTo(1));
            Assert.That((string)sent["binaryBucket"], Is.EqualTo("AQID"));
            Assert.That((uint)sent["parentEstateId"], Is.EqualTo(1u));
            Assert.That((string)sent["regionId"], Is.EqualTo("99999999-8888-7777-6666-555555555555"));
            Assert.That((uint)sent["timestamp"], Is.EqualTo(1700000000u));
            Assert.That((double)sent["position"]["x"], Is.EqualTo(1.0));
            Assert.That((double)sent["position"]["y"], Is.EqualTo(2.0));
            Assert.That((double)sent["position"]["z"], Is.EqualTo(3.0));
            Assert.That(m_service.Rows(Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")), Has.Length.EqualTo(1));
        }

        [Test]
        public async Task ARefusalIsFalseToTheRegionSoTheSenderIsToldItWasNotSavedUnlessThePhoneGotTheMessage()
        {
            m_service.RefuseStoreWith = _ => "mailbox_full";

            var unlinked = await Save(Encoding.UTF8.GetBytes(ImBridgeContractTests.TextIm(Alice, "Alice Liddell", Bob, "to a box that is full")));
            var linked = await Save(Encoding.UTF8.GetBytes(ImBridgeContractTests.TextIm(Bob, "Bob Builder", Alice, "to a phone and a full box")));

            Assert.That(Boolean(unlinked.Body), Is.False, "nothing took it");
            Assert.That(Boolean(linked.Body), Is.True, "the phone has it, so it was taken");
        }

        [Test]
        public async Task AServiceThatDoesNotAnswerLeavesThePhoneToDecideAndNeverRetriesAStore()
        {
            m_service.StoreStatus = 503;

            var unlinked = await Save(Encoding.UTF8.GetBytes(ImBridgeContractTests.TextIm(Alice, "Alice Liddell", Bob, "x")));
            var linked = await Save(Encoding.UTF8.GetBytes(ImBridgeContractTests.TextIm(Bob, "Bob Builder", Alice, "y")));

            Assert.That(Boolean(unlinked.Body), Is.False);
            Assert.That(Boolean(linked.Body), Is.True);
            Assert.That(m_service.Calls("/offline/v1/store"), Has.Length.EqualTo(2), "one call for each message: a store is not idempotent and is never retried");
        }

        [Test]
        public async Task ABodyThatIsNotAnInstantMessageIsAFourHundredAndNothingIsStored()
        {
            var reply = await Save(Encoding.UTF8.GetBytes("<not-an-im/>"));

            Assert.That(reply.Status, Is.EqualTo(400));
            Assert.That(m_service.Requests, Is.Empty);
        }

        [Test]
        public async Task ACommandToTheServiceAvatarIsHandledAndNeverStored()
        {
            var reply = await Save(Encoding.UTF8.GetBytes(ImBridgeContractTests.TextIm(Alice, "Alice Liddell", Guid.Parse(m_settings.ServiceAvatarId), "help")));

            Assert.That(Boolean(reply.Body), Is.True);
            Assert.That(m_service.Requests, Is.Empty, "the service avatar never logs in: nothing would read it");
        }

        // ---- RetrieveMessages becomes claim and ack ------------------------------------------------------------------------------------------------------

        [Test]
        public async Task RetrieveMessagesClaimsAndTheReplyHoldsTheMessagesInTheOrderStoredThenTheirIdsAreAcknowledged()
        {
            long first = m_service.Add(Alice, "first & <b>one</b> \U0001F600");
            long second = m_service.Add(Alice, "second", from: Carol, fromName: "Carol Offline");
            m_service.Add(Bob, "for someone else");

            var reply = await Retrieve(Alice);

            List<GridInstantMessage> messages = Messages(reply.Body);
            Assert.That(messages.Select(m => m.message), Is.EqualTo(new[] { "first & <b>one</b> \U0001F600", "second" }));
            Assert.That(messages[0].fromAgentName, Is.EqualTo("Bob Builder"));
            Assert.That(messages[1].fromAgentID, Is.EqualTo(Carol));
            Assert.That(messages[0].toAgentID, Is.EqualTo(Alice));
            Assert.That(messages[0].offline, Is.EqualTo((byte)1));
            Assert.That(messages[0].binaryBucket, Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(messages[0].ParentEstateID, Is.EqualTo(1u));
            Assert.That(messages[0].timestamp, Is.EqualTo(1700000000u));
            Assert.That(messages[0].Position.X, Is.EqualTo(1.5f));

            Assert.That(await Eventually(() => m_service.Calls("/offline/v1/ack").Length == 1), Is.True, "one acknowledgement for the one claim");
            FakeOfflineService.Seen ack = m_service.Calls("/offline/v1/ack").Single();
            FakeOfflineService.Seen claim = m_service.Calls("/offline/v1/claim").First();
            Assert.That(ack.Sequence, Is.GreaterThan(claim.Sequence));
            Assert.That(ack.Body["delivered"].AsArray().Select(n => (long)n), Is.EqualTo(new[] { first, second }));
            Assert.That(ack.Body["failed"].AsArray(), Is.Empty);
            Assert.That((string)ack.Body["agentId"], Is.EqualTo(Alice.ToString()));
            Assert.That(m_service.Rows(Alice), Is.Empty, "deleted by the acknowledgement");
            Assert.That(m_service.Rows(Bob), Has.Length.EqualTo(1), "someone else's mailbox is untouched");
            Assert.That(claim.Authorization, Is.EqualTo("Bearer " + FakeOfflineService.Token));
        }

        [Test]
        public async Task ANothingToHandOverIsAnEmptyListTheRegionReadsAsNoMessages()
        {
            var reply = await Retrieve(Alice);

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(Messages(reply.Body), Is.Empty);
            Assert.That(m_service.Calls("/offline/v1/ack"), Is.Empty, "nothing was claimed, so nothing to acknowledge");
        }

        [Test]
        public async Task ASecondRetrievalWhileTheLeaseHoldsIsEmptyAndAFailedAcknowledgementLosesNothingBecauseTheRowsComeBackWhenTheLeaseLapses()
        {
            m_service.Add(Alice, "kept until acknowledged");
            m_service.AckStatus = 500;

            var first = await Retrieve(Alice);
            Assert.That(Messages(first.Body), Has.Count.EqualTo(1));
            Assert.That(await Eventually(() => m_service.Calls("/offline/v1/ack").Length == 1), Is.True);

            var second = await Retrieve(Alice);
            Assert.That(Messages(second.Body), Is.Empty, "the row is leased: a second claim for the same agent is empty");
            Assert.That(m_service.Rows(Alice), Has.Length.EqualTo(1), "an acknowledgement that failed deleted nothing");

            m_service.LapseLeases();
            m_service.AckStatus = 200;
            var third = await Retrieve(Alice);
            Assert.That(Messages(third.Body).Select(m => m.message), Is.EqualTo(new[] { "kept until acknowledged" }), "at least once: the next claim hands it over again");
            Assert.That(await Eventually(() => m_service.Rows(Alice).Length == 0), Is.True);
        }

        [Test]
        public async Task AClaimThatCameBackFullIsFollowedByAnotherUpToTheBoundAndEachClaimIsAcknowledgedOnItsOwn()
        {
            m_service.Batch = 2;
            for (int i = 1; i <= 5; i++)
                m_service.Add(Alice, "message " + i);

            var reply = await Retrieve(Alice);

            Assert.That(Messages(reply.Body).Select(m => m.message), Is.EqualTo(new[] { "message 1", "message 2", "message 3", "message 4", "message 5" }));
            Assert.That(m_service.Calls("/offline/v1/claim").Length, Is.EqualTo(3), "two, two, one: the rounds of one retrieval are bounded at three, a mailbox plus a margin");
            Assert.That(await Eventually(() => m_service.Calls("/offline/v1/ack").Length == 3), Is.True, "one acknowledgement for each claim that leased something");
            Assert.That(m_service.Calls("/offline/v1/ack").Select(a => (string)a.Body["claimId"]).Distinct().Count(), Is.EqualTo(3));
            Assert.That(await Eventually(() => m_service.Rows(Alice).Length == 0), Is.True);
        }

        [Test]
        public async Task AMailboxBiggerThanTheBoundLeavesTheRestWaitingForTheNextRetrievalNotLostAndNotClaimedAndSatOn()
        {
            m_service.Batch = 2;
            for (int i = 1; i <= 7; i++)
                m_service.Add(Alice, "message " + i);

            var reply = await Retrieve(Alice);

            Assert.That(Messages(reply.Body), Has.Count.EqualTo(6));
            Assert.That(m_service.Calls("/offline/v1/claim").Length, Is.EqualTo(3));
            Assert.That(await Eventually(() => m_service.Rows(Alice).Length == 1), Is.True, "the seventh was never claimed: it is still there, unleased");
            Assert.That(m_service.Rows(Alice).Single().ClaimId, Is.Null);
        }

        [Test]
        public async Task AMessageTheBridgeCannotBuildIsReportedFailedSoTheServiceReleasesItAndTheOthersAreStillDelivered()
        {
            long good = m_service.Add(Alice, "readable");
            long bad = m_service.Add(Alice, "unreadable", adjust: message => message["fromAgentId"] = "this-is-not-a-uuid");

            var reply = await Retrieve(Alice);

            Assert.That(Messages(reply.Body).Select(m => m.message), Is.EqualTo(new[] { "readable" }));
            Assert.That(await Eventually(() => m_service.Calls("/offline/v1/ack").Length == 1), Is.True);
            FakeOfflineService.Seen ack = m_service.Calls("/offline/v1/ack").Single();
            Assert.That(ack.Body["delivered"].AsArray().Select(n => (long)n), Is.EqualTo(new[] { good }));
            Assert.That(ack.Body["failed"].AsArray().Select(n => (long)n), Is.EqualTo(new[] { bad }));
        }

        [Test]
        public async Task AServiceThatCannotClaimIsAGatewayErrorAndNothingIsAcknowledged()
        {
            m_service.Add(Alice, "waiting");
            m_service.ClaimStatus = 503;

            var reply = await Retrieve(Alice);

            Assert.That(reply.Status, Is.EqualTo(502));
            Assert.That(m_service.Calls("/offline/v1/ack"), Is.Empty);
        }

        [Test]
        public async Task AClaimThatRunsPastTheBudgetLetsTheEarlierRoundsOutAndALateFirstClaimIsAGatewayErrorNeverAnUnhandledFailure()
        {
            TimeSpan original = OfflineHook.ClaimBudget;
            OfflineHook.ClaimBudget = TimeSpan.FromMilliseconds(600);
            try
            {
                m_service.Batch = 2;
                for (int i = 1; i <= 4; i++)
                    m_service.Add(Alice, "message " + i);
                m_service.ClaimDelays.AddRange(new[] { TimeSpan.Zero, TimeSpan.FromSeconds(3) });

                var reply = await Retrieve(Alice);

                Assert.That(reply.Status, Is.EqualTo(200));
                Assert.That(Messages(reply.Body).Select(m => m.message), Is.EqualTo(new[] { "message 1", "message 2" }), "the first round went out, the second ran past the budget");
                Assert.That(await Eventually(() => m_service.Calls("/offline/v1/ack").Length == 1), Is.True, "and only the first round was acknowledged");

                m_service.ClaimDelays.Clear();
                m_service.ClaimDelays.Add(TimeSpan.FromSeconds(3));
                var late = await Retrieve(Alice);
                Assert.That(late.Status, Is.EqualTo(502), "nothing claimed in time");
            }
            finally
            {
                OfflineHook.ClaimBudget = original;
            }
        }

        [TestCase(1)]
        [TestCase(2)]
        public async Task ARegionThatDisconnectsMidRetrievalReleasesTheEarlierRoundsInsteadOfLeavingThemLeased(int slowRound)
        {
            m_service.Batch = 2;
            for (int i = 1; i <= 6; i++)
                m_service.Add(Alice, "message " + i);
            for (int r = 0; r < slowRound; r++)
                m_service.ClaimDelays.Add(TimeSpan.Zero);
            m_service.ClaimDelays.Add(TimeSpan.FromSeconds(4));

            using (HttpClient client = new HttpClient())
            using (CancellationTokenSource abort = new CancellationTokenSource(TimeSpan.FromMilliseconds(800)))
            using (ByteArrayContent content = new ByteArrayContent(Encoding.UTF8.GetBytes("<UUID><Guid>" + Alice + "</Guid></UUID>")))
            {
                await Assert.CatchAsync<OperationCanceledException>(async () => await client.PostAsync(Url(ImBridgeSettings.HookPrefix + Secret + "/RetrieveMessages/"), content, abort.Token));
            }

            Assert.That(await Eventually(() => m_service.Calls("/offline/v1/ack").Length == slowRound), Is.True, "one acknowledgement for each round that had leased something");
            foreach (FakeOfflineService.Seen ack in m_service.Calls("/offline/v1/ack"))
            {
                Assert.That(ack.Body["delivered"].AsArray(), Is.Empty, "nothing was delivered: the region went away");
                Assert.That(ack.Body["failed"].AsArray(), Has.Count.EqualTo(2), "released");
            }

            Assert.That(m_service.Rows(Alice).Count(r => r.ClaimId == null), Is.GreaterThanOrEqualTo(slowRound * 2), "the earlier rounds' rows are released, not left leased");
            Assert.That(m_service.Rows(Alice), Has.Length.EqualTo(6), "and nothing was deleted");
        }

        [Test]
        public async Task ABodyThatNamesNoAgentIsAFourHundredAndNothingIsClaimed()
        {
            var reply = await Post(Url(ImBridgeSettings.HookPrefix + Secret + "/RetrieveMessages/"), Encoding.UTF8.GetBytes("<UUID><Guid>not-a-guid</Guid></UUID>"));

            Assert.That(reply.Status, Is.EqualTo(400));
            Assert.That(m_service.Requests, Is.Empty);
        }

        // ---- the ordering the guarantee rests on -----------------------------------------------------------------------------------------------------------

        [Test]
        public async Task NothingIsAcknowledgedUntilTheReplyHasBeenWrittenAndThenTheMessagesAreReportedDelivered()
        {
            List<string> events = new List<string>();
            DefaultHttpContext context = new DefaultHttpContext();
            context.Response.Body = new RecordingStream(events, fail: false);
            OfflineHook.AckAfterWriteResult result = new OfflineHook.AckAfterWriteResult(Encoding.UTF8.GetBytes("<x/>"), "text/xml", written =>
            {
                events.Add("ack(written=" + written + ")");
                return Task.CompletedTask;
            });

            await result.ExecuteAsync(context);

            Assert.That(events, Is.EqualTo(new[] { "write", "ack(written=True)" }), "the write comes first");
            Assert.That(context.Response.StatusCode, Is.EqualTo(200));
            Assert.That(context.Response.ContentType, Is.EqualTo("text/xml"));
        }

        [Test]
        public async Task AReplyThatCouldNotBeWrittenReleasesTheClaimInsteadOfDeletingMessagesTheRegionNeverGot()
        {
            List<string> events = new List<string>();
            DefaultHttpContext context = new DefaultHttpContext();
            context.Response.Body = new RecordingStream(events, fail: true);
            OfflineHook.AckAfterWriteResult result = new OfflineHook.AckAfterWriteResult(Encoding.UTF8.GetBytes("<x/>"), "text/xml", written =>
            {
                events.Add("ack(written=" + written + ")");
                return Task.CompletedTask;
            });

            await result.ExecuteAsync(context);   // the failure is not an error of the request: the claim is released

            Assert.That(events, Is.EqualTo(new[] { "write", "ack(written=False)" }));
        }

        [Test]
        public async Task AnAcknowledgementThatThrowsDoesNotFailTheRequestWhoseReplyWasAlreadyWritten()
        {
            DefaultHttpContext context = new DefaultHttpContext();
            context.Response.Body = new RecordingStream(new List<string>(), fail: false);
            OfflineHook.AckAfterWriteResult result = new OfflineHook.AckAfterWriteResult(Encoding.UTF8.GetBytes("<x/>"), "text/xml", _ => throw new HttpRequestException("the service is away"));

            await result.ExecuteAsync(context);   // must not throw
        }

        private sealed class RecordingStream : MemoryStream
        {
            private readonly List<string> m_events;
            private readonly bool m_fail;

            public RecordingStream(List<string> events, bool fail)
            {
                m_events = events;
                m_fail = fail;
            }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                m_events.Add("write");
                if (m_fail)
                    throw new IOException("the connection went away");
                return base.WriteAsync(buffer, cancellationToken);
            }
        }

        // ---- the log ---------------------------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task NeitherTheServiceTokenNorAMessageBodyNorANameReachesTheLogWhateverTheServiceDoes()
        {
            using (LogCapture log = new LogCapture())
            {
                m_service.Add(Alice, "retrieved-secret-body-xyz");
                await Save(Encoding.UTF8.GetBytes(ImBridgeContractTests.TextIm(Bob, "Bob Builder", Carol, "stored-secret-body-xyz")));
                await Retrieve(Alice);
                m_service.StoreStatus = 500;
                m_service.ClaimStatus = 500;
                await Save(Encoding.UTF8.GetBytes(ImBridgeContractTests.TextIm(Bob, "Bob Builder", Carol, "failed-secret-body-xyz")));
                await Retrieve(Alice);
                await Task.Delay(200);

                string everything = log.Text();
                Assert.That(everything, Does.Not.Contain(FakeOfflineService.Token));
                Assert.That(everything, Does.Not.Contain("secret-body-xyz"));
                Assert.That(everything, Does.Not.Contain("Bob Builder"));
                Assert.That(everything, Does.Not.Contain(m_service.Url), "the upstream's address is the operator's and stays out of the log lines");
            }
        }
    }
}
