using System;

namespace Halcyon.Region.CoreModules.Avatar.Chat
{
    /// <summary>A token bucket (handoff brief 110): <c>capacity</c> at once, <c>perSecond</c> more every second. Not thread-safe: its owner holds a lock.</summary>
    internal sealed class ChatRelayBucket
    {
        private readonly double _capacity;
        private readonly double _perSecond;
        private double _tokens;
        private long _at;

        public ChatRelayBucket(double capacity, double perSecond, long now)
        {
            _capacity = capacity;
            _perSecond = perSecond;
            _tokens = capacity;
            _at = now;
        }

        public bool TryTake(long now)
        {
            Refill(now);
            if (_tokens < 1.0)
                return false;
            _tokens -= 1.0;
            return true;
        }

        /// <summary>Gives back a token taken for something that was then refused elsewhere.</summary>
        public void Refund()
        {
            _tokens = Math.Min(_capacity, _tokens + 1.0);
        }

        /// <summary>Whether the bucket is as full as a new one (its owner has been quiet long enough that forgetting it changes nothing).</summary>
        public bool IsFull(long now)
        {
            Refill(now);
            return _tokens >= _capacity;
        }

        private void Refill(long now)
        {
            if (now > _at)
            {
                _tokens = Math.Min(_capacity, _tokens + (now - _at) * _perSecond / 1000.0);
                _at = now;
            }
        }
    }
}
