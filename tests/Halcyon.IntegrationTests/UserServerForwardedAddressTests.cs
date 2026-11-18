using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Framework;
using XmlRpcCore;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The client address behind a balancer, over real HTTP against real user server processes (brief 35 stage 2, ADR 0032). The test is the
    /// "proxy": every call comes from the loopback address, and <c>X-Forwarded-For</c> says who "really" called.
    ///
    /// Four servers: <c>m_behind</c> lists 127.0.0.1 in <c>[UserServer] trusted_proxies</c> and trusts only 10.0.0.* (<c>trustednetworks.txt</c>), so a
    /// call is trusted exactly when the address in the header is; <c>m_stranger</c> lists another address, so the loopback peer is no proxy;
    /// <c>m_none</c> lists none and trusts only 10.0.0.*, which loopback is not; <c>m_default</c> is today's grid (no setting, the default trust list,
    /// which has loopback in it).
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class UserServerForwardedAddressTests
    {
        private const string Password = "Fwd4rdedPw";
        private const string Banned = "203.0.113.50";

        private TestGrid m_behind;
        private TestGrid m_stranger;
        private TestGrid m_none;
        private TestGrid m_default;
        private Guid m_user;
        private string m_first;
        private string m_last;
        private readonly HttpClient m_http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        private static void TrustOnlyTenDotZeroDotZero(string directory)
        {
            File.WriteAllText(Path.Combine(directory, "trustednetworks.txt"), "10.0.0.\n");
        }

        private static IDictionary<string, string> Proxies(string proxies)
        {
            Dictionary<string, string> environment = new Dictionary<string, string>
            {
                // Quick answers: the throttle's per-address limit is 3 failures, and a failure is not slowed.
                { "HALCYON__SECURITY__THROTTLE_VIEWER_ADDRESS_FAILURES", "3" },
                { "HALCYON__SECURITY__THROTTLE_SLOWING_MAX_SECONDS", "0" },
            };
            if (proxies != null)
                environment["HALCYON__USERSERVER__TRUSTED_PROXIES"] = proxies;
            return environment;
        }

        [OneTimeSetUp]
        public async Task StartTheServers()
        {
            m_behind = await TestGrid.StartUserServerOnly(Proxies("127.0.0.1"), directory =>
            {
                TrustOnlyTenDotZeroDotZero(directory);
                // A comment and a blank line (review F5): neither bans anyone.
                File.WriteAllText(Path.Combine(directory, "bans.txt"), "# banned addresses\n\n" + Banned + "\n   \n");
            }, console: true);
            m_stranger = await TestGrid.StartUserServerOnly(Proxies("192.0.2.1, 198.0.0.0/7"), TrustOnlyTenDotZeroDotZero);   // the /7 is there for the start-up warning
            m_none = await TestGrid.StartUserServerOnly(Proxies(null), TrustOnlyTenDotZeroDotZero);
            m_default = await TestGrid.StartUserServerOnly(Proxies(null));

            m_first = "Fwd";
            m_last = "Addr" + Guid.NewGuid().ToString("N").Substring(0, 10);
            m_user = await m_behind.CreateUser(m_first, m_last, Password);
        }

        [OneTimeTearDown]
        public void StopTheServers()
        {
            foreach (TestGrid grid in new[] { m_behind, m_stranger, m_none, m_default })
                grid?.Dispose();
            m_http.Dispose();
        }

        private static string Url(TestGrid grid)
        {
            return grid.LoginUri;
        }

        private async Task<string> PostXmlRpc(TestGrid grid, string method, Hashtable data, params string[] forwardedFor)
        {
            string body = XmlRpcWire.Serialize(new XmlRpcRequest(method, new ArrayList { data }));
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, Url(grid)))
            {
                request.Content = new StringContent(body, Encoding.UTF8, "text/xml");
                if (forwardedFor.Length > 0)
                    request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
                using (HttpResponseMessage response = await m_http.SendAsync(request))
                    return await response.Content.ReadAsStringAsync();
            }
        }

        private static bool Denied(string reply)
        {
            return reply.Contains("access_denied");
        }

        private Task<string> GetUser(TestGrid grid, params string[] forwardedFor)
        {
            return PostXmlRpc(grid, "get_user_by_uuid", new Hashtable { { "avatar_uuid", m_user.ToString() } }, forwardedFor);
        }

        private Task<string> LogIn(TestGrid grid, string password, params string[] forwardedFor)
        {
            return LogInAs(grid, m_first, m_last, password, forwardedFor);
        }

        private Task<string> LogInAs(TestGrid grid, string first, string last, string password, params string[] forwardedFor)
        {
            Hashtable data = new Hashtable
            {
                { "first", first }, { "last", last },
                { "passwd", "$1$" + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(password))).ToLowerInvariant() },
                { "start", "last" }, { "channel", "UserServerForwardedAddressTests" }, { "version", "1.0" }, { "platform", "Linux" },
                { "mac", "00:00:00:00:00:00" }, { "id0", "00000000000000000000000000000000" },
            };
            return PostXmlRpc(grid, "login_to_simulator", data, forwardedFor);
        }

        private static string StoredAgentIp(Guid user)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT agentIP FROM agents WHERE UUID = @id", connection))
                {
                    command.Parameters.AddWithValue("@id", user.ToString());
                    return Convert.ToString(command.ExecuteScalar());
                }
            }
        }

        private static string[] HistoryIps(Guid user)
        {
            List<string> ips = new List<string>();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT session_ip FROM LoginHistory WHERE user_id = @id ORDER BY login_time, session_id", connection))
                {
                    command.Parameters.AddWithValue("@id", user.ToString());
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                            ips.Add(reader.GetString(0));
                    }
                }
            }

            return ips.ToArray();
        }

        // ---- get_user_by_uuid behind a trusted proxy -------------------------------------------------------------------------

        [Test]
        public async Task AnUntrustedClientAddressInTheHeaderIsRefused()
        {
            Assert.That(Denied(await GetUser(m_behind, "203.0.113.9")), Is.True);
        }

        [Test]
        public async Task ATrustedClientAddressInTheHeaderIsAnswered()
        {
            string reply = await GetUser(m_behind, "10.0.0.7");

            Assert.That(Denied(reply), Is.False, reply);
            Assert.That(reply, Does.Contain("god_level"));
        }

        [Test]
        public async Task TheRightmostEntryDecides_ALeftmostTrustedOneThatTheClientWroteDoesNotHelp()
        {
            Assert.That(Denied(await GetUser(m_behind, "10.0.0.7, 203.0.113.9")), Is.True, "left 10.0.0.7 (the client's claim), right 203.0.113.9 (what the proxy saw)");
            Assert.That(Denied(await GetUser(m_behind, "203.0.113.9, 10.0.0.7")), Is.False, "the right one is trusted; what is to its left is never read");
        }

        /// <summary>A request written by hand, so that the header goes out as separate lines (HttpClient joins the values of one header into one line).</summary>
        private async Task<string> RawPostXmlRpc(TestGrid grid, string method, Hashtable data, params string[] headerLines)
        {
            string body = XmlRpcWire.Serialize(new XmlRpcRequest(method, new ArrayList { data }));
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            StringBuilder head = new StringBuilder();
            head.Append("POST / HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: text/xml\r\nConnection: close\r\n");
            foreach (string line in headerLines)
                head.Append(line).Append("\r\n");
            head.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n\r\n");

            using (System.Net.Sockets.TcpClient client = new System.Net.Sockets.TcpClient())
            {
                await client.ConnectAsync("127.0.0.1", int.Parse(new Uri(Url(grid)).Port.ToString()));
                System.Net.Sockets.NetworkStream stream = client.GetStream();
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()));
                await stream.WriteAsync(bodyBytes);
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                    return await reader.ReadToEndAsync();
            }
        }

        [Test]
        public async Task OnTheUserServerOnlyTheLastOfTwoHeaderLinesIsSeen()
        {
            // Review F2: the managed HttpListener keeps the last X-Forwarded-For line (verified here, against the real listener). A proxy that puts its own
            // line last, or merges into one, is read correctly; the line before it is not seen at all.
            Hashtable data = new Hashtable { { "avatar_uuid", m_user.ToString() } };

            Assert.That(Denied(await RawPostXmlRpc(m_behind, "get_user_by_uuid", data, "X-Forwarded-For: 10.0.0.7", "X-Forwarded-For: 203.0.113.9")), Is.True, "last line 203.0.113.9: refused");
            Assert.That(Denied(await RawPostXmlRpc(m_behind, "get_user_by_uuid", data, "X-Forwarded-For: 203.0.113.9", "X-Forwarded-For: 10.0.0.7")), Is.False, "last line 10.0.0.7: answered");
            Assert.That(Denied(await RawPostXmlRpc(m_behind, "get_user_by_uuid", data, "X-Forwarded-For: 10.0.0.7")), Is.False, "one raw line works the same as through the client");
            Assert.That(Denied(await RawPostXmlRpc(m_behind, "get_user_by_uuid", data, "X-Forwarded-For: 10.0.0.7", "X-Forwarded-For: unknown")), Is.True, "a last line that is junk is unknown, whatever came before");
        }

        [Test]
        public async Task TheClientsOwnLeftSideOfAnAppendedHeaderCannotHideItFromTheBanList()
        {
            // Review F1: 40 junk entries and 1,100 characters of padding written by the client, then the address the proxy appended.
            string junk = string.Join(", ", Enumerable.Repeat("unknown", 40));
            string padded = "10.0.0.7" + new string(' ', 1100);

            Assert.That(await LogIn(m_behind, Password, junk + ", " + Banned), Does.Contain("not permitted to log in"), "17 or more junk entries then the banned address the proxy saw");
            Assert.That(await LogIn(m_behind, Password, padded + ", " + Banned), Does.Contain("not permitted to log in"), "padding then the banned address");
            Assert.That(Denied(await GetUser(m_behind, junk + ", 10.0.0.7")), Is.False, "a trusted client the proxy saw is trusted whatever the client wrote before");
            Assert.That(Denied(await GetUser(m_behind, junk + ", 203.0.113.9")), Is.True, "and an untrusted one is not, whatever the client wrote before");
        }

        [Test]
        public async Task NoHeaderIsRefused_AProxyThatForwardsNothingTrustsNobody()
        {
            Assert.That(Denied(await GetUser(m_behind)), Is.True);
        }

        [TestCase("unknown")]
        [TestCase("_hidden")]
        [TestCase("localhost")]
        [TestCase("10.0.0.7, unknown")]
        [TestCase("10.0.0.7,")]
        [TestCase("")]
        [TestCase("127.0.0.1")]
        public async Task AMalformedOrEmptyOrProxyOnlyHeaderIsRefused(string header)
        {
            Assert.That(Denied(await GetUser(m_behind, header)), Is.True, "[" + header + "]");
        }

        [Test]
        public async Task AHeaderWhoseRightmostWindowIsJunkIsRefusedEvenWhenAnEntryBeforeItIsTrusted()
        {
            string junk16 = string.Join(", ", Enumerable.Repeat("unknown", 16));
            Assert.That(Denied(await GetUser(m_behind, "10.0.0.7, " + junk16)), Is.True, "16 junk entries at the right");
            Assert.That(Denied(await GetUser(m_behind, "10.0.0.7, " + new string('x', 2000))), Is.True, "one huge junk entry at the right");
            Assert.That(Denied(await GetUser(m_behind, string.Join(", ", Enumerable.Repeat("10.0.0.7", 16)))), Is.False, "16 entries are fine");
        }

        [Test]
        public async Task IPv6AndMappedAddressesAreUnderstood()
        {
            Assert.That(Denied(await GetUser(m_behind, "2001:db8::7")), Is.True, "an IPv6 client no list trusts");
            Assert.That(Denied(await GetUser(m_behind, "::ffff:10.0.0.7")), Is.False, "an IPv4-mapped address is the IPv4 one");
            Assert.That(Denied(await GetUser(m_behind, "[::ffff:10.0.0.7]:5555")), Is.False, "with a port, in brackets");
            Assert.That(Denied(await GetUser(m_behind, "10.0.0.7:5555")), Is.False, "an IPv4 entry with a port");
        }

        // ---- every trust-guarded handler goes through the same address ------------------------------------------------------------

        private static readonly string[] GuardedXmlRpcMethods =
        {
            // UserManager (9 of its 11; the other two are REST)
            "get_user_by_name", "get_user_by_uuid", "get_avatar_picker_avatar", "update_user_current_region", "logout_of_simulator", "get_agent_by_uuid",
            "update_user_profile", "get_user_preferences", "save_user_preferences",
            // UserServerAvatarAppearanceModule (8)
            "get_avatar_appearance", "get_bot_outfit", "update_avatar_appearance", "add_bot_outfit", "remove_bot_outfit", "get_bot_outfits_by_owner",
            "get_cached_baked_textures", "set_cached_baked_textures",
            // MessageServersConnector (7)
            "region_startup", "region_shutdown", "agent_location", "agent_leaving", "register_messageserver", "agent_change_region", "deregister_messageserver",
            // UserServerFriendsModule (4 of its 5; the other is REST)
            "add_new_user_friend", "remove_user_friend", "update_user_friend_perms", "get_user_friend_list",
        };

        [Test]
        public void TheGuardedXmlRpcMethodsAre28AndTheRestHandlersThree()
        {
            Assert.That(GuardedXmlRpcMethods.Length, Is.EqualTo(28));
            Assert.That(GuardedXmlRpcMethods.Distinct().Count(), Is.EqualTo(28));
        }

        [Test]
        public async Task EveryGuardedXmlRpcMethodRefusesAnUntrustedClientBehindTheProxyAndNoneRefusesATrustedOne()
        {
            List<string> failures = new List<string>();
            foreach (string method in GuardedXmlRpcMethods)
            {
                if (!Denied(await PostXmlRpc(m_behind, method, new Hashtable(), "203.0.113.9")))
                    failures.Add(method + " answered a caller that the trust list does not name");
                if (Denied(await PostXmlRpc(m_behind, method, new Hashtable(), "10.0.0.7")))
                    failures.Add(method + " refused a caller that the trust list names");
                if (!Denied(await PostXmlRpc(m_behind, method, new Hashtable())))
                    failures.Add(method + " answered a call that forwarded no header");
            }

            Assert.That(failures, Is.Empty);
        }

        [Test]
        public async Task TheThreeRestHandlersDecideByTheClientAddressToo()
        {
            string id = m_user.ToString();
            (HttpMethod Method, string Path, int Refusal)[] handlers =
            {
                (HttpMethod.Get, "/users/" + id, 403),
                (HttpMethod.Delete, "/usersessions/" + id, 403),
                (HttpMethod.Post, "/get_user_friend_list2/", 401),
            };

            foreach (var handler in handlers)
            {
                foreach (var (header, refused) in new[] { ("203.0.113.9", true), ("10.0.0.7", false), (null, true) })
                {
                    using (HttpRequestMessage request = new HttpRequestMessage(handler.Method, Url(m_behind).TrimEnd('/') + handler.Path))
                    {
                        if (handler.Method == HttpMethod.Post)
                            request.Content = new ByteArrayContent(Array.Empty<byte>());
                        if (header != null)
                            request.Headers.TryAddWithoutValidation("X-Forwarded-For", header);
                        using (HttpResponseMessage response = await m_http.SendAsync(request))
                        {
                            Assert.That((int)response.StatusCode == handler.Refusal, Is.EqualTo(refused), handler.Method + " " + handler.Path + " with header " + (header ?? "(none)"));
                        }
                    }
                }
            }
        }

        // ---- a header from a peer that is not a proxy -------------------------------------------------------------------------

        [Test]
        public void StartUpWarnsOnceOfARangeWiderThanSlash8_AndStillStarts()
        {
            string output = m_stranger.UserServer.Output();

            Assert.That(output, Does.Contain("trusted_proxies lists 198.0.0.0/7, a range wider than /8"));
            Assert.That(output, Does.Not.Contain("lists 192.0.2.1"), "a single address is not reported");
            Assert.That(m_behind.UserServer.Output(), Does.Not.Contain("a range wider than /8"), "127.0.0.1 alone is not");
        }

        [Test]
        public async Task AHeaderFromAPeerThatIsNotAProxyIsIgnored_SoItCannotLendATrustedAddress()
        {
            // The loopback peer is not in 192.0.2.1, and not in the trust list either: the claim of 10.0.0.7 is worth nothing.
            Assert.That(Denied(await GetUser(m_stranger, "10.0.0.7")), Is.True, "trusted_proxies lists another address");
            Assert.That(Denied(await GetUser(m_stranger)), Is.True);
            // With no proxies at all the header changes nothing either.
            Assert.That(Denied(await GetUser(m_none, "10.0.0.7")), Is.True, "no trusted_proxies");
            Assert.That(Denied(await GetUser(m_none)), Is.True);
        }

        [Test]
        public async Task WithNoTrustedProxiesTheHeaderChangesNothing_TheLoopbackPeerIsTrustedAsToday()
        {
            foreach (string[] header in new[] { Array.Empty<string>(), new[] { "203.0.113.9" }, new[] { "10.0.0.7" }, new[] { "garbage" } })
            {
                string reply = await GetUser(m_default, header);

                Assert.That(Denied(reply), Is.False, "header [" + string.Join("|", header) + "]: " + reply);
                Assert.That(reply, Does.Contain("god_level"));
            }
        }

        // ---- what the login does with the address ----------------------------------------------------------------------------------

        [Test]
        public async Task ABannedClientAddressRefusesTheLoginNotTheProxys()
        {
            string banned = await LogIn(m_behind, Password, Banned);
            string other = await LogIn(m_behind, Password, "203.0.113.51");

            Assert.That(banned, Does.Contain("not permitted to log in"), "the banned client, through the proxy");
            Assert.That(other, Does.Not.Contain("not permitted to log in"), "another client through the same proxy: " + other);
        }

        [Test]
        public async Task TheClientsAddressIsStoredWithTheSession()
        {
            await LogIn(m_behind, Password, "203.0.113.60");

            Assert.That(StoredAgentIp(m_user), Is.EqualTo("203.0.113.60"), "the client's address, not the proxy's");
        }

        [Test]
        public async Task AnIPv6ClientAddressIsStoredWhole()
        {
            await LogIn(m_behind, Password, "2001:db8:1:2:3:4:5:6");

            Assert.That(StoredAgentIp(m_user), Is.EqualTo("2001:db8:1:2:3:4:5:6"), "20 characters: the column held 16 before core upgrade 11");
        }

        [Test]
        public async Task AnIPv6ClientsLoginHistoryRowIsStoredWhole()
        {
            // Review F3: LoginHistory.session_ip was varchar(16) and UpdateLoginHistory writes the same address; the row was lost or cut.
            Guid user = await m_behind.CreateUser("Hist", "Ory" + Guid.NewGuid().ToString("N").Substring(0, 10), Password);
            string last = "";
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT lastname FROM users WHERE UUID = @id", connection))
                {
                    command.Parameters.AddWithValue("@id", user.ToString());
                    last = Convert.ToString(command.ExecuteScalar());
                }
            }

            await LogInAs(m_behind, "Hist", last, Password, "2001:db8:1:2:3:4:5:6");

            Assert.That(HistoryIps(user), Is.EqualTo(new[] { "2001:db8:1:2:3:4:5:6" }), "the history row holds the 20-character address whole");
        }

        [Test]
        public async Task TheThrottleCountsTheClientNotTheProxy()
        {
            string client = "203.0.113.70";
            string neighbour = "203.0.113.71";
            string last = "Throttle" + Guid.NewGuid().ToString("N").Substring(0, 8);

            // Three failures from one client (the address limit is 3): that client is then refused, even with the right password...
            for (int i = 0; i < 3; i++)
                await LogInAs(m_behind, "No", last, "wrong-" + i, client);
            string throttled = await LogIn(m_behind, Password, client);
            Assert.That(throttled, Does.Contain("Too many login attempts"), "the client that failed three times");

            // ...and another client of the same proxy is not: its login goes as far as the missing region.
            string other = await LogIn(m_behind, Password, neighbour);
            Assert.That(other, Does.Not.Contain("Too many login attempts"), "a neighbour behind the same proxy");
        }
    }
}
