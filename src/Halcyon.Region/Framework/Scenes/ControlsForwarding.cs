using System;
using System.Diagnostics;
using Halcyon.Framework;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.CoreModules.Avatar.Chat;
using LibreMetaverse;
using log4net;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>The numbers of the forwarded controls (ADR 0045 points 3 and 7, handoff brief 63c-2). Parameters of the design, not settings an operator touches.</summary>
    public static class ControlsForwardingRules
    {
        /// <summary>How long a forwarding window is open: from the region left's hand-off (it sends) and from the region entered's acceptance of the update (it takes).</summary>
        public static readonly TimeSpan Window = TimeSpan.FromSeconds(5);

        /// <summary>How long the window of a crossing lasts: <see cref="Window"/>, and for a ride (a held avatar waits for its viewer) as long as the hold can last (ADR 0048 point 4).</summary>
        public static TimeSpan WindowFor(bool ride)
        {
            return ride ? HeldRules.Timeout : Window;
        }

        /// <summary>The most often a region forwards, unless the control flags changed (then at once).</summary>
        public static readonly TimeSpan Coalesce = TimeSpan.FromMilliseconds(50);

        /// <summary>At most this many forwarded messages a second for one avatar, sent and taken; the rest are dropped and counted.</summary>
        public const int PerSecond = 40;

        /// <summary>The burst a bucket allows before it holds to <see cref="PerSecond"/>.</summary>
        public const int Burst = 5;

        /// <summary>At most this many forwarding windows open in one region, as sender and as receiver each: a crossing over the cap still crosses, unforwarded, and is counted.</summary>
        public const int WindowsPerRegion = 64;
    }

    public enum ControlsDirection
    {
        Sent,
        Received,
    }

    /// <summary>What became of one forwarded message (or of the window it would have used), by a short fixed list: the attribute of <c>halcyon.region.crossing.controls</c>.</summary>
    public enum ControlsOutcome
    {
        /// <summary>Sent and taken (<c>200</c>), or taken and applied.</summary>
        Delivered,
        /// <summary>More than <see cref="ControlsForwardingRules.PerSecond"/> a second for one avatar: an update replaced by a later one while the sender waited for a rate token (the latest still goes), the region entered answering <c>429</c>, or refusing on arrival (<c>429</c>).</summary>
        Dropped,
        /// <summary>No window could be opened: <see cref="ControlsForwardingRules.WindowsPerRegion"/> are open already, or the region entered opened none.</summary>
        OverCap,
        /// <summary>The viewer's own updates reached the region entered first (<c>409</c> "direct").</summary>
        Direct,
        /// <summary>The window is over, or never opened (<c>409</c> "closed").</summary>
        WindowClosed,
        /// <summary>The epoch is older than the one the region entered holds for the avatar (<c>409</c>).</summary>
        StaleEpoch,
        /// <summary>The sequence number is not higher than the last taken (<c>409</c>).</summary>
        StaleSequence,
        /// <summary>The sender is not a region the grid has registered near this one (<c>403</c>).</summary>
        UnknownSender,
        /// <summary>The avatar is not here, or its crossing was not from this sender with this epoch (<c>403</c>).</summary>
        NotAuthority,
        /// <summary>The grid key was missing or wrong (<c>401</c>); the body was not read.</summary>
        BadKey,
        /// <summary>The body was over its bound (<c>413</c>); it was not read.</summary>
        TooLarge,
        /// <summary>The body was not a message (<c>400</c>).</summary>
        Malformed,
        /// <summary>A <c>404</c> from a neighbour that lacks the endpoint (a region of the previous minor answers <c>400</c>, which is <see cref="NoAnswer"/>): never read as "epoch unknown" (ADR 0047 point 7).</summary>
        NotThere,
        /// <summary>The neighbour did not answer, or answered with a status this region does not know.</summary>
        NoAnswer,
        /// <summary>This region failed in taking a message that read well (<c>500</c>; the exception's type is logged, never its message or the body).</summary>
        Failed,
        /// <summary>An update replaced by a later one before it went out, because the coalescing interval had not passed: nothing lost, the latest says everything it did.</summary>
        Coalesced,
    }

    public static class ControlsOutcomes
    {
        public static readonly int Count = Enum.GetValues(typeof(ControlsOutcome)).Length;

        public static string Name(ControlsOutcome outcome)
        {
            switch (outcome)
            {
                case ControlsOutcome.Delivered: return "delivered";
                case ControlsOutcome.Dropped: return "dropped";
                case ControlsOutcome.OverCap: return "over_cap";
                case ControlsOutcome.Direct: return "direct";
                case ControlsOutcome.WindowClosed: return "window_closed";
                case ControlsOutcome.StaleEpoch: return "stale_epoch";
                case ControlsOutcome.StaleSequence: return "stale_sequence";
                case ControlsOutcome.UnknownSender: return "unknown_sender";
                case ControlsOutcome.NotAuthority: return "not_authority";
                case ControlsOutcome.BadKey: return "bad_key";
                case ControlsOutcome.TooLarge: return "too_large";
                case ControlsOutcome.Malformed: return "malformed";
                case ControlsOutcome.NotThere: return "not_there";
                case ControlsOutcome.Failed: return "failed";
                case ControlsOutcome.Coalesced: return "coalesced";
                default: return "no_answer";
            }
        }

        /// <summary>The HTTP status the region entered answers a forwarded message with.</summary>
        public static int StatusOf(ControlsOutcome outcome)
        {
            switch (outcome)
            {
                case ControlsOutcome.Delivered: return 200;
                case ControlsOutcome.Dropped: return 429;
                case ControlsOutcome.Direct:
                case ControlsOutcome.WindowClosed:
                case ControlsOutcome.OverCap:
                case ControlsOutcome.StaleEpoch:
                case ControlsOutcome.StaleSequence: return 409;
                case ControlsOutcome.UnknownSender:
                case ControlsOutcome.NotAuthority: return 403;
                case ControlsOutcome.BadKey: return 401;
                case ControlsOutcome.TooLarge: return 413;
                case ControlsOutcome.Malformed: return 400;
                case ControlsOutcome.NotThere: return 404;
                default: return 500;
            }
        }

        /// <summary>The one word of the answer's body: <c>direct</c> tells the region left that the viewer's own updates are at the region entered. Never anything of the message.</summary>
        public static string WordOf(ControlsOutcome outcome)
        {
            switch (outcome)
            {
                case ControlsOutcome.Delivered: return "OK";
                case ControlsOutcome.Dropped: return "Slow down";
                case ControlsOutcome.Direct: return "direct";
                case ControlsOutcome.WindowClosed:
                case ControlsOutcome.OverCap: return "closed";
                case ControlsOutcome.StaleEpoch:
                case ControlsOutcome.StaleSequence: return "stale";
                case ControlsOutcome.UnknownSender: return "Unknown region";
                case ControlsOutcome.NotAuthority: return "Refused";
                case ControlsOutcome.BadKey: return "Untrusted";
                case ControlsOutcome.TooLarge: return "Too large";
                case ControlsOutcome.Malformed: return "Invalid";
                default: return "Error";
            }
        }

        /// <summary>What the region left makes of an answer: the outcome to count, and whether the window goes on (only a delivered message or one dropped for rate leaves it open).</summary>
        public static ControlsOutcome OfAnswer(int status, string word)
        {
            switch (status)
            {
                case 200: return ControlsOutcome.Delivered;
                case 429: return ControlsOutcome.Dropped;
                case 409: return string.Equals(word, "direct", StringComparison.Ordinal) ? ControlsOutcome.Direct : ControlsOutcome.WindowClosed;
                case 404: return ControlsOutcome.NotThere;
                case 403: return ControlsOutcome.NotAuthority;
                case 401: return ControlsOutcome.BadKey;
                case 413: return ControlsOutcome.TooLarge;
                case 0: return ControlsOutcome.NoAnswer;
                default: return ControlsOutcome.NoAnswer;
            }
        }
    }

    /// <summary>
    /// What the viewer's <c>AgentUpdate</c> said, as far as a crossing needs it: the keys, where the body and head face and where the camera is. Never a position (ADR 0045 point 8).
    /// </summary>
    public sealed class ControlsSnapshot
    {
        public uint ControlFlags;
        public Quaternion BodyRotation;
        public Quaternion HeadRotation;
        public Vector3 CameraCenter;
        public Vector3 CameraAtAxis;
        public Vector3 CameraLeftAxis;
        public Vector3 CameraUpAxis;
        public float Far;

        /// <summary>How many regions the message has been relayed through already (the forward pointers' relay, ADR 0048 point 4); 0 for a viewer's own update.</summary>
        public uint Hops;

        /// <summary>
        /// The viewer's latest game-controller state, raw (ADR scripting/0009 points 7.2 and 7.3): the snapshot holds the latest keys and the latest controller state together, so that an offer from either source carries
        /// the other's latest and neither goes back in time. Null when the region holds none for the avatar: the message then leaves field 14 out.
        /// </summary>
        public GameControlState GameControl;

        /// <summary>When the region received the update (<see cref="Stopwatch.GetTimestamp"/>).</summary>
        public long ReceivedAt;

        /// <summary>Counts up with each update kept: what a sender has already put in a message is told from what came after by this.</summary>
        public long Revision;

        /// <summary>A copy: the window keeps the snapshot it was offered, so one that is offered again with something changed is a new one.</summary>
        public ControlsSnapshot Copy()
        {
            return (ControlsSnapshot)MemberwiseClone();
        }

        public static ControlsSnapshot Of(AgentUpdateArgs update, long receivedAt)
        {
            return new ControlsSnapshot
            {
                ControlFlags = update.ControlFlags,
                BodyRotation = update.BodyRotation,
                HeadRotation = update.HeadRotation,
                CameraCenter = update.CameraCenter,
                CameraAtAxis = update.CameraAtAxis,
                CameraLeftAxis = update.CameraLeftAxis,
                CameraUpAxis = update.CameraUpAxis,
                Far = update.Far,
                ReceivedAt = receivedAt,
            };
        }
    }

    /// <summary>
    /// The sending side of one crossing's forwarded controls (ADR 0045 point 3, handoff brief 63c-2): the region left keeps the viewer's updates from the hand-off for <see cref="ControlsForwardingRules.Window"/>
    /// and sends the latest to the region entered. <see cref="Offer"/> is called on the packet thread and only records; one task sends, one message at a time, so a slow neighbour never holds a packet
    /// thread and two messages never overtake each other. A message goes at once when the control flags changed and otherwise at most every <see cref="ControlsForwardingRules.Coalesce"/>; the latest wins over an
    /// older one not yet sent. At most <see cref="ControlsForwardingRules.PerSecond"/> go in a second. The window ends at its time, at the first answer that is not a taken message (<c>409</c> "direct" among them:
    /// the viewer's own updates have reached the region entered; <c>400</c> or <c>404</c>: a neighbour that lacks the endpoint, and nothing more), or when stopped.
    /// <para>
    /// Nothing here is logged but the agent's id (AGENTS.md rule 14).
    /// </para>
    /// </summary>
    public sealed class ControlsForwardingWindow
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>How a message is sent: the HTTP status the region entered answered with and the one word of its body, or 0 for no answer. Tests replace it.</summary>
        public delegate Task<(int Status, string Word)> SendMessage(ControlsForwardMessage message);

        private readonly UUID _agent;
        private readonly ulong _sender;
        private readonly uint _epoch;
        private readonly SendMessage _send;
        private readonly RegionMeasurements _measurements;
        private readonly Func<long> _nowMilliseconds;
        private readonly object _lock = new object();
        private readonly SemaphoreSlim _signal = new SemaphoreSlim(0);
        private readonly ChatRelayBucket _bucket;
        private readonly long _endsAt;
        private readonly Action _ended;
        private GameControlState _lastGame;
        private ControlsOutcome? _endedWith;
        private ControlsSnapshot _pending;
        private bool _pendingUrgent;
        private uint _lastFlags;
        private bool _haveLastFlags;
        private uint _sequence;
        private long _lastSentAt;
        private bool _haveSent;
        private volatile bool _stopped;
        private volatile bool _waitingForToken;
        private int _sent;
        private int _tokensTaken;

        /// <param name="agent">The avatar (the only thing about it the log says).</param>
        /// <param name="sender">The region that sends, by handle: the region entered checks it is the sender recorded for the epoch.</param>
        /// <param name="epoch">The epoch the crossing carried.</param>
        /// <param name="initialFlags">The control flags the update of the crossing carried: a first message that differs from them goes at once.</param>
        /// <param name="ended">Run once when the window has ended, whatever ended it (its time, an answer that is not a taken message, a stop): the region left drops its per-avatar controller state then (ADR scripting/0009 point 7.8).</param>
        public ControlsForwardingWindow(UUID agent, ulong sender, uint epoch, uint initialFlags, SendMessage send, RegionMeasurements measurements, Func<long> nowMilliseconds = null, TimeSpan? lasts = null, Action ended = null)
        {
            _ended = ended;
            _agent = agent;
            _sender = sender;
            _epoch = epoch;
            _send = send;
            _measurements = measurements;
            _nowMilliseconds = nowMilliseconds ?? (() => Environment.TickCount64);
            _lastFlags = initialFlags;
            _haveLastFlags = true;
            _endsAt = _nowMilliseconds() + (long)(lasts ?? ControlsForwardingRules.Window).TotalMilliseconds;
            _bucket = new ChatRelayBucket(ControlsForwardingRules.Burst, ControlsForwardingRules.PerSecond, _nowMilliseconds());
        }

        /// <summary>The answer that ended the window, when one did (a relay passes <see cref="ControlsOutcome.Direct"/> on to the region before it); null while it is open, after its time and after a stop.</summary>
        public ControlsOutcome? EndedWith
        {
            get { return _endedWith; }
        }

        /// <summary>True until the window has ended.</summary>
        public bool IsOpen
        {
            get { return !_stopped && _nowMilliseconds() < _endsAt; }
        }

        /// <summary>Messages sent and taken (tests).</summary>
        public int Sent
        {
            get { return Volatile.Read(ref _sent); }
        }

        /// <summary>Rate tokens taken: one per message sent, never one for a wait that sent nothing (tests).</summary>
        public int TokensTaken
        {
            get { return Volatile.Read(ref _tokensTaken); }
        }

        /// <summary>Starts the task that sends. Called once, when the window is opened.</summary>
        public void Start()
        {
            Task.Run(Pump);
        }

        /// <summary>Records the viewer's update to be forwarded. Never blocks, never sends.</summary>
        public void Offer(ControlsSnapshot snapshot)
        {
            if (!IsOpen)
                return;

            lock (_lock)
            {
                bool changed = !_haveLastFlags || snapshot.ControlFlags != _lastFlags;
                _lastFlags = snapshot.ControlFlags;
                _haveLastFlags = true;

                // A change of the controller's input is as urgent as a change of the keys (ADR scripting/0009 point 7.1); a resend of the same input, with a new Packet number, is coalesced like keys that did not change.
                if (snapshot.GameControl != null)
                {
                    if (_lastGame == null || !_lastGame.SameInputAs(snapshot.GameControl))
                        changed = true;
                    _lastGame = snapshot.GameControl;
                }

                // An older one that never went out alone: the latest says everything it did. Replaced while the sender waits for a rate token it is a drop for the rate (counted dropped); replaced
                // while the coalescing interval has not passed or a message is on its way it is only coalesced.
                if (_pending != null)
                    _measurements?.ControlsCounted(ControlsDirection.Sent, _waitingForToken ? ControlsOutcome.Dropped : ControlsOutcome.Coalesced);
                _pending = snapshot;
                _pendingUrgent |= changed;
            }
            _signal.Release();
        }

        /// <summary>Ends the window: nothing more is sent.</summary>
        public void Stop()
        {
            _stopped = true;
            _signal.Release();
        }

        private async Task Pump()
        {
            try
            {
                while (!_stopped)
                {
                    long left = _endsAt - _nowMilliseconds();
                    if (left <= 0)
                        break;
                    if (!await _signal.WaitAsync((int)Math.Min(left, int.MaxValue)).ConfigureAwait(false))
                        break;
                    if (_stopped)
                        break;

                    bool anything;
                    lock (_lock)
                    {
                        anything = _pending != null;
                    }
                    if (!anything)
                        continue;   // a signal whose offer an earlier send already carried: no wait and no token for it

                    // Not more often than the coalescing interval unless a key changed: what arrives meanwhile replaces it, and a key that changes meanwhile ends the wait (the signal wakes it to look again).
                    while (!_stopped && _haveSent)
                    {
                        bool urgent;
                        lock (_lock)
                        {
                            urgent = _pendingUrgent;
                        }
                        long wait = _lastSentAt + (long)ControlsForwardingRules.Coalesce.TotalMilliseconds - _nowMilliseconds();
                        if (urgent || wait <= 0)
                            break;
                        await _signal.WaitAsync((int)Math.Min(wait, int.MaxValue)).ConfigureAwait(false);
                    }

                    // And not more than the rate: a token, or a short wait for one.
                    while (!_stopped)
                    {
                        bool taken;
                        lock (_lock)
                        {
                            taken = _bucket.TryTake(_nowMilliseconds());
                        }
                        if (taken)
                        {
                            Interlocked.Increment(ref _tokensTaken);
                            break;
                        }
                        _waitingForToken = true;
                        await Task.Delay(5).ConfigureAwait(false);
                    }
                    _waitingForToken = false;

                    ControlsSnapshot snapshot;
                    lock (_lock)
                    {
                        snapshot = _pending;
                        _pending = null;
                        _pendingUrgent = false;
                        // One send answers every offer made until now: the counts the offers left (one each) are spent with it. An offer after this lock is waited for again, as its release comes after the lock.
                        while (_signal.Wait(0))
                        {
                        }
                    }
                    if (snapshot == null || _stopped || !IsOpen)
                        continue;

                    ControlsForwardMessage message = new ControlsForwardMessage
                    {
                        SenderRegion = _sender,
                        Epoch = _epoch,
                        Sequence = ++_sequence,
                        ControlFlags = snapshot.ControlFlags,
                        BodyRotation = snapshot.BodyRotation,
                        HeadRotation = snapshot.HeadRotation,
                        CameraCenter = snapshot.CameraCenter,
                        CameraAtAxis = snapshot.CameraAtAxis,
                        CameraLeftAxis = snapshot.CameraLeftAxis,
                        CameraUpAxis = snapshot.CameraUpAxis,
                        Far = snapshot.Far,
                        AgeMilliseconds = (float)Stopwatch.GetElapsedTime(snapshot.ReceivedAt).TotalMilliseconds,
                        Hops = snapshot.Hops,
                        GameControl = ForwardedGameControl.From(snapshot.GameControl),
                    };

                    (int status, string word) = await _send(message).ConfigureAwait(false);
                    _lastSentAt = _nowMilliseconds();
                    _haveSent = true;

                    ControlsOutcome outcome = ControlsOutcomes.OfAnswer(status, word);
                    _measurements?.ControlsCounted(ControlsDirection.Sent, outcome);
                    if (outcome == ControlsOutcome.Delivered)
                    {
                        Interlocked.Increment(ref _sent);
                        continue;
                    }

                    if (outcome == ControlsOutcome.Dropped)
                        continue;   // the region entered is busy with this avatar: the window goes on

                    // Anything else ends it. 400 (a region of the previous minor) and 404 are a neighbour that lacks the endpoint, never "the epoch is unknown" (ADR 0047 point 7): nothing is rolled back and nothing else is asked.
                    m_log.DebugFormat("[CROSSING]: {0} controls forwarding ended: {1}", _agent, ControlsOutcomes.Name(outcome));
                    _endedWith = outcome;
                    break;
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[CROSSING]: {0} controls forwarding failed ({1})", _agent, e.GetType().Name);
            }
            finally
            {
                _stopped = true;
                try
                {
                    _ended?.Invoke();
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    m_log.WarnFormat("[CROSSING]: {0} controls forwarding end handler failed ({1})", _agent, e.GetType().Name);
                }
            }
        }
    }

    /// <summary>
    /// The receiving side of one crossing's forwarded controls, held on the presence the update of the crossing was taken for (ADR 0045 points 3, 4 and 7): the epoch it belongs to, when it opened, the last
    /// sequence number taken and whether the viewer's own updates have arrived. Open for <see cref="ControlsForwardingRules.Window"/> from the acceptance, until the first update from the viewer itself.
    /// </summary>
    public sealed class IncomingControlsWindow
    {
        private readonly object _lock = new object();
        private readonly ChatRelayBucket _bucket;
        private readonly long _openedAt;
        private readonly long _lasts;
        private uint _lastSequence;
        private bool _direct;
        private bool _ended;

        public IncomingControlsWindow(uint epoch, long openedAtMilliseconds, TimeSpan? lasts = null)
        {
            Epoch = epoch;
            _openedAt = openedAtMilliseconds;
            Lasts = lasts ?? ControlsForwardingRules.Window;
            _lasts = (long)Lasts.TotalMilliseconds;
            _bucket = new ChatRelayBucket(ControlsForwardingRules.Burst * 2, ControlsForwardingRules.PerSecond, openedAtMilliseconds);
        }

        public uint Epoch { get; }

        /// <summary>How long the window is open from its opening: <see cref="ControlsForwardingRules.Window"/>, or the hold's for a ride (<see cref="ControlsForwardingRules.WindowFor"/>).</summary>
        public TimeSpan Lasts { get; }

        /// <summary>The first update from the viewer itself closes the window: whatever is forwarded after it is older.</summary>
        public void CloseForDirectUpdate()
        {
            lock (_lock)
            {
                _direct = true;
            }
        }

        public bool IsOpen(long nowMilliseconds)
        {
            lock (_lock)
            {
                return !_direct && !_ended && nowMilliseconds - _openedAt < _lasts;
            }
        }

        /// <summary>
        /// The window's verdict on a message with this sequence number: <see cref="ControlsOutcome.Delivered"/> (the sequence is recorded and <paramref name="apply"/> is run, inside the window's lock: the first
        /// update from the viewer itself waits for it, and so nothing forwarded is applied after the viewer's own) or the reason it is refused.
        /// </summary>
        public ControlsOutcome Admit(uint sequence, long nowMilliseconds, Action apply)
        {
            lock (_lock)
            {
                if (_direct)
                    return ControlsOutcome.Direct;
                if (_ended || nowMilliseconds - _openedAt >= _lasts)
                {
                    _ended = true;
                    return ControlsOutcome.WindowClosed;
                }
                if (sequence <= _lastSequence)
                    return ControlsOutcome.StaleSequence;
                if (!_bucket.TryTake(nowMilliseconds))
                    return ControlsOutcome.Dropped;
                _lastSequence = sequence;
                apply();
                return ControlsOutcome.Delivered;
            }
        }
    }
}
