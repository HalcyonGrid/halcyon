// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The payment limit of <c>llGiveMoney</c> and <c>llTransferLindenDollars</c> (handoff brief 105 batch S1-11, SECURITY): at most <see cref="MaxPayments"/> payments in <see cref="WindowSeconds"/> seconds
    /// for all the scripts one owner has in one region (the wiki's documented limit). A sliding window of the times of the attempts that were allowed to reach the economy. <b>An attempt counts whatever the
    /// economy answers</b> (the review's finding: a script looping on a payment that is refused for too little money, or to a payee who does not exist, made unlimited calls into the database, so a refusal
    /// must cost a turn too); an attempt the script's own checks refuse (no permission, a bad amount, a bad payee) never reaches the economy and costs nothing. The first refusal of a spell says so and the rest are silent (the caller's <c>announce</c>), so a script that pays in a loop cannot flood the
    /// debug channel. Memory is bounded by the owners who paid in the last window: an owner whose window is empty is forgotten, and a sweep runs at most once a second.
    /// </summary>
    internal static class PaymentRateLimiter
    {
        public const int MaxPayments = 30;
        public const int WindowSeconds = 30;

        private sealed class Window
        {
            public readonly Queue<long> Times = new Queue<long>();
            public bool Announced;
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<(UUID Region, UUID Owner), Window> Windows = new Dictionary<(UUID, UUID), Window>();
        private static long s_lastSweep;

        /// <summary>The clock in milliseconds; tests set it.</summary>
        internal static Func<long> Clock = null;

        private static long Now()
        {
            Func<long> clock = Clock;
            return clock != null ? clock() : Environment.TickCount64;
        }

        /// <summary>How many owners hold a window now (the memory the limiter keeps).</summary>
        internal static int TrackedOwners
        {
            get { lock (Gate) return Windows.Count; }
        }

        internal static void Reset()
        {
            lock (Gate)
            {
                Windows.Clear();
                s_lastSweep = 0;
            }
        }

        internal static bool TryAcquire(UUID region, UUID owner)
        {
            return TryAcquire(region, owner, out _);
        }

        /// <summary>Takes one payment's turn; false (and <paramref name="announce"/> true for the first refusal of a spell) when the owner has had <see cref="MaxPayments"/> in the last <see cref="WindowSeconds"/> seconds.</summary>
        internal static bool TryAcquire(UUID region, UUID owner, out bool announce)
        {
            announce = false;
            long now = Now();
            lock (Gate)
            {
                Sweep(now);
                if (!Windows.TryGetValue((region, owner), out Window window))
                {
                    window = new Window();
                    Windows[(region, owner)] = window;
                }

                Expire(window, now);
                if (window.Times.Count >= MaxPayments)
                {
                    announce = !window.Announced;
                    window.Announced = true;
                    return false;
                }

                window.Times.Enqueue(now);
                window.Announced = false;
                return true;
            }
        }

        private static void Expire(Window window, long now)
        {
            long cutoff = now - WindowSeconds * 1000L;
            // A clock that went back (a wrapped counter) makes every stored time look in the future: start the window again rather than refuse for a long time.
            if (window.Times.Count > 0 && window.Times.Peek() > now)
                window.Times.Clear();
            while (window.Times.Count > 0 && window.Times.Peek() <= cutoff)
                window.Times.Dequeue();
        }

        private static void Sweep(long now)
        {
            if (now - s_lastSweep < 1000 && now >= s_lastSweep)
                return;
            s_lastSweep = now;
            List<(UUID, UUID)> empty = null;
            foreach (KeyValuePair<(UUID Region, UUID Owner), Window> entry in Windows)
            {
                Expire(entry.Value, now);
                if (entry.Value.Times.Count == 0)
                    (empty ??= new List<(UUID, UUID)>()).Add(entry.Key);
            }
            if (empty != null)
                foreach ((UUID, UUID) key in empty)
                    Windows.Remove(key);
        }
    }
}
