using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Events;

namespace Halcyon.AdminApi.Jobs
{
    /// <summary>Why a job is being started: what it is, what it acts on, and who may cancel it.</summary>
    /// <param name="Kind">A constant such as <c>process.restart</c>.</param>
    /// <param name="Target">A region id or a process name: never text an operator typed.</param>
    /// <param name="StartingScope">The scope that started it; cancelling needs it (ADR 0037 decision 2).</param>
    /// <param name="ExclusiveKey">At most one unfinished job with this key at a time (one heavy job per region, ADR 0037 decision 6); null: no limit.</param>
    /// <param name="Cancellable">Whether <c>DELETE /v1/jobs/{id}</c> can stop it (a countdown, a queued job, an archive load between objects); false: <c>409 not_cancellable</c>.</param>
    public sealed record JobSpec(string Kind, string Target, string StartingScope, string ExclusiveKey = null, bool Cancellable = true);

    /// <summary>
    /// A job's work failed and knows what to tell the caller: <see cref="Code"/> and the message are the job's error as written (never an exception's text, a path or something an operator typed). Any other
    /// exception fails the job with the generic code <c>failed</c> and the exception's type.
    /// </summary>
    public sealed class JobFailedException : Exception
    {
        public JobFailedException(string code, string message, Exception inner)
            : base(message, inner)
        {
            Code = code;
        }

        public string Code { get; }
    }

    /// <summary>What a running job's work can do: observe that it was cancelled and report how far it has got.</summary>
    public sealed class JobContext
    {
        private readonly Action<JobProgress> m_progress;

        private readonly Func<bool> m_tryCommit;
        private readonly Func<bool> m_cancelRequested;

        internal JobContext(CancellationToken cancel, Action<JobProgress> progress, Func<bool> tryCommit, Func<bool> cancelRequested)
        {
            Cancel = cancel;
            m_progress = progress;
            m_tryCommit = tryCommit;
            m_cancelRequested = cancelRequested;
        }

        /// <summary>
        /// For work that does something that cannot be taken back (stopping the process): asks to commit to it. True: the job is now committed, a <c>DELETE</c> is answered
        /// <c>409 job_committed</c> and the work must go on to do it. False: a cancel was accepted first, and the work must not do it. Exactly one of a cancel and a commit wins.
        /// </summary>
        public bool TryCommit()
        {
            return m_tryCommit();
        }

        /// <summary>True when somebody cancelled the job (<c>DELETE</c>); false when <see cref="Cancel"/> was cancelled because the process is stopping.</summary>
        public bool CancelRequested
        {
            get { return m_cancelRequested(); }
        }

        /// <summary>Cancelled when <c>DELETE /v1/jobs/{id}</c> is accepted, or the process is stopping. The work throws <see cref="OperationCanceledException"/> when it honours it.</summary>
        public CancellationToken Cancel { get; }

        public void Progress(long done, long? total, string text)
        {
            m_progress(new JobProgress(done, total, text));
        }
    }

    /// <summary>The result of <see cref="JobStore.Start"/>: the started job's document, or the id of the unfinished job that holds the exclusive key.</summary>
    public sealed record JobStartResult(JobDocument Started, string BusyJobId);

    public enum JobCancelResult
    {
        Cancelled,
        NotFound,
        NotCancellable,

        /// <summary>The work has committed to something that cannot be taken back (the process will stop): it cannot be cancelled any more.</summary>
        Committed,
    }

    /// <summary>
    /// The jobs of this process (ADR 0037 decision 6): long operations answer <c>202</c> with a job instead of holding the request. In memory and per
    /// process by design (a region process is not scaled and its jobs end with it); the ids carry the process's run tag, so an id from before a restart is
    /// <c>404 job_not_found</c> with a message that says the process restarted. Finished jobs are kept <c>job_retention_minutes</c> and at most
    /// <see cref="MaxKept"/> per process; <see cref="List"/> returns the newest <see cref="MaxListed"/>. Every state change is published on
    /// <see cref="Events"/> (the stream of <c>GET /v1/events</c>).
    /// </summary>
    public sealed class JobStore : IDisposable
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const int MaxListed = 200;
        public const int MaxKept = 500;
        public const int EventScrollback = 1000;
        public const int MaxEventStreams = 16;

        private static readonly Regex s_id = new Regex("^(?<run>[0-9a-f]{8})-(?<n>[0-9]{1,18})\\z", RegexOptions.CultureInvariant);

        private sealed class Job
        {
            public string Id;
            public JobSpec Spec;
            public string State = JobState.Queued;
            public DateTimeOffset CreatedAt;
            public DateTimeOffset? StartedAt;
            public DateTimeOffset? FinishedAt;
            public JobProgress Progress;
            public object Result;
            public JobError Error;
            public CancellationTokenSource Cancel;

            /// <summary>0 open, 1 committed (the work will do what cannot be undone), 2 cancel requested: whichever is set first wins (Interlocked).</summary>
            public int Latch;

            public JobDocument Snapshot()
            {
                return new JobDocument(Id, Spec.Kind, Spec.Target, State, CreatedAt, StartedAt, FinishedAt, Progress, Result, Error);
            }
        }

        private readonly TimeProvider m_clock;
        private readonly TimeSpan m_retention;
        private readonly int m_maxKept;
        private readonly object m_lock = new object();
        private readonly List<Job> m_jobs = new List<Job>();
        private readonly CancellationTokenSource m_stopping = new CancellationTokenSource();
        private long m_next;
        private bool m_disposed;

        /// <param name="run">The process's run tag (8 lower-case hex digits).</param>
        public JobStore(string run, TimeProvider clock, TimeSpan retention, int maxKept = MaxKept, int maxEventStreams = MaxEventStreams)
        {
            if (run == null || !Regex.IsMatch(run, "^[0-9a-f]{8}\\z", RegexOptions.CultureInvariant))
                throw new ArgumentException("A run tag is 8 lower-case hex digits.", nameof(run));
            if (retention < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(retention));
            Run = run;
            m_clock = clock ?? TimeProvider.System;
            m_retention = retention;
            m_maxKept = maxKept;
            Events = new EventFeed<JobEvent>(e => e.Number, EventScrollback, EventScrollback, maxEventStreams, run, ServerSentEvents.MaxStreamsPerAdministrator);
        }

        /// <summary>The process's run tag: in every job id, every event id and <c>GET /v1/process</c>.</summary>
        public string Run { get; }

        /// <summary>Every job state change, as the <c>GET /v1/events</c> stream carries them.</summary>
        internal EventFeed<JobEvent> Events { get; }

        /// <summary>
        /// Starts a job: it runs at once on the thread pool. Returns the job's document, or (with <paramref name="spec"/>'s exclusive key held by an
        /// unfinished job) that job's id and nothing started.
        /// </summary>
        public JobStartResult Start(JobSpec spec, Func<JobContext, Task<object>> work)
        {
            if (spec == null)
                throw new ArgumentNullException(nameof(spec));
            if (work == null)
                throw new ArgumentNullException(nameof(work));

            Job job;
            JobDocument queued;
            lock (m_lock)
            {
                if (m_disposed)
                    throw new ObjectDisposedException(nameof(JobStore));

                Sweep();
                if (spec.ExclusiveKey != null)
                {
                    Job busy = m_jobs.FirstOrDefault(j => !JobState.IsFinished(j.State) && String.Equals(j.Spec.ExclusiveKey, spec.ExclusiveKey, StringComparison.Ordinal));
                    if (busy != null)
                        return new JobStartResult(null, busy.Id);
                }

                job = new Job
                {
                    Id = Run + "-" + (++m_next).ToString(CultureInfo.InvariantCulture),
                    Spec = spec,
                    CreatedAt = m_clock.GetUtcNow(),
                    Cancel = CancellationTokenSource.CreateLinkedTokenSource(m_stopping.Token),
                };
                m_jobs.Add(job);
                queued = job.Snapshot();
                Publish(queued);
            }

            _ = Task.Run(() => Execute(job, work));
            return new JobStartResult(queued, null);
        }

        private async Task Execute(Job job, Func<JobContext, Task<object>> work)
        {
            Transition(job, j =>
            {
                if (j.State == JobState.Queued)
                {
                    j.State = JobState.Running;
                    j.StartedAt = m_clock.GetUtcNow();
                }
            });

            JobContext context = new JobContext(job.Cancel.Token, progress => Transition(job, j =>
            {
                if (!JobState.IsFinished(j.State))
                    j.Progress = progress;
            }), () => Interlocked.CompareExchange(ref job.Latch, 1, 0) == 0, () => Volatile.Read(ref job.Latch) == 2);

            try
            {
                if (job.Cancel.IsCancellationRequested)
                    throw new OperationCanceledException(job.Cancel.Token);
                object result = await work(context);
                Transition(job, j => Finish(j, JobState.Succeeded, result, null));
            }
            catch (OperationCanceledException)
            {
                Transition(job, j => Finish(j, JobState.Cancelled, null, null));
            }
            catch (JobFailedException e)
            {
                m_log.ErrorFormat("[ADMIN-API]: Job {0} ({1}) failed with {2}:\n{3}", job.Id, job.Spec.Kind, (e.InnerException ?? e).GetType().FullName, (e.InnerException ?? e).StackTrace);
                Transition(job, j => Finish(j, JobState.Failed, null, new JobError(e.Code, e.Message)));
            }
            catch (Exception e)
            {
                // The type and where, not the message: an exception may quote what an operator typed or a path.
                m_log.ErrorFormat("[ADMIN-API]: Job {0} ({1}) failed with {2}:\n{3}", job.Id, job.Spec.Kind, e.GetType().FullName, e.StackTrace);
                Transition(job, j => Finish(j, JobState.Failed, null, new JobError("failed", "The job failed (" + e.GetType().Name + "); the process's log says where.")));
            }
        }

        private void Finish(Job job, string state, object result, JobError error)
        {
            if (JobState.IsFinished(job.State))
                return;
            job.State = state;
            job.FinishedAt = m_clock.GetUtcNow();
            job.Result = result;
            job.Error = error;
            job.Cancel.Dispose();
        }

        private void Transition(Job job, Action<Job> change)
        {
            lock (m_lock)
            {
                JobDocument before = job.Snapshot();
                change(job);
                JobDocument after = job.Snapshot();
                if (!after.Equals(before))
                    Publish(after);
            }
        }

        private void Publish(JobDocument document)
        {
            Events.Publish(number => new JobEvent(number, document));
        }

        /// <summary>Drops finished jobs past their retention, and the oldest finished ones past <see cref="MaxKept"/>. Called under the lock.</summary>
        private void Sweep()
        {
            DateTimeOffset now = m_clock.GetUtcNow();
            m_jobs.RemoveAll(j => JobState.IsFinished(j.State) && now - j.FinishedAt.Value >= m_retention);
            int excess = m_jobs.Count - m_maxKept;
            if (excess > 0)
            {
                foreach (Job old in m_jobs.Where(j => JobState.IsFinished(j.State)).OrderBy(j => j.FinishedAt).Take(excess).ToList())
                    m_jobs.Remove(old);
            }
        }

        /// <summary>The job with this id; null when there is none (never, or past its retention, or from another run of the process: see <see cref="IsFromAnotherRun"/>).</summary>
        public JobDocument Get(string id)
        {
            lock (m_lock)
            {
                Sweep();
                return m_jobs.FirstOrDefault(j => String.Equals(j.Id, id, StringComparison.Ordinal))?.Snapshot();
            }
        }

        /// <summary>The unfinished job holding this exclusive key (a countdown that is running), or null.</summary>
        public JobDocument FindActive(string exclusiveKey)
        {
            lock (m_lock)
                return m_jobs.FirstOrDefault(j => !JobState.IsFinished(j.State) && String.Equals(j.Spec.ExclusiveKey, exclusiveKey, StringComparison.Ordinal))?.Snapshot();
        }

        /// <summary>The scope that started the job, or null when there is no such job: what cancelling it needs.</summary>
        public string StartingScope(string id)
        {
            lock (m_lock)
                return m_jobs.FirstOrDefault(j => String.Equals(j.Id, id, StringComparison.Ordinal))?.Spec.StartingScope;
        }

        /// <summary>Whether an id has the shape of a job id of a run other than this process's: the process restarted since.</summary>
        public bool IsFromAnotherRun(string id)
        {
            Match match = id == null ? Match.Empty : s_id.Match(id);
            return match.Success && !String.Equals(match.Groups["run"].Value, Run, StringComparison.Ordinal);
        }

        /// <summary>The newest jobs first, at most <see cref="MaxListed"/>.</summary>
        public IReadOnlyList<JobDocument> List()
        {
            lock (m_lock)
            {
                Sweep();
                return Enumerable.Reverse(m_jobs).Take(MaxListed).Select(j => j.Snapshot()).ToList();
            }
        }

        /// <summary>Asks a job to stop: possible while it is queued or running and cancellable. The job ends <c>cancelled</c> when its work observes the request.</summary>
        public JobCancelResult Cancel(string id)
        {
            CancellationTokenSource cancel;
            lock (m_lock)
            {
                Job job = m_jobs.FirstOrDefault(j => String.Equals(j.Id, id, StringComparison.Ordinal));
                if (job == null)
                    return JobCancelResult.NotFound;
                if (JobState.IsFinished(job.State) || !job.Spec.Cancellable)
                    return JobCancelResult.NotCancellable;

                // The latch decides, and it is the only thing that does: a cancel that gets here after the work committed is refused (never "cancelled" while the process still stops),
                // and work that asks to commit after this is told it lost.
                if (Interlocked.CompareExchange(ref job.Latch, 2, 0) == 1)
                    return JobCancelResult.Committed;
                cancel = job.Cancel;
            }

            try
            {
                cancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                return JobCancelResult.NotCancellable; // it finished a moment ago
            }
            return JobCancelResult.Cancelled;
        }

        /// <summary>A new run tag: 8 random lower-case hex digits.</summary>
        public static string NewRunTag()
        {
            return Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        }

        public void Dispose()
        {
            lock (m_lock)
            {
                if (m_disposed)
                    return;
                m_disposed = true;
            }

            // Stopping the process stops the jobs that can be stopped, and ends the event streams.
            try
            {
                m_stopping.Cancel();
            }
            catch (AggregateException)
            {
            }
            Events.Dispose();
        }
    }
}
