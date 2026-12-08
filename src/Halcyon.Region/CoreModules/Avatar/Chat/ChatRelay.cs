using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using LibreMetaverse;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using log4net;

namespace Halcyon.Region.CoreModules.Avatar.Chat
{
    /// <summary>
    /// The sending side of chat relayed to a neighbouring region in another process (handoff brief 110 part 2): one ordered, bounded queue per (sending region, neighbour), each with one task that sends
    /// its messages one at a time, so two lines from one speaker never arrive swapped and a script that shouts in a loop costs one small request per message and no more. A full queue drops its
    /// <b>oldest</b> message to take a new one, and counts it. A neighbour of the previous minor has no endpoint: its <c>404</c> is "not there" (ADR 0047), the messages meanwhile are dropped, and it is not
    /// asked again for <see cref="ChatRelayRules.NotThereBackoff"/>. A neighbour that does not answer at all is left alone for <see cref="ChatRelayRules.NoAnswerBackoff"/>.
    /// <para>
    /// Nothing here is logged but handles, counts and statuses: never a chat text, a name or an id (AGENTS.md rule 14).
    /// </para>
    /// </summary>
    public sealed class ChatRelay : IDisposable
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// How a message reaches a neighbour: the neighbour's record and the body; the HTTP status it answered, or 0 for no answer (a closed connection, a time-out). Tests replace it.
        /// </summary>
        internal Func<SimpleRegionInfo, byte[], Task<int>> Post;

        /// <summary>The clock, in milliseconds. Tests replace it.</summary>
        internal Func<long> NowMilliseconds = () => Environment.TickCount64;

        private readonly string _gridKey;
        private readonly ConcurrentDictionary<(ulong From, ulong To), Queue> _queues = new ConcurrentDictionary<(ulong, ulong), Queue>();
        private bool _disposed;

        public ChatRelay(string gridKey)
        {
            _gridKey = gridKey;
            Post = (target, body) => SendOverHttp(target, body, _gridKey);
        }

        /// <summary>
        /// Queues one message from <paramref name="from"/> for the neighbour with the handle <paramref name="to"/>. Returns false, and counts a drop, when the neighbour is in its back-off. The
        /// neighbour's address is looked up when the message is sent (<c>from.SurroundingRegions</c>: the neighbours the region knows are up). When the queue is full the oldest line of an
        /// <b>object</b> is dropped to take a new one, an avatar's only when the queue holds nothing else: <paramref name="avatar"/> says whose line this is.
        /// </summary>
        public bool Send(Scene from, ulong to, byte[] body, bool avatar = false)
        {
            if (_disposed)
                return false;

            (ulong, ulong) key = (from.RegionInfo.RegionHandle, to);
            Queue queue = _queues.GetOrAdd(key, k => new Queue(this, from, to));
            if (!ReferenceEquals(queue.From, from))
            {
                // The region was closed and came back (or moved away and returned) in this process: its new scene speaks for it, on a queue of its own (the old one belongs to a scene that is gone).
                lock (_queues)
                {
                    if (_queues.TryGetValue(key, out queue) && !ReferenceEquals(queue.From, from))
                    {
                        queue.Complete();
                        queue = new Queue(this, from, to);
                        _queues[key] = queue;
                    }
                }
            }
            if (NowMilliseconds() < queue.SilentUntil)
            {
                from.StatsReporter?.Measurements.ChatWasDropped();
                return false;
            }

            queue.Enqueue(body, avatar);
            return true;
        }

        private readonly Dictionary<UUID, ChatRelayBucket> _speakers = new Dictionary<UUID, ChatRelayBucket>();
        private long _lastSweep;

        /// <summary>
        /// Whether a speaker may put another line on the queues to the neighbours: a bucket of its own (<see cref="ChatRelayRules.ObjectBurst"/> and <see cref="ChatRelayRules.ObjectPerSecond"/> for an object,
        /// the avatar figures for an avatar), so that one speaker, however many lines a script makes it say, cannot fill a neighbour's lane. The table of speakers is bounded.
        /// </summary>
        public bool AdmitSpeaker(UUID speaker, bool avatar)
        {
            lock (_speakers)
            {
                long now = NowMilliseconds();
                if (!_speakers.TryGetValue(speaker, out ChatRelayBucket bucket))
                {
                    if (_speakers.Count >= ChatRelayRules.SpeakerTable)
                    {
                        // forget those quiet long enough to have their whole burst again (they would be new ones), at most four times a second
                        if (now - _lastSweep >= 250)
                        {
                            _lastSweep = now;
                            List<UUID> quiet = new List<UUID>();
                            foreach (KeyValuePair<UUID, ChatRelayBucket> pair in _speakers)
                                if (pair.Value.IsFull(now))
                                    quiet.Add(pair.Key);
                            foreach (UUID key in quiet)
                                _speakers.Remove(key);
                        }
                        if (_speakers.Count >= ChatRelayRules.SpeakerTable)
                            return false;
                    }
                    _speakers[speaker] = bucket = avatar
                        ? new ChatRelayBucket(ChatRelayRules.AvatarBurst, ChatRelayRules.AvatarPerSecond, now)
                        : new ChatRelayBucket(ChatRelayRules.ObjectBurst, ChatRelayRules.ObjectPerSecond, now);
                }
                return bucket.TryTake(now);
            }
        }

        /// <summary>The speakers the limiter holds a bucket for (tests).</summary>
        internal int SpeakersTracked
        {
            get { lock (_speakers) return _speakers.Count; }
        }

        /// <summary>How long ago, if ever, a neighbour answered 404 and so is left alone; for the tests: milliseconds the back-off has left, 0 when none.</summary>
        internal long BackoffLeft(ulong from, ulong to)
        {
            return _queues.TryGetValue((from, to), out Queue queue) ? Math.Max(0, queue.SilentUntil - NowMilliseconds()) : 0;
        }

        /// <summary>
        /// A neighbour said it is up (its up message: it started, or restarted on another build): the silence its <c>404</c> or its silence earned ends, as it may have the endpoint now.
        /// </summary>
        public void NeighbourIsUp(ulong from, ulong to)
        {
            if (_queues.TryGetValue((from, to), out Queue queue))
                queue.EndSilence();
        }

        /// <summary>The messages waiting in the queue to a neighbour (tests).</summary>
        internal int Waiting(ulong from, ulong to)
        {
            return _queues.TryGetValue((from, to), out Queue queue) ? queue.Count : 0;
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (Queue queue in _queues.Values)
                queue.Complete();
        }

        private static async Task<int> SendOverHttp(SimpleRegionInfo target, byte[] body, string gridKey)
        {
            PooledRequest request = GridKeyRequest.Create(target.InsecurePublicHTTPServerURI + "/chat/", gridKey);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.ContentLength = body.Length;
            request.Timeout = ChatRelayRules.SendTimeoutMilliseconds;
            request.ReadWriteTimeout = ChatRelayRules.SendTimeoutMilliseconds;
            request.DiscardBody = true;   // only the status is wanted

            try
            {
                using (var cancel = new System.Threading.CancellationTokenSource(ChatRelayRules.SendTimeoutMilliseconds))
                using (cancel.Token.Register(() => request.Abort(), useSynchronizationContext: false))
                {
                    using (Stream stream = await request.GetRequestStreamAsync().ConfigureAwait(false))
                        await stream.WriteAsync(body, 0, body.Length, cancel.Token).ConfigureAwait(false);

                    using (PooledResponse response = await request.GetResponseAsync().ConfigureAwait(false))
                    {
                        using (Stream answer = response.GetResponseStream())
                            await answer.CopyToAsync(Stream.Null, cancel.Token).ConfigureAwait(false);
                        return (int)response.StatusCode;
                    }
                }
            }
            catch (WebException e) when (e.Response is PooledResponse refused)
            {
                int status = (int)refused.StatusCode;
                refused.Dispose();
                return status;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private sealed class Queue
        {
            private readonly ChatRelay _owner;
            private readonly Scene _from;
            private readonly ulong _to;
            private readonly object _lock = new object();
            private readonly LinkedList<(byte[] Body, bool Avatar)> _items = new LinkedList<(byte[], bool)>();
            private readonly System.Threading.SemaphoreSlim _signal = new System.Threading.SemaphoreSlim(0);
            private bool _complete;
            private long _silentUntil;

            public Queue(ChatRelay owner, Scene from, ulong to)
            {
                _owner = owner;
                _from = from;
                _to = to;
                Task.Run(Pump);
            }

            public Scene From
            {
                get { return _from; }
            }

            public long SilentUntil
            {
                get { return System.Threading.Volatile.Read(ref _silentUntil); }
            }

            public int Count
            {
                get { lock (_lock) return _items.Count; }
            }

            /// <summary>Adds a line at the end. When the queue is full its oldest line goes first: the oldest object's, and an avatar's only when there is no object's left.</summary>
            public void Enqueue(byte[] body, bool avatar)
            {
                bool dropped = false;
                lock (_lock)
                {
                    if (_complete)
                        dropped = true;
                    else
                    {
                        if (_items.Count >= ChatRelayRules.QueueLength)
                        {
                            LinkedListNode<(byte[] Body, bool Avatar)> victim = _items.First;
                            for (LinkedListNode<(byte[] Body, bool Avatar)> node = _items.First; node != null; node = node.Next)
                            {
                                if (!node.Value.Avatar)
                                {
                                    victim = node;
                                    break;
                                }
                            }
                            _items.Remove(victim);
                            _from.StatsReporter?.Measurements.ChatWasDropped();
                            _items.AddLast((body, avatar));
                            return;   // the count did not change: the pump has a signal for each line that is there
                        }
                        _items.AddLast((body, avatar));
                    }
                }

                if (dropped)
                    _from.StatsReporter?.Measurements.ChatWasDropped();
                else
                    _signal.Release();
            }

            public void EndSilence()
            {
                System.Threading.Volatile.Write(ref _silentUntil, 0);
            }

            /// <summary>Stops the queue: what it still holds is not sent (a closed region's, or a disposed module's).</summary>
            public void Complete()
            {
                lock (_lock)
                {
                    _complete = true;
                    _items.Clear();
                }
                _signal.Release();
            }

            private async Task Pump()
            {
                while (true)
                {
                    await _signal.WaitAsync().ConfigureAwait(false);
                    byte[] body;
                    lock (_lock)
                    {
                        if (_complete)
                            return;
                        if (_items.Count == 0)
                            continue;
                        body = _items.First.Value.Body;
                        _items.RemoveFirst();
                    }
                    await SendOne(body).ConfigureAwait(false);
                }
            }

            private async Task SendOne(byte[] body)
            {
                RegionMeasurements measurements = _from.StatsReporter?.Measurements;
                try
                {
                    if (_owner.NowMilliseconds() < SilentUntil)
                    {
                        measurements?.ChatWasDropped();
                        return;
                    }

                    SimpleRegionInfo target = _from.SurroundingRegions?.GetKnownNeighborByHandle(_to);
                    if (target == null)
                    {
                        measurements?.ChatWasDropped();   // the neighbour went down since the message was queued
                        return;
                    }

                    int status = await _owner.Post(target, body).ConfigureAwait(false);
                    if (status == 200)
                    {
                        measurements?.ChatWasRelayedOut();
                        return;
                    }

                    measurements?.ChatWasDropped();
                    if (status == 404)
                        Quiet(ChatRelayRules.NotThereBackoff, "has no chat relay (it answered 404)");
                    else if (status == 0)
                        Quiet(ChatRelayRules.NoAnswerBackoff, "did not answer");
                }
                catch (Exception e)
                {
                    // Never the exception's text: a fault here is a count, and the message it dropped is gone.
                    measurements?.ChatWasDropped();
                    m_log.DebugFormat("[CHAT RELAY]: A message from region {0} to region {1} could not be sent ({2})", _from.RegionInfo.RegionHandle, _to, e.GetType().Name);
                }
            }

            private void Quiet(TimeSpan span, string why)
            {
                long until = _owner.NowMilliseconds() + (long)span.TotalMilliseconds;
                bool wasQuiet = _owner.NowMilliseconds() < SilentUntil;
                System.Threading.Volatile.Write(ref _silentUntil, until);
                if (!wasQuiet)
                    m_log.DebugFormat("[CHAT RELAY]: Region {0} {1}: region {2} does not ask it again for {3} s", _to, why, _from.RegionInfo.RegionHandle, (int)span.TotalSeconds);
            }
        }
    }
}
