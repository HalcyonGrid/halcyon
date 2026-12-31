using System;
using System.Collections.Generic;
using Halcyon.Data.MySQL;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>
    /// The body of <c>POST /v1/users</c>: the account's two names, its password in plain text, an optional email and an optional start region (in regions; the console's
    /// default, 1000 and 1000, when left out). There is no god level and no scope here: an account is made with neither (ADR 0036; access is <c>/v1/users/{id}/scopes</c>).
    /// <see cref="ToString"/> leaves the password out, so logging a request leaks nothing.
    /// </summary>
    public sealed record CreateAccountRequest(string FirstName, string LastName, string Password, string Email, uint? StartRegionX, uint? StartRegionY, bool? AllowReservedName = null)
    {
        public override string ToString()
        {
            return "CreateAccountRequest";
        }
    }

    /// <summary>The body of <c>PUT /v1/users/{id}/password</c>. <see cref="ToString"/> leaves the password out.</summary>
    public sealed record SetPasswordRequest(string Password)
    {
        public override string ToString()
        {
            return "SetPasswordRequest";
        }
    }

    /// <summary>
    /// An account as the API shows it. Never a hash, a salt, a placeholder or a god level (god level is an in-world power and not part of this API). <see cref="State"/> is
    /// <c>active</c> or <c>blocked</c> (a deleted account is blocked, with an email that cannot receive mail). <see cref="Inventory"/> is only ever <c>pending</c>, in the answer to a create whose starting inventory could not be made (the first login builds it); otherwise absent.
    /// </summary>
    public sealed record AccountView(Guid Id, string FirstName, string LastName, string Name, string Email, DateTimeOffset? Created, DateTimeOffset? LastLogin, string State,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string Inventory = null)
    {
        public static AccountView Of(AccountRow row)
        {
            return new AccountView(row.Id, row.FirstName, row.LastName, row.FirstName + " " + row.LastName, row.Email, FromUnix(row.Created), FromUnix(row.LastLogin),
                row.Blocked ? "blocked" : "active");
        }

        private static DateTimeOffset? FromUnix(int seconds)
        {
            return seconds <= 0 ? null : DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
    }

    /// <summary>A position or a direction in a home: three numbers, in metres for a position, a unit vector for a look-at.</summary>
    public sealed record HomeVectorView(float X, float Y, float Z);

    /// <summary>An account's home: the region's id, the position in it and the direction the avatar faces on arriving. A zero region id and zero numbers are an account that has none stored.</summary>
    public sealed record AccountHomeView(Guid RegionId, HomeVectorView Position, HomeVectorView LookAt)
    {
        public static AccountHomeView Of(AccountHome home)
        {
            return new AccountHomeView(home.RegionId, new HomeVectorView(home.X, home.Y, home.Z), new HomeVectorView(home.LookAtX, home.LookAtY, home.LookAtZ));
        }
    }

    /// <summary>An account's preferences: instant messages to its email, and listing in the directory.</summary>
    public sealed record AccountPreferencesView(bool ImToEmail, bool ListedInDirectory);

    /// <summary>
    /// An account as <c>GET /v1/users/{id}</c> shows it (ADR 0052 point 5): <see cref="AccountView"/>'s members, and its <see cref="Home"/>, its <see cref="PartnerId"/> (null for none) and its <see cref="Preferences"/> (the in-world
    /// defaults when none are stored). A list of accounts has none of the three.
    /// </summary>
    public sealed record AccountDetailView(Guid Id, string FirstName, string LastName, string Name, string Email, DateTimeOffset? Created, DateTimeOffset? LastLogin, string State, AccountHomeView Home, Guid? PartnerId, AccountPreferencesView Preferences)
    {
        public static AccountDetailView Of(AccountDetail detail)
        {
            AccountView view = AccountView.Of(detail.Row);
            return new AccountDetailView(view.Id, view.FirstName, view.LastName, view.Name, view.Email, view.Created, view.LastLogin, view.State, AccountHomeView.Of(detail.Home), detail.PartnerId,
                new AccountPreferencesView(detail.Preferences.ImToEmail, detail.Preferences.ListedInDirectory));
        }
    }

    /// <summary>The answer of <c>GET /v1/users/password-stats</c>: counts of accounts by password state, the names of <see cref="PasswordStats"/>'s. <see cref="UnsaltedLegacy"/> is part of <see cref="LegacyOnly"/>; <see cref="Total"/> is Argon2id, legacy-only and blocked.</summary>
    public sealed record PasswordStatsView(long Argon2id, long LegacyOnly, long UnsaltedLegacy, long Blocked, long Total);

    /// <summary>One page of <c>GET /v1/users</c>, ordered by name. <see cref="Next"/> is the next offset, or null at the end.</summary>
    public sealed record AccountListResult(IReadOnlyList<AccountView> Users, int Offset, int Limit, int? Next);

    /// <summary>
    /// What a password change, block, unblock or delete came to. <see cref="Changed"/> is false when the account was already as asked. <see cref="Revoked"/> is true only when
    /// the account's tokens were really revoked (the marker is in the token store); <see cref="Revocation"/> says what happened: <c>applied</c>, <c>recorded</c> (the store
    /// was away; retried within seconds, the old tokens work until then), <c>failed</c>, <c>no_store</c> or <c>not_needed</c>.
    /// </summary>
    public sealed record AccountActionResult(Guid Id, bool Changed, string State, bool Revoked, string Revocation, string Note);
}
