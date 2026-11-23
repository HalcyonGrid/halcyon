using System;
using System.Collections.Generic;
using System.Threading;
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

        public TimeSpan TouchRetryInterval { get; init; } = TimeSpan.FromSeconds(1);

        public TimeSpan TouchRetryLimit { get; init; } = TimeSpan.FromSeconds(20);

        /// <summary>A touch goes out over unreliable UDP and its <c>ok</c> is not delivery: when no line of the object follows it in this time, it is sent once more.</summary>
        public TimeSpan TouchResultWait { get; init; } = TimeSpan.FromSeconds(10);

        public TimeSpan CapabilityWait { get; init; } = TimeSpan.FromSeconds(15);

        public TimeSpan CapabilityPoll { get; init; } = TimeSpan.FromSeconds(1);

        public TimeSpan CleanupLimit { get; init; } = TimeSpan.FromSeconds(10);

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

    internal sealed class CheckRunner
    {
        public CheckRunner(ViewerApi api, CheckRunnerOptions options)
        {
            _ = api;
            _ = options;
        }

        public Task<CheckRunResult> RunAsync(CheckBundle bundle, CancellationToken stop)
        {
            throw new NotImplementedException();
        }
    }
}
