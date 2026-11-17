using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Halcyon.Phlox.VM;
using log4net;

namespace InWorldz.Phlox.Engine
{
    /// <summary>
    /// The script engine's metrics (ADR 0038, docs/metrics.md, the <c>Halcyon.Scripting</c> meter): how long compiling a script takes and
    /// whether it worked, and how many errors the engine and the LSL API tell script owners about. Nothing per script: no script, item or
    /// owner is an attribute, and a script's run time is not recorded here (the active-script count and the script lines per second are
    /// the region's).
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
}
