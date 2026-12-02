using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// <c>AvatarPickerSearch</c> through a real simulator, as the avatar picker uses it (handoff brief 20 session C item 8, docs/display-names.md): <c>GET {cap}/?page_size=100&amp;names=text</c> finds accounts by
    /// legacy name (the user service's own search, which the UDP <c>AvatarPickerRequest</c> shares: the two agree) and by display name, in the records <c>GetDisplayNames</c> gives; a LIKE wildcard in the text is a
    /// character; the page size, the text and the rate are bounded.
    /// </summary>
    [TestFixture]
    public class AvatarPickerSearchCapabilityTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static string Letters(int n)
        {
            return new string(Guid.NewGuid().ToString("N").Where(char.IsLetter).Take(n).Select(char.ToLowerInvariant).ToArray()).PadRight(n, 'x');
        }

        private static void Exec(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    command.ExecuteNonQuery();
                }
            }
        }

        private static async Task<LlsdResponse> Search(ViewerSession viewer, string names, int? pageSize = null)
        {
            Uri cap = await viewer.Capability("AvatarPickerSearch");
            Assert.That(cap, Is.Not.Null, "The region did not offer AvatarPickerSearch.\n" + World.Logs());
            // As LLFloaterAvatarPicker::find builds it: a slash after the capability, then the query, the text escaped.
            string url = cap.ToString().TrimEnd('/') + "/?page_size=" + (pageSize ?? 100) + "&names=" + Uri.EscapeDataString(names);
            return await ViewerSession.GetLlsd(new Uri(url));
        }

        private static OSDMap[] Agents(LlsdResponse response)
        {
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
            return ((OSDArray)((OSDMap)response.Body)["agents"]).Cast<OSDMap>().ToArray();
        }

        [Test]
        public async Task ALegacyNamePrefixFindsTheAccountWithTheRecordGetDisplayNamesGivesAndTheUdpSearchAgrees()
        {
            string unique = "Quill" + Letters(7);
            ViewerAccount target = await World.CreateAccount(unique, "Walker");
            ViewerAccount asker = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, asker))
            {
                OSDMap[] agents = Agents(await Search(viewer, unique.Substring(0, unique.Length - 2)));

                OSDMap row = agents.Single(a => a["id"].AsUUID() == target.Id);
                Assert.That(row["legacy_first_name"].AsString(), Is.EqualTo(unique));
                Assert.That(row["display_name"].AsString(), Is.EqualTo(unique + " Walker"), "no display name set: the legacy name, as GetDisplayNames says");
                Assert.That(row["username"].AsString(), Is.EqualTo(unique.ToLowerInvariant() + ".walker"));
                Assert.That(row.Keys, Is.SupersetOf(new[] { "id", "username", "display_name", "legacy_first_name", "legacy_last_name", "is_display_name_default", "display_name_expires", "display_name_next_update" }),
                    "the record LLAvatarName::fromLLSD reads");
                Assert.That(row.Keys.Except(new[] { "id", "username", "display_name", "legacy_first_name", "legacy_last_name", "is_display_name_default", "display_name_expires", "display_name_next_update" }), Is.Empty,
                    "nothing but the public record: no email, flags, home or login time");

                // The old message (what a viewer without the capability sends) finds the same account.
                Dictionary<UUID, string> udp = null;
                viewer.Client.Avatars.AvatarPickerReply += (s, e) => udp = e.Avatars;
                viewer.Client.Avatars.RequestAvatarNameSearch(unique.Substring(0, unique.Length - 2), UUID.Random());
                await LoginTests.WaitFor(() => udp != null, "the UDP picker's reply");
                Assert.That(udp.Keys, Does.Contain(target.Id), "the capability and the message search the same accounts");
            }
        }

        [Test]
        public async Task ATextWithNothingToSearchForFindsNothingByTheCapabilityAndByTheUdpMessage()
        {
            // The legacy side keeps ASCII letters and digits only, so these used to become LIKE '%' and list the first hundred accounts.
            string unique = "Empty" + Letters(6);
            await World.CreateAccount(unique, "Walker");
            ViewerAccount asker = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, asker))
            {
                foreach (string text in new[] { "!!", "%%", "__", "éé", "a!", "..", "- -" })
                    Assert.That(Agents(await Search(viewer, text)), Is.Empty, "the capability, for " + text);

                foreach (string text in new[] { "!!", "%%", "__", "éé" })
                {
                    Dictionary<UUID, string> udp = null;
                    EventHandler<AvatarPickerReplyEventArgs> handler = (s, e) => udp = e.Avatars;
                    viewer.Client.Avatars.AvatarPickerReply += handler;
                    viewer.Client.Avatars.RequestAvatarNameSearch(text, UUID.Random());
                    await LoginTests.WaitFor(() => udp != null, "the UDP picker's reply for " + text);
                    viewer.Client.Avatars.AvatarPickerReply -= handler;
                    Assert.That(udp, Is.Empty, "the UDP message, for " + text);
                }
            }
        }

        [Test]
        public async Task ADisplayNamePrefixFindsTheAccountAndAWildcardIsNotAPattern()
        {
            string tag = Letters(6);
            ViewerAccount target = await World.CreateAccount();
            ViewerAccount other = await World.CreateAccount();
            ViewerAccount asker = await World.CreateAccount();
            Exec("INSERT INTO display_names (agent_id, display_name, changed_at, next_change_at) VALUES (@a, @n, UNIX_TIMESTAMP(), 0)", ("@a", target.Id.ToString()), ("@n", "Zanzibar " + tag));
            Exec("INSERT INTO display_names (agent_id, display_name, changed_at, next_change_at) VALUES (@a, @n, UNIX_TIMESTAMP(), 0)", ("@a", other.Id.ToString()), ("@n", "Zebra " + tag));
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, asker))
            {
                OSDMap row = Agents(await Search(viewer, "zanzibar " + tag.Substring(0, 3))).Single(a => a["id"].AsUUID() == target.Id);
                Assert.That(row["display_name"].AsString(), Is.EqualTo("Zanzibar " + tag));
                Assert.That(row["is_display_name_default"].AsBoolean(), Is.False);
                Assert.That(row["legacy_first_name"].AsString(), Is.EqualTo(target.First));

                // "Z%" is a single letter once cleaned (nothing to search for), and "Ze_ra" is "Zera" (a prefix of no name here), not "Z, any letters, ra".
                Assert.That(Agents(await Search(viewer, "Z%")), Is.Empty);
                Assert.That(Agents(await Search(viewer, "Ze_ra")), Is.Empty, "an underscore is not any character");
                Assert.That(Agents(await Search(viewer, "Zebra " + tag)).Select(a => a["id"].AsUUID()), Is.EquivalentTo(new[] { other.Id }));
            }
        }

        [Test]
        public async Task ThePageSizeTheTextAndTheRateAreBounded()
        {
            string unique = "Bound" + Letters(6);
            ViewerAccount[] accounts = new ViewerAccount[3];
            for (int i = 0; i < accounts.Length; i++)
                accounts[i] = await World.CreateAccount(unique + i, "Walker");
            ViewerAccount asker = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, asker))
            {
                Assert.That(Agents(await Search(viewer, unique)), Has.Length.EqualTo(3));
                Assert.That(Agents(await Search(viewer, unique, pageSize: 2)), Has.Length.EqualTo(2));
                Assert.That(Agents(await Search(viewer, unique, pageSize: 1000000)), Has.Length.LessThanOrEqualTo(100), "a page size beyond the bound is the bound");

                Assert.That(Agents(await Search(viewer, "q")), Is.Empty, "one character finds nothing");
                Assert.That((await Search(viewer, new string('a', 65))).Status, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That((await Search(viewer, "ab\u0001cd")).Status, Is.EqualTo(HttpStatusCode.BadRequest));

                int tooMany = 0;
                for (int i = 0; i < 30; i++)
                    if ((await Search(viewer, unique)).Status == (HttpStatusCode)429)
                        tooMany++;
                Assert.That(tooMany, Is.GreaterThanOrEqualTo(8), "20 searches a minute: the rest are refused");
            }
        }
    }
}
