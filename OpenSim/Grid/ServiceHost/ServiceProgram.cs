using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using Halcyon.Configuration;
using log4net;
using log4net.Config;
using OpenSim.Framework.Health;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// The <c>Main</c> of a service: <c>return ServiceProgram.Run(args, definition);</c>. The order is the grid servers' (ADR 0028):
    /// <list type="number">
    /// <item><c>--health-check</c> first, before anything is loaded: the executable is its own container probe.</item>
    /// <item>log4net, then the configuration layers (<see cref="ServiceConfiguration"/>), then the service's settings.</item>
    /// <item>Each <see cref="ServiceSettings.Problems"/> sentence is logged as fatal and the exit code is <b>1</b>. So is a file that cannot be read.</item>
    /// <item>The service builds its routes, the host listens; if it cannot, the exit code is <b>2</b>.</item>
    /// <item>SIGTERM or SIGINT: readiness turns 503 first, the service keeps answering for <c>shutdown_drain_seconds</c> (ADR 0032 point 6), the
    /// listeners stop, the exit code is <b>0</b>.</item>
    /// </list>
    /// </summary>
    public static class ServiceProgram
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public static int Run<TSettings>(string[] args, ServiceDefinition<TSettings> definition) where TSettings : ServiceSettings
        {
            return Run(args, definition, new ServiceRunContext());
        }

        internal static int Run<TSettings>(string[] args, ServiceDefinition<TSettings> definition, ServiceRunContext context) where TSettings : ServiceSettings
        {
            // The executable is its own container health probe; nothing else may run first (ADR 0028).
            if (HealthCheckCommand.IsRequested(args))
                return HealthCheckCommand.Run(args);

            string tag = definition.LogTag;
            IDictionary environment = context.Environment ?? Environment.GetEnvironmentVariables();

            if (context.ConfigureLogging)
                XmlConfigurator.Configure(LogManager.GetRepository(Assembly.GetEntryAssembly()));
            m_log.InfoFormat("[{0}]: {1} {2} starting", tag, Assembly.GetEntryAssembly()?.GetName().Name, Assembly.GetEntryAssembly()?.GetName().Version);

            ConfigSource config = ServiceConfiguration.Load(args, definition.Section, definition.CommandLineKeys, definition.ConfigFileName, tag, environment);
            if (config == null)
                return 1;

            TSettings settings = definition.ReadSettings(config);
            string[] problems = settings.Problems().ToArray();
            if (problems.Length > 0)
            {
                foreach (string problem in problems)
                    m_log.Fatal("[" + tag + "]: " + problem);
                return 1;
            }

            ServiceApp app;
            try
            {
                app = CreateApp(definition, settings);
            }
            catch (ConfigException e)
            {
                m_log.FatalFormat("[{0}]: {1}", tag, e.Message);
                return 1;
            }

            using (app)
            using (ManualResetEventSlim stop = new ManualResetEventSlim(false))
            using (new ShutdownSignals(signal =>
            {
                m_log.InfoFormat("[{0}]: {1} received, stopping", tag, signal);
                app.Health.BeginShutdown();
                stop.Set();
            }))
            {
                try
                {
                    app.Start();
                }
                catch (Exception e) when (e is IOException || e is SocketException || e is InvalidOperationException || e is ConfigException)
                {
                    m_log.Fatal("[" + tag + "]: Could not listen on " + settings.ListenAddress + ":" + settings.Port, e);
                    return 2;
                }

                m_log.InfoFormat("[{0}]: Listening on {1}", tag, String.Join(", ", app.Addresses));

                stop.Wait();

                // Readiness is already 503 (the signal handler turned it); a balancer needs a moment to notice, and until it does,
                // requests it sends here are still answered (ADR 0032 point 6).
                if (settings.ShutdownDrain > TimeSpan.Zero)
                {
                    m_log.InfoFormat("[{0}]: Draining for {1} s before the listeners stop", tag, settings.ShutdownDrain.TotalSeconds);
                    Thread.Sleep(settings.ShutdownDrain);
                }

                app.Stop();
            }

            return 0;
        }

        /// <summary>
        /// The service's HTTP side, from valid settings: what <see cref="Run{TSettings}(string[],ServiceDefinition{TSettings})"/> builds, for a
        /// test that hosts the service in process on a free port (<c>settings.Port = 0</c>).
        /// </summary>
        /// <exception cref="ConfigException">The admin API is enabled and cannot start.</exception>
        public static ServiceApp CreateApp<TSettings>(ServiceDefinition<TSettings> definition, TSettings settings) where TSettings : ServiceSettings
        {
            ServiceAppBuilder builder = new ServiceAppBuilder(settings, definition.LogTag);
            definition.Configure(builder, settings);
            return builder.Build();
        }
    }

    /// <summary>What a test replaces when it runs <see cref="ServiceProgram"/> in its own process.</summary>
    internal sealed class ServiceRunContext
    {
        /// <summary>The environment variables; null is the process's.</summary>
        public IDictionary Environment { get; init; }

        /// <summary>Whether to apply the executable's log4net configuration. A test that captures the log must not have it replaced.</summary>
        public bool ConfigureLogging { get; init; } = true;
    }
}
