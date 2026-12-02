using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Halcyon.WireCompare.Kit;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>How a scenario ended: complete, or incomplete with a reason of <see cref="DriverLogSchema.Reasons"/>.</summary>
    internal sealed class RunOutcome
    {
        public string Reason { get; init; }

        public bool Complete => Reason == "complete";

        /// <summary>Steps that finished well.</summary>
        public int StepsDone { get; init; }

        /// <summary>The step (1-based) a failed run stopped at, or 0.</summary>
        public int FailedStep { get; init; }

        public int ViewerRecords { get; init; }

        /// <summary>Events of the viewer's record that were not in the contract's shape and were dropped.</summary>
        public int BadEvents { get; init; }
    }

    /// <summary>The owner's <c>/wire next</c>: it releases the <c>hand</c> step that waits, and is refused when none does (a stray <c>next</c> never shortens a later wait).</summary>
    internal sealed class HandSignal
    {
        private readonly object _gate = new object();
        private TaskCompletionSource<bool> _waiting;

        public bool IsWaiting
        {
            get
            {
                lock (_gate)
                    return _waiting != null;
            }
        }

        /// <summary>True when a step was waiting and is released.</summary>
        public bool Next()
        {
            TaskCompletionSource<bool> w;
            lock (_gate)
            {
                w = _waiting;
                _waiting = null;
            }

            return w != null && w.TrySetResult(true);
        }

        public Task<bool> Begin()
        {
            TaskCompletionSource<bool> w = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
                _waiting = w;
            return w.Task;
        }

        public void End()
        {
            lock (_gate)
                _waiting = null;
        }
    }

    /// <summary>What the runner needs besides the viewer: the clock, the way to wait, and the queues the session routes events to. Only the tests replace the clock and the wait.</summary>
    internal sealed class RunnerOptions
    {
        /// <summary>Whether <c>FSTest</c> is there: the steps that move the avatar and record its updates need it.</summary>
        public bool HasFsTest { get; init; } = true;

        /// <summary>The pump the viewer's record events are posted to (made with <c>newpump</c>), and the reader of its queue.</summary>
        public string RecordPump { get; init; }

        public ChannelReader<LlsdMap> Records { get; init; }

        /// <summary>The viewer's start-up state events (<c>StartupState</c>), when the driver listens to them: the stock way to see the world come up.</summary>
        public ChannelReader<LlsdMap> StartupStates { get; init; }

        /// <summary>
        /// Where a notice for the owner goes (a prompt, a notify step). The driver gives its own, which is the patch's local line when there is a patch and the viewer's log when there is not; without one the runner sends the patch's <c>notify</c>
        /// when the patch is there and says nothing when it is not (a viewer without <c>FSTest</c> would never answer a request to it).
        /// </summary>
        public Func<string, CancellationToken, Task> Notice { get; init; }

        /// <summary>The owner's <c>/wire next</c>.</summary>
        public HandSignal Hand { get; init; } = new HandSignal();

        public FlightCapture FlightProbe { get; init; }

        /// <summary>Waiting. Every wait of a run goes through it, so that a test can make a 5 second wait short.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = (t, c) => Task.Delay(t, c);

        /// <summary>The time a move's reply is awaited beyond the move's own length: the viewer's frame loop and the pipe.</summary>
        public TimeSpan MoveMargin { get; init; } = TimeSpan.FromSeconds(10);

        /// <summary>How often <c>world</c> asks whether the avatar is in the world.</summary>
        public TimeSpan WorldPoll { get; init; } = TimeSpan.FromMilliseconds(500);

        /// <summary>The most viewer records one run writes: past it the collector stops and the run ends as <c>log-limit</c> (a viewer that sends a record for every frame for hours would otherwise grow the log without bound).</summary>
        public int MaxViewerRecords { get; init; } = 200_000;

        /// <summary>How long a sit by hand is waited for when the viewer finds no seat.</summary>
        public TimeSpan SitByHand { get; init; } = TimeSpan.FromSeconds(60);
    }

    /// <summary>
    /// Executes a scenario's steps (brief 51 stage C), the closed step set of the kit and nothing else, against the viewer: <c>mark</c> through the command dispatcher, the moves and the record through <c>FSTest</c>, the sit
    /// and stand through the viewer's stock agent API, <c>hand</c> as a prompt the owner answers with <c>/wire next</c>, and <c>world</c> as a wait for the avatar to be in the world. **Every wait has a timeout, a failed step ends
    /// the run as incomplete, and the owner's stop ends the step at once** (the movement is released with <c>FSTest</c> <c>stop</c>). Replies and flight probe confirmations are read into closed shapes, and the
    /// log gets the step, a code of a closed set and the viewer's own records made relative.
    /// </summary>
    internal sealed class ScenarioRunner
    {
        private readonly ViewerApi _api;
        private readonly DriverLogWriter _log;
        private readonly RunnerOptions _options;
        private ViewerUpdateTracker _tracker;
        private CancellationTokenSource _collectorStop;
        private Task _collector;
        private int _viewerRecords;
        private int _badEvents;
        private bool _recording;
        private bool _logLimit;

        public ScenarioRunner(ViewerApi api, DriverLogWriter log, RunnerOptions options)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        /// <summary>The steps that this viewer cannot do: those that need the patch, when there is none.</summary>
        public static IReadOnlyList<string> NeedsPatch(ScenarioFile scenario, bool hasFsTest)
        {
            if (hasFsTest)
                return Array.Empty<string>();
            return scenario.Steps.Where(s => ScenarioKit.Steps.Any(x => x.Op == s.Op && x.NeedsPatch)).Select(s => s.Op).Distinct().ToList();
        }

        public async Task<RunOutcome> RunAsync(ScenarioFile scenario, CancellationToken stop)
        {
            ArgumentNullException.ThrowIfNull(scenario);

            // The kit's validator refuses a step outside the closed set when a scenario is loaded; a scenario built any other way is checked again before the first step, and a run with a step outside the set does nothing at all.
            if (scenario.Steps == null || scenario.Steps.Count == 0 || scenario.Steps.Any(s => ScenarioKit.Steps.All(x => x.Op != s.Op)))
                return new RunOutcome { Reason = "refused" };
            if (ScenarioKit.SitWithoutHand(scenario.Steps) || ScenarioKit.DropWithoutHand(scenario.Steps))
                return new RunOutcome { Reason = "refused" };
            if (NeedsPatch(scenario, _options.HasFsTest).Count > 0)
                return new RunOutcome { Reason = "unsupported" };

            int done = 0;
            int failed = 0;
            string reason = "complete";
            int n = 0;
            try
            {
                foreach (ScenarioStep step in scenario.Steps)
                {
                    n++;
                    _log.StepStart(n, step.Op);
                    string code = await ExecuteAsync(step, stop).ConfigureAwait(false);
                    _log.StepEnd(n, step.Op, code);
                    if (code == "ok")
                    {
                        done++;
                        continue;
                    }

                    failed = n;
                    reason = code switch
                    {
                        "stopped" => "stopped",
                        "timeout" => "timeout",
                        "viewer-gone" => "viewer-gone",
                        _ => "step-failed",
                    };
                    break;
                }
            }
            finally
            {
                await CleanUpAsync().ConfigureAwait(false);
            }

            if (_logLimit && reason == "complete")
                reason = "log-limit";
            return new RunOutcome { Reason = reason, StepsDone = done, FailedStep = failed, ViewerRecords = _viewerRecords, BadEvents = _badEvents };
        }

        /// <summary>Whatever ended the run, the movement is released and the record is off: a run that fails mid-walk must not leave the owner's avatar walking.</summary>
        private async Task CleanUpAsync()
        {
            using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                if (_options.HasFsTest && !_api.Session.Ended)
                {
                    await _api.StopAsync(limit.Token).ConfigureAwait(false);
                    if (_recording)
                        await _api.RecordAsync(false, null, limit.Token).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is LeapClosedException or LeapTimeoutException or LeapProtocolException or OperationCanceledException)
            {
            }

            await StopCollectorAsync().ConfigureAwait(false);
        }

        private async Task<string> ExecuteAsync(ScenarioStep step, CancellationToken stop)
        {
            try
            {
                switch (step.Op)
                {
                    case "mark":
                        _log.Mark(step.Name);
                        await _api.MarkAsync(step.Name, stop).ConfigureAwait(false);
                        return "ok";
                    case "wait":
                        return await WaitAsync(TimeSpan.FromSeconds(step.Seconds), stop).ConfigureAwait(false);
                    case "move":
                        return await MoveAsync(step, stop).ConfigureAwait(false);
                    case "stop":
                        return Code(await _api.StopAsync(stop).ConfigureAwait(false));
                    case "fly":
                        return Code(await _api.FlyAsync(step.On, stop).ConfigureAwait(false));
                    case "drop":
                        return await DropAsync(step.Name, stop).ConfigureAwait(false);
                    case "run":
                        return Code(await _api.RunAsync(step.On, stop).ConfigureAwait(false));
                    case "jump":
                        return Code(await _api.JumpAsync(stop).ConfigureAwait(false));
                    case "record":
                        return await RecordAsync(step.On, stop).ConfigureAwait(false);
                    case "notify":
                        // A notice is for the owner to read: when the viewer cannot show it (not in the world yet) the run goes on.
                        await NoticeAsync(step.Text, stop).ConfigureAwait(false);
                        return "ok";
                    case "hand":
                        return await HandAsync(step.Text, TimeSpan.FromSeconds(step.TimeoutSeconds), stop).ConfigureAwait(false);
                    case "world":
                        return await WorldAsync(TimeSpan.FromSeconds(step.TimeoutSeconds), stop).ConfigureAwait(false);
                    case "sit":
                        return await SitAsync(step, stop).ConfigureAwait(false);
                    case "stand":
                        await _api.RequestStandAsync(stop).ConfigureAwait(false);
                        return "ok";
                    default:
                        // The validator refused a step outside the set before the run began; reaching here is a bug, and it is a failure and not an action.
                        return "refused";
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                await ReleaseAsync().ConfigureAwait(false);
                return "stopped";
            }
            catch (LeapTimeoutException)
            {
                return "timeout";
            }
            catch (LeapClosedException)
            {
                return "viewer-gone";
            }
            catch (LeapProtocolException)
            {
                return "refused";
            }
        }

        private static string Code(FsReply reply)
        {
            return reply.Ok ? "ok" : reply.Code;
        }

        /// <summary>The owner stopped the run: the movement is released at once (<c>FSTest</c> <c>stop</c>), whatever the step was doing.</summary>
        private async Task ReleaseAsync()
        {
            if (!_options.HasFsTest || _api.Session.Ended)
                return;
            using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await _api.StopAsync(limit.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is LeapClosedException or LeapTimeoutException or LeapProtocolException or OperationCanceledException)
            {
            }
        }

        private async Task<string> WaitAsync(TimeSpan time, CancellationToken stop)
        {
            await _options.Delay(time, stop).ConfigureAwait(false);
            return "ok";
        }

        private async Task<string> MoveAsync(ScenarioStep step, CancellationToken stop)
        {
            // The viewer replies when the move ends: the request is not cancelled by the owner's stop (the stop is a request of its own, and the move's reply then says "stopped").
            Task<FsReply> move = _api.MoveAsync(step.At, step.Left, step.Up, step.Yaw, step.Seconds, _options.MoveMargin, CancellationToken.None);
            TaskCompletionSource<bool> stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (stop.Register(() => stopped.TrySetResult(true)))
            {
                Task first = await Task.WhenAny(move, stopped.Task).ConfigureAwait(false);
                if (first == stopped.Task && !move.IsCompleted)
                {
                    await ReleaseAsync().ConfigureAwait(false);
                    try
                    {
                        FsReply ended = await move.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                        _ = ended;
                    }
                    catch (Exception e) when (e is TimeoutException or LeapTimeoutException or LeapClosedException)
                    {
                    }

                    return "stopped";
                }
            }

            return Code(await move.ConfigureAwait(false));
        }

        private async Task<string> DropAsync(string marker, CancellationToken stop)
        {
            FlightCapture probe = _options.FlightProbe;
            if (probe == null)
                return "refused";

            FlightDropSignal signal = probe.WatchDrop(marker);
            bool released = false;
            try
            {
                _log.Mark(marker);
                await _api.MarkAsync(marker, stop).ConfigureAwait(false);
                if (!await signal.Floor.Task.WaitAsync(TimeSpan.FromSeconds(6), stop).ConfigureAwait(false))
                    return "refused";

                FsReply fly = await _api.FlyAsync(true, stop).ConfigureAwait(false);
                if (!fly.Ok)
                    return fly.Code;

                if (!await signal.Hover.Task.WaitAsync(TimeSpan.FromSeconds(45), stop).ConfigureAwait(false))
                    return "refused";

                stop.ThrowIfCancellationRequested();
                FsReply drop = await _api.FlyAsync(false, stop).ConfigureAwait(false);
                released = drop.Ok;
                return Code(drop);
            }
            catch (TimeoutException)
            {
                await NoticeAsync("No answer from the flight probe. Check that Preferences > Chat > Route llOwnerSay to script debug window is off, the probe is not muted, its prim is named exactly Flight probe (the viewer log names any other name it heard), and its script is running (Reset Scripts; read the ready line for free memory). Stand still on the landing surface.", stop).ConfigureAwait(false);
                return "timeout";
            }
            finally
            {
                probe.ForgetDrop(signal);
                if (!released)
                {
                    using CancellationTokenSource limit = new(TimeSpan.FromSeconds(5));
                    try
                    {
                        await _api.MarkAsync("f36-stop", limit.Token).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is LeapClosedException or LeapTimeoutException or LeapProtocolException or OperationCanceledException)
                    {
                    }
                }
            }
        }

        private async Task<string> RecordAsync(bool on, CancellationToken stop)
        {
            if (!on)
            {
                FsReply off = await _api.RecordAsync(false, null, stop).ConfigureAwait(false);
                _recording = false;
                await StopCollectorAsync().ConfigureAwait(false);
                return Code(off);
            }

            if (_options.RecordPump == null || _options.Records == null)
                return "refused";
            await StopCollectorAsync().ConfigureAwait(false);
            _tracker = new ViewerUpdateTracker();
            _collectorStop = new CancellationTokenSource();
            _collector = Collect(_options.Records, _tracker, _collectorStop.Token);
            FsReply on1 = await _api.RecordAsync(true, _options.RecordPump, stop).ConfigureAwait(false);
            _recording = on1.Ok;
            return Code(on1);
        }

        private async Task Collect(ChannelReader<LlsdMap> events, ViewerUpdateTracker tracker, CancellationToken cancellation)
        {
            try
            {
                while (true)
                    Take(await events.ReadAsync(cancellation).ConfigureAwait(false), tracker);
            }
            catch (Exception e) when (e is OperationCanceledException or ChannelClosedException)
            {
            }

            // What arrived before the record was switched off, and is still queued.
            while (events.TryRead(out LlsdMap rest))
                Take(rest, tracker);
        }

        private void Take(LlsdMap e, ViewerUpdateTracker tracker)
        {
            ViewerEvent parsed = ViewerApi.ParseRecord(e);
            // The wall clock leaves here as a time of the log's own and is gone from the signature: a time that cannot be a clock is dropped with the event, before the tracker sees it.
            if (parsed == null || !double.IsFinite(parsed.TimeMicros) || parsed.TimeMicros < 0 || parsed.TimeMicros > 9e15)
            {
                _badEvents++;
                return;
            }

            if (_viewerRecords >= _options.MaxViewerRecords)
            {
                // The log's size is bounded per run: collecting stops and the run is marked incomplete.
                _logLimit = true;
                return;
            }

            ViewerUpdateRecord record = tracker.Next(parsed);
            if (record == null)
            {
                _badEvents++;
                return;
            }

            try
            {
                _log.Viewer((long)parsed.TimeMicros, record);
            }
            catch (InvalidOperationException)
            {
                // The line writer refused a record that is not in the closed shape: the tracker's bounds keep one from getting here, and whatever does is one event dropped, never the end of the run (an exception out of the collector is
                // rethrown when the run cleans up and would end the driver).
                _badEvents++;
                return;
            }

            _viewerRecords++;
        }

        private async Task StopCollectorAsync()
        {
            if (_collector == null)
                return;
            // Let the events the viewer posted before the record went off reach the queue and the log.
            await Task.Delay(30).ConfigureAwait(false);
            _collectorStop.Cancel();
            await _collector.ConfigureAwait(false);
            _collector = null;
            _collectorStop.Dispose();
            _collectorStop = null;
        }

        private async Task NoticeAsync(string text, CancellationToken cancellation)
        {
            if (_options.Notice != null)
                await _options.Notice(text, cancellation).ConfigureAwait(false);
            else if (_options.HasFsTest)
                await _api.NotifyAsync(text, cancellation).ConfigureAwait(false);
        }

        private async Task<string> HandAsync(string text, TimeSpan timeout, CancellationToken stop)
        {
            Task<bool> next = _options.Hand.Begin();
            try
            {
                await NoticeAsync(text, stop).ConfigureAwait(false);
                using CancellationTokenSource timeoutOrStop = CancellationTokenSource.CreateLinkedTokenSource(stop);
                Task wait = _options.Delay(timeout, timeoutOrStop.Token);
                Task first = await Task.WhenAny(next, wait).ConfigureAwait(false);
                if (first == next)
                {
                    timeoutOrStop.Cancel();
                    try
                    {
                        await wait.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }

                    return "ok";
                }

                await wait.ConfigureAwait(false);
                return "timeout";
            }
            finally
            {
                _options.Hand.End();
            }
        }

        private async Task<string> WorldAsync(TimeSpan timeout, CancellationToken stop)
        {
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            Task over = _options.Delay(timeout, limit.Token);
            try
            {
                while (true)
                {
                    if (await InWorldAsync(stop).ConfigureAwait(false))
                        return "ok";
                    if (over.IsCompleted)
                        return stop.IsCancellationRequested ? "stopped" : "timeout";
                    Task poll = _options.Delay(_options.WorldPoll, limit.Token);
                    await Task.WhenAny(poll, over).ConfigureAwait(false);
                    if (over.IsCompleted && !stop.IsCancellationRequested)
                        return await InWorldAsync(stop).ConfigureAwait(false) ? "ok" : "timeout";
                    stop.ThrowIfCancellationRequested();
                }
            }
            finally
            {
                limit.Cancel();
                try
                {
                    await over.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        /// <summary>In the world: the patch says so (<c>status</c>), or the viewer's start-up reached its last state (the stock <c>StartupState</c> events), whichever is there.</summary>
        private async Task<bool> InWorldAsync(CancellationToken cancellation)
        {
            if (_options.StartupStates != null)
            {
                while (_options.StartupStates.TryRead(out LlsdMap state))
                {
                    if (state["str"] is string name && name.StartsWith("STATE_", StringComparison.Ordinal))
                    {
                        _log.State(name.Length <= 38 && System.Text.RegularExpressions.Regex.IsMatch(name, "^STATE_[A-Z_]{1,32}$") ? name : "STATE_OTHER");
                        if (name == "STATE_STARTED")
                            _started = true;
                    }
                }
            }

            if (_started)
                return true;
            if (!_options.HasFsTest)
                return false;
            FsStatus status = await _api.StatusAsync(cancellation).ConfigureAwait(false);
            return status != null && status.InWorld;
        }

        private bool _started;

        private async Task<string> SitAsync(ScenarioStep step, CancellationToken stop)
        {
            (double[] position, double[] rotation) = await _api.GetPositionAsync(stop).ConfigureAwait(false);
            double[] target = Place(position, rotation, step.Forward, step.LeftMetres, step.UpMetres);
            if (await _api.RequestSitAsync(target, stop).ConfigureAwait(false))
                return "ok";

            // The viewer found nothing to sit on at the place: the owner sits by hand, and says so.
            return await HandAsync("No seat found where the scenario sits. Sit on it by hand, then type /wire next.", _options.SitByHand, stop).ConfigureAwait(false);
        }

        /// <summary>A place given in the avatar's own frame (forward is the avatar's x axis, left its y, up its z) as a region position: the avatar's position plus the offset turned by its rotation. Used for the request and then forgotten.</summary>
        internal static double[] Place(double[] position, double[] q, double forward, double left, double up)
        {
            double x = q[0];
            double y = q[1];
            double z = q[2];
            double w = q[3];
            double length = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (length > 0)
            {
                x /= length;
                y /= length;
                z /= length;
                w /= length;
            }

            // v' = q v q^-1 for v = (forward, left, up).
            double tx = 2 * (y * up - z * left);
            double ty = 2 * (z * forward - x * up);
            double tz = 2 * (x * left - y * forward);
            return new[]
            {
                position[0] + forward + w * tx + (y * tz - z * ty),
                position[1] + left + w * ty + (z * tx - x * tz),
                position[2] + up + w * tz + (x * ty - y * tx),
            };
        }
    }
}
