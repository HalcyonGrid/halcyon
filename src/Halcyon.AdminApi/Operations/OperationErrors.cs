using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Halcyon.AdminApi.Operations
{
    /// <summary>
    /// The error codes of the typed operations (ADR 0037 decision 12), next to <see cref="ApiError"/>'s own and the access routes'. Public, because
    /// the simulator's route groups (it sees the scenes, the library does not: ADR 0031) answer with them too. Every answer is
    /// <c>{ "error", "message" }</c>; a message never carries a token, a secret, an operator-typed name or an exception's text.
    /// </summary>
    public static class OperationErrors
    {
        public const string InvalidRequest = "invalid_request";
        public const string ConfirmationRequired = "confirmation_required";
        public const string ConfirmationMismatch = "confirmation_mismatch";
        public const string IdempotencyKeyReused = "idempotency_key_reused";

        /// <summary>A request with this <c>Idempotency-Key</c> is still being served: try again shortly (the answer will then be the first's).</summary>
        public const string RequestInProgress = "request_in_progress";
        public const string StaleRun = "stale_run";
        public const string RegionNotFound = "region_not_found";
        public const string AgentNotFound = "agent_not_found";

        /// <summary>The region has no object part with that id.</summary>
        public const string ObjectNotFound = "object_not_found";
        public const string JobNotFound = "job_not_found";
        public const string NotCancellable = "not_cancellable";

        /// <summary>The countdown is over and the process will stop: it can no longer be cancelled (<c>409</c>).</summary>
        public const string JobCommitted = "job_committed";
        public const string RegionBusy = "region_busy";

        /// <summary>A shutdown or restart of this process is already counting down (the process's own <c>region_busy</c>).</summary>
        public const string ProcessBusy = "process_busy";
        public const string RegionRunning = "region_running";

        /// <summary>The region's wind module is switched off (<c>[Wind] enabled</c>), so there is no wind to read or set (<c>409</c>).</summary>
        public const string WindDisabled = "wind_disabled";
        public const string RegionDisabled = "region_disabled";

        /// <summary>This process runs one region at a time (several regions per simulator are not supported yet): take the running one offline first, or start another process.</summary>
        public const string TooManyRegions = "too_many_regions";

        /// <summary>The grid already has that region registered to another process's endpoint: take it offline there first, then online here.</summary>
        public const string RegionRegisteredElsewhere = "region_registered_elsewhere";
        public const string FileNotFound = "file_not_found";
        public const string FileExists = "file_exists";
        public const string InvalidFileName = "invalid_file_name";

        /// <summary>There is no estate with that id.</summary>
        public const string EstateNotFound = "estate_not_found";

        /// <summary>A region of the estate is registered with the grid (running): changing the estate's owner or managers now would be written back by that region.</summary>
        public const string EstateRegionRunning = "estate_region_running";

        /// <summary>No <c>[PasswordReset] channels</c> is configured: no password reset code is made or removed (<c>409</c>).</summary>
        public const string PasswordResetOff = "password_reset_off";

        /// <summary>The viewer login's throttle is off (<c>[Security] throttle_viewer_logins = false</c>), so the password check is off: with no throttle it would be unlimited (<c>409</c>).</summary>
        public const string PasswordCheckOff = "password_check_off";

        /// <summary>Every code above, for the documentation test.</summary>
        public static readonly string[] All =
        {
            InvalidRequest, ConfirmationRequired, ConfirmationMismatch, IdempotencyKeyReused, RequestInProgress, StaleRun, RegionNotFound, AgentNotFound, ObjectNotFound,
            JobNotFound, NotCancellable, JobCommitted, RegionBusy, ProcessBusy, RegionRunning, WindDisabled, RegionDisabled, TooManyRegions, RegionRegisteredElsewhere, FileNotFound, FileExists, InvalidFileName, EstateNotFound, EstateRegionRunning, PasswordResetOff, PasswordCheckOff,
        };

        public static JsonHttpResult<ApiError> Error(int status, string code, string message)
        {
            return TypedResults.Json(new ApiError(code, message), statusCode: status);
        }

        public static JsonHttpResult<ApiError> BadRequest(string message)
        {
            return Error(StatusCodes.Status400BadRequest, InvalidRequest, message);
        }
    }
}
