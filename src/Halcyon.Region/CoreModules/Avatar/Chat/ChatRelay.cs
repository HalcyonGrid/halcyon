using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading.Channels;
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
        /// neighbour's address is looked up when the message is sent (<c>from.SurroundingRegions</c>: the neighbours the region knows are up).
        /// </summary>
        public bool Send(Scene from, ulong to, byte[] body)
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

            queue.Enqueue(body);
            return true;
        }

        /// <summary>How long ago, if ever, a neighbour answered 404 and so is left alone; for the tests: milliseconds the back-off has left, 0 when none.</summary>
        internal long BackoffLeft(ulong from, ulong to)
        {
            return _queues.TryGetValue((from, to), out Queue queue) ? Math.Max(0, queue.SilentUntil - NowMilliseconds()) : 0;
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
            HttpWebRequest request = GridKeyRequest.Create(target.InsecurePublicHTTPServerURI + "/chat/", gridKey);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.ContentLength = body.Length;
            request.Timeout = ChatRelayRules.SendTimeoutMilliseconds;
            request.ReadWriteTimeout = ChatRelayRules.SendTimeoutMilliseconds;

            try
            {
                using (var cancel = new System.Threading.CancellationTokenSource(ChatRelayRules.SendTimeoutMilliseconds))
                using (cancel.Token.Register(() => request.Abort(), useSynchronizationContext: false))
                {
                    using (Stream stream = await request.GetRequestStreamAsync().ConfigureAwait(false))
                        await stream.WriteAsync(body, 0, body.Length, cancel.Token).ConfigureAwait(false);

                    using (HttpWebResponse response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
                    {
                        using (Stream answer = response.GetResponseStream())
                            await answer.CopyToAsync(Stream.Null, cancel.Token).ConfigureAwait(false);
                        return (int)response.StatusCode;
                    }
                }
            }
            catch (WebException e) when (e.Response is HttpWebResponse refused)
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
            private readonly Channel<byte[]> _channel;
            private long _silentUntil;
            private int _count;

            public Queue(ChatRelay owner, Scene from, ulong to)
            {
                _owner = owner;
                _from = from;
                _to = to;
                _channel = Channel.CreateBounded<byte[]>(
                    new BoundedChannelOptions(ChatRelayRules.QueueLength) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = false },
                    dropped =>
                    {
                        System.Threading.Interlocked.Decrement(ref _count);
                        _from.StatsReporter?.Measurements.ChatWasDropped();
                    });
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
                get { return System.Threading.Volatile.Read(ref _count); }
            }

            public void Enqueue(byte[] body)
            {
                System.Threading.Interlocked.Increment(ref _count);
                if (!_channel.Writer.TryWrite(body))
                {
                    System.Threading.Interlocked.Decrement(ref _count);
                    _from.StatsReporter?.Measurements.ChatWasDropped();
                }
            }

            public void Complete()
            {
                _channel.Writer.TryComplete();
            }

            private async Task Pump()
            {
                ChannelReader<byte[]> reader = _channel.Reader;
                while (await reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    while (reader.TryRead(out byte[] body))
                    {
                        System.Threading.Interlocked.Decrement(ref _count);
                        await SendOne(body).ConfigureAwait(false);
                    }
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
