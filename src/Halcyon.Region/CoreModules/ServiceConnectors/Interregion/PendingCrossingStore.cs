using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.ServiceConnectors.Interregion
{
    /// <summary>
    /// What the receiving region remembers of an object crossing so that the sender can cancel it (handoff brief 64 stage b, item 3). The sender gives up on a create that timed out and then
    /// sends <c>DELETE /object2/&lt;id&gt;/&lt;handle&gt;/</c> with the create's nonce, so that a create which arrives late does not rez an object the sender has already put back.
    /// <para>
    /// A delete is honoured only for an object that came in through a create with that nonce (or, when the create has not arrived, as a cancel recorded for exactly that object and nonce): a caller
    /// who holds the grid key cannot name any other object of the region. A record is single use, lives <see cref="Lifetime"/> (the sender's create timeout is 15 s and the receiver's rez limit 10 s), and the
    /// store holds at most <see cref="Capacity"/> of them: a flood of invented nonces pushes the oldest out and never grows it. Nothing is added before the call is validated by the caller (a region of this
    /// process, a non-zero nonce and object id, and, for a cancel with no record, an object that is not already in the region).
    /// </para>
    /// </summary>
    public sealed class PendingCrossingStore
    {
        /// <summary>The most records held at once; the oldest is dropped to make room.</summary>
        public const int Capacity = 256;

        /// <summary>How long a record lives: a create that arrives later than this is not cancelled, and a cancel of one is forgotten.</summary>
        public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

        public enum CreateDecision
        {
            /// <summary>Go ahead and rez; the create is recorded (or, with no nonce, cannot be cancelled).</summary>
            Proceed,
            /// <summary>The sender cancelled this create before it arrived: do not rez.</summary>
            Cancelled,
        }

        public enum DeleteDecision
        {
            /// <summary>The object came in through this create: delete it.</summary>
            DeleteObject,
            /// <summary>The create is being handled now: it deletes the object when it is done.</summary>
            CancelInFlight,
            /// <summary>The create has not arrived: a cancel is recorded for it.</summary>
            Recorded,
            /// <summary>Not ours to delete: no nonce, a nonce that belongs to another object, or an object the region already had.</summary>
            Refused,
        }

        private enum State { InFlight, Created, CancelRequested, CancelWhileInFlight }

        private sealed class Entry
        {
            public UUID ObjectId;
            public State State;
            public long ExpiresAt;
            public long Sequence;
        }

        private readonly object _lock = new object();
        private readonly Dictionary<(ulong, long), Entry> _entries = new Dictionary<(ulong, long), Entry>();
        private readonly Func<long> _nowMs;
        private long _sequence;

        public PendingCrossingStore() : this(() => Environment.TickCount64)
        {
        }

        public PendingCrossingStore(Func<long> nowMilliseconds)
        {
            _nowMs = nowMilliseconds;
        }

        /// <summary>The number of records held now.</summary>
        public int Count
        {
            get { lock (_lock) { Purge(); return _entries.Count; } }
        }

        /// <summary>Called when a create arrives, before the object is rezzed.</summary>
        public CreateDecision BeginCreate(ulong regionHandle, long nonce, UUID objectId)
        {
            if (nonce == 0 || objectId == UUID.Zero)
                return CreateDecision.Proceed;

            lock (_lock)
            {
                Purge();
                if (_entries.TryGetValue((regionHandle, nonce), out Entry existing))
                {
                    if (existing.State == State.CancelRequested && existing.ObjectId == objectId)
                    {
                        _entries.Remove((regionHandle, nonce));
                        return CreateDecision.Cancelled;
                    }

                    // A nonce already in use for something else: the create goes ahead and cannot be cancelled, and the record of the other stays as it is.
                    return CreateDecision.Proceed;
                }

                Add(regionHandle, nonce, objectId, State.InFlight);
                return CreateDecision.Proceed;
            }
        }

        /// <summary>
        /// Called when the create has been handled. Returns true when the sender cancelled it while it was being handled and the object that was rezzed must now be deleted
        /// (the record is gone). A rez that failed leaves nothing.
        /// </summary>
        public bool CompleteCreate(ulong regionHandle, long nonce, UUID objectId, bool rezzed)
        {
            if (nonce == 0)
                return false;

            lock (_lock)
            {
                if (!_entries.TryGetValue((regionHandle, nonce), out Entry entry) || entry.ObjectId != objectId)
                    return false;

                if (!rezzed)
                {
                    _entries.Remove((regionHandle, nonce));
                    return false;
                }

                if (entry.State == State.CancelWhileInFlight)
                {
                    _entries.Remove((regionHandle, nonce));
                    return true;
                }

                if (entry.State == State.InFlight)
                    entry.State = State.Created;
                return false;
            }
        }

        /// <summary>
        /// Called when a delete arrives, after the key, the region and the ids have been checked. <paramref name="objectIsInRegion"/> says whether the region already has an object with this id
        /// (an object it has and that no crossing with this nonce brought in is never deleted).
        /// </summary>
        public DeleteDecision RequestDelete(ulong regionHandle, long nonce, UUID objectId, bool objectIsInRegion)
        {
            if (nonce == 0 || objectId == UUID.Zero)
                return DeleteDecision.Refused;

            lock (_lock)
            {
                Purge();
                if (_entries.TryGetValue((regionHandle, nonce), out Entry entry))
                {
                    if (entry.ObjectId != objectId)
                        return DeleteDecision.Refused;

                    switch (entry.State)
                    {
                        case State.Created:
                            _entries.Remove((regionHandle, nonce));
                            return DeleteDecision.DeleteObject;
                        case State.InFlight:
                            entry.State = State.CancelWhileInFlight;
                            return DeleteDecision.CancelInFlight;
                        case State.CancelWhileInFlight:
                            return DeleteDecision.CancelInFlight;
                        default:
                            return DeleteDecision.Recorded;
                    }
                }

                if (objectIsInRegion)
                    return DeleteDecision.Refused;

                Add(regionHandle, nonce, objectId, State.CancelRequested);
                return DeleteDecision.Recorded;
            }
        }

        private void Add(ulong regionHandle, long nonce, UUID objectId, State state)
        {
            if (_entries.Count >= Capacity)
            {
                (ulong, long) oldestKey = default;
                long oldest = long.MaxValue;
                foreach (KeyValuePair<(ulong, long), Entry> pair in _entries)
                {
                    if (pair.Value.Sequence < oldest)
                    {
                        oldest = pair.Value.Sequence;
                        oldestKey = pair.Key;
                    }
                }
                _entries.Remove(oldestKey);
            }

            _entries[(regionHandle, nonce)] = new Entry { ObjectId = objectId, State = state, ExpiresAt = _nowMs() + (long)Lifetime.TotalMilliseconds, Sequence = ++_sequence };
        }

        private void Purge()
        {
            long now = _nowMs();
            List<(ulong, long)> expired = null;
            foreach (KeyValuePair<(ulong, long), Entry> pair in _entries)
            {
                if (pair.Value.ExpiresAt <= now)
                    (expired ??= new List<(ulong, long)>()).Add(pair.Key);
            }

            if (expired != null)
                foreach ((ulong, long) key in expired)
                    _entries.Remove(key);
        }
    }
}
