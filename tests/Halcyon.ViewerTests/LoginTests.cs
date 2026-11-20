/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>Login, the region handshake, the event queue and logout: the first things every viewer does.</summary>
    [TestFixture]
    public class LoginTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        [Test]
        public async Task AViewerLogsInReceivesTheRegionHandshakeAndPollsTheEventQueue()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Assert.That(viewer.Client.Network.Connected, Is.True);
                Assert.That(viewer.Client.Network.CurrentSim.HandshakeComplete, Is.True);
                Assert.That(viewer.Client.Network.CurrentSim.Name, Is.EqualTo("Integration Test Region"));
                Assert.That(viewer.Client.Self.AgentID, Is.EqualTo(account.Id));

                // EventQueueGet: LibreMetaverse starts polling it when the seed capability has answered.
                await WaitFor(() => viewer.Client.Network.CurrentSim.Caps != null && viewer.Client.Network.CurrentSim.Caps.IsEventQueueRunning, "the event queue to run");
            }
        }

        [Test]
        public async Task TheLoginResponseCarriesWhatAViewerNeeds()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Hashtable response = viewer.LoginResponse;
                foreach (string key in new[] { "login", "agent_id", "session_id", "secure_session_id", "circuit_code", "sim_ip", "sim_port", "seed_capability", "inventory-root", "inventory-skeleton", "inventory-lib-root", "inventory-skel-lib" })
                    Assert.That(response.ContainsKey(key), Is.True, key + " is missing from the login response.\n" + viewer.RawLoginResponse);

                Assert.That(Guid.Parse((string)response["agent_id"]), Is.EqualTo(account.Id.Guid));
                Assert.That(viewer.SeedCapability.AbsolutePath, Does.StartWith("/CAPS/"));
                Assert.That(viewer.RawLoginResponse, Does.Contain("<methodResponse>"));
            }
        }

        [Test]
        public async Task LoggingOutLetsTheSameAccountLogInAgain()
        {
            ViewerAccount account = await World.CreateAccount();

            await using (ViewerSession first = await ViewerSession.LogIn(World, account))
                Assert.That(first.Client.Network.Connected, Is.True);

            // A login while the first is still registered is refused as "already logged in"; the logout has to have cleared it.
            await WaitFor(() => true, "nothing");
            await using (ViewerSession second = await ViewerSession.LogIn(World, account))
                Assert.That(second.Client.Network.Connected, Is.True, World.Logs());
        }

        [Test]
        public async Task AWrongPasswordIsRefused()
        {
            ViewerAccount account = await World.CreateAccount();
            string raw = await ViewerSession.RawLogin(World, new ViewerAccount(account.First, account.Last, "not the password", account.Id));

            Assert.That(raw, Does.Contain("<name>login</name>").And.Contain("false"), raw);
        }

        [Test]
        public async Task AnAccountMadeOnTheConsoleIsStoredAsArgon2idAndLogsInWithTheViewersForm()
        {
            // The harness makes accounts the way an operator does (`create user` on the user server); ADR 0021 stores them as
            // Argon2id, and ViewerSession logs in with "$1$" and the MD5 of the password, as a stock viewer does.
            ViewerAccount account = await World.CreateAccount();
            string[] before = ReadPasswordColumns(account);

            Assert.That(before[1], Does.StartWith("$argon2id$v=19$"));
            Assert.That(before[0], Has.Length.EqualTo(32), "the placeholder");
            Assert.That(before[2], Is.EqualTo(before[0]), "the marker");
            Assert.That(before[3], Is.EqualTo("1"));

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
                Assert.That(viewer.Client.Network.Connected, Is.True);

            Assert.That(ReadPasswordColumns(account), Is.EqualTo(before), "an Argon2id login writes nothing");

            // The operator's view of the migration: this account is counted among those with Argon2id.
            // The user server's output already holds a line of this form before anyone asks: at debug level it logs "[STARTUP]: Passwords: 0 accounts: 0 with Argon2id, ..." when it starts,
            // while the database is still empty (the harness runs it at debug level). The test used to wait for "any such line" and read "the last one", so it read that start-up
            // line, which says 0, unless something had left accounts in the database before the server started (then it passed on a line that was not the answer to its command).
            // So it counts the lines there are before it asks, waits for one more, and reads that one. The console command reads the database directly (it does not use the 5-second
            // cache of GET /v1/users/password-stats), so the account made above is in the count at once and nothing needs to wait for a cache window.
            Regex answer = new Regex(@"(\d+) accounts: (\d+) with Argon2id, (\d+) with only the legacy hash");
            int answered = answer.Matches(World.UserServer.Output()).Count;
            World.UserServer.WriteLine("show password-stats");
            await WaitFor(() => answer.Matches(World.UserServer.Output()).Count > answered, "show password-stats to answer");
            MatchCollection answers = answer.Matches(World.UserServer.Output());
            Assert.That(int.Parse(answers[answered].Groups[2].Value), Is.GreaterThanOrEqualTo(1), World.UserServer.OutputTail());
        }

        private static string[] ReadPasswordColumns(ViewerAccount account)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(
                    "SELECT passwordHash, passwordHash2, passwordMarker, passwordScheme FROM users WHERE UUID = @id", connection))
                {
                    command.Parameters.AddWithValue("@id", account.Id.ToString());
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        Assert.That(reader.Read(), Is.True);
                        return new[] { reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3).ToString() };
                    }
                }
            }
        }

        internal static async Task WaitFor(Func<bool> condition, string what, int seconds = 30)
        {
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                    Assert.Fail("Timed out waiting for " + what + ".\n" + ViewerWorld.Current.Logs());
                await Task.Delay(100);
            }
        }
    }
}
