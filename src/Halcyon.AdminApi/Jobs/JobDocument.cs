using System;
using System.Collections.Generic;

namespace Halcyon.AdminApi.Jobs
{
    /// <summary>The states of a job (ADR 0037 decision 6). The JSON is the lower-case name.</summary>
    public static class JobState
    {
        public const string Queued = "queued";
        public const string Running = "running";
        public const string Succeeded = "succeeded";
        public const string Failed = "failed";
        public const string Cancelled = "cancelled";

        public static readonly IReadOnlyList<string> All = new[] { Queued, Running, Succeeded, Failed, Cancelled };

        public static bool IsFinished(string state)
        {
            return state == Succeeded || state == Failed || state == Cancelled;
        }
    }

    /// <summary>How far a job has got: <c>done</c> of <c>total</c> (null when unknown) and a short text.</summary>
    public sealed record JobProgress(long Done, long? Total, string Text);

    /// <summary>Why a job failed: a stable code and a message that never carries a secret, an operator-typed name or an exception's text.</summary>
    public sealed record JobError(string Code, string Message);

    /// <summary>
    /// The job resource, as <c>GET /v1/jobs/{id}</c> and the event stream serve it (ADR 0037 decision 6): a snapshot, never changed after it is made.
    /// <see cref="JobId"/> is <c>&lt;run&gt;-&lt;n&gt;</c>: it carries the process's run tag, so the id of a job from before a restart is told apart from one that never was.
    /// </summary>
    public sealed record JobDocument(
        string JobId,
        string Kind,
        string Target,
        string State,
        DateTimeOffset CreatedAt,
        DateTimeOffset? StartedAt,
        DateTimeOffset? FinishedAt,
        JobProgress Progress,
        object Result,
        JobError Error);

    /// <summary>One job event on the stream: the document and the number the feed gave it (the <c>id:</c> of the event).</summary>
    public sealed record JobEvent(long Number, JobDocument Job);

    /// <summary>The answer of a route that started a job (<c>202 Accepted</c>, with <c>Location: /v1/jobs/{id}</c>).</summary>
    public sealed record JobAccepted(string JobId, string State, string Kind, string Target);
}
