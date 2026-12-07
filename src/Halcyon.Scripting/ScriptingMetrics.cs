using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading;
using Halcyon.Phlox.VM;
using LibreMetaverse;
using log4net;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The script engine's metrics (ADR 0038, docs/metrics.md, the <c>Halcyon.Scripting</c> meter): how long compiling a script takes and
    /// whether it worked, and how many errors the engine and the LSL API tell script owners about. Nothing per script: no script, item or
    /// owner is an attribute. The one thing counted per region is the time the region's scripts have run (<see cref="ScriptTime"/>): a script's
    /// time is the time of the region its object is in (handoff brief 109), so the engine of a region keeps one <see cref="RegionScriptTime"/>
    /// total and the observable counter reads them.
    /// </summary>
    public static class ScriptingMetrics
    {
        public const string MeterName = "Halcyon.Scripting";

        private static readonly ILog m_log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);
        private static int s_complainedCompile;
        private static int s_complainedErrors;

        private static readonly Meter Meter = new Meter(MeterName, typeof(ScriptingMetrics).Assembly.GetName().Version?.ToString());

        private static readonly TagList Success = new TagList { { "halcyon.outcome", "success" } };
        private static readonly TagList Failure = new TagList { { "halcyon.outcome", "failure" } };

        /// <summary>Seconds, from 1 ms to 10 s: most scripts compile in a few milliseconds, a big one in seconds.</summary>
        public static readonly Histogram<double> CompileDuration = Meter.CreateHistogram<double>(
            "halcyon.script.compile.duration", "s", "How long compiling a script took, by outcome", null,
            new InstrumentAdvice<double> { HistogramBucketBoundaries = new double[] { 0.001, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10 } });

        public static readonly Counter<long> RuntimeErrors = Meter.CreateCounter<long>(
            "halcyon.script.runtime_errors", "{error}", "Errors reported to script owners while scripts run");

        /// <summary>The time the scripts of each running region have run, by region ID (a process hosts a handful).</summary>
        private static readonly ConcurrentDictionary<UUID, RegionScriptTime> Live = new ConcurrentDictionary<UUID, RegionScriptTime>();

        /// <summary>
        /// Seconds the region's scripts have run, since the region started: the sum of their time slices. Read from a total the engine adds to
        /// with one <c>Interlocked.Add</c> a slice (AGENTS.md rule 14: never an <c>Add</c> of the instrument per slice), and from nothing else.
        /// </summary>
        public static readonly ObservableCounter<double> ScriptTime = Meter.CreateObservableCounter<double>(
            "halcyon.script.execution.time", ObserveScriptTime, "s", "Seconds the region's scripts have run, since the region started");

        private static IEnumerable<Measurement<double>> ObserveScriptTime()
        {
            try
            {
                List<Measurement<double>> measurements = new List<Measurement<double>>(Live.Count);
                foreach (RegionScriptTime region in Live.Values)
                    measurements.Add(new Measurement<double>(region.Seconds, region.Tags));
                return measurements;
            }
            catch (Exception e)
            {
                if (Interlocked.Exchange(ref s_complainedErrors, 1) == 0)
                    m_log.DebugFormat("[METRICS]: Reading the script time failed ({0}).", e.GetType().Name);
                return Array.Empty<Measurement<double>>();
            }
        }

        /// <summary>Seconds the scripts of the region with this ID have run since it started: the total the metric publishes, for <c>llGetSimStats</c>. 0 for a region whose engine has not registered one.</summary>
        internal static double ScriptSeconds(UUID regionId)
        {
            return Live.TryGetValue(regionId, out RegionScriptTime total) ? total.Seconds : 0.0;
        }

        /// <summary>Starts a region's total being observed: called when the region's script engine starts. A region restarted under the same ID replaces its old entry.</summary>
        internal static void Register(RegionScriptTime total)
        {
            Live[total.RegionId] = total;
        }

        /// <summary>Stops a region's series: called when the engine closes. Only the entry that was registered is removed, not a restarted region's new one.</summary>
        internal static void Unregister(RegionScriptTime total)
        {
            Live.TryRemove(new KeyValuePair<UUID, RegionScriptTime>(total.RegionId, total));
        }

        /// <summary>
        /// Runs a compilation and records how long it took and whether it produced a script (null is a failure, and so is an exception,
        /// which goes on to the caller). Returns what the compilation returned.
        /// </summary>
        public static CompiledScript TimeCompile(Func<CompiledScript> compile)
        {
            long started = Stopwatch.GetTimestamp();
            CompiledScript compiled = null;
            try
            {
                compiled = compile();
                return compiled;
            }
            finally
            {
                // In a finally, so a metrics fault must not replace the compiler's own exception or result.
                try
                {
                    CompileDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, compiled != null ? Success : Failure);
                }
                catch (Exception e)
                {
                    if (System.Threading.Interlocked.Exchange(ref s_complainedCompile, 1) == 0)
                        m_log.DebugFormat("[METRICS]: Recording a script compile failed ({0}).", e.GetType().Name);
                }
            }
        }

        /// <summary>Counts an error reported to a script owner. Never throws (see <see cref="TimeCompile"/>).</summary>
        public static void RuntimeError()
        {
            try
            {
                RuntimeErrors.Add(1);
            }
            catch (Exception e)
            {
                if (System.Threading.Interlocked.Exchange(ref s_complainedErrors, 1) == 0)
                    m_log.DebugFormat("[METRICS]: Counting a script error failed ({0}).", e.GetType().Name);
            }
        }
    }

    /// <summary>
    /// The time one region's scripts have run: the engine adds the length of each time slice (Stopwatch ticks) as it ends, from its one thread, and the
    /// metrics thread reads the total. The tags are made once and are the region's only (ID and name).
    /// </summary>
    internal sealed class RegionScriptTime
    {
        public readonly UUID RegionId;
        public readonly TagList Tags;
        private long _ticks;

        public RegionScriptTime(UUID regionId, string regionName)
        {
            RegionId = regionId;
            Tags = new TagList { { "halcyon.region.id", regionId.ToString() }, { "halcyon.region.name", regionName } };
        }

        public void Add(long stopwatchTicks)
        {
            Interlocked.Add(ref _ticks, stopwatchTicks);
        }

        public double Seconds
        {
            get { return Interlocked.Read(ref _ticks) / (double)Stopwatch.Frequency; }
        }
    }
}
