using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Halcyon.WireCompare.Kit;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>What <c>drive</c> was asked to do. Only the tests replace the clock, the waits and the paths.</summary>
    internal sealed class DriverOptions
    {
        /// <summary>True for the default and for every run on Second Life; false only for a run that <c>run --unattended</c> started on a Halcyon test account.</summary>
        public bool Attended { get; init; } = true;

        /// <summary>The scenario to run as soon as the driver is attached (<c>drive --scenario</c>); null waits for <c>/wire</c>.</summary>
        public string Scenario { get; init; }

        /// <summary>The label of the grid the run is for (an unattended run is checked against it).</summary>
        public string GridLabel { get; init; }

        /// <summary>The private directory the driver log and the status file go to.</summary>
        public string Directory { get; init; }

        public string GridLabelsPath { get; init; }

        /// <summary>The trigger pipe, used only when the viewer has no patch; null for none.</summary>
        public string TriggerPath { get; init; }

        public TimeSpan FirstMessageTimeout { get; init; } = TimeSpan.FromSeconds(60);

        public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(10);

        /// <summary>The pause between the runs of one command (<c>/wire walk-wall 3</c>).</summary>
        public TimeSpan BetweenRuns { get; init; } = TimeSpan.FromSeconds(5);

        public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = (t, c) => Task.Delay(t, c);

        public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

        public TimeSpan MoveMargin { get; init; } = TimeSpan.FromSeconds(10);

        public TimeSpan WorldPoll { get; init; } = TimeSpan.FromMilliseconds(500);

        public TimeSpan SitByHand { get; init; } = TimeSpan.FromSeconds(60);

        /// <summary>How long an unattended run waits for the owner to log in before it gives up (it takes no step meanwhile).</summary>
        public TimeSpan LoginWait { get; init; } = TimeSpan.FromMinutes(20);

        /// <summary>The random part of a driver log's name (eight hex digits from the system's random source); only the tests replace it.</summary>
        public Func<string> LogSuffix { get; init; } = () => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

        /// <summary>The most viewer records one run writes to its log before it stops collecting and marks the run incomplete (<c>log-limit</c>).</summary>
        public int MaxViewerRecords { get; init; } = 200_000;

        /// <summary>How often the status file is rewritten.</summary>
        public TimeSpan Heartbeat { get; init; } = TimeSpan.FromSeconds(10);

        /// <summary>Where a line for the viewer's log goes (the child's standard error). Fixed sentences only.</summary>
        public TextWriter Log { get; init; } = TextWriter.Null;

        /// <summary>The waits and bounds of a check run (<c>/wire check</c>, brief 66); only the tests change them.</summary>
        public CheckTimings Check { get; init; } = new CheckTimings();

        /// <summary>How old a check bundle may be and still be one the owner just made.</summary>
        public TimeSpan BundleMaxAge { get; init; } = TimeSpan.FromMinutes(15);

        /// <summary>How long a rez and a put are waited for (the patch's own limits, and a margin).</summary>
        public TimeSpan HarnessRezTimeout { get; init; } = TimeSpan.FromSeconds(75);

        public TimeSpan HarnessPutTimeout { get; init; } = TimeSpan.FromSeconds(135);
    }

    /// <summary>Where a command came from: the viewer's own <c>/wire</c> line (typed by the owner), or the private trigger pipe (anything running as the owner may write to it).</summary>
    internal enum CommandSource
    {
        Viewer,
        Trigger,
    }

    /// <summary>
    /// The LEAP child (brief 51 stage C): <c>halcyon-wire drive</c>. The viewer starts it with <c>--leap</c> and speaks LEAP on its standard input and output; it executes a scenario's steps through the patch's <c>FSTest</c> and the viewer's
    /// own stock APIs, on the owner's command and on nothing else. **It takes input from the viewer's pipe, from the catalogue's embedded scenarios and, only when the viewer has no patch, from the private trigger pipe; it opens no socket; the
    /// one chat format it sends is the marker line.** A separate subscription receives the flight probe's measurements and drop confirmations. The commands are <c>&lt;scenario&gt; [runs]</c>, <c>stop</c>, <c>next</c>,
    /// <c>list</c>, <c>status</c>, and the viewer-only <c>flight-capture</c>. Exit codes: 0 the viewer closed the pipe, 1 a fault (the viewer broke the protocol, the patch is another version), 3 an unattended run refused.
    /// </summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal static class Driver
    {
        public const int Done = 0;
        public const int Fault = 1;
        public const int Refused = 3;

        public static async Task<int> RunAsync(Stream input, Stream output, DriverOptions options, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (options.Scenario != null && ScenarioKit.Find(options.Scenario) == null)
            {
                options.Log.WriteLine("halcyon-wire drive: no such scenario in the catalogue.");
                return Fault;
            }

            LeapSession session;
            try
            {
                session = await LeapSession.StartAsync(input, output, options.FirstMessageTimeout, cancellation).ConfigureAwait(false);
            }
            catch (Exception e) when (e is LeapProtocolException or LeapClosedException or LeapTimeoutException)
            {
                options.Log.WriteLine("halcyon-wire drive: the viewer's first message did not arrive in the form LEAP has.");
                return Fault;
            }

            await using (session.ConfigureAwait(false))
            {
                DriverSession driver = new DriverSession(session, options);
                try
                {
                    return await driver.RunAsync(cancellation).ConfigureAwait(false);
                }
                catch (Exception e) when (e is LeapProtocolException or LeapClosedException or LeapTimeoutException)
                {
                    // The viewer went away, broke the protocol or stopped answering: nothing more to drive.
                    options.Log.WriteLine(session.Fault != null ? "halcyon-wire drive: stopped: " + session.Fault.Message : e is LeapTimeoutException ? "halcyon-wire drive: the viewer did not answer." : "halcyon-wire drive: the viewer closed the pipe.");
                    return session.Fault != null || e is LeapTimeoutException ? Fault : Done;
                }
            }
        }
    }

    /// <summary>What the main loop runs next: a scenario some times, or a check bundle (brief 66).</summary>
    internal sealed class WorkItem
    {
        public ScenarioFile Scenario { get; init; }

        public int Runs { get; init; } = 1;

        public CheckBundle Bundle { get; init; }

        public string OnlyId { get; init; }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal sealed class DriverSession
    {
        private readonly LeapSession _session;
        private readonly DriverOptions _options;
        private readonly ViewerApi _api;
        private readonly HandSignal _hand = new HandSignal();
        private readonly Channel<WorkItem> _requests = Channel.CreateBounded<WorkItem>(1);
        private readonly object _gate = new object();
        private readonly SemaphoreSlim _flightCaptureGate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _flightCaptureStop = new CancellationTokenSource();
        private Task _flightCapture;
        private FlightCapture _flightProbe;
        private string _flightCaptureName;
        private bool _hasFsTest;
        private bool _hasHarness;
        private string _viewerBuild = "unknown";
        private string _gridLabel = GridLabels.Other;
        private string _wirePump;
        private string _recordPump;
        private ChannelReader<LlsdMap> _records;
        private ChannelReader<LlsdMap> _startup;
        private CancellationTokenSource _runStop;
        private string _running;
        private bool _stopPending;
        private int _runNumber;
        private int _runsInCommand;
        private int _sessionRuns;
        private ScenarioRunner _runner;
        private DriverStatus _status;
        private GridLabels _labels = GridLabels.Parse(string.Empty, out _);
        private readonly string _instance = DriverStatus.NewInstance();

        public DriverSession(LeapSession session, DriverOptions options)
        {
            _session = session;
            _options = options;
            _api = new ViewerApi(session, options.RequestTimeout) { HarnessRezTimeout = options.HarnessRezTimeout, HarnessPutTimeout = options.HarnessPutTimeout };
        }

        /// <summary>
        /// The driver's whole run. **An unattended run never leaves a viewer logged in that it did not mean to**: whatever ends it before its scenario has run (a fault, another version of the contract, a viewer that does not answer),
        /// the viewer the unattended run started is asked to quit.
        /// </summary>
        public async Task<int> RunAsync(CancellationToken cancellation)
        {
            int code;
            try
            {
                code = await RunCoreAsync(cancellation).ConfigureAwait(false);
            }
            catch (Exception e) when (!_options.Attended && (e is LeapTimeoutException || e is LeapProtocolException))
            {
                await QuitAsync().ConfigureAwait(false);
                throw;
            }
            catch (Exception e) when (e is not (OperationCanceledException or LeapClosedException or LeapProtocolException or LeapTimeoutException))
            {
                // The last resort: whatever the driver did not foresee ends it with a fixed code and a fixed sentence (never the exception's text, which may hold what the viewer said), and an unattended run still asks its viewer to quit.
                _options.Log.WriteLine("halcyon-wire drive: stopped by an unexpected fault (" + e.GetType().Name + ").");
                if (!_options.Attended && !_session.Ended)
                    await QuitAsync().ConfigureAwait(false);
                return Driver.Fault;
            }
            finally
            {
                await _flightCaptureGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (!_session.Ended)
                        _flightCaptureStop.Cancel();
                    if (_flightCapture != null)
                        await _flightCapture.ConfigureAwait(false);
                    _flightCaptureStop.Dispose();
                }
                finally
                {
                    _flightCaptureGate.Release();
                }

                // A status left behind would say a viewer is in the world long after the driver is gone. The heartbeat and the in-world announcement are tasks of their own and may still be mid-write: the gate is taken, the status is
                // closed (no later write is made) and only then removed.
                if (_options.Directory != null)
                {
                    lock (_statusGate)
                    {
                        _statusClosed = true;
                        DriverStatus.Remove(_options.Directory, _instance);
                    }
                }
            }

            if (!_options.Attended && code != Driver.Done && !_session.Ended)
                await QuitAsync().ConfigureAwait(false);
            return code;
        }

        private async Task<int> RunCoreAsync(CancellationToken cancellation)
        {
            HashSet<string> apis = await _api.GetApisAsync(cancellation).ConfigureAwait(false);
            _hasFsTest = apis.Contains(ViewerApi.FsTestPump);
            if (_hasFsTest)
            {
                FsVersion found = await _api.VersionAsync(cancellation).ConfigureAwait(false);
                string viewer = found.Viewer;
                _hasHarness = found.Harness == 1;
                if (found.Version != ViewerApi.FsTestVersion)
                {
                    _options.Log.WriteLine("halcyon-wire drive: the viewer's FSTest is not version " + ViewerApi.FsTestVersion.ToString(CultureInfo.InvariantCulture) + " (the contract this driver speaks).");
                    return Driver.Fault;
                }

                _viewerBuild = viewer != null && SignatureWriter.IsViewerBuild(viewer) ? viewer : "unknown";
            }

            GridLabels labels = GridLabels.Load(_options.GridLabelsPath, out List<string> problems);
            _labels = labels;
            foreach (string problem in problems)
                _options.Log.WriteLine("halcyon-wire drive: " + problem);

            string gridId = null;
            if (_hasFsTest)
            {
                FsStatus status = await _api.StatusAsync(cancellation).ConfigureAwait(false);
                gridId = status?.Grid;
                _gridLabel = labels.LabelOf(gridId);
            }

            // The third check of the attended-only rule: the viewer's own report of the grid, **after the owner has logged in** (this tool never logs in: the viewer is at its login screen or already in the world when the driver attaches, and the
            // login is the owner's). An unattended run takes no step before the avatar is in the world, and goes on only on a grid the owner has named as the label that was asked for; anything else asks the viewer to quit.
            if (!_options.Attended)
            {
                string early = !_hasFsTest ? "An unattended run needs the patched viewer to tell which grid it is on." : GridGuard.RefuseLabel(_options.GridLabel, labels);
                if (early == null)
                {
                    FsStatus world = await WaitForLoginAsync(cancellation).ConfigureAwait(false);
                    if (world == null)
                        early = "The avatar did not reach the world in the time allowed for the login. An unattended run takes no step before you are logged in.";
                    else
                    {
                        gridId = world.Grid;
                        _gridLabel = labels.LabelOf(gridId);
                        early = GridGuard.RefuseReported(_options.GridLabel, gridId, _gridLabel);
                    }
                }

                if (early != null)
                {
                    _options.Log.WriteLine("halcyon-wire drive: refused: " + early);
                    await QuitAsync().ConfigureAwait(false);
                    return Driver.Refused;
                }
            }

            if (_hasFsTest)
            {
                _wirePump = await _api.NewPumpAsync("halcyon-wire.wire", cancellation).ConfigureAwait(false);
                _recordPump = await _api.NewPumpAsync("halcyon-wire.record", cancellation).ConfigureAwait(false);
                ChannelReader<LlsdMap> wire = _session.Subscribe(_wirePump, 64);
                _records = _session.Subscribe(_recordPump, 4096);
                if (!await _api.ListenAsync(_wirePump, cancellation).ConfigureAwait(false))
                {
                    _options.Log.WriteLine("halcyon-wire drive: the viewer refused to send /wire commands to the driver.");
                    return Driver.Fault;
                }

                _ = Task.Run(() => PumpWireCommands(wire, cancellation), CancellationToken.None);
            }

            // The viewer's start-up states (stock): the way to see the world come up when the patch is not there, and a phase record when it is.
            _startup = _session.Subscribe("StartupState", 64);
            try
            {
                await _session.RequestAsync(_session.CommandPump, "listen", new LlsdMap { ["source"] = "StartupState", ["listener"] = "halcyon-wire" }, _options.RequestTimeout, cancellation).ConfigureAwait(false);
                await _session.PostAsync("LLStartUp", "postStartupState", null, cancellation).ConfigureAwait(false);
            }
            catch (LeapTimeoutException)
            {
            }

            // The private trigger pipe is the way to start a scenario without typing /wire (a viewer without the patch has no other, and `run --unattended` on a viewer the owner already logged in uses it): the same commands, the same catalogue.
            TriggerPipe pipe = null;
            if (_options.TriggerPath != null)
            {
                pipe = TriggerPipe.Open(_options.TriggerPath);
                _ = Task.Run(() => PumpTrigger(pipe, cancellation), CancellationToken.None);
            }

            using (pipe)
            {
                _status = new DriverStatus { Viewer = _viewerBuild, FsTest = _hasFsTest ? ViewerApi.FsTestVersion : 0, Grid = _gridLabel, Attended = _options.Attended, Instance = _instance };
                WriteStatus(false);
                _ = Task.Run(() => AnnounceWhenInWorld(cancellation), CancellationToken.None);
                _ = Task.Run(() => HeartbeatAsync(cancellation), CancellationToken.None);
                if (_options.Scenario != null)
                {
                    lock (_gate)
                        _running = _options.Scenario;
                    _requests.Writer.TryWrite(new WorkItem { Scenario = ScenarioKit.Find(_options.Scenario) });
                }

                Task ended = _session.Completion;
                while (!_session.Ended && !cancellation.IsCancellationRequested)
                {
                    Task<bool> available = _requests.Reader.WaitToReadAsync(cancellation).AsTask();
                    Task first = await Task.WhenAny(available, ended).ConfigureAwait(false);
                    if (first == ended || !await available.ConfigureAwait(false))
                        break;
                    if (!_requests.Reader.TryRead(out WorkItem request))
                        continue;
                    if (request.Bundle != null)
                        await ExecuteCheckAsync(request, cancellation).ConfigureAwait(false);
                    else
                        await ExecuteCommandAsync(request.Scenario, request.Runs, cancellation).ConfigureAwait(false);
                    if (!_options.Attended && !_session.Ended)
                    {
                        // An unattended run is over when its scenario is: the viewer it started is asked to quit. An attended viewer is the owner's and stays.
                        await QuitAsync().ConfigureAwait(false);
                        break;
                    }
                }
            }

            if (_session.Fault != null)
                _options.Log.WriteLine("halcyon-wire drive: stopped: " + _session.Fault.Message);
            return _session.Fault != null ? Driver.Fault : Driver.Done;
        }

        private async Task QuitAsync()
        {
            try
            {
                using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _api.RequestQuitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is LeapClosedException or OperationCanceledException or LeapProtocolException)
            {
            }
        }

        private readonly object _statusGate = new object();
        private bool _statusClosed;

        private void WriteStatus(bool inWorld)
        {
            if (_options.Directory == null)
                return;
            lock (_statusGate)
            {
                if (_statusClosed)
                    return;
                _status.InWorld = inWorld;
                _status.Grid = _gridLabel;
                DateTime now = _options.UtcNow();
                _status.Updated = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
                try
                {
                    DriverStatus.Write(_options.Directory, _status);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or PrivatePathException)
                {
                    _options.Log.WriteLine("halcyon-wire drive: the status file cannot be written.");
                }
            }
        }

        /// <summary>
        /// An unattended run waits for the owner to log in: the viewer's own report says when the avatar is in the world (the patch's <c>status</c>), and only then is the grid looked at. Returns that report, or null when the time allowed ran out
        /// or the viewer went. Nothing is said to the viewer but this question.
        /// </summary>
        private async Task<FsStatus> WaitForLoginAsync(CancellationToken cancellation)
        {
            long polls = Math.Max(1, (long)Math.Ceiling(_options.LoginWait.TotalMilliseconds / Math.Max(1, _options.WorldPoll.TotalMilliseconds)));
            for (long i = 0; i < polls && !_session.Ended && !cancellation.IsCancellationRequested; i++)
            {
                FsStatus status = await _api.StatusAsync(cancellation).ConfigureAwait(false);
                if (status != null && status.InWorld)
                    return status;
                await _options.Delay(_options.WorldPoll, cancellation).ConfigureAwait(false);
            }

            return null;
        }

        /// <summary>
        /// Every few seconds: the status file is rewritten (so that <c>run</c> can tell a driver that is there from a file left behind) with the grid label the viewer reports now, and an unattended run that finds its viewer on a grid it must not be on
        /// (the owner logged out and in elsewhere) ends its run and asks the viewer to quit.
        /// </summary>
        private async Task HeartbeatAsync(CancellationToken cancellation)
        {
            try
            {
                while (!_session.Ended && !cancellation.IsCancellationRequested)
                {
                    await _options.Delay(_options.Heartbeat, cancellation).ConfigureAwait(false);
                    bool inWorld = false;
                    if (_hasFsTest)
                    {
                        FsStatus status = await _api.StatusAsync(cancellation).ConfigureAwait(false);
                        if (status != null)
                        {
                            inWorld = status.InWorld;
                            _gridLabel = _labels.LabelOf(status.Grid);
                            if (!_options.Attended && inWorld && GridGuard.RefuseReported(_options.GridLabel, status.Grid, _gridLabel) != null)
                            {
                                _options.Log.WriteLine("halcyon-wire drive: refused: the viewer is no longer on the grid the run is for.");
                                CancellationTokenSource stop;
                                lock (_gate)
                                    stop = _runStop;
                                stop?.Cancel();
                                await QuitAsync().ConfigureAwait(false);
                                return;
                            }
                        }
                    }

                    WriteStatus(inWorld);
                }
            }
            catch (Exception e) when (e is LeapClosedException or LeapTimeoutException or LeapProtocolException or OperationCanceledException)
            {
            }
        }

        /// <summary>When the avatar is in the world, one local line says the driver is ready (before that a notice is refused, and a login would only be disturbed by one).</summary>
        private async Task AnnounceWhenInWorld(CancellationToken cancellation)
        {
            try
            {
                if (!_hasFsTest)
                    return;
                for (int i = 0; i < 7200 && !_session.Ended && !cancellation.IsCancellationRequested; i++)
                {
                    FsStatus status = await _api.StatusAsync(cancellation).ConfigureAwait(false);
                    if (status != null && status.InWorld)
                    {
                        WriteStatus(true);
                        if (_options.Scenario == null)
                            await _api.NotifyAsync("ready: /wire <scenario> [runs], /wire list, /wire stop, /wire next, /wire status", cancellation).ConfigureAwait(false);
                        return;
                    }

                    await _options.Delay(TimeSpan.FromSeconds(1), cancellation).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is LeapClosedException or LeapTimeoutException or LeapProtocolException or OperationCanceledException)
            {
            }
        }

        private async Task PumpWireCommands(ChannelReader<LlsdMap> wire, CancellationToken cancellation)
        {
            try
            {
                await foreach (LlsdMap e in wire.ReadAllAsync(cancellation).ConfigureAwait(false))
                {
                    string command = e["command"] as string;
                    List<string> args = new List<string>();
                    bool shape = e["args"] is List<object> list;
                    if (shape)
                    {
                        foreach (object a in (List<object>)e["args"])
                        {
                            if (a is not string s)
                            {
                                shape = false;
                                break;
                            }

                            args.Add(s);
                        }
                    }

                    await HandleAsync(shape ? WireCommand.From(command, args) : null, CommandSource.Viewer, cancellation).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or LeapClosedException or LeapProtocolException or ChannelClosedException)
            {
            }
        }

        private async Task PumpTrigger(TriggerPipe pipe, CancellationToken cancellation)
        {
            try
            {
                await foreach (WireCommand c in pipe.Commands.ReadAllAsync(cancellation).ConfigureAwait(false))
                    await HandleAsync(c, CommandSource.Trigger, cancellation).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or LeapClosedException or LeapProtocolException or ChannelClosedException)
            {
            }
        }

        /// <summary>A notice for the owner: the patch's local line, or the viewer's log when there is no patch. Fixed words; never anything the command said.</summary>
        private async Task SayAsync(string text, CancellationToken cancellation)
        {
            if (_hasFsTest)
            {
                try
                {
                    await _api.NotifyAsync(text, cancellation).ConfigureAwait(false);
                    return;
                }
                catch (Exception e) when (e is LeapClosedException or LeapTimeoutException)
                {
                }
            }

            _options.Log.WriteLine("halcyon-wire: " + ViewerApi.Clean(text));
        }

        private async Task<bool> StartFlightCaptureAsync(CancellationToken cancellation)
        {
            await _flightCaptureGate.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                if (_flightCapture != null)
                {
                    bool active = !_flightCapture.IsCompleted;
                    await SayAsync(active ? "flight captures go to " + _flightCaptureName : "flight capture ended. Relaunch the viewer to start a new capture.", cancellation).ConfigureAwait(false);
                    return active;
                }

                if (!_options.Attended || !_hasFsTest || _options.Directory == null || _session.Ended
                    || await _api.StatusAsync(cancellation).ConfigureAwait(false) is not { InWorld: true } status)
                {
                    await SayAsync("flight capture needs the attended patched viewer, a results directory, and an avatar in world.", cancellation).ConfigureAwait(false);
                    return false;
                }

                string name = "flight-" + _labels.LabelOf(status.Grid) + "-" + DriverStatus.NewInstance() + ".txt";
                ChannelReader<LlsdMap> messages = _session.Subscribe("LLChat", 256);
                LlsdMap reply = await _session.RequestAsync(_session.CommandPump, "listen", new LlsdMap { ["source"] = "LLChat", ["listener"] = "halcyon-wire.flight" }, _options.RequestTimeout, cancellation).ConfigureAwait(false);
                if (reply["status"] is not true)
                {
                    await SayAsync("the viewer refused the flight capture subscription.", cancellation).ConfigureAwait(false);
                    return false;
                }

                TextWriter output;
                try
                {
                    output = ResultFiles.CreateWriter(_options.Directory, name);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or PrivatePathException)
                {
                    await SayAsync("the flight capture file could not be created.", cancellation).ConfigureAwait(false);
                    return false;
                }

                _flightCaptureName = name;
                _flightProbe = new FlightCapture();
                _flightCapture = _flightProbe.CollectAsync(messages, output, _options.Log, stop => SayAsync("flight trial saved", stop), _flightCaptureStop.Token);
                await SayAsync("flight captures go to " + name, cancellation).ConfigureAwait(false);
                return true;
            }
            finally
            {
                _flightCaptureGate.Release();
            }
        }

        /// <summary>One command, from <c>/wire</c> or the trigger pipe. A command that is not one is told apart from an unknown one and neither is repeated.</summary>
        internal async Task HandleAsync(WireCommand command, CommandSource source, CancellationToken cancellation)
        {
            if (command == null)
            {
                await SayAsync("that is not a command; /wire list shows the scenarios", cancellation).ConfigureAwait(false);
                return;
            }

            switch (command.Command)
            {
                case "next":
                    if (!_hand.Next())
                        await SayAsync("nothing is waiting for next", cancellation).ConfigureAwait(false);
                    return;
                case "stop":
                    CancellationTokenSource stop;
                    bool accepted;
                    lock (_gate)
                    {
                        stop = _runStop;
                        // A run that is accepted (its slot is taken and its notice said) may not have been picked up by the main loop yet: the stop is kept for it, and is not lost to "nothing is running".
                        accepted = stop == null && _running != null;
                        if (accepted)
                            _stopPending = true;
                    }

                    if (stop == null && !accepted)
                    {
                        await SayAsync("nothing is running", cancellation).ConfigureAwait(false);
                        return;
                    }

                    await SayAsync("stopping: the run will be marked incomplete", cancellation).ConfigureAwait(false);
                    stop?.Cancel();
                    return;
                case "list":
                    foreach (string line in List())
                        await SayAsync(line, cancellation).ConfigureAwait(false);
                    return;
                case "status":
                    await SayAsync(Status(), cancellation).ConfigureAwait(false);
                    return;
                case "check":
                    await StartCheckAsync(command, source, cancellation).ConfigureAwait(false);
                    return;
                case "flight-capture":
                    if (source == CommandSource.Viewer && command.Args.Count == 0)
                        await StartFlightCaptureAsync(cancellation).ConfigureAwait(false);
                    else
                        await SayAsync("type /wire flight-capture in the viewer.", cancellation).ConfigureAwait(false);
                    return;
            }

            // Anything else is a scenario name, looked up in the catalogue only: a path, a name with a dot or a slash, or a name that is not there finds nothing.
            ScenarioFile scenario = ScenarioKit.Find(command.Command);
            if (scenario == null || command.Args.Count > 1)
            {
                await SayAsync("no such command or scenario; /wire list shows the scenarios", cancellation).ConfigureAwait(false);
                return;
            }

            int runs = 1;
            if (command.Args.Count == 1 && (!int.TryParse(command.Args[0], NumberStyles.None, CultureInfo.InvariantCulture, out runs) || runs < 1 || runs > 10))
            {
                await SayAsync("the number of runs is 1 to 10", cancellation).ConfigureAwait(false);
                return;
            }

            if (_options.Scenario != null && !_options.Attended)
            {
                await SayAsync("this unattended run has its scenario already", cancellation).ConfigureAwait(false);
                return;
            }

            // The run is reserved here, under the lock, and not when the loop picks the request up: two quick commands cannot queue a second run behind the first.
            bool reserved = false;
            lock (_gate)
            {
                if (_running == null)
                {
                    _running = scenario.Name;
                    reserved = true;
                }
            }

            if (!reserved || !_requests.Writer.TryWrite(new WorkItem { Scenario = scenario, Runs = runs }))
            {
                if (reserved)
                {
                    lock (_gate)
                        _running = null;
                }

                await SayAsync("busy: a run is going; /wire stop ends it", cancellation).ConfigureAwait(false);
                return;
            }

            await SayAsync("starting " + scenario.Name + (runs > 1 ? ", " + runs.ToString(CultureInfo.InvariantCulture) + " runs" : string.Empty), cancellation).ConfigureAwait(false);
        }

        /// <summary>
        /// The rule of a check run (brief 66; the attended-only rule extended): a check rezzes, fills and touches an object, so it is stricter than a scenario. **On Second Life a check runs only attended and only when the owner types
        /// <c>/wire check</c> in the viewer**: the trigger pipe (anything running as the owner may write to it) never starts one there, nor in an attended driver on any grid, and an unattended run on Second Life is refused. An unattended
        /// run (Halcyon test accounts) is refused too unless the unattended rules hold (the grid-label file names the label asked for, and the viewer's own grid maps to it) and it has no scenario of its own to run. Returns a fixed sentence, or null.
        /// </summary>
        internal static string CheckRefusal(bool attended, string unattendedLabel, bool hasScenario, CommandSource source, string viewerGridId, string label)
        {
            bool secondLife = GridGuard.IsSecondLife(viewerGridId) || GridGuard.IsSecondLife(label);
            if (source == CommandSource.Trigger && attended)
                return "a check is started by typing /wire check in the viewer, never through the trigger pipe";
            if (secondLife)
                return attended && source == CommandSource.Viewer ? null : "a check on Second Life runs only attended, when you type /wire check in the viewer";
            if (attended)
                return null;
            if (hasScenario)
                return "this unattended run has its scenario already";
            return GridGuard.RefuseReported(unattendedLabel, viewerGridId, label);
        }

        /// <summary>A <c>/wire check [id]</c>: the gate, the newest fresh bundle for this grid label, and a work item for the main loop. Nothing is said to the viewer but local notices in the driver's own words.</summary>
        private async Task StartCheckAsync(WireCommand command, CommandSource source, CancellationToken cancellation)
        {
            if (command.Args.Count > 1 || (command.Args.Count == 1 && !CheckBundle.IsCheckId(command.Args[0])))
            {
                await SayAsync("check takes no argument, or the id of one check of the bundle", cancellation).ConfigureAwait(false);
                return;
            }

            if (!_hasFsTest || !_hasHarness)
            {
                await SayAsync("this viewer has no harness operations (its patch is older): a check needs them", cancellation).ConfigureAwait(false);
                return;
            }

            if (_options.Directory == null)
            {
                await SayAsync("the driver has no results directory, so there is no bundle to run", cancellation).ConfigureAwait(false);
                return;
            }

            bool busy;
            lock (_gate)
                busy = _running != null;
            if (busy)
            {
                await SayAsync("busy: a run is going; /wire stop ends it", cancellation).ConfigureAwait(false);
                return;
            }

            // The grid is asked now, not remembered: a check goes only where the viewer is at this moment.
            FsStatus status = await _api.StatusAsync(cancellation).ConfigureAwait(false);
            if (status == null || !status.InWorld)
            {
                await SayAsync("the avatar is not in the world", cancellation).ConfigureAwait(false);
                return;
            }

            string label = _labels.LabelOf(status.Grid);
            _gridLabel = label;
            string refusal = CheckRefusal(_options.Attended, _options.GridLabel, _options.Scenario != null, source, status.Grid, label);
            if (refusal != null)
            {
                await SayAsync(refusal, cancellation).ConfigureAwait(false);
                return;
            }

            CheckBundle bundle = CheckBundle.LoadNewest(_options.Directory, _options.UtcNow(), label, _options.BundleMaxAge, out string why);
            if (bundle == null)
            {
                await SayAsync("no check to run: " + why, cancellation).ConfigureAwait(false);
                return;
            }

            // The second lock, over the bundle's own grid: whatever the viewer says, a bundle that reads as Second Life is run only in the attended way above.
            if (!_options.Attended && GridGuard.IsSecondLife(bundle.Grid))
            {
                await SayAsync("a check on Second Life runs only attended, when you type /wire check in the viewer", cancellation).ConfigureAwait(false);
                return;
            }

            string only = command.Args.Count == 1 ? command.Args[0] : null;
            List<BundleCheck> chosen = bundle.Checks.Where(c => only == null || c.Id == only).ToList();
            if (chosen.Count == 0)
            {
                await SayAsync("no such check in the bundle", cancellation).ConfigureAwait(false);
                return;
            }

            bool reserved = false;
            lock (_gate)
            {
                if (_running == null)
                {
                    _running = "check";
                    reserved = true;
                }
            }

            if (!reserved || !_requests.Writer.TryWrite(new WorkItem { Bundle = bundle, OnlyId = only }))
            {
                if (reserved)
                {
                    lock (_gate)
                        _running = null;
                }

                await SayAsync("busy: a run is going; /wire stop ends it", cancellation).ConfigureAwait(false);
                return;
            }

            int runs = chosen.Sum(c => c.Runs.Count);
            long seconds = chosen.Sum(c => (long)c.Seconds * c.Runs.Count);
            await SayAsync("starting lsl-check: " + runs.ToString(CultureInfo.InvariantCulture) + " runs of " + chosen.Count.ToString(CultureInfo.InvariantCulture) + " checks, up to " + ((seconds + 59) / 60).ToString(CultureInfo.InvariantCulture) + " minutes; /wire stop ends it", cancellation).ConfigureAwait(false);
        }

        private async Task ExecuteCheckAsync(WorkItem item, CancellationToken cancellation)
        {
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            lock (_gate)
            {
                _runStop = stop;
                _running = "check";
                _runsInCommand = 1;
                _runNumber = 1;
                TakePendingStop(stop);
            }

            string grid = item.Bundle.Grid;
            bool released = false;
            try
            {
                if (stop.IsCancellationRequested)
                {
                    // The owner's stop came before the check began (it was accepted, and the stop was kept for it).
                    ReleaseRun(stop);
                    released = true;
                    await SayAsync("lsl-check done: 0 runs complete, first problem: stopped", cancellation).ConfigureAwait(false);
                    return;
                }

                CheckRunner runner = new CheckRunner(_api, new CheckRunnerOptions
                {
                    Directory = _options.Directory,
                    Grid = grid,
                    Viewer = _viewerBuild,
                    Attended = _options.Attended,
                    Delay = _options.Delay,
                    UtcNow = _options.UtcNow,
                    Notice = SayAsync,
                    // The heartbeat keeps the label the viewer reports now: a run goes on only while it is the one the bundle was made for.
                    GridIsRight = () => _gridLabel == grid,
                    Timings = _options.Check,
                    OnlyId = item.OnlyId,
                });
                CheckRunResult result = await runner.RunAsync(item.Bundle, stop.Token).ConfigureAwait(false);
                int complete = result.Runs.Count(r => r.Outcome == "complete");
                string done = "lsl-check done: " + complete.ToString(CultureInfo.InvariantCulture) + " of " + (result.Runs.Count + result.NotRun).ToString(CultureInfo.InvariantCulture) + " runs complete"
                    + (result.NotRun > 0 ? ", " + result.NotRun.ToString(CultureInfo.InvariantCulture) + " not run" : string.Empty) + (result.Outcome != "complete" ? ", first problem: " + result.Outcome : string.Empty);
                // The driver is free again before it says so (see ExecuteCommandAsync).
                ReleaseRun(stop);
                released = true;
                await SayAsync(done, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e) when (e is LeapClosedException or LeapTimeoutException or LeapProtocolException)
            {
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A file of the run (the check log) could not be written: the runner has cleaned up what it had rezzed, and the owner is told in fixed words, never with the system's.
                try
                {
                    await SayAsync("lsl-check stopped: a file of the run could not be written in the results directory", cancellation).ConfigureAwait(false);
                }
                catch (Exception say) when (say is OperationCanceledException or LeapClosedException or LeapTimeoutException or LeapProtocolException)
                {
                }
            }
            finally
            {
                if (!released)
                    ReleaseRun(stop);
            }
        }

        private static IEnumerable<string> List()
        {
            StringBuilder line = new StringBuilder("scenarios:");
            foreach (ScenarioFile s in ScenarioKit.All)
            {
                if (line.Length + s.Name.Length + 1 > 190)
                {
                    yield return line.ToString();
                    line.Clear().Append("more:");
                }

                line.Append(' ').Append(s.Name);
            }

            yield return line.ToString();
        }

        private string Status()
        {
            string running;
            lock (_gate)
                running = _running;
            if (running == null)
                return "idle; viewer build " + _viewerBuild + ", patch " + (_hasFsTest ? "found" : "not found") + ", grid label " + _gridLabel;
            return "running " + running + ", run " + _runNumber.ToString(CultureInfo.InvariantCulture) + " of " + _runsInCommand.ToString(CultureInfo.InvariantCulture) + (_hand.IsWaiting ? ", waiting for /wire next" : string.Empty);
        }

        private async Task ExecuteCommandAsync(ScenarioFile scenario, int runs, CancellationToken cancellation)
        {
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            lock (_gate)
            {
                _runStop = stop;
                _running = scenario.Name;
                _runsInCommand = runs;
                TakePendingStop(stop);
            }

            bool released = false;
            try
            {
                if (stop.IsCancellationRequested)
                {
                    // The owner's stop came before the run began (it was accepted, and the stop was kept for it): it is over before its first step, and says so as a stopped run does.
                    ReleaseRun(stop);
                    released = true;
                    await SayAsync(scenario.Name + " on " + _gridLabel + ": run 1 of " + runs.ToString(CultureInfo.InvariantCulture) + " INCOMPLETE (stopped)", cancellation).ConfigureAwait(false);
                    return;
                }

                if (FlightCapture.IsCaptured(scenario.Name) && !await StartFlightCaptureAsync(cancellation).ConfigureAwait(false))
                    return;

                for (int run = 1; run <= runs && !stop.IsCancellationRequested; run++)
                {
                    _runNumber = run;
                    RunOutcome outcome = await ExecuteOneAsync(scenario, stop.Token).ConfigureAwait(false);
                    _sessionRuns++;
                    string text = scenario.Name + " on " + _gridLabel + ": run " + run.ToString(CultureInfo.InvariantCulture) + " of " + runs.ToString(CultureInfo.InvariantCulture)
                        + (outcome.Complete ? " complete" : " INCOMPLETE (" + outcome.Reason + ")") + (outcome.ViewerRecords > 0 ? ", " + outcome.ViewerRecords.ToString(CultureInfo.InvariantCulture) + " viewer updates" : string.Empty);
                    // The last notice of a command says the driver is free again, so it is free before the notice goes out: a command typed on seeing it is not told "busy".
                    if (!outcome.Complete || run == runs)
                    {
                        ReleaseRun(stop);
                        released = true;
                    }

                    await SayAsync(text, cancellation).ConfigureAwait(false);
                    if (!outcome.Complete)
                        break;
                    if (run < runs)
                        await _options.Delay(_options.BetweenRuns, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e) when (e is LeapClosedException or LeapTimeoutException or LeapProtocolException)
            {
            }
            finally
            {
                if (!released)
                    ReleaseRun(stop);
            }
        }

        /// <summary>Called under the gate by the run that has just taken the slot: a stop that came before it began ends it at once.</summary>
        private void TakePendingStop(CancellationTokenSource stop)
        {
            if (_stopPending)
            {
                _stopPending = false;
                stop.Cancel();
            }
        }

        /// <summary>The driver takes no run any more: only the run that still holds the slot clears it (a command accepted after an early release owns it by then).</summary>
        private void ReleaseRun(CancellationTokenSource stop)
        {
            lock (_gate)
            {
                if (_runStop == stop)
                {
                    _runStop = null;
                    _running = null;
                    _stopPending = false;
                }
            }
        }

        private async Task<RunOutcome> ExecuteOneAsync(ScenarioFile scenario, CancellationToken stop)
        {
            string directory = _options.Directory;
            DriverLogWriter log = null;
            StreamWriter writer = null;
            if (directory != null)
            {
                // The name is made unique with a random part: a second driver in the same second, or a file somebody planted, cannot make the log's creation collide (and the log is created new, never opened over).
                string name = scenario.Name + "-" + _options.UtcNow().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "-" + _sessionRuns.ToString(CultureInfo.InvariantCulture) + "-" + _options.LogSuffix() + ".driver.jsonl";
                try
                {
                    writer = new StreamWriter(DriverLogWriter.CreatePrivate(Path.Combine(directory, name)), new UTF8Encoding(false));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or PrivatePathException)
                {
                    _options.Log.WriteLine("halcyon-wire drive: the driver log cannot be created (a file of that name is there, or the directory is not writable); the run is not started.");
                    return new RunOutcome { Reason = "refused" };
                }
            }

            Func<long> now = () => (_options.UtcNow().Ticks - DateTime.UnixEpoch.Ticks) / 10;
            log = new DriverLogWriter(writer ?? TextWriter.Null, scenario.Name, _gridLabel, _viewerBuild, _options.Attended, now);
            using (writer)
            {
                _runner = new ScenarioRunner(_api, log, new RunnerOptions
                {
                    HasFsTest = _hasFsTest,
                    RecordPump = _recordPump,
                    Records = _records,
                    StartupStates = _startup,
                    Hand = _hand,
                    FlightProbe = _flightProbe,
                    Notice = SayAsync,
                    Delay = _options.Delay,
                    MoveMargin = _options.MoveMargin,
                    WorldPoll = _options.WorldPoll,
                    SitByHand = _options.SitByHand,
                    MaxViewerRecords = _options.MaxViewerRecords,
                });
                RunOutcome outcome = await _runner.RunAsync(scenario, stop).ConfigureAwait(false);
                log.Outcome(outcome.Reason, outcome.StepsDone, outcome.ViewerRecords, _session.Dropped, outcome.BadEvents);
                return outcome;
            }
        }
    }
}
