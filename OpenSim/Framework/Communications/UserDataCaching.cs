using System;

namespace Halcyon.Framework.Communications
{
    /// <summary>
    /// What a <see cref="UserProfileManager"/> may remember of what it reads from storage, said by whoever creates it
    /// (ADR 0032, brief 35 stage 1). The manager does not guess where it runs.
    ///
    /// <see cref="Region"/> is what a region has always had: the agent and the profile are kept for five minutes.
    /// <see cref="UserServer"/> is for a manager that sits directly on the database: a session is never kept (it is read
    /// from storage on every check, so any copy of the user server sees the session another copy made), and a profile is
    /// kept for at most <c>profileSeconds</c> seconds, none by default.
    /// </summary>
    public sealed class UserDataCaching
    {
        /// <summary>The longest a user server may keep a profile (<c>[UserServer] profile_cache_seconds</c>).</summary>
        public const int MaxUserServerProfileSeconds = 60;

        /// <summary>Whether the agent (the session) is kept between reads.</summary>
        public bool CacheAgents { get; }

        /// <summary>How long a profile, and the name that points at it, is served without reading storage again; 0 keeps none.</summary>
        public int ProfileSeconds { get; }

        /// <summary>True for a manager on the database itself: a cached name or profile is bounded by <see cref="ProfileSeconds"/> everywhere.</summary>
        public bool IsUserServer { get; }

        /// <summary>Milliseconds on the clock that ages cache entries; a test replaces it.</summary>
        public Func<ulong> Clock { get; }

        private UserDataCaching(bool cacheAgents, int profileSeconds, bool isUserServer, Func<ulong> clock)
        {
            CacheAgents = cacheAgents;
            ProfileSeconds = profileSeconds;
            IsUserServer = isUserServer;
            Clock = clock ?? Util.GetLongTickCount;
        }

        /// <summary>A region (and the messaging server, and the tests): agent and profile kept for five minutes.</summary>
        public static UserDataCaching Region { get; } = new UserDataCaching(true, 300, false, null);

        /// <summary>The user server: no agent cache, and a profile cache of <paramref name="profileSeconds"/> (0 to 60; 0 is none).</summary>
        public static UserDataCaching UserServer(int profileSeconds, Func<ulong> clock = null)
        {
            if (profileSeconds < 0 || profileSeconds > MaxUserServerProfileSeconds)
                throw new ArgumentOutOfRangeException(nameof(profileSeconds), profileSeconds,
                    "[UserServer] profile_cache_seconds must be from 0 to " + MaxUserServerProfileSeconds);

            return new UserDataCaching(false, profileSeconds, true, clock);
        }

        /// <summary>The same as <see cref="Region"/> with a clock of the caller's (for a test).</summary>
        public static UserDataCaching RegionWithClock(Func<ulong> clock)
        {
            return new UserDataCaching(true, 300, false, clock);
        }
    }
}
