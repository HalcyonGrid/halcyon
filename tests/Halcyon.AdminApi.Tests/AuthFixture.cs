using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Halcyon.Security;
using LibreMetaverse;
using Halcyon.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>Accounts in memory, checked by the real password verifier of ADR 0021 (cheap Argon2 parameters).</summary>
    internal sealed class TestAccounts
    {
        public static readonly PasswordVerifier Verifier = new PasswordVerifier(new Argon2idHasher(new Argon2Settings
        {
            MemoryKib = 256,
            Iterations = 1,
            Parallelism = 1,
            MaxConcurrent = 8,
        }));

        private readonly ConcurrentDictionary<UUID, UserProfileData> m_byId = new ConcurrentDictionary<UUID, UserProfileData>();

        public Dictionary<Guid, IReadOnlyList<EstateRole>> EstateRoles { get; } = new Dictionary<Guid, IReadOnlyList<EstateRole>>();

        private readonly ConcurrentDictionary<Guid, string[]> m_grants = new ConcurrentDictionary<Guid, string[]>();

        /// <summary>What the account holds, as the grants table would say (nothing for an account never granted anything: it cannot log in).</summary>
        public string[] GrantsOf(UserProfileData profile)
        {
            return m_grants.TryGetValue(profile.ID.Guid, out string[] scopes) ? scopes : Array.Empty<string>();
        }

        /// <summary>Grants scopes the way an operator applying a template does: each one the account does not hold yet.</summary>
        public void Grant(UserProfileData profile, IEnumerable<string> scopes)
        {
            m_grants.AddOrUpdate(profile.ID.Guid, _ => scopes.Distinct().ToArray(), (_, held) => held.Concat(scopes).Distinct().ToArray());
        }

        public void Grant(UserProfileData profile, params string[] scopes)
        {
            Grant(profile, (IEnumerable<string>)scopes);
        }

        /// <summary>Applies a role template as the code does (<see cref="AdminScopes.PlanApply"/>): grants what the account lacks, copies nothing else, remembers no role.</summary>
        public ApplyPlan Apply(UserProfileData profile, RoleTemplate template)
        {
            ApplyPlan plan = AdminScopes.PlanApply(GrantsOf(profile), template);
            Grant(profile, plan.ToGrant);
            return plan;
        }

        /// <summary>Removes scopes (the stored rows only: revoking tokens is the caller's, as it is in the code).</summary>
        public void Remove(UserProfileData profile, params string[] scopes)
        {
            m_grants.AddOrUpdate(profile.ID.Guid, _ => Array.Empty<string>(), (_, held) => held.Except(scopes).ToArray());
        }

        public UserProfileData Add(string first, string last, string password, int godLevel)
        {
            Verifier.HashNewPassword(password, out string phc, out string placeholder);
            UserProfileData profile = new UserProfileData
            {
                ID = UUID.Random(),
                FirstName = first,
                SurName = last,
                Email = first.ToLowerInvariant() + "@example.org",
                PasswordHash = placeholder,
                PasswordMarker = placeholder,
                PasswordHash2 = phc,
                PasswordScheme = 1,
                PasswordSalt = String.Empty,
                GodLevel = godLevel,
            };
            m_byId[profile.ID] = profile;
            return profile;
        }

        /// <summary>The website toolkit's block: the salt set to the email.</summary>
        public void Block(UserProfileData profile)
        {
            profile.PasswordSalt = profile.Email;
        }

        /// <summary>How the user table compares a name (utf8_general_ci): case and accents do not matter.</summary>
        private static bool SameName(string a, string b)
        {
            return String.Equals(Fold(a), Fold(b), StringComparison.Ordinal);
        }

        private static string Fold(string text)
        {
            string decomposed = (text ?? String.Empty).Normalize(System.Text.NormalizationForm.FormD);
            return new String(decomposed.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
        }

        private UserProfileData Copy(UserProfileData profile)
        {
            if (profile == null)
                return null;
            return new UserProfileData
            {
                ID = profile.ID,
                FirstName = profile.FirstName,
                SurName = profile.SurName,
                Email = profile.Email,
                PasswordHash = profile.PasswordHash,
                PasswordMarker = profile.PasswordMarker,
                PasswordHash2 = profile.PasswordHash2,
                PasswordScheme = profile.PasswordScheme,
                PasswordSalt = profile.PasswordSalt,
                GodLevel = profile.GodLevel,
            };
        }

        public AdminAccounts Accounts()
        {
            return new AdminAccounts(
                (first, last) => Copy(m_byId.Values.FirstOrDefault(p => SameName(p.FirstName, first) && SameName(p.SurName, last))),
                id => Copy(m_byId.TryGetValue(id, out UserProfileData p) ? p : null),
                (profile, password) => Verifier.Check(profile, password).Outcome,
                () => Verifier.CheckUnknownAccount(),
                id => EstateRoles.TryGetValue(id, out IReadOnlyList<EstateRole> roles) ? roles : Array.Empty<EstateRole>(),
                id => m_grants.TryGetValue(id, out string[] scopes) ? scopes : Array.Empty<string>());
        }
    }

    /// <summary>A token store that refuses chosen tokens for a chosen reason, so a test can reach every <see cref="TokenRefusal"/>.</summary>
    internal sealed class SteeredTokenStore : ITokenStore
    {
        private readonly ITokenStore m_inner;

        public SteeredTokenStore(ITokenStore inner)
        {
            m_inner = inner;
        }

        public ConcurrentDictionary<string, TokenRefusal> Refuse { get; } = new ConcurrentDictionary<string, TokenRefusal>(StringComparer.Ordinal);

        public bool Down { get; set; }

        private void ThrowIfDown()
        {
            if (Down)
                throw new TokenStoreUnavailableException();
        }

        public bool IsAvailable => !Down && m_inner.IsAvailable;

        public Task<DateTimeOffset> NowAsync() { ThrowIfDown(); return m_inner.NowAsync(); }

        /// <summary>Runs after each token is made, to race something into the gap after it.</summary>
        public Action AfterCreate { get; set; }

        public IssuedToken LastCreated { get; private set; }

        public async Task<IssuedToken> CreateAsync(NewPrincipal principal)
        {
            ThrowIfDown();
            IssuedToken issued = await m_inner.CreateAsync(principal);
            LastCreated = issued;
            AfterCreate?.Invoke();
            return issued;
        }

        /// <summary>How many tokens were looked up so far.</summary>
        public int ValidateCalls => Volatile.Read(ref m_validateCalls);

        private int m_validateCalls;

        public Task<TokenCheck> ValidateAsync(string token)
        {
            Interlocked.Increment(ref m_validateCalls);
            ThrowIfDown();
            if (token != null && Refuse.TryGetValue(token, out TokenRefusal refusal))
                return Task.FromResult(TokenCheck.Refused(refusal));
            return m_inner.ValidateAsync(token);
        }

        /// <summary>How many tokens were peeked at so far.</summary>
        public int PeekCalls => Volatile.Read(ref m_peekCalls);

        private int m_peekCalls;

        public Task<TokenCheck> PeekAsync(string token)
        {
            Interlocked.Increment(ref m_peekCalls);
            ThrowIfDown();
            if (token != null && Refuse.TryGetValue(token, out TokenRefusal refusal))
                return Task.FromResult(TokenCheck.Refused(refusal));
            return m_inner.PeekAsync(token);
        }

        public Task<bool> RevokeAsync(string tokenId) { ThrowIfDown(); return m_inner.RevokeAsync(tokenId); }

        /// <summary>While set, a revocation never answers (a store that is reachable but hung); <see cref="ReleaseRevocations"/> lets them through.</summary>
        public bool HangRevocations { get; set; }

        private readonly TaskCompletionSource m_release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ReleaseRevocations() { m_release.TrySetResult(); }

        public async Task<DateTimeOffset> RevokeAllAsync(Guid userId)
        {
            ThrowIfDown();
            if (HangRevocations)
                await m_release.Task;
            return await m_inner.RevokeAllAsync(userId);
        }

        public async Task<DateTimeOffset> RevokeAllAtAsync(Guid userId, DateTimeOffset at)
        {
            ThrowIfDown();
            if (HangRevocations)
                await m_release.Task;
            return await m_inner.RevokeAllAtAsync(userId, at);
        }

        public Task<TokenSummary> FindAsync(string tokenId) { ThrowIfDown(); return m_inner.FindAsync(tokenId); }

        public Task<IReadOnlyList<TokenSummary>> ListAsync(Guid userId) { ThrowIfDown(); return m_inner.ListAsync(userId); }

        public Task<ThrottleCount> IncrementThrottleAsync(string key, TimeSpan window) { ThrowIfDown(); return m_inner.IncrementThrottleAsync(key, window); }

        public Task<long> GetThrottleAsync(string key) { ThrowIfDown(); return m_inner.GetThrottleAsync(key); }

        public Task ResetThrottleAsync(string key) { ThrowIfDown(); return m_inner.ResetThrottleAsync(key); }

        public void Dispose()
        {
            m_inner.Dispose();
        }
    }

    /// <summary>A server with the auth and tokens groups, accounts in memory and a store a test can steer.</summary>
    internal sealed class AuthFixture : IDisposable
    {
        public const string Password = "correct horse battery";

        public AuthFixture(Action<AdminApiSettings> configure = null, ThrottleLimits limits = null, IEnumerable<AdminApiRouteGroup> moreGroups = null, Halcyon.AdminApi.Operations.IIdempotencyStore idempotencyStore = null)
        {
            Accounts = new TestAccounts();
            Admin = Accounts.Add("Grid", "Owner", Password, 255);

            // What the upgrade gives an administrator of the old kind: every scope an account may hold, the console's two are gone (god level
            // is no part of it: Accounts.Add's level is only what the account has in the world).
            Accounts.Grant(Admin, Scopes.AccountGrantable);
            Store = new SteeredTokenStore(new MemoryTokenStore());

            AdminApiSettings settings = new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" };
            configure?.Invoke(settings);
            Login = new AdminLogin(Accounts.Accounts(), settings) { FailureFloor = TimeSpan.FromMilliseconds(250) };
            Login.Limits = limits ?? NoSlowing(ThrottleLimits.AdminApi);

            Api = new ApiServerFixture(s =>
            {
                configure?.Invoke(s);
            }, new[] { AuthRoutes.Group(Login), TokenRoutes.Group() }.Concat(moreGroups ?? Enumerable.Empty<AdminApiRouteGroup>()), tokenStore: Store, idempotencyStore: idempotencyStore);
        }

        /// <summary>The limits without the slowing of failed logins, so a test with many failures does not wait for it.</summary>
        public static ThrottleLimits NoSlowing(ThrottleLimits limits)
        {
            return limits with { DelayMax = TimeSpan.Zero };
        }

        public static ThrottleLimits NoSlowing(int perNameAndAddress, int perAddress)
        {
            return NoSlowing(new ThrottleLimits(perNameAndAddress, perAddress, TimeSpan.FromMinutes(15)));
        }

        public TestAccounts Accounts { get; }

        public UserProfileData Admin { get; }

        public SteeredTokenStore Store { get; }

        public AdminLogin Login { get; }

        public ApiServerFixture Api { get; }

        public HttpClient Http => Api.Http;

        public Task<HttpResponseMessage> PostLogin(string name, string password)
        {
            return Http.PostAsJsonAsync("/v1/auth/login", new { name, password });
        }

        /// <summary>Logs in and returns the token.</summary>
        public async Task<string> TokenFor(string name, string password = Password)
        {
            using HttpResponseMessage response = await PostLogin(name, password);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException("Login of " + name + " gave " + (int)response.StatusCode + ": " + await response.Content.ReadAsStringAsync());
            using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return body.RootElement.GetProperty("token").GetString();
        }

        public static HttpRequestMessage With(HttpMethod method, string path, string token, object json = null)
        {
            HttpRequestMessage request = new HttpRequestMessage(method, path);
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json != null)
                request.Content = JsonContent.Create(json);
            return request;
        }

        public async Task<HttpResponseMessage> Send(HttpMethod method, string path, string token, object json = null)
        {
            using HttpRequestMessage request = With(method, path, token, json);
            return await Http.SendAsync(request);
        }

        public void Dispose()
        {
            Api.Dispose();
            Store.Dispose();
        }
    }
}
