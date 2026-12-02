using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Framework;
using log4net;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The regions the grid server has registered near this one, with the host and ports <b>the grid server gave</b> (handoff brief 64 stage b, item 4). A neighbour message
    /// (heartbeat, up, down) names a region by handle in a body the caller wrote: the region used to take the host and port from that body and then send <b>its grid key</b> to them, so a forged
    /// message was a way to read the key and to make the region call an address the caller chose. Now only the handle is read from the body; what the region keeps and calls is the grid's record.
    /// <para>
    /// One query of the grid answers for every region near this one, so a lookup is one call that serves everybody who asked before it started: a message that arrives is answered from a snapshot
    /// whose query began after its arrival, never from an older one (a neighbour that registers and announces itself a moment after another lookup is therefore found), and the lookups are serialised, so
    /// a flood of invented handles costs the grid server one query at a time and no more. A handle the grid does not know is never resolved.
    /// </para>
    /// </summary>
    public sealed class RegisteredRegions
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>How long after a failed query a lookup is answered "not found" without asking the grid server again (review of brief 64b, item 6).</summary>
        public static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(2);

        private readonly Func<List<SimpleRegionInfo>> _query;
        private readonly Func<long> _nowMs;
        private readonly object _lock = new object();
        private Dictionary<ulong, SimpleRegionInfo> _snapshot = new Dictionary<ulong, SimpleRegionInfo>();
        private long _snapshotStartedAt = long.MinValue;
        private long _failedUntil = long.MinValue;

        /// <param name="query">One call to the grid server for the regions around this one (the registered ones, with the grid's hosts and ports). May throw: the lookup then finds nothing.</param>
        public RegisteredRegions(Func<List<SimpleRegionInfo>> query) : this(query, () => Environment.TickCount64)
        {
        }

        public RegisteredRegions(Func<List<SimpleRegionInfo>> query, Func<long> nowMilliseconds)
        {
            _query = query;
            _nowMs = nowMilliseconds;
        }

        /// <summary>The number of grid queries made so far (for the tests and the log).</summary>
        public int Queries { get; private set; }

        /// <summary>The time a caller notes when a message arrives and hands to <see cref="Resolve"/>.</summary>
        public long Now()
        {
            return _nowMs();
        }

        /// <summary>
        /// The grid's record of the region with this handle from a snapshot whose query began after <paramref name="arrivedAt"/> (a query is made when the one held is older), or null when the grid has
        /// no such region near this one or cannot be asked.
        /// </summary>
        public SimpleRegionInfo Resolve(ulong handle, long arrivedAt)
        {
            lock (_lock)
            {
                // A query that failed answers every lookup that was waiting behind it, and the ones that follow for FailureBackoff: the grid server is not asked once per waiter (each a full timeout
                // held under this lock), and a flood of lookups cannot keep a dead grid server busy.
                if (_snapshotStartedAt <= arrivedAt && _nowMs() < _failedUntil)
                    return null;

                if (_snapshotStartedAt <= arrivedAt)
                {
                    long started = _nowMs();
                    try
                    {
                        Queries++;
                        List<SimpleRegionInfo> regions = _query();
                        Dictionary<ulong, SimpleRegionInfo> snapshot = new Dictionary<ulong, SimpleRegionInfo>();
                        if (regions != null)
                        {
                            foreach (SimpleRegionInfo region in regions)
                                snapshot[region.RegionHandle] = region;
                        }
                        _snapshot = snapshot;
                        _snapshotStartedAt = started;
                        _failedUntil = long.MinValue;
                    }
                    catch (Exception e)
                    {
                        _failedUntil = _nowMs() + (long)FailureBackoff.TotalMilliseconds;
                        // Fail closed: nothing is resolved from a grid that cannot be asked.
                        m_log.WarnFormat("[REGIONMANAGER]: The grid server could not be asked which regions are registered ({0})", e.GetType().Name);
                        return null;
                    }
                }

                return _snapshot.TryGetValue(handle, out SimpleRegionInfo info) ? info : null;
            }
        }
    }
}
