using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Halcyon.AdminApi.Tokens;
using Halcyon.Security;
using LibreMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Communications;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>
    /// Where the admin API's login finds accounts: the user data layer of the process (the user server's, or a standalone
    /// simulator's), through four calls, and the estate roles of an account. Built from a <see cref="UserProfileManager"/> by
    /// <see cref="From"/>; tests give it accounts in memory with the real password verifier.
    /// </summary>
    public sealed class AdminAccounts
    {
        private readonly Func<string, string, UserProfileData> m_findByName;
        private readonly Func<UUID, UserProfileData> m_readFresh;
        private readonly Func<UserProfileData, string, PasswordOutcome> m_verify;
        private readonly Action m_spendUnknown;
        private readonly Func<Guid, IReadOnlyList<EstateRole>> m_estateRoles;

        /// <param name="findByName">The account with this first and last name, or null (a cached copy will do: only its id is used).</param>
        /// <param name="readFresh">The account as storage has it now, or null.</param>
        /// <param name="verify">Checks a password against the account and stores an upgrade (ADR 0021): <see cref="UserProfileManager.AuthenticatePassword"/>.</param>
        /// <param name="spendUnknown">Spends the time of a check, for a name that does not exist.</param>
        /// <param name="estateRoles">The estates the account owns or manages; null: none are looked up.</param>
        public AdminAccounts(Func<string, string, UserProfileData> findByName, Func<UUID, UserProfileData> readFresh,
            Func<UserProfileData, string, PasswordOutcome> verify, Action spendUnknown, Func<Guid, IReadOnlyList<EstateRole>> estateRoles)
        {
            m_findByName = findByName ?? throw new ArgumentNullException(nameof(findByName));
            m_readFresh = readFresh ?? throw new ArgumentNullException(nameof(readFresh));
            m_verify = verify ?? throw new ArgumentNullException(nameof(verify));
            m_spendUnknown = spendUnknown ?? throw new ArgumentNullException(nameof(spendUnknown));
            m_estateRoles = estateRoles ?? (_ => Array.Empty<EstateRole>());
        }

        /// <summary>The accounts of a process's user data layer, with the password verifier of ADR 0021.</summary>
        public static AdminAccounts From(UserProfileManager users, Func<Guid, IReadOnlyList<EstateRole>> estateRoles)
        {
            if (users == null)
                throw new ArgumentNullException(nameof(users));

            return new AdminAccounts(
                (first, last) => users.GetUserProfile(first, last, true),
                users.GetUserProfileFromStorage,
                (profile, password) =>
                {
                    users.AuthenticatePassword(profile, password, out PasswordOutcome outcome);
                    return outcome;
                },
                users.AuthenticateUnknownAccount,
                estateRoles);
        }

        internal UserProfileData FindByName(string first, string last)
        {
            return m_findByName(first, last);
        }

        internal UserProfileData ReadFresh(UUID id)
        {
            return m_readFresh(id);
        }

        internal PasswordOutcome Verify(UserProfileData profile, string password)
        {
            return m_verify(profile, password);
        }

        internal void SpendUnknown()
        {
            m_spendUnknown();
        }

        internal IReadOnlyList<EstateRole> EstateRolesOf(Guid userId)
        {
            return m_estateRoles(userId) ?? Array.Empty<EstateRole>();
        }
    }

    /// <summary>The token store as the counters of a <see cref="LoginThrottle"/>: every process of a grid counts together.</summary>
    public sealed class TokenStoreThrottleCounters : IThrottleCounters
    {
        private readonly ITokenStore m_store;

        public TokenStoreThrottleCounters(ITokenStore store)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
        }

        public async Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window)
        {
            ThrottleCount count = await m_store.IncrementThrottleAsync(key, window);
            return (count.Count, count.RetryAfter);
        }

        public Task<long> GetAsync(string key)
        {
            return m_store.GetThrottleAsync(key);
        }

        public Task ResetAsync(string key)
        {
            return m_store.ResetThrottleAsync(key);
        }
    }

    /// <summary>
    /// <c>POST /v1/auth/login</c> (ADR 0019 point 6, brief 10 stage 3 item 1): checks an avatar's name and password with the
    /// verifier of ADR 0021, refuses blocked accounts and accounts below <c>admin_min_god_level</c>, hydrates the principal
    /// (scopes by <see cref="Scopes.ForLogin"/>, estate roles) and issues a token with the session's sliding and absolute
    /// lifetimes. Throttled by name and address in the token store before the password is looked at. Every failure (no such
    /// name, a wrong password, a blocked account, a god level too low, a legacy hash refused) gets the same answer, no sooner
    /// than <see cref="FailureFloor"/> after the request began; the log says which, naming only an account that exists.
    /// </summary>
    public sealed class AdminLogin
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The least a failed login takes, so its time says nothing about why (replaces the old interfaces' fixed two-second sleep).</summary>
        public static readonly TimeSpan DefaultFailureFloor = TimeSpan.FromSeconds(1);

        public const int MaxNameLength = 128;
        public const int MaxPasswordLength = 1024;

        private readonly AdminAccounts m_accounts;
        private readonly AdminApiSettings m_settings;

        /// <param name="security">The <c>[Security]</c> section, for the throttle's limits (<see cref="ThrottleLimits.ForAdmin"/>); null: the defaults.</param>
        public AdminLogin(AdminAccounts accounts, AdminApiSettings settings, Halcyon.Configuration.IConfig security)
            : this(accounts, settings)
        {
            Limits = ThrottleLimits.ForAdmin(security);
        }

        public AdminLogin(AdminAccounts accounts, AdminApiSettings settings)
        {
            m_accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
            m_settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        /// <summary>The least a failed login takes. Tests shorten it.</summary>
        public TimeSpan FailureFloor { get; set; } = DefaultFailureFloor;

        public ThrottleLimits Limits { get; set; } = ThrottleLimits.AdminApi;

        /// <summary>
        /// Bounds the logins checking a password at once (review F10): past it a login is refused at once, <see cref="Outcome.Busy"/>.
        /// The process's gate, which the viewer login shares, unless a test sets one.
        /// </summary>
        public LoginGate Gate { get; set; } = null;

        private LoginGate CurrentGate
        {
            get { return Gate ?? LoginGate.Shared; }
        }

        /// <summary>Waits until <see cref="FailureFloor"/> has passed since <paramref name="started"/>; no wait when it already has.</summary>
        public async Task HoldToFloorAsync(Stopwatch started)
        {
            TimeSpan left = FailureFloor - started.Elapsed;
            if (left > TimeSpan.Zero)
                await Task.Delay(left);
        }

        /// <summary>What a login came to. <see cref="Issued"/> is set on success; otherwise <see cref="Throttled"/> says whether it was counted out.</summary>
        public sealed class Outcome
        {
            public IssuedToken Issued { get; init; }

            public bool Throttled { get; init; }

            /// <summary>Too many logins were being checked at once (review F10): refused at once, not counted as a failure; try again.</summary>
            public bool Busy { get; init; }

            /// <summary>The password was right, but a permission change of the account landed while the token was being issued, so the token was born revoked: nothing was issued, and the login should be tried again.</summary>
            public bool Raced { get; init; }

            public TimeSpan RetryAfter { get; init; }

            public override string ToString()
            {
                return Issued != null ? "Outcome(issued " + Issued.Principal.TokenId + ")" : Throttled ? "Outcome(throttled)" : Busy ? "Outcome(busy)" : Raced ? "Outcome(raced)" : "Outcome(refused)";
            }
        }

        /// <exception cref="TokenStoreUnavailableException">The token store cannot be reached: the login is refused (fail closed).</exception>
        public async Task<Outcome> LoginAsync(string name, string password, IPAddress from, ITokenStore store)
        {
            Stopwatch started = Stopwatch.StartNew();
            string address = from == null ? "an unknown address" : from.ToString();

            // A slot, held while the login is counted and its password checked, and given back before any wait: past the bound a login is
            // refused at once instead of holding a thread blocked on the hasher (review F10).
            IDisposable slot = CurrentGate.TryEnter();
            if (slot == null)
            {
                m_log.WarnFormat("[ADMIN API]: Refused a login from {0}: {1} logins are already being checked.", address, CurrentGate.Capacity);
                return new Outcome { Busy = true };
            }

            // The account the name resolves to (the user table's idea of a name: accents and case do not matter) is what the
            // throttle counts; looked up once, after the address has passed its own check, and used again by the check below.
            string[] parts = (name ?? String.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            UserProfileData found = null;
            LoginThrottle throttle = new LoginThrottle(new TokenStoreThrottleCounters(store), Limits, "admin");
            ThrottleDecision decision;
            DateTimeOffset hydratedAt;
            Checked account;
            try
            {
                decision = await throttle.AttemptAsync(async () =>
                {
                    found = await Task.Run(() => parts.Length == 2 ? m_accounts.FindByName(parts[0], parts[1]) : null);
                    return LoginSubject.For(found?.ID.Guid, name);
                }, from);
                if (!decision.Allowed)
                {
                    m_log.WarnFormat("[ADMIN API]: Refused a login from {0}: too many attempts for that name or from that address.", address);
                    return new Outcome { Throttled = true, RetryAfter = decision.RetryAfter };
                }

                // The issue floor before the account is read (review M2): a permission change that revokes while this reads is not missed.
                hydratedAt = await store.NowAsync();

                account = await Task.Run(() => Check(found, password));
            }
            finally
            {
                slot.Dispose();
            }

            if (account.Profile == null)
            {
                if (account.Known != null)
                    m_log.InfoFormat("[ADMIN API]: Refused a login as account {0} from {1}: {2}.", account.Known, address, account.Reason);
                else
                    m_log.InfoFormat("[ADMIN API]: Refused a login from {0}: no such account.", address);

                // Held back for the floor, and longer as the name's failures from everywhere pile up (never for a success).
                TimeSpan slowing = await throttle.FailedAsync(decision.Subject, from);
                TimeSpan left = TimeSpan.FromTicks(Math.Max((FailureFloor - started.Elapsed).Ticks, slowing.Ticks));
                if (left > TimeSpan.Zero)
                    await Task.Delay(left);
                return new Outcome();
            }

            UserProfileData profile = account.Profile;
            Guid userId = profile.ID.Guid;
            IReadOnlyList<EstateRole> roles = m_accounts.EstateRolesOf(userId);
            IReadOnlyList<string> scopes = Scopes.ForLogin(profile.GodLevel, m_settings.AdminMinGodLevel, roles);

            IssuedToken issued = await store.CreateAsync(new NewPrincipal
            {
                Kind = PrincipalKind.User,
                UserId = userId,
                UserName = profile.Name,
                Scopes = scopes,
                GodLevel = profile.GodLevel,
                EstateRoles = roles.Take(NewPrincipal.MaxEstateRoles).ToArray(),
                Label = "login",
                Origin = "login from " + address,
                IdleTimeout = m_settings.SessionIdle,
                Lifetime = m_settings.SessionAbsolute,
                HydratedAt = hydratedAt,
            });

            await throttle.SucceededAsync(decision.Subject, from);

            // Review F9: the issue time is the hydration time, so a permission change that landed since the floor was read has
            // already revoked this token. Say so now (the caller is told to log in again, which reads the new permissions) rather
            // than hand out a token that is refused at its first use.
            if (!(await store.ValidateAsync(issued.Token)).IsValid)
            {
                await store.RevokeAsync(issued.Principal.TokenId);
                m_log.InfoFormat("[ADMIN API]: A login of {0} from {1} was refused: the account's permissions changed while the token was being issued; it should log in again.", userId, address);
                return new Outcome { Raced = true };
            }
            m_log.InfoFormat("[ADMIN API]: Account {0} logged in from {1} (token {2}; {3}).", userId, address, issued.Principal.TokenId,
                scopes.Count == 0 ? "no scopes" : String.Join(" ", scopes));
            return new Outcome { Issued = issued };
        }

        private readonly record struct Checked(UserProfileData Profile, string Known, string Reason);

        /// <summary>The account if the login may go ahead; otherwise why not. Blocks while the password hash waits for a slot (ADR 0021 point 8).</summary>
        private Checked Check(UserProfileData found, string password)
        {
            UserProfileData profile = found == null ? null : m_accounts.ReadFresh(found.ID);
            if (profile == null)
            {
                m_accounts.SpendUnknown();
                return new Checked(null, null, null);
            }

            // The password first, so that nothing about the account is decided for someone who does not know it.
            PasswordOutcome outcome = m_accounts.Verify(profile, password);
            switch (outcome)
            {
                case PasswordOutcome.Accepted:
                    break;
                case PasswordOutcome.Blocked:
                    return new Checked(null, profile.ID.ToString(), "the account is blocked");
                case PasswordOutcome.LegacyDenied:
                    return new Checked(null, profile.ID.ToString(), "the account has only a legacy password hash and legacy_password_hashes is deny");
                default:
                    return new Checked(null, profile.ID.ToString(), "wrong password");
            }

            // The verifier refuses the blocked markers already; stated again so this path cannot lose it.
            if (PasswordVerifier.IsBlocked(profile))
                return new Checked(null, profile.ID.ToString(), "the account is blocked");

            if (profile.GodLevel < m_settings.AdminMinGodLevel)
                return new Checked(null, profile.ID.ToString(), "god level " + profile.GodLevel + " is below admin_min_god_level " + m_settings.AdminMinGodLevel);

            return new Checked(profile, profile.ID.ToString(), null);
        }
    }
}
