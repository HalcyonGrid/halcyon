using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>The viewer broke the protocol (a frame that is not <c>&lt;length&gt;:&lt;LLSD&gt;</c>, a frame beyond the limit, LLSD that is not a map with a pump) or flooded the driver. A fixed sentence, never the viewer's bytes.</summary>
    internal sealed class LeapProtocolException : Exception
    {
        public LeapProtocolException(string message)
            : base(message)
        {
        }
    }

    /// <summary>The viewer did not answer within the time the driver gave it.</summary>
    internal sealed class LeapTimeoutException : Exception
    {
        public LeapTimeoutException(string message)
            : base(message)
        {
        }
    }

    /// <summary>The viewer closed the pipe (it exited, or killed the child for a protocol fault).</summary>
    internal sealed class LeapClosedException : Exception
    {
        public LeapClosedException()
            : base("The viewer closed the pipe.")
        {
        }
    }

    /// <summary>
    /// The framing of the LEAP pipe (llcommon/llleap.cpp): the viewer writes <c>&lt;length&gt;:&lt;header&gt;&lt;binary LLSD&gt;</c> to the child's standard input, the length counting the header, and reads
    /// <c>&lt;length&gt;:&lt;notation LLSD&gt;</c> from its standard output. Every message is a map with a string <c>pump</c> and a <c>data</c>. The viewer is untrusted input: the length prefix is at most ten digits and the
    /// frame at most <see cref="MaxFrameBytes"/>, checked before a byte of it is read into memory.
    /// </summary>
    internal sealed class LeapChannel
    {
        /// <summary>The largest frame the driver reads. The viewer's own events are a few hundred bytes; a record event about 300.</summary>
        public const int MaxFrameBytes = 4 << 20;

        public const int MaxPrefixDigits = 10;

        private readonly Stream _input;
        private readonly Stream _output;
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);

        public LeapChannel(Stream input, Stream output)
        {
            _input = new BufferedStream(input ?? throw new ArgumentNullException(nameof(input)), 1 << 16);
            _output = output ?? throw new ArgumentNullException(nameof(output));
        }

        /// <summary>One message, or null when the viewer closed the pipe between two frames.</summary>
        public async Task<LlsdMap> ReadAsync(CancellationToken cancellation)
        {
            byte[] one = new byte[1];
            long length = 0;
            int digits = 0;
            while (true)
            {
                int n = await _input.ReadAsync(one.AsMemory(0, 1), cancellation).ConfigureAwait(false);
                if (n == 0)
                {
                    if (digits == 0)
                        return null;
                    throw new LeapProtocolException("The pipe ended inside a length prefix.");
                }

                if (one[0] == (byte)':')
                    break;
                if (one[0] < (byte)'0' || one[0] > (byte)'9' || ++digits > MaxPrefixDigits)
                    throw new LeapProtocolException("A frame does not start with a length and a colon.");
                length = length * 10 + (one[0] - (byte)'0');
            }

            if (digits == 0)
                throw new LeapProtocolException("A frame has an empty length prefix.");
            if (length > MaxFrameBytes)
                throw new LeapProtocolException("A frame is larger than the limit.");

            byte[] body = new byte[length];
            try
            {
                await _input.ReadExactlyAsync(body.AsMemory(), cancellation).ConfigureAwait(false);
            }
            catch (EndOfStreamException)
            {
                throw new LeapProtocolException("The pipe ended inside a frame.");
            }

            object value;
            try
            {
                value = Llsd.ParseBinary(body);
            }
            catch (LlsdException)
            {
                throw new LeapProtocolException("A frame is not binary LLSD the driver can read.");
            }

            if (value is not LlsdMap map || map["pump"] is not string || !map.ContainsKey("data"))
                throw new LeapProtocolException("A message has no pump or no data.");
            return map;
        }

        /// <summary>Writes one message: the notation of <c>{pump, data}</c>, with its length and a colon in front, flushed. Writers are serialised.</summary>
        public async Task WriteAsync(string pump, object data, CancellationToken cancellation)
        {
            LlsdMap message = new LlsdMap { ["pump"] = pump, ["data"] = data };
            byte[] payload = Llsd.ToNotation(message);
            if (payload.Length > MaxFrameBytes)
                throw new LlsdException("The message is larger than the limit.");
            byte[] prefix = Encoding.ASCII.GetBytes(payload.Length.ToString(CultureInfo.InvariantCulture) + ":");
            await _writeLock.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                await _output.WriteAsync(prefix, cancellation).ConfigureAwait(false);
                await _output.WriteAsync(payload, cancellation).ConfigureAwait(false);
                await _output.FlushAsync(cancellation).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }
    }

    /// <summary>
    /// A LEAP conversation (brief 51 stage C): the first message names the viewer's reply pump and the LLLeap command pump; after that the driver posts requests (<c>{pump, data: {op, ..., reply, reqid}}</c>), each with a
    /// timeout, and subscribes to event pumps it made with <c>newpump</c>. One task reads the pipe and routes every message: a reply to the request its <c>reqid</c> names, an event to its subscriber's bounded queue, and anything else
    /// is counted and dropped. **A flood is bounded**: an event beyond a subscriber's queue, a reply nobody asked for and a message for a pump nobody listens to are dropped, and more than
    /// <see cref="MaxUnrequestedPerSecond"/> unrequested messages (every message that is not the reply to a request, whether it is kept or dropped) in any sliding second end the session.
    /// </summary>
    internal sealed class LeapSession : IAsyncDisposable
    {
        /// <summary>Unrequested messages (events kept or dropped, replies nobody asked for) in any sliding second that end the session as a flood. The viewer's real events are tens a second; a fixed one-second window would have let twice this through across its edge.</summary>
        public const int MaxUnrequestedPerSecond = 2000;

        private readonly LeapChannel _channel;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly Dictionary<long, TaskCompletionSource<LlsdMap>> _pending = new Dictionary<long, TaskCompletionSource<LlsdMap>>();
        private readonly Dictionary<string, ChannelWriter<LlsdMap>> _subscribers = new Dictionary<string, ChannelWriter<LlsdMap>>(StringComparer.Ordinal);
        private readonly object _gate = new object();
        private Task _reader;
        private long _nextRequest;
        private readonly Queue<long> _unrequestedAt = new Queue<long>();
        private Func<long> _clock = () => Environment.TickCount64;

        private LeapSession(LeapChannel channel, string replyPump, string commandPump, LlsdMap features)
        {
            _channel = channel;
            ReplyPump = replyPump;
            CommandPump = commandPump;
            Features = features;
        }

        /// <summary>The pump the viewer's replies come on (a name the viewer made up).</summary>
        public string ReplyPump { get; }

        /// <summary>The LLLeap listener's pump: <c>getAPIs</c>, <c>newpump</c> and the like are requests to it.</summary>
        public string CommandPump { get; }

        public LlsdMap Features { get; }

        /// <summary>Messages dropped: replies nobody asked for, events beyond a queue, events on a pump nobody listens to.</summary>
        public long Dropped { get; private set; }

        /// <summary>Completes when the pipe has ended or the session was stopped; the exception, if any, is the reason.</summary>
        public Task Completion { get; private set; }

        public static async Task<LeapSession> StartAsync(Stream input, Stream output, TimeSpan firstMessageTimeout, CancellationToken cancellation, Func<long> clockMilliseconds = null)
        {
            LeapChannel channel = new LeapChannel(input, output);
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(firstMessageTimeout);
            LlsdMap first;
            try
            {
                first = await channel.ReadAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw new LeapTimeoutException("The viewer sent no first message.");
            }

            if (first == null)
                throw new LeapClosedException();
            // The first message: {pump: <the child's reply pump>, data: {command: <the LLLeap listener's pump>, features: {...}}}.
            string reply = (string)first["pump"];
            if (first["data"] is not LlsdMap data || data["command"] is not string command || reply.Length == 0 || command.Length == 0 || reply.Length > 200 || command.Length > 200)
                throw new LeapProtocolException("The first message does not name the pumps.");
            LeapSession session = new LeapSession(channel, reply, command, data["features"] as LlsdMap ?? new LlsdMap());
            if (clockMilliseconds != null)
                session._clock = clockMilliseconds;
            session._reader = session.ReadLoop();
            session.Completion = session._reader;
            return session;
        }

        private async Task ReadLoop()
        {
            Exception ended = null;
            try
            {
                while (true)
                {
                    LlsdMap message = await _channel.ReadAsync(_stop.Token).ConfigureAwait(false);
                    if (message == null)
                    {
                        ended = new LeapClosedException();
                        return;
                    }

                    Route(message);
                }
            }
            catch (OperationCanceledException)
            {
                ended = new LeapClosedException();
            }
            catch (Exception e) when (e is LeapProtocolException or IOException or ObjectDisposedException)
            {
                ended = e is LeapProtocolException ? e : new LeapClosedException();
                Fault = e as LeapProtocolException;
            }
            finally
            {
                Ended = true;
                List<TaskCompletionSource<LlsdMap>> waiting;
                List<ChannelWriter<LlsdMap>> writers;
                lock (_gate)
                {
                    waiting = new List<TaskCompletionSource<LlsdMap>>(_pending.Values);
                    _pending.Clear();
                    writers = new List<ChannelWriter<LlsdMap>>(_subscribers.Values);
                }

                foreach (TaskCompletionSource<LlsdMap> w in waiting)
                    w.TrySetException(ended ?? new LeapClosedException());
                foreach (ChannelWriter<LlsdMap> w in writers)
                    w.TryComplete();
            }
        }

        /// <summary>True once the pipe has ended.</summary>
        public bool Ended { get; private set; }

        /// <summary>Set when the session ended because the viewer broke the protocol or flooded the driver.</summary>
        public LeapProtocolException Fault { get; private set; }

        private void Route(LlsdMap message)
        {
            string pump = (string)message["pump"];
            object data = message["data"];
            if (pump == ReplyPump)
            {
                if (data is LlsdMap reply)
                {
                    TaskCompletionSource<LlsdMap> waiting = null;
                    lock (_gate)
                    {
                        if (reply["reqid"] is int id && _pending.Remove(id, out waiting))
                        {
                        }
                        else if (!reply.ContainsKey("reqid") && reply["error"] is string && _pending.Count > 0)
                        {
                            // LLLeap's own error for a request that threw carries no reqid: it answers the oldest request still waiting.
                            long oldest = long.MaxValue;
                            foreach (long k in _pending.Keys)
                                oldest = Math.Min(oldest, k);
                            _pending.Remove(oldest, out waiting);
                        }
                    }

                    if (waiting != null)
                    {
                        waiting.TrySetResult(reply);
                        return;
                    }
                }

                Unrequested();
                Dropped++;
                return;
            }

            Unrequested();
            ChannelWriter<LlsdMap> writer;
            lock (_gate)
                _subscribers.TryGetValue(pump, out writer);
            if (writer == null || data is not LlsdMap body || !writer.TryWrite(body))
                Dropped++;
        }

        /// <summary>Counts a message nobody asked for in the sliding second that ends now; over the limit the session ends.</summary>
        private void Unrequested()
        {
            long now = _clock();
            _unrequestedAt.Enqueue(now);
            while (_unrequestedAt.Count > 0 && now - _unrequestedAt.Peek() >= 1000)
                _unrequestedAt.Dequeue();
            if (_unrequestedAt.Count > MaxUnrequestedPerSecond && Fault == null)
            {
                Fault = new LeapProtocolException("The viewer sent more unrequested messages than the limit.");
                _stop.Cancel();
            }
        }

        /// <summary>Messages posted to <paramref name="pump"/> (a pump made with <c>newpump</c>, or the reply pump of another request) arrive on the returned reader, at most <paramref name="capacity"/> waiting; more are dropped.</summary>
        public ChannelReader<LlsdMap> Subscribe(string pump, int capacity)
        {
            Channel<LlsdMap> channel = Channel.CreateBounded<LlsdMap>(new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = true });
            lock (_gate)
                _subscribers[pump] = channel.Writer;
            return channel.Reader;
        }

        /// <summary>Posts a request to <paramref name="pump"/> and waits for its reply, matched by its request id, for at most <paramref name="timeout"/>.</summary>
        public async Task<LlsdMap> RequestAsync(string pump, string op, LlsdMap arguments, TimeSpan timeout, CancellationToken cancellation)
        {
            if (Ended)
                throw new LeapClosedException();
            TaskCompletionSource<LlsdMap> waiting = new TaskCompletionSource<LlsdMap>(TaskCreationOptions.RunContinuationsAsynchronously);
            long id;
            lock (_gate)
            {
                id = ++_nextRequest;
                if (id > int.MaxValue)
                    throw new LeapProtocolException("Too many requests for one session.");
                _pending[id] = waiting;
            }

            LlsdMap data = new LlsdMap { ["op"] = op };
            if (arguments != null)
            {
                foreach (KeyValuePair<string, object> p in arguments)
                    data[p.Key] = p.Value;
            }

            data["reply"] = ReplyPump;
            data["reqid"] = (int)id;
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(timeout);
            try
            {
                await _channel.WriteAsync(pump, data, limit.Token).ConfigureAwait(false);
                using (limit.Token.Register(() => waiting.TrySetCanceled(limit.Token)))
                    return await waiting.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw new LeapTimeoutException("The viewer did not answer in time.");
            }
            catch (IOException)
            {
                throw new LeapClosedException();
            }
            finally
            {
                lock (_gate)
                    _pending.Remove(id);
            }
        }

        /// <summary>Posts an event the viewer does not answer (the command dispatcher's <c>dispatch</c>, <c>requestQuit</c>).</summary>
        public async Task PostAsync(string pump, string op, LlsdMap arguments, CancellationToken cancellation)
        {
            if (Ended)
                throw new LeapClosedException();
            LlsdMap data = new LlsdMap { ["op"] = op };
            if (arguments != null)
            {
                foreach (KeyValuePair<string, object> p in arguments)
                    data[p.Key] = p.Value;
            }

            try
            {
                await _channel.WriteAsync(pump, data, cancellation).ConfigureAwait(false);
            }
            catch (IOException)
            {
                throw new LeapClosedException();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            if (_reader != null)
            {
                try
                {
                    await _reader.ConfigureAwait(false);
                }
                catch (Exception e) when (e is OperationCanceledException or LeapClosedException or LeapProtocolException)
                {
                }
            }

            _stop.Dispose();
        }
    }
}
