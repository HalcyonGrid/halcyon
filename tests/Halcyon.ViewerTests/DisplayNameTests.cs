using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Display names through a real simulator, as the viewers use them (handoff brief 20 item 1, docs/display-names.md): <c>GetDisplayNames</c> answers a batch (with a bound), <c>SetDisplayName</c>
    /// changes a name and the result comes back on the event queue as <c>SetDisplayNameReply</c>, the viewers in the region are told with <c>DisplayNameUpdate</c>, the wait between changes holds,
    /// a reset does not wait, hostile names are refused, an operator's block holds, a request flood is refused, and a region with the setting off offers neither capability.
    /// </summary>
    [TestFixture]
    public class DisplayNameTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static readonly HttpClient s_http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        private sealed class Agent : IAsyncDisposable
        {
            public ViewerAccount Account;
            public ViewerSession Viewer;
            public EventQueueTap Events;

            public static async Task<Agent> LogIn(ViewerAccount account, string start = "last")
            {
                Agent agent = new Agent { Account = account };
                agent.Viewer = await ViewerSession.LogIn(World, account, start, client => agent.Events = EventQueueTap.Attach(client, false));
                await LoginTests.WaitFor(() => agent.Viewer.Client.Network.CurrentSim.Caps != null && agent.Viewer.Client.Network.CurrentSim.Caps.IsEventQueueRunning, "the event queue to run");
                return agent;
            }

            public async Task<Uri> Cap(string name)
            {
                Uri cap = await Viewer.Capability(name);
                Assert.That(cap, Is.Not.Null, "The region did not offer " + name + ".\n" + World.Logs());
                return cap;
            }

            /// <summary>The viewer's own request: the capability with a slash and then the query (<c>LLAppViewer::updateNameLookupUrl</c>).</summary>
            public async Task<LlsdResponse> Get(IEnumerable<UUID> ids)
            {
                Uri cap = await Cap("GetDisplayNames");
                return await ViewerSession.GetLlsd(new Uri(cap.ToString().TrimEnd('/') + "/?" + string.Join("&", ids.Select(i => "ids=" + i))));
            }

            public async Task<OSDMap> Name(UUID id)
            {
                LlsdResponse response = await Get(new[] { id });
                Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
                OSDArray agents = (OSDArray)((OSDMap)response.Body)["agents"];
                Assert.That(agents, Has.Count.EqualTo(1), response.Raw);
                return (OSDMap)agents[0];
            }

            public async Task<LlsdResponse> Set(string oldName, string newName)
            {
                Uri cap = await Cap("SetDisplayName");
                return await ViewerSession.PostLlsd(cap, new OSDMap { ["display_name"] = new OSDArray { OSD.FromString(oldName), OSD.FromString(newName) } });
            }

            /// <summary>Sets the name and waits for the reply event the viewer reads the outcome from: the <c>SetDisplayNameReply</c> that comes after the ones already seen.</summary>
            public async Task<OSDMap> SetAndWait(string oldName, string newName)
            {
                int before = Events.Messages.Count(m => m.Name == "SetDisplayNameReply");
                LlsdResponse response = await Set(oldName, newName);
                Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
                await LoginTests.WaitFor(() => Events.Messages.Count(m => m.Name == "SetDisplayNameReply") > before, "the SetDisplayNameReply event");
                return Events.Messages.Where(m => m.Name == "SetDisplayNameReply").Last().Body;
            }

            public async ValueTask DisposeAsync() { await Viewer.DisposeAsync(); }
        }

        private static string Legacy(ViewerAccount a) { return a.First + " " + a.Last; }

        private static string Query(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    return Convert.ToString(command.ExecuteScalar());
                }
            }
        }

        [Test]
        public async Task BothCapabilitiesAreOffered()
        {
            await using (Agent agent = await Agent.LogIn(await World.CreateAccount()))
            {
                IDictionary<string, Uri> offered = await agent.Viewer.Capabilities("GetDisplayNames", "SetDisplayName");
                Assert.That(offered.Keys, Is.SupersetOf(new[] { "GetDisplayNames", "SetDisplayName" }));
            }
        }

        [Test]
        public async Task AnAccountWithNoDisplayNameIsKnownByItsLegacyNameAndAnUnknownIdIsBad()
        {
            ViewerAccount account = await World.CreateAccount("Plain", "Walker");
            await using (Agent agent = await Agent.LogIn(account))
            {
                UUID stranger = UUID.Random();
                LlsdResponse response = await agent.Get(new[] { account.Id, stranger, UUID.Zero });
                Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
                OSDMap body = (OSDMap)response.Body;

                OSDArray agents = (OSDArray)body["agents"];
                Assert.That(agents, Has.Count.EqualTo(1));
                OSDMap row = (OSDMap)agents[0];
                Assert.That(row["id"].AsUUID(), Is.EqualTo(account.Id));
                Assert.That(row["username"].AsString(), Is.EqualTo("plain.walker"));
                Assert.That(row["display_name"].AsString(), Is.EqualTo("Plain Walker"));
                Assert.That(row["legacy_first_name"].AsString(), Is.EqualTo("Plain"));
                Assert.That(row["legacy_last_name"].AsString(), Is.EqualTo("Walker"));
                Assert.That(row["is_display_name_default"].AsBoolean(), Is.True);
                Assert.That(row["display_name_expires"].AsDate().ToUniversalTime(), Is.GreaterThan(DateTime.UtcNow), "the viewer may keep it for a while");
                Assert.That(row["display_name_next_update"].AsDate().ToUniversalTime(), Is.LessThan(DateTime.UtcNow), "no wait: never changed");

                Assert.That(((OSDArray)body["bad_ids"]).Select(i => i.AsUUID()), Is.EquivalentTo(new[] { stranger, UUID.Zero }));
            }
        }

        [Test]
        public async Task TheAnswerSaysHowLongAViewerMayKeepIt()
        {
            await using (Agent agent = await Agent.LogIn(await World.CreateAccount()))
            {
                Uri cap = await agent.Cap("GetDisplayNames");
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, cap.ToString().TrimEnd('/') + "/?ids=" + agent.Account.Id))
                using (HttpResponseMessage response = await s_http.SendAsync(request))
                {
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                    Assert.That(response.Headers.CacheControl?.MaxAge, Is.EqualTo(TimeSpan.FromSeconds(600)), "[DisplayNames] CacheSeconds, which the viewer reads as the name's lifetime");
                }
            }
        }

        [Test]
        public async Task MoreIdsThanTheBoundIsRefusedWholeAndTheBoundItselfIsAnswered()
        {
            await using (Agent agent = await Agent.LogIn(await World.CreateAccount()))
            {
                List<UUID> hundred = Enumerable.Range(0, 100).Select(_ => UUID.Random()).ToList();
                LlsdResponse allowed = await agent.Get(hundred);
                Assert.That(allowed.Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(((OSDArray)((OSDMap)allowed.Body)["bad_ids"]), Has.Count.EqualTo(100), "none of them is an account");

                hundred.Add(agent.Account.Id);
                LlsdResponse refused = await agent.Get(hundred);
                Assert.That(refused.Status, Is.EqualTo(HttpStatusCode.BadRequest), "101 ids: refused, not trimmed, so that the capability does not walk the accounts");
                Assert.That(refused.Raw, Does.Not.Contain(agent.Account.Id.ToString()), "and nothing of the answer is given");

                LlsdResponse repeated = await agent.Get(Enumerable.Repeat(agent.Account.Id, 150));
                Assert.That(repeated.Status, Is.EqualTo(HttpStatusCode.OK), "an id given twice is asked once");
                Assert.That(((OSDArray)((OSDMap)repeated.Body)["agents"]), Has.Count.EqualTo(1));

                LlsdResponse flood = await agent.Get(Enumerable.Repeat(agent.Account.Id, 250));
                Assert.That(flood.Status, Is.EqualTo(HttpStatusCode.BadRequest), "but a request of more than twice the bound is not read at all");
            }
        }

        [Test]
        public async Task AChangeIsRepliedToOnTheEventQueueAndTheRegionIsTold()
        {
            ViewerAccount changer = await World.CreateAccount("Namer", "Changer");
            ViewerAccount watcher = await World.CreateAccount();
            await using (Agent a = await Agent.LogIn(changer))
            await using (Agent b = await Agent.LogIn(watcher))
            {
                OSDMap reply = await a.SetAndWait(Legacy(changer), "Captain Nemo");
                Assert.That(reply["status"].AsInteger(), Is.EqualTo(200), reply.ToString());
                Assert.That(((OSDMap)reply["content"])["display_name"].AsString(), Is.EqualTo("Captain Nemo"));

                // Both the one who changed it and the viewer beside them are told, with the record as GetDisplayNames gives it.
                await LoginTests.WaitFor(() => b.Events.Messages.Any(m => m.Name == "DisplayNameUpdate"), "the other viewer to be told");
                await LoginTests.WaitFor(() => a.Events.Messages.Any(m => m.Name == "DisplayNameUpdate"), "the changing viewer to be told");
                OSDMap update = b.Events.Messages.First(m => m.Name == "DisplayNameUpdate").Body;
                OSDMap agent = (OSDMap)update["agent"];
                Assert.That(agent["id"].AsUUID(), Is.EqualTo(changer.Id));
                Assert.That(agent["display_name"].AsString(), Is.EqualTo("Captain Nemo"));
                Assert.That(agent["username"].AsString(), Is.EqualTo("namer.changer"));
                Assert.That(agent["is_display_name_default"].AsBoolean(), Is.False);
                Assert.That(agent["display_name_next_update"].AsDate().ToUniversalTime(), Is.GreaterThan(DateTime.UtcNow.AddDays(6)), "the wait before the next change: 7 days");
                Assert.That(agent["display_name_next_update"].AsDate().ToUniversalTime(), Is.LessThan(DateTime.UtcNow.AddDays(8)));

                OSDMap read = await b.Name(changer.Id);
                Assert.That(read["display_name"].AsString(), Is.EqualTo("Captain Nemo"));
                Assert.That(read["is_display_name_default"].AsBoolean(), Is.False);
                Assert.That(read["legacy_first_name"].AsString(), Is.EqualTo("Namer"), "the legacy name is still the identity");

                Assert.That(Query("SELECT display_name FROM display_names WHERE agent_id = @a", ("@a", changer.Id.ToString())), Is.EqualTo("Captain Nemo"));
                Assert.That(Query("SELECT CONCAT(username, ' ', lastname) FROM users WHERE UUID = @a", ("@a", changer.Id.ToString())), Is.EqualTo("Namer Changer"), "the account row is never changed");
            }
        }

        [Test]
        public async Task ANameThatIsNotThePresentOneIsAConflictAndChangesNothing()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(account))
            {
                OSDMap reply = await agent.SetAndWait("Somebody Else", "Fresh Name");
                Assert.That(reply["status"].AsInteger(), Is.EqualTo(409), "the viewer then fetches the name again");
                Assert.That((await agent.Name(account.Id))["display_name"].AsString(), Is.EqualTo(Legacy(account)));
                Assert.That(Query("SELECT COUNT(*) FROM display_names WHERE agent_id = @a", ("@a", account.Id.ToString())), Is.EqualTo("0"), "not even a row");
            }
        }

        [Test]
        public async Task TwoChangesFromOneAgentAtTheSameMomentHaveExactlyOneWinner()
        {
            for (int round = 0; round < 3; round++)
            {
                ViewerAccount account = await World.CreateAccount();
                await using (Agent agent = await Agent.LogIn(account))
                {
                    int before = agent.Events.Messages.Count(m => m.Name == "SetDisplayNameReply");
                    LlsdResponse[] posted = await Task.WhenAll(agent.Set(Legacy(account), "Racer One"), agent.Set(Legacy(account), "Racer Two"));
                    Assert.That(posted.Select(p => p.Status), Is.All.EqualTo(HttpStatusCode.OK), "the HTTP answer is never the outcome");
                    await LoginTests.WaitFor(() => agent.Events.Messages.Count(m => m.Name == "SetDisplayNameReply") >= before + 2, "both SetDisplayNameReply events");

                    int[] statuses = agent.Events.Messages.Where(m => m.Name == "SetDisplayNameReply").Skip(before).Select(m => m.Body["status"].AsInteger()).OrderBy(s => s).ToArray();
                    Assert.That(statuses.Count(s => s == 200), Is.EqualTo(1), "round " + round + ": exactly one change was made, the answers were " + string.Join(", ", statuses));
                    Assert.That(statuses.Single(s => s != 200), Is.EqualTo(409).Or.EqualTo(403), "the other was told the name moved on (409) or that it must wait (403)");

                    string stored = Query("SELECT display_name FROM display_names WHERE agent_id = @a", ("@a", account.Id.ToString()));
                    Assert.That(stored, Is.EqualTo("Racer One").Or.EqualTo("Racer Two"));
                    Assert.That(Query("SELECT COUNT(*) FROM display_names WHERE agent_id = @a", ("@a", account.Id.ToString())), Is.EqualTo("1"));
                    await LoginTests.WaitFor(() => agent.Events.Messages.Any(m => m.Name == "DisplayNameUpdate"), "the changing viewer to be told");
                    await Task.Delay(1000);   // a second announcement, were there one, would be on its way too
                    Assert.That(agent.Events.Messages.Count(m => m.Name == "DisplayNameUpdate"), Is.EqualTo(1), "the region was told once: the loser changed nothing");
                }
            }
        }

        [Test]
        public async Task TheWaitHoldsAResetDoesNotWaitAndDoesNotStartOne()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(account))
            {
                Assert.That((await agent.SetAndWait(Legacy(account), "First Choice"))["status"].AsInteger(), Is.EqualTo(200));

                // Inside the wait: refused, with the viewer's own notification for it.
                OSDMap refused = await agent.SetAndWait("First Choice", "Second Choice");
                Assert.That(refused["status"].AsInteger(), Is.EqualTo(403));
                Assert.That((await agent.Name(account.Id))["display_name"].AsString(), Is.EqualTo("First Choice"));

                // A reset (the viewer sends the user name, or nothing) is allowed at any time and leaves the wait where it was.
                string waitBefore = Query("SELECT next_change_at FROM display_names WHERE agent_id = @a", ("@a", account.Id.ToString()));
                OSDMap reset = await agent.SetAndWait("First Choice", account.First.ToLowerInvariant() + "." + account.Last.ToLowerInvariant());
                Assert.That(reset["status"].AsInteger(), Is.EqualTo(200));
                OSDMap now = await agent.Name(account.Id);
                Assert.That(now["display_name"].AsString(), Is.EqualTo(Legacy(account)));
                Assert.That(now["is_display_name_default"].AsBoolean(), Is.True);
                Assert.That(Query("SELECT next_change_at FROM display_names WHERE agent_id = @a", ("@a", account.Id.ToString())), Is.EqualTo(waitBefore), "a reset does not start a wait");

                // ... so a reset and a change is no way round it.
                OSDMap again = await agent.SetAndWait(Legacy(account), "Third Choice");
                Assert.That(again["status"].AsInteger(), Is.EqualTo(403), "the wait that the first change started is still running");

                // Resetting nothing is fine and says so.
                Assert.That((await agent.SetAndWait(Legacy(account), ""))["status"].AsInteger(), Is.EqualTo(200));
            }
        }

        [Test]
        public async Task AnOperatorCanResetAndBlockWithTheTable()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(account))
            {
                Assert.That((await agent.SetAndWait(Legacy(account), "Moderated Name"))["status"].AsInteger(), Is.EqualTo(200));

                // docs/display-names.md: an operator blocks an account's changes with the largest next_change_at; the viewer reads it as "blocked".
                Query("UPDATE display_names SET next_change_at = 4294967295 WHERE agent_id = @a", ("@a", account.Id.ToString()));
                OSDMap blocked = await agent.SetAndWait("Moderated Name", "Another Name");
                Assert.That(blocked["status"].AsInteger(), Is.EqualTo(403));
                Assert.That((await agent.SetAndWait("Moderated Name", ""))["status"].AsInteger(), Is.EqualTo(403), "a blocked account cannot reset either: the operator's word stands");
                Assert.That((await agent.Name(account.Id))["display_name_next_update"].AsDate().ToUniversalTime(), Is.GreaterThan(DateTime.UtcNow.AddYears(1)), "which is how the viewer knows it is blocked, not waiting");

                // ... and resets a name by emptying it.
                Query("UPDATE display_names SET display_name = '', next_change_at = 0 WHERE agent_id = @a", ("@a", account.Id.ToString()));
                Assert.That((await agent.Name(account.Id))["display_name"].AsString(), Is.EqualTo(Legacy(account)));
                Assert.That((await agent.SetAndWait(Legacy(account), "A New Start"))["status"].AsInteger(), Is.EqualTo(200));
            }
        }

        [TestCase("Bob\u202Eevil", "AgentDisplayNameSetInvalidUnicode", TestName = "RightToLeftOverride")]
        [TestCase("bo\u200Bb", "AgentDisplayNameSetInvalidUnicode", TestName = "ZeroWidthSpace")]
        [TestCase("bo\tb", "AgentDisplayNameSetInvalidUnicode", TestName = "Tab")]
        [TestCase("bo\nb", "AgentDisplayNameSetInvalidUnicode", TestName = "Newline")]
        [TestCase("bo\0b", "AgentDisplayNameSetInvalidUnicode", TestName = "Nul")]
        [TestCase("ㅤ", "AgentDisplayNameSetInvalidUnicode", TestName = "HangulFillerLooksBlank")]
        [TestCase("Zalgo̶̶̶̶̶", "AgentDisplayNameSetInvalidUnicode", TestName = "StackedCombiningMarks")]
        [TestCase("!!! ???", "AgentDisplayNameSetOnlyPunctuation", TestName = "OnlyPunctuation")]
        public async Task AHostileNameIsRefusedAndNothingIsStored(string name, string tag)
        {
            ViewerAccount account = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(account))
            {
                OSDMap reply = await agent.SetAndWait(Legacy(account), name);
                Assert.That(reply["status"].AsInteger(), Is.EqualTo(400));
                Assert.That((await agent.Name(account.Id))["display_name"].AsString(), Is.EqualTo(Legacy(account)));
                Assert.That(Query("SELECT COUNT(*) FROM display_names WHERE agent_id = @a", ("@a", account.Id.ToString())), Is.EqualTo("0"));
                Assert.That(agent.Events.Messages.Any(m => m.Name == "DisplayNameUpdate"), Is.False, "nobody is told of a change that was not made");
            }
        }

        [Test]
        public async Task ATooLongNameAndAMalformedRequestAreRefused()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(account))
            {
                OSDMap reply = await agent.SetAndWait(Legacy(account), new string('x', 32));
                Assert.That(reply["status"].AsInteger(), Is.EqualTo(400));

                Uri cap = await agent.Cap("SetDisplayName");
                foreach (OSD body in new OSD[] { new OSDMap(), new OSDMap { ["display_name"] = OSD.FromString("just one") }, new OSDMap { ["display_name"] = new OSDArray { OSD.FromString("a") } },
                    new OSDMap { ["display_name"] = new OSDArray { OSD.FromInteger(1), OSD.FromInteger(2) } } })
                    Assert.That((await ViewerSession.PostLlsd(cap, body)).Status, Is.EqualTo(HttpStatusCode.BadRequest), body.ToString());

                using (HttpResponseMessage huge = await s_http.PostAsync(cap, new StringContent(new string('a', 100000), System.Text.Encoding.UTF8, "application/llsd+xml")))
                    Assert.That(huge.StatusCode, Is.EqualTo((HttpStatusCode)413), "a body that large is not read");
            }
        }

        [Test]
        public async Task AFloodOfChangeRequestsIsRefused()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(account))
            {
                List<HttpStatusCode> statuses = new List<HttpStatusCode>();
                for (int i = 0; i < 8; i++)
                    statuses.Add((await agent.Set("Wrong Old Name", "Name " + i)).Status);

                Assert.That(statuses.Take(6), Is.All.EqualTo(HttpStatusCode.OK));
                Assert.That(statuses.Skip(6), Is.All.EqualTo((HttpStatusCode)429), "[DisplayNames] ChangeRequestsPerMinute is 6, whether or not the requests were good");
            }
        }

        [Test]
        public async Task AGridWithDisplayNamesOffOffersNeitherCapability()
        {
            // The viewer then has no lookup address, shows legacy names only and the name-change dialog says it could not set (docs/display-names.md).
            ChildProcess region = await World.StartRegion("Display Names Off Region", TestGrid.UniqueRegionX(), config => config.AddConfig("DisplayNames").Set("Enabled", false));
            ViewerAccount account = await World.CreateReturningAccount();
            await using (Agent agent = await Agent.LogIn(account, "uri:Display Names Off Region&128&128&30"))
            {
                IDictionary<string, Uri> offered = await agent.Viewer.Capabilities("GetDisplayNames", "SetDisplayName", "ViewerAsset");
                Assert.That(offered.Keys, Does.Not.Contain("GetDisplayNames").And.Not.Contain("SetDisplayName"), World.Logs(region));
                Assert.That(offered.Keys, Does.Contain("ViewerAsset"), "the other capabilities are there: it was this region that answered");
            }
        }
    }
}
