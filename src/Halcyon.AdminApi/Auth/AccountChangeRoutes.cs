using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Operations;
using Halcyon.AdminApi.Tokens;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;
using LibreMetaverse;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>The body of <c>PUT /v1/users/{id}/name</c>: the account's names as <c>POST /v1/users</c> takes them (a <c>lastName</c> left out or empty is <c>Resident</c>), and the override of a reserved name pattern.</summary>
    public sealed record RenameAccountRequest(string FirstName, string LastName, bool? AllowReservedName = null);

    /// <summary>The answer of <c>PUT /v1/users/{id}/name</c>: whether the name changed, and the names as stored.</summary>
    public sealed record RenameAccountResult(bool Changed, string FirstName, string LastName, string Name);

    /// <summary>A region as the grid server knows it, for a home: its id and its handle (the place on the grid's map, as every home column of an account holds it).</summary>
    public sealed record HomeRegion(Guid Id, ulong Handle);

    /// <summary>The body of <c>PUT /v1/users/{id}/email</c>: an address, or null to clear it. The route reads the body itself, so that an <c>email</c> left out is told from one that is null.</summary>
    public sealed record SetEmailRequest(string Email);

    /// <summary>The answer of a change whose value the answer does not repeat (<c>PUT /v1/users/{id}/email</c>): whether anything changed.</summary>
    public sealed record ChangedResult(bool Changed);

    /// <summary>A position or a direction in the body of <c>PUT /v1/users/{id}/home</c>: three numbers, none left out.</summary>
    public sealed record HomeVector(double? X, double? Y, double? Z);

    /// <summary>The body of <c>PUT /v1/users/{id}/home</c>: the region's id, a position in it (x and y from 0 to 256, z from 0 to 10000) and, if wanted, the direction faced (default 1, 0, 0).</summary>
    public sealed record SetHomeRequest(Guid? RegionId, HomeVector Position, HomeVector LookAt = null);

    /// <summary>The answer of <c>PUT /v1/users/{id}/home</c>: whether the home changed, and the home as stored (the look-at normalised).</summary>
    public sealed record SetHomeResult(bool Changed, Guid RegionId, HomeVectorView Position, HomeVectorView LookAt);

    /// <summary>The body of <c>PUT /v1/users/{id}/preferences</c>: at least one of the two; one left out is kept as stored.</summary>
    public sealed record SetPreferencesRequest(bool? ImToEmail = null, bool? ListedInDirectory = null);

    /// <summary>The answer of <c>PUT /v1/users/{id}/preferences</c>: whether anything changed, and both preferences as they are now.</summary>
    public sealed record SetPreferencesResult(bool Changed, bool ImToEmail, bool ListedInDirectory);

    /// <summary>The body of <c>PUT /v1/users/{id}/partner</c>: the id of the other account.</summary>
    public sealed record SetPartnerRequest(Guid? PartnerId);

    /// <summary>The answer of <c>PUT /v1/users/{id}/partner</c>: whether anything changed, and the partner (the account asked for, also when the two were partners already).</summary>
    public sealed record SetPartnerResult(bool Changed, Guid PartnerId);

    /// <summary>The answer of <c>DELETE /v1/users/{id}/partner</c>: whether anything changed, and the partner the account had (null for none).</summary>
    public sealed record EndPartnerResult(bool Changed, Guid? FormerPartnerId);

    /// <summary>
    /// The routes that change what an account is (ADR 0052 point 5), served by the user server in the <c>users</c> group beside <see cref="AccountRoutes"/>: <c>PUT /v1/users/{id}/name</c>, <c>/email</c>, <c>/home</c> and
    /// <c>/preferences</c>, and <c>PUT</c> and <c>DELETE /v1/users/{id}/partner</c>, which change two accounts together (<see cref="MySQLAdminAccounts.SetPartner"/>, <see cref="MySQLAdminAccounts.EndPartner"/>). <b>The shared rules are here and in <see cref="MySQLAdminAccounts"/>'s locked read, so that every such route is made the same way:</b>
    /// <list type="bullet">
    /// <item>Scope <c>users:write</c>, rate class <see cref="RateClass.Write"/>, the audit line of <see cref="AdminOperations"/> (<c>op</c>, the account's id as <c>target</c>, <c>outcome</c>; never a name, an address or a value).</item>
    /// <item>Check order: a malformed id or body is <c>400</c> (nothing counted); then, in the one locked read that <c>PUT /v1/users/{id}/password</c> also takes, the account's existence (<c>404 user_not_found</c>), the takeover rule
    /// (<c>403 forbidden</c>, no scope named) and a soft-deleted account (<c>409 user_deleted</c>).</item>
    /// <item>A blocked account and an account with an in-world god level may be changed. The profile this process holds is dropped after a change (<see cref="UserProfileManager.ForgetProfile"/>). No token or session is ended.</item>
    /// <item>A database that cannot be reached is <c>503 unavailable</c> with nothing changed (<see cref="Run"/>).</item>
    /// <item>A <c>PUT</c> or <c>DELETE</c> sets a state: repeating it answers <c>changed: false</c>, and an <c>Idempotency-Key</c> is not needed.</item>
    /// <item>A route that changes two accounts applies the takeover rule to each row it changes, and the profile of each is dropped; the audit line's <c>target</c> is the account in the path and its <c>subject</c> the other.</item>
    /// </list>
    /// </summary>
    public static class AccountChangeRoutes
    {
        public const string RenameOp = "user.rename";
        public const string RenameOverrideOp = "user.rename.override-reserved-name";
        public const string EmailOp = "user.email";
        public const string HomeOp = "user.home";
        public const string PreferencesOp = "user.preferences";
        public const string PartnerOp = "user.partner";
        public const string PartnerEndOp = "user.partner-end";

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private const string RenameBodyMessage = "Give firstName and, if wanted, lastName and allowReservedName.";
        private const string EmailBodyMessage = "Give a JSON object with email only: an address of printable ASCII characters (one @ and a dotted domain, at most 250 characters), or null to clear it.";
        private const string HomeBodyMessage = "Give regionId (a region's id), position (x and y from 0 to 256, z from 0 to 10000) and, if wanted, lookAt (three numbers, not all zero).";
        private const string PreferencesBodyMessage = "Give imToEmail, listedInDirectory or both, each true or false.";
        private const string PartnerBodyMessage = "Give partnerId: the id of another account.";

        /// <param name="users">The process's user data layer: the profile it holds is dropped after a change.</param>
        /// <param name="accounts">The locked read and the writes.</param>
        /// <param name="names">The look-alike policy a new name is checked by and whose keys it claims.</param>
        /// <param name="homeRegion">The grid server's answer for a region by id (null when it knows none; it throws while the grid server does not answer): the user server's, asked as the login asks for a home region. Null here: the home route answers 503.</param>
        public static void Map(RouteGroupBuilder group, UserProfileManager users, MySQLAdminAccounts accounts, NameGuard names, Func<Guid, HomeRegion> homeRegion = null)
        {
            if (users == null)
                throw new ArgumentNullException(nameof(users));
            if (accounts == null)
                throw new ArgumentNullException(nameof(accounts));
            if (names == null)
                throw new ArgumentNullException(nameof(names));

            group.MapPut("/{id}/name", (string id, RenameAccountRequest body, HttpContext context, AdminOperations ops) => Rename(users, accounts, names, id, body, context, ops))
                .RequireScope(Scopes.UsersWrite)
                .WithName("renameAccount")
                .WithSummary("Renames an account: a first name and an optional last name as POST /v1/users takes them (1 to 32 characters each, NFC; a last name left out or empty is Resident; Resident in other letters is 400). The same name answers changed false; a change of case alone is stored with no look-alike or reserved check. A real rename is checked as a new name is: 409 name_taken (the column's collation), 409 name_unavailable (\"That name cannot be used.\": a look-alike of another account's name or a reserved pattern, one answer for both; allowReservedName lets a reserved pattern through and needs names:override, 403 without it). The old name's skeleton keys stay with the account. 409 user_online while the account is logged in (log it off first); 409 user_deleted for a soft-deleted account; 404 user_not_found; 403 when the account holds a scope the caller lacks. Ends no token. Region name lookups keep a cached copy with no fixed age bound; display names are fresh at once. Rate class write.")
                .Accepts<RenameAccountRequest>("application/json")
                .Produces<RenameAccountResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPut("/{id}/email", (string id, HttpContext context, AdminOperations ops) => SetEmail(users, accounts, id, context, ops))
                .RequireScope(Scopes.UsersWrite)
                .WithName("setAccountEmail")
                .WithSummary("Sets an account's email, or clears it with null: printable ASCII, one @, a dotted domain, at most 250 characters (400 otherwise, and 400 for the form of a deleted account's address); two accounts may share one. The answer says whether it changed and does not repeat the address; the same address is changed false. An account the website blocked by its salt stays blocked. 409 user_deleted for a soft-deleted account; 404 user_not_found; 403 when the account holds a scope the caller lacks. Ends no token. No region uses an email. Rate class write.")
                .Accepts<SetEmailRequest>("application/json")
                .Produces<ChangedResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPut("/{id}/home", (string id, SetHomeRequest body, HttpContext context, AdminOperations ops) => SetHome(users, accounts, homeRegion, id, body, context, ops))
                .RequireScope(Scopes.UsersWrite)
                .WithName("setAccountHome")
                .WithSummary("Sets an account's home: a region by id (the grid server is asked for it, as the login asks for a home region; 404 region_not_found when it knows none, 503 when it does not answer), a position in it (x and y from 0 to 256, z from 0 to 10000 metres) and an optional look-at (three finite numbers, not all zero; default 1, 0, 0; stored normalised). The numbers are kept to six significant digits. The answer is the home as stored; the same home is changed false. The columns written are the ones an in-world set home writes, and the later of the two wins. A region keeps its copy of the profile for up to five minutes, or while the resident stays in the region. 409 user_deleted for a soft-deleted account; 404 user_not_found; 403 when the account holds a scope the caller lacks. Ends no token. Rate class write.")
                .Accepts<SetHomeRequest>("application/json")
                .Produces<SetHomeResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPut("/{id}/preferences", (string id, SetPreferencesRequest body, HttpContext context, AdminOperations ops) => SetPreferences(users, accounts, id, body, context, ops))
                .RequireScope(Scopes.UsersWrite)
                .WithName("setAccountPreferences")
                .WithSummary("Sets an account's preferences: imToEmail (instant messages go to its email) and listedInDirectory, at least one of the two. One left out keeps its stored value, or the in-world default (messages to email on, listing off) when the account has no stored preferences. The answer is both as they are now; the same values are changed false. A region asks the user server for them at each use, so a change is seen at once. 409 user_deleted for a soft-deleted account; 404 user_not_found; 403 when the account holds a scope the caller lacks. Ends no token. Rate class write.")
                .Accepts<SetPreferencesRequest>("application/json")
                .Produces<SetPreferencesResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPut("/{id}/partner", (string id, SetPartnerRequest body, HttpContext context, AdminOperations ops) => SetPartner(users, accounts, id, body, context, ops))
                .RequireScope(Scopes.UsersWrite)
                .WithName("setAccountPartner")
                .WithSummary("Records a partnership: the website's statement that both residents agreed (the website collects and keeps each one's consent; the grid keeps the partnership and who recorded it). Sets each account's partner to the other in one transaction, both rows or neither. 400 when partnerId is the account itself or no id; 404 user_not_found when either account is missing (one answer, not saying which); 403 under the takeover rule on either account; 409 user_deleted when either is soft-deleted; 409 partner_taken when either has a partner other than the other (naming neither). Two accounts already partners answer changed false; a pair with one row written is completed. Ends no token. A region keeps its copy of a profile for up to five minutes, or while the account stays in the region, so a partner rez, a parcel's partner access and the estate owner's partner follow within that time. Rate class write.")
                .Accepts<SetPartnerRequest>("application/json")
                .Produces<SetPartnerResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapDelete("/{id}/partner", (string id, HttpContext context, AdminOperations ops) => EndPartner(users, accounts, id, context, ops))
                .RequireScope(Scopes.UsersWrite)
                .WithName("endAccountPartnership")
                .WithSummary("Ends a partnership on the word of one of the two: clears the account's partner and, when the partner's row points back, the partner's too, in one transaction. A partner whose row points at someone else is left alone; a partner that was deleted does not hold the account back. An account with no partner answers changed false and a null formerPartnerId. 404 user_not_found; 409 user_deleted for a soft-deleted account; 403 under the takeover rule on every row the call changes. Ends no token. A region keeps its copy of a profile for up to five minutes, or while the account stays in the region. Rate class write.")
                .Produces<EndPartnerResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        // ---- partner ----

        private static Task<IResult> SetPartner(UserProfileManager users, MySQLAdminAccounts accounts, string id, SetPartnerRequest body, HttpContext context, AdminOperations ops)
        {
            if (!AccessRoutes.TryUserId(id, out Guid userId))
                return Task.FromResult<IResult>(AccessRoutes.BadUserId());
            if (body == null || body.PartnerId == null || body.PartnerId.Value == Guid.Empty || body.PartnerId.Value == userId)
                return Task.FromResult<IResult>(OperationErrors.BadRequest(PartnerBodyMessage));

            Guid partnerId = body.PartnerId.Value;
            IReadOnlyList<string> held = AccessRoutes.Held(context.Principal());
            return Run(users, context, ops, userId, PartnerOp, () => accounts.SetPartner(userId, partnerId, held), change => new SetPartnerResult(change.Changed, partnerId), subject: partnerId);
        }

        private static Task<IResult> EndPartner(UserProfileManager users, MySQLAdminAccounts accounts, string id, HttpContext context, AdminOperations ops)
        {
            if (!AccessRoutes.TryUserId(id, out Guid userId))
                return Task.FromResult<IResult>(AccessRoutes.BadUserId());

            IReadOnlyList<string> held = AccessRoutes.Held(context.Principal());
            return Run(users, context, ops, userId, PartnerEndOp, () => accounts.EndPartner(userId, held), change => new EndPartnerResult(change.Changed, change.PartnerId));
        }

        // ---- email ----

        private static async Task<IResult> SetEmail(UserProfileManager users, MySQLAdminAccounts accounts, string id, HttpContext context, AdminOperations ops)
        {
            if (!AccessRoutes.TryUserId(id, out Guid userId))
                return AccessRoutes.BadUserId();

            // Read by hand: an email left out is no email null, which clears it. Nothing here is logged or echoed.
            (bool valid, string email) = await ReadEmail(context);
            if (!valid)
                return OperationErrors.BadRequest(EmailBodyMessage);

            IReadOnlyList<string> held = AccessRoutes.Held(context.Principal());
            return await Run(users, context, ops, userId, EmailOp, () => accounts.SetEmail(userId, held, email), change => new ChangedResult(change.Changed));
        }

        /// <summary>
        /// The one member <c>email</c> of a JSON object: a string (the rule of a new account's email, and not the form of a deleted account's address) or null, which is an empty <c>Email</c> (clear it). Not valid for anything else: no JSON, no
        /// object, a member left out, one it does not know, one given twice, an empty string, a value that is no address.
        /// </summary>
        private static async Task<(bool Valid, string Email)> ReadEmail(HttpContext context)
        {
            string email = null;
            JsonDocument document;
            try
            {
                document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            }
            catch (JsonException)
            {
                return (false, null);
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    return (false, null);

                bool seen = false;
                try
                {
                    foreach (JsonProperty member in document.RootElement.EnumerateObject())
                    {
                        if (seen || !String.Equals(member.Name, "email", StringComparison.OrdinalIgnoreCase))
                            return (false, null);
                        seen = true;

                        if (member.Value.ValueKind == JsonValueKind.Null)
                        {
                            email = String.Empty;
                        }
                        else if (member.Value.ValueKind == JsonValueKind.String)
                        {
                            email = member.Value.GetString();
                            // IsValidEmail is true for none, which the route spells null; and the deleted form is the grid's own marker.
                            if (String.IsNullOrEmpty(email) || !AccountRules.IsValidEmail(email) || AccountRules.IsDeletedEmailForm(email))
                                return (false, null);
                        }
                        else
                        {
                            return (false, null);
                        }
                    }
                }
                catch (InvalidOperationException)
                {
                    // A string that cannot be read as text (an unpaired surrogate).
                    return (false, null);
                }

                return (seen, email);
            }
        }

        // ---- home ----

        private static Task<IResult> SetHome(UserProfileManager users, MySQLAdminAccounts accounts, Func<Guid, HomeRegion> homeRegion, string id, SetHomeRequest body, HttpContext context, AdminOperations ops)
        {
            if (!AccessRoutes.TryUserId(id, out Guid userId))
                return Task.FromResult<IResult>(AccessRoutes.BadUserId());
            float x = 0, y = 0, z = 0;
            if (body == null || body.RegionId == null || body.RegionId.Value == Guid.Empty || !TryVector(body.Position, 256, 256, 10000, out x, out y, out z, direction: false))
                return Task.FromResult<IResult>(OperationErrors.BadRequest(HomeBodyMessage));

            float lookX = 1, lookY = 0, lookZ = 0;
            if (body.LookAt != null && !TryVector(body.LookAt, 0, 0, 0, out lookX, out lookY, out lookZ, direction: true))
                return Task.FromResult<IResult>(OperationErrors.BadRequest(HomeBodyMessage));

            Guid regionId = body.RegionId.Value;
            IReadOnlyList<string> held = AccessRoutes.Held(context.Principal());
            HomeRegion region = null;
            return Run(users, context, ops, userId, HomeOp, () =>
            {
                // The order of every account change first (404, 403, 409), and the grid server asked outside the write's locks: it can take its time-out.
                AccountChange look = accounts.Precheck(userId, held);
                if (look.Outcome != AccountOutcome.Done)
                    return look;

                if (homeRegion == null)
                    throw new InvalidOperationException("This process has no grid server to ask.");
                region = homeRegion(regionId);
                if (region == null)
                    return AccountChange.Of(AccountOutcome.RegionNotFound);

                return accounts.SetHome(userId, held, new AccountHome(region.Handle, region.Id, x, y, z, lookX, lookY, lookZ));
            }, change => new SetHomeResult(change.Changed, region.Id, new HomeVectorView(x, y, z), new HomeVectorView(lookX, lookY, lookZ)));
        }

        /// <summary>
        /// Three numbers, none left out, finite, kept to six significant digits (what the home columns read back). A position is inside 0 to <paramref name="maxX"/>, 0 to <paramref name="maxY"/> and 0 to <paramref name="maxZ"/>; a
        /// <paramref name="direction"/> is any three numbers that are not all zero, returned as the unit vector (scaled by the largest first, so that a very large or very small number is still a direction).
        /// </summary>
        private static bool TryVector(HomeVector vector, double maxX, double maxY, double maxZ, out float x, out float y, out float z, bool direction)
        {
            x = y = z = 0;
            if (vector == null || vector.X == null || vector.Y == null || vector.Z == null)
                return false;

            double a = vector.X.Value, b = vector.Y.Value, c = vector.Z.Value;
            if (!Double.IsFinite(a) || !Double.IsFinite(b) || !Double.IsFinite(c))
                return false;

            if (direction)
            {
                double largest = Math.Max(Math.Abs(a), Math.Max(Math.Abs(b), Math.Abs(c)));
                if (largest == 0)
                    return false;
                a /= largest;
                b /= largest;
                c /= largest;
                double length = Math.Sqrt(a * a + b * b + c * c);
                a /= length;
                b /= length;
                c /= length;
            }
            else if (a < 0 || a > maxX || b < 0 || b > maxY || c < 0 || c > maxZ)
            {
                return false;
            }

            x = AccountHome.SixDigits((float)a);
            y = AccountHome.SixDigits((float)b);
            z = AccountHome.SixDigits((float)c);
            return true;
        }

        // ---- preferences ----

        private static Task<IResult> SetPreferences(UserProfileManager users, MySQLAdminAccounts accounts, string id, SetPreferencesRequest body, HttpContext context, AdminOperations ops)
        {
            if (!AccessRoutes.TryUserId(id, out Guid userId))
                return Task.FromResult<IResult>(AccessRoutes.BadUserId());
            if (body == null || (body.ImToEmail == null && body.ListedInDirectory == null))
                return Task.FromResult<IResult>(OperationErrors.BadRequest(PreferencesBodyMessage));

            IReadOnlyList<string> held = AccessRoutes.Held(context.Principal());
            return Run(users, context, ops, userId, PreferencesOp, () => accounts.SetPreferences(userId, held, body.ImToEmail, body.ListedInDirectory),
                change => new SetPreferencesResult(change.Changed, change.Preferences.ImToEmail, change.Preferences.ListedInDirectory));
        }

        // ---- name ----

        private static Task<IResult> Rename(UserProfileManager users, MySQLAdminAccounts accounts, NameGuard names, string id, RenameAccountRequest body, HttpContext context, AdminOperations ops)
        {
            if (!AccessRoutes.TryUserId(id, out Guid userId))
                return Task.FromResult<IResult>(AccessRoutes.BadUserId());
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest(RenameBodyMessage));

            PrincipalDocument caller = context.Principal();

            // The override of a reserved name needs a scope of its own, and a request that asks for it without holding it is refused whatever the name and whether or not the account is there.
            if (body.AllowReservedName == true && !caller.HasScope(Scopes.NamesOverride))
            {
                AdminAudit.Write(caller, RenameOp, userId.ToString("D"), AuditOutcome.Refused);
                return Task.FromResult<IResult>(OperationErrors.Error(StatusCodes.Status403Forbidden, ApiError.Forbidden, "allowReservedName needs the " + Scopes.NamesOverride + " scope, so nothing was changed."));
            }

            // The names are read as a new account's are, and the answer says which field is wrong and what it must be, never the value.
            switch (AccountCreation.ReadNames(body.FirstName, body.LastName, out string firstName, out string lastName))
            {
                case AccountCreationOutcome.BadFirstName:
                    return Task.FromResult<IResult>(OperationErrors.BadRequest("firstName must be " + AccountRules.MinNameLength + " to " + AccountRules.MaxNameLength + " letters, marks and digits of any script (no space, no dot, no colon)."));
                case AccountCreationOutcome.BadLastName:
                    return Task.FromResult<IResult>(OperationErrors.BadRequest("lastName must be " + AccountRules.MinNameLength + " to " + AccountRules.MaxNameLength + " letters, marks and digits of any script (no space, no colon), or left out for a single-name account."));
            }

            bool allowReserved = body.AllowReservedName == true;
            IReadOnlyList<string> held = AccessRoutes.Held(caller);
            return Run(users, context, ops, userId, RenameOp, () => accounts.Rename(userId, held, firstName, lastName, names, allowReserved), change =>
            {
                if (change.ReservedNameOverridden)
                    AdminAudit.Write(caller, RenameOverrideOp, userId.ToString("D"), AuditOutcome.Ok);
                return new RenameAccountResult(change.Changed, firstName, lastName, firstName + " " + lastName);
            });
        }

        /// <summary>
        /// The one path of an account change: counted in the write rate class and audited as <paramref name="op"/> by <see cref="AdminOperations.RunAsync"/>, <paramref name="change"/> run off the request's thread, every refusal of
        /// <see cref="AccountOutcome"/> one answer (<c>404</c>, <c>403</c> naming no scope, <c>409 user_deleted</c>, and the route's own conflicts), the profile this process holds dropped after a change, and a database that fails
        /// <c>503</c> with the exception's type in the log and nothing in the answer. <paramref name="answer"/> makes the success body from the change (and may write the route's own extra audit line). <paramref name="subject"/> is the id of a
        /// second account the request names, for the audit line.
        /// </summary>
        internal static async Task<IResult> Run(UserProfileManager users, HttpContext context, AdminOperations ops, Guid userId, string op, Func<AccountChange> change, Func<AccountChange, object> answer, Guid? subject = null)
        {
            try
            {
                return await ops.RunAsync(context, new OperationSpec(op, userId.ToString("D"), RateClass.Write, Idempotent: false, Subject: subject), null, async () =>
                {
                    AccountChange result = await Task.Run(change);
                    OperationOutcome refusal = Refusal(result.Outcome);
                    if (refusal != null)
                        return refusal;

                    // A copy of the profile this process keeps (a region's, or a user server with profile_cache_seconds) must not outlive the change.
                    if (result.Changed)
                    {
                        users.ForgetProfile(new UUID(userId));
                        if (result.PartnerId != null)
                            users.ForgetProfile(new UUID(result.PartnerId.Value));
                    }

                    // The other account of a change of two is learned by the change (an end of a partnership), and goes to the audit line as its subject.
                    return OperationOutcome.Ok(answer(result), auditSubject: result.Changed ? result.PartnerId : null);
                });
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The type only: a data layer's message can quote its statement or its connection.
                m_log.ErrorFormat("[ADMIN API]: An account change ({0}) failed with {1}; nothing was changed.", op, e.GetType().FullName);
                return AuthRoutes.Unavailable();
            }
        }

        /// <summary>The answer to an outcome that is no success; null for <see cref="AccountOutcome.Done"/>.</summary>
        private static OperationOutcome Refusal(AccountOutcome outcome)
        {
            switch (outcome)
            {
                case AccountOutcome.Done:
                    return null;
                case AccountOutcome.NotFound:
                    return OperationOutcome.Refused(StatusCodes.Status404NotFound, ApiErrors.UserNotFound, "No account has that id.");
                case AccountOutcome.Escalation:
                    return OperationOutcome.Refused(StatusCodes.Status403Forbidden, ApiError.Forbidden, "The token does not hold every scope this account holds, so nothing was changed.");
                case AccountOutcome.Deleted:
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.UserDeleted, "The account is deleted, so nothing was changed. Undo the delete first (set a password, then unblock).");
                case AccountOutcome.Online:
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.UserOnline, "The account is logged in, so its name was not changed. Log it off first (POST /v1/users/{id}/logoff).");
                case AccountOutcome.PasswordWouldBeLost:
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.PasswordWouldBeLost, "The account is blocked and holds only a legacy password hash, which an address that is empty or longer than 32 characters cannot keep blocked without losing it, so nothing was changed. Unblock the account first, or set a password.");
                case AccountOutcome.NameTaken:
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.NameTaken, "An account with that name exists already.");
                case AccountOutcome.PartnerTaken:
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.PartnerTaken, "One of the two accounts has a partner already, so nothing was changed.");
                case AccountOutcome.RegionNotFound:
                    return OperationOutcome.Refused(StatusCodes.Status404NotFound, ApiErrors.RegionNotFound, "The grid knows no region with that id, so nothing was changed.");
                case AccountOutcome.NameUnavailable:
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.NameUnavailable, "That name cannot be used.");
                default:
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.InvalidRequest, "The change was refused, so nothing was changed.");
            }
        }
    }
}
