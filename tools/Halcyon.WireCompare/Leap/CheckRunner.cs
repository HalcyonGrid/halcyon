using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>The waits and bounds of a check run. The defaults are the brief's; only the tests change them.</summary>
    internal sealed class CheckTimings
    {
        public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(100);

        public TimeSpan ReadyWait { get; init; } = TimeSpan.FromSeconds(20);

        public TimeSpan NoReadyDelay { get; init; } = TimeSpan.FromSeconds(3);

        public TimeSpan RezRetryInterval { get; init; } = TimeSpan.FromSeconds(1);

        public TimeSpan ObjectsLoadingInterval { get; init; } = TimeSpan.FromSeconds(3);

        public TimeSpan RezRetryLimit { get; init; } = TimeSpan.FromSeconds(20);

        public TimeSpan PutBusyInterval { get; init; } = TimeSpan.FromMilliseconds(500);

        public TimeSpan PutBusyLimit { get; init; } = TimeSpan.FromSeconds(30);

        /// <summary>The patch refuses a put within a second of the last one (any object): consecutive puts are spaced by this much on the driver's side so that it rarely happens.</summary>
        public TimeSpan PutSpacing { get; init; } = TimeSpan.FromMilliseconds(1100);

        /// <summary>A put answered <c>too soon</c> is not a refusal (nothing popped in the viewer): it waits this long and sends the same put again, for at most <see cref="PutTooSoonTries"/> sends or <see cref="PutTooSoonLimit"/>.</summary>
        public TimeSpan PutTooSoonInterval { get; init; } = TimeSpan.FromMilliseconds(1200);

        public int PutTooSoonTries { get; init; } = 10;

        public TimeSpan PutTooSoonLimit { get; init; } = TimeSpan.FromSeconds(20);

        public TimeSpan TouchRetryInterval { get; init; } = TimeSpan.FromSeconds(1);

        public TimeSpan TouchRetryLimit { get; init; } = TimeSpan.FromSeconds(20);

        /// <summary>A touch goes out over unreliable UDP and its <c>ok</c> is not delivery: when no line of the object follows it in this time, a harness's touch (never a probe's) is sent once more.</summary>
        public TimeSpan TouchResultWait { get; init; } = TimeSpan.FromSeconds(10);

        public TimeSpan CapabilityWait { get; init; } = TimeSpan.FromSeconds(15);

        public TimeSpan CapabilityPoll { get; init; } = TimeSpan.FromSeconds(1);

        public TimeSpan CleanupLimit { get; init; } = TimeSpan.FromSeconds(10);

        /// <summary>How long the patch's sweep for an object it never saw is waited for after a rez that timed out, and how often it is asked.</summary>
        public TimeSpan StrayWait { get; init; } = TimeSpan.FromSeconds(120);

        public TimeSpan StrayPoll { get; init; } = TimeSpan.FromSeconds(2);

        public int MaxChatLines { get; init; } = 20_000;

        public long MaxChatBytes { get; init; } = 25_000_000;
    }


    internal sealed class CheckRunnerOptions
    {
        /// <summary>The driver's private results directory: the chat files and the check log go here.</summary>
        public string Directory { get; init; }

        /// <summary>The grid label the run is for (the viewer's own, checked by the driver).</summary>
        public string Grid { get; init; }

        public string Viewer { get; init; } = "unknown";

        public bool Attended { get; init; } = true;

        public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = (t, c) => Task.Delay(t, c);

        public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

        /// <summary>A notice for the owner: the driver's own fixed words.</summary>
        public Func<string, CancellationToken, Task> Notice { get; init; } = (t, c) => Task.CompletedTask;

        /// <summary>False when the viewer is no longer where the run was for (the driver looks at the grid every ten seconds): the run ends as <c>refused</c> and cleans up.</summary>
        public Func<bool> GridIsRight { get; init; } = () => true;

        public CheckTimings Timings { get; init; } = new CheckTimings();

        /// <summary>Makes the chat file of a run (the results directory and a plain name): the private, new-file-only writer of <see cref="ResultFiles"/>. Only the tests change it, to give a run a file that cannot be written.</summary>
        public Func<string, string, TextWriter> CreateChatWriter { get; init; } = ResultFiles.CreateWriter;

        /// <summary>Run only the check of this id (<c>/wire check &lt;id&gt;</c>); null runs them all.</summary>
        public string OnlyId { get; init; }
    }

    /// <summary>How one run of one check ended, as the check log says it.</summary>
    internal sealed class CheckRunRecord
    {
        public string Id { get; init; }

        public string Suffix { get; init; }

        public string Outcome { get; init; }

        public int Lines { get; init; }

        public int Debug { get; init; }

        public int Dropped { get; init; }

        public int Puts { get; init; }

        public int Created { get; init; }

        public bool? Compiled { get; init; }

        public int CompileErrors { get; init; }

        public int Seconds { get; init; }

        public bool Deleted { get; init; }

        /// <summary>The code of the closed set of the error that ended the run, when one did (never the viewer's words); null otherwise.</summary>
        public string Code { get; init; }

        /// <summary>The label of an object still in the world (a removal that deleted nothing); null when none is.</summary>
        public string LeftInWorld { get; init; }
    }

    internal sealed class CheckRunResult
    {
        /// <summary><c>complete</c>, or the first outcome of a run that was not.</summary>
        public string Outcome { get; init; }

        public IReadOnlyList<CheckRunRecord> Runs { get; init; }

        /// <summary>Runs the bundle had that were not started (a stop, a refusal, a capability that is missing).</summary>
        public int NotRun { get; init; }
    }


    /// <summary>
    /// The runner of one bundle (brief 66 stage 2): for each run of each check, in order, it rezzes the check's object, turns the harness chat on, puts the notecards and the script into it, waits for the script's ready line, touches it
    /// and collects the object's own lines until the end line, then turns the chat off and deletes the object. **It acts only on the object it rezzed** (the handle the viewer gave it; a line of any other handle is ignored), **says nothing
    /// into chat**, writes **only** the chat file (the lines of that one object that are <c>^[A-Z]\|</c> lines, and its debug lines as <c>D|</c> and percent-encoded text, nothing else) and the check log (counts, codes and labels), and
    /// never repeats the viewer's words anywhere. Every wait is bounded, and a refused upload is never retried (each one pops an alert in the owner's viewer): the second in a row stops the bundle.
    /// </summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal sealed class CheckRunner
    {
        /// <summary>The empty notecards a plain kit holds for Plan B: <c>cases-00</c> to <c>cases-03</c>.</summary>
        private const int PlainKitNotecards = 4;

        private readonly ViewerApi _api;
        private readonly CheckRunnerOptions _options;
        private readonly CheckTimings _t;
        private ChannelReader<LlsdMap> _lines;
        private string _pump;
        private int _maxHandle;
        private int _consecutiveRefused;
        private DateTime? _lastPutSent;

        public CheckRunner(ViewerApi api, CheckRunnerOptions options)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _t = options.Timings;
        }

        private sealed class RunState
        {
            public int Handle;
            public bool InFlightRez;
            public int Lines;
            public int Debug;
            public int Dropped;
            public int Puts;
            public int Created;
            public bool? Compiled;
            public int CompileErrors;
            public bool Ready;
            public bool Ended;
            public bool LogLimit;
            public int OwnerLinesSinceTouch;
            public DateTime LastLine;
            public long Bytes;
            public TextWriter Chat;
            public string Code;
        }

        private readonly struct Planned
        {
            public Planned(BundleCheck check, BundleRun run)
            {
                Check = check;
                Run = run;
            }

            public BundleCheck Check { get; }

            public BundleRun Run { get; }

            public string Id => Check.Id + Run.Suffix;
        }

        public async Task<CheckRunResult> RunAsync(CheckBundle bundle, CancellationToken stop)
        {
            ArgumentNullException.ThrowIfNull(bundle);
            _run = bundle.Run;
            List<Planned> plan = new List<Planned>();
            foreach (BundleCheck check in bundle.Checks)
            {
                if (_options.OnlyId != null && check.Id != _options.OnlyId)
                    continue;
                foreach (BundleRun run in check.Runs)
                    plan.Add(new Planned(check, run));
            }

            // The attended-only rule again, inside the runner, whoever called it: an unattended run is for a grid of the Halcyon family and never for one that reads as Second Life, and nothing is sent or written before this.
            if (!_options.Attended && (GridGuard.IsSecondLife(_options.Grid) || !GridGuard.IsHalcyonLabel(_options.Grid)))
                return new CheckRunResult { Outcome = "refused", Runs = Array.Empty<CheckRunRecord>(), NotRun = plan.Count };

            TextWriter logText;
            try
            {
                logText = ResultFiles.CreateWriter(_options.Directory, bundle.Run + ".check.jsonl");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PrivatePathException)
            {
                // A check log that is there means this bundle has run, and a directory that cannot be written has no place for a result: either way nothing is rezzed.
                return new CheckRunResult { Outcome = "refused", Runs = Array.Empty<CheckRunRecord>(), NotRun = plan.Count };
            }

            using (logText)
            using (CheckLogWriter log = new CheckLogWriter(logText, bundle.Run, _options.Grid, _options.Viewer, _options.Attended))
            {
                List<CheckRunRecord> records = new List<CheckRunRecord>();
                string bundleOutcome = await RunPlanAsync(bundle, plan, records, log, stop).ConfigureAwait(false);
                string first = records.Select(r => r.Outcome).FirstOrDefault(o => o != "complete");
                string outcome = bundleOutcome ?? first ?? "complete";
                log.Outcome(outcome);
                return new CheckRunResult { Outcome = outcome, Runs = records, NotRun = plan.Count - records.Count };
            }
        }

        /// <summary>Runs the plan; returns the outcome that ended the whole bundle before its runs did (a refusal, a missing capability, a stop), or null.</summary>
        private async Task<string> RunPlanAsync(CheckBundle bundle, List<Planned> plan, List<CheckRunRecord> records, CheckLogWriter log, CancellationToken stop)
        {
            if (stop.IsCancellationRequested)
                return "stopped";
            bool? createItem;
            try
            {
                (string refused, bool? create) = await PreflightAsync(stop).ConfigureAwait(false);
                if (refused != null)
                    return refused;
                createItem = create;
            }
            catch (OperationCanceledException)
            {
                return "stopped";
            }
            catch (Exception e) when (e is LeapClosedException or LeapProtocolException or LeapTimeoutException)
            {
                return "fault";
            }

            for (int i = 0; i < plan.Count; i++)
            {
                (CheckRunRecord record, bool stopBundle) = await RunOneAsync(plan[i], i + 1, plan.Count, createItem == true, stop).ConfigureAwait(false);
                records.Add(record);
                string reason = CheckLogSchema.OutcomesWithReason.Contains(record.Outcome) && record.Code != null && HarnessCodes.All.Contains(record.Code) ? record.Code : null;
                log.Check(record.Id, record.Suffix, record.Outcome, record.Lines, record.Debug, record.Dropped, record.Puts, record.Created, record.Compiled, record.CompileErrors, record.Seconds, record.Deleted, reason);
                if (stopBundle)
                    break;
            }

            return null;
        }

        /// <summary>
        /// Before anything is rezzed: the viewer is in the world, every harness object the patch calls an orphan is asked to go, and the region's capabilities are known (waited for a bounded time while the patch has not learned them).
        /// Returns the outcome that ends the bundle, or null, and whether the region's capability that makes an item in an object's contents is offered.
        /// </summary>
        private async Task<(string outcome, bool? createItem)> PreflightAsync(CancellationToken stop)
        {
            _pump = await _api.NewPumpAsync("halcyon-wire.check", stop).ConfigureAwait(false);
            _lines = _api.Session.Subscribe(_pump, 4096);
            DateTime started = _options.UtcNow();
            HarnessStatus status;
            while (true)
            {
                HarnessReply reply = await _api.HarnessStatusAsync(stop).ConfigureAwait(false);
                if (!reply.Ok)
                    return (reply.Code == "not-in-world" ? "refused" : "fault", null);
                status = reply.Status;
                if (!status.InWorld)
                    return ("refused", null);
                foreach (HarnessObjectState o in status.Objects)
                    _maxHandle = Math.Max(_maxHandle, o.Object);
                if (status.ScriptTask != null && status.NotecardTask != null && status.CreateItem != null)
                    break;
                if (_options.UtcNow() - started >= _t.CapabilityWait)
                    break;
                await _options.Delay(_t.CapabilityPoll, stop).ConfigureAwait(false);
            }

            if (status.ScriptTask != true || status.NotecardTask != true)
                return ("no-capability", null);
            if (status.CreateItem == null)
                return ("no-capability", null);
            return (null, status.CreateItem);
        }

        /// <summary>
        /// A rez that ended with no handle (it timed out before the object was seen, or the owner stopped it) may have left an object standing: the driver never asks to remove anything it has no handle for. After a timeout it reads the
        /// patch's own sweep (<c>sweeping</c>, <c>stray</c>) for up to two minutes, and then in every case tells the owner, in fixed words, to look for it.
        /// </summary>
        private async Task SayStrayAsync(bool wait)
        {
            if (wait)
            {
                DateTime start = _options.UtcNow();
                try
                {
                    while (!_api.Session.Ended && _options.UtcNow() - start < _t.StrayWait)
                    {
                        using CancellationTokenSource limit = new CancellationTokenSource(_t.CleanupLimit);
                        HarnessReply status = await _api.HarnessStatusAsync(limit.Token).ConfigureAwait(false);
                        if (status.Ok && !status.Status.Sweeping)
                            break;
                        await _options.Delay(_t.StrayPoll, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or LeapClosedException or LeapProtocolException or LeapTimeoutException)
                {
                }
            }

            await NoticeAsync("lsl-check: a stray object named Object may stand near you; look for it and delete it by hand").ConfigureAwait(false);
        }

        private static bool IsKit(BundleCheck check, BundleRun run)
        {
            return check.Object.Kind == "kit" || run.Item != null;
        }

        private async Task<(CheckRunRecord record, bool stopBundle)> RunOneAsync(Planned p, int index, int total, bool createItem, CancellationToken stop)
        {
            BundleCheck check = p.Check;
            BundleRun run = p.Run;
            DateTime runStart = _options.UtcNow();
            string kitItem = IsKit(check, run) ? run.Item ?? check.Object.Item : null;
            bool planB = false;
            if (kitItem == null && !createItem)
            {
                if (check.PlanBKit == null || check.Notecards.Any(n => PlainKitIndex(n.Name) >= PlainKitNotecards))
                    return (Record(p, "no-capability", new RunState { Code = "no-capability" }, runStart, false, null), false);
                kitItem = check.PlanBKit;
                planB = true;
            }

            RunState s = new RunState { LastLine = runStart };
            try
            {
                s.Chat = _options.CreateChatWriter(_options.Directory, ChatFileName(p));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PrivatePathException)
            {
                return (Record(p, "refused", s, runStart, false, null), false);
            }

            string outcome;
            bool deleted = false;
            bool stopBundle = false;
            try
            {
                outcome = await DriveAsync(p, index, total, kitItem, planB, s, runStart, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                outcome = "stopped";
            }
            catch (Exception e) when (e is LeapClosedException or LeapProtocolException or LeapTimeoutException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                // A chat file that cannot be written (a full disk) ends this run as a fault and the bundle with it; the clean-up below still runs, so the object is removed by its handle and a stray one is said.
                outcome = "fault";
                stopBundle = e is not ArgumentException;
            }

            (deleted, int patchDropped) = await CleanUpAsync(s).ConfigureAwait(false);
            s.Dropped += patchDropped;
            try
            {
                s.Chat.Dispose();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The last buffered bytes could not be written either: the run is already over, and the chat file is what it is.
                if (outcome == "complete")
                    outcome = "fault";
                stopBundle = true;
            }

            if (outcome == "complete" && s.Dropped > 0)
                outcome = "incomplete";
            if (_api.Session.Ended)
                stopBundle = true;
            if (outcome is "stopped" or "refused" || s.Code is "not-in-world" or "no-leap-child" or "rez-limit" or "rlva" or "region-changed")
                stopBundle = true;
            if (outcome == "fault" && s.Code == "refused" && _consecutiveRefused >= 2)
                stopBundle = true;
            string left = deleted || s.Handle == 0 ? null : p.Check.Object.Label;
            CheckRunRecord record = Record(p, outcome, s, runStart, deleted, left);
            await NoticeAsync("lsl-check " + index.ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture) + ": " + p.Id + ": " + outcome).ConfigureAwait(false);
            if (left != null)
                await NoticeAsync("lsl-check: delete halcyon-check " + left + " from the world by hand").ConfigureAwait(false);
            return (record, stopBundle);
        }

        private string ChatFileName(Planned p)
        {
            return _run + "-" + p.Id + ".chat.txt";
        }

        private string _run = string.Empty;

        private static int PlainKitIndex(string name)
        {
            if (name.Length == 8 && name.StartsWith("cases-", StringComparison.Ordinal) && int.TryParse(name.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out int n))
                return n;
            return -1;
        }

        private CheckRunRecord Record(Planned p, string outcome, RunState s, DateTime runStart, bool deleted, string left)
        {
            return new CheckRunRecord
            {
                Id = p.Check.Id,
                Suffix = p.Run.Suffix,
                Outcome = outcome,
                Lines = s.Lines,
                Debug = s.Debug,
                Dropped = s.Dropped,
                Puts = s.Puts,
                Created = s.Created,
                Compiled = s.Compiled,
                CompileErrors = s.CompileErrors,
                Seconds = (int)Math.Max(0, (_options.UtcNow() - runStart).TotalSeconds),
                Deleted = deleted,
                Code = s.Code,
                LeftInWorld = left,
            };
        }

        private async Task NoticeAsync(string text)
        {
            try
            {
                using CancellationTokenSource limit = new CancellationTokenSource(_t.CleanupLimit);
                await _options.Notice(text, limit.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or LeapClosedException or LeapProtocolException or LeapTimeoutException)
            {
            }
        }

        private async Task<string> DriveAsync(Planned p, int index, int total, string kitItem, bool planB, RunState s, DateTime runStart, CancellationToken stop)
        {
            BundleCheck check = p.Check;
            BundleRun run = p.Run;
            await NoticeAsync("lsl-check " + index.ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture) + ": " + p.Id + ": rezzing").ConfigureAwait(false);

            // 1. The object.
            string failed = await RezAsync(check, kitItem, s, stop).ConfigureAwait(false);
            if (failed != null)
                return failed;

            // 2. Hear the object, before anything is put into it: the compiler's lines and the script's first words.
            HarnessReply on = await _api.HarnessChatAsync(true, _pump, true, stop).ConfigureAwait(false);
            if (!on.Ok)
            {
                s.Code = on.Code;
                return "fault";
            }

            // 3. The notecards, then the script.
            foreach ((string name, string description, string text) in NotecardsToPut(check, planB))
            {
                string put = await PutAsync(s, "notecard", name, text, description, true, stop).ConfigureAwait(false);
                if (put != null)
                    return put;
            }

            if (run.PutScript)
            {
                string put = await PutAsync(s, "script", check.Script.Name, check.Script.Text, null, true, stop).ConfigureAwait(false);
                if (put != null)
                    return put;
            }

            // 4. The script's ready line, then the touch.
            string ready = run.Ready ?? check.Ready;
            if (ready.Length == 0)
            {
                string waited = await WaitAsync(_t.NoReadyDelay, check, s, stop).ConfigureAwait(false);
                if (waited != null)
                    return waited;
            }
            else
            {
                DateTime waitStart = _options.UtcNow();
                while (true)
                {
                    string state = Poll(check, s, ready);
                    if (state != null)
                        return state;
                    if (s.Ready)
                        break;
                    if (_options.UtcNow() - waitStart >= _t.ReadyWait)
                        return "no-start";
                    await _options.Delay(_t.Poll, stop).ConfigureAwait(false);
                }
            }

            string touched = await TouchAsync(s, stop).ConfigureAwait(false);
            if (touched != null)
                return touched;

            // 5. The lines, until the end line, a bound or the owner's stop.
            DateTime touchedAt = _options.UtcNow();
            s.LastLine = touchedAt;
            // Only a harness (its ready line H| and its end line E|) is ever touched again. A probe is touched once: the unicode probe's public-chat lines are its owner's second touch, and a probe that is merely slow must not be run twice.
            bool retried = check.Ready != "H|" || check.End != "E|";
            while (true)
            {
                string state = Poll(check, s, ready);
                if (s.Ended)
                    return "complete";
                if (state != null)
                    return state;
                DateTime now = _options.UtcNow();
                if (now - runStart >= TimeSpan.FromSeconds(check.Seconds))
                    return "timeout";
                if (now - s.LastLine >= TimeSpan.FromSeconds(check.StallSeconds))
                    return "stalled";
                if (!retried && s.OwnerLinesSinceTouch == 0 && now - touchedAt >= _t.TouchResultWait)
                {
                    // ObjectGrab goes out over unreliable UDP and the patch's ok says only that it was sent: a harness's touch nobody answered is sent once more, and never a third time.
                    retried = true;
                    string again = await TouchAsync(s, stop).ConfigureAwait(false);
                    if (again != null)
                        return again;
                }

                await _options.Delay(_t.Poll, stop).ConfigureAwait(false);
            }
        }

        private IEnumerable<(string name, string description, string text)> NotecardsToPut(BundleCheck check, bool planB)
        {
            if (!planB)
            {
                foreach (BundleNotecard n in check.Notecards)
                    yield return (n.Name, n.Description.Length == 0 ? null : n.Description, n.Text);
                yield break;
            }

            // Plan B: the plain kit holds cases-00 to cases-03; every one is put (an unused one with no text) so that no old case runs, the core reading every notecard whose name starts with cases.
            for (int i = 0; i < PlainKitNotecards; i++)
            {
                string name = "cases-" + i.ToString("00", CultureInfo.InvariantCulture);
                BundleNotecard own = check.Notecards.FirstOrDefault(n => n.Name == name);
                yield return (name, null, own?.Text ?? string.Empty);
            }

            foreach (BundleNotecard n in check.Notecards.Where(n => PlainKitIndex(n.Name) < 0))
                yield return (n.Name, null, n.Text);
        }

        /// <summary>The rez, retried while the patch says to wait. Returns the outcome that ends the run, or null with the handle in <paramref name="s"/>.</summary>
        private async Task<string> RezAsync(BundleCheck check, string kitItem, RunState s, CancellationToken stop)
        {
            DateTime start = _options.UtcNow();
            while (true)
            {
                s.InFlightRez = true;
                HarnessReply reply;
                try
                {
                    reply = kitItem != null
                        ? await _api.HarnessRezAsync(check.Object.Label, "kit", null, kitItem, 2, 0, stop).ConfigureAwait(false)
                        : await _api.HarnessRezAsync(check.Object.Label, "box", check.Object.Size, null, 2, 0, stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    s.InFlightRez = true;
                    throw;
                }

                if (reply.Ok && reply.Object > 0)
                {
                    s.InFlightRez = false;
                    s.Handle = reply.Object;
                    s.Code = null;
                    _maxHandle = Math.Max(_maxHandle, s.Handle);
                    return null;
                }

                s.Code = reply.Ok ? "other" : reply.Code;
                if (reply.Object > 0)
                {
                    // A rez that timed out with its object: the object is there and is removed with the rest.
                    s.InFlightRez = false;
                    s.Handle = reply.Object;
                    _maxHandle = Math.Max(_maxHandle, s.Handle);
                    return "rez-failed";
                }

                TimeSpan wait = reply.Code switch
                {
                    "too-soon" or "kit-loading" or "busy" => _t.RezRetryInterval,
                    "objects-loading" => _t.ObjectsLoadingInterval,
                    _ => TimeSpan.Zero,
                };
                if (wait == TimeSpan.Zero || _options.UtcNow() + wait - start > _t.RezRetryLimit)
                {
                    s.InFlightRez = reply.Code == "timed-out";
                    return "rez-failed";
                }

                await _options.Delay(wait, stop).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// One put, retried while the object is busy and when the patch says <c>too soon</c> (its one-second rule between puts; that is a wait, not a refusal, and never counts toward the stop after two refused puts). A refused upload is never retried.
        /// Consecutive puts are spaced by <see cref="CheckTimings.PutSpacing"/>. Returns the outcome that ends the run, or null.
        /// </summary>
        private async Task<string> PutAsync(RunState s, string type, string name, string text, string description, bool running, CancellationToken stop)
        {
            DateTime start = _options.UtcNow();
            int tooSoon = 0;
            while (true)
            {
                if (_lastPutSent != null)
                {
                    TimeSpan wait = _t.PutSpacing - (_options.UtcNow() - _lastPutSent.Value);
                    if (wait > TimeSpan.Zero)
                        await _options.Delay(wait, stop).ConfigureAwait(false);
                }

                _lastPutSent = _options.UtcNow();
                HarnessReply reply = await _api.HarnessPutAsync(s.Handle, type, name, text, description, running, stop).ConfigureAwait(false);
                if (reply.Ok)
                {
                    _consecutiveRefused = 0;
                    s.Code = null;
                    s.Puts++;
                    if (reply.Created)
                        s.Created++;
                    if (type == "script")
                    {
                        s.Compiled = reply.Compiled;
                        s.CompileErrors = reply.CompileErrors;
                        if (reply.Compiled == false)
                            return "uncompiled";
                    }

                    return null;
                }

                s.Code = reply.Code;
                if (reply.Code == "too-soon")
                {
                    tooSoon++;
                    if (tooSoon >= _t.PutTooSoonTries || _options.UtcNow() + _t.PutTooSoonInterval - start > _t.PutTooSoonLimit)
                        return "fault";
                    await _options.Delay(_t.PutTooSoonInterval, stop).ConfigureAwait(false);
                    continue;
                }

                if (reply.Code is "busy" or "not-ready")
                {
                    if (_options.UtcNow() + _t.PutBusyInterval - start > _t.PutBusyLimit)
                        return "fault";
                    await _options.Delay(_t.PutBusyInterval, stop).ConfigureAwait(false);
                    continue;
                }

                if (reply.Code == "no-capability")
                    return "no-capability";
                if (reply.Code == "refused")
                    _consecutiveRefused++;
                return "fault";
            }
        }

        private async Task<string> TouchAsync(RunState s, CancellationToken stop)
        {
            DateTime start = _options.UtcNow();
            while (true)
            {
                HarnessReply reply = await _api.HarnessTouchAsync(s.Handle, stop).ConfigureAwait(false);
                if (reply.Ok)
                {
                    s.OwnerLinesSinceTouch = 0;
                    s.Code = null;
                    return null;
                }

                s.Code = reply.Code;
                if (reply.Code is "too-soon" or "busy")
                {
                    if (_options.UtcNow() + _t.TouchRetryInterval - start > _t.TouchRetryLimit)
                        return "fault";
                    await _options.Delay(_t.TouchRetryInterval, stop).ConfigureAwait(false);
                    continue;
                }

                return "fault";
            }
        }

        /// <summary>Waits a time, taking in the lines that come; returns an outcome if one ends the run meanwhile.</summary>
        private async Task<string> WaitAsync(TimeSpan wait, BundleCheck check, RunState s, CancellationToken stop)
        {
            DateTime start = _options.UtcNow();
            while (_options.UtcNow() - start < wait)
            {
                string state = Poll(check, s, null);
                if (state != null)
                    return state;
                await _options.Delay(_t.Poll, stop).ConfigureAwait(false);
            }

            return Poll(check, s, null);
        }

        /// <summary>
        /// Takes in what has come and says whether anything ends the run: the grid is not the right one, the session ended, or the chat file is at its bound. A line is kept only when it is one of the rezzed object's: its owner
        /// lines of a capital and a bar with no control character (the file never holds anything else) and its debug lines.
        /// </summary>
        private string Poll(BundleCheck check, RunState s, string ready)
        {
            while (_lines.TryRead(out LlsdMap e))
            {
                HarnessLine line = ViewerApi.ParseChatEvent(e);
                if (line == null)
                {
                    s.Dropped++;
                    continue;
                }

                if (line.Object != s.Handle)
                    continue;
                s.LastLine = _options.UtcNow();
                if (!Accept(check, s, line, ready))
                    break;
            }

            if (s.LogLimit)
                return "log-limit";
            if (!_options.GridIsRight())
                return "refused";
            if (_api.Session.Ended)
                return "fault";
            return null;
        }

        private bool Accept(BundleCheck check, RunState s, HarnessLine line, string ready)
        {
            string text;
            if (line.Debug)
            {
                text = "D|" + Uri.EscapeDataString(line.Text);
            }
            else
            {
                if (!IsOwnerLine(line.Text))
                {
                    s.Dropped++;
                    return true;
                }

                text = line.Text;
            }

            long bytes = Encoding.UTF8.GetByteCount(text) + 1;
            if (s.Lines + s.Debug >= _t.MaxChatLines || s.Bytes + bytes > _t.MaxChatBytes)
            {
                s.LogLimit = true;
                return false;
            }

            s.Chat.Write(text);
            s.Chat.Write('\n');
            s.Chat.Flush();
            s.Bytes += bytes;
            if (line.Debug)
            {
                s.Debug++;
                return true;
            }

            s.Lines++;
            s.OwnerLinesSinceTouch++;
            if (!string.IsNullOrEmpty(ready) && text.StartsWith(ready, StringComparison.Ordinal))
                s.Ready = true;
            if (text.StartsWith(check.End, StringComparison.Ordinal))
                s.Ended = true;
            return true;
        }

        /// <summary>An owner line the chat file may hold: a capital letter and a bar to start with, and no control character.</summary>
        private static bool IsOwnerLine(string text)
        {
            if (text.Length < 2 || text[0] < 'A' || text[0] > 'Z' || text[1] != '|')
                return false;
            foreach (char c in text)
            {
                if (c < 0x20 || (c >= 0x7F && c < 0xA0))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Whatever ended the run: the dropped count is read, the chat is turned off and the object is deleted, with limits of their own that the owner's stop does not cancel. An object that is still being rezzed when the run
        /// ends (a stop, a timeout) is looked for by its handle, which is higher than any the run knew. Returns whether the object was deleted and how many lines the patch dropped.
        /// </summary>
        private async Task<(bool deleted, int dropped)> CleanUpAsync(RunState s)
        {
            bool deleted = false;
            int dropped = 0;
            if (_api.Session.Ended)
                return (false, 0);
            using CancellationTokenSource limit = new CancellationTokenSource(_t.CleanupLimit);
            try
            {
                HarnessReply status = await _api.HarnessStatusAsync(limit.Token).ConfigureAwait(false);
                if (status.Ok)
                {
                    dropped = status.Status.Dropped;
                }

                await _api.HarnessChatAsync(false, null, true, limit.Token).ConfigureAwait(false);
                if (s.Handle != 0)
                {
                    HarnessReply removed = await _api.HarnessRemoveAsync(s.Handle, limit.Token).ConfigureAwait(false);
                    deleted = removed.Ok && removed.Deleted;
                }
            }
            catch (Exception e) when (e is OperationCanceledException or LeapClosedException or LeapProtocolException or LeapTimeoutException)
            {
            }

            if (s.InFlightRez && s.Handle == 0)
                await SayStrayAsync(s.Code == "timed-out").ConfigureAwait(false);
            return (deleted, dropped);
        }
    }
}
