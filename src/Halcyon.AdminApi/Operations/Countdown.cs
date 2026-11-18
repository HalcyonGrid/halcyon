using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.AdminApi.Operations
{
    /// <summary>
    /// The countdown of a shutdown or restart with <c>delaySeconds</c> (ADR 0037 decision 5), the logic of the old <c>Scene.Restart</c> and of the old
    /// remote admin's <c>Region.Shutdown</c> extracted: an alert at the start with the whole time, then one at each whole minute left, and at 30 and 15
    /// seconds, and then the end. Time passes through a delay function, so a test runs a ten-minute countdown instantly and sees every mark.
    /// </summary>
    public static class Countdown
    {
        /// <summary>The seconds left at which agents are told, in the order they are told, for a countdown of <paramref name="seconds"/>.</summary>
        public static IReadOnlyList<int> Marks(int seconds)
        {
            if (seconds < 0)
                throw new ArgumentOutOfRangeException(nameof(seconds));
            List<int> marks = new List<int>();
            if (seconds > 0)
                marks.Add(seconds);
            for (int minute = (seconds - 1) / 60 * 60; minute >= 60; minute -= 60)
                marks.Add(minute);
            foreach (int last in new[] { 30, 15 })
            {
                if (last < seconds)
                    marks.Add(last);
            }
            return marks.Distinct().OrderByDescending(m => m).ToList();
        }

        /// <summary>
        /// Waits <paramref name="seconds"/>, calling <paramref name="notify"/> with the seconds left at each of <see cref="Marks"/>.
        /// Throws <see cref="OperationCanceledException"/> as soon as <paramref name="cancel"/> is cancelled (the caller says "aborted").
        /// </summary>
        /// <param name="delay">Waits for a time; <see cref="Task.Delay(TimeSpan, CancellationToken)"/> in the process.</param>
        public static async Task RunAsync(int seconds, Func<TimeSpan, CancellationToken, Task> delay, Func<int, Task> notify, CancellationToken cancel)
        {
            int remaining = seconds;
            foreach (int mark in Marks(seconds))
            {
                cancel.ThrowIfCancellationRequested();
                if (remaining > mark)
                {
                    await delay(TimeSpan.FromSeconds(remaining - mark), cancel);
                    remaining = mark;
                }
                await notify(mark);
            }

            cancel.ThrowIfCancellationRequested();
            if (remaining > 0)
                await delay(TimeSpan.FromSeconds(remaining), cancel);
            cancel.ThrowIfCancellationRequested();
        }
    }
}
