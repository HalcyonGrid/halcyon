using System;
using System.Runtime.InteropServices;

namespace Halcyon.Framework
{
    /// <summary>
    /// Gives a process on Windows the timing it has on Linux. Windows wakes a process's sleeps and waits on its default timer tick, 15.6 ms, unless the process asks for a finer one (since
    /// Windows 10 version 2004 the request binds only the process that makes it). A region paces its work by sleeping, so on that tick its 31 ms heartbeat ran at a median 45 ms (25 frames a
    /// second, against 31 with a 1 ms timer), its 15 ms physics step at about 50 steps a second instead of 63, and the wait for an avatar's crossing to flush grew with them: the crossing's first
    /// update reached the viewer 65 to 82 ms after the border against 41 ms with a 1 ms timer (measured against the last release of the old line, 2026-12-05). Linux's sleeps are not tied to such a tick.
    /// </summary>
    public static class TimerResolution
    {
        /// <summary>The period asked for, in milliseconds: the finest <c>timeBeginPeriod</c> takes.</summary>
        public const uint PeriodMilliseconds = 1;

        private static bool s_requested;

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        /// <summary>
        /// On Windows, asks for a 1 ms timer for the rest of the process's life (Windows drops the request when the process ends) and returns whether it was granted; elsewhere does nothing
        /// and returns false. A second call asks nothing more.
        /// </summary>
        public static bool UseOneMillisecondTimer()
        {
            if (!OperatingSystem.IsWindows())
                return false;
            if (s_requested)
                return true;
            s_requested = timeBeginPeriod(PeriodMilliseconds) == 0;   // TIMERR_NOERROR
            return s_requested;
        }
    }
}
