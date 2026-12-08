using System;
using System.Diagnostics;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What <see cref="AuthorityRecord.TryAccept"/> decided about a crossing's epoch.</summary>
    public enum EpochDecision
    {
        /// <summary>The update is from a region of the previous minor (epoch 0): a crossing of today's kind. Nothing is compared and nothing is recorded; the record the region held, if any, is forgotten.</summary>
        Unversioned,

        /// <summary>The epoch is higher than the one this region recorded of the same chain, or is of another chain (or none is recorded): it is recorded with the sender.</summary>
        Accepted,

        /// <summary>The epoch is lower than or equal to one this region recorded of the same chain: a late or repeated update, refused.</summary>
        Stale,
    }

    /// <summary>
    /// What a region holds of one avatar's authority epoch (ADR 0045 point 1, handoff brief 63c-2): the epoch it last took or sent, and the region it came from. An epoch of 0 is "no record" (the avatar logged in
    /// here, or its chain of epochs ended). A record that nothing has touched for <see cref="Lifetime"/> is no record either: the epoch settles a late or repeated update, which has no meaning minutes later, and a
    /// stale record on a presence that stayed (a child presence of a region the avatar left) must never refuse a fresh chain.
    /// <para>
    /// <b>The chain.</b> Between regions of this minor each crossing or teleport carries one more than the sender holds, and a <b>chain identifier</b>: a random non-zero 64-bit number the region that starts a chain
    /// (the sender that holds nothing) draws, carried with every epoch of the chain and recorded with it. A crossing that touches a region of the previous minor ends the chain (ADR 0047 point 7): the region that
    /// sent to it, and the region that received from it, <see cref="Forget"/> the record, and the next crossing between regions of this minor starts a new one. Only those two regions forget, though: any other
    /// region of this minor keeps its record until it expires (<see cref="Lifetime"/>), and the new chain begins at 2 again. So <b>epochs are compared only within one chain</b>: an update of another chain than the one
    /// held is a new chain and is accepted (it replaces the record), and an update of the same chain that is not higher is stale. Without the identifier a region that still held an old record would refuse the fresh
    /// chain's first crossing, which a region of the previous minor never does (ADR 0047 point 7). Epoch 0 is the previous minor's crossing and carries no chain. The price is that a late update of a chain that
    /// has since ended, arriving after a new chain's first update, is taken as yet another chain; it would have to be delayed past a whole crossing through a region of the previous minor and back.
    /// </para>
    /// </summary>
    public sealed class AuthorityRecord
    {
        /// <summary>How long a record is kept without being touched (several times the longest a crossing is waited for, 10 s).</summary>
        public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

        private readonly object _lock = new object();
        private uint _epoch;
        private ulong _chain;
        private ulong _sender;
        private long _recordedAt;

        /// <summary>The epoch held, 0 for none.</summary>
        public uint Epoch
        {
            get { return Current(Stopwatch.GetTimestamp(), out _); }
        }

        /// <summary>The chain the held epoch belongs to; 0 when there is none.</summary>
        public ulong Chain
        {
            get { Current(Stopwatch.GetTimestamp(), out _); lock (_lock) return _epoch == 0 ? 0 : _chain; }
        }

        /// <summary>The region (by handle) the held epoch came from or was sent by; 0 when there is none.</summary>
        public ulong Sender
        {
            get { Current(Stopwatch.GetTimestamp(), out ulong sender); return sender; }
        }

        /// <summary>The epoch and the sender, read together.</summary>
        public uint Read(out ulong sender)
        {
            return Current(Stopwatch.GetTimestamp(), out sender);
        }

        /// <summary>The epoch, the sender and the chain it belongs to, read together (0, 0 and 0 when there is none).</summary>
        public uint Read(out ulong sender, out ulong chain)
        {
            lock (_lock)
            {
                uint epoch = Current(Stopwatch.GetTimestamp(), out sender);
                chain = epoch == 0 ? 0 : _chain;
                return epoch;
            }
        }

        private uint Current(long now, out ulong sender)
        {
            lock (_lock)
            {
                if (_epoch != 0 && Stopwatch.GetElapsedTime(_recordedAt, now) > Lifetime)
                    _epoch = 0;
                sender = _epoch == 0 ? 0 : _sender;
                return _epoch;
            }
        }

        /// <summary>
        /// The epoch a crossing or teleport sent from here carries: one more than the epoch held (an avatar that logged in, or whose chain ended, holds 1), recorded at once as held by this region <paramref name="self"/>,
        /// so that a retry after a failed attempt, or a crossing back, is higher again.
        /// </summary>
        public uint NextForSending(ulong self)
        {
            return NextForSending(self, out _);
        }

        /// <param name="chain">The chain the epoch belongs to, to be sent with it: the one held, or, when nothing is held, a new one.</param>
        public uint NextForSending(ulong self, out ulong chain)
        {
            return NextForSending(self, Stopwatch.GetTimestamp(), out chain);
        }

        internal uint NextForSending(ulong self, long now, out ulong chain)
        {
            lock (_lock)
            {
                uint held = Current(now, out _);
                if (held == 0)
                    _chain = NewChain();   // nothing held: this crossing starts a chain
                uint next = (held == 0 ? 1u : held) + 1u;
                if (next == 0)
                    next = 2;   // 4 billion crossings later: wrapped to 0, which would read as the previous minor
                _epoch = next;
                _sender = self;
                _recordedAt = now;
                chain = _chain;
                return next;
            }
        }

        /// <summary>
        /// The epoch the next crossing from here would carry, <b>without recording it</b>: one more than the epoch held, with its chain. 0 (and no chain) when nothing is held. For an avatar on foot that crosses on alone while
        /// its viewer is late (ADR 0048 point 12): a region left that asks about the crossing it sent still finds the epoch it sent held here when the neighbour does not take the avatar, so that it is never told
        /// <c>unknown</c> for a crossing this region took.
        /// </summary>
        public uint PeekNextForSending(out ulong chain)
        {
            lock (_lock)
            {
                uint held = Current(Stopwatch.GetTimestamp(), out _);
                chain = held == 0 ? 0 : _chain;
                if (held == 0)
                    return 0;
                uint next = held + 1u;
                return next == 0 ? 2u : next;
            }
        }

        private static ulong NewChain()
        {
            Span<byte> bytes = stackalloc byte[8];
            ulong chain;
            do
            {
                System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
                chain = BitConverter.ToUInt64(bytes);
            }
            while (chain == 0);
            return chain;
        }

        /// <summary>
        /// The decision for an update that carries <paramref name="epoch"/> of <paramref name="chain"/> from <paramref name="sender"/>: never compared when the epoch is 0; recorded when it is of another chain than the one held
        /// (a new chain replaces the record) or higher than the one held within the same chain.
        /// </summary>
        public EpochDecision TryAccept(uint epoch, ulong chain, ulong sender)
        {
            return TryAccept(epoch, chain, sender, Stopwatch.GetTimestamp());
        }

        internal EpochDecision TryAccept(uint epoch, ulong chain, ulong sender, long now)
        {
            lock (_lock)
            {
                if (epoch == 0)
                {
                    // The previous minor's crossing: its chain ends here, and nothing it carries is compared with what this region holds.
                    _epoch = 0;
                    _chain = 0;
                    _sender = 0;
                    return EpochDecision.Unversioned;
                }

                uint held = Current(now, out _);
                // Epochs are compared only within one chain: an update of another chain than the one held starts a new chain here and replaces the record, whatever its number.
                if (held != 0 && chain == _chain && epoch <= held)
                    return EpochDecision.Stale;

                _epoch = epoch;
                _chain = chain;
                _sender = sender;
                _recordedAt = now;
                return EpochDecision.Accepted;
            }
        }

        /// <summary>The chain ended (the other region of a crossing is of the previous minor): the record goes, and the next crossing between regions of this minor starts a new one.</summary>
        public void Forget()
        {
            lock (_lock)
            {
                _epoch = 0;
                _chain = 0;
                _sender = 0;
            }
        }
    }
}
