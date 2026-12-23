using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Halcyon.AdminApi.Operations;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>
    /// What <see cref="CredentialsRoutes"/> needs of the user server: whether the check is on (the viewer login's throttle is), the check itself (<see cref="CredentialCheck"/>, which shares one function with the sign-in page), and the proxies
    /// whose forwarded-address header is believed about who the caller is (<c>[UserServer] trusted_proxies</c>, as the admin login's address is read).
    /// </summary>
    public sealed class CredentialsControl
    {
        public Func<bool> Enabled { get; set; }

        public Func<CredentialRequest, CredentialAnswer> Check { get; set; }

        public TrustedProxies TrustedProxies { get; set; } = TrustedProxies.None;
    }

    /// <summary>The body of <c>POST /v1/users/credentials:check</c>: the text the visitor typed as the name (read as the viewer's login reads it), the password, a code of the second factor (a code of the app, or a recovery code) when the account has one, and the visitor's address as the website saw it.</summary>
    public sealed record CredentialsCheckRequest(string Name, string Password, string Code, string Address);

    /// <summary><c>result</c> is <c>good</c> (with <c>userId</c>, <c>firstName</c>, <c>lastName</c> as stored, and <c>recoveryCode</c> true when the second factor was a recovery code), <c>second_factor</c> or <c>refused</c>: the last two carry nothing else.</summary>
    public sealed record CredentialsCheckAnswer(string Result, Guid? UserId, string FirstName, string LastName, bool? RecoveryCode);

    /// <summary>
    /// <c>POST /v1/users/credentials:check</c> (ADR 0052 point 4), served by the user server in the <c>users</c> group: a website asks whether a resident's password (and, where the account has one, second factor) is right, under the viewer login's
    /// own throttle, gate and two-factor rule (<see cref="CredentialCheck"/>), and is told <c>good</c>, <c>second_factor</c> or <c>refused</c>, which is one answer for every reason about the account. It gives no access to the account: no token, session
    /// or scope, even for an account that may log in to the API, and it is no login (no last login, no history row, no terms).
    /// <list type="bullet">
    /// <item>Scope <c>users:authenticate</c>, granted one by one; rate class <see cref="RateClass.Authenticate"/>, counted whatever the result, and counting nothing for a request the route cannot use.</item>
    /// <item>The viewer login's throttle off, or the rate class <c>0</c>: <c>409 password_check_off</c>, before the body is read.</item>
    /// <item>An <c>Idempotency-Key</c> is ignored, and nothing of the request is kept: not in the idempotency record, not in a log. The audit line (<c>op user.credentials-check</c>) says the outcome and the account's id or <c>-</c>, never a name, a password, a code or an address.</item>
    /// <item>An address that is the caller's own is accepted and counted, with a log warning at most once an hour per token: every visitor then shares one count.</item>
    /// </list>
    /// </summary>
    public static class CredentialsRoutes
    {
        public const string Op = "user.credentials-check";

        /// <summary>How long the warning about a visitor's address that is the caller's own is held back, per token.</summary>
        public static readonly TimeSpan OwnAddressWarningInterval = TimeSpan.FromHours(1);

        private const int WarnedTokensCap = 4096;

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly JsonSerializerOptions s_json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

        private const string BodyMessage = "Give a JSON object with name, password and address (strings) and, if wanted, code (a string), and no other member.";
        private const string AddressMessage = "address must be the visitor's address, an IPv4 or IPv6 address as text, with no leading zero in a part of an IPv4 address: not unspecified, multicast or broadcast.";

        /// <param name="clock">Only for tests: the clock of the hour between two warnings.</param>
        public static void Map(RouteGroupBuilder group, CredentialsControl control, TimeProvider clock = null)
        {
            if (control == null || control.Enabled == null || control.Check == null)
                throw new ArgumentNullException(nameof(control));

            ConcurrentDictionary<string, DateTimeOffset> warned = new ConcurrentDictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            TimeProvider time = clock ?? TimeProvider.System;

            group.MapPost("/credentials:check", (HttpContext context, AdminOperations ops) => Check(control, warned, time, context, ops))
                .RequireScope(Scopes.UsersAuthenticate)
                .WithName("checkCredentials")
                .WithSummary("Checks a resident's password for a website, through the viewer login's own gate and two-factor rule, reading the viewer login's throttle counters (by account and by address) and never writing them, with counters of its own and a ceiling of wrong passwords per account an hour from every address together: the body is { name, password, code?, address }, name the text the visitor typed (First Last, First.Last, or one word for a single-name account), address the visitor's. 200 result good (userId, firstName and lastName as stored, recoveryCode true when a recovery code was spent), second_factor (the password is right and the account has a second factor: send the code with the password again) or refused (every other reason about the account, in one answer: an unknown name, a wrong password, a blocked or deleted account, a limit, a locked second factor, a field no visitor typed). 400 for a body or an address it cannot use (nothing counted); 409 password_check_off while [Security] throttle_viewer_logins is false or the rate class is 0; 503 when the account could not be looked up. Gives no access to the account, is no login, ignores an Idempotency-Key and stores nothing of the request. Scope users:authenticate (granted one by one), rate class authenticate.")
                .Accepts<CredentialsCheckRequest>("application/json")
                .Produces<CredentialsCheckAnswer>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status409Conflict,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static async Task<IResult> Check(CredentialsControl control, ConcurrentDictionary<string, DateTimeOffset> warned, TimeProvider time, HttpContext context, AdminOperations ops)
        {
            // Before the body is read, and about no account: with no throttle the check would be unlimited, so it is off.
            if (!control.Enabled())
                return OperationErrors.Error(StatusCodes.Status409Conflict, OperationErrors.PasswordCheckOff,
                    "The password check is off: [Security] throttle_viewer_logins is false, so a check would be unlimited.");
            // A rate class of 0 is "no limit" everywhere else; for the password check it would be an unlimited oracle, so it is off.
            if (ops.LimitOf(RateClass.Authenticate) == 0)
                return OperationErrors.Error(StatusCodes.Status409Conflict, OperationErrors.PasswordCheckOff,
                    "The password check is off: [AdminApi] rate_limit_authenticate_per_minute is 0, so a check would be unlimited.");

            // The body is read by hand, so that nothing is bound, kept or echoed before the switch has been asked, and so that a member the route does not take (firstName, lastName) is a 400.
            CredentialsCheckRequest body = await ReadBody(context);
            if (body == null)
                return OperationErrors.BadRequest(BodyMessage);
            if (!TryVisitorAddress(body.Address, out IPAddress visitor))
                return OperationErrors.BadRequest(AddressMessage);

            // Counted against the authenticate class whatever the result; a request that failed to parse above counted nothing.
            return await ops.CountedAsync(context, RateClass.Authenticate, () => Run(control, warned, time, context, body, visitor));
        }

        private static async Task<IResult> Run(CredentialsControl control, ConcurrentDictionary<string, DateTimeOffset> warned, TimeProvider time, HttpContext context, CredentialsCheckRequest body, IPAddress visitor)
        {
            Tokens.PrincipalDocument caller = context.Principal();
            WarnIfTheCallersOwn(control, warned, time, context, caller, visitor);

            CredentialAnswer answer;
            try
            {
                // An Argon2id check: off the request's thread. The gate bounds how many run at once.
                answer = await Task.Run(() => control.Check(new CredentialRequest(body.Name, body.Password, body.Code, visitor)));
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The type only: a message could quote what was typed. The answer says nothing about the account.
                m_log.ErrorFormat("[ADMIN API]: A password check failed with {0}.", e.GetType().FullName);
                answer = new CredentialAnswer(CredentialResult.Unavailable);
            }

            string target = answer.Account == null ? "-" : answer.Account.Value.ToString("D");
            switch (answer.Result)
            {
                case CredentialResult.Good:
                    AdminAudit.WriteWord(caller, Op, target, answer.RecoveryCode ? "good-recovery-code" : "good");
                    LoginMetrics.RecordCredentialCheck("good");
                    return Json(StatusCodes.Status200OK, new CredentialsCheckAnswer("good", answer.Account, answer.FirstName, answer.LastName, answer.RecoveryCode ? true : null));
                case CredentialResult.SecondFactor:
                    AdminAudit.WriteWord(caller, Op, target, "second-factor");
                    LoginMetrics.RecordCredentialCheck("second_factor");
                    return Json(StatusCodes.Status200OK, new CredentialsCheckAnswer("second_factor", null, null, null, null));
                case CredentialResult.Refused:
                    AdminAudit.WriteWord(caller, Op, target, "refused");
                    LoginMetrics.RecordCredentialCheck("refused");
                    return Json(StatusCodes.Status200OK, new CredentialsCheckAnswer("refused", null, null, null, null));
                default:
                    AdminAudit.WriteWord(caller, Op, target, "unavailable");
                    LoginMetrics.RecordCredentialCheck("unavailable");
                    return AuthRoutes.Unavailable();
            }
        }

        private static IResult Json(int status, CredentialsCheckAnswer answer)
        {
            return Results.Text(JsonSerializer.Serialize(answer, s_json), "application/json; charset=utf-8", Encoding.UTF8, status);
        }

        // ---- the body ----

        /// <summary>The request, or null when the body is no JSON object of the four members (name, password, address strings; code a string or null; nothing else, no member twice).</summary>
        private static async Task<CredentialsCheckRequest> ReadBody(HttpContext context)
        {
            JsonDocument document;
            try
            {
                document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            }
            catch (JsonException)
            {
                return null;
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    return null;

                string name = null, password = null, code = null, address = null;
                bool hasName = false, hasPassword = false, hasCode = false, hasAddress = false;
                try
                {
                    foreach (JsonProperty member in document.RootElement.EnumerateObject())
                    {
                        if (String.Equals(member.Name, "name", StringComparison.OrdinalIgnoreCase))
                            Take(member, ref hasName, ref name, nullable: false);
                        else if (String.Equals(member.Name, "password", StringComparison.OrdinalIgnoreCase))
                            Take(member, ref hasPassword, ref password, nullable: false);
                        else if (String.Equals(member.Name, "address", StringComparison.OrdinalIgnoreCase))
                            Take(member, ref hasAddress, ref address, nullable: false);
                        else if (String.Equals(member.Name, "code", StringComparison.OrdinalIgnoreCase))
                            Take(member, ref hasCode, ref code, nullable: true);
                        else
                            return null;
                    }
                }
                catch (FormatException)
                {
                    return null;
                }
                catch (InvalidOperationException)
                {
                    // A string that cannot be read as text (an unpaired surrogate).
                    return null;
                }

                return hasName && hasPassword && hasAddress ? new CredentialsCheckRequest(name, password, code, address) : null;
            }
        }

        private static void Take(JsonProperty member, ref bool seen, ref string value, bool nullable)
        {
            if (seen)
                throw new FormatException();
            seen = true;
            if (member.Value.ValueKind == JsonValueKind.Null && nullable)
            {
                value = null;
                return;
            }

            if (member.Value.ValueKind != JsonValueKind.String)
                throw new FormatException();
            value = member.Value.GetString();
            if (value == null)
                throw new FormatException();
        }

        // ---- the visitor's address ----

        /// <summary>
        /// The address as an address a visitor has: text of an IPv4 address in four parts, or an IPv6 address, with no scope, port, brackets or spaces; an IPv4 address in IPv6 form is the IPv4 address (one spelling, one counter). Loopback and private
        /// addresses are accepted. Unspecified, multicast and broadcast are not: no visitor has one (the sign-in page counts a missing address as broadcast, so it is here as well).
        /// </summary>
        internal static bool TryVisitorAddress(string text, out IPAddress address)
        {
            address = null;
            if (String.IsNullOrEmpty(text) || text.Length > 45)
                return false;
            foreach (char c in text)
            {
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F') || c == ':' || c == '.';
                if (!ok)
                    return false;
            }

            if (!IPAddress.TryParse(text, out IPAddress parsed))
                return false;
            if (parsed.AddressFamily == AddressFamily.InterNetwork && (text.Count(c => c == '.') != 3 || text.Contains(':')))
                return false;
            // A part of an IPv4 address with a leading zero is read as octal by some software and as decimal by other: one spelling, one counter, so there is no such spelling here.
            if (HasLeadingZeroPart(text))
                return false;
            if (parsed.AddressFamily != AddressFamily.InterNetwork && parsed.AddressFamily != AddressFamily.InterNetworkV6)
                return false;

            if (parsed.IsIPv4MappedToIPv6)
                parsed = parsed.MapToIPv4();
            if (parsed.Equals(IPAddress.Any) || parsed.Equals(IPAddress.IPv6Any) || parsed.Equals(IPAddress.Broadcast))
                return false;
            byte[] bytes = parsed.GetAddressBytes();
            if (parsed.AddressFamily == AddressFamily.InterNetwork ? bytes[0] >= 224 && bytes[0] <= 239 : bytes[0] == 0xff)
                return false;

            address = parsed;
            return true;
        }

        private static bool HasLeadingZeroPart(string text)
        {
            if (!text.Contains('.'))
                return false;
            string dotted = text.Substring(text.LastIndexOf(':') + 1);
            foreach (string part in dotted.Split('.'))
            {
                if (part.Length > 1 && part[0] == '0')
                    return true;
            }

            return false;
        }

        /// <summary>
        /// When the visitor's address is the address the request came from (the website's own, as the API sees it behind the trusted proxies), every visitor of that website shares one count, so a stranger can lock any resident out of the
        /// website's sign-in for the window. It is accepted; the log says so at most once an hour per token (by its identifier), and never names an address.
        /// </summary>
        private static void WarnIfTheCallersOwn(CredentialsControl control, ConcurrentDictionary<string, DateTimeOffset> warned, TimeProvider time, HttpContext context, Tokens.PrincipalDocument caller, IPAddress visitor)
        {
            IPAddress peer = AuthRoutes.ClientAddress(context, control.TrustedProxies);
            if (peer == null)
                return;
            if (peer.IsIPv4MappedToIPv6)
                peer = peer.MapToIPv4();
            if (!peer.Equals(visitor))
                return;

            DateTimeOffset now = time.GetUtcNow();
            if (warned.Count >= WarnedTokensCap)
            {
                foreach (string stale in warned.Where(p => now - p.Value >= OwnAddressWarningInterval).Select(p => p.Key).ToList())
                    warned.TryRemove(stale, out _);
            }

            bool say = false;
            warned.AddOrUpdate(caller.TokenId, _ =>
            {
                say = true;
                return now;
            }, (_, last) =>
            {
                if (now - last >= OwnAddressWarningInterval || now < last)
                {
                    say = true;
                    return now;
                }

                return last;
            });

            if (say)
                m_log.WarnFormat("[ADMIN API]: The address given for a password check by token {0} is the address the request came from, so every visitor of that website shares one count and a stranger can lock any resident out of its sign-in for the window. Give the visitor's own address. This is said at most once an hour per token.", caller.TokenId);
        }
    }
}
