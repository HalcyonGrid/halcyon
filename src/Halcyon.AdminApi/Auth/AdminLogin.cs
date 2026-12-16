using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Halcyon.AdminApi.Tokens;
using Halcyon.Security;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Communications;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>
    /// Where the admin API's login finds accounts: the user data layer of the process (the user server's),
    /// through four calls, the estate roles of an account and the scopes it was granted (ADR 0036). Built from a
    /// <see cref="UserProfileManager"/> by <see cref="From"/>; tests give it accounts in memory with the real password verifier.
    /// </summary>
    public sealed class AdminAccounts
    {
        private readonly Func<string, string, UserProfileData> m_findByName;
        private readonly Func<UUID, UserProfileData> m_readFresh;
        private readonly Func<UserProfileData, string, PasswordOutcome> m_verify;
        private readonly Action m_spendUnknown;
        private readonly Func<Guid, IReadOnlyList<EstateRole>> m_estateRoles;
        private readonly Func<Guid, IReadOnlyList<string>> m_grants;
        private readonly Func<string, string, string> m_unknownNameKey;

        /// <param name="findByName">The account with this first and last name, or null (a cached copy will do: only its id is used).</param>
        /// <param name="readFresh">The account as storage has it now, or null.</param>
        /// <param name="verify">Checks a password against the account and stores an upgrade (ADR 0021): <see cref="UserProfileManager.AuthenticatePassword"/>.</param>
        /// <param name="spendUnknown">Spends the time of a check, for a name that does not exist.</param>
        /// <param name="estateRoles">The estates the account owns or manages; null: none are looked up.</param>
        /// <param name="grants">The scopes the account was granted, read fresh at each login (ADR 0036); null: nobody was granted anything, so nobody can log in (deny by default).</param>
        /// <param name="unknownNameKey">The key a first and last name that is no account's is counted by: equal for the spellings the user table reads as one name; null: the in-process <see cref="NameFold.Key"/>.</param>
        public AdminAccounts(Func<string, string, UserProfileData> findByName, Func<UUID, UserProfileData> readFresh,
            Func<UserProfileData, string, PasswordOutcome> verify, Action spendUnknown, Func<Guid, IReadOnlyList<EstateRole>> estateRoles,
            Func<Guid, IReadOnlyList<string>> grants = null, Func<string, string, string> unknownNameKey = null)
        {
            m_findByName = findByName ?? throw new ArgumentNullException(nameof(findByName));
            m_readFresh = readFresh ?? throw new ArgumentNullException(nameof(readFresh));
            m_verify = verify ?? throw new ArgumentNullException(nameof(verify));
            m_spendUnknown = spendUnknown ?? throw new ArgumentNullException(nameof(spendUnknown));
            m_estateRoles = estateRoles ?? (_ => Array.Empty<EstateRole>());
            m_grants = grants ?? (_ => Array.Empty<string>());
            m_unknownNameKey = unknownNameKey ?? NameFold.Key;
        }

        /// <summary>The accounts of a process's user data layer, with the password verifier of ADR 0021.</summary>
        public static AdminAccounts From(UserProfileManager users, Func<Guid, IReadOnlyList<EstateRole>> estateRoles, Func<Guid, IReadOnlyList<string>> grants)
        {
            if (users == null)
                throw new ArgumentNullException(nameof(users));

            return new AdminAccounts(
                (first, last) => users.ReadUserProfile(first, last, true),   // a lookup that could not be made throws: the API answers 503, never "wrong password" or 404
                users.GetUserProfileFromStorage,
                (profile, password) =>
                {
                    users.AuthenticatePassword(profile, password, out PasswordOutcome outcome);
                    return outcome;
                },
                users.AuthenticateUnknownAccount,
                estateRoles,
                grants,
                users.UnknownNameKey);
        }

        internal UserProfileData FindByName(string first, string last)
        {
            return m_findByName(first, last);
        }

        internal string UnknownNameKey(string first, string last)
        {
            return m_unknownNameKey(first, last);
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

        /// <summary>The scopes the account was granted (as stored: not yet filtered to the ones the code knows).</summary>
        internal IReadOnlyList<string> GrantsOf(Guid userId)
        {
            return m_grants(userId) ?? Array.Empty<string>();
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
    /// verifier of ADR 0021, refuses blocked accounts and accounts that do not hold the scope <see cref="Scopes.AuthLogin"/>, hydrates
    /// the principal (the scopes the account was granted, less <c>auth:login</c>, and its estate roles) and issues a token with the
    /// session's sliding and absolute lifetimes. God level plays no part (ADR 0036). Throttled by name and address in the token store
    /// before the password is looked at. Every failure (no such name, a wrong password, a blocked account, no <c>auth:login</c>, a legacy hash refused) gets the same answer, no sooner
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

        /// <summary>
        /// The proxies whose forwarded-for header the login believes about who is calling (brief 35 stage 2: the process's <c>[UserServer] trusted_proxies</c>),
        /// so that the throttle counts the client and not the balancer. None by default: the connection's own address.
        /// </summary>
        public Halcyon.Framework.TrustedProxies TrustedProxies { get; set; } = Halcyon.Framework.TrustedProxies.None;

        /// <summary>
        /// The second factor, when the grid has it on (<c>[TwoFactor] enabled</c>); null leaves the login as it was. With it, a login whose password passed and that would otherwise succeed needs <c>code</c> too (a code
        /// or a recovery code; never a remembered computer's <c>mfa_hash</c>, which is a viewer's), checked through the same guess limits as the viewer login's (ADR 0051 decisions 12 and 14).
        /// </summary>
        public Halcyon.Framework.Communications.Services.AccountTwoFactor TwoFactor { get; set; }

        /// <summary>A copy with the switch off watches for confirmed rows another copy made (M1 of the C5 review); null when <see cref="TwoFactor"/> is set.</summary>
        public Halcyon.Framework.Communications.Services.TwoFactorSwitchWatch SwitchOffWatch { get; set; }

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

            /// <summary>With <see cref="Busy"/>: the caller's address already held its share of the slots (<c>[Security] login_max_pending_per_address</c>), while another address would have been let in. The answer is the same.</summary>
            public bool ByAddress { get; init; }

            /// <summary>The password was right, but a permission change of the account landed while the token was being issued, so the token was born revoked: nothing was issued, and the login should be tried again.</summary>
            public bool Raced { get; init; }

            /// <summary>The password was right and the account has a second factor, and no right <c>code</c> came with it: nothing was issued (ADR 0051 decision 14).</summary>
            public bool SecondFactorRequired { get; init; }

            /// <summary>The guess limits of the second factor refused the code (this address's or this account's); <see cref="RetryAfter"/> says for how long.</summary>
            public bool SecondFactorLocked { get; init; }

            /// <summary>The second factor could not be checked (the stored key cannot be opened, or the database did not answer): nothing was issued, never a login let through unasked.</summary>
            public bool SecondFactorUnavailable { get; init; }

            public TimeSpan RetryAfter { get; init; }

            public override string ToString()
            {
                return Issued != null ? "Outcome(issued " + Issued.Principal.TokenId + ")" : Throttled ? "Outcome(throttled)" : Busy ? "Outcome(busy)" : Raced ? "Outcome(raced)"
                    : SecondFactorRequired || SecondFactorLocked || SecondFactorUnavailable ? "Outcome(second factor)" : "Outcome(refused)";
            }
        }

        /// <exception cref="TokenStoreUnavailableException">The token store cannot be reached: the login is refused (fail closed).</exception>
        public async Task<Outcome> LoginAsync(string name, string password, IPAddress from, ITokenStore store, string code = null)
        {
            Stopwatch started = Stopwatch.StartNew();
            string address = from == null ? "an unknown address" : from.ToString();

            // A slot, held while the login is counted and its password checked, and given back before any wait: past the bound a login is
            // refused at once instead of holding a thread blocked on the hasher (review F10).
            // The slot is the address's too (the one the throttle counts, below): an address that holds its share of the slots is refused
            // without taking one from anyone else, with the same answer.
            LoginGate gate = CurrentGate;
            IDisposable slot = gate.TryEnter(from, out GateRefusal refusal);
            if (slot == null)
            {
                if (refusal == GateRefusal.AddressShare)
                {
                    if (gate.ShouldLogShareRefusal(out long skipped))
                        m_log.WarnFormat("[ADMIN API]: Refused a login from {0}: it already has {1} logins being checked, its share of the {2} the server checks at once ({3} more refused since the last of these lines).",
                            address, gate.PerAddress, gate.Capacity, skipped);
                    return new Outcome { Busy = true, ByAddress = true };
                }

                m_log.WarnFormat("[ADMIN API]: Refused a login from {0}: {1} logins are already being checked.", address, gate.Capacity);
                return new Outcome { Busy = true };
            }

            // The account the name resolves to (the user table's idea of a name: accents and case do not matter) is what the
            // throttle counts; looked up once, after the address has passed its own check, and used again by the check below. A name that
            // resolves to none is counted by the key the user table's collation gives it, so its spellings share a counter as an account's do.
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
                    if (found != null || parts.Length != 2)
                        return LoginSubject.For(found?.ID.Guid, name);   // an account, or a name no account can have (not two words): its in-process fold
                    return LoginSubject.ForNameKey(await Task.Run(() => m_accounts.UnknownNameKey(parts[0], parts[1])));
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

            // The second factor, only for a login that would otherwise succeed (the password is right and the account holds auth:login), so that a code is never spent on one that fails, and nothing is said of a
            // second factor to someone who does not know the password.
            Outcome secondFactor = await Task.Run(() => CheckTheSecondFactor(userId, code, from));
            if (secondFactor != null)
                return secondFactor;

            IReadOnlyList<EstateRole> roles = m_accounts.EstateRolesOf(userId);
            IReadOnlyList<string> scopes = account.Scopes;

            IssuedToken issued = await store.CreateAsync(new NewPrincipal
            {
                Kind = PrincipalKind.User,
                UserId = userId,
                UserName = profile.Name,
                Scopes = scopes,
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

        /// <summary>Null when the login goes on (no second factor on the account, or a right code or recovery code); otherwise the refusal. Blocks on the guess limits' counters.</summary>
        private Outcome CheckTheSecondFactor(Guid user, string code, IPAddress from)
        {
            Halcyon.Framework.Communications.Services.AccountTwoFactor factor = TwoFactor;
            if (factor == null)
            {
                // A copy with the switch off asks no code, so an account another copy has a second factor for must not get a token with the password alone (M1 of the C5 review).
                Halcyon.Framework.Communications.Services.TwoFactorSwitchWatch watch = SwitchOffWatch;
                if (watch == null)
                    return null;

                switch (watch.Check(user))
                {
                    case Halcyon.Framework.Communications.Services.SwitchOffVerdict.Clear:
                        return null;
                    case Halcyon.Framework.Communications.Services.SwitchOffVerdict.InUse:
                        m_log.ErrorFormat("[ADMIN API]: Refused a login as account {0}: it has a second factor and this copy of the user server has [TwoFactor] enabled off.", user);
                        return new Outcome { SecondFactorUnavailable = true };
                    default:
                        m_log.ErrorFormat("[ADMIN API]: Refused a login as account {0}: its second factor could not be looked at on a copy with [TwoFactor] enabled off.", user);
                        return new Outcome { SecondFactorUnavailable = true };
                }
            }

            try
            {
                if (!factor.IsOn(user))
                    return null;

                string typed = code?.Trim();
                if (String.IsNullOrEmpty(typed))
                {
                    m_log.InfoFormat("[ADMIN API]: Refused a login as account {0}: the account has a second factor and no code came with the password.", user);
                    return new Outcome { SecondFactorRequired = true };
                }

                Halcyon.Framework.Communications.Services.CodeCheck check = factor.Verify(user, typed, from);
                switch (check.Outcome)
                {
                    case Halcyon.Framework.Communications.Services.CodeOutcome.Accepted:
                    case Halcyon.Framework.Communications.Services.CodeOutcome.NotOn:
                        return null;
                    case Halcyon.Framework.Communications.Services.CodeOutcome.AcceptedRecovery:
                        m_log.InfoFormat("[ADMIN API]: Account {0} logged in with a recovery code.", user);
                        return null;
                    case Halcyon.Framework.Communications.Services.CodeOutcome.Wrong:
                        m_log.InfoFormat("[ADMIN API]: Refused a login as account {0}: a wrong second-factor code.", user);
                        return new Outcome { SecondFactorRequired = true };
                    case Halcyon.Framework.Communications.Services.CodeOutcome.Locked:
                    case Halcyon.Framework.Communications.Services.CodeOutcome.AddressRefused:
                        m_log.WarnFormat("[ADMIN API]: Refused a login as account {0}: too many wrong second-factor codes.", user);
                        return new Outcome { SecondFactorLocked = true, RetryAfter = check.RetryAfter };
                    default:
                        m_log.ErrorFormat("[ADMIN API]: The second factor of account {0} could not be checked ({1}); the login is refused.", user, check.Outcome);
                        return new Outcome { SecondFactorUnavailable = true };
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The type only: a message may quote a statement.
                m_log.ErrorFormat("[ADMIN API]: The second factor of account {0} could not be checked ({1}); the login is refused.", user, e.GetType().Name);
                return new Outcome { SecondFactorUnavailable = true };
            }
        }

        private readonly record struct Checked(UserProfileData Profile, string Known, string Reason, IReadOnlyList<string> Scopes = null);

        // A granted scope the code does not know (or may not hold) is named once per process, so a stray row does not fill the log.
        private static readonly HashSet<string> s_namedUnknown = new HashSet<string>(StringComparer.Ordinal);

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

            // What the account was granted, read after the password is right and after the issue floor (so a removal that revokes while this reads
            // is not missed). Logging in is a scope of its own: without it nothing else the account holds matters. God level is not looked at.
            IReadOnlyList<string> granted = m_accounts.GrantsOf(profile.ID.Guid);
            if (!granted.Contains(Scopes.AuthLogin, StringComparer.Ordinal))
                return new Checked(null, profile.ID.ToString(), "the account does not hold " + Scopes.AuthLogin);

            return new Checked(profile, profile.ID.ToString(), null, TokenScopes(profile.ID.Guid, granted));
        }

        /// <summary>
        /// The scopes a login's token carries: what the account was granted that an account may hold, less <c>auth:login</c> (checked, not
        /// carried). A granted scope the code does not know, or may not be held (<c>region:self</c>), is left out and named once in the log.
        /// </summary>
        private static IReadOnlyList<string> TokenScopes(Guid userId, IReadOnlyList<string> granted)
        {
            List<string> scopes = new List<string>();
            foreach (string scope in granted.Distinct(StringComparer.Ordinal))
            {
                if (String.Equals(scope, Scopes.AuthLogin, StringComparison.Ordinal))
                    continue;

                if (Scopes.AccountGrantable.Contains(scope, StringComparer.Ordinal))
                {
                    scopes.Add(scope);
                    continue;
                }

                // Only a name made of a scope's own characters is written out (the row could hold anything).
                string shown = Halcyon.Security.AdminScopes.LooksLikeAScope(scope) ? scope : "(a name that is not a scope's)";
                bool first;
                lock (s_namedUnknown)
                    first = s_namedUnknown.Add(shown);
                if (first)
                    m_log.WarnFormat("[ADMIN API]: Account {0} was granted the scope {1}, which this version does not know or does not allow an account to hold: ignored.", userId, shown);
            }

            return scopes.OrderBy(s => s, StringComparer.Ordinal).ToList();
        }
    }
}
