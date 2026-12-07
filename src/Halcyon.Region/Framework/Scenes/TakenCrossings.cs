using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The crossings this region took and whose avatar became a root here (ADR 0045 point 6, handoff brief 63c-3, review round 2): remembered for <see cref="ProvisionalRules.TakenLifetime"/> after the avatar has
    /// crossed or teleported on and after its presence has closed, so that the region left, which asks what became of its crossing for up to its whole decision window, is told <c>superseded</c> and never
    /// <c>unknown</c>. An <c>unknown</c> makes it take the avatar back, which would be a second root. Keyed by (avatar, sender, chain, epoch) as the tombstones are, in the region and not in the presence, because the
    /// presence may be gone. At most <see cref="ProvisionalRules.MaxTakenCrossings"/>, the oldest dropped. The one thing it cannot know is a crossing a region took and then lost the memory of by restarting.
    /// </summary>
    internal sealed class TakenCrossings
    {
        private struct Entry
        {
            public UUID Agent;
            public ulong Sender;
            public ulong Chain;
            public uint Epoch;
            public long AtMilliseconds;
        }

        private readonly object _lock = new object();
        private readonly List<Entry> _entries = new List<Entry>();

        /// <summary>The clock (milliseconds) the life of a record is read from; tests set one.</summary>
        internal Func<long> Clock = () => Environment.TickCount64;

        /// <summary>How many records are held, the expired ones included until the next call that prunes.</summary>
        internal int Count
        {
            get { lock (_lock) return _entries.Count; }
        }

        /// <summary>This region took the crossing of <paramref name="epoch"/> of <paramref name="chain"/> that <paramref name="sender"/> sent, and the avatar became a root here.</summary>
        internal void Record(UUID agent, ulong sender, ulong chain, uint epoch)
        {
            lock (_lock)
            {
                long now = Clock();
                Prune(now);
                _entries.RemoveAll(e => e.Agent == agent && e.Sender == sender && e.Chain == chain && e.Epoch == epoch);
                _entries.Add(new Entry { Agent = agent, Sender = sender, Chain = chain, Epoch = epoch, AtMilliseconds = now });
                if (_entries.Count > ProvisionalRules.MaxTakenCrossings)
                    _entries.RemoveAt(0);
            }
        }

        /// <summary>Whether this region took that crossing, and the record is still remembered.</summary>
        internal bool Took(UUID agent, ulong sender, ulong chain, uint epoch)
        {
            lock (_lock)
            {
                Prune(Clock());
                return _entries.Exists(e => e.Agent == agent && e.Sender == sender && e.Chain == chain && e.Epoch == epoch);
            }
        }

        private void Prune(long now)
        {
            long life = (long)ProvisionalRules.TakenLifetime.TotalMilliseconds;
            _entries.RemoveAll(e => now - e.AtMilliseconds > life);
        }
    }
}
