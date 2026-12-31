using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using log4net;
using log4net.Config;
using Halcyon.Framework.Health;
using Halcyon.Framework.Metrics;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// The <c>Main</c> of a service: <c>return ServiceProgram.Run(args, definition);</c>. The order is the grid servers' (ADR 0028):
    /// <list type="number">
    /// <item><c>--health-check</c> first, before anything is loaded: the executable is its own container probe.</item>
    /// <item>log4net, then the configuration layers (<see cref="ServiceConfiguration"/>), then the service's settings.</item>
    /// <item>Each <see cref="ServiceSettings.Problems"/> sentence is logged as fatal and the exit code is <b>1</b>. So is a file that cannot be read.</item>
    /// <item>The service builds its routes, the host listens; if it cannot, the exit code is <b>2</b>; if anything else fails while starting
    /// (a hosted service the service added throws, the container cannot be built) it is <b>3</b>.</item>
    /// <item>SIGTERM or SIGINT: readiness turns 503 first, the service keeps answering for <c>shutdown_drain_seconds</c> (ADR 0032 point 6), the
    /// listeners stop, the exit code is <b>0</b>; <b>1</b> when the stop itself fails (ADR 0028 point 5).</item>
    /// <item>A thread that is not serving a request and throws is logged (the type, never the message) and the exit code is <b>4</b>.</item>
    /// </list>
    /// Every failure is a fatal log line and one of those codes, never a runtime abort (134) with the exception's message in a dump:
    /// <see cref="ServiceExitCodes"/> and docs/service-host.md.
    /// </summary>
    public static class ServiceProgram
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public static int Run<TSettings>(string[] args, ServiceDefinition<TSettings> definition) where TSettings : ServiceSettings
        {
            return Run(args, definition, new ServiceRunContext());
        }

        /// <summary>As above with the environment, logging set-up and crash handler a test replaces (<see cref="ServiceRunContext"/>): the service's own <c>Main</c> in process.</summary>
        public static int Run<TSettings>(string[] args, ServiceDefinition<TSettings> definition, ServiceRunContext context) where TSettings : ServiceSettings
        {
            // The executable is its own container health probe; nothing else may run first (ADR 0028).
            Halcyon.Framework.ConsoleText.UseUtf8();
            if (HealthCheckCommand.IsRequested(args))
                return HealthCheckCommand.Run(args);

            // Before a request is sent: the runtime would keep memory for each one.
            HttpClientMetrics.TurnOff();

            string tag = definition.LogTag;
            IDictionary environment = context.Environment ?? Environment.GetEnvironmentVariables();

            if (context.ConfigureLogging)
                ServiceLogging.Configure(LogManager.GetRepository(Assembly.GetEntryAssembly()), tag, Console.Error);
            m_log.InfoFormat("[{0}]: {1} {2} starting", tag, Assembly.GetEntryAssembly()?.GetName().Name, Halcyon.VersionInfo.BuildVersion);

            // Nothing before the service is built may throw out of Main: the runtime would abort (134) and its dump holds the exception's message,
            // and the message of a bad setting holds the setting (new Uri(...), a connection-string builder and Enum.Parse all quote the value).
            // So each call that runs a service's own or the configuration's code is guarded, and what is logged is the type and no more.
            ConfigSource config;
            try
            {
                config = ServiceConfiguration.Load(args, definition.Section, definition.CommandLineKeys, definition.ConfigFileName, tag, environment, definition.SecretKeys);
            }
            catch (Exception e)
            {
                m_log.FatalFormat("[{0}]: The configuration could not be read: {1}. Check the settings file, the HALCYON__{2}__ variables and the command line.", tag, e.GetType().Name, definition.Section.ToUpperInvariant());
                return ServiceExitCodes.BadConfiguration;
            }

            if (config == null)
                return ServiceExitCodes.BadConfiguration;

            TSettings settings;
            try
            {
                settings = definition.ReadSettings(config);
            }
            catch (Exception e)
            {
                m_log.FatalFormat("[{0}]: The settings could not be read: {1}. A value is not valid; the message is not logged because it quotes the value. "
                    + "Check the settings file, the HALCYON__{2}__ variables and the command line.", tag, e.GetType().Name, definition.Section.ToUpperInvariant());
                return ServiceExitCodes.BadConfiguration;
            }

            System.Collections.Generic.List<string> problems = new System.Collections.Generic.List<string>();
            bool checkFailed = false;
            try
            {
                foreach (string problem in settings.Problems())
                    problems.Add(problem);
            }
            catch (Exception e)
            {
                checkFailed = true;
                m_log.FatalFormat("[{0}]: The settings could not be checked: {1}. A value is not valid; the message is not logged because it quotes the value.", tag, e.GetType().Name);
            }

            // [Metrics] (ADR 0038): the same four keys in every process; a mistake in them stops start-up like any other setting.
            MetricsSettings metrics = MetricsSettings.FromConfig(config);
            problems.AddRange(metrics.Problems());

            if (problems.Count > 0 || checkFailed)
            {
                foreach (string problem in problems)
                    m_log.Fatal("[" + tag + "]: " + problem);
                return ServiceExitCodes.BadConfiguration;
            }

            // The schema gate (ADR 0047 point 8): before anything is built or listens, the databases the service opens are read once. Exit code 1, like every other reason the operator has to act:
            // a restart does not help, and it is not the 3 of a hosted service that failed to start.
            if (definition.SchemaTargets != null)
            {
                System.Collections.Generic.List<Halcyon.Data.SchemaTarget> targets;
                try
                {
                    targets = definition.SchemaTargets(settings).ToList();
                }
                catch (Exception e)
                {
                    m_log.FatalFormat("[{0}]: The databases the service opens could not be listed: {1}. A value is not valid; the message is not logged because it quotes the value.", tag, e.GetType().Name);
                    return ServiceExitCodes.BadConfiguration;
                }

                if (!Halcyon.Data.SchemaGate.Passes(tag, targets, Halcyon.VersionInfo.MajorInterfaceVersion, context.ReadSchema ?? Halcyon.Data.SchemaGate.Read))
                    return ServiceExitCodes.BadConfiguration;
            }

            // Exporting starts here and stops after the drain and the stop of the listeners, so the last values are sent.
            IDisposable export = MetricsExport.Start(metrics, definition.MetricsServiceName, Halcyon.VersionInfo.Version);
            try
            {
                using (context.HandleCrashes ? new CrashHandler(tag) : null)
                {
                    return Serve(definition, settings, tag);
                }
            }
            finally
            {
                MetricsExport.Stop(export);
            }
        }

        private static int Serve<TSettings>(ServiceDefinition<TSettings> definition, TSettings settings, string tag) where TSettings : ServiceSettings
        {
            ServiceApp app;
            try
            {
                app = CreateApp(definition, settings);
            }
            catch (ConfigException e)
            {
                m_log.FatalFormat("[{0}]: {1}", tag, e.Message);
                return ServiceExitCodes.BadConfiguration;
            }
            catch (CannotListenException e)
            {
                m_log.FatalFormat("[{0}]: Could not listen on {1}:{2}. {3}", tag, settings.ListenAddress, settings.Port, e.Message);
                return ServiceExitCodes.CannotListen;
            }
            catch (TokenExemptionException e)
            {
                // A mistake in the service's code, and its message names only the routes it declared (templates), never a request's path or a setting.
                m_log.FatalFormat("[{0}]: The service could not be built: {1}", tag, e.Message);
                return ServiceExitCodes.StartFailed;
            }
            catch (Exception e)
            {
                // Not the message: the service's own set-up may have put a connection string or a value into it.
                m_log.FatalFormat("[{0}]: The service could not be built: {1}.", tag, ExceptionText.Describe(e));
                return ServiceExitCodes.StartFailed;
            }

            bool abandoned = false;
            try
            {
                return Serve(app, settings, tag, ref abandoned);
            }
            finally
            {
                // A start that was told to stop and would not is still running on a thread of its own: releasing what it is in the middle of
                // using could block as long as it does. The process is about to end and takes it with it.
                if (!abandoned)
                {
                    try
                    {
                        app.Dispose();
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat("[{0}]: Releasing the service failed: {1}.", tag, ExceptionText.Describe(e));
                    }
                }
            }
        }

        private static int Serve(ServiceApp app, ServiceSettings settings, string tag, ref bool abandoned)
        {
            int signals = 0;
            TaskCompletionSource stopRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (CancellationTokenSource startCancelled = new CancellationTokenSource())
            using (ManualResetEventSlim stop = new ManualResetEventSlim(false))
            using (new ShutdownSignals(signal =>
            {
                // A second SIGTERM (a supervisor that sends one after another, an operator who presses Ctrl-C twice) neither starts the stop again
                // nor shortens it: the drain is the time a balancer needs to notice, and cutting it short sends it traffic for a stopped copy.
                // It is ignored, with a line that says so; SIGKILL is how to end a stop at once.
                if (Interlocked.Increment(ref signals) > 1)
                {
                    m_log.InfoFormat("[{0}]: {1} received, but the service is already stopping: ignored (the drain is not shortened; SIGKILL ends it at once)", tag, signal);
                    return;
                }

                m_log.InfoFormat("[{0}]: {1} received, stopping", tag, signal);
                app.Health.BeginShutdown();
                stop.Set();
                stopRequested.TrySetResult();
                try
                {
                    // A hosted service that is still starting (a store waiting for its server) is told so through the token it was given.
                    startCancelled.Cancel();
                }
                catch (Exception e)
                {
                    m_log.WarnFormat("[{0}]: Telling the start-up to stop failed: {1}.", tag, ExceptionText.Describe(e));
                }
            }))
            {
                // Started on a thread of its own so that a signal is heard while it runs: a hosted service that is waiting for a server that is
                // not there would otherwise hold the main thread, with the signal logged and nothing stopping, until the supervisor killed it.
                Task started = Task.Run(() => app.Start(startCancelled.Token));
                Task.WhenAny(started, stopRequested.Task).GetAwaiter().GetResult();

                // Decided from the signal, not from which task finished first: a start that honours its token ends (cancelled) the moment the signal
                // cancels it, and can finish before the continuation of stopRequested has run, which would make a stop during start-up look like a
                // failed start (exit 3). The signal handler counts before it cancels, so a start that ended cancelled because of the signal always
                // sees the count. A start that completed successfully was listening when the signal arrived: that is a stop after start, with a drain.
                bool stoppedWhileStarting = Volatile.Read(ref signals) > 0 && !started.IsCompletedSuccessfully;

                if (stoppedWhileStarting)
                {
                    m_log.InfoFormat("[{0}]: Stopped before it was listening: the start-up is told to stop (up to {1} s), nothing is drained", tag, settings.ShutdownTimeout.TotalSeconds);

                    // A start that honours its token ends at once; one that ignores it is given the stop timeout and then left behind.
                    if (Task.WhenAny(started, Task.Delay(settings.ShutdownTimeout)).GetAwaiter().GetResult() != started)
                    {
                        m_log.WarnFormat("[{0}]: A hosted service did not end its start-up within {1} s of the stop: the process ends without it.", tag, settings.ShutdownTimeout.TotalSeconds);
                        abandoned = true;
                        return ServiceExitCodes.Stopped;
                    }
                }

                try
                {
                    started.GetAwaiter().GetResult();
                }
                catch (Exception e) when (stoppedWhileStarting)
                {
                    // Whatever the start threw once it was told to stop (the cancellation, a timeout of its own, a connection closed) is that stop,
                    // not a failure of the service: the process was asked to end and does.
                    m_log.InfoFormat("[{0}]: The start-up ended with {1} after the stop: nothing was listening.", tag, ExceptionText.TypeOf(e));
                    return ServiceExitCodes.Stopped;
                }
                catch (HostedServiceStartException e)
                {
                    m_log.FatalFormat("[{0}]: {1}", tag, e.Message);
                    return ServiceExitCodes.StartFailed;
                }
                catch (CannotListenException e)
                {
                    m_log.FatalFormat("[{0}]: Could not listen. {1}", tag, e.Message);
                    return ServiceExitCodes.CannotListen;
                }
                catch (Exception e) when (e is IOException || e is SocketException || e is InvalidOperationException || e is UnauthorizedAccessException)
                {
                    // Kestrel's own: its message names the address and the reason, which is what the operator needs.
                    m_log.Fatal("[" + tag + "]: Could not listen on " + settings.ListenAddress + ":" + settings.Port, e);
                    return ServiceExitCodes.CannotListen;
                }
                catch (Exception e)
                {
                    m_log.FatalFormat("[{0}]: The service failed to start: {1}.", tag, ExceptionText.Describe(e));
                    return ServiceExitCodes.StartFailed;
                }

                if (!stoppedWhileStarting)
                    m_log.InfoFormat("[{0}]: Listening on {1}", tag, String.Join(", ", app.Addresses));

                stop.Wait();

                // Readiness is already 503 (the signal handler turned it); a balancer needs a moment to notice, and until it does,
                // requests it sends here are still answered (ADR 0032 point 6). A process that was stopped before it was listening
                // had no one to notice and nothing to drain.
                if (settings.ShutdownDrain > TimeSpan.Zero && !stoppedWhileStarting)
                {
                    m_log.InfoFormat("[{0}]: Draining for {1} s before the listeners stop; then up to {2} s for requests in flight, then up to {3} s for each hosted service. The container's stop grace period must be longer than {4} s",
                        tag, settings.ShutdownDrain.TotalSeconds, settings.ShutdownTimeout.TotalSeconds, settings.HostedServiceStopTimeout.TotalSeconds,
                        settings.ShutdownDrain.TotalSeconds + settings.ShutdownTimeout.TotalSeconds + settings.HostedServiceStopTimeout.TotalSeconds + ServiceSettings.StopMarginSeconds);
                    Thread.Sleep(settings.ShutdownDrain);
                }

                try
                {
                    app.Stop();
                }
                catch (Exception e)
                {
                    m_log.FatalFormat("[{0}]: The service could not stop cleanly: {1}.", tag, ExceptionText.Describe(e));
                    return ServiceExitCodes.StopFailed;
                }
            }

            return ServiceExitCodes.Stopped;
        }

        /// <summary>
        /// The service's HTTP side, from valid settings: what <see cref="Run{TSettings}(string[],ServiceDefinition{TSettings})"/> builds, for a
        /// test that hosts the service in process on a free port (<c>settings.Port = 0</c>).
        /// </summary>
        /// <exception cref="ConfigException">The admin API is enabled and cannot start.</exception>
        /// <exception cref="CannotListenException">The listen address is a name that does not resolve.</exception>
        public static ServiceApp CreateApp<TSettings>(ServiceDefinition<TSettings> definition, TSettings settings) where TSettings : ServiceSettings
        {
            ServiceAppBuilder builder = new ServiceAppBuilder(settings, definition.LogTag);
            definition.Configure(builder, settings);
            return builder.Build();
        }
    }

    /// <summary>
    /// A thread that is not serving a request (a timer, a store's reconnect loop, a hosted service's own thread) that throws would abort the
    /// runtime with exit code 134 and a dump that carries the exception's message. This logs the type and where it came from, and exits
    /// with <see cref="ServiceExitCodes.Crashed"/>, so a supervisor restarts the process and the log has no secret in it.
    /// </summary>
    internal sealed class CrashHandler : IDisposable
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private readonly string m_tag;

        internal static ILog Log { get { return m_log; } }

        /// <summary>
        /// Logs what failed (already text without a message) and ends the process with <see cref="ServiceExitCodes.Crashed"/>, as an unhandled
        /// exception on a thread would: for a failure the runtime would not see, a hosted service's task that faulted.
        /// </summary>
        internal static void Crash(string tag, string what)
        {
            m_log.FatalFormat("[{0}]: {1}; the process cannot continue (exit code {2}).", tag, what, ServiceExitCodes.Crashed);
            Environment.Exit(ServiceExitCodes.Crashed);
        }

        public CrashHandler(string tag)
        {
            m_tag = tag;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
        }

        private void OnUnhandled(object sender, UnhandledExceptionEventArgs args)
        {
            Exception e = args.ExceptionObject as Exception;
            Crash(m_tag, "Unhandled " + (e == null ? "exception" : ExceptionText.Describe(e)) + " on a thread that was not serving a request");
        }

        public void Dispose()
        {
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandled;
        }
    }

    /// <summary>What a test replaces when it runs <see cref="ServiceProgram"/> in its own process.</summary>
    public sealed class ServiceRunContext
    {
        /// <summary>The environment variables; null is the process's.</summary>
        public IDictionary Environment { get; init; }

        /// <summary>Whether to apply the executable's log4net configuration. A test that captures the log must not have it replaced.</summary>
        public bool ConfigureLogging { get; init; } = true;

        /// <summary>Whether to turn an unhandled exception on another thread into a logged exit. A test process must not.</summary>
        public bool HandleCrashes { get; init; } = true;

        /// <summary>How the schema gate reads a database (<c>Halcyon.Data.SchemaGate.Read</c> when null): a test replaces it so that no server is needed.</summary>
        public Func<string, Halcyon.Data.SchemaState> ReadSchema { get; init; }
    }
}
