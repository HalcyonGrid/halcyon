// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The inventory transfer throttle of <c>llGiveAgentInventory</c> and <c>llTransferOwnership</c> (brief 123 item B3, SECURITY): the wiki names a throttle (<c>TRANSFER_THROTTLE</c>) and states no figure, so the
    /// figures are Halcyon's: for all the scripts one owner has in one region, at most <see cref="MaxPerOwner"/> transfers in <see cref="WindowSeconds"/> seconds, and at most <see cref="MaxPerTarget"/> of them to
    /// one recipient (so a script cannot bury one resident in offers, and one owner's spam does not use another owner's turns). A sliding window of the times of the transfers that reached a recipient's inventory
    /// (or would have, had the recipient not muted the sender). <b>A call that is refused for a reason of its own (a bad list, no target, no permission) costs nothing</b> and a call that is refused by the throttle
    /// costs nothing either, so a script that keeps trying cannot extend its own wait; <b>a call that reaches the recipient's inventory uses a turn whatever comes of it</b> (a refused destination path, a failed write),
    /// so it cannot probe the inventory for free. Memory is bounded by the owners and recipients of the last window: a window that is empty is forgotten, and a sweep runs at most once a second.
    /// </summary>
    internal static class GiftRateLimiter
    {
        public const int MaxPerOwner = 30;
        public const int MaxPerTarget = 10;
        public const int WindowSeconds = 60;

        private static readonly object Gate = new object();
        private static readonly Dictionary<(UUID Region, UUID Owner, UUID Target), Queue<long>> Windows = new Dictionary<(UUID, UUID, UUID), Queue<long>>();
        private static long s_lastSweep;

        /// <summary>The clock in milliseconds; tests set it.</summary>
        internal static Func<long> Clock = null;

        private static long Now()
        {
            Func<long> clock = Clock;
            return clock != null ? clock() : Environment.TickCount64;
        }

        /// <summary>How many windows are held now (the memory the limiter keeps).</summary>
        internal static int TrackedWindows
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

        /// <summary>Takes one transfer's turn for the owner and for the owner's recipient together; false (and nothing taken) when either has had its share in the last window.</summary>
        internal static bool TryAcquire(UUID region, UUID owner, UUID target)
        {
            long now = Now();
            lock (Gate)
            {
                Sweep(now);
                Queue<long> forOwner = WindowOf((region, owner, UUID.Zero), now);
                Queue<long> forTarget = WindowOf((region, owner, target), now);
                if (forOwner.Count >= MaxPerOwner || forTarget.Count >= MaxPerTarget)
                {
                    DropIfEmpty((region, owner, UUID.Zero), forOwner);
                    DropIfEmpty((region, owner, target), forTarget);
                    return false;
                }

                forOwner.Enqueue(now);
                forTarget.Enqueue(now);
                return true;
            }
        }

        private static Queue<long> WindowOf((UUID, UUID, UUID) key, long now)
        {
            if (!Windows.TryGetValue(key, out Queue<long> window))
            {
                window = new Queue<long>();
                Windows[key] = window;
            }
            Expire(window, now);
            return window;
        }

        private static void DropIfEmpty((UUID, UUID, UUID) key, Queue<long> window)
        {
            if (window.Count == 0)
                Windows.Remove(key);
        }

        private static void Expire(Queue<long> window, long now)
        {
            long cutoff = now - WindowSeconds * 1000L;
            // A clock that went back (a wrapped counter) makes every stored time look in the future: start the window again rather than refuse for a long time.
            if (window.Count > 0 && window.Peek() > now)
                window.Clear();
            while (window.Count > 0 && window.Peek() <= cutoff)
                window.Dequeue();
        }

        private static void Sweep(long now)
        {
            if (now - s_lastSweep < 1000 && now >= s_lastSweep)
                return;
            s_lastSweep = now;
            List<(UUID, UUID, UUID)> empty = null;
            foreach (KeyValuePair<(UUID Region, UUID Owner, UUID Target), Queue<long>> entry in Windows)
            {
                Expire(entry.Value, now);
                if (entry.Value.Count == 0)
                    (empty ??= new List<(UUID, UUID, UUID)>()).Add(entry.Key);
            }
            if (empty != null)
                foreach ((UUID, UUID, UUID) key in empty)
                    Windows.Remove(key);
        }
    }

    /// <summary>
    /// The teleport throttle of <c>llTeleportAgent</c> and <c>llTeleportAgentGlobalCoords</c> (brief 123 item B3, SECURITY), as the wiki measured it: <b>four teleports at once, then one every 1.4 seconds</b> (a token
    /// bucket of <see cref="Capacity"/> that refills one every <see cref="RefillMilliseconds"/>), and when a call is refused the first time the avatar is locked out for <see cref="LockoutSeconds"/> seconds from
    /// that refusal, whatever the bucket refills meanwhile ("further teleports fail until 10 seconds have passed since the first throttle message"). Kept per avatar and region (only the owner is ever
    /// teleported, so this is the owner's rate over all the scripts and attachments they have), in memory bounded by the avatars teleported in the last minute.
    /// </summary>
    internal static class TeleportRateLimiter
    {
        public const int Capacity = 4;
        public const long RefillMilliseconds = 1400;
        public const int LockoutSeconds = 10;

        private sealed class Bucket
        {
            public double Tokens = Capacity;
            public long Stamp;
            public long LockedUntil;
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<(UUID Region, UUID Agent), Bucket> Buckets = new Dictionary<(UUID, UUID), Bucket>();
        private static long s_lastSweep;

        /// <summary>The clock in milliseconds; tests set it.</summary>
        internal static Func<long> Clock = null;

        private static long Now()
        {
            Func<long> clock = Clock;
            return clock != null ? clock() : Environment.TickCount64;
        }

        internal static int TrackedAvatars
        {
            get { lock (Gate) return Buckets.Count; }
        }

        internal static void Reset()
        {
            lock (Gate)
            {
                Buckets.Clear();
                s_lastSweep = 0;
            }
        }

        /// <summary>Takes one teleport's turn; false when the avatar has had its share, and <paramref name="announce"/> is true for the refusal that starts a lockout (the one the script is told of).</summary>
        internal static bool TryAcquire(UUID region, UUID agent, out bool announce)
        {
            announce = false;
            long now = Now();
            lock (Gate)
            {
                Sweep(now);
                if (!Buckets.TryGetValue((region, agent), out Bucket bucket))
                {
                    bucket = new Bucket { Stamp = now };
                    Buckets[(region, agent)] = bucket;
                }

                Refill(bucket, now);
                if (bucket.LockedUntil != 0)
                {
                    if (now < bucket.LockedUntil)
                        return false;
                    bucket.LockedUntil = 0;
                }

                if (bucket.Tokens < 1.0)
                {
                    bucket.LockedUntil = now + LockoutSeconds * 1000L;
                    announce = true;
                    return false;
                }

                bucket.Tokens -= 1.0;
                return true;
            }
        }

        private static void Refill(Bucket bucket, long now)
        {
            // A clock that went back (a wrapped counter) is no time passed.
            if (now < bucket.Stamp)
                bucket.Stamp = now;
            bucket.Tokens = Math.Min(Capacity, bucket.Tokens + (now - bucket.Stamp) / (double)RefillMilliseconds);
            bucket.Stamp = now;
        }

        private static void Sweep(long now)
        {
            if (now - s_lastSweep < 1000 && now >= s_lastSweep)
                return;
            s_lastSweep = now;
            List<(UUID, UUID)> idle = null;
            foreach (KeyValuePair<(UUID Region, UUID Agent), Bucket> entry in Buckets)
            {
                Bucket bucket = entry.Value;
                Refill(bucket, now);
                if (bucket.Tokens >= Capacity && (bucket.LockedUntil == 0 || now >= bucket.LockedUntil))
                    (idle ??= new List<(UUID, UUID)>()).Add(entry.Key);
            }
            if (idle != null)
                foreach ((UUID, UUID) key in idle)
                    Buckets.Remove(key);
        }
    }
}
