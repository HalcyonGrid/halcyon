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
    /// The operator's reset of every account's second factor (owner's decision of 2026-12-11, brief 123 item C5 stage 2): <c>POST /v1/users/two-factor/reset-all</c> (<c>users:write</c>). A grid that turns the switch off
    /// with second factors in use does not start, and the way out is to switch it on again and reset those accounts. The rule of the per-account reset applies to each account: the caller must hold every scope the account holds,
    /// and an account the caller cannot reset is skipped and counted, never silently. Each reset ends the account's browser sessions and admin tokens as the single reset does.
    /// </summary>
    [TestFixture]
    public sealed class TwoFactorResetAllRouteTests
    {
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
            public readonly Guid Plain1 = Guid.NewGuid();
            public readonly Guid Plain2 = Guid.NewGuid();
            public readonly Guid Holder = Guid.NewGuid();
            public readonly Guid Begun = Guid.NewGuid();
            public readonly Guid NotOn = Guid.NewGuid();
            public Func<Guid, bool> ResetFails;
            public readonly List<Guid> LoggedOff = new List<Guid>();
            public Exception ListFails;
            private readonly IWebSessionEnder m_sessionsBefore = WebSessionEnding.Current;
            private readonly IPrincipalInvalidator m_tokensBefore = PrincipalInvalidation.Current;
            private readonly Dictionary<Guid, string[]> m_holds = new Dictionary<Guid, string[]>();

            public Fixture()
            {
                Service = new AccountTwoFactor(Store, new TwoFactorKeys(SecretKey), new MemoryThrottleCounters(), 30, TimeProvider.System);
                Store.Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                foreach (Guid user in new[] { Plain1, Plain2, Holder })
                {
                    Service.Begin(user, out string secret);
                    Totp.TryDecodeBase32(secret, out byte[] key);
                    Service.Confirm(user, Totp.Code(key, Store.Now - 30), IPAddress.Loopback, out _);
                    Service.RememberComputer(user, "aabbccddeeff00112233445566778899", "Firestorm");
                }
                Service.Begin(Begun, out _);
                m_holds[Plain1] = Array.Empty<string>();
                m_holds[Plain2] = Array.Empty<string>();
                m_holds[Begun] = Array.Empty<string>();
                m_holds[NotOn] = Array.Empty<string>();
                m_holds[Holder] = new[] { "access:write" };

                WebSessionEnding.Current = Sessions;
                PrincipalInvalidation.Current = Tokens;
                AdminApiRouteGroup group = new AdminApiRouteGroup("users", g => TwoFactorRoutes.Map(g, new TwoFactorControl
                {
                    Read = user => m_holds.ContainsKey(user) ? TwoFactorRoutes.ModelOf(Service.Status(user)) : null,
                    Lacking = (user, held) => m_holds.TryGetValue(user, out string[] scopes) ? AdminScopes.EscalationByTakingOver(held, scopes) : null,
                    Reset = user =>
                    {
                        if (ResetFails != null && ResetFails(user))
                            throw new InvalidOperationException("Server=db;Password=hunter2");
                        return Service.TurnOff(user);
                    },
                    ForgetComputers = user => Service.ForgetComputers(user),
                    LogOff = user =>
                    {
                        LoggedOff.Add(user);
                        return true;
                    },
                    ConfirmedAccounts = () =>
                    {
                        if (ListFails != null)
                            throw ListFails;
                        return Service.ConfirmedAccounts();
                    },
                }));
                Auth = new AuthFixture(null, moreGroups: new[] { group });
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

        private const string Path = "/v1/users/two-factor/reset-all";

        [Test]
        public async Task EveryConfirmedAccountTheCallerMayResetIsResetAndTheOthersAreSkippedAndCounted()
        {
            using Fixture f = new Fixture();

            (HttpStatusCode status, JsonElement body, string text) = await f.Send(HttpMethod.Post, Path, await f.Token("users:write"));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), text);
            Assert.That(body.GetProperty("reset").GetInt32(), Is.EqualTo(2));
            Assert.That(body.GetProperty("skipped").GetInt32(), Is.EqualTo(1), "the account that holds a scope the caller lacks is skipped, and counted");
            Assert.That(body.GetProperty("failed").GetInt32(), Is.EqualTo(0));
            Assert.That(body.GetProperty("sessionsEnded").GetInt32(), Is.EqualTo(4));
            Assert.That(f.Store.Get(f.Plain1), Is.Null);
            Assert.That(f.Store.Get(f.Plain2), Is.Null);
            Assert.That(f.Service.Computers(f.Plain1), Is.Empty);
            Assert.That(f.Store.Get(f.Holder)?.Confirmed, Is.GreaterThan(0), "not reset: its second factor stays");
            Assert.That(f.Sessions.Accounts, Is.EquivalentTo(new[] { new UUID(f.Plain1), new UUID(f.Plain2) }));
            Assert.That(f.Tokens.Accounts, Is.EquivalentTo(new[] { new UUID(f.Plain1), new UUID(f.Plain2) }), "their admin tokens end too");
            Assert.That(f.LoggedOff, Is.EquivalentTo(new[] { f.Plain1, f.Plain2 }), "and their viewer sessions: only the accounts that were reset");
            Assert.That(text, Does.Not.Contain(f.Holder.ToString()), "the answer counts the skipped and names none");
        }

        [Test]
        public async Task ACallerThatHoldsEveryScopeResetsEveryConfirmedAccountAndABegunKeyIsLeftAlone()
        {
            using Fixture f = new Fixture();

            (HttpStatusCode status, JsonElement body, _) = await f.Send(HttpMethod.Post, Path, await f.Token(AdminScopes.Grantable.ToArray()));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("reset").GetInt32(), Is.EqualTo(3));
            Assert.That(body.GetProperty("skipped").GetInt32(), Is.EqualTo(0));
            Assert.That(f.Service.ConfirmedCount(), Is.EqualTo(0));
            Assert.That(f.Service.Status(f.Begun).State, Is.EqualTo(TwoFactorState.Pending), "an account that only began is not one that has a second factor in use");
        }

        [Test]
        public async Task WithNoSecondFactorInUseItIsOkAndDoesNothing()
        {
            using Fixture f = new Fixture();
            string everything = await f.Token(AdminScopes.Grantable.ToArray());
            await f.Send(HttpMethod.Post, Path, everything);
            f.Sessions.Accounts.Clear();

            (HttpStatusCode status, JsonElement body, _) = await f.Send(HttpMethod.Post, Path, everything);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((body.GetProperty("reset").GetInt32(), body.GetProperty("skipped").GetInt32(), body.GetProperty("failed").GetInt32()), Is.EqualTo((0, 0, 0)));
            Assert.That(f.Sessions.Accounts, Is.Empty);
        }

        [Test]
        public async Task ItNeedsUsersWriteAndNothingElseDoes()
        {
            using Fixture f = new Fixture();
            string allButOne = await f.Token(AdminScopes.Grantable.Where(s => s != "users:write").ToArray());

            Assert.That((await f.Send(HttpMethod.Post, Path, null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await f.Send(HttpMethod.Post, Path, allButOne)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(f.Service.ConfirmedCount(), Is.EqualTo(3), "nothing changed");
        }

        [Test]
        public async Task AGetOrADeleteIsNotTheRoute()
        {
            using Fixture f = new Fixture();
            string everything = await f.Token(AdminScopes.Grantable.ToArray());

            Assert.That((await f.Send(HttpMethod.Delete, Path, everything)).Status, Is.Not.EqualTo(HttpStatusCode.OK));
            Assert.That((await f.Send(HttpMethod.Get, Path, everything)).Status, Is.Not.EqualTo(HttpStatusCode.OK));
            Assert.That(f.Service.ConfirmedCount(), Is.EqualTo(3));
        }

        [Test]
        public async Task AnAccountThatCannotBeResetIsCountedFailedTheRestAreResetAndNothingOfTheFailureIsSaid()
        {
            using Fixture f = new Fixture();
            f.ResetFails = user => user == f.Plain1;

            (HttpStatusCode status, JsonElement body, string text) = await f.Send(HttpMethod.Post, Path, await f.Token(AdminScopes.Grantable.ToArray()));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("failed").GetInt32(), Is.EqualTo(1));
            Assert.That(body.GetProperty("reset").GetInt32(), Is.EqualTo(2));
            Assert.That(text, Does.Not.Contain("hunter2"));
            Assert.That(f.Store.Get(f.Plain1)?.Confirmed, Is.GreaterThan(0));
            Assert.That(f.Sessions.Accounts, Does.Not.Contain(new UUID(f.Plain1)), "nothing ended for an account whose second factor was not removed");
        }

        [Test]
        public async Task AListThatCannotBeReadIs503ChangesNothingAndSaysNothingOfTheFailure()
        {
            using Fixture f = new Fixture();
            f.ListFails = new InvalidOperationException("Server=db;Password=hunter2");

            (HttpStatusCode status, _, string text) = await f.Send(HttpMethod.Post, Path, await f.Token(AdminScopes.Grantable.ToArray()));

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(text, Does.Not.Contain("hunter2"));
            Assert.That(f.Service.ConfirmedCount(), Is.EqualTo(3));
        }

        [Test]
        public async Task TheAuditLineNamesTheOperationAndNoAccountsIdOrSecret()
        {
            using Fixture f = new Fixture();
            string everything = await f.Token(AdminScopes.Grantable.ToArray());

            using LogCapture log = new LogCapture();
            await f.Send(HttpMethod.Post, Path, everything);

            string audit = String.Join("\n", log.Lines.Where(l => l.Contains("user.two-factor-reset-all")));
            Assert.That(audit, Is.Not.Empty);
            Assert.That(audit, Does.Not.Contain(everything).And.Not.Contain(f.Plain1.ToString()));
        }
    }
}
