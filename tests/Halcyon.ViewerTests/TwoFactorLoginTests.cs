using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The second factor of a viewer's login against a real user server (ADR 0051 decisions 12 and 13, brief 123 item C5 stage 2): a right password for an account with a second factor is answered with the challenge
    /// (<c>login</c> false, <c>reason</c> <c>mfa_challenge</c>, <c>message_id</c> <c>LoginFailedAuthenticationMFARequired</c>); the viewer's second try sends the code in <c>token</c> and logs in, and the answer carries
    /// <c>mfa_hash</c>; the next login sends that value in <c>mfa_hash</c> with no code and logs in without a new one; a wrong code is the challenge again. As in <see cref="TermsLoginTests"/> the calls are raw
    /// <c>login_to_simulator</c> calls to a second copy of the user server that has the setting (the shared copy of the world has two-factor off, as 10.0 had it). The account's second factor is turned on through the
    /// account service class over the same database and key, and turned off again after the test: a user server that starts with the switch off and a confirmed row refuses to start, so no row may be left behind for another test.
    /// </summary>
    [TestFixture]
    public class TwoFactorLoginTests
    {
        private const string KeyHex = "7f3a9c1e5b2d48a06f1c3e5d7b9a2c4e8f0a1b3c5d7e9f102a3b4c5d6e7f8091";
        private const string Mac = "aa:bb:cc:dd:ee:01";

        private static readonly byte[] Key = Convert.FromHexString(KeyHex);

        private readonly List<Guid> m_turnedOn = new List<Guid>();
        private AccountTwoFactor m_service;

        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        /// <summary>
        /// Before the fixture's first test, and again before each one: removes every second factor the database holds (the three tables' rows), whoever turned it on. A test that was killed, or a fixture that failed before
        /// <see cref="TearDown"/>, would otherwise leave a confirmed row, and a user server that starts with the switch off refuses to start with one (by design): the next copy would fail to start and the failure
        /// would look like a fault of the harness.
        /// </summary>
        [OneTimeSetUp]
        public void RemoveLeftoverSecondFactors()
        {
            using (MySqlConnector.MySqlConnection connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                foreach (string table in new[] { "account_remembered_computers", "account_recovery_codes", "account_two_factor" })
                {
                    using (MySqlConnector.MySqlCommand command = new MySqlConnector.MySqlCommand("DELETE FROM " + table, connection))
                        command.ExecuteNonQuery();
                }
            }
        }

        [SetUp]
        public void SetUp()
        {
            RemoveLeftoverSecondFactors();
            m_service = new AccountTwoFactor(new AccountTwoFactorStore(HalcyonDatabase.CoreConnectionString), new TwoFactorKeys(Key), new MemoryThrottleCounters(), 30, TimeProvider.System);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (Guid user in m_turnedOn)
                m_service.TurnOff(user);
            m_turnedOn.Clear();
        }

        private static Hashtable Answer(string raw)
        {
            XmlRpcResponse answer = XmlRpcWire.DeserializeResponse(raw);
            Assert.That(answer.IsFault, Is.False, raw);
            return (Hashtable)answer.Value;
        }

        private static Task<string> Login(string uri, ViewerAccount account, string token = "", string mfaHash = "", string mac = Mac)
        {
            return ViewerSession.RawLogin(World, account, extraFields: new Dictionary<string, object> { ["token"] = token, ["mfa_hash"] = mfaHash, ["mac"] = mac }, loginUri: uri);
        }

        /// <summary>Turns the account's second factor on and returns the key of its codes and its recovery codes.</summary>
        private (byte[] Key, string[] Recovery) TurnOn(ViewerAccount account)
        {
            Assert.That(m_service.Begin(account.Id.Guid, out string secret), Is.EqualTo(BeginOutcome.Begun));
            Assert.That(Totp.TryDecodeBase32(secret, out byte[] key), Is.True);
            Assert.That(m_service.Confirm(account.Id.Guid, Totp.Code(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds()), IPAddress.Loopback, out string[] recovery), Is.EqualTo(ConfirmOutcome.Confirmed));
            m_turnedOn.Add(account.Id.Guid);
            return (key, recovery);
        }

        /// <summary>A code the account has not used: the confirmation took this step's, so this is the next step's (the window accepts one either side).</summary>
        private static string NextCode(byte[] key)
        {
            return Totp.Code(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Totp.PeriodSeconds);
        }

        private static Task<string> Server()
        {
            return World.StartOtherUserServer(new Dictionary<string, string>
            {
                ["HALCYON__TWOFACTOR__ENABLED"] = "true",
                ["HALCYON__TWOFACTOR__SECRET_KEY"] = KeyHex,
            });
        }

        [Test]
        public async Task TheChallengeTheCodeTheRememberedComputerAndTheNextLoginWithoutACode()
        {
            string uri = await Server();
            ViewerAccount account = await World.CreateAccount();
            (byte[] key, string[] _) = TurnOn(account);

            // A right password and no code: the challenge, and no one is logged in.
            string challenge = await Login(uri, account);
            Hashtable asked = Answer(challenge);
            Assert.That(asked["login"], Is.EqualTo("false"), challenge);
            Assert.That(asked["reason"], Is.EqualTo("mfa_challenge"), challenge);
            Assert.That(asked["message_id"], Is.EqualTo("LoginFailedAuthenticationMFARequired"), challenge);
            Assert.That(asked.ContainsKey("session_id"), Is.False, "a challenge makes no session");

            // A wrong code is the challenge again.
            string wrong = await Login(uri, account, token: "000000");
            Assert.That(Answer(wrong)["reason"], Is.EqualTo("mfa_challenge"), wrong);

            // The code: logged in, and the answer carries the value that remembers this computer.
            string code = NextCode(key);
            string accepted = await Login(uri, account, token: code);
            Hashtable success = Answer(accepted);
            Assert.That(success["login"], Is.EqualTo("true"), accepted);
            string remembered = (string)success["mfa_hash"];
            Assert.That(remembered, Does.Match("^[0-9a-f]{64}$"), accepted);

            // The same code again is not accepted (a step is used once).
            string replay = await Login(uri, account, token: code);
            Assert.That(Answer(replay)["reason"], Is.EqualTo("mfa_challenge"), replay);

            // The next login sends the value and no code: logged in, and no new value is issued.
            string again = await Login(uri, account, mfaHash: remembered);
            Hashtable second = Answer(again);
            Assert.That(second["login"], Is.EqualTo("true"), again);
            Assert.That(second.ContainsKey("mfa_hash"), Is.False, again);

            // From another computer (another machine value) the same value is only a challenge.
            string elsewhere = await Login(uri, account, mfaHash: remembered, mac: "aa:bb:cc:dd:ee:02");
            Assert.That(Answer(elsewhere)["reason"], Is.EqualTo("mfa_challenge"), elsewhere);
        }

        [Test]
        public async Task ARecoveryCodeLogsInOnceAndRemembersNoComputer()
        {
            string uri = await Server();
            ViewerAccount account = await World.CreateAccount();
            (byte[] _, string[] recovery) = TurnOn(account);

            string accepted = await Login(uri, account, token: recovery[0]);
            Hashtable success = Answer(accepted);
            Assert.That(success["login"], Is.EqualTo("true"), accepted);
            Assert.That(success.ContainsKey("mfa_hash"), Is.False, "a recovery code remembers no computer");

            string used = await Login(uri, account, token: recovery[0]);
            Assert.That(Answer(used)["reason"], Is.EqualTo("mfa_challenge"), "a recovery code is used up: " + used);
        }

        [Test]
        public async Task AnAccountWithoutASecondFactorIgnoresATokenAndAnMfaHash()
        {
            string uri = await Server();
            ViewerAccount account = await World.CreateAccount();

            string raw = await Login(uri, account, token: "123456", mfaHash: new string('a', 64));

            Hashtable success = Answer(raw);
            Assert.That(success["login"], Is.EqualTo("true"), raw);
            Assert.That(success.ContainsKey("mfa_hash"), Is.False, raw);
        }

        [Test]
        public async Task TheLogHoldsNoCodeAndNoDeviceValue()
        {
            string uri = await Server();
            ViewerAccount account = await World.CreateAccount();
            (byte[] key, string[] recovery) = TurnOn(account);
            string code = NextCode(key);

            string accepted = await Login(uri, account, token: code);
            string remembered = (string)Answer(accepted)["mfa_hash"];
            await Login(uri, account, token: recovery[1]);

            string logs = World.Logs();
            Assert.That(logs, Does.Not.Contain(remembered));
            Assert.That(logs, Does.Not.Contain(recovery[1]));
            Assert.That(logs, Does.Not.Contain(code));
        }
    }
}
