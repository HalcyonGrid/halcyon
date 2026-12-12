using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The admin API's login with two-factor login on (ADR 0051 decisions 12.9 and 14, brief 123 item C5 stage 2): after the password has passed, <c>POST /v1/auth/login</c> asks for <c>code</c>; missing or wrong it is <c>401</c>
    /// <c>second_factor_required</c> and no token is made; a recovery code works; a remembered computer's <c>mfa_hash</c> does not count here; an account without a second factor is unchanged and a <c>code</c> it sends is ignored.
    /// A code is checked only for a login that would otherwise succeed (a wrong password, or an account without <c>auth:login</c>, answers as before and spends nothing), through the same limits as the viewer's login: a locked second
    /// factor is <c>429</c> with <c>Retry-After</c>, one that cannot be read is <c>503</c>.
    /// </summary>
    [TestFixture]
    public sealed class AdminLoginTwoFactorTests
    {
        private static readonly byte[] SecretKey = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

        private sealed class Rig : IDisposable
        {
            public readonly AuthFixture Auth = new AuthFixture();
            public readonly MemoryTwoFactorStore Store = new MemoryTwoFactorStore { Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            public readonly AccountTwoFactor Service;
            public readonly byte[] Key;
            public readonly string[] Recovery;

            public Rig(AccountTwoFactor service = null)
            {
                Service = service ?? new AccountTwoFactor(Store, new TwoFactorKeys(SecretKey), new MemoryThrottleCounters(), 30, TimeProvider.System);
                Auth.Login.TwoFactor = Service;
                Service.Begin(Auth.Admin.ID.Guid, out string secret);
                Totp.TryDecodeBase32(secret, out Key);
                Service.Confirm(Auth.Admin.ID.Guid, Totp.Code(Key, Store.Now - 30), IPAddress.Loopback, out Recovery);
            }

            public string Code() => Totp.Code(Key, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            public async Task<(HttpStatusCode Status, JsonElement Body, string Text, HttpResponseMessage Response)> Login(string password, object code = null, object extra = null, string name = "Grid Owner")
            {
                object body = code == null && extra == null ? new { name, password } : extra ?? new { name, password, code };
                HttpResponseMessage response = await Auth.Http.PostAsJsonAsync("/v1/auth/login", body);
                string text = await response.Content.ReadAsStringAsync();
                return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), text, response);
            }

            public void Dispose() => Auth.Dispose();
        }

        [Test]
        public async Task ARightPasswordWithNoCodeIs401SecondFactorRequiredAndNoTokenIsMade()
        {
            using Rig r = new Rig();

            (HttpStatusCode status, JsonElement body, string text, _) = await r.Login(AuthFixture.Password);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("second_factor_required"));
            Assert.That(r.Auth.Store.LastCreated, Is.Null, "no token was made");
            Assert.That(text, Does.Not.Contain("token\""));
        }

        [Test]
        public async Task AWrongCodeIsTheSame401AndCounted()
        {
            using Rig r = new Rig();

            (HttpStatusCode status, JsonElement body, _, _) = await r.Login(AuthFixture.Password, "000000");

            Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("second_factor_required"));
            Assert.That(r.Auth.Store.LastCreated, Is.Null);
        }

        [Test]
        public async Task ARightCodeLogsInOnceAndTheSameCodeAgainIsRefused()
        {
            using Rig r = new Rig();
            string code = r.Code();

            (HttpStatusCode first, JsonElement body, _, _) = await r.Login(AuthFixture.Password, code);
            (HttpStatusCode again, JsonElement refusal, _, _) = await r.Login(AuthFixture.Password, code);

            Assert.That(first, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("token").GetString(), Is.Not.Empty);
            Assert.That(again, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(refusal.GetProperty("error").GetString(), Is.EqualTo("second_factor_required"), "a step is accepted once");
        }

        [Test]
        public async Task ACodeTypedWithSpacesIsRead()
        {
            using Rig r = new Rig();
            string code = r.Code();

            (HttpStatusCode status, _, _, _) = await r.Login(AuthFixture.Password, code.Substring(0, 3) + " " + code.Substring(3));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task ARecoveryCodeWorksOnceAndTheAnswerIsTheSameTokenAnswer()
        {
            using Rig r = new Rig();

            (HttpStatusCode status, JsonElement body, _, _) = await r.Login(AuthFixture.Password, r.Recovery[0]);
            (HttpStatusCode again, _, _, _) = await r.Login(AuthFixture.Password, r.Recovery[0]);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("token").GetString(), Is.Not.Empty);
            Assert.That(again, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(r.Service.Status(r.Auth.Admin.ID.Guid).RecoveryCodesLeft, Is.EqualTo(9));
        }

        [Test]
        public async Task ARememberedComputersHashDoesNotCountHere()
        {
            using Rig r = new Rig();
            string device = r.Service.RememberComputer(r.Auth.Admin.ID.Guid, "aabbccddeeff00112233445566778899", "Firestorm");

            // As a code it is no code; as a member of its own the API does not know it (the body is strict: no member it does not read is let through).
            (HttpStatusCode asCode, _, _, _) = await r.Login(AuthFixture.Password, device);
            (HttpStatusCode asMember, _, _, _) = await r.Login(AuthFixture.Password, extra: new { name = "Grid Owner", password = AuthFixture.Password, mfa_hash = device });

            Assert.That(asCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(asMember, Is.Not.EqualTo(HttpStatusCode.OK));
            Assert.That(r.Auth.Store.LastCreated, Is.Null);
        }

        [Test]
        public async Task AWrongPasswordIsTheOrdinaryRefusalWhateverTheCodeAndNoCodeIsSpent()
        {
            using Rig r = new Rig();
            string code = r.Code();

            (HttpStatusCode status, JsonElement body, _, _) = await r.Login("not the password", code);
            (HttpStatusCode right, _, _, _) = await r.Login(AuthFixture.Password, code);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("invalid_credentials"), "nothing said of a second factor to someone who does not know the password");
            Assert.That(right, Is.EqualTo(HttpStatusCode.OK), "the code was not spent by the wrong password");
        }

        [Test]
        public async Task AnAccountWithoutAuthLoginIsTheOrdinaryRefusalNotAHintOfASecondFactor()
        {
            using Rig r = new Rig();
            r.Auth.Accounts.Remove(r.Auth.Admin, Scopes.AuthLogin);

            (HttpStatusCode status, JsonElement body, _, _) = await r.Login(AuthFixture.Password);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("invalid_credentials"));
        }

        [Test]
        public async Task AnAccountWithNoSecondFactorLogsInAsBeforeAndACodeItSendsIsIgnored()
        {
            using Rig r = new Rig();
            UserProfileDataHolder other = UserProfileDataHolder.Make(r.Auth);

            (HttpStatusCode plain, _, _, _) = await r.Login(AuthFixture.Password, name: other.Name);
            (HttpStatusCode withCode, _, _, _) = await r.Login(AuthFixture.Password, "123456", name: other.Name);

            Assert.That(plain, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(withCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task AGridWithTheSwitchOffLogsInAsBefore()
        {
            using AuthFixture auth = new AuthFixture();

            using HttpResponseMessage response = await auth.Http.PostAsJsonAsync("/v1/auth/login", new { name = "Grid Owner", password = AuthFixture.Password, code = "123456" });

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task TheSixthWrongCodeFromOneAddressIs429WithRetryAfter()
        {
            using Rig r = new Rig();
            for (int i = 0; i < 5; i++)
                await r.Login(AuthFixture.Password, "00000" + i);

            (HttpStatusCode status, JsonElement body, _, HttpResponseMessage response) = await r.Login(AuthFixture.Password, r.Code());

            Assert.That(status, Is.EqualTo((HttpStatusCode)429));
            Assert.That(response.Headers.RetryAfter, Is.Not.Null);
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("too_many_requests"));
        }

        [Test]
        public async Task ACopyWithTheSwitchOffIs503ForAnAccountThatAnotherCopyConfirmedAndNeverALogin()
        {
            using Rig r = new Rig();
            r.Auth.Login.TwoFactor = null;
            r.Auth.Login.SwitchOffWatch = new TwoFactorSwitchWatch(r.Store, TimeProvider.System);

            (HttpStatusCode status, JsonElement body, _, _) = await r.Login(AuthFixture.Password, r.Code());

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("unavailable"));
            Assert.That(r.Auth.Store.LastCreated, Is.Null);
        }

        [Test]
        public async Task ASecondFactorTheKeyFileCannotReadIs503AndNeverALogin()
        {
            using Rig r = new Rig();
            r.Auth.Login.TwoFactor = new AccountTwoFactor(r.Store, new TwoFactorKeys(Enumerable.Range(101, 32).Select(i => (byte)i).ToArray()), new MemoryThrottleCounters(), 30, TimeProvider.System);

            (HttpStatusCode status, JsonElement body, string text, _) = await r.Login(AuthFixture.Password, "123456");

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("unavailable"));
            Assert.That(r.Auth.Store.LastCreated, Is.Null);
            Assert.That(text, Does.Not.Contain("key"), "said nothing of the key");
        }

        [Test]
        public async Task ADatabaseThatCannotBeReadIs503NeverNoSecondFactor()
        {
            using Rig r = new Rig();
            r.Store.Fails = new InvalidOperationException("Server=db;Password=hunter2");

            (HttpStatusCode status, _, string text, _) = await r.Login(AuthFixture.Password, "123456");

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(text, Does.Not.Contain("hunter2"));
            Assert.That(r.Auth.Store.LastCreated, Is.Null);
        }

        [Test]
        public async Task NoCodeAppearsInTheLogOrTheAnswer()
        {
            using Rig r = new Rig();
            string right = r.Code();
            using LogCapture log = new LogCapture();

            (_, _, string wrong, _) = await r.Login(AuthFixture.Password, "654321");
            (_, _, string good, _) = await r.Login(AuthFixture.Password, right);
            (_, _, string recovery, _) = await r.Login(AuthFixture.Password, r.Recovery[2]);

            string all = String.Join("\n", log.Lines) + wrong + good + recovery;
            foreach (string secret in new[] { "654321", right, r.Recovery[2], r.Recovery[2].Replace("-", ""), Totp.Base32(r.Key) })
                Assert.That(all, Does.Not.Contain(secret));
        }

        /// <summary>A second account with no second factor, granted what the administrator holds.</summary>
        private sealed class UserProfileDataHolder
        {
            public string Name;

            public static UserProfileDataHolder Make(AuthFixture auth)
            {
                LibreMetaverse.UUID unused = LibreMetaverse.UUID.Zero;
                Halcyon.Framework.UserProfileData profile = auth.Accounts.Add("Plain", "Person", AuthFixture.Password, 0);
                auth.Accounts.Grant(profile, Scopes.AccountGrantable);
                return new UserProfileDataHolder { Name = "Plain Person" };
            }
        }
    }
}
