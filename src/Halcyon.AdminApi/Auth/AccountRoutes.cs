using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.AdminApi.Tokens;
using Halcyon.Security;
using LibreMetaverse;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>
    /// The account routes of <c>/v1/users</c> (ADR 0020 point 1, handoff brief 11 stage 1), mapped into the <c>users</c> group the access routes already use
    /// (<see cref="AccessRoutes.Groups"/>'s <c>alsoOnUsers</c>): create an account, read and search accounts, set a password, block, unblock and soft-delete.
    /// Served where <c>auth</c> is. <b>Not here, on purpose:</b> god level (an in-world power that is no part of this API, ADR 0036), and any scope: an account is made with
    /// none, and access is <c>/v1/users/{id}/scopes</c>.
    ///
    /// <para><b>Every write is a use of someone's power over an account</b>, so each asks the framework's <see cref="AdminScopes.EscalationByTakingOver"/>: a caller
    /// that lacks a scope the account holds is refused (<c>403 forbidden</c>, nothing changed). The check is made inside the write's own transaction, against
    /// the grants as they are written (<see cref="MySQLAdminAccounts"/>). What a caller holds is <see cref="AccessRoutes.Held"/>: a login holds <c>auth:login</c>,
    /// a service token does not, so a service token cannot manage an account that can log in. A password change, a block and a delete end the account's tokens
    /// (<see cref="PrincipalInvalidation.User"/>), and the answer says only what is true about that (<c>revocation</c>); a block or delete is refused with
    /// <c>409 last_holder</c> when the account is the only one that counts as a holder of a scope.</para>
    ///
    /// <para>Creating an account and hashing a password cost one Argon2id hash, so they take a slot of the login gate (the viewer login's, <see cref="LoginGate.Shared"/>)
    /// and are refused with <c>503</c> and <c>Retry-After</c> past it. No value of a request is ever logged: an audit line names the account by id.</para>
    /// </summary>
    public static class AccountRoutes
    {
        public const string Tag = "users";

        private const string RevokedNote = "The account's tokens were revoked, service tokens it made included.";
        private const string RecordedNote = "The token store could not take the revocation just now. It is recorded and applied as soon as the store answers (seconds); until then the account's old tokens still work.";
        private const string FailedNote = "Revoking the account's tokens FAILED (this process's log says why): they are still valid. Revoke them by hand with POST /v1/tokens/revoke-all.";
        private const string NoStoreNote = "This process has no token store, so no token was revoked here: revoke the account's tokens with POST /v1/tokens/revoke-all on a process that has one.";

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>Maps the account routes into <paramref name="group"/> (the <c>users</c> group, or a nested group of it).</summary>
        /// <param name="users">The process's user data layer: where an account is made (the console's <c>create user</c> goes through the same <see cref="UserProfileManager.AddUser(string, string, string, string, uint, uint)"/>) and its password hashed.</param>
        /// <param name="accounts">Reads, and the transactional writes that decide who can use an account.</param>
        /// <param name="clock">Only for tests: the clock of the password statistics' cache (5 seconds).</param>
        /// <param name="passwordStats">Where <c>GET /v1/users/password-stats</c> reads its counts; the users layer's own (<see cref="UserProfileManager.GetPasswordStats"/>) when null.</param>
        public static void Map(RouteGroupBuilder group, UserProfileManager users, MySQLAdminAccounts accounts, Func<PasswordStats> passwordStats = null, TimeProvider clock = null)
        {
            if (users == null)
                throw new ArgumentNullException(nameof(users));
            if (accounts == null)
                throw new ArgumentNullException(nameof(accounts));

            group.WithTags(Tag);

            group.MapPost("", (CreateAccountRequest body, HttpContext context) => Create(users, accounts, body, context))
                .RequireScope(Scopes.UsersWrite)
                .WithName("createAccount")
                .WithSummary("Creates an account (a first name of 1 to 32 letters, marks and digits of any script, NFC, no space, dot or colon, and an optional last name of the same kind that may hold a dot: when it is left out or empty the account is a single-name account and its last name is Resident, a password of 8 to 128 characters, an optional email and start region) with its starting inventory, as the console's create user does. It holds no scope. 409 name_taken when the name is in use; 409 name_unavailable (the message is That name cannot be used.) when its confusable skeleton is another account's user name's or it matches a reserved name pattern, unless allowReservedName is true and the token holds names:override (a look-alike of an existing name is never let through).")
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status409Conflict,
                    StatusCodes.Status503ServiceUnavailable);

            group.MapGet("", (string name, string email, int? offset, int? limit) => Search(accounts, name, email, offset, limit))
                .RequireScope(Scopes.UsersRead)
                .WithName("searchAccounts")
                .WithSummary("Accounts, a page at a time (limit 1 to 200, default 50; offset 0 to 100000), ordered by name. name is a first or last name's beginning, or a first and a last name's beginnings; email is the exact address; both narrow. Never a password or a hash.")
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status503ServiceUnavailable);

            // Literal beside {id}: the literal wins, and "password-stats" is no account's id.
            // A full-table aggregate: a read of the read rate class, and the answer is kept for PasswordStatsCache.Window, so a caller within its limit cannot make the database run it every time.
            PasswordStatsCache stats = new PasswordStatsCache(passwordStats ?? users.GetPasswordStats, clock ?? TimeProvider.System);
            group.MapGet("/password-stats", (HttpContext context, Halcyon.AdminApi.Operations.AdminOperations ops) => ops.ReadAsync(context, async () => (IResult)await Stats(stats)))
                .RequireScope(Scopes.UsersRead)
                .WithName("getPasswordStats")
                .WithSummary("How many accounts are in each state of the password migration (ADR 0021 point 7): Argon2id, legacy-only (and how many of those have no salt), blocked, and the total. Five counts: nothing about any account. A read (rate-limited as one); the answer may be up to 5 seconds old.")
                .Produces<PasswordStatsView>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapGet("/{id}", (string id) => Get(accounts, id))
                .RequireScope(Scopes.UsersRead)
                .WithName("getAccount")
                .WithSummary("One account by id.")
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                    StatusCodes.Status503ServiceUnavailable);

            group.MapPut("/{id}/password", (string id, SetPasswordRequest body, HttpContext context) => SetPassword(users, accounts, id, body, context))
                .RequireScope(Scopes.UsersWrite)
                .WithName("setAccountPassword")
                .WithSummary("Sets an account's password (Argon2id) and revokes its tokens. The caller must hold every scope the account holds (403 otherwise). A blocked account stays blocked. Answers nothing secret.")
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                    StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/block", (string id, HttpContext context) => Block(users, accounts, id, context))
                .RequireScope(Scopes.UsersWrite)
                .WithName("blockAccount")
                .WithSummary("Blocks an account: it cannot log in, and its tokens are revoked. The caller must hold every scope the account holds (403 otherwise); 409 last_holder when the account is the only holder that counts of a scope. Safe to repeat.")
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                    StatusCodes.Status409Conflict, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/unblock", (string id, HttpContext context) => Unblock(users, accounts, id, context))
                .RequireScope(Scopes.UsersWrite)
                .WithName("unblockAccount")
                .WithSummary("Unblocks an account. The caller must hold every scope the account holds (403 otherwise). 409 password_required when the block cannot be undone (no Argon2id hash is stored: set a password first). Safe to repeat.")
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                    StatusCodes.Status409Conflict, StatusCodes.Status503ServiceUnavailable);

            group.MapDelete("/{id}", (string id, HttpContext context) => Delete(users, accounts, id, context))
                .RequireScope(Scopes.UsersWrite)
                .WithName("deleteAccount")
                .WithSummary("Soft-deletes an account: blocked for good, its password and email replaced, its tokens revoked; every row and the name are kept. The same refusals as block.")
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                    StatusCodes.Status409Conflict, StatusCodes.Status503ServiceUnavailable);
        }

        // ---- create ----

        private static async Task<Results<Created<AccountView>, JsonHttpResult<ApiError>>> Create(UserProfileManager users, MySQLAdminAccounts accounts, CreateAccountRequest body,
            HttpContext context)
        {
            // No value is repeated in an answer: only which field is wrong and what it must be.
            if (body == null)
                return Invalid("Give firstName and password (and, if wanted, lastName, email, startRegionX and startRegionY).");

            PrincipalDocument caller = context.Principal();
            // The override for a reserved name needs a scope of its own, and the request that asks for it without holding it is refused whatever the name: the answer says nothing about the name.
            if (body.AllowReservedName == true && !caller.HasScope(Scopes.NamesOverride))
            {
                m_log.Info(AccessRoutes.AuditLine(caller, "user.create", null, Scopes.NamesOverride, null, "refused: the override of a reserved name needs a scope the caller lacks"));
                return AuthRoutes.Error(StatusCodes.Status403Forbidden, ApiError.Forbidden, "allowReservedName needs the " + Scopes.NamesOverride + " scope, so nothing was created.");
            }

            // Names are stored composed (NFC): a client may send the decomposed spelling.
            string firstName = AccountRules.NormalizeName(body.FirstName);
            if (!AccountRules.IsValidFirstName(firstName))
                return Invalid("firstName must be " + AccountRules.MinNameLength + " to " + AccountRules.MaxNameLength + " letters, marks and digits of any script (no space, no dot, no colon).");

            // A first name alone is a single-name account: the last name is the placeholder Resident, which the viewers hide (brief 62). A last name that looks like the placeholder (in other letters, or with
            // letters from another script) is refused, so "first resident" cannot pose as the single-name "first"; the refusal names neither.
            string lastName = AccountRules.StoredLastName(AccountRules.NormalizeName(body.LastName));
            if (!AccountRules.IsValidName(lastName) || AccountRules.IsResidentLookalike(lastName))
                return Invalid("lastName must be " + AccountRules.MinNameLength + " to " + AccountRules.MaxNameLength + " letters, marks and digits of any script (no space, no colon), or left out for a single-name account.");
            if (!AccountRules.IsValidPassword(body.Password))
                return Invalid("password must be " + AccountRules.MinPasswordLength + " to " + AccountRules.MaxPasswordLength + " characters with no control character.");
            if (!AccountRules.IsValidEmail(body.Email))
                return Invalid("email must be an address of printable ASCII with one @ and a dotted domain, at most " + AccountRules.MaxEmailLength + " characters, or left out.");

            uint regionX = body.StartRegionX ?? AccountRules.DefaultStartRegion;
            uint regionY = body.StartRegionY ?? AccountRules.DefaultStartRegion;
            if (regionX > AccountRules.MaxRegionCoordinate || regionY > AccountRules.MaxRegionCoordinate)
                return Invalid("startRegionX and startRegionY must be 0 to " + AccountRules.MaxRegionCoordinate + ".");

            // The look-alike policy (handoff brief 62, part B): an explicit check first, before the Argon2id hash is paid for. A name that matches a reserved pattern may be made by a caller that holds the override
            // and asks for it; a look-alike of another account's name never. One code and one message for both refusals: nothing says which rule, which pattern or which account it was.
            string canonical = AccountRules.CanonicalUserName(firstName, lastName);
            bool overridden = false;
            if (users.Names != null)
            {
                // The name in use (whatever its case, accents and width: the column's collation) keeps the answer the API always gave, whatever the policy says of it.
                if (await Task.Run(() => users.GetUserProfile(firstName, lastName) != null))
                {
                    Audit(caller, "user.create", null, "refused: name in use");
                    return AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.NameTaken, "An account with that name exists already.");
                }

                NameVerdict verdict = await Task.Run(() => users.Names.Check(NameSet.Account, canonical));
                if (verdict == NameVerdict.Reserved && body.AllowReservedName == true)
                {
                    overridden = true;
                    verdict = await Task.Run(() => users.Names.Check(NameSet.Account, canonical, null, true));
                }

                if (users.Names.Refuses(verdict))
                {
                    Audit(caller, "user.create", null, "refused: name unavailable");
                    return NameUnavailable();
                }
            }

            // The Argon2id hash is the cost: past the gate's bound the request is refused at once, as a login is.
            IDisposable slot = LoginGate.Shared.TryEnter();
            if (slot == null)
                return Busy(context);

            UUID id;
            bool inventoryCreated = true;
            NameVerdict refusal = NameVerdict.Allowed;
            try
            {
                id = await Task.Run(() =>
                {
                    UUID made = users.AddUser(firstName, lastName, body.Password, body.Email ?? String.Empty, regionX, regionY, UUID.Random(), overridden, out bool created, out NameVerdict why);
                    inventoryCreated = created;
                    refusal = why;
                    return made;
                });
            }
            catch (Exception e)
            {
                // The type only: a message may quote a statement. The account row may exist without its inventory; the name is then taken (409) until an operator deals with it.
                m_log.ErrorFormat("[ADMIN API]: Creating an account failed ({0}); the log of the user data layer says more. The account may exist without its starting inventory.", e.GetType().Name);
                Audit(caller, "user.create", null, "failed");
                return AuthRoutes.Error(StatusCodes.Status500InternalServerError, ApiError.InternalError, "The account could not be created; the error is in the server's log.");
            }
            finally
            {
                slot.Dispose();
            }

            if (id == UUID.Zero && refusal != NameVerdict.Allowed)
            {
                // The check above passed and the claim lost a race with another creation of a look-alike.
                Audit(caller, "user.create", null, "refused: name unavailable");
                return NameUnavailable();
            }

            if (id == UUID.Zero)
            {
                // AddUser refuses a name in use and also answers zero for a failed insert: which one it was is told by whether the name exists now.
                bool taken = await Task.Run(() => users.GetUserProfile(firstName, lastName) != null);
                Audit(caller, "user.create", null, taken ? "refused: name in use" : "failed");
                return taken
                    ? AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.NameTaken, "An account with that name exists already.")
                    : AuthRoutes.Error(StatusCodes.Status500InternalServerError, ApiError.InternalError, "The account could not be created; the error is in the server's log.");
            }

            AccountRow row = await Task.Run(() => accounts.Find(id.Guid));
            Audit(caller, "user.create", id.Guid, inventoryCreated ? "created" : "created, inventory pending");
            if (overridden)
                Audit(caller, "user.create.override-reserved-name", id.Guid, "created although its name matches a reserved pattern, with " + Scopes.NamesOverride);
            if (row == null)
                return AuthRoutes.Error(StatusCodes.Status500InternalServerError, ApiError.InternalError, "The account was created but could not be read back.");

            // The account exists even when its starting inventory could not be made: the first login builds it, so this is a 201, not a failure.
            AccountView view = AccountView.Of(row);
            return TypedResults.Created("/" + AdminApiServer.Version + "/users/" + id.Guid.ToString("D"), inventoryCreated ? view : view with { Inventory = "pending" });
        }

        // ---- reads ----

        private static async Task<Results<Ok<AccountListResult>, JsonHttpResult<ApiError>>> Search(MySQLAdminAccounts accounts, string name, string email, int? offset, int? limit)
        {
            int skip = offset ?? 0;
            int take = limit ?? AccessRoutes.DefaultPage;
            if (skip < 0 || skip > MySQLAdminAccounts.MaxOffset || take < 1 || take > MySQLAdminAccounts.MaxPage)
                return Invalid("offset must be 0 to " + MySQLAdminAccounts.MaxOffset + " and limit from 1 to " + MySQLAdminAccounts.MaxPage + ".");
            if (name != null && (name.Trim().Length == 0 || name.Length > MySQLAdminAccounts.MaxSearchLength || name.Any(char.IsControl)))
                return Invalid("name must be one or two words of at most " + MySQLAdminAccounts.MaxSearchLength + " characters, or left out.");
            if (email != null && (email.Length == 0 || email.Length > MySQLAdminAccounts.MaxSearchLength || email.Any(char.IsControl)))
                return Invalid("email must be an address of at most " + MySQLAdminAccounts.MaxSearchLength + " characters, or left out.");

            // One more than the page, to know whether there is a next one.
            IReadOnlyList<AccountRow> rows = await Task.Run(() => accounts.Search(name, email, skip, take + 1));
            return TypedResults.Ok(new AccountListResult(rows.Take(take).Select(AccountView.Of).ToList(), skip, take, rows.Count > take ? skip + take : null));
        }

        private static async Task<Results<Ok<PasswordStatsView>, JsonHttpResult<ApiError>>> Stats(PasswordStatsCache stats)
        {
            PasswordStats counts;
            try
            {
                counts = await stats.GetAsync();
            }
            catch (Exception e)
            {
                // The type, not the message: a data layer's message can quote its connection.
                m_log.ErrorFormat("[ADMIN API]: Reading the password statistics failed with {0}.", e.GetType().FullName);
                counts = null;
            }

            if (counts == null)
                return AuthRoutes.Error(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "The password statistics could not be read.");
            return TypedResults.Ok(new PasswordStatsView(counts.Argon2id, counts.LegacyOnly, counts.UnsaltedLegacy, counts.Blocked, counts.Total));
        }

        /// <summary>
        /// The password statistics are one aggregate over the whole <c>users</c> table, so the answer is kept for <see cref="Window"/> and one caller at a time computes it (the rest wait for
        /// that answer instead of each running their own). A failed or empty read is not kept. The bound on how stale an answer may be is <see cref="Window"/>, per process, so it holds
        /// across copies of the user server (ADR 0032).
        /// </summary>
        internal sealed class PasswordStatsCache
        {
            public static readonly TimeSpan Window = TimeSpan.FromSeconds(5);

            private readonly Func<PasswordStats> m_read;
            private readonly TimeProvider m_clock;
            private readonly System.Threading.SemaphoreSlim m_gate = new System.Threading.SemaphoreSlim(1, 1);
            private readonly object m_lock = new object();
            private PasswordStats m_value;
            private DateTimeOffset m_at;

            public PasswordStatsCache(Func<PasswordStats> read, TimeProvider clock)
            {
                m_read = read ?? throw new ArgumentNullException(nameof(read));
                m_clock = clock ?? throw new ArgumentNullException(nameof(clock));
            }

            private PasswordStats Fresh()
            {
                lock (m_lock)
                    return m_value != null && m_clock.GetUtcNow() - m_at < Window ? m_value : null;
            }

            public async Task<PasswordStats> GetAsync()
            {
                PasswordStats value = Fresh();
                if (value != null)
                    return value;

                await m_gate.WaitAsync();
                try
                {
                    value = Fresh();
                    if (value != null)
                        return value;

                    value = await Task.Run(m_read);
                    if (value != null)
                    {
                        lock (m_lock)
                        {
                            m_value = value;
                            m_at = m_clock.GetUtcNow();
                        }
                    }
                    return value;
                }
                finally
                {
                    m_gate.Release();
                }
            }
        }

        private static async Task<Results<Ok<AccountView>, JsonHttpResult<ApiError>>> Get(MySQLAdminAccounts accounts, string id)
        {
            if (!AccessRoutes.TryUserId(id, out Guid userId))
                return AccessRoutes.BadUserId();

            AccountRow row = await Task.Run(() => accounts.Find(userId));
            return row == null ? AccessRoutes.UserNotFound() : TypedResults.Ok(AccountView.Of(row));
        }

        // ---- password ----

        private static async Task<Results<Ok<AccountActionResult>, JsonHttpResult<ApiError>>> SetPassword(UserProfileManager users, MySQLAdminAccounts accounts, string id,
            SetPasswordRequest body, HttpContext context)
        {
            if (!AccessRoutes.TryUserId(id, out Guid userId))
                return AccessRoutes.BadUserId();
            if (body == null || !AccountRules.IsValidPassword(body.Password))
                return Invalid("password must be " + AccountRules.MinPasswordLength + " to " + AccountRules.MaxPasswordLength + " characters with no control character.");

            PrincipalDocument caller = context.Principal();
            IReadOnlyList<string> held = AccessRoutes.Held(caller);

            // Refused before the hash is paid for (the write checks again, under lock).
            IReadOnlyList<string> lacking = await Task.Run(() => accounts.LacksToTakeOver(userId, held));
            if (lacking == null)
                return AccessRoutes.UserNotFound();
            if (lacking.Count > 0)
                return Refused(caller, "user.password", userId, lacking);

            IDisposable slot = LoginGate.Shared.TryEnter();
            if (slot == null)
                return Busy(context);

            string phc;
            string placeholder;
            try
            {
                string password = body.Password;
                (phc, placeholder) = await Task.Run(() =>
                {
                    users.Passwords.HashNewPassword(password, out string hash, out string marker);
                    return (hash, marker);
                });
            }
            finally
            {
                slot.Dispose();
            }

            AccountChange change = await Task.Run(() => accounts.SetPassword(userId, held, phc, placeholder));
            return await Answer(caller, "user.password", userId, change, revoke: true, "password set", users, accounts);
        }

        // ---- block, unblock, delete ----

        private static async Task<Results<Ok<AccountActionResult>, JsonHttpResult<ApiError>>> Block(UserProfileManager users, MySQLAdminAccounts accounts, string id, HttpContext context)
        {
            if (!AccessRoutes.TryUserId(id, out Guid userId))
                return AccessRoutes.BadUserId();

            PrincipalDocument caller = context.Principal();
            IReadOnlyList<string> held = AccessRoutes.Held(caller);
            AccountChange change = await Task.Run(() => accounts.Block(userId, held));

            // Revoked even when the account was blocked already: a block the website wrote does not end tokens, and this one is the operator saying it should.
            return await Answer(caller, "user.block", userId, change, revoke: true, "blocked", users, accounts);
        }

        private static async Task<Results<Ok<AccountActionResult>, JsonHttpResult<ApiError>>> Unblock(UserProfileManager users, MySQLAdminAccounts accounts, string id, HttpContext context)
        {
            if (!AccessRoutes.TryUserId(id, out Guid userId))
                return AccessRoutes.BadUserId();

            PrincipalDocument caller = context.Principal();
            IReadOnlyList<string> held = AccessRoutes.Held(caller);
            AccountChange change = await Task.Run(() => accounts.Unblock(userId, held));

            // Letting someone in revokes nothing: tokens made before the block were revoked then.
            return await Answer(caller, "user.unblock", userId, change, revoke: false, "unblocked", users, accounts);
        }

        private static async Task<Results<Ok<AccountActionResult>, JsonHttpResult<ApiError>>> Delete(UserProfileManager users, MySQLAdminAccounts accounts, string id, HttpContext context)
        {
            if (!AccessRoutes.TryUserId(id, out Guid userId))
                return AccessRoutes.BadUserId();

            PrincipalDocument caller = context.Principal();
            IReadOnlyList<string> held = AccessRoutes.Held(caller);
            AccountChange change = await Task.Run(() => accounts.SoftDelete(userId, held));
            return await Answer(caller, "user.delete", userId, change, revoke: true, "deleted", users, accounts);
        }

        // ---- answers ----

        private static async Task<Results<Ok<AccountActionResult>, JsonHttpResult<ApiError>>> Answer(PrincipalDocument caller, string op, Guid userId, AccountChange change,
            bool revoke, string did, UserProfileManager users, MySQLAdminAccounts accounts)
        {
            switch (change.Outcome)
            {
                case AccountOutcome.NotFound:
                    return AccessRoutes.UserNotFound();
                case AccountOutcome.Escalation:
                    return Refused(caller, op, userId, change.Lacking);
                case AccountOutcome.GodAccount:
                    Audit(caller, op, userId, "refused: in-world god account");
                    return AuthRoutes.Error(StatusCodes.Status403Forbidden, ApiError.Forbidden,
                        "This account has an in-world god level, so its password is not set through the API: it is managed on the server (the console's reset user password) until a scope for it exists. Nothing was changed.");
                case AccountOutcome.LastHolder:
                    Audit(caller, op, userId, "refused: last holder of " + (AdminScopes.LooksLikeAScope(change.LastHolderOf) ? change.LastHolderOf : "(not a scope name)"));
                    return AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.LastHolder,
                        "This account is the only one that can log in and holds " + (AdminScopes.LooksLikeAScope(change.LastHolderOf) ? change.LastHolderOf : "a scope")
                        + ", and a scope must keep a holder, so nothing was changed. Grant it to another account that can log in first.");
                case AccountOutcome.NeedsPassword:
                    Audit(caller, op, userId, "refused: no password to restore");
                    return AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.PasswordRequired,
                        "The password this account had was lost when it was blocked (or it was deleted), so it cannot be unblocked as it is: set a password with PUT /v1/users/{id}/password, then unblock.");
            }

            // A copy of the profile kept in this process (a region's, or a user server with profile_cache_seconds) must not outlive the change.
            users.ForgetProfile(new UUID(userId));
            (bool revoked, string revocation, string note) = revoke ? Revoke(userId) : (false, "not_needed", null);
            Audit(caller, op, userId, (change.Changed ? did : "already as asked") + "; revocation " + revocation);

            AccountRow row = await Task.Run(() => accounts.Find(userId));
            string state = row == null ? "unknown" : row.Blocked ? "blocked" : "active";
            return TypedResults.Ok(new AccountActionResult(userId, change.Changed, state, revoked, revocation, note));
        }

        /// <summary>Revokes the account's tokens and says only what is true: <c>applied</c> (the marker is in the token store), <c>recorded</c>, <c>failed</c> or <c>no_store</c>.</summary>
        private static (bool Revoked, string Revocation, string Note) Revoke(Guid userId)
        {
            switch (PrincipalInvalidation.User(new UUID(userId), "account changed"))
            {
                case RevocationOutcome.Applied: return (true, "applied", RevokedNote);
                case RevocationOutcome.Recorded: return (false, "recorded", RecordedNote);
                case RevocationOutcome.NoStore: return (false, "no_store", NoStoreNote);
                default: return (false, "failed", FailedNote);
            }
        }

        private static JsonHttpResult<ApiError> Invalid(string message)
        {
            return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest, message);
        }

        /// <summary>The one refusal of a look-alike or reserved name: it names neither the rule nor the pattern nor the other name.</summary>
        private static JsonHttpResult<ApiError> NameUnavailable()
        {
            return AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.NameUnavailable, "That name cannot be used.");
        }

        private static JsonHttpResult<ApiError> Busy(HttpContext context)
        {
            context.Response.Headers.RetryAfter = "1";
            return AuthRoutes.Unavailable();
        }

        /// <summary>The caller lacks a scope the account holds: <c>403 forbidden</c>, nothing changed, and none of the scopes named in the answer.</summary>
        private static JsonHttpResult<ApiError> Refused(PrincipalDocument caller, string op, Guid userId, IReadOnlyList<string> lacking)
        {
            m_log.Info(AccessRoutes.AuditLine(caller, op, userId, String.Join(",", lacking), null, "refused: the account holds scopes the caller does not"));
            return AuthRoutes.Error(StatusCodes.Status403Forbidden, ApiError.Forbidden,
                "The token does not hold every scope this account holds, so nothing was changed.");
        }

        private static void Audit(PrincipalDocument caller, string op, Guid? target, string outcome)
        {
            m_log.Info(AccessRoutes.AuditLine(caller, op, target, null, null, outcome));
        }
    }
}
