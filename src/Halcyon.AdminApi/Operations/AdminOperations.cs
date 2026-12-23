using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Jobs;
using Halcyon.AdminApi.Tokens;
using Halcyon.SharedStore;
using Microsoft.AspNetCore.Http;

namespace Halcyon.AdminApi.Operations
{
    /// <summary>The classes of the per-administrator rate limits (ADR 0037 decision 11), each its own <c>[AdminApi] rate_limit_*_per_minute</c> setting.</summary>
    public enum RateClass
    {
        Read,
        Write,
        Destructive,

        /// <summary>An alert reaches every agent: the spam route.</summary>
        Announce,

        /// <summary>The password check of a website's account jobs: the guessing route, with a budget of its own (ADR 0052 point 3).</summary>
        Authenticate,
    }

    /// <summary>
    /// What an operation is: a constant name for the audit line, its target (a region id or a process name, never text an operator typed), its rate class and,
    /// for a destructive one, what <c>confirm</c> must be and what was given. <c>File</c> is a content route's file name, already checked by <c>ContentFileName</c> (the audit line's one free-form field, safe because that set has no separator, space or control character); null otherwise. <c>Subject</c> is the id of the agent, owner or user the operation acts on (a kick, a
    /// teleport, a nuke, a blacklist entry that is an id), written to the audit line as <c>subject &lt;id&gt;</c>: an id, never a name or text.
    /// </summary>
    public sealed record OperationSpec(string Op, string Target, RateClass Rate, string ConfirmExpected = null, string ConfirmGiven = null, bool Idempotent = true, Guid? Subject = null, string File = null, bool AuditFirst = false);

    /// <summary>How an operation ended, as <see cref="AdminOperations.RunAsync"/> answers and records it.</summary>
    public sealed class OperationOutcome
    {
        private OperationOutcome()
        {
        }

        public int Status { get; private init; }

        /// <summary>The JSON body: an <see cref="ApiError"/> for a refusal, otherwise the operation's answer.</summary>
        public object Body { get; private init; }

        public string JobId { get; private init; }

        public string Location { get; private init; }

        /// <summary>The filter and counts a bulk operation puts on its audit line (<c>key=value</c> words, see <see cref="AdminAudit"/>); null for every other.</summary>
        public string AuditDetail { get; private init; }

        /// <summary>The id of a second account the operation acted on, which only the operation learns (<c>subject &lt;id&gt;</c> of the audit line when the operation's own <see cref="OperationSpec.Subject"/> is none): the partner an end of a partnership found.</summary>
        public Guid? AuditSubject { get; private init; }

        /// <summary>Runs after the answer has been sent and the idempotency record written: where a process stops itself (so the caller is answered, and a retry replays).</summary>
        public Action AfterResponse { get; private init; }

        public bool Succeeded
        {
            get { return Status >= 200 && Status < 300; }
        }

        public static OperationOutcome Ok(object body, Action afterResponse = null, string auditDetail = null, Guid? auditSubject = null)
        {
            return new OperationOutcome { Status = StatusCodes.Status200OK, Body = body, AfterResponse = afterResponse, AuditDetail = auditDetail, AuditSubject = auditSubject };
        }

        /// <summary><c>202 Accepted</c> with <c>Location: /v1/jobs/{id}</c> and the job's summary.</summary>
        public static OperationOutcome Accepted(JobDocument job)
        {
            return new OperationOutcome
            {
                Status = StatusCodes.Status202Accepted,
                Body = new JobAccepted(job.JobId, job.State, job.Kind, job.Target),
                JobId = job.JobId,
                Location = "/" + AdminApiServer.Version + "/jobs/" + job.JobId,
            };
        }

        public static OperationOutcome Refused(int status, string code, string message)
        {
            return new OperationOutcome { Status = status, Body = new ApiError(code, message) };
        }

        /// <summary>A refusal because a job holds the same exclusive key (<c>409</c>), with the running job's address.</summary>
        public static OperationOutcome Busy(string code, string message, string runningJobId)
        {
            return new OperationOutcome
            {
                Status = StatusCodes.Status409Conflict,
                Body = new ApiError(code, message + " The running job is " + runningJobId + "."),
                Location = "/" + AdminApiServer.Version + "/jobs/" + runningJobId,
            };
        }
    }

    /// <summary>
    /// The one path every typed operation of the admin API takes (ADR 0037): in this order, the confirmation of a destructive one (a refusal counts
    /// against nothing and records nothing), the <c>Idempotency-Key</c> (a repeat of a finished request is answered with the first answer and runs nothing),
    /// the per-administrator rate limit, the operation itself, the record of its answer, and the audit line. Registered as a service; a route gets it by
    /// parameter. Authentication and the one scope of the route are checked before the handler runs (<see cref="AccessRules"/>), not here.
    /// </summary>
    public sealed class AdminOperations
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const string IdempotencyKeyHeader = "Idempotency-Key";
        public const string ReplayHeader = "Idempotent-Replay";

        /// <summary><c>Idempotency-Record: not-stored</c>: the operation was done and answered, but the record that would replay the answer to a retry could not be kept.</summary>
        public const string RecordHeader = "Idempotency-Record";

        private static readonly Regex s_key = new Regex("^[A-Za-z0-9._~-]{8,64}\\z", RegexOptions.CultureInvariant);
        private static readonly JsonSerializerOptions s_json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        private static readonly TimeSpan s_window = TimeSpan.FromMinutes(1);

        private readonly AdminApiSettings m_settings;
        private readonly ITokenStore m_counters;
        private readonly IIdempotencyStore m_idempotency;

        public AdminOperations(AdminApiSettings settings, ITokenStore counters, IIdempotencyStore idempotency, JobStore jobs)
        {
            m_settings = settings ?? throw new ArgumentNullException(nameof(settings));
            m_counters = counters ?? throw new ArgumentNullException(nameof(counters));
            m_idempotency = idempotency ?? throw new ArgumentNullException(nameof(idempotency));
            Jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        }

        /// <summary>This process's jobs.</summary>
        public JobStore Jobs { get; }

        /// <summary>This process's run tag: <c>runId</c> in <c>GET /v1/process</c>, the prefix of every job id.</summary>
        public string Run
        {
            get { return Jobs.Run; }
        }

        public int LimitOf(RateClass rate)
        {
            switch (rate)
            {
                case RateClass.Read: return m_settings.RateLimitReadPerMinute;
                case RateClass.Write: return m_settings.RateLimitWritePerMinute;
                case RateClass.Destructive: return m_settings.RateLimitDestructivePerMinute;
                case RateClass.Authenticate: return m_settings.RateLimitAuthenticatePerMinute;
                default: return m_settings.RateLimitAnnouncePerMinute;
            }
        }

        /// <param name="body">The request's typed body (or null): hashed, so the same key with another body is <c>422 idempotency_key_reused</c>.</param>
        /// <param name="run">Does the work, after every check has passed; may start a job.</param>
        public async Task<IResult> RunAsync(HttpContext context, OperationSpec spec, object body, Func<Task<OperationOutcome>> run)
        {
            PrincipalDocument principal = context.Principal();
            if (principal == null)
                throw new InvalidOperationException("An operation route needs a token (RequireScope).");

            // A destructive route must carry its confirmation, and a route that does not say so must not be marked destructive: the test of decision 7
            // tries every marked route, and this makes the omission impossible, not only visible.
            bool marked = context.GetEndpoint()?.Metadata.GetMetadata<DestructiveRoute>() != null;
            if (marked != (spec.ConfirmExpected != null))
                throw new InvalidOperationException("The operation " + spec.Op + " is " + (marked ? "marked destructive but declares no confirmation." : "not marked destructive but declares a confirmation."));

            try
            {
                if (spec.ConfirmExpected != null)
                {
                    IResult refusal = Confirmation.Require(spec.ConfirmGiven, spec.ConfirmExpected);
                    if (refusal != null)
                    {
                        Audit(principal, spec, AuditOutcome.Refused);
                        return refusal;
                    }
                }

                string idempotencyKey = null;
                string bodyHash = null;
                string clientKey = spec.Idempotent ? context.Request.Headers[IdempotencyKeyHeader].ToString() : String.Empty;
                if (context.Request.Headers[IdempotencyKeyHeader].Count > 1 || (spec.Idempotent && clientKey.Length > 0 && !s_key.IsMatch(clientKey)))
                {
                    Audit(principal, spec, AuditOutcome.Refused);
                    return OperationErrors.BadRequest("Idempotency-Key must be 8 to 64 characters from letters, digits and . _ ~ -.");
                }

                if (spec.Idempotent && clientKey.Length > 0)
                {
                    // The target is the process's own name (or a region id): the same administrator, path and key reaching two processes that share a store is two requests (review fix 1).
                    idempotencyKey = Hash(principal.UserId.ToString("D") + "\n" + context.Request.Method + " " + context.Request.Path.Value + "\n" + spec.Target + "\n" + clientKey);
                    bodyHash = Hash(body == null ? String.Empty : JsonSerializer.Serialize(body, s_json));
                    IdempotencyRecord seen = await m_idempotency.TryReserveAsync(idempotencyKey, bodyHash);
                    if (seen != null)
                        return Replay(context, principal, spec, seen, bodyHash);
                }

                (bool allowed, TimeSpan retryAfter) = await Count(principal, spec.Rate);
                if (!allowed)
                {
                    if (idempotencyKey != null)
                        await TryRelease(idempotencyKey);
                    Audit(principal, spec, AuditOutcome.Refused);
                    context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                    return OperationErrors.Error(StatusCodes.Status429TooManyRequests, ApiError.TooManyRequests, "Too many requests of this kind; try again after the time in Retry-After.");
                }

                if (spec.AuditFirst)
                    Audit(principal, spec, AuditOutcome.Started);

                OperationOutcome outcome;
                try
                {
                    outcome = await run();
                }
                catch
                {
                    if (idempotencyKey != null)
                        await TryRelease(idempotencyKey);
                    Audit(principal, spec, AuditOutcome.Failed);
                    throw;
                }

                // From here the work has been done (or refused): a store that fails now must not turn the answer into "nothing was done". The answer is the operation's own; if only
                // its record could not be kept, a header says so (a retry with the same key would run again, which the caller can now know).
                string json = JsonSerializer.Serialize(outcome.Body, s_json);
                bool recorded = true;
                if (idempotencyKey != null)
                {
                    try
                    {
                        if (outcome.Succeeded)
                            await m_idempotency.CompleteAsync(idempotencyKey, bodyHash, outcome.Status, json, outcome.Location);
                        else
                            await m_idempotency.ReleaseAsync(idempotencyKey);
                    }
                    catch (Exception e) when (IsStoreFailure(e))
                    {
                        recorded = false;
                        m_log.WarnFormat("[ADMIN-API]: The answer of {0} was given, but its idempotency record could not be stored ({1}).", spec.Op, e.GetType().Name);
                    }
                }

                Audit(principal, spec, outcome.Succeeded ? AuditOutcome.Ok : AuditOutcome.Refused, outcome.JobId, outcome.AuditDetail, outcome.AuditSubject);
                if (!recorded && outcome.Succeeded)
                    context.Response.Headers[RecordHeader] = "not-stored";
                return Answer(context, outcome.Status, json, outcome.Location, outcome.AfterResponse);
            }
            catch (Exception e) when (IsStoreFailure(e))
            {
                Audit(principal, spec, AuditOutcome.Failed);
                return OperationErrors.Error(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "The store the API keeps its state in cannot be reached; nothing was done.");
            }
        }

        /// <summary>
        /// A read: counted against the <see cref="RateClass.Read"/> limit of the administrator (429 past it), and nothing else (reads are not audited: they
        /// change nothing, and a poll every few seconds would drown the audit line of an operation).
        /// </summary>
        public Task<IResult> ReadAsync(HttpContext context, Func<Task<IResult>> read)
        {
            return CountedAsync(context, RateClass.Read, read);
        }

        /// <summary>
        /// A route that is counted against a rate class and is neither an operation nor audited by this path (<see cref="ReadAsync"/>; the password check, which writes its own audit line with the outcomes of its own and ignores the
        /// <c>Idempotency-Key</c>): 429 with <c>Retry-After</c> past the limit of <paramref name="rate"/>, the API's usual 503 while the store that holds the counts is away, otherwise <paramref name="work"/>.
        /// </summary>
        public async Task<IResult> CountedAsync(HttpContext context, RateClass rate, Func<Task<IResult>> work)
        {
            PrincipalDocument principal = context.Principal();
            if (principal == null)
                throw new InvalidOperationException("A counted route needs a token (RequireScope).");

            try
            {
                (bool allowed, TimeSpan retryAfter) = await Count(principal, rate);
                if (!allowed)
                {
                    context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                    return OperationErrors.Error(StatusCodes.Status429TooManyRequests, ApiError.TooManyRequests, "Too many requests of this kind; try again after the time in Retry-After.");
                }

                return await work();
            }
            catch (Exception e) when (IsStoreFailure(e))
            {
                return OperationErrors.Error(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "The store the API keeps its state in cannot be reached.");
            }
        }

        private static void Audit(PrincipalDocument principal, OperationSpec spec, AuditOutcome outcome, string jobId = null, string detail = null, Guid? subject = null)
        {
            AdminAudit.Write(principal, spec.Op, spec.Target, outcome, jobId, file: spec.File, subject: spec.Subject ?? subject, detail: detail);
        }

        private static bool IsStoreFailure(Exception e)
        {
            return e is TokenStoreUnavailableException || e is SharedStoreUnavailableException || e is IdempotencyStoreFullException;
        }

        /// <summary>Frees a reservation as well as can be done: a store that is away leaves it to lapse (60 seconds), and the answer in hand is still given.</summary>
        private async Task TryRelease(string key)
        {
            try
            {
                await m_idempotency.ReleaseAsync(key);
            }
            catch (Exception e) when (IsStoreFailure(e))
            {
            }
        }

        private IResult Replay(HttpContext context, PrincipalDocument principal, OperationSpec spec, IdempotencyRecord seen, string bodyHash)
        {
            if (!String.Equals(seen.BodyHash, bodyHash, StringComparison.Ordinal))
            {
                Audit(principal, spec, AuditOutcome.Refused);
                return OperationErrors.Error(StatusCodes.Status422UnprocessableEntity, OperationErrors.IdempotencyKeyReused,
                    "This Idempotency-Key was used with a different request. Use a new key for a new request.");
            }

            if (!seen.Done)
            {
                context.Response.Headers.RetryAfter = "1";
                return OperationErrors.Error(StatusCodes.Status409Conflict, OperationErrors.RequestInProgress,
                    "A request with this Idempotency-Key is still being served; retry shortly and you will get its answer.");
            }

            Audit(principal, spec, AuditOutcome.Ok);
            context.Response.Headers[ReplayHeader] = "true";
            return Answer(context, seen.Status, seen.Body, seen.Location, null);
        }

        private static IResult Answer(HttpContext context, int status, string json, string location, Action afterResponse)
        {
            if (location != null)
                context.Response.Headers.Location = location;
            if (afterResponse != null)
            {
                // Runs once the answer has gone: on its own thread, so a process that stops itself does not do it inside the request.
                context.Response.OnCompleted(() =>
                {
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            afterResponse();
                        }
                        catch (Exception e)
                        {
                            m_log.ErrorFormat("[ADMIN-API]: An operation's follow-up failed with {0}:\n{1}", e.GetType().FullName, e.StackTrace);
                        }
                    });
                    return Task.CompletedTask;
                });
            }

            return Results.Text(json, "application/json; charset=utf-8", Encoding.UTF8, status);
        }

        private async Task<(bool Allowed, TimeSpan RetryAfter)> Count(PrincipalDocument principal, RateClass rate)
        {
            int limit = LimitOf(rate);
            if (limit <= 0)
                return (true, TimeSpan.Zero);

            // Per administrator (a service token carries its creator's id, so a token and its creator share one budget) and class.
            ThrottleCount count = await m_counters.IncrementThrottleAsync("adminrate:" + principal.UserId.ToString("N") + ":" + rate.ToString().ToLowerInvariant(), s_window);
            return (count.Count <= limit, count.RetryAfter);
        }

        private static string Hash(string text)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        }
    }
}
