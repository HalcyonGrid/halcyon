using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.OptionalModules.Avatar.FlexiGroups;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Groups
{
    /// <summary>
    /// <c>GroupAPIv1</c>, the group's ban list (handoff brief 20 session B item 5, <c>docs/groups.md</c> "The ban list"; Firestorm <c>llgroupmgr.cpp</c>, <c>getGroupBanRequestCoro</c>,
    /// <c>postGroupBanRequestCoro</c>, <c>processGroupBanRequest</c>, and <c>llpanelgroupbulkban.cpp</c>: <c>GET {cap}?group_id=</c> answers <c>{ group_id, ban_list: { id: { ban_date } } }</c>;
    /// <c>POST {cap}?group_id=</c> takes <c>{ ban_action: 1 create | 2 delete, ban_ids: [ ... ] }</c>, at most 100 ids, and the list holds at most 500). Only an agent whose role has the ban power may
    /// read or change the list; every other reason to refuse looks the same, so the capability tells nobody which groups exist.
    /// </summary>
    [TestFixture]
    public class GroupBanCapsTests
    {
        private readonly UUID m_agent = UUID.Random();
        private readonly UUID m_group = UUID.Random();

        private sealed class World
        {
            public bool May = true;
            public readonly List<GroupBanEntry> Bans = new List<GroupBanEntry>();
            public readonly HashSet<UUID> Owners = new HashSet<UUID>();
            public int Limit = 500;
            public bool Unavailable;
            public bool Throw;
            public bool RemoveThrows;
            public int OwnersReads;
            /// <summary>The accounts that exist; null means every account does.</summary>
            public HashSet<UUID> Accounts;
            public readonly List<string> Asked = new List<string>();
        }

        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private GroupBanCaps Caps(World w, int perMinute = 60, AgentRateLimiter limiter = null)
        {
            GroupBanCaps.Operations ops = new GroupBanCaps.Operations
            {
                MayManage = (agent, group) => { w.Asked.Add("may"); return w.May; },
                List = group => { w.Asked.Add("list"); if (w.Throw) throw new InvalidOperationException("the database said: a secret"); return w.Bans.ToList(); },
                Add = (group, target, by) =>
                {
                    w.Asked.Add("add");
                    if (w.Unavailable) return GroupBanResult.Unavailable;
                    if (w.Bans.Any(b => b.AgentID == target)) return GroupBanResult.AlreadyBanned;
                    if (w.Bans.Count >= w.Limit) return GroupBanResult.ListFull;
                    w.Bans.Add(new GroupBanEntry { AgentID = target, BannedAt = 1_700_000_000 });
                    return GroupBanResult.Added;
                },
                Remove = (group, target) =>
                {
                    w.Asked.Add("remove");
                    if (w.RemoveThrows) throw new GroupBansUnavailableException();
                    return w.Bans.RemoveAll(b => b.AgentID == target) > 0;
                },
                Owners = group => { w.OwnersReads++; return w.Owners; },
                AccountExists = id => { w.Asked.Add("exists"); return w.Accounts == null || w.Accounts.Contains(id); },
            };
            return new GroupBanCaps(m_agent, ops, limiter ?? new AgentRateLimiter(), perMinute);
        }

        private NameValueCollection Query(string group) { NameValueCollection q = new NameValueCollection(); if (group != null) q.Add("group_id", group); return q; }

        private NameValueCollection Query() { return Query(m_group.ToString()); }

        private static string Body(int action, params UUID[] ids)
        {
            OSDArray array = new OSDArray();
            foreach (UUID id in ids)
                array.Add(OSD.FromUUID(id));
            return OSDParser.SerializeLLSDXmlString(new OSDMap { ["ban_action"] = OSD.FromInteger(action), ["ban_ids"] = array });
        }

        // ---- the list ----

        [Test]
        public void TheListIsTheMapTheViewerReadsWithADatePerAccount()
        {
            World w = new World();
            UUID a = UUID.Random(), b = UUID.Random();
            w.Bans.Add(new GroupBanEntry { AgentID = a, BannedAt = 1_700_000_000 });
            w.Bans.Add(new GroupBanEntry { AgentID = b, BannedAt = 1_700_086_400 });

            GroupBanCaps.Reply reply = Caps(w).Get(Query());

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(reply.Body["group_id"].AsUUID(), Is.EqualTo(m_group));
            OSDMap list = (OSDMap)reply.Body["ban_list"];
            Assert.That(list.Keys, Is.EquivalentTo(new[] { a.ToString(), b.ToString() }));
            OSD date = ((OSDMap)list[a.ToString()])["ban_date"];
            Assert.That(date.Type, Is.EqualTo(OSDType.Date), "LLSD date: the viewer reads it with asDate()");
            Assert.That(date.AsDate().ToUniversalTime(), Is.EqualTo(Epoch.AddSeconds(1_700_000_000)));
        }

        [Test]
        public void AnEmptyListIsAnEmptyMapNotAMissingOne()
        {
            // The viewer acts on a reply only when it has ban_list.
            GroupBanCaps.Reply reply = Caps(new World()).Get(Query());
            Assert.That(reply.Body.ContainsKey("ban_list"), Is.True);
            Assert.That(((OSDMap)reply.Body["ban_list"]).Count, Is.EqualTo(0));
        }

        // ---- who may ----

        [Test]
        public void AnAgentWithoutTheBanPowerGetsTheSameRefusalForAnyGroupAndChangesNothing()
        {
            World w = new World { May = false };

            GroupBanCaps.Reply get = Caps(w).Get(Query());
            GroupBanCaps.Reply post = Caps(w).Post(Query(), Body(1, UUID.Random()));
            GroupBanCaps.Reply unknown = Caps(w).Get(Query(UUID.Random().ToString()));

            Assert.That(new[] { get.Status, post.Status, unknown.Status }, Is.EqualTo(new[] { 403, 403, 403 }));
            Assert.That(OSDParser.SerializeLLSDXmlString(get.Body), Is.EqualTo(OSDParser.SerializeLLSDXmlString(unknown.Body)), "a group that exists and one that does not are not told apart");
            Assert.That(w.Asked, Is.All.EqualTo("may"), "nothing was read or written");
        }

        // ---- changes ----

        [Test]
        public void ABanIsMadeAndTheAnswerIsTheUpdatedList()
        {
            World w = new World();
            UUID target = UUID.Random();

            GroupBanCaps.Reply reply = Caps(w).Post(Query(), Body(1, target));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(w.Bans.Select(b => b.AgentID), Is.EqualTo(new[] { target }));
            Assert.That(((OSDMap)reply.Body["ban_list"]).ContainsKey(target.ToString()), Is.True);
        }

        [Test]
        public void ABanIsLiftedAndLiftingOneThatIsNotThereIsNotAnError()
        {
            World w = new World();
            UUID target = UUID.Random();
            w.Bans.Add(new GroupBanEntry { AgentID = target, BannedAt = 1 });

            Assert.That(Caps(w).Post(Query(), Body(2, target, UUID.Random())).Status, Is.EqualTo(200));
            Assert.That(w.Bans, Is.Empty);
        }

        [Test]
        public void NobodyBansThemselvesOrAnOwnerAndTheRestOfTheRequestStillApplies()
        {
            World w = new World();
            UUID owner = UUID.Random(), other = UUID.Random();
            w.Owners.Add(owner);

            GroupBanCaps.Reply reply = Caps(w).Post(Query(), Body(1, m_agent, owner, other));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(w.Bans.Select(b => b.AgentID), Is.EqualTo(new[] { other }), "the viewer takes oneself out of the request too; an owner is not banned");
        }

        [Test]
        public void AnIdTwiceIsBannedOnce()
        {
            World w = new World();
            UUID target = UUID.Random();

            Assert.That(Caps(w).Post(Query(), Body(1, target, target)).Status, Is.EqualTo(200));
            Assert.That(w.Bans, Has.Count.EqualTo(1));
        }

        [Test]
        public void AFullListAddsWhatFitsAndAnswersWithTheListAsItIs()
        {
            World w = new World { Limit = 2 };

            GroupBanCaps.Reply reply = Caps(w).Post(Query(), Body(1, UUID.Random(), UUID.Random(), UUID.Random()));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(w.Bans, Has.Count.EqualTo(2));
            Assert.That(((OSDMap)reply.Body["ban_list"]).Count, Is.EqualTo(2), "the viewer sees what really happened");
        }

        // ---- bounds ----

        [Test]
        public void MoreThanAHundredIdsAreRefusedWholeAndNothingIsRead()
        {
            World w = new World();
            UUID[] ids = Enumerable.Range(0, 101).Select(_ => UUID.Random()).ToArray();

            GroupBanCaps.Reply reply = Caps(w).Post(Query(), Body(1, ids));

            Assert.That(reply.Status, Is.EqualTo(400));
            Assert.That(w.Bans, Is.Empty);
            Assert.That(Caps(w).Post(Query(), Body(1, ids.Take(100).ToArray())).Status, Is.EqualTo(200), "a hundred is the most");
        }

        [TestCase("")]
        [TestCase("not llsd")]
        [TestCase("<llsd><array/></llsd>")]
        [TestCase("<llsd><map><key>ban_action</key><integer>1</integer></map></llsd>")]
        [TestCase("<llsd><map><key>ban_action</key><integer>1</integer><key>ban_ids</key><array/></map></llsd>")]
        [TestCase("<llsd><map><key>ban_action</key><integer>1</integer><key>ban_ids</key><array><string>nope</string></array></map></llsd>")]
        [TestCase("<llsd><map><key>ban_action</key><integer>1</integer><key>ban_ids</key><array><uuid>00000000-0000-0000-0000-000000000000</uuid></array></map></llsd>")]
        [TestCase("<llsd><map><key>ban_action</key><integer>7</integer><key>ban_ids</key><array><uuid>11111111-1111-1111-1111-111111111111</uuid></array></map></llsd>")]
        [TestCase("<llsd><map><key>ban_action</key><integer>0</integer><key>ban_ids</key><array><uuid>11111111-1111-1111-1111-111111111111</uuid></array></map></llsd>")]
        public void AMalformedRequestIsRefusedWholeBeforeAnythingIsChanged(string body)
        {
            World w = new World();
            GroupBanCaps.Reply reply = Caps(w).Post(Query(), body);

            Assert.That(reply.Status, Is.EqualTo(400));
            Assert.That(w.Asked.Where(a => a == "add" || a == "remove" || a == "list"), Is.Empty);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not-an-id")]
        [TestCase("00000000-0000-0000-0000-000000000000")]
        public void AMissingOrBadGroupIsRefusedBeforeAnyPowerIsAsked(string group)
        {
            World w = new World();
            Assert.That(Caps(w).Get(Query(group)).Status, Is.EqualTo(400));
            Assert.That(w.Asked, Is.Empty);
        }

        [Test]
        public void ARequestOverTheRateIsAnswered429AndNotActedOn()
        {
            World w = new World();
            GroupBanCaps caps = Caps(w, perMinute: 1);

            Assert.That(caps.Get(Query()).Status, Is.EqualTo(200));
            Assert.That(caps.Get(Query()).Status, Is.EqualTo(429));
        }

        [Test]
        public void AHundredIdsAskForTheOwnersOnce()
        {
            // The owners are read from the database (the whole member list of the group): once for the request, never once for each id.
            World w = new World();
            UUID[] ids = Enumerable.Range(0, 100).Select(_ => UUID.Random()).ToArray();

            GroupBanCaps.Reply reply = Caps(w).Post(Query(), Body(1, ids));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(w.Bans, Has.Count.EqualTo(100));
            Assert.That(w.OwnersReads, Is.EqualTo(1), "exactly one owners read for a request of a hundred ids");
        }

        [Test]
        public void ALiftingAsksForNoOwnersAndNoAccounts()
        {
            World w = new World();
            UUID[] ids = Enumerable.Range(0, 20).Select(_ => UUID.Random()).ToArray();

            Assert.That(Caps(w).Post(Query(), Body(2, ids)).Status, Is.EqualTo(200));

            Assert.That(w.OwnersReads, Is.EqualTo(0));
            Assert.That(w.Asked, Does.Not.Contain("exists"), "a ban of an account that has since gone can still be lifted");
        }

        // ---- a ban is of an account that exists (review of brief 20 session B, finding 7) ----

        [Test]
        public void AnIdThatIsNoAccountRefusesTheWholeRequestWith404AndWritesNothing()
        {
            UUID real = UUID.Random(), ghost = UUID.Random();
            World w = new World { Accounts = new HashSet<UUID> { real } };

            GroupBanCaps.Reply reply = Caps(w).Post(Query(), Body(1, real, ghost));

            Assert.That(reply.Status, Is.EqualTo(404));
            Assert.That(w.Bans, Is.Empty, "not even the id that is an account");
            Assert.That(w.Asked, Does.Not.Contain("add"));
        }

        [Test]
        public void ABanOfRealAccountsStillWorksAndOneselfAndOwnersNeedNoLookup()
        {
            UUID real = UUID.Random();
            World w = new World { Accounts = new HashSet<UUID> { real } };

            GroupBanCaps.Reply reply = Caps(w).Post(Query(), Body(1, real));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(w.Bans.Select(b => b.AgentID), Is.EqualTo(new[] { real }));
        }

        [Test]
        public void ADatabaseThatFailsOnRemovalIsA500AndNotAnEmptyAnswer()
        {
            World w = new World { RemoveThrows = true };

            GroupBanCaps.Reply reply = Caps(w).Post(Query(), Body(2, UUID.Random()));

            Assert.That(reply.Status, Is.EqualTo(500));
            Assert.That(reply.Body.ContainsKey("ban_list"), Is.False, "the viewer must not be shown an empty list as if the ban were lifted");
        }

        [Test]
        public void TheDatabaseBeingAwayIs503AndAFailureIsA500ThatLeaksNoText()
        {
            Assert.That(Caps(new World { Unavailable = true }).Post(Query(), Body(1, UUID.Random())).Status, Is.EqualTo(503));

            GroupBanCaps.Reply failed = Caps(new World { Throw = true }).Get(Query());
            Assert.That(failed.Status, Is.EqualTo(500));
            Assert.That(OSDParser.SerializeLLSDXmlString(failed.Body), Does.Not.Contain("secret"));
        }
    }
}
