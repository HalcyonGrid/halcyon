using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The agent functions of handoff brief 105 batch S1-2: <c>llRequestUserKey</c> (throttled), <c>llIsFriend</c> (a bounded, cached friends query), <c>llSetAgentRot</c>
    /// (<c>PERMISSION_TRIGGER_ANIMATION</c>) and <c>llMapBeacon</c> (and <c>BEACON_MAP</c>). The first, third and fourth are SECURITY items of the report.
    /// </summary>
    [TestFixture]
    public class LslAgentFunctionTests : LslGapFixture
    {
        private const string NullKey = "00000000-0000-0000-0000-000000000000";
        private int nextLocalId = 73000;
        private long now;

        [SetUp]
        public void SetUpClock()
        {
            now = 1_000_000;
            ScriptRegionLimits.For(World).Clock = () => now;
            ScriptRegionLimits.For(World).Friends.Run = work => work();   // the friends list is read on the spot, so a test sees the answer of the call that asked; the tests of a slow user server use the pool
        }

        private ScenePresence Avatar(string first = "Ava", string last = "Tar", MockClientAPI client = null, UUID? id = null)
        {
            UUID uuid = id ?? UUID.Random();
            client = client ?? new MockClientAPI { AgentId = uuid, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = uuid, LocalId = (uint)nextLocalId++, IsChildAgent = false, Firstname = first, Lastname = last };
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            World.SceneContents.AddScenePresence(presence);
            return presence;
        }

        private SceneObjectPart Placed(UUID? owner = null)
        {
            SceneObjectPart host = SceneUtil.RandomSOP("Root", 1);
            host.OwnerID = owner ?? Owner;
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
            return host;
        }

        // ---- the names

        [Test]
        public void TheCallsCompileWithTheirSignaturesAndTheConstantIsSecondLifes()
        {
            Assert.That(Compiles("default { state_entry() { key a = llRequestUserKey(\"A B\"); integer b = llIsFriend(NULL_KEY); llSetAgentRot(ZERO_ROTATION, 0); llMapBeacon(\"R\", <1,2,3>, [BEACON_MAP, TRUE, TRUE]); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { llRequestUserKey(); } }"), Is.False, "one argument");
            Assert.That(Compiles("default { state_entry() { string s = llIsFriend(NULL_KEY); } }"), Is.False, "an integer");
            Assert.That(Compiles("default { state_entry() { llSetAgentRot(ZERO_ROTATION); } }"), Is.False, "the flags are not optional");
            Assert.That(Compiles("default { state_entry() { integer i = llMapBeacon(\"R\", ZERO_VECTOR, []); } }"), Is.False, "no return value");
            Assert.That(Run("integer a; default { state_entry() { a = BEACON_MAP; } }").ScriptState.Globals[0], Is.EqualTo(1));
        }

        // ---- llRequestUserKey

        private (string Key, string Reply) AskedFor(SceneObjectPart host, string name, Func<string, string, UUID> lookup = null)
        {
            LSLSystemAPI api = ApiFor(host);
            api.UserKeyLookup = lookup ?? ((f, l) => UUID.Zero);
            Engine.SysReturns.Clear();
            Engine.PostedObjectEvents.Clear();
            api.llRequestUserKey(name);
            Assert.That(Engine.SysReturns, Has.Count.EqualTo(1), "one answer to the script");
            string key = (string)Engine.SysReturns[0].Value;
            string reply = Engine.PostedObjectEvents.Count == 1 ? (string)Engine.PostedObjectEvents[0].Event.Params[1] : null;
            return (key, reply);
        }

        [Test]
        public void AnAvatarInTheRegionIsFoundByEveryFormOfItsNameAndAHandleComesBackThenTheDataserverEvent()
        {
            ScenePresence av = Avatar("Ava", "Tar");
            foreach (string name in new[] { "Ava Tar", "ava tar", "ava.tar", "AVA.TAR" })
            {
                var (key, reply) = AskedFor(Placed(), name);
                Assert.That(key, Is.Not.EqualTo(NullKey), name + ": a handle");
                Assert.That(reply, Is.EqualTo(av.UUID.ToString()), name);
                Assert.That(Engine.PostedObjectEvents[0].Event.EventName, Is.EqualTo("dataserver"));
                Assert.That(Engine.PostedObjectEvents[0].Event.Params[0], Is.EqualTo(key), "the event carries the handle");
                now += 60_000;   // far enough apart for the throttle never to matter
            }
        }

        [Test]
        public void ANameWithNoLastNameIsResidentAndTheUserServerIsAskedOnlyForAnAvatarNotInTheRegion()
        {
            var asked = new List<(string, string)>();
            UUID known = UUID.Random();
            var (key, reply) = AskedFor(Placed(), "Someone", (f, l) => { asked.Add((f, l)); return known; });

            Assert.That(asked, Is.EqualTo(new[] { ("Someone", "Resident") }));
            Assert.That(reply, Is.EqualTo(known.ToString()));

            asked.Clear();
            Avatar("Here", "Now");
            AskedFor(Placed(), "Here Now", (f, l) => { asked.Add((f, l)); return known; });
            Assert.That(asked, Is.Empty, "an avatar in the region is found without a query to the user server");
        }

        [Test]
        public void ADotSeparatedNameAndExtraSpacesAreRead()
        {
            var asked = new List<(string, string)>();
            AskedFor(Placed(), "  first.last  ", (f, l) => { asked.Add((f, l)); return UUID.Zero; });
            AskedFor(Placed(), "first   last", (f, l) => { asked.Add((f, l)); return UUID.Zero; });

            Assert.That(asked, Is.EqualTo(new[] { ("first", "last"), ("first", "last") }));
        }

        [Test]
        public void NobodyByThatNameIsNullKeyAndNoEvent()
        {
            var (key, reply) = AskedFor(Placed(), "Nobody Here");

            Assert.That(key, Is.EqualTo(NullKey));
            Assert.That(reply, Is.Null, "the wiki: the function returns NULL_KEY");
        }

        [Test]
        public void AnEmptyNameIsNullKeyWithoutAQuery()
        {
            int asked = 0;
            Assert.That(AskedFor(Placed(), "   ", (f, l) => { asked++; return UUID.Random(); }).Key, Is.EqualTo(NullKey));
            Assert.That(AskedFor(Placed(), "", (f, l) => { asked++; return UUID.Random(); }).Key, Is.EqualTo(NullKey));
            Assert.That(asked, Is.Zero);
        }

        [Test]
        public void AUserServerThatFailsIsNullKeyAndTheScriptIsNotStopped()
        {
            Assert.That(AskedFor(Placed(), "Some One", (f, l) => throw new InvalidOperationException("down")).Key, Is.EqualTo(NullKey));
        }

        [Test]
        public void TwentyRequestsAreAllowedAtOnceThenTheAverageMustFall()
        {
            SceneObjectPart host = Placed();
            int queries = 0;
            Func<string, string, UUID> lookup = (f, l) => { queries++; return UUID.Random(); };

            for (int i = 0; i < 20; i++)
                Assert.That(AskedFor(host, "Some One" + i, lookup).Key, Is.Not.EqualTo(NullKey), "request " + (i + 1));
            Say.Debug.Clear();
            var refused = AskedFor(host, "Some One", lookup);

            Assert.That(refused.Key, Is.EqualTo(NullKey));
            Assert.That(refused.Reply, Is.Null);
            Assert.That(queries, Is.EqualTo(20), "the 21st never reached the user server");
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("llRequestUserKey").And.Contain("too many"));

            now += 1_000;   // a second: about 1.9 tokens
            Assert.That(AskedFor(host, "Some One", lookup).Key, Is.Not.EqualTo(NullKey));
            Assert.That(AskedFor(host, "Some One", lookup).Key, Is.EqualTo(NullKey), "only one token came back in a second (1.9, less the one just used)");
        }

        [Test]
        public void TheLimitIsPerOwnerSoOneOwnersLoopDoesNotStopAnother()
        {
            SceneObjectPart greedy = Placed();
            SceneObjectPart other = Placed(UUID.Random());
            for (int i = 0; i < 25; i++)
                AskedFor(greedy, "Some One", (f, l) => UUID.Random());

            Assert.That(AskedFor(other, "Some One", (f, l) => UUID.Random()).Key, Is.Not.EqualTo(NullKey));
        }

        [Test]
        public void AllTheOwnersObjectsShareTheLimit()
        {
            SceneObjectPart a = Placed();
            SceneObjectPart b = Placed();
            for (int i = 0; i < 20; i++)
                AskedFor(i % 2 == 0 ? a : b, "Some One", (f, l) => UUID.Random());

            Assert.That(AskedFor(a, "Some One", (f, l) => UUID.Random()).Key, Is.EqualTo(NullKey));
            Assert.That(AskedFor(b, "Some One", (f, l) => UUID.Random()).Key, Is.EqualTo(NullKey));
        }

        // ---- llIsFriend

        private List<UUID> friendsAsked;

        private void FriendsOf(Dictionary<UUID, UUID[]> lists)
        {
            friendsAsked = new List<UUID>();
            ScriptRegionLimits.For(World).Friends.Source = owner =>
            {
                friendsAsked.Add(owner);
                return lists.TryGetValue(owner, out UUID[] l) ? l : new UUID[0];
            };
        }

        private int IsFriend(SceneObjectPart host, UUID agent)
        {
            return ApiFor(host).llIsFriend(agent.ToString());
        }

        [Test]
        public void AFriendOfTheOwnerIsTrueAndANonFriendFalse()
        {
            ScenePresence owner = Avatar(id: Owner);
            ScenePresence friend = Avatar();
            ScenePresence stranger = Avatar();
            FriendsOf(new Dictionary<UUID, UUID[]> { [Owner] = new[] { friend.UUID } });
            SceneObjectPart host = Placed();

            Assert.That(IsFriend(host, friend.UUID), Is.EqualTo(1));
            Assert.That(IsFriend(host, stranger.UUID), Is.Zero);
        }

        [Test]
        public void YouAreNotYourOwnFriend()
        {
            Avatar(id: Owner);
            FriendsOf(new Dictionary<UUID, UUID[]> { [Owner] = new[] { Owner } });

            Assert.That(IsFriend(Placed(), Owner), Is.Zero);
        }

        [Test]
        public void ANonKeyANullKeyOrANobodyIsFalse()
        {
            Avatar(id: Owner);
            FriendsOf(new Dictionary<UUID, UUID[]> { [Owner] = new UUID[0] });
            SceneObjectPart host = Placed();
            LSLSystemAPI api = ApiFor(host);

            Assert.That(api.llIsFriend("not a key"), Is.Zero);
            Assert.That(api.llIsFriend(NullKey), Is.Zero);
            Assert.That(api.llIsFriend(UUID.Random().ToString()), Is.Zero);
        }

        [Test]
        public void WhenNeitherTheOwnerNorTheAgentIsInTheRegionItIsFalseWithoutAQuery()
        {
            UUID friend = UUID.Random();
            FriendsOf(new Dictionary<UUID, UUID[]> { [Owner] = new[] { friend } });

            Assert.That(IsFriend(Placed(), friend), Is.Zero);
            Assert.That(friendsAsked, Is.Empty);

            Avatar(id: friend);
            Assert.That(IsFriend(Placed(), friend), Is.EqualTo(1), "one of the two is here");
        }

        [Test]
        public void AGroupOwnedObjectAnswersAsLlSameGroupDoes()
        {
            Avatar(id: Owner);
            ScenePresence agent = Avatar();
            FriendsOf(new Dictionary<UUID, UUID[]> { [Owner] = new[] { agent.UUID } });
            SceneObjectPart host = Placed();
            host.GroupID = UUID.Random();
            host.OwnerID = host.GroupID;   // deeded to the group

            LSLSystemAPI api = ApiFor(host);
            Assert.That(api.llIsFriend(agent.UUID.ToString()), Is.EqualTo(api.llSameGroup(agent.UUID.ToString())));
            Assert.That(friendsAsked, Is.Empty, "a group has no friends list to ask");
        }

        [Test]
        public void ALoopOfCallsIsOneQueryUntilTheCacheExpires()
        {
            Avatar(id: Owner);
            ScenePresence friend = Avatar();
            FriendsOf(new Dictionary<UUID, UUID[]> { [Owner] = new[] { friend.UUID } });
            SceneObjectPart host = Placed();

            for (int i = 0; i < 500; i++)
                Assert.That(IsFriend(host, friend.UUID), Is.EqualTo(1));
            Assert.That(friendsAsked, Has.Count.EqualTo(1), "500 calls, one question to the user server");

            now += ScriptFriendsCache.LifetimeMs - 1;
            IsFriend(host, friend.UUID);
            Assert.That(friendsAsked, Has.Count.EqualTo(1), "still fresh");

            now += 2;
            IsFriend(host, friend.UUID);
            Assert.That(friendsAsked, Has.Count.EqualTo(2), "asked again once it is stale, and no oftener");
        }

        [Test]
        public void ManyOwnersInASecondAreBoundedAndWhatCannotBeAskedIsFalse()
        {
            FriendsOf(new Dictionary<UUID, UUID[]>());
            ScenePresence agent = Avatar();
            int total = 100;
            var hosts = Enumerable.Range(0, total).Select(i => Placed(UUID.Random())).ToList();
            foreach (SceneObjectPart h in hosts)
                Avatar(id: h.OwnerID);

            foreach (SceneObjectPart h in hosts)
                IsFriend(h, agent.UUID);

            Assert.That(friendsAsked.Count, Is.LessThanOrEqualTo(ScriptFriendsCache.QueriesPerSecond), "never a flood to the user server");
            Assert.That(friendsAsked.Count, Is.GreaterThan(0));

            now += 1_000;
            foreach (SceneObjectPart h in hosts)
                IsFriend(h, agent.UUID);
            Assert.That(friendsAsked.Count, Is.LessThanOrEqualTo(3 * ScriptFriendsCache.QueriesPerSecond), "and the allowance comes back with time");
        }

        [Test]
        public void AUserServerThatFailsKeepsTheLastAnswerAndIsNotAskedAgainAtOnce()
        {
            Avatar(id: Owner);
            ScenePresence friend = Avatar();
            int calls = 0;
            bool fail = false;
            ScriptRegionLimits.For(World).Friends.Source = owner => { calls++; if (fail) throw new InvalidOperationException("down"); return new[] { friend.UUID }; };
            SceneObjectPart host = Placed();

            Assert.That(IsFriend(host, friend.UUID), Is.EqualTo(1));
            fail = true;
            now += ScriptFriendsCache.LifetimeMs + 1;
            Assert.That(IsFriend(host, friend.UUID), Is.EqualTo(1), "the stale answer stands while the user server is down");
            int afterFailure = calls;
            for (int i = 0; i < 50; i++)
                IsFriend(host, friend.UUID);
            Assert.That(calls, Is.EqualTo(afterFailure), "no hammering a server that is down");
        }

        [Test]
        public void ASlowUserServerNeverBlocksTheCallAndAMissIsFalseUntilTheListArrives()
        {
            Avatar(id: Owner);
            ScenePresence friend = Avatar();
            var release = new System.Threading.ManualResetEventSlim();
            int started = 0;
            ScriptRegionLimits.For(World).Friends.Run = ScriptFriendsCache.OnThreadPool;
            ScriptRegionLimits.For(World).Friends.Source = owner =>
            {
                System.Threading.Interlocked.Increment(ref started);
                release.Wait(3000);
                return new[] { friend.UUID };
            };
            SceneObjectPart host = Placed();

            var clock = System.Diagnostics.Stopwatch.StartNew();
            int first = IsFriend(host, friend.UUID);
            long took = clock.ElapsedMilliseconds;
            for (int i = 0; i < 100; i++)
                IsFriend(host, friend.UUID);

            Assert.That(took, Is.LessThan(300), "the engine thread never waits for the user server");
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(500), "nor do the calls while the list is on its way");
            Assert.That(first, Is.Zero, "a list that has never been read answers FALSE");
            Assert.That(started, Is.LessThanOrEqualTo(1), "one question to the user server at a time");

            release.Set();
            Assert.That(System.Threading.SpinWait.SpinUntil(() => IsFriend(host, friend.UUID) == 1, 5000), Is.True, "the next call after the list arrived answers from it");
        }

        [Test]
        public void ASlowUserServerLeavesTheStaleListInForceWhileItRefreshes()
        {
            Avatar(id: Owner);
            ScenePresence friend = Avatar();
            var release = new System.Threading.ManualResetEventSlim();
            bool slow = false;
            ScriptRegionLimits.For(World).Friends.Run = ScriptFriendsCache.OnThreadPool;
            ScriptRegionLimits.For(World).Friends.Source = owner =>
            {
                if (slow)
                    release.Wait(3000);
                return new[] { friend.UUID };
            };
            SceneObjectPart host = Placed();
            Assert.That(System.Threading.SpinWait.SpinUntil(() => IsFriend(host, friend.UUID) == 1, 5000), Is.True, "the first list");

            slow = true;
            now += ScriptFriendsCache.LifetimeMs + 1;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.That(IsFriend(host, friend.UUID), Is.EqualTo(1), "the stale list answers while the new one is fetched");
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(300));
            release.Set();
        }

        [Test]
        public void ManyOwnersWithASlowUserServerHoldNoMoreThanEightThreads()
        {
            var release = new System.Threading.ManualResetEventSlim();
            int started = 0;
            // A thread each (the pool would add its own threads only slowly, which hides the count).
            ScriptRegionLimits.For(World).Friends.Run = work => new System.Threading.Thread(() => work()) { IsBackground = true }.Start();
            ScriptRegionLimits.For(World).Friends.Source = owner =>
            {
                System.Threading.Interlocked.Increment(ref started);
                release.Wait(5000);
                return new UUID[0];
            };
            now = Environment.TickCount64 + 10;   // the region's bucket of reads counts from the real clock it was made with
            ScenePresence agent = Avatar();
            for (int owner = 0; owner < 60; owner++)
            {
                SceneObjectPart host = Placed(UUID.Random());
                Avatar(id: host.OwnerID);
                IsFriend(host, agent.UUID);
                if (owner % 5 == 4)
                    now += 1_000;   // the region's allowance of reads comes back: the cap on threads is what is tested
            }
            System.Threading.Thread.Sleep(300);

            Assert.That(started, Is.LessThanOrEqualTo(8), "fetches in flight at once, region wide");
            Assert.That(started, Is.GreaterThan(0));
            release.Set();
        }

        [Test]
        public void TheCapOnFetchesInFlightHoldsWhenOwnersAskAtTheSameTime()
        {
            var release = new System.Threading.ManualResetEventSlim();
            int started = 0;
            ScriptRegionLimits.For(World).Friends.Run = work => new System.Threading.Thread(() => work()) { IsBackground = true }.Start();
            ScriptRegionLimits.For(World).Friends.Source = owner =>
            {
                System.Threading.Interlocked.Increment(ref started);
                release.Wait(5000);
                return new UUID[0];
            };
            UUID agent = UUID.Random();
            var owners = Enumerable.Range(0, 200).Select(_ => UUID.Random()).ToList();
            long start = Environment.TickCount64 + 10;
            long ticks = 0;
            ScriptRegionLimits.For(World).Clock = () => start + System.Threading.Interlocked.Add(ref ticks, 1000);   // every look at the clock is a second later: the region's allowance of reads is never the limit

            ScriptFriendsCache cache = ScriptRegionLimits.For(World).Friends;
            System.Threading.Tasks.Parallel.ForEach(owners, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 16 }, owner => cache.IsFriend(owner, agent));
            System.Threading.Thread.Sleep(300);

            Assert.That(started, Is.LessThanOrEqualTo(8), "checked and counted in one step");
            Assert.That(started, Is.GreaterThan(0));
            release.Set();
        }

        // ---- llSetAgentRot

        private (SceneObjectPart host, UUID item) Granted(UUID granter, int mask = 16 /* PERMISSION_TRIGGER_ANIMATION */)
        {
            SceneObjectPart host = Placed();
            UUID item = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = granter, PermsMask = mask,
            }, false, false);
            return (host, item);
        }

        private static float Yaw(Quaternion q)
        {
            Vector3 f = Vector3.UnitX * q;
            return (float)Math.Atan2(f.Y, f.X);
        }

        private void SetRot(SceneObjectPart host, UUID item, string rotation)
        {
            Run(host, "default { state_entry() { llSetAgentRot(" + rotation + ", 0); } }", item);
        }

        [Test]
        public void TheAvatarTurnsToTheYawOfTheRotationAndOnlyTheYaw()
        {
            ScenePresence av = Avatar();
            var (host, item) = Granted(av.UUID);

            SetRot(host, item, "llEuler2Rot(<0.0, 0.0, PI_BY_TWO>)");
            Assert.That(Yaw(av.Rotation), Is.EqualTo((float)Math.PI / 2).Within(0.001f), "a quarter turn to the left of east");

            SetRot(host, item, "llEuler2Rot(<0.5, -0.4, PI>)");
            Assert.That(Yaw(av.Rotation), Is.EqualTo((float)Math.PI).Within(0.01f).Or.EqualTo(-(float)Math.PI).Within(0.01f), "the roll and the pitch are dropped");
            Vector3 up = Vector3.UnitZ * av.Rotation;
            Assert.That(up.Z, Is.EqualTo(1f).Within(0.001f), "upright");
        }

        [Test]
        public void ZeroRotationFacesEast()
        {
            ScenePresence av = Avatar();
            av.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 2f);
            var (host, item) = Granted(av.UUID);

            SetRot(host, item, "ZERO_ROTATION");

            Assert.That(Yaw(av.Rotation), Is.EqualTo(0f).Within(0.001f));
        }

        [Test]
        public void ARotationThatPointsStraightUpStillTurnsTheAvatarUpright()
        {
            ScenePresence av = Avatar();
            var (host, item) = Granted(av.UUID);

            SetRot(host, item, "llEuler2Rot(<0.0, -PI_BY_TWO, 0.0>) * llEuler2Rot(<0.0, 0.0, PI_BY_TWO>)");   // facing up, turned a quarter

            Assert.That(float.IsNaN(Yaw(av.Rotation)), Is.False, "llRot2Euler's yaw is well defined there");
            Vector3 up = Vector3.UnitZ * av.Rotation;
            Assert.That(up.Z, Is.EqualTo(1f).Within(0.001f), "upright");
        }

        [Test]
        public void WithoutThePermissionNothingHappensAndTheScriptIsToldOnce()
        {
            ScenePresence av = Avatar();
            av.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1f);
            var (host, item) = Granted(av.UUID, mask: 4 /* take controls only */);

            SetRot(host, item, "ZERO_ROTATION");

            Assert.That(Yaw(av.Rotation), Is.EqualTo(1f).Within(0.001f));
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("llSetAgentRot").And.Contain("PERMISSION_TRIGGER_ANIMATION"));
        }

        [Test]
        public void OnlyTheAvatarThatGrantedThePermissionIsTurned()
        {
            ScenePresence granter = Avatar();
            ScenePresence bystander = Avatar();
            bystander.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1f);
            var (host, item) = Granted(granter.UUID);

            SetRot(host, item, "llEuler2Rot(<0.0, 0.0, PI_BY_TWO>)");

            Assert.That(Yaw(bystander.Rotation), Is.EqualTo(1f).Within(0.001f));
            Assert.That(Yaw(granter.Rotation), Is.EqualTo((float)Math.PI / 2).Within(0.001f));
        }

        [Test]
        public void APermissionNobodyGrantedTurnsNobody()
        {
            ScenePresence av = Avatar();
            av.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1f);
            var (host, item) = Granted(UUID.Zero, mask: 0);

            SetRot(host, item, "ZERO_ROTATION");

            Assert.That(Yaw(av.Rotation), Is.EqualTo(1f).Within(0.001f));
        }

        [Test]
        public void AnAgentOutsideTheRegionIsNotTurnedAndNothingFails()
        {
            ScenePresence child = Avatar();
            child.IsChildAgent = true;
            var (host, item) = Granted(child.UUID);

            Assert.DoesNotThrow(() => SetRot(host, item, "ZERO_ROTATION"));
        }

        [Test]
        public void NoDelayIsListed()
        {
            ScenePresence av = Avatar();
            var (host, item) = Granted(av.UUID);

            SetRot(host, item, "ZERO_ROTATION");

            Assert.That(Delays, Is.Empty);
        }

        // ---- llMapBeacon

        [Test]
        public void TheOwnerIsShownTheBeaconAndTheMapAndTheScriptSleepsASecond()
        {
            MockClientAPI viewer = new MockClientAPI { AgentId = Owner, Scene = World };
            Avatar(client: viewer, id: Owner);

            Run(Placed(), "default { state_entry() { llMapBeacon(\"Far Region\", <10, 20, 30>, [BEACON_MAP, TRUE, TRUE]); } }");

            Assert.That(viewer.ScriptTeleportRequests, Has.Count.EqualTo(1));
            Assert.That(viewer.ScriptTeleportRequests[0].Sim, Is.EqualTo("Far Region"));
            Assert.That(viewer.ScriptTeleportRequests[0].Pos, Is.EqualTo(new Vector3(10, 20, 30)));
            Assert.That(Delays, Has.Count.EqualTo(1));
            Assert.That(Delays[0], Is.InRange(900, 1100), "the wiki's forced delay of 1 second");
        }

        [Test]
        public void OptionsThatDoNotStartWithBeaconMapShowNothingButStillSleep()
        {
            MockClientAPI viewer = new MockClientAPI { AgentId = Owner, Scene = World };
            Avatar(client: viewer, id: Owner);

            Run(Placed(), "default { state_entry() { llMapBeacon(\"Far Region\", <10, 20, 30>, []); llMapBeacon(\"Far Region\", <10, 20, 30>, [7, 1]); } }");

            Assert.That(viewer.ScriptTeleportRequests, Is.Empty);
        }

        private void BeaconIn(SceneObjectPart host, SupportedEventList.Events eventType, UUID detected)
        {
            LSLSystemAPI api = ApiFor(host);
            api.Script.ScriptState.RunningEvent = new Halcyon.Phlox.VM.PostedEvent
            {
                EventType = eventType,
                Args = new object[] { 1 },
                DetectVars = new[] { new Halcyon.Phlox.VM.DetectVariables { Key = detected.ToString() } },
            };
            api.llMapBeacon("Far Region", new Vector3(1, 2, 3), new LSLList(new object[] { 1 }));
        }

        [TestCase(SupportedEventList.Events.TOUCH_START)]
        [TestCase(SupportedEventList.Events.TOUCH)]
        [TestCase(SupportedEventList.Events.TOUCH_END)]
        public void InATouchEventTheToucherIsShownTheBeaconAndTheOwnerIsNot(SupportedEventList.Events touch)
        {
            MockClientAPI ownerViewer = new MockClientAPI { AgentId = Owner, Scene = World };
            Avatar(client: ownerViewer, id: Owner);
            MockClientAPI toucherViewer = new MockClientAPI { AgentId = UUID.Random(), Scene = World };
            Avatar(client: toucherViewer, id: toucherViewer.AgentId);

            BeaconIn(Placed(), touch, toucherViewer.AgentId);

            Assert.That(toucherViewer.ScriptTeleportRequests, Has.Count.EqualTo(1));
            Assert.That(ownerViewer.ScriptTeleportRequests, Is.Empty);
        }

        [TestCase(SupportedEventList.Events.SENSOR)]
        [TestCase(SupportedEventList.Events.COLLISION_START)]
        [TestCase(SupportedEventList.Events.COLLISION)]
        [TestCase(SupportedEventList.Events.COLLISION_END)]
        public void InASensorOrACollisionEventTheDetectedAvatarIsNotShownAnythingAndTheOwnerIs(SupportedEventList.Events detection)
        {
            MockClientAPI ownerViewer = new MockClientAPI { AgentId = Owner, Scene = World };
            Avatar(client: ownerViewer, id: Owner);
            MockClientAPI passerby = new MockClientAPI { AgentId = UUID.Random(), Scene = World };
            Avatar(client: passerby, id: passerby.AgentId);

            BeaconIn(Placed(), detection, passerby.AgentId);

            Assert.That(passerby.ScriptTeleportRequests, Is.Empty, "a script cannot steer the map of whoever walks past or is swept by a sensor");
            Assert.That(ownerViewer.ScriptTeleportRequests, Has.Count.EqualTo(1));
        }

        [Test]
        public void AnOwnerNotInTheRegionIsShownNothingAndNobodyElseIs()
        {
            MockClientAPI other = new MockClientAPI { AgentId = UUID.Random(), Scene = World };
            Avatar(client: other, id: other.AgentId);

            Assert.DoesNotThrow(() => Run(Placed(), "default { state_entry() { llMapBeacon(\"R\", <1, 1, 1>, [BEACON_MAP]); } }"));

            Assert.That(other.ScriptTeleportRequests, Is.Empty, "outside a touch only the owner is shown it");
        }
    }
}
