using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using log4net;

namespace OpenSim.Framework
{
    /// <summary>
    /// A work item queued on a <see cref="WorkPool"/>.
    /// </summary>
    public sealed class WorkItem
    {
        private enum State { Queued, Running, Done }

        private readonly Action m_work;
        private readonly Action<WorkItem> m_completed;
        private readonly object m_lock = new object();
        private State m_state = State.Queued;
        private bool m_canceled;
        private Exception m_exception;

        internal WorkItem(Action work, Action<WorkItem> completed)
        {
            m_work = work;
            m_completed = completed;
        }

        internal Action Work { get { return m_work; } }

        internal Action<WorkItem> Completed { get { return m_completed; } }

        /// <summary>The exception the work threw, or null.</summary>
        public Exception Exception
        {
            get { lock (m_lock) return m_exception; }
        }

        /// <summary>True once the work has finished, or was canceled before it started. The completion callback may not have run yet.</summary>
        public bool IsCompleted
        {
            get { lock (m_lock) return m_state == State.Done; }
        }

        public bool IsCanceled
        {
            get { lock (m_lock) return m_canceled; }
        }

        /// <summary>
        /// Cancels the item. If it has not started it will not run (its completion callback still does).
        /// If it is running it is not interrupted; it only becomes <see cref="IsCanceled"/>.
        /// </summary>
        /// <returns>False if the item had already finished.</returns>
        public bool Cancel()
        {
            lock (m_lock)
            {
                if (m_state == State.Done)
                    return false;
                m_canceled = true;
                return true;
            }
        }

        /// <summary>Blocks until the work has finished or was canceled before it started.</summary>
        public void Wait()
        {
            lock (m_lock)
            {
                while (m_state != State.Done)
                    Monitor.Wait(m_lock);
            }
        }

        /// <summary>Marks the item as started, unless it was canceled while queued.</summary>
        internal bool TryStart()
        {
            lock (m_lock)
            {
                if (m_canceled)
                    return false;
                m_state = State.Running;
                return true;
            }
        }

        internal void Finish(Exception exception)
        {
            lock (m_lock)
            {
                m_exception = exception;
                m_state = State.Done;
                Monitor.PulseAll(m_lock);
            }
        }
    }

    /// <summary>
    /// A pool of worker threads with a cap, a first-in-first-out queue, an idle timeout and counters. It
    /// replaces SmartThreadPool, whose last release was in 2021. Workers are dedicated threads rather than
    /// thread-pool tasks because the work blocks (database, HTTP, the grid), and the runtime's thread pool
    /// grows slowly under blocking work.
    ///
    /// What it keeps from SmartThreadPool, because callers rely on it:
    /// <list type="bullet">
    /// <item>Threads are started on demand up to <see cref="MaxThreads"/>; the first <c>minThreads</c> are
    /// started up front and kept; the others exit after the idle timeout.</item>
    /// <item>A work item is marked complete (so <see cref="WorkItem.Wait"/> returns) <em>before</em> its
    /// completion callback runs. A caller may hold a lock that the callback also takes, while it waits.</item>
    /// <item>The completion callback runs for every item, also for one canceled before it started (whose work
    /// then does not run).</item>
    /// <item>Shutdown discards what is still queued, does not interrupt what is running and does not
    /// wait; queueing after it throws <see cref="ObjectDisposedException"/>.</item>
    /// </list>
    ///
    /// What it does differently: an exception thrown by work with no completion callback is logged
    /// (SmartThreadPool kept it in the result, which nobody read), as is one thrown by a callback
    /// (SmartThreadPool dropped it).
    /// </summary>
    public sealed class WorkPool
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        [ThreadStatic]
        private static WorkPool t_currentPool;

        private readonly string m_name;
        private readonly int m_maxThreads;
        private readonly int m_minThreads;
        private readonly int m_idleTimeoutMs;
        private readonly ThreadPriority m_threadPriority;

        private readonly object m_lock = new object();       // the queue and the counters; idle workers wait on it
        private readonly object m_idleMonitor = new object(); // WaitForIdle callers wait on it
        private int m_idleWaiters;
        private readonly Queue<WorkItem> m_queue = new Queue<WorkItem>();
        private int m_threadCount;
        private int m_idleThreads;
        private int m_busyThreads;   // dequeued an item and not finished with it, callback included
        private int m_threadSerial;
        private bool m_shutdown;

        /// <param name="name">Shown in log lines and used for thread names.</param>
        /// <param name="maxThreads">The cap on concurrent work items.</param>
        /// <param name="idleTimeoutMs">How long a thread beyond <paramref name="minThreads"/> waits for work before it exits.</param>
        /// <param name="minThreads">Threads started now and never retired.</param>
        public WorkPool(string name, int maxThreads, int idleTimeoutMs, int minThreads = 0,
            ThreadPriority threadPriority = ThreadPriority.Normal)
        {
            if (maxThreads < 1)
                throw new ArgumentOutOfRangeException("maxThreads", "maxThreads must be at least 1");
            if (minThreads < 0)
                throw new ArgumentOutOfRangeException("minThreads", "minThreads cannot be negative");

            m_name = name ?? "WorkPool";
            m_maxThreads = maxThreads;
            m_minThreads = Math.Min(minThreads, maxThreads);
            m_idleTimeoutMs = idleTimeoutMs;
            m_threadPriority = threadPriority;

            lock (m_lock)
            {
                for (int i = 0; i < m_minThreads; i++)
                    StartThread();
            }
        }

        public string Name { get { return m_name; } }

        public int MaxThreads { get { return m_maxThreads; } }

        /// <summary>Threads that exist now, working or waiting.</summary>
        public int ThreadCount { get { lock (m_lock) return m_threadCount; } }

        /// <summary>Threads that are running a work item (or its completion callback) now.</summary>
        public int ActiveThreads { get { lock (m_lock) return m_busyThreads; } }

        /// <summary>Work items waiting for a thread.</summary>
        public int QueueLength { get { lock (m_lock) return m_queue.Count; } }

        /// <summary>Queues work. Exceptions it throws are logged, never rethrown.</summary>
        public WorkItem Queue(Action work)
        {
            return Queue(work, null);
        }

        /// <summary>
        /// Queues work. <paramref name="completed"/> runs on the worker thread after the work, with the item;
        /// <see cref="WorkItem.Exception"/> holds what the work threw. When a callback is given the caller owns
        /// reporting that exception.
        /// </summary>
        public WorkItem Queue(Action work, Action<WorkItem> completed)
        {
            if (work == null)
                throw new ArgumentNullException("work");

            WorkItem item = new WorkItem(work, completed);
            lock (m_lock)
            {
                if (m_shutdown)
                    throw new ObjectDisposedException(m_name);

                m_queue.Enqueue(item);

                if (m_idleThreads > 0)
                    Monitor.Pulse(m_lock);
                if (m_idleThreads < m_queue.Count && m_threadCount < m_maxThreads)
                    StartThread();
            }
            return item;
        }

        /// <summary>
        /// Blocks until nothing is queued and nothing is running, callbacks included.
        /// Not allowed from one of this pool's own threads (it would wait for itself).
        /// </summary>
        public void WaitForIdle()
        {
            WaitForIdle(Timeout.Infinite);
        }

        /// <returns>False if the timeout (milliseconds) passed first.</returns>
        public bool WaitForIdle(int timeoutMs)
        {
            if (t_currentPool == this)
                throw new NotSupportedException("WaitForIdle cannot be called from a thread of its own WorkPool, it causes a deadlock");

            DateTime deadline = timeoutMs == Timeout.Infinite ? DateTime.MaxValue : DateTime.UtcNow.AddMilliseconds(timeoutMs);
            lock (m_idleMonitor)
            {
                m_idleWaiters++;
                try
                {
                    while (!IsIdle())
                    {
                        int wait = Timeout.Infinite;
                        if (deadline != DateTime.MaxValue)
                        {
                            TimeSpan left = deadline - DateTime.UtcNow;
                            if (left <= TimeSpan.Zero)
                                return false;
                            wait = (int)Math.Ceiling(left.TotalMilliseconds);
                        }
                        Monitor.Wait(m_idleMonitor, wait);
                    }
                    return true;
                }
                finally
                {
                    m_idleWaiters--;
                }
            }
        }

        private bool IsIdle()
        {
            lock (m_lock)
                return m_queue.Count == 0 && m_busyThreads == 0;
        }

        /// <summary>
        /// Stops the pool: what is queued is discarded (no callbacks), what is running is left to finish, and
        /// the threads exit. Does not wait.
        /// </summary>
        public void Shutdown()
        {
            lock (m_lock)
            {
                m_shutdown = true;
                m_queue.Clear();
                Monitor.PulseAll(m_lock);
            }
        }

        // Caller holds m_lock.
        private void StartThread()
        {
            Thread thread = new Thread(Run);
            thread.Name = m_name + " Thread #" + (++m_threadSerial);
            thread.IsBackground = true;
            thread.Priority = m_threadPriority;
            m_threadCount++;
            try
            {
                thread.Start();
            }
            catch
            {
                m_threadCount--;
                throw;
            }
        }

        private void Run()
        {
            t_currentPool = this;
            try
            {
                while (true)
                {
                    WorkItem item = Dequeue();
                    if (item == null)
                        return;

                    Execute(item);

                    lock (m_lock)
                    {
                        m_busyThreads--;
                    }

                    if (Volatile.Read(ref m_idleWaiters) > 0)
                    {
                        lock (m_idleMonitor)
                            Monitor.PulseAll(m_idleMonitor);
                    }
                }
            }
            finally
            {
                t_currentPool = null;
            }
        }

        /// <returns>The next item, counted as busy; or null when this thread should exit.</returns>
        private WorkItem Dequeue()
        {
            lock (m_lock)
            {
                while (true)
                {
                    if (m_shutdown)
                    {
                        m_threadCount--;
                        return null;
                    }

                    if (m_queue.Count > 0)
                    {
                        m_busyThreads++;
                        return m_queue.Dequeue();
                    }

                    m_idleThreads++;
                    bool signaled = Monitor.Wait(m_lock, m_idleTimeoutMs);
                    m_idleThreads--;

                    if (!signaled && !m_shutdown && m_queue.Count == 0 && m_threadCount > m_minThreads)
                    {
                        m_threadCount--;
                        return null;
                    }
                }
            }
        }

        private void Execute(WorkItem item)
        {
            Exception exception = null;
            if (item.TryStart())
            {
                try
                {
                    item.Work();
                }
                catch (Exception e)
                {
                    exception = e;
                }
            }

            // Complete before the callback: a thread waiting on the item may hold a lock the callback needs.
            item.Finish(exception);

            if (item.Completed != null)
            {
                try
                {
                    item.Completed(item);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[WORKPOOL]: {0}: completion callback threw an exception: {1}", m_name, e);
                }
            }
            else if (exception != null)
            {
                m_log.ErrorFormat("[WORKPOOL]: {0}: work item threw an exception: {1}", m_name, exception);
            }
        }
    }
}
