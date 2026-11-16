using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Security
{
    /// <summary>A permission change whose token revocation has not reached the token store yet: <see cref="At"/> is the time (this process's clock, whole milliseconds) the change was made.</summary>
    public readonly record struct PendingRevocation(Guid UserId, DateTimeOffset At);

    /// <summary>
    /// Where a revocation is kept while the token store cannot be reached (review F4): the permission change is already stored,
    /// and its tokens must not outlive it. Written when the revocation could not be applied, read at start-up, cleared once
    /// applied. Two implementations: <see cref="MemoryPendingRevocations"/> (this process only, for a host with no core
    /// database) and <c>OpenSim.Data.MySQL.MySQLPendingRevocations</c> (the core database, which survives a restart and which
    /// every process of a grid can read).
    /// </summary>
    public interface IPendingRevocations
    {
        /// <summary>Records that a user's tokens issued before <paramref name="at"/> must be revoked; a later time for the same user replaces an earlier one, never the reverse.</summary>
        void Record(Guid userId, DateTimeOffset at);

        /// <summary>Everything recorded and not yet forgotten.</summary>
        IReadOnlyList<PendingRevocation> Load();

        /// <summary>Forgets a user's record once applied, unless a later time was recorded since (that one stays).</summary>
        void Forget(Guid userId, DateTimeOffset at);
    }

    /// <summary>Pending revocations in this process: they do not survive a restart.</summary>
    public sealed class MemoryPendingRevocations : IPendingRevocations
    {
        private readonly object m_lock = new object();
        private readonly Dictionary<Guid, DateTimeOffset> m_pending = new Dictionary<Guid, DateTimeOffset>();

        public void Record(Guid userId, DateTimeOffset at)
        {
            lock (m_lock)
            {
                if (!m_pending.TryGetValue(userId, out DateTimeOffset existing) || existing < at)
                    m_pending[userId] = at;
            }
        }

        public IReadOnlyList<PendingRevocation> Load()
        {
            lock (m_lock)
                return m_pending.Select(p => new PendingRevocation(p.Key, p.Value)).ToList();
        }

        public void Forget(Guid userId, DateTimeOffset at)
        {
            lock (m_lock)
            {
                if (m_pending.TryGetValue(userId, out DateTimeOffset existing) && existing <= at)
                    m_pending.Remove(userId);
            }
        }
    }

    /// <summary>
    /// Waits for a task for a short, bounded time, for the callers that cannot await (the permission-change hooks run on
    /// whatever thread changed the permission, and the viewer login on its request thread): a store that is reachable but not
    /// answering must not hold that thread for the client library's own timeout (review F12).
    /// </summary>
    public static class BoundedWait
    {
        /// <exception cref="TimeoutException">The task did not finish in <paramref name="timeout"/> (it keeps running; its outcome is not observed).</exception>
        public static T Run<T>(Task<T> task, TimeSpan timeout)
        {
            Wait(task, timeout);
            return task.GetAwaiter().GetResult();
        }

        /// <exception cref="TimeoutException">The task did not finish in <paramref name="timeout"/>.</exception>
        public static void Run(Task task, TimeSpan timeout)
        {
            Wait(task, timeout);
            task.GetAwaiter().GetResult();
        }

        private static void Wait(Task task, TimeSpan timeout)
        {
            if (task == null)
                throw new ArgumentNullException(nameof(task));
            if (task.IsCompleted)
                return;

            using (ManualResetEventSlim done = new ManualResetEventSlim(false))
            {
                task.ContinueWith(_ => { try { done.Set(); } catch (ObjectDisposedException) { } }, TaskContinuationOptions.ExecuteSynchronously);
                if (!done.Wait(timeout))
                {
                    // Nobody will look at the outcome: do not let a late failure surface as an unobserved exception.
                    task.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    throw new TimeoutException("A call did not answer within " + (int)timeout.TotalMilliseconds + " ms.");
                }
            }
        }
    }
}
