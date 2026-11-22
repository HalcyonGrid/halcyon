using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using LibreMetaverse;
using log4net;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// Whether an avatar who arrives at this region over the wire holds the session the user server minted for it (handoff brief 64 stage b, item 1). The region used to register any circuit a caller
    /// gave it; now the user server is asked (<c>check_auth_session</c>, carrying the grid key) and an avatar whose session it does not confirm, or that it cannot be asked about, is refused with
    /// <see cref="RefusedReason"/> (a fixed text for the viewer: no names, ids or causes).
    /// <para>
    /// A positive answer is kept for <see cref="PositiveLifetime"/>, keyed by avatar and session, so that a burst of arrivals for one avatar (the child agents of one move, a crossing and the child
    /// agents that follow it) costs the user server one question and the crossing none. A refusal is never kept: the login commits its session before it tells the region, but the next arrival asks again
    /// rather than fail on an old answer. The kept answers are bounded at <see cref="Capacity"/>. A child agent carries the session of the avatar it belongs to and is checked the same way.
    /// </para>
    /// </summary>
    public sealed class ArrivalSessionCheck
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>What the viewer is told when an arrival is refused.</summary>
        public const string RefusedReason = "This region could not verify your session. Please log in again.";

        /// <summary>How long a confirmed session is kept.</summary>
        public static readonly TimeSpan PositiveLifetime = TimeSpan.FromSeconds(10);

        /// <summary>The most confirmed sessions kept at once.</summary>
        public const int Capacity = 1024;

        /// <summary>
        /// The most questions to the user server in flight at once. Each holds a thread for up to 3 s when the user server is slow, and a question about a session it does not know costs the user server
        /// a profile reload as well, so a flood of invented (avatar, session) pairs would otherwise tie up the region's threads and the user server. A question that finds all the slots taken is refused
        /// at once (the arrival is refused with <see cref="RefusedReason"/>); 16 at the measured 2 ms is some 8,000 checks a second, far over a region's arrivals (review of brief 64b, item 5).
        /// </summary>
        public const int MaxConcurrentQuestions = 16;

        private readonly SemaphoreSlim _slots = new SemaphoreSlim(MaxConcurrentQuestions, MaxConcurrentQuestions);

        private readonly Func<UUID, UUID, bool> _verify;
        private readonly Func<long> _nowMs;
        private readonly object _lock = new object();
        private readonly Dictionary<(UUID, UUID), long> _confirmed = new Dictionary<(UUID, UUID), long>();

        /// <param name="verify">Asks the user server (agent, session). May throw: that is a refusal.</param>
        public ArrivalSessionCheck(Func<UUID, UUID, bool> verify) : this(verify, () => Environment.TickCount64)
        {
        }

        public ArrivalSessionCheck(Func<UUID, UUID, bool> verify, Func<long> nowMilliseconds)
        {
            _verify = verify;
            _nowMs = nowMilliseconds;
        }

        /// <summary>The number of confirmed sessions held now.</summary>
        public int Count
        {
            get { lock (_lock) { return _confirmed.Count; } }
        }

        /// <summary>True when the user server confirms that <paramref name="session"/> is the current session of <paramref name="agent"/>; otherwise false, with <see cref="RefusedReason"/>.</summary>
        public bool Verify(UUID agent, UUID session, out string reason)
        {
            reason = string.Empty;
            if (agent == UUID.Zero || session == UUID.Zero)
            {
                reason = RefusedReason;
                return false;
            }

            long now = _nowMs();
            lock (_lock)
            {
                if (_confirmed.TryGetValue((agent, session), out long until) && until > now)
                    return true;
            }

            if (!_slots.Wait(0))
            {
                m_log.WarnFormat("[SESSION CHECK]: {0} questions to the user server are already in flight: the arrival is refused", MaxConcurrentQuestions);
                reason = RefusedReason;
                return false;
            }

            bool confirmed;
            long asked = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                confirmed = _verify(agent, session);
                m_log.DebugFormat("[SESSION CHECK]: The user server answered for arriving avatar {0} in {1:0.0} ms", agent, System.Diagnostics.Stopwatch.GetElapsedTime(asked).TotalMilliseconds);
            }
            catch (Exception e)
            {
                // The cause goes to the log (its type only: the message of a failed call can carry a URL), never to the viewer.
                m_log.WarnFormat("[SESSION CHECK]: The user server could not confirm the session of an arriving avatar ({0}): the arrival is refused", e.GetType().Name);
                reason = RefusedReason;
                return false;
            }
            finally
            {
                _slots.Release();
            }

            if (!confirmed)
            {
                m_log.WarnFormat("[SESSION CHECK]: The user server does not confirm the session of arriving avatar {0}: the arrival is refused", agent);
                reason = RefusedReason;
                return false;
            }

            lock (_lock)
            {
                if (_confirmed.Count >= Capacity)
                {
                    List<(UUID, UUID)> expired = new List<(UUID, UUID)>();
                    foreach (KeyValuePair<(UUID, UUID), long> pair in _confirmed)
                        if (pair.Value <= now)
                            expired.Add(pair.Key);
                    foreach ((UUID, UUID) key in expired)
                        _confirmed.Remove(key);
                }

                // Still full of live answers: this one is simply not kept (a flood cannot grow the table, and the next arrival asks again).
                if (_confirmed.Count < Capacity)
                    _confirmed[(agent, session)] = now + (long)PositiveLifetime.TotalMilliseconds;
            }

            return true;
        }
    }
}
