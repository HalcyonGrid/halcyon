using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Grid;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The operator's routes of two-factor login (ADR 0051 decisions 12.8 and 14, brief 123 item C5 stage 1): <c>GET /v1/users/{id}/two-factor</c> (<c>users:read</c>) shows whether it is on and the counts, never a secret;
    /// <c>DELETE /v1/users/{id}/two-factor</c> (<c>users:write</c>, and every scope the account holds) removes the key, the recovery codes and the remembered computers and ends the account's browser sessions and admin tokens;
    /// <c>DELETE /v1/users/{id}/remembered-computers</c> forgets the computers only.
    /// </summary>
    [TestFixture]
    public sealed class TwoFactorRouteTests
    {
        private static readonly Guid Alice = Guid.Parse("6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c");
        private static readonly Guid Bob = Guid.Parse("0a1b2c3d-4e5f-4a6b-8c7d-8e9f0a1b2c3d");
        private static readonly byte[] SecretKey = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

        private sealed class EndedSessions : IWebSessionEnder
        {
            public readonly List<UUID> Accounts = new List<UUID>();

            public void EndLoginSession(UUID account, UUID loginSession) { }

            public int EndAccount(UUID account)
            {
                Accounts.Add(account);
                return 2;
            }
        }

        private sealed class Revoked : IPrincipalInvalidator
        {
            public readonly List<UUID> Accounts = new List<UUID>();

            public RevocationOutcome InvalidateUser(UUID userId, string reason)
            {
                Accounts.Add(userId);
                return RevocationOutcome.Applied;
            }
        }

        private sealed class Fixture : IDisposable
        {
            public readonly AuthFixture Auth;
            public readonly MemoryTwoFactorStore Store = new MemoryTwoFactorStore { Now = 1800000000 };
            public readonly AccountTwoFactor Service;
            public readonly EndedSessions Sessions = new EndedSessions();
            public readonly Revoked Tokens = new Revoked();
            public readonly List<Guid> LoggedOff = new List<Guid>();
            public Exception LogOffFails;
            public readonly byte[] AliceKey;
            private readonly IWebSessionEnder m_sessionsBefore = WebSessionEnding.Current;
            private readonly IPrincipalInvalidator m_tokensBefore = PrincipalInvalidation.Current;
            public Exception Fails;
            public readonly Dictionary<Guid, string[]> Holds = new Dictionary<Guid, string[]>
            {
                [Alice] = new[] { "users:write", "access:write" },
                [Bob] = Array.Empty<string>(),
            };

            public Fixture()
            {
                Service = new AccountTwoFactor(Store, new TwoFactorKeys(SecretKey), new MemoryThrottleCounters(), 30, TimeProvider.System);
                Store.Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                Service.Begin(Alice, out string secret);
                Totp.TryDecodeBase32(secret, out AliceKey);
                Service.Confirm(Alice, Totp.Code(AliceKey, Store.Now - 30), System.Net.IPAddress.Loopback, out _);
                Service.RememberComputer(Alice, "aabbccddeeff00112233445566778899", "Firestorm 7.2.5");
                Service.RememberComputer(Alice, "00112233445566778899aabbccddeeff", "Firestorm 7.3.0");
                WebSessionEnding.Current = Sessions;
                PrincipalInvalidation.Current = Tokens;
                AdminApiRouteGroup group = new AdminApiRouteGroup("users", g => TwoFactorRoutes.Map(g, new TwoFactorControl
                {
                    Read = user =>
                    {
                        Fail();
                        return Holds.ContainsKey(user) ? TwoFactorRoutes.ModelOf(Service.Status(user)) : null;
                    },
                    Lacking = (user, held) => Holds.TryGetValue(user, out string[] scopes) ? AdminScopes.EscalationByTakingOver(held, scopes) : null,
                    Reset = user =>
                    {
                        Fail();
                        return Service.TurnOff(user);
                    },
                    ForgetComputers = user =>
                    {
                        Fail();
                        return Service.ForgetComputers(user);
                    },
                    LogOff = user =>
                    {
                        if (LogOffFails != null)
                            throw LogOffFails;
                        LoggedOff.Add(user);
                        return true;
                    },
                }));
                Auth = new AuthFixture(null, moreGroups: new[] { group });
            }

            private void Fail()
            {
                if (Fails != null)
                    throw Fails;
            }

            public async Task<string> Token(params string[] scopes)
            {
                string admin = await Auth.TokenFor("Grid Owner");
                using HttpResponseMessage made = await Auth.Send(HttpMethod.Post, "/v1/tokens", admin, new { label = "test", scopes });
                Assert.That(made.StatusCode, Is.EqualTo(HttpStatusCode.Created), await made.Content.ReadAsStringAsync());
                return JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetString();
            }

            public async Task<(HttpStatusCode Status, JsonElement Body, string Text)> Send(HttpMethod method, string path, string token)
            {
                using HttpRequestMessage request = AuthFixture.With(method, path, token, null);
                using HttpResponseMessage response = await Auth.Http.SendAsync(request);
                string text = await response.Content.ReadAsStringAsync();
                return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), text);
            }

            public void Dispose()
            {
                WebSessionEnding.Current = m_sessionsBefore;
                PrincipalInvalidation.Current = m_tokensBefore;
                Auth.Dispose();
            }
        }

        // GET

        [Test]
        public async Task ReadingShowsWhetherItIsOnAndTheCountsAndNoSecret()
        {
            using Fixture f = new Fixture();

            (HttpStatusCode status, JsonElement body, string text) = await f.Send(HttpMethod.Get, "/v1/users/" + Alice + "/two-factor", await f.Token("users:read"));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("state").GetString(), Is.EqualTo("on"));
            Assert.That(body.GetProperty("recoveryCodesLeft").GetInt32(), Is.EqualTo(10));
            Assert.That(body.GetProperty("rememberedComputers").GetInt32(), Is.EqualTo(2));
            Assert.That(body.GetProperty("confirmed").GetDateTimeOffset(), Is.GreaterThan(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
            Assert.That(body.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "state", "confirmed", "recoveryCodesLeft", "rememberedComputers", "lockedUntil" }), "nothing else: no secret, key, nonce, hash or code");
            Assert.That(text.ToLowerInvariant(), Does.Not.Contain("secret").And.Not.Contain("cipher").And.Not.Contain("nonce").And.Not.Contain("hash").And.Not.Contain(Totp.Base32(f.AliceKey).ToLowerInvariant()));
        }

        [Test]
        public async Task AnAccountWithNoSecondFactorReadsAsOff()
        {
            using Fixture f = new Fixture();

            (HttpStatusCode status, JsonElement body, _) = await f.Send(HttpMethod.Get, "/v1/users/" + Bob + "/two-factor", await f.Token("users:read"));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("state").GetString(), Is.EqualTo("off"));
            Assert.That(body.GetProperty("confirmed").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(body.GetProperty("lockedUntil").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        [Test]
        public async Task AnAccountThatIsNotThereIs404AndABadIdIs400()
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("users:read");

            (HttpStatusCode missing, JsonElement body, _) = await f.Send(HttpMethod.Get, "/v1/users/" + Guid.NewGuid() + "/two-factor", reader);
            (HttpStatusCode bad, _, _) = await f.Send(HttpMethod.Get, "/v1/users/not-a-guid/two-factor", reader);

            Assert.That(missing, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("user_not_found"));
            Assert.That(bad, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task ReadingNeedsUsersReadAndNothingElseDoes()
        {
            using Fixture f = new Fixture();
            string path = "/v1/users/" + Alice + "/two-factor";
            string allButOne = await f.Token(AdminScopes.Grantable.Where(s => s != "users:read").ToArray());

            Assert.That((await f.Send(HttpMethod.Get, path, null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await f.Send(HttpMethod.Get, path, allButOne)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Send(HttpMethod.Get, path, await f.Token("users:read"))).Status, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task AStoreThatFailsIs503WithNothingOfTheFailure()
        {
            using Fixture f = new Fixture();
            f.Fails = new InvalidOperationException("Server=db;Password=hunter2");

            (HttpStatusCode status, _, string text) = await f.Send(HttpMethod.Get, "/v1/users/" + Alice + "/two-factor", await f.Token("users:read"));

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(text, Does.Not.Contain("hunter2"));
        }

        // DELETE two-factor

        [Test]
        public async Task TheResetRemovesTheKeyTheCodesAndTheComputersAndEndsTheSessionsAndTokens()
        {
            using Fixture f = new Fixture();
            string everything = await f.Token(AdminScopes.Grantable.ToArray());

            (HttpStatusCode status, JsonElement body, _) = await f.Send(HttpMethod.Delete, "/v1/users/" + Alice + "/two-factor", everything);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("removed").GetBoolean(), Is.True);
            Assert.That(body.GetProperty("sessionsEnded").GetInt32(), Is.EqualTo(2));
            Assert.That(body.GetProperty("revocation").GetString(), Is.EqualTo("applied"));
            Assert.That(f.Store.Get(Alice), Is.Null);
            Assert.That(f.Store.UnusedRecoveryCodes(Alice), Is.EqualTo(0));
            Assert.That(f.Service.Computers(Alice), Is.Empty);
            Assert.That(f.Sessions.Accounts, Is.EqualTo(new[] { new UUID(Alice) }));
            Assert.That(f.Tokens.Accounts, Is.EqualTo(new[] { new UUID(Alice) }));
        }

        [Test]
        public async Task TheResetAlsoLogsTheAccountOffTheGridAndTellsTheOperatorToSetANewPasswordFirst()
        {
            using Fixture f = new Fixture();

            (HttpStatusCode status, JsonElement body, _) = await f.Send(HttpMethod.Delete, "/v1/users/" + Alice + "/two-factor", await f.Token(AdminScopes.Grantable.ToArray()));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(f.LoggedOff, Is.EqualTo(new[] { Alice }), "an attacker's logged-in viewer session does not outlive the reset");
            string note = body.GetProperty("note").GetString();
            Assert.That(note, Does.Contain("new password").And.Contain("before"), "set a new password first, then reset: after it the password alone logs in");
        }

        [Test]
        public async Task ALogOffThatFailsDoesNotUndoTheReset()
        {
            using Fixture f = new Fixture();
            f.LogOffFails = new InvalidOperationException("Server=db;Password=hunter2");

            (HttpStatusCode status, JsonElement body, string text) = await f.Send(HttpMethod.Delete, "/v1/users/" + Alice + "/two-factor", await f.Token(AdminScopes.Grantable.ToArray()));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("removed").GetBoolean(), Is.True);
            Assert.That(f.Store.Get(Alice), Is.Null);
            Assert.That(text, Does.Not.Contain("hunter2"));
        }

        [Test]
        public async Task ResettingAnAccountWithNoSecondFactorLogsNoOneOff()
        {
            using Fixture f = new Fixture();

            (_, JsonElement body, _) = await f.Send(HttpMethod.Delete, "/v1/users/" + Bob + "/two-factor", await f.Token("users:write"));

            Assert.That(body.GetProperty("removed").GetBoolean(), Is.False);
            Assert.That(f.LoggedOff, Is.Empty);
        }

        [Test]
        public async Task TheResetNeedsUsersWriteAndEveryScopeTheAccountHoldsAndRefusesChangingNothing()
        {
            using Fixture f = new Fixture();
            string path = "/v1/users/" + Alice + "/two-factor";
            string readerOnly = await f.Token("users:read");
            string writerNotHoldingWhatAliceHolds = await f.Token("users:write");

            Assert.That((await f.Send(HttpMethod.Delete, path, null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await f.Send(HttpMethod.Delete, path, readerOnly)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            (HttpStatusCode status, JsonElement body, string text) = await f.Send(HttpMethod.Delete, path, writerNotHoldingWhatAliceHolds);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("forbidden"));
            Assert.That(text, Does.Not.Contain("access:write"), "the answer names none of the scopes the account holds");
            Assert.That(f.Store.Get(Alice), Is.Not.Null, "nothing changed");
            Assert.That(f.Sessions.Accounts, Is.Empty);
            Assert.That(f.Tokens.Accounts, Is.Empty);
        }

        [Test]
        public async Task AnAccountThatHoldsNothingIsAnyUsersWritersToReset()
        {
            using Fixture f = new Fixture();
            f.Service.Begin(Bob, out string secret);
            Totp.TryDecodeBase32(secret, out byte[] key);
            f.Service.Confirm(Bob, Totp.Code(key, f.Store.Now - 30), System.Net.IPAddress.Loopback, out _);

            (HttpStatusCode status, JsonElement body, _) = await f.Send(HttpMethod.Delete, "/v1/users/" + Bob + "/two-factor", await f.Token("users:write"));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("removed").GetBoolean(), Is.True);
        }

        [Test]
        public async Task ResettingAnAccountWithNoSecondFactorIsOkRemovesNothingAndEndsNothing()
        {
            using Fixture f = new Fixture();

            (HttpStatusCode status, JsonElement body, _) = await f.Send(HttpMethod.Delete, "/v1/users/" + Bob + "/two-factor", await f.Token("users:write"));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("removed").GetBoolean(), Is.False);
            Assert.That(body.GetProperty("sessionsEnded").GetInt32(), Is.EqualTo(0));
            Assert.That(f.Sessions.Accounts, Is.Empty);
            Assert.That(f.Tokens.Accounts, Is.Empty);
        }

        [Test]
        public async Task ResettingAnAccountThatIsNotThereIs404AndABadIdIs400()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("users:write");

            Assert.That((await f.Send(HttpMethod.Delete, "/v1/users/" + Guid.NewGuid() + "/two-factor", writer)).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await f.Send(HttpMethod.Delete, "/v1/users/not-a-guid/two-factor", writer)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task AStoreThatFailsDuringAResetIs503EndsNothingAndSaysNothingOfTheFailure()
        {
            using Fixture f = new Fixture();
            string everything = await f.Token(AdminScopes.Grantable.ToArray());
            f.Fails = new InvalidOperationException("Server=db;Password=hunter2");

            (HttpStatusCode status, _, string text) = await f.Send(HttpMethod.Delete, "/v1/users/" + Alice + "/two-factor", everything);

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(text, Does.Not.Contain("hunter2"));
            Assert.That(f.Sessions.Accounts, Is.Empty);
        }

        [Test]
        public async Task TheAuditLineNamesTheRouteAndTheAccountsIdOnly()
        {
            using Fixture f = new Fixture();
            string everything = await f.Token(AdminScopes.Grantable.ToArray());

            using LogCapture log = new LogCapture();
            await f.Send(HttpMethod.Delete, "/v1/users/" + Alice + "/two-factor", everything);

            string audit = String.Join("\n", log.Lines.Where(l => l.Contains("user.two-factor-reset")));
            Assert.That(audit, Does.Contain(Alice.ToString()));
            Assert.That(audit, Does.Not.Contain(everything).And.Not.Contain(Totp.Base32(f.AliceKey)));
        }

        // DELETE remembered-computers

        [Test]
        public async Task ForgettingTheComputersLeavesTheSecondFactorAndEndsNothing()
        {
            using Fixture f = new Fixture();
            string everything = await f.Token(AdminScopes.Grantable.ToArray());

            (HttpStatusCode status, JsonElement body, _) = await f.Send(HttpMethod.Delete, "/v1/users/" + Alice + "/remembered-computers", everything);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("forgotten").GetInt32(), Is.EqualTo(2));
            Assert.That(f.Service.Computers(Alice), Is.Empty);
            Assert.That(f.Store.Get(Alice), Is.Not.Null);
            Assert.That(f.Store.UnusedRecoveryCodes(Alice), Is.EqualTo(10));
            Assert.That(f.Sessions.Accounts, Is.Empty);
        }

        [Test]
        public async Task ForgettingTheComputersNeedsTheSameGuardsAsAReset()
        {
            using Fixture f = new Fixture();
            string path = "/v1/users/" + Alice + "/remembered-computers";

            Assert.That((await f.Send(HttpMethod.Delete, path, null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await f.Send(HttpMethod.Delete, path, await f.Token("users:read"))).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Send(HttpMethod.Delete, path, await f.Token("users:write"))).Status, Is.EqualTo(HttpStatusCode.Forbidden), "the account holds scopes the caller lacks");
            Assert.That(f.Service.Computers(Alice), Has.Count.EqualTo(2));
            Assert.That((await f.Send(HttpMethod.Delete, "/v1/users/" + Guid.NewGuid() + "/remembered-computers", await f.Token("users:write"))).Status, Is.EqualTo(HttpStatusCode.NotFound));
        }
    }
}
