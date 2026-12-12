using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Grid;
using Halcyon.Security;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The operator's routes of password reset (ADR 0051 decisions 9 and 14, brief 123 item C3 stage 1): <c>POST /v1/users/{id}/password-reset-code</c> (<c>users:write</c>, and every scope the account holds) makes a code for the
    /// account, answers it once and keeps only its hash; a second call replaces the first; <c>DELETE</c> removes it. With no channel configured (<c>[PasswordReset] channels</c> empty) the feature is off and nothing is stored.
    /// </summary>
    [TestFixture]
    public sealed class PasswordResetRouteTests
    {
        private static readonly Guid Alice = Guid.Parse("6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c");
        private static readonly Guid Bob = Guid.Parse("0a1b2c3d-4e5f-4a6b-8c7d-8e9f0a1b2c3d");
        private static readonly Guid God = Guid.Parse("1b2c3d4e-5f6a-4b7c-8d8e-9f0a1b2c3d4e");

        private sealed class Fixture : IDisposable
        {
            public readonly AuthFixture Auth;
            public readonly MemoryPasswordResetStore Store = new MemoryPasswordResetStore();
            public readonly PasswordResetCodes Codes;
            public bool Enabled = true;
            public Exception Fails;

            public Fixture()
            {
                Store.Holds[Alice] = new[] { "users:write", "access:write" };
                Store.Holds[Bob] = Array.Empty<string>();
                Store.Holds[God] = Array.Empty<string>();
                Store.Gods.Add(God);
                Codes = new PasswordResetCodes(Store, 24);
                AdminApiRouteGroup group = new AdminApiRouteGroup("users", g => PasswordResetRoutes.Map(g, new PasswordResetControl
                {
                    Enabled = () => Enabled,
                    Issue = (user, held, by) =>
                    {
                        Store.Fails = Fails;
                        return Codes.Issue(user, held, by);
                    },
                    Cancel = (user, held) =>
                    {
                        Store.Fails = Fails;
                        return Codes.Cancel(user, held);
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
                Auth.Dispose();
            }
        }

        private static string PathOf(Guid user)
        {
            return "/v1/users/" + user + "/password-reset-code";
        }

        [Test]
        public async Task TheCodeIsMadeAnsweredOnceAndOnlyItsHashIsKept()
        {
            using Fixture f = new Fixture();

            (HttpStatusCode status, JsonElement body, string text) = await f.Send(HttpMethod.Post, PathOf(Bob), await f.Token("users:write"));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), text);
            string code = body.GetProperty("code").GetString();
            Assert.That(InviteCodes.TryNormalise(code, out string normalised), Is.True, "a code in the shape of the sign-up codes");
            Assert.That(body.GetProperty("expires").GetDateTimeOffset().ToUnixTimeSeconds(), Is.EqualTo(f.Store.Now + 24 * 3600));
            Assert.That(body.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "code", "expires" }));
            ResetCodeRow row = f.Store.Row(Bob);
            Assert.That(row.CodeHash, Is.EqualTo(InviteCodes.Hash(normalised)));
            Assert.That(row.CodeHash, Does.Not.Contain(normalised));
            Assert.That(row.CreatedBy, Is.Not.EqualTo(Guid.Empty), "the account of the operator whose token made it");
        }

        [Test]
        public async Task ASecondCallReplacesTheFirstSoTheOldCodeNoLongerWorks()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("users:write");

            (HttpStatusCode firstStatus, JsonElement first, string firstText) = await f.Send(HttpMethod.Post, PathOf(Bob), writer);
            (HttpStatusCode secondStatus, JsonElement second, string secondText) = await f.Send(HttpMethod.Post, PathOf(Bob), writer);

            Assert.That(second.GetProperty("code").GetString(), Is.Not.EqualTo(first.GetProperty("code").GetString()), "not idempotent: a repeated request makes another code");
            Assert.That(f.Store.Count, Is.EqualTo(1));
            InviteCodes.TryNormalise(first.GetProperty("code").GetString(), out string old);
            InviteCodes.TryNormalise(second.GetProperty("code").GetString(), out string current);
            Assert.That(f.Store.Claim(Bob, InviteCodes.Hash(old)), Is.False);
            Assert.That(f.Store.Claim(Bob, InviteCodes.Hash(current)), Is.True);
        }

        [Test]
        public async Task TheCodeIsNotKeptByTheIdempotencyCacheSoAReplayMakesAnother()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("users:write");

            using HttpRequestMessage a = AuthFixture.With(HttpMethod.Post, PathOf(Bob), writer, null);
            a.Headers.Add("Idempotency-Key", "reset-key-1");
            using HttpResponseMessage first = await f.Auth.Http.SendAsync(a);
            using HttpRequestMessage b = AuthFixture.With(HttpMethod.Post, PathOf(Bob), writer, null);
            b.Headers.Add("Idempotency-Key", "reset-key-1");
            using HttpResponseMessage second = await f.Auth.Http.SendAsync(b);

            string codeA = JsonDocument.Parse(await first.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString();
            string codeB = JsonDocument.Parse(await second.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString();
            Assert.That(codeB, Is.Not.EqualTo(codeA), "an idempotency record would hold the code in the clear");
        }

        [Test]
        public async Task TheRouteNeedsUsersWriteAndEveryScopeTheAccountHoldsAndRefusesStoringNothing()
        {
            using Fixture f = new Fixture();
            string path = PathOf(Alice);
            string readerOnly = await f.Token("users:read");
            string writerNotHoldingWhatAliceHolds = await f.Token("users:write");

            Assert.That((await f.Send(HttpMethod.Post, path, null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await f.Send(HttpMethod.Post, path, readerOnly)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            (HttpStatusCode status, JsonElement body, string text) = await f.Send(HttpMethod.Post, path, writerNotHoldingWhatAliceHolds);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("forbidden"));
            Assert.That(text, Does.Not.Contain("access:write"), "the answer names none of the scopes the account holds");
            Assert.That(f.Store.Count, Is.EqualTo(0), "nothing stored");
        }

        [Test]
        public async Task ACallerHoldingEveryScopeTheAccountHoldsMayMakeTheCode()
        {
            using Fixture f = new Fixture();

            (HttpStatusCode status, _, _) = await f.Send(HttpMethod.Post, PathOf(Alice), await f.Token(AdminScopes.Grantable.ToArray()));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(f.Store.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task AGodLevelAccountIsRefusedAsItsPasswordChangeIsAndNothingIsStored()
        {
            using Fixture f = new Fixture();

            (HttpStatusCode status, JsonElement body, string text) = await f.Send(HttpMethod.Post, PathOf(God), await f.Token(AdminScopes.Grantable.ToArray()));

            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("forbidden"));
            Assert.That(text.ToLowerInvariant(), Does.Contain("god"));
            Assert.That(f.Store.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task AnAccountThatIsNotThereIs404AndABadIdIs400()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("users:write");

            (HttpStatusCode missing, JsonElement body, _) = await f.Send(HttpMethod.Post, PathOf(Guid.NewGuid()), writer);

            Assert.That(missing, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("user_not_found"));
            Assert.That((await f.Send(HttpMethod.Post, "/v1/users/not-a-guid/password-reset-code", writer)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Send(HttpMethod.Delete, "/v1/users/not-a-guid/password-reset-code", writer)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Send(HttpMethod.Delete, PathOf(Guid.NewGuid()), writer)).Status, Is.EqualTo(HttpStatusCode.NotFound));
        }

        [Test]
        public async Task WithNoChannelTheFeatureIsOffMakingACodeSaysSoAndStoresNothing()
        {
            using Fixture f = new Fixture { Enabled = false };
            string writer = await f.Token("users:write");

            (HttpStatusCode status, JsonElement body, _) = await f.Send(HttpMethod.Post, PathOf(Bob), writer);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("password_reset_off"));
            Assert.That(f.Store.Count, Is.EqualTo(0));
            Assert.That(f.Store.Reads, Is.EqualTo(0));
        }

        [Test]
        public async Task CancellingACodeWorksWhileTheFeatureIsOffSoAnOperatorCanClearWhatWasLeft()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("users:write");
            await f.Send(HttpMethod.Post, PathOf(Bob), writer);
            Assert.That(f.Store.Count, Is.EqualTo(1));
            f.Enabled = false;

            (HttpStatusCode status, JsonElement body, _) = await f.Send(HttpMethod.Delete, PathOf(Bob), writer);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "it only removes, so it needs no channel");
            Assert.That(body.GetProperty("removed").GetBoolean(), Is.True);
            Assert.That(f.Store.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task TheDeleteRemovesTheCodeAndAnOldCodeNoLongerWorks()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("users:write");
            (HttpStatusCode madeStatus, JsonElement made, string madeText) = await f.Send(HttpMethod.Post, PathOf(Bob), writer);
            InviteCodes.TryNormalise(made.GetProperty("code").GetString(), out string code);

            (HttpStatusCode status, JsonElement body, _) = await f.Send(HttpMethod.Delete, PathOf(Bob), writer);
            (HttpStatusCode again, JsonElement againBody, _) = await f.Send(HttpMethod.Delete, PathOf(Bob), writer);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("removed").GetBoolean(), Is.True);
            Assert.That(again, Is.EqualTo(HttpStatusCode.OK), "idempotent");
            Assert.That(againBody.GetProperty("removed").GetBoolean(), Is.False);
            Assert.That(f.Store.Claim(Bob, InviteCodes.Hash(code)), Is.False);
        }

        [Test]
        public async Task TheDeleteNeedsTheSameGuardsAsTheMake()
        {
            using Fixture f = new Fixture();
            f.Store.Put(Alice, "aa", f.Store.Now, f.Store.Now + 100, Guid.Empty);
            string path = PathOf(Alice);

            Assert.That((await f.Send(HttpMethod.Delete, path, null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await f.Send(HttpMethod.Delete, path, await f.Token("users:read"))).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Send(HttpMethod.Delete, path, await f.Token("users:write"))).Status, Is.EqualTo(HttpStatusCode.Forbidden), "the account holds scopes the caller lacks");
            Assert.That(f.Store.Count, Is.EqualTo(1), "nothing removed");
        }

        [Test]
        public async Task AStoreThatFailsIs503AndSaysNothingOfTheFailure()
        {
            using Fixture f = new Fixture();
            f.Fails = new InvalidOperationException("Server=db;Password=hunter2");
            string writer = await f.Token("users:write");

            (HttpStatusCode status, _, string text) = await f.Send(HttpMethod.Post, PathOf(Bob), writer);
            (HttpStatusCode cancel, _, string cancelText) = await f.Send(HttpMethod.Delete, PathOf(Bob), writer);

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(cancel, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(text + cancelText, Does.Not.Contain("hunter2"));
        }

        [Test]
        public async Task TheAuditLineNamesTheRouteAndTheAccountsIdAndNeverTheCode()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("users:write");

            using LogCapture log = new LogCapture();
            (HttpStatusCode madeStatus, JsonElement made, string madeText) = await f.Send(HttpMethod.Post, PathOf(Bob), writer);
            await f.Send(HttpMethod.Delete, PathOf(Bob), writer);

            string all = String.Join("\n", log.Lines);
            string code = made.GetProperty("code").GetString();
            InviteCodes.TryNormalise(code, out string normalised);
            Assert.That(all, Does.Contain("user.password-reset-code").And.Contain(Bob.ToString()));
            Assert.That(all, Does.Not.Contain(code).And.Not.Contain(normalised).And.Not.Contain(InviteCodes.Hash(normalised)).And.Not.Contain(writer));
        }
    }
}
