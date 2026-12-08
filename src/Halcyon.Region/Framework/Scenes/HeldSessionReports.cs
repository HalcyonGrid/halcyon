using System;
using System.Reflection;
using LibreMetaverse;
using log4net;
using Halcyon.Framework.Communications;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// What a region tells the user server about the avatars it holds while their viewers are late (ADR 0048 points 5 and 6, A8 stage 4): that it holds one (<see cref="List"/>, <c>agent_held</c>), and that a held
    /// session ended (<see cref="Ended"/>, <c>agent_session_ended</c>). The two delegates are the seam: the default asks the user server through the communications manager (<see cref="Scene.HeldReports"/>), a test
    /// sets its own. A call never throws and never waits for the frame: whatever goes wrong with the user server (unreachable, a fault because it is of 10.0.x) is "no answer" and the region carries on.
    /// </summary>
    public sealed class HeldSessionReports
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private readonly Func<UUID, UUID, ulong, TimeSpan, HeldListing> _list;
        private readonly Func<UUID, UUID, ulong, string, bool> _end;

        public HeldSessionReports(Func<UUID, UUID, ulong, TimeSpan, HeldListing> list, Func<UUID, UUID, ulong, string, bool> end)
        {
            _list = list ?? throw new ArgumentNullException(nameof(list));
            _end = end ?? throw new ArgumentNullException(nameof(end));
        }

        private long m_lastWarnedAt = long.MinValue;

        /// <summary>Tells the user server this region holds <paramref name="agent"/> in <paramref name="session"/> for <paramref name="timeLeft"/> more.</summary>
        public HeldListing List(UUID agent, UUID session, ulong regionHandle, TimeSpan timeLeft)
        {
            try
            {
                return _list(agent, session, regionHandle, timeLeft < TimeSpan.Zero ? TimeSpan.Zero : timeLeft);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Warn("agent_held", e);
                return HeldListing.NoAnswer;
            }
        }

        /// <summary>Tells the user server the held session of <paramref name="agent"/> ended in this region. False when it was not told.</summary>
        public bool Ended(UUID agent, UUID session, ulong regionHandle, string message)
        {
            try
            {
                return _end(agent, session, regionHandle, message ?? string.Empty);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Warn("agent_session_ended", e);
                return false;
            }
        }

        /// <summary>A user server of 10.0.x, or one that is down, is not worth a line for every avatar: one a minute, and only what kind of failure it was.</summary>
        private void Warn(string method, Exception e)
        {
            long now = Environment.TickCount64;
            long last = System.Threading.Interlocked.Read(ref m_lastWarnedAt);
            if (last != long.MinValue && now - last < 60_000)
                return;
            System.Threading.Interlocked.Exchange(ref m_lastWarnedAt, now);
            m_log.WarnFormat("[HELD]: the user server could not be told ({0}: {1}); the region carries on, and the entry lapses there (further failures for a minute are not logged)", method, e.GetType().Name);
        }
    }
}
