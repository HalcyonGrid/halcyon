using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Grid;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// The bridge's calls to the user server, the grid server and the regions (brief 41 stage 1 item 3), over the XML-RPC the real servers speak, against <see cref="FakeGrid"/>.
    /// What is pinned: the method names and parameter names the servers read, what the bridge takes from each answer, that every call has a timeout, and the delivery rule the
    /// region's <c>MessageTransferModule</c> follows (look the agent up, look the region up, <c>grid_instant_message</c>; retry only when the agent has moved).
    /// </summary>
    [TestFixture]
    public class GridClientTests
    {
        private static readonly Guid Alice = Guid.Parse("11111111-1111-1111-1111-111111111111");
        private static readonly Guid Bob = Guid.Parse("22222222-2222-2222-2222-222222222222");

        private FakeGrid m_grid;
        private GridClient m_client;

        [SetUp]
        public void SetUp()
        {
            m_grid = new FakeGrid();
            m_client = new GridClient(m_grid.Url, m_grid.Url, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(400));
        }

        [TearDown]
        public void TearDown()
        {
            m_client.Dispose();
            m_grid.Dispose();
        }

        [Test]
        public async Task TheUserServerIsAskedByNameWithFirstAndLastTogetherAndTheAnswerIsReducedToIdAndNameWords()
        {
            m_grid.AddUser("Bob", "Builder", Bob);

            AvatarName found = await m_client.GetUserByNameAsync("bob", "builder", CancellationToken.None);

            Assert.That(found, Is.EqualTo(new AvatarName(Bob, "Bob", "Builder")));
            (string method, Hashtable data) = m_grid.Calls.Single();
            Assert.That(method, Is.EqualTo("get_user_by_name"));
            Assert.That(data["avatar_name"], Is.EqualTo("bob builder"), "the user server splits one string on its space");
        }

        [Test]
        public async Task AnUnknownNameIsNullNotAnError()
        {
            Assert.That(await m_client.GetUserByNameAsync("no", "body", CancellationToken.None), Is.Null);
            Assert.That(await m_client.GetUserByIdAsync(Guid.NewGuid(), CancellationToken.None), Is.Null);
            Assert.That(await m_client.GetAgentAsync(Guid.NewGuid(), CancellationToken.None), Is.Null);
        }

        [Test]
        public async Task TheUserServerRefusingThisAddressIsAnErrorWithNoDetailNotAnUnknownUser()
        {
            m_grid.DenyAccess = true;

            GridCallException error = await Assert.ThrowsAsync<GridCallException>(() => m_client.GetUserByNameAsync("bob", "builder", CancellationToken.None));
            Assert.That(error.Message, Is.EqualTo("refused"), "the trust manager's answer is told apart from 'no such avatar' and carries nothing of what was sent");
        }

        [Test]
        public async Task AnAgentIsOnlineOrNotAndTheRegionHandleComesBack()
        {
            m_grid.Agents[Alice] = (true, 1099511627776UL);
            m_grid.Agents[Bob] = (false, 0);

            Assert.That(await m_client.GetAgentAsync(Alice, CancellationToken.None), Is.EqualTo(new AgentState(true, 1099511627776UL)));
            Assert.That((await m_client.GetAgentAsync(Bob, CancellationToken.None)).Online, Is.False);
            Assert.That(m_grid.Calls.First().Data["avatar_uuid"], Is.EqualTo(Alice.ToString()));
        }

        [Test]
        public async Task ARegionIsFoundByHandleAndItsHttpPortIsTheOneThatServesInstantMessages()
        {
            FakeRegion region = m_grid.AddRegion(777);

            RegionAddress address = await m_client.GetRegionAsync(777, CancellationToken.None);

            Assert.That(address, Is.EqualTo(new RegionAddress("127.0.0.1", region.Port)));
            Assert.That(m_grid.Calls.Single().Data["region_handle"], Is.EqualTo("777"));
            Assert.That(await m_client.GetRegionAsync(888, CancellationToken.None), Is.Null);
        }

        [Test]
        public async Task AnImIsSentToTheRegionWithEveryFieldItsHandlerRequiresAndNothingTheCallerDidNotChoose()
        {
            m_grid.AddUser("Bob", "Builder", Bob);
            m_grid.Agents[Bob] = (true, 5);
            FakeRegion region = m_grid.AddRegion(5);
            GridIm im = new GridIm(Alice, "Alice Liddell", Bob, "café \U0001F600 & <b>", 1700000000);

            Assert.That(await m_client.DeliverAsync(im, CancellationToken.None), Is.EqualTo(DeliveryResult.Delivered));

            Hashtable sent = region.Messages.Single();
            foreach (string key in new[] { "from_agent_id", "to_agent_id", "im_session_id", "timestamp", "from_agent_name", "message", "dialog", "from_group", "offline", "parent_estate_id", "position_x", "position_y", "position_z", "region_id", "binary_bucket" })
                Assert.That(sent.ContainsKey(key), Is.True, "the region's handler checks for " + key);
            Assert.That(sent["from_agent_id"], Is.EqualTo(Alice.ToString()));
            Assert.That(sent["to_agent_id"], Is.EqualTo(Bob.ToString()));
            Assert.That(sent["from_agent_name"], Is.EqualTo("Alice Liddell"));
            Assert.That(sent["message"], Is.EqualTo("café \U0001F600 & <b>"), "UTF-8 on the wire: an accent and an emoji arrive whole");
            Assert.That(sent["dialog"], Is.EqualTo("AA=="), "dialog 0 (MessageFromAgent), as one base64 byte");
            Assert.That(sent["offline"], Is.EqualTo("AA=="));
            Assert.That(sent["from_group"], Is.EqualTo("FALSE"));
            Assert.That(sent["timestamp"], Is.EqualTo("1700000000"));
            Assert.That(sent["im_session_id"], Is.EqualTo(new Guid(Alice.ToByteArray().Zip(Bob.ToByteArray(), (a, b) => (byte)(a ^ b)).ToArray()).ToString()), "a conversation's session id is the two ids xor-ed, as a viewer's is");
            Assert.That(sent["binary_bucket"], Is.Null.Or.Empty, "an empty bucket reads back as null or empty; the region treats both as none");
            Assert.That(sent["region_id"], Is.EqualTo(Guid.Empty.ToString()));
        }

        [Test]
        public async Task AnImCarriesTheGridKeyAsTheRegionsAuthorizationHeaderAndTheUserAndGridServerCallsDoNot()
        {
            // Handoff brief 64 stage a: a region refuses grid_instant_message without Authorization: Basic base64(key:key), so the bridge is a sender that must send it.
            using (GridClient keyed = new GridClient(m_grid.Url, m_grid.Url, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(400), "a-real-grid-key"))
            {
                m_grid.AddUser("Bob", "Builder", Bob);
                m_grid.Agents[Bob] = (true, 5);
                FakeRegion region = m_grid.AddRegion(5);

                Assert.That(await keyed.DeliverAsync(new GridIm(Alice, "Alice Liddell", Bob, "hi", 1), CancellationToken.None), Is.EqualTo(DeliveryResult.Delivered));

                Assert.That(region.Authorizations.Single(), Is.EqualTo(Halcyon.Framework.Util.GenerateHttpAuthorization("a-real-grid-key")));
            }
        }

        [Test]
        public async Task AnImWithNoGridKeyConfiguredSendsNoHeader()
        {
            m_grid.Agents[Bob] = (true, 5);
            FakeRegion region = m_grid.AddRegion(5);

            await m_client.DeliverAsync(new GridIm(Alice, "Alice Liddell", Bob, "hi", 1), CancellationToken.None);

            Assert.That(region.Authorizations.Single(), Is.Empty);
        }

        [Test]
        public async Task ACharacterXmlCannotCarryIsRemovedNotFatal()
        {
            m_grid.Agents[Bob] = (true, 5);
            FakeRegion region = m_grid.AddRegion(5);

            Assert.That(await m_client.DeliverAsync(new GridIm(Alice, "Alice Liddell", Bob, "bell\u0007 ring", 1), CancellationToken.None), Is.EqualTo(DeliveryResult.Delivered));
            Assert.That(region.Messages.Single()["message"], Is.EqualTo("bell ring"));
        }

        [Test]
        public async Task AnAgentWhoIsNotOnlineIsNotOnlineAndNoRegionIsBotheredAndAnUnknownAccountIsTheSame()
        {
            FakeRegion region = m_grid.AddRegion(5);
            m_grid.Agents[Bob] = (false, 5);

            Assert.That(await m_client.DeliverAsync(new GridIm(Alice, "Alice Liddell", Bob, "hi", 1), CancellationToken.None), Is.EqualTo(DeliveryResult.NotOnline));
            Assert.That(await m_client.DeliverAsync(new GridIm(Alice, "Alice Liddell", Guid.NewGuid(), "hi", 1), CancellationToken.None), Is.EqualTo(DeliveryResult.NotOnline));
            Assert.That(region.Messages, Is.Empty);
        }

        [Test]
        public async Task ARegionThatRefusesIsTriedOnceMoreOnlyIfTheAgentHasMovedAndNeverTwiceTheSame()
        {
            // The agent is "in" region 5, which says no, and the user server still says region 5: fast failure, one send.
            m_grid.Agents[Bob] = (true, 5);
            FakeRegion refusing = m_grid.AddRegion(5);
            refusing.Success = "FALSE";

            Assert.That(await m_client.DeliverAsync(new GridIm(Alice, "Alice Liddell", Bob, "hi", 1), CancellationToken.None), Is.EqualTo(DeliveryResult.Failed));
            Assert.That(refusing.Messages.Count, Is.EqualTo(1), "the same region is not tried again");
        }

        [Test]
        public async Task AnAgentWhoMovedWhileTheRegionRefusedGetsTheMessageInTheNewRegion()
        {
            FakeRegion old = m_grid.AddRegion(5);
            FakeRegion current = m_grid.AddRegion(6);
            old.Success = "FALSE";
            m_grid.Agents[Bob] = (true, 6);
            // The first lookup says region 5 (where the agent was), the second says region 6 (where the agent is now).
            m_grid.HandleSequence[Bob] = new System.Collections.Concurrent.ConcurrentQueue<ulong>(new ulong[] { 5 });

            Assert.That(await m_client.DeliverAsync(new GridIm(Alice, "Alice Liddell", Bob, "hi", 1), CancellationToken.None), Is.EqualTo(DeliveryResult.Delivered));
            Assert.That(old.Messages.Count, Is.EqualTo(1));
            Assert.That(current.Messages.Single()["message"], Is.EqualTo("hi"));
        }

        [Test]
        public async Task ARegionThatNeverAnswersIsGivenUpAtTheRegionTimeoutAndTheCallEndsSoonAfter()
        {
            m_grid.Agents[Bob] = (true, 5);
            FakeRegion silent = m_grid.AddRegion(5);
            silent.Success = null;

            Stopwatch watch = Stopwatch.StartNew();
            DeliveryResult result = await m_client.DeliverAsync(new GridIm(Alice, "Alice Liddell", Bob, "hi", 1), CancellationToken.None);
            watch.Stop();

            Assert.That(result, Is.EqualTo(DeliveryResult.Failed));
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)), "400 ms for the region, one attempt, no retry of the same region");
        }

        [Test]
        public async Task ARegionTheGridServerDoesNotKnowIsAFailureNotACrash()
        {
            m_grid.Agents[Bob] = (true, 12345);

            Assert.That(await m_client.DeliverAsync(new GridIm(Alice, "Alice Liddell", Bob, "hi", 1), CancellationToken.None), Is.EqualTo(DeliveryResult.Failed));
        }

        [Test]
        public async Task AUserServerThatDoesNotAnswerIsAFailureAtTheCallTimeoutAndEveryCallHasOne()
        {
            using (GridClient quick = new GridClient(m_grid.Url, m_grid.Url, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300)))
            {
                m_grid.Hang = true;
                Stopwatch watch = Stopwatch.StartNew();

                GridCallException error = await Assert.ThrowsAsync<GridCallException>(() => quick.GetAgentAsync(Bob, CancellationToken.None));
                Assert.That(error.Message, Is.EqualTo("timeout"));
                Assert.That(await quick.DeliverAsync(new GridIm(Alice, "Alice Liddell", Bob, "hi", 1), CancellationToken.None), Is.EqualTo(DeliveryResult.Failed));
                Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(4)));
            }
        }

        [Test]
        public async Task AServerThatIsNotThereIsAnErrorThatNamesNoAddress()
        {
            using (GridClient lost = new GridClient("http://127.0.0.1:1", "http://127.0.0.1:1", TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)))
            {
                GridCallException error = await Assert.ThrowsAsync<GridCallException>(() => lost.GetUserByNameAsync("bob", "builder", CancellationToken.None));
                Assert.That(error.Message, Does.Not.Contain("127.0.0.1"));
                // Windows takes about two seconds to refuse a connection to a closed port (it retries the SYN), so the two-second limit of this client can answer first: "timeout".
                Assert.That(error.Message, Is.AnyOf("unreachable", "timeout"));
            }
        }
    }
}
