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

        /// <summary>Where a line for the viewer's log goes (the child's standard error). Fixed sentences only.</summary>
        public TextWriter Log { get; init; } = TextWriter.Null;
    }

    /// <summary>
    /// The LEAP child (brief 51 stage C): <c>halcyon-wire drive</c>. The viewer starts it with <c>--leap</c> and speaks LEAP on its standard input and output; it executes a scenario's steps through the patch's <c>FSTest</c> and the viewer's
    /// own stock APIs, on the owner's command and on nothing else. **It takes input from the viewer's pipe, from the catalogue's embedded scenarios and, only when the viewer has no patch, from the private trigger pipe; it opens no socket; the
    /// one chat it sends is the marker line; it acts on a chat line, a name or an id the viewer reports never.** The commands (<c>/wire</c> or the trigger pipe) are <c>&lt;scenario&gt; [runs]</c>, <c>stop</c>, <c>next</c>, <c>list</c> and
    /// <c>status</c>; anything else gets a fixed local notice that repeats none of it. Exit codes: 0 the viewer closed the pipe, 1 a fault (the viewer broke the protocol, the patch is another version), 3 an unattended run refused.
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
                catch (Exception e) when (e is LeapProtocolException or LeapClosedException)
                {
                    // The viewer went away or broke the protocol: nothing more to drive.
                    options.Log.WriteLine(session.Fault != null ? "halcyon-wire drive: stopped: " + session.Fault.Message : "halcyon-wire drive: the viewer closed the pipe.");
                    return session.Fault != null ? Fault : Done;
                }
            }
        }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal sealed class DriverSession
    {
        private readonly LeapSession _session;
        private readonly DriverOptions _options;
        private readonly ViewerApi _api;
        private readonly HandSignal _hand = new HandSignal();
        private readonly Channel<(ScenarioFile scenario, int runs)> _requests = Channel.CreateBounded<(ScenarioFile, int)>(1);
        private readonly object _gate = new object();
        private bool _hasFsTest;
        private string _viewerBuild = "unknown";
        private string _gridLabel = GridLabels.Other;
        private string _wirePump;
        private string _recordPump;
        private ChannelReader<LlsdMap> _records;
        private ChannelReader<LlsdMap> _startup;
        private CancellationTokenSource _runStop;
        private string _running;
        private int _runNumber;
        private int _runsInCommand;
        private int _sessionRuns;
        private ScenarioRunner _runner;
        private DriverStatus _status;

        public DriverSession(LeapSession session, DriverOptions options)
        {
            _session = session;
            _options = options;
            _api = new ViewerApi(session, options.RequestTimeout);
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
                (int version, string viewer) = await _api.VersionAsync(cancellation).ConfigureAwait(false);
                if (version != ViewerApi.FsTestVersion)
                {
                    _options.Log.WriteLine("halcyon-wire drive: the viewer's FSTest is not version " + ViewerApi.FsTestVersion.ToString(CultureInfo.InvariantCulture) + " (the contract this driver speaks).");
                    return Driver.Fault;
                }

                _viewerBuild = viewer != null && SignatureWriter.IsViewerBuild(viewer) ? viewer : "unknown";
            }

            GridLabels labels = GridLabels.Load(_options.GridLabelsPath, out List<string> problems);
            foreach (string problem in problems)
                _options.Log.WriteLine("halcyon-wire drive: " + problem);

            string gridId = null;
            if (_hasFsTest)
            {
                FsStatus status = await _api.StatusAsync(cancellation).ConfigureAwait(false);
                gridId = status?.Grid;
                _gridLabel = labels.LabelOf(gridId);
            }

            // The third check of the attended-only rule: the viewer's own report of the grid. An unattended run goes on only on a grid the owner has named as the label that was asked for.
            if (!_options.Attended)
            {
                string refusal = _hasFsTest ? GridGuard.RefuseReported(_options.GridLabel, gridId, _gridLabel) : "An unattended run needs the patched viewer to tell which grid it is on.";
                if (refusal != null)
                {
                    _options.Log.WriteLine("halcyon-wire drive: refused: " + refusal);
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

            TriggerPipe pipe = null;
            if (!_hasFsTest && _options.TriggerPath != null)
            {
                pipe = TriggerPipe.Open(_options.TriggerPath);
                _ = Task.Run(() => PumpTrigger(pipe, cancellation), CancellationToken.None);
            }

            using (pipe)
            {
                _status = new DriverStatus { Viewer = _viewerBuild, FsTest = _hasFsTest ? ViewerApi.FsTestVersion : 0, Grid = _gridLabel, Attended = _options.Attended };
                WriteStatus(false);
                _ = Task.Run(() => AnnounceWhenInWorld(cancellation), CancellationToken.None);
                if (_options.Scenario != null)
                    _requests.Writer.TryWrite((ScenarioKit.Find(_options.Scenario), 1));

                Task ended = _session.Completion;
                while (!_session.Ended && !cancellation.IsCancellationRequested)
                {
                    Task<bool> available = _requests.Reader.WaitToReadAsync(cancellation).AsTask();
                    Task first = await Task.WhenAny(available, ended).ConfigureAwait(false);
                    if (first == ended || !await available.ConfigureAwait(false))
                        break;
                    if (!_requests.Reader.TryRead(out (ScenarioFile scenario, int runs) request))
                        continue;
                    await ExecuteCommandAsync(request.scenario, request.runs, cancellation).ConfigureAwait(false);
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

        private void WriteStatus(bool inWorld)
        {
            if (_options.Directory == null)
                return;
            _status.InWorld = inWorld;
            try
            {
                DriverStatus.Write(_options.Directory, _status);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PrivatePathException)
            {
                _options.Log.WriteLine("halcyon-wire drive: the status file cannot be written.");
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

                    await HandleAsync(shape ? WireCommand.From(command, args) : null, cancellation).ConfigureAwait(false);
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
                    await HandleAsync(c, cancellation).ConfigureAwait(false);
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

        /// <summary>One command, from <c>/wire</c> or the trigger pipe. A command that is not one is told apart from an unknown one and neither is repeated.</summary>
        internal async Task HandleAsync(WireCommand command, CancellationToken cancellation)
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
                    lock (_gate)
                        stop = _runStop;
                    if (stop == null)
                    {
                        await SayAsync("nothing is running", cancellation).ConfigureAwait(false);
                        return;
                    }

                    await SayAsync("stopping: the run will be marked incomplete", cancellation).ConfigureAwait(false);
                    stop.Cancel();
                    return;
                case "list":
                    foreach (string line in List())
                        await SayAsync(line, cancellation).ConfigureAwait(false);
                    return;
                case "status":
                    await SayAsync(Status(), cancellation).ConfigureAwait(false);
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

            bool busy;
            lock (_gate)
                busy = _running != null;
            if (busy || !_requests.Writer.TryWrite((scenario, runs)))
            {
                await SayAsync("busy: a run is going; /wire stop ends it", cancellation).ConfigureAwait(false);
                return;
            }

            await SayAsync("starting " + scenario.Name + (runs > 1 ? ", " + runs.ToString(CultureInfo.InvariantCulture) + " runs" : string.Empty), cancellation).ConfigureAwait(false);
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
            }

            try
            {
                for (int run = 1; run <= runs && !stop.IsCancellationRequested; run++)
                {
                    _runNumber = run;
                    RunOutcome outcome = await ExecuteOneAsync(scenario, stop.Token).ConfigureAwait(false);
                    _sessionRuns++;
                    string text = scenario.Name + " on " + _gridLabel + ": run " + run.ToString(CultureInfo.InvariantCulture) + " of " + runs.ToString(CultureInfo.InvariantCulture)
                        + (outcome.Complete ? " complete" : " INCOMPLETE (" + outcome.Reason + ")") + (outcome.ViewerRecords > 0 ? ", " + outcome.ViewerRecords.ToString(CultureInfo.InvariantCulture) + " viewer updates" : string.Empty);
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
                lock (_gate)
                {
                    _runStop = null;
                    _running = null;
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
                string name = scenario.Name + "-" + _options.UtcNow().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "-" + _sessionRuns.ToString(CultureInfo.InvariantCulture) + ".driver.jsonl";
                writer = new StreamWriter(DriverLogWriter.CreatePrivate(Path.Combine(directory, name)), new UTF8Encoding(false));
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
                    Notice = SayAsync,
                    Delay = _options.Delay,
                    MoveMargin = _options.MoveMargin,
                    WorldPoll = _options.WorldPoll,
                    SitByHand = _options.SitByHand,
                });
                RunOutcome outcome = await _runner.RunAsync(scenario, stop).ConfigureAwait(false);
                log.Outcome(outcome.Reason, outcome.StepsDone, outcome.ViewerRecords, _session.Dropped, outcome.BadEvents);
                return outcome;
            }
        }
    }
}
