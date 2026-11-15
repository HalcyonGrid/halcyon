using System;
using System.Collections.Generic;
using System.Reflection;
using log4net;

namespace OpenSim.Framework.Health
{
    /// <summary>Which probe a check belongs to (ADR 0028).</summary>
    public enum HealthCheckKind
    {
        /// <summary>Is the process worth keeping? A failure here gets a container restarted.</summary>
        Live,

        /// <summary>Has start-up finished? Latches: once healthy, always healthy.</summary>
        Startup,

        /// <summary>Should the process be sent work? Includes start-up having succeeded and the process not shutting down.</summary>
        Ready,
    }

    /// <summary>
    /// A condition the owner of a <see cref="HealthState"/> sets and clears, for checks that are a fact
    /// ("start-up has finished") rather than something to be computed.
    /// </summary>
    public sealed class HealthFlag
    {
        private volatile bool m_value;

        internal HealthFlag(bool initial)
        {
            m_value = initial;
        }

        public bool IsSet { get { return m_value; } }

        public void Set()
        {
            m_value = true;
        }

        public void Clear()
        {
            m_value = false;
        }
    }

    /// <summary>
    /// What a process reports on its health endpoints: named checks, each tagged live, startup or
    /// ready, the start-up latch and the shutdown state. Every check looks at this process only:
    /// no probe queries the database, another service or an asset server (ADR 0028), so an outage
    /// cannot get anything restarted.
    ///
    /// Which check is failing is logged, once per change of state; it is never put in a response.
    /// </summary>
    public sealed class HealthState
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private sealed class Check
        {
            public string Name;
            public HealthCheckKind Kind;
            public Func<bool> Run;
            public bool? LastResult;
        }

        private readonly object m_lock = new object();
        private readonly List<Check> m_checks = new List<Check>();
        private bool m_startupLatched;
        private volatile bool m_shuttingDown;

        /// <summary>
        /// Adds a check. It is run on the thread of each probe request, so it must be quick and must
        /// not look outside the process.
        /// </summary>
        public void AddCheck(string name, HealthCheckKind kind, Func<bool> check)
        {
            if (String.IsNullOrEmpty(name))
                throw new ArgumentException("A check needs a name for the log.", "name");
            if (check == null)
                throw new ArgumentNullException("check");

            lock (m_lock)
                m_checks.Add(new Check { Name = name, Kind = kind, Run = check });
        }

        public HealthFlag AddFlag(string name, HealthCheckKind kind, bool initial = false)
        {
            HealthFlag flag = new HealthFlag(initial);
            AddCheck(name, kind, () => flag.IsSet);
            return flag;
        }

        /// <summary>True once <see cref="BeginShutdown"/> has been called.</summary>
        public bool IsShuttingDown { get { return m_shuttingDown; } }

        /// <summary>
        /// Readiness turns unhealthy from this moment; liveness is unaffected, so that a container
        /// manager does not kill a process that is stopping in an orderly way.
        /// </summary>
        public void BeginShutdown()
        {
            if (!m_shuttingDown)
            {
                m_shuttingDown = true;
                m_log.Info("[HEALTH]: Shutting down: readiness is now unhealthy.");
            }
        }

        public bool Evaluate(HealthCheckKind kind)
        {
            switch (kind)
            {
                case HealthCheckKind.Live:
                    return Run(HealthCheckKind.Live);

                case HealthCheckKind.Startup:
                    return IsStarted();

                default:
                    // Start-up first, so that its checks are logged while the process is coming up,
                    // and a process shutting down is never ready.
                    bool started = IsStarted();
                    bool others = Run(HealthCheckKind.Ready);
                    return started && !m_shuttingDown && others;
            }
        }

        private bool IsStarted()
        {
            lock (m_lock)
            {
                if (m_startupLatched)
                    return true;
            }

            bool started = Run(HealthCheckKind.Startup);

            if (started)
            {
                lock (m_lock)
                    m_startupLatched = true;
            }

            return started;
        }

        private bool Run(HealthCheckKind kind)
        {
            bool all = true;

            lock (m_lock)
            {
                foreach (Check check in m_checks)
                {
                    if (check.Kind != kind)
                        continue;

                    bool result;
                    try
                    {
                        result = check.Run();
                    }
                    catch (Exception e)
                    {
                        m_log.DebugFormat("[HEALTH]: The {0} check \"{1}\" threw {2}", kind, check.Name, e);
                        result = false;
                    }

                    if (check.LastResult != result)
                    {
                        if (!result)
                            m_log.WarnFormat("[HEALTH]: The {0} check \"{1}\" is failing.", kind.ToString().ToLowerInvariant(), check.Name);
                        else if (check.LastResult.HasValue)
                            m_log.InfoFormat("[HEALTH]: The {0} check \"{1}\" is passing again.", kind.ToString().ToLowerInvariant(), check.Name);
                        else
                            m_log.DebugFormat("[HEALTH]: The {0} check \"{1}\" is passing.", kind.ToString().ToLowerInvariant(), check.Name);

                        check.LastResult = result;
                    }

                    all &= result;
                }
            }

            return all;
        }
    }
}
