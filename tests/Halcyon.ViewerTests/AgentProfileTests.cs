using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;
using SkiaSharp;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Profiles through a real simulator, as the current viewers use them (handoff brief 20 item 2, docs/profiles.md): the capability <c>AgentProfile</c> reads and writes a profile, the UDP messages
    /// (kept) agree with it, only the agent's own profile can be changed (a note about someone else can), texts are cleaned and bounded, a profile picture goes up through the one-shot uploader and is
    /// checked and stored as a new asset the agent created, and a region with the setting off offers neither capability.
    /// </summary>
    [TestFixture]
    public class AgentProfileTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static readonly HttpClient s_http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        private sealed class Agent : IAsyncDisposable
        {
            public ViewerAccount Account;
            public ViewerSession Viewer;

            public static async Task<Agent> LogIn(ViewerAccount account, string start = "last")
            {
                Agent agent = new Agent { Account = account, Viewer = await ViewerSession.LogIn(World, account, start) };
                await LoginTests.WaitFor(() => agent.Viewer.Client.Network.CurrentSim.Caps != null && agent.Viewer.Client.Network.CurrentSim.Caps.IsEventQueueRunning, "the event queue to run");
                return agent;
            }

            public async Task<Uri> Cap(string name)
            {
                Uri cap = await Viewer.Capability(name);
                Assert.That(cap, Is.Not.Null, "The region did not offer " + name + ".\n" + World.Logs());
                return cap;
            }

            private async Task<Uri> ProfileUrl(UUID id) { return new Uri((await Cap("AgentProfile")).ToString().TrimEnd('/') + "/" + id); }

            public async Task<LlsdResponse> Get(UUID id) { return await ViewerSession.GetLlsd(await ProfileUrl(id)); }

            public async Task<OSDMap> Profile(UUID id)
            {
                LlsdResponse response = await Get(id);
                Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
                return (OSDMap)response.Body;
            }

            public async Task<LlsdResponse> Put(UUID id, OSDMap body) { return await ViewerSession.SendLlsd(HttpMethod.Put, await ProfileUrl(id), body); }

            public Task<LlsdResponse> PutOwn(string key, OSD value) { return Put(Account.Id, new OSDMap { [key] = value }); }

            /// <summary>The viewer's two steps for a picture: ask for an uploader, post the bytes to it.</summary>
            public async Task<(LlsdResponse Ticket, string Uploader)> Ticket(string field)
            {
                Uri cap = await Cap("UploadAgentProfileImage");
                LlsdResponse ticket = await ViewerSession.PostLlsd(cap, new OSDMap { ["profile-image-asset"] = OSD.FromString(field) });
                string uploader = ticket.Status == HttpStatusCode.OK && ticket.Body is OSDMap map && map.ContainsKey("uploader") ? map["uploader"].AsString() : null;
                return (ticket, uploader);
            }

            public static async Task<LlsdResponse> Post(string uploader, byte[] bytes)
            {
                using (ByteArrayContent content = new ByteArrayContent(bytes))
                {
                    content.Headers.ContentType = new MediaTypeHeaderValue("application/jp2");
                    try
                    {
                        using (HttpResponseMessage response = await s_http.PostAsync(uploader, content))
                            return new LlsdResponse(response.StatusCode, response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsByteArrayAsync());
                    }
                    catch (HttpRequestException e) when (e.InnerException is System.IO.IOException)
                    {
                        // The server answered 413 and closed the connection while the client was still writing a body it refuses to read: that is the refusal, as the client sees it.
                        return new LlsdResponse(HttpStatusCode.RequestEntityTooLarge, null, new byte[0]);
                    }
                }
            }

            public async ValueTask DisposeAsync() { await Viewer.DisposeAsync(); }
        }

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

        private static byte[] Picture(int width = 64, int height = 48)
        {
            using (SKBitmap bitmap = new SKBitmap(width, height))
            {
                bitmap.Erase(new SKColor(200, 40, 40));
                return J2K.Encode(bitmap, true);
            }
        }

        /// <summary>What the UDP <c>AvatarPropertiesReply</c> says of an avatar (what the older viewers read).</summary>
        private static async Task<Avatar.AvatarProperties> Udp(Agent asker, UUID avatar)
        {
            TaskCompletionSource<Avatar.AvatarProperties> reply = new TaskCompletionSource<Avatar.AvatarProperties>();
            EventHandler<AvatarPropertiesReplyEventArgs> handler = (s, e) => { if (e.AvatarID == avatar) reply.TrySetResult(e.Properties); };
            asker.Viewer.Client.Avatars.AvatarPropertiesReply += handler;
            try
            {
                asker.Viewer.Client.Avatars.RequestAvatarProperties(avatar);
                Task done = await Task.WhenAny(reply.Task, Task.Delay(TimeSpan.FromSeconds(30)));
                Assert.That(done, Is.SameAs(reply.Task), "the region did not answer AvatarPropertiesRequest.\n" + World.Logs());
                return reply.Task.Result;
            }
            finally
            {
                asker.Viewer.Client.Avatars.AvatarPropertiesReply -= handler;
            }
        }

        [Test]
        public async Task BothCapabilitiesAreOffered()
        {
            await using (Agent agent = await Agent.LogIn(await World.CreateAccount()))
            {
                IDictionary<string, Uri> offered = await agent.Viewer.Capabilities("AgentProfile", "UploadAgentProfileImage");
                Assert.That(offered.Keys, Is.SupersetOf(new[] { "AgentProfile", "UploadAgentProfileImage" }));
            }
        }

        [Test]
        public async Task AnyAvatarsProfileIsReadWithTheFieldsTheViewerReads()
        {
            ViewerAccount a = await World.CreateAccount(), b = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(a))
            {
                OSDMap own = await agent.Profile(a.Id);
                Assert.That(own["id"].AsUUID(), Is.EqualTo(a.Id), "the viewer checks it asked for this one");
                Assert.That(own["sl_about_text"].AsString(), Is.Empty);
                Assert.That(own["fl_about_text"].AsString(), Is.Empty);
                Assert.That(own["sl_image_id"].AsUUID(), Is.EqualTo(UUID.Zero));
                Assert.That(own["member_since"].Type, Is.EqualTo(OSDType.Date));
                Assert.That(own["member_since"].AsDate().ToUniversalTime(), Is.GreaterThan(DateTime.UtcNow.AddHours(-2)).And.LessThan(DateTime.UtcNow.AddMinutes(5)));
                Assert.That(own.ContainsKey("charter_member") || own.ContainsKey("caption"), Is.True);
                Assert.That(own["notes"].AsString(), Is.Empty);
                Assert.That((OSDArray)own["groups"], Is.Empty);
                Assert.That((OSDArray)own["picks"], Is.Empty);
                Assert.That(own.ContainsKey("email") || own.ContainsKey("password") || own.ContainsKey("godLevel"), Is.False, "nothing of the account that is not on a profile");

                OSDMap other = await agent.Profile(b.Id);
                Assert.That(other["id"].AsUUID(), Is.EqualTo(b.Id), "anyone's profile is public, as it is by UDP");

                Assert.That((await agent.Get(UUID.Random())).Status, Is.EqualTo(HttpStatusCode.NotFound));
                Assert.That((await ViewerSession.GetLlsd(await agent.Cap("AgentProfile"))).Status, Is.EqualTo(HttpStatusCode.BadRequest), "no id");
                Assert.That((await ViewerSession.GetLlsd(new Uri((await agent.Cap("AgentProfile")).ToString().TrimEnd('/') + "/not-an-id"))).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            }
        }

        [Test]
        public async Task AProfileTextSavedInARegionKeepsWhatTheUserServerStoredAfterTheRegionReadTheProfile()
        {
            // A region keeps a copy of a profile for minutes and sent every value of it with each update, so the user server wrote back an old god
            // level or home. It now names the fields it changed, and only those are written.
            ViewerAccount a = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(a))
            {
                await agent.Profile(a.Id);                                  // the region has read (and keeps) the profile
                await GodRezObjectTests.SetGodLevel(a, 200);               // another writer, through the user server, after that read

                Assert.That((await agent.PutOwn("sl_about_text", OSD.FromString("Saved after the change."))).Status, Is.EqualTo(HttpStatusCode.OK));

                Assert.That(Query("SELECT profileAboutText FROM users WHERE UUID = @a", ("@a", a.Id.ToString())), Is.EqualTo("Saved after the change."));
                Assert.That(Query("SELECT godLevel FROM users WHERE UUID = @a", ("@a", a.Id.ToString())), Is.EqualTo("200"), "the region's older copy did not write its god level back");
            }
        }

        [Test]
        public async Task TheUserServerWritesTheHomeARegionNamesAndNothingElseOfTheRegionsCopy()
        {
            // What a 10.0.1 region sends when a resident sets home (Scene.SetHomeRezPoint, UserProfileFields.Home): every value of its copy, as a 10.0.0
            // user server needs them, and the fields it changed. The copy's god level and texts are older than the row; only the home is written.
            ViewerAccount a = await World.CreateAccount();
            await GodRezObjectTests.SetGodLevel(a, 200);
            UUID region = UUID.Random();
            ulong handle = Utils.UIntsToLong(1003 * 256, 1004 * 256);

            var request = new XmlRpcCore.XmlRpcRequest("update_user_profile", new System.Collections.ArrayList
            {
                new System.Collections.Hashtable
                {
                    { "avatar_uuid", a.Id.ToString() }, { "changed", UserProfileFields.Home.ToString() },
                    { "home_region", handle.ToString() }, { "home_region_id", region.ToString() },
                    { "home_pos_x", "12.5" }, { "home_pos_y", "34.5" }, { "home_pos_z", "56.5" }, { "home_look_x", "1" }, { "home_look_y", "0" }, { "home_look_z", "0" },
                    { "god_level", "0" }, { "user_flags", "0" }, { "AboutText", "from the region's old copy" }, { "ImageID", UUID.Random().ToString() },
                },
            });
            using (HttpResponseMessage response = await s_http.PostAsync(World.LoginUri,
                new StringContent(Halcyon.Framework.XmlRpcWire.Serialize(request), System.Text.Encoding.UTF8, "text/xml")))
            {
                string answer = await response.Content.ReadAsStringAsync();
                Assert.That(answer, Does.Contain("True"), answer);
            }

            string Column(string name) { return Query("SELECT " + name + " FROM users WHERE UUID = @a", ("@a", a.Id.ToString())); }
            Assert.That(Column("homeRegionID"), Is.EqualTo(region.ToString()));
            Assert.That(Column("homeRegion"), Is.EqualTo(handle.ToString()));
            Assert.That(Column("homeLocationX"), Is.EqualTo("12.5"));
            Assert.That(Column("homeLocationY"), Is.EqualTo("34.5"));
            Assert.That(Column("homeLocationZ"), Is.EqualTo("56.5"));
            Assert.That(Column("homeLookAtX"), Is.EqualTo("1"));
            Assert.That(Column("godLevel"), Is.EqualTo("200"), "the copy's god level is not written");
            Assert.That(Column("profileAboutText"), Is.Not.EqualTo("from the region's old copy"), "nor its text");
        }

        [Test]
        public async Task AChangeByTheCapabilityIsWhatTheUdpMessageReadsAndTheOtherWayRound()
        {
            ViewerAccount a = await World.CreateAccount(), b = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(a))
            await using (Agent viewer = await Agent.LogIn(b))
            {
                Assert.That((await agent.PutOwn("sl_about_text", OSD.FromString("Hello from the capability.\nSecond line."))).Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That((await agent.PutOwn("fl_about_text", OSD.FromString("My first life."))).Status, Is.EqualTo(HttpStatusCode.OK));

                // Both ways agree, to the agent and to anyone else.
                OSDMap read = await viewer.Profile(a.Id);
                Assert.That(read["sl_about_text"].AsString(), Is.EqualTo("Hello from the capability.\nSecond line."));
                Assert.That(read["fl_about_text"].AsString(), Is.EqualTo("My first life."));
                Avatar.AvatarProperties udp = await Udp(viewer, a.Id);
                Assert.That(udp.AboutText, Is.EqualTo("Hello from the capability.\nSecond line."));
                Assert.That(udp.FirstLifeText, Is.EqualTo("My first life."));

                // The UDP update (kept for the older viewers) is read by the capability, cleaned the same way.
                Avatar.AvatarProperties update = new Avatar.AvatarProperties { AboutText = "Written by UDP\u202E and cleaned", FirstLifeText = "udp first life", ProfileImage = UUID.Zero, FirstLifeImage = UUID.Zero };
                agent.Viewer.Client.Self.UpdateProfile(update);
                await LoginTests.WaitFor(() => viewer.Profile(a.Id).GetAwaiter().GetResult()["sl_about_text"].AsString() == "Written by UDP and cleaned", "the UDP update to be read by the capability");
                Assert.That((await Udp(viewer, a.Id)).AboutText, Is.EqualTo("Written by UDP and cleaned"), "the same text by UDP");
            }
        }

        [Test]
        public async Task ATextIsCleanedBoundedAndRefusedNotCut()
        {
            ViewerAccount a = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(a))
            {
                Assert.That((await agent.PutOwn("sl_about_text", OSD.FromString("clean\u202Eme\0\u0007 \U0001F600 \u0645\u0631\u062D\u0628\u0627"))).Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That((await agent.Profile(a.Id))["sl_about_text"].AsString(), Is.EqualTo("cleanme \U0001F600 \u0645\u0631\u062D\u0628\u0627"), "controls and the override go; emoji and a language stay");

                // The edge of the bound: 65000 bytes is accepted; one more is refused and the old text stands.
                Assert.That((await agent.PutOwn("sl_about_text", OSD.FromString(new string('a', 65000)))).Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That((await agent.Profile(a.Id))["sl_about_text"].AsString(), Has.Length.EqualTo(65000));
                LlsdResponse over = await agent.PutOwn("sl_about_text", OSD.FromString(new string('b', 65001)));
                Assert.That(over.Status, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That((await agent.Profile(a.Id))["sl_about_text"].AsString(), Does.StartWith("aaaa").And.Length.EqualTo(65000), "not cut and not replaced");

                // Not a text, not an id, nothing known, not a map.
                Assert.That((await agent.PutOwn("sl_about_text", OSD.FromInteger(5))).Status, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That((await agent.PutOwn("sl_image_id", OSD.FromString("not an id"))).Status, Is.EqualTo(HttpStatusCode.BadRequest), "a string that is not an id is not the null id");
                Assert.That((await agent.PutOwn("favourite_colour", OSD.FromString("red"))).Status, Is.EqualTo(HttpStatusCode.BadRequest), "nothing the region knows");
                Assert.That((await ViewerSession.SendLlsd(HttpMethod.Put, new Uri((await agent.Cap("AgentProfile")).ToString().TrimEnd('/') + "/" + a.Id), new OSDArray())).Status, Is.EqualTo(HttpStatusCode.BadRequest));

                try
                {
                    using (HttpResponseMessage huge = await s_http.PutAsync(new Uri((await agent.Cap("AgentProfile")).ToString().TrimEnd('/') + "/" + a.Id),
                        new StringContent(new string('a', 2 * 1024 * 1024), System.Text.Encoding.UTF8, "application/llsd+xml")))
                        Assert.That(huge.StatusCode, Is.EqualTo((HttpStatusCode)413), "a body that large is not read");
                }
                catch (HttpRequestException e) when (e.InnerException is System.IO.IOException)
                {
                    // 413 and the connection closed while the client was still writing: the refusal, as the client sees it.
                }

                // The two fields the viewer sends that the region does not keep are accepted.
                Assert.That((await agent.PutOwn("allow_publish", OSD.FromBoolean(false))).Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That((await agent.PutOwn("hide_age", OSD.FromBoolean(true))).Status, Is.EqualTo(HttpStatusCode.OK));
            }
        }

        [Test]
        public async Task OnlyTheAgentsOwnProfileCanBeChangedButANoteAboutAnyoneCanBeKept()
        {
            ViewerAccount a = await World.CreateAccount(), b = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(a))
            await using (Agent other = await Agent.LogIn(b))
            {
                // Another avatar's profile: refused whole, nothing changes (even the field that would be allowed, sent together).
                foreach (OSDMap attempt in new[]
                {
                    new OSDMap { ["sl_about_text"] = OSD.FromString("defaced") },
                    new OSDMap { ["fl_about_text"] = OSD.FromString("defaced") },
                    new OSDMap { ["sl_image_id"] = OSD.FromUUID(UUID.Random()) },
                    new OSDMap { ["notes"] = OSD.FromString("allowed"), ["sl_about_text"] = OSD.FromString("defaced") },
                })
                    Assert.That((await agent.Put(b.Id, attempt)).Status, Is.EqualTo(HttpStatusCode.Forbidden), attempt.ToString());
                OSDMap untouched = await other.Profile(b.Id);
                Assert.That(untouched["sl_about_text"].AsString(), Is.Empty);
                Assert.That(untouched["sl_image_id"].AsUUID(), Is.EqualTo(UUID.Zero));
                Assert.That((await agent.Profile(b.Id))["notes"].AsString(), Is.Empty, "the refused request kept no note either");

                // A note about b, which is how the viewer puts a note (to the other avatar's URL), is the one thing a stranger may write: it is a's own and private.
                Assert.That((await agent.Put(b.Id, new OSDMap { ["notes"] = OSD.FromString("Met at the park.\nOwes me a favour.") })).Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That((await agent.Profile(b.Id))["notes"].AsString(), Is.EqualTo("Met at the park.\nOwes me a favour."));
                Assert.That((await other.Profile(b.Id))["notes"].AsString(), Is.Empty, "b does not see a's note about b");
                Assert.That((await other.Profile(a.Id))["notes"].AsString(), Is.Empty, "and a note about b is not a note about a");
                Assert.That(Query("SELECT notes FROM usernotes WHERE useruuid = @a AND targetuuid = @b", ("@a", a.Id.ToString()), ("@b", b.Id.ToString())), Is.EqualTo("Met at the park.\nOwes me a favour."), "the table the generic messages use");

                // Empty clears it; a note over the bound is refused.
                Assert.That((await agent.Put(b.Id, new OSDMap { ["notes"] = OSD.FromString("  \n") })).Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That((await agent.Profile(b.Id))["notes"].AsString(), Is.Empty);
                Assert.That((await agent.Put(b.Id, new OSDMap { ["notes"] = OSD.FromString(new string('n', 4097)) })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "[AgentProfile] NotesMaxBytes is 4096");
                Assert.That((await agent.Put(b.Id, new OSDMap { ["notes"] = OSD.FromString(new string('n', 4096)) })).Status, Is.EqualTo(HttpStatusCode.OK));

                // A note about an id that is no account is not found and writes nothing.
                UUID nobody = UUID.Random();
                Assert.That((await agent.Put(nobody, new OSDMap { ["notes"] = OSD.FromString("who?") })).Status, Is.EqualTo(HttpStatusCode.NotFound));
                Assert.That(Query("SELECT COUNT(*) FROM usernotes WHERE targetuuid = @t", ("@t", nobody.ToString())), Is.EqualTo("0"));
            }
        }

        [Test]
        public async Task NotesAreBoundedPerAgentAndInSizeBySettings()
        {
            ChildProcess region = await World.StartRegion("Agent Profile Notes Region", TestGrid.UniqueRegionX(), config =>
            {
                Halcyon.Configuration.IConfig section = config.AddConfig("AgentProfile");
                section.Set("MaxNotesPerAgent", 2);
                section.Set("NotesMaxBytes", 100);
            });
            ViewerAccount a = await World.CreateReturningAccount(), b = await World.CreateAccount(), c = await World.CreateAccount(), d = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(a, "uri:Agent Profile Notes Region&128&128&30"))
            {
                Assert.That((await agent.Put(b.Id, new OSDMap { ["notes"] = OSD.FromString("first") })).Status, Is.EqualTo(HttpStatusCode.OK), World.Logs(region));
                Assert.That((await agent.Put(c.Id, new OSDMap { ["notes"] = OSD.FromString("second") })).Status, Is.EqualTo(HttpStatusCode.OK));

                Assert.That((await agent.Put(d.Id, new OSDMap { ["notes"] = OSD.FromString("third") })).Status, Is.EqualTo(HttpStatusCode.Conflict), "a new note over MaxNotesPerAgent");
                Assert.That(Query("SELECT COUNT(*) FROM usernotes WHERE useruuid = @a", ("@a", a.Id.ToString())), Is.EqualTo("2"));
                Assert.That((await agent.Profile(d.Id))["notes"].AsString(), Is.Empty);

                Assert.That((await agent.Put(b.Id, new OSDMap { ["notes"] = OSD.FromString("first, changed") })).Status, Is.EqualTo(HttpStatusCode.OK), "an existing note may always be changed");
                Assert.That((await agent.Profile(b.Id))["notes"].AsString(), Is.EqualTo("first, changed"));

                Assert.That((await agent.Put(c.Id, new OSDMap { ["notes"] = OSD.FromString("") })).Status, Is.EqualTo(HttpStatusCode.OK), "an empty note deletes");
                Assert.That((await agent.Put(d.Id, new OSDMap { ["notes"] = OSD.FromString("third") })).Status, Is.EqualTo(HttpStatusCode.OK), "and makes room");

                Assert.That((await agent.Put(b.Id, new OSDMap { ["notes"] = OSD.FromString(new string('n', 101)) })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "[AgentProfile] NotesMaxBytes");
            }
        }

        [Test]
        public async Task ThePicksOfAnAvatarAreListed()
        {
            ViewerAccount a = await World.CreateAccount(), b = await World.CreateAccount();
            UUID pick = UUID.Random();
            Query("INSERT INTO userpicks (pickuuid, creatoruuid, toppick, parceluuid, name, description, snapshotuuid, user, originalname, simname, posglobal, sortorder, enabled) " +
                "VALUES (@p, @c, 'false', @z, 'The park', 'A nice park', @z, 'x', 'The park', 'Region', '<1,1,1>', 0, 'true')", ("@p", pick.ToString()), ("@c", a.Id.ToString()), ("@z", UUID.Zero.ToString()));
            await using (Agent viewer = await Agent.LogIn(b))
            {
                OSDArray picks = (OSDArray)(await viewer.Profile(a.Id))["picks"];
                Assert.That(picks, Has.Count.EqualTo(1));
                Assert.That(((OSDMap)picks[0])["id"].AsUUID(), Is.EqualTo(pick));
                Assert.That(((OSDMap)picks[0])["name"].AsString(), Is.EqualTo("The park"));
            }
        }

        /// <summary>The interests the region sends the viewer for an avatar, by the UDP <c>AvatarInterestsReply</c> that a profile request brings.</summary>
        private static async Task<Avatar.Interests> InterestsOf(Agent asker, UUID avatar)
        {
            TaskCompletionSource<Avatar.Interests> reply = new TaskCompletionSource<Avatar.Interests>();
            EventHandler<AvatarInterestsReplyEventArgs> handler = (s, e) => { if (e.AvatarID == avatar) reply.TrySetResult(e.Interests); };
            asker.Viewer.Client.Avatars.AvatarInterestsReply += handler;
            try
            {
                asker.Viewer.Client.Avatars.RequestAvatarProperties(avatar);
                Task done = await Task.WhenAny(reply.Task, Task.Delay(TimeSpan.FromSeconds(30)));
                Assert.That(done, Is.SameAs(reply.Task), "the region did not send AvatarInterestsReply.\n" + World.Logs());
                return reply.Task.Result;
            }
            finally
            {
                asker.Viewer.Client.Avatars.AvatarInterestsReply -= handler;
            }
        }

        [Test]
        public async Task InterestsRoundTripThroughTheUdpMessagesWithWantsStayingWantsAndSkillsStayingSkills()
        {
            // OpenProfile.cs writes the packet's wants into the "wantTo" columns by two swaps that cancel (the delegate's skills slots carry the wants, and the UPDATE swaps the pairs back): this holds
            // that the result is right, so that nobody "fixes" one side and breaks the data.
            ViewerAccount a = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(a))
            {
                Avatar.Interests sent = new Avatar.Interests { WantToMask = 21, WantToText = "to build and to script", SkillsMask = 42, SkillsText = "modelling and animation", LanguagesText = "English, French" };
                agent.Viewer.Client.Self.UpdateInterests(sent);

                await LoginTests.WaitFor(() => InterestsOf(agent, a.Id).GetAwaiter().GetResult().SkillsText == "modelling and animation", "the interests update to be read back");
                Avatar.Interests read = await InterestsOf(agent, a.Id);
                Assert.That(read.WantToMask, Is.EqualTo(21u), "wants stay wants");
                Assert.That(read.WantToText, Is.EqualTo("to build and to script"));
                Assert.That(read.SkillsMask, Is.EqualTo(42u), "skills stay skills");
                Assert.That(read.SkillsText, Is.EqualTo("modelling and animation"));
                Assert.That(read.LanguagesText, Is.EqualTo("English, French"));

                // And the stored columns are the right way round for anything else that reads them (the website toolkit's profile page, a later capability).
                Assert.That(Query("SELECT skillsMask FROM users WHERE UUID = @a", ("@a", a.Id.ToString())), Is.EqualTo("42"));
                Assert.That(Query("SELECT skillsText FROM users WHERE UUID = @a", ("@a", a.Id.ToString())), Is.EqualTo("modelling and animation"));
                Assert.That(Query("SELECT wantToMask FROM users WHERE UUID = @a", ("@a", a.Id.ToString())), Is.EqualTo("21"));
                Assert.That(Query("SELECT wantToText FROM users WHERE UUID = @a", ("@a", a.Id.ToString())), Is.EqualTo("to build and to script"));
            }
        }

        [Test]
        public async Task APictureIsUploadedThroughTheOneShotUploaderCheckedAndStoredAsANewAssetOfTheAgent()
        {
            ViewerAccount a = await World.CreateAccount(), b = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(a))
            {
                var (ticket, uploader) = await agent.Ticket("sl_image_id");
                Assert.That(ticket.Status, Is.EqualTo(HttpStatusCode.OK), ticket.Raw);
                Assert.That(((OSDMap)ticket.Body)["state"].AsString(), Is.EqualTo("upload"));
                Assert.That(uploader, Does.Contain("/CAPS/UL/"), "a one-shot uploader path");
                string capPath = (await agent.Cap("AgentProfile")).AbsolutePath.TrimEnd('/');
                Assert.That(uploader, Does.Not.Contain(capPath.Substring(capPath.LastIndexOf('/') + 1)), "nothing of the capability's own path is in the uploader's");

                byte[] bytes = Picture();
                LlsdResponse done = await Agent.Post(uploader, bytes);
                Assert.That(((OSDMap)done.Body)["state"].AsString(), Is.EqualTo("complete"), done.Raw);
                UUID asset = ((OSDMap)done.Body)["new_asset"].AsUUID();
                Assert.That(asset, Is.Not.EqualTo(UUID.Zero));

                // Stored as a texture the agent created. The picture was sent as a JP2 file (what Halcyon's encoder writes); what is kept is the bare codestream (what the viewer's decoder reads), same size.
                AssetBase stored = World.Assets.GetAsset(asset, AssetRequestInfo.InternalRequest());
                Assert.That(stored, Is.Not.Null);
                Assert.That(stored.Type, Is.EqualTo((sbyte)AssetType.Texture));
                Assert.That(stored.Description, Does.Contain(a.Id.ToString()), "an asset has no creator field: the description says who uploaded it");
                Assert.That(stored.Local, Is.False);
                Assert.That(stored.Temporary, Is.False);
                Assert.That(stored.Data.Take(4).ToArray(), Is.EqualTo(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 }), "a bare codestream, not the JP2 file that was sent");
                Assert.That(stored.Data.TakeLast(2).ToArray(), Is.EqualTo(new byte[] { 0xFF, 0xD9 }));
                Assert.That(J2K.TryDecode(stored.Data, out SKBitmap decoded), Is.True);
                using (decoded)
                    Assert.That((decoded.Width, decoded.Height), Is.EqualTo((64, 48)));

                // The profile names it now, for the agent and for anyone, by both ways.
                Assert.That((await agent.Profile(a.Id))["sl_image_id"].AsUUID(), Is.EqualTo(asset));
                Assert.That((await Udp(agent, a.Id)).ProfileImage, Is.EqualTo(asset));
                Assert.That((await agent.Profile(a.Id))["fl_image_id"].AsUUID(), Is.EqualTo(UUID.Zero), "only the field asked for");

                // One post per ticket: the URL is gone, so the server finds no handler for it and answers 404, and nothing is stored a second time.
                LlsdResponse second = await Agent.Post(uploader, bytes);
                Assert.That(second.Status, Is.EqualTo(HttpStatusCode.NotFound), second.Raw);

                // The first-life picture is its own field, and a picture is removed by the null id.
                var (_, flUploader) = await agent.Ticket("fl_image_id");
                UUID flAsset = ((OSDMap)(await Agent.Post(flUploader, Picture(32, 32))).Body)["new_asset"].AsUUID();
                Assert.That(flAsset, Is.Not.EqualTo(asset), "every upload is a new asset");
                Assert.That((await agent.Profile(a.Id))["fl_image_id"].AsUUID(), Is.EqualTo(flAsset));
                Assert.That((await agent.PutOwn("sl_image_id", OSD.FromUUID(UUID.Zero))).Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That((await agent.Profile(a.Id))["sl_image_id"].AsUUID(), Is.EqualTo(UUID.Zero));
                Assert.That(World.Assets.GetAsset(asset, AssetRequestInfo.InternalRequest()), Is.Not.Null, "removing a picture removes no asset");
            }
        }

        [Test]
        public async Task APictureThatIsNotOneOrIsTooBigIsRefusedAndChangesNothing()
        {
            ViewerAccount a = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(a))
            {
                string wrong = ((await agent.Ticket("hair_colour")).Ticket.Status).ToString();
                Assert.That(wrong, Is.EqualTo(HttpStatusCode.BadRequest.ToString()), "only the two fields");

                foreach ((string what, byte[] bytes) in new[]
                {
                    ("text", System.Text.Encoding.ASCII.GetBytes("<html><script>alert(1)</script></html> and enough bytes to be past a header, really")),
                    ("a png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0, 0x1F, 0x15, 0xC4, 0x89, 0, 0, 0, 0 }),
                    ("empty", new byte[0]),
                    ("too many pixels", Picture(1100, 20)),
                    ("too many bytes", new byte[600 * 1024]),
                })
                {
                    string uploader = (await agent.Ticket("sl_image_id")).Uploader;
                    LlsdResponse refused = await Agent.Post(uploader, bytes);
                    string text = refused.Raw;
                    Assert.That(refused.Status == HttpStatusCode.OK ? ((OSDMap)refused.Body)["state"].AsString() : "refused", Is.Not.EqualTo("complete"), what + ": " + text);
                }

                Assert.That((await agent.Profile(a.Id))["sl_image_id"].AsUUID(), Is.EqualTo(UUID.Zero), "no refused picture reached the profile");
            }
        }

        [Test]
        public async Task AFloodOfWritesAndOfPictureTicketsIsRefused()
        {
            ViewerAccount a = await World.CreateAccount();
            await using (Agent agent = await Agent.LogIn(a))
            {
                // The limiter's minute starts at this agent's first write (AgentRateLimiter), not on the clock, so 33 writes that all fall in one minute cannot straddle a boundary; the exact
                // counts are asserted only when they did (a slow machine that took a minute would see a new window, which is the limiter working, not a failure: its clock is tested in AgentRateLimiterTests).
                System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
                List<HttpStatusCode> statuses = new List<HttpStatusCode>();
                for (int i = 0; i < 33; i++)
                    statuses.Add((await agent.PutOwn("sl_about_text", OSD.FromString("text " + i))).Status);
                if (watch.Elapsed < TimeSpan.FromSeconds(50))
                {
                    Assert.That(statuses.Take(30), Is.All.EqualTo(HttpStatusCode.OK));
                    Assert.That(statuses.Skip(30), Is.All.EqualTo((HttpStatusCode)429), "[AgentProfile] WritesPerMinute is 30");
                }
                else
                {
                    Assert.That(statuses, Is.All.EqualTo(HttpStatusCode.OK).Or.EqualTo((HttpStatusCode)429), "the writes took over a minute: only that nothing else was answered");
                }

                List<HttpStatusCode> tickets = new List<HttpStatusCode>();
                for (int i = 0; i < 22; i++)
                    tickets.Add((await agent.Ticket("sl_image_id")).Ticket.Status);
                Assert.That(tickets.Take(20), Is.All.EqualTo(HttpStatusCode.OK));
                Assert.That(tickets.Skip(20), Is.All.EqualTo((HttpStatusCode)429), "[AgentProfile] ImageUploadsPerHour is 20: every picture is an asset kept for ever");
            }
        }

        [Test]
        public async Task AGridWithTheCapabilitiesOffStillAnswersTheUdpMessages()
        {
            ChildProcess region = await World.StartRegion("Agent Profile Off Region", TestGrid.UniqueRegionX(), config => config.AddConfig("AgentProfile").Set("Enabled", false));
            ViewerAccount account = await World.CreateReturningAccount();
            await using (Agent agent = await Agent.LogIn(account, "uri:Agent Profile Off Region&128&128&30"))
            {
                IDictionary<string, Uri> offered = await agent.Viewer.Capabilities("AgentProfile", "UploadAgentProfileImage", "ViewerAsset");
                Assert.That(offered.Keys, Does.Not.Contain("AgentProfile").And.Not.Contain("UploadAgentProfileImage"), World.Logs(region));
                Assert.That(offered.Keys, Does.Contain("ViewerAsset"), "the other capabilities are there: it was this region that answered");

                // The viewer falls back to the messages it always had: both still work.
                Avatar.AvatarProperties udp = await Udp(agent, account.Id);
                Assert.That(udp.BornOn, Is.Not.Empty);
                agent.Viewer.Client.Self.UpdateProfile(new Avatar.AvatarProperties { AboutText = "by udp", FirstLifeText = "", ProfileImage = UUID.Zero, FirstLifeImage = UUID.Zero });
                await LoginTests.WaitFor(() => Udp(agent, account.Id).GetAwaiter().GetResult().AboutText == "by udp", "the UDP update to be read back");
            }
        }
    }
}
