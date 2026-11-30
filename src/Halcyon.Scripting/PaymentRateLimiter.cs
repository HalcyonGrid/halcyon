// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The payment limit of <c>llGiveMoney</c> and <c>llTransferLindenDollars</c> (handoff brief 105 batch S1-11, SECURITY): at most <see cref="MaxPayments"/> payments in <see cref="WindowSeconds"/> seconds
    /// for all the scripts one owner has in one region (the wiki's documented limit). A sliding window of the times of the payments that were allowed; a payment the economy then refused is given back
    /// (<see cref="Refund"/>), so only payments that moved money count. The first refusal of a spell says so and the rest are silent (the caller's <c>announce</c>), so a script that pays in a loop cannot flood the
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

        /// <summary>Gives back the most recent turn of an owner whose payment the economy refused.</summary>
        internal static void Refund(UUID region, UUID owner)
        {
            lock (Gate)
            {
                if (!Windows.TryGetValue((region, owner), out Window window) || window.Times.Count == 0)
                    return;
                // A queue gives up its oldest first: rebuild without the newest (a refund is rare, a window at most 30 long).
                long[] times = window.Times.ToArray();
                window.Times.Clear();
                for (int i = 0; i < times.Length - 1; i++)
                    window.Times.Enqueue(times[i]);
                if (window.Times.Count == 0)
                    Windows.Remove((region, owner));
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
