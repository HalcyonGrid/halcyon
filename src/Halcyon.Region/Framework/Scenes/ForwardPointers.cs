using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// Where a held avatar this region passed on went (ADR 0048 point 4): kept for as long as the hold can last, so that a viewer that arrives here late is sent on to the region that holds its avatar now, and so that
    /// the viewer's forwarded controls that reach this region are relayed along it. Memory only: a restart forgets it.
    /// </summary>
    internal sealed class ForwardPointer
    {
        public UUID AgentId;
        public UUID SessionId;

        /// <summary>The secure session id of the viewer's session: what a <c>logoff_user</c> from the user server carries, so that a drop matches this pointer (ADR 0048 point 6).</summary>
        public UUID SecureSessionId;

        /// <summary>The region the avatar was passed to, and the capability path this region gave that region for the viewer's circuit (the one the viewer is sent when that region holds it).</summary>
        public ulong NextHandle;
        public string NextPath;

        /// <summary>What this region took of the ride before it passed it on: the sender, the chain and the epoch the region left's forwarded controls carry.</summary>
        public ulong ReceivedFrom;
        public ulong Chain;
        public uint ReceivedEpoch;

        /// <summary>The epoch this region sent with the avatar: what its relay sends the forwarded controls on with.</summary>
        public uint SentEpoch;

        /// <summary>When the pointer lapses (<see cref="ForwardPointers.Clock"/>): what was left of the 30 s when the avatar went on, plus <see cref="HeldRules.PointerMargin"/>.</summary>
        public long ExpiresAt;

        /// <summary>The relay of the controls this region is forwarded for the avatar, sent on to <see cref="NextHandle"/> (null until the first message).</summary>
        public ControlsForwardingWindow Relay;

        /// <summary>The window this region takes forwarded controls in, as the region entered of a crossing does.</summary>
        public IncomingControlsWindow Incoming;

        /// <summary>When the viewer was last sent on from here (<see cref="ForwardPointers.Clock"/>): a viewer that asks twice in a second is sent once.</summary>
        public long LastRedirectAt = long.MinValue;
    }

    /// <summary>The forward pointers of one region: at most <see cref="HeldRules.PointersPerRegion"/>, one for an avatar, each lapsing at its time.</summary>
    internal sealed class ForwardPointers
    {
        private readonly object _lock = new object();
        private readonly List<ForwardPointer> _pointers = new List<ForwardPointer>();

        /// <summary>The clock (milliseconds) the pointers' lives are read from; tests set one.</summary>
        internal Func<long> Clock = () => Environment.TickCount64;

        /// <summary>How many pointers are held that have not lapsed.</summary>
        internal int Count
        {
            get { lock (_lock) { Prune(); return _pointers.Count; } }
        }

        /// <summary>Whether another pointer can be kept (a pass-on over the cap leaves the rider behind, ADR 0048 point 4).</summary>
        internal bool HasRoom
        {
            get { return Count < HeldRules.PointersPerRegion; }
        }

        /// <summary>Keeps the pointer; one for the avatar at most, so an older one is replaced (the avatar went on from here again).</summary>
        internal void Set(ForwardPointer pointer)
        {
            lock (_lock)
            {
                Prune();
                for (int i = _pointers.Count - 1; i >= 0; i--)
                {
                    if (_pointers[i].AgentId == pointer.AgentId)
                    {
                        _pointers[i].Relay?.Stop();
                        _pointers.RemoveAt(i);
                    }
                }
                _pointers.Add(pointer);
                if (_pointers.Count > HeldRules.PointersPerRegion)
                {
                    _pointers[0].Relay?.Stop();
                    _pointers.RemoveAt(0);
                }
            }
        }

        /// <summary>The pointer of this avatar and session that has not lapsed, or null.</summary>
        internal ForwardPointer Find(UUID agent, UUID session)
        {
            lock (_lock)
            {
                Prune();
                return _pointers.Find(p => p.AgentId == agent && p.SessionId == session);
            }
        }

        /// <summary>The pointer of this avatar that has not lapsed, or null.</summary>
        internal ForwardPointer Find(UUID agent)
        {
            lock (_lock)
            {
                Prune();
                return _pointers.Find(p => p.AgentId == agent);
            }
        }

        /// <summary>A <c>logoff_user</c> with the session's secure session id: the avatar's pointers of that session are dropped (a viewer that comes late is not sent on to a session that is over). True when one was.</summary>
        internal bool Drop(UUID agent, UUID secureSessionId)
        {
            bool dropped = false;
            lock (_lock)
            {
                for (int i = _pointers.Count - 1; i >= 0; i--)
                {
                    if (_pointers[i].AgentId == agent && secureSessionId != UUID.Zero && _pointers[i].SecureSessionId == secureSessionId)
                    {
                        _pointers[i].Relay?.Stop();
                        _pointers.RemoveAt(i);
                        dropped = true;
                    }
                }
            }
            return dropped;
        }

        /// <summary>The avatar is here again (held, or a root): a region holds the avatar or a pointer for it, never both. Returns the pointer that was removed (its relay stopped), or null.</summary>
        internal ForwardPointer Remove(UUID agent)
        {
            ForwardPointer removed = null;
            lock (_lock)
            {
                for (int i = _pointers.Count - 1; i >= 0; i--)
                {
                    if (_pointers[i].AgentId == agent)
                    {
                        _pointers[i].Relay?.Stop();
                        removed = _pointers[i];
                        _pointers.RemoveAt(i);
                    }
                }
            }
            return removed;
        }

        /// <summary>A pointer <see cref="Remove"/> took away is put back, because the hold that replaced it was cancelled: its relay starts again with the first message, and one that has lapsed is not kept.</summary>
        internal void Restore(ForwardPointer pointer)
        {
            if (pointer == null || pointer.ExpiresAt <= Clock())
                return;
            pointer.Relay = null;
            Set(pointer);
        }

        private void Prune()
        {
            long now = Clock();
            for (int i = _pointers.Count - 1; i >= 0; i--)
            {
                if (_pointers[i].ExpiresAt <= now)
                {
                    _pointers[i].Relay?.Stop();
                    _pointers.RemoveAt(i);
                }
            }
        }
    }
}
