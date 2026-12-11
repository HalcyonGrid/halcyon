using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Security;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// An account lookup that fails is a <c>503</c> from the admin API, never <c>404 user_not_found</c> or a refused login (handoff brief 123 item L3): the accounts the API reads are the user data layer's, whose lookups
    /// throw <see cref="AccountLookupFailedException"/> when the database did not answer, and the server answers that as the service not being available.
    /// </summary>
    [TestFixture]
    public sealed class AccountLookupFailureTests
    {
        private sealed class Users : UserProfileManager
        {
            public Users(IUserDataPlugin plugin) : base(null) { AddPlugin(plugin); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private static AdminAccounts Throwing()
        {
            return new AdminAccounts(
                (first, last) => throw new AccountLookupFailedException(),
                id => throw new AccountLookupFailedException(),
                (profile, password) => PasswordOutcome.Rejected,
                () => { },
                _ => null);
        }

        [Test]
        public void TheAccountsOfTheUserDataLayerThrowWhenTheDatabaseDoesNotAnswerAndAreNullWhenTheAccountIsGone()
        {
            (IUserDataPlugin plugin, FailableUserStore store) = FailableUserStore.Make();
            UserProfileData account = new UserProfileData { ID = UUID.Random(), FirstName = "Ada", SurName = "Resident" };
            store.Accounts[account.ID] = account;
            AdminAccounts accounts = AdminAccounts.From(new Users(plugin), null, _ => Array.Empty<string>());

            Assert.That(accounts.FindByName("Ada", "Resident"), Is.Not.Null);
            Assert.That(accounts.FindByName("Nobody", "Here"), Is.Null, "no such account is an answer");
            Assert.That(accounts.ReadFresh(UUID.Random()), Is.Null);

            store.Fail = true;
            Assert.That(() => accounts.FindByName("Ada", "Resident"), Throws.TypeOf<AccountLookupFailedException>());
            Assert.That(() => accounts.ReadFresh(account.ID), Throws.TypeOf<AccountLookupFailedException>());
        }

        [Test]
        public async Task ALoginWhoseAccountCouldNotBeLookedUpIs503AndNotAWrongPassword()
        {
            AdminApiSettings settings = new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" };
            AdminLogin login = new AdminLogin(Throwing(), settings) { FailureFloor = TimeSpan.Zero };
            using ApiServerFixture api = new ApiServerFixture(null, new[] { AuthRoutes.Group(login) }, tokenStore: new MemoryTokenStore());

            using HttpResponseMessage response = await api.Http.PostAsJsonAsync("/v1/auth/login", new { name = "Grid Owner", password = "whatever" });

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            (string error, _) = await ApiServerFixture.ReadError(response);
            Assert.That(error, Is.EqualTo(ApiError.Unavailable));
        }

        [Test]
        public async Task AnAccountRouteWhoseAccountCouldNotBeLookedUpIs503AndNotUserNotFound()
        {
            using AuthFixture auth = new AuthFixture(moreGroups: AccessRoutes.Groups(Throwing(), new MySQLAdminAccess("Server=127.0.0.1;Port=1;Database=none;Uid=none;Pwd=none;ConnectionTimeout=1")));
            string token = await auth.TokenFor("Grid Owner");

            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "/v1/users/" + Guid.NewGuid() + "/scopes");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage response = await auth.Http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), "a database that did not answer is not a missing account");
        }
    }
}
