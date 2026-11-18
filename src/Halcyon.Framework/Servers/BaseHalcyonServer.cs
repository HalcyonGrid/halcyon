/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Net;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web;
using log4net;
using log4net.Appender;
using log4net.Core;
using log4net.Repository;
using Halcyon.Framework.Console;
using Halcyon.Framework.Health;
using Halcyon.Framework.Metrics;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;

using LibreMetaverse;
using LibreMetaverse.StructuredData;


namespace Halcyon.Framework.Servers
{
    /// <summary>
    /// Common base for the main Halcyon servers (user, grid, inventory, region, etc)
    /// </summary>
    public abstract class BaseHalcyonServer
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        protected CommandConsole m_console;
        protected AnsiConsoleAppender m_consoleAppender;
        protected IAppender m_logFileAppender = null; 

        /// <summary>
        /// Time at which this server was started
        /// </summary>
        protected DateTime m_startuptime;

        /// <summary>
        /// Record the initial startup directory for info purposes
        /// </summary>
        protected string m_startupDirectory = Environment.CurrentDirectory;

        protected string m_pidFile = String.Empty;
        
        /// <summary>
        /// Random uuid for private data 
        /// </summary>
        protected string m_osSecret = String.Empty;

        protected BaseHttpServer m_httpServer;
        public BaseHttpServer HttpServer
        {
            get { return m_httpServer; }
        }

        /// <summary>
        /// What this process reports on /health/live, /health/startup and /health/ready (ADR 0028).
        /// Each server adds its own checks; every check looks at this process only.
        /// </summary>
        public HealthState Health { get; } = new HealthState();

        private readonly HealthFlag m_startupFinished;
        private ShutdownSignals m_shutdownSignals;
        private int m_shutdownStarted;

        /// <summary>The metrics export (ADR 0038), or null when <c>[Metrics] otlp_endpoint</c> is not set. Stopped after <see cref="ShutdownSpecific"/>, so the last values are sent.</summary>
        private IDisposable m_metrics;

        /// <summary>The exit code of an explicit shutdown from the console (typed, or through the admin API's console route); see <see cref="Shutdown()"/>.</summary>
        public const int ExplicitShutdownExitCode = 64;

        /// <summary>The exit code of an explicit restart request (the console's <c>restart</c>, a region's restart countdown that ran out, <c>POST /v1/process/restart</c>): not a crash, and a supervisor that restarts on it starts the process again.</summary>
        public const int RestartExitCode = 63;

        /// <summary>When this process started: what <c>GET /v1/process</c> measures its uptime from.</summary>
        public DateTimeOffset StartedAt
        {
            get { return new DateTimeOffset(m_startuptime); }
        }

        /// <summary>
        /// Ends the process, every region in it included, with <see cref="RestartExitCode"/>, for the supervisor to start again. The one restart: the console's <c>restart</c>,
        /// a scene's restart request in the simulator, and the admin API's <c>POST /v1/process/restart</c> all call this. Does not return.
        /// </summary>
        public void RestartProcess()
        {
            // Use a status of 63 (0b00111111) to indicate that this "error" is an explicit restart request and not a real error.
            Shutdown(RestartExitCode);
        }


        public BaseHalcyonServer()
        {
            m_startuptime = DateTime.Now;

            // Random uuid for private data
            m_osSecret = UUID.Random().ToString();

            m_startupFinished = Health.AddFlag("start-up finished", HealthCheckKind.Startup);

            // Add ourselves to thread monitoring.  This thread will go on to become the console listening thread
            Thread.CurrentThread.Name = "ConsoleThread";
            ThreadTracker.Add(Thread.CurrentThread);

            ILoggerRepository repository = LogManager.GetRepository();
            IAppender[] appenders = repository.GetAppenders();

            foreach (IAppender appender in appenders)
            {
                if (appender.Name == "LogFileAppender")
                {
                    m_logFileAppender = appender;
                }
            }

            // SIGTERM (docker stop, Kubernetes, a service manager) and SIGINT (Ctrl-C) run the same orderly
            // shutdown as the console's shutdown command. The process may be running without a console prompt,
            // and then there is no other way to ask it to stop.
            m_shutdownSignals = new ShutdownSignals(HandleShutdownSignal);
        }

        private void HandleShutdownSignal(string signal)
        {
            m_log.InfoFormat("[SHUTDOWN]: {0} received, shutting down.", signal);

            // Exit code 0: asked to stop by the thing that runs us, and stopped cleanly.
            Shutdown(0);
        }

        /// <summary>
        /// Starts exporting this process's metrics over OTLP, if <c>[Metrics] otlp_endpoint</c> says where (docs/metrics.md). A server calls
        /// it once, early in <see cref="StartupSpecific"/>; <see cref="Shutdown(int)"/> stops it.
        /// </summary>
        /// <param name="configuration">Where <c>[Metrics]</c> is read: the simulator's configuration; for a grid server, the environment (<c>HALCYON__METRICS__*</c>).</param>
        /// <param name="serviceName">The <c>service.name</c> resource attribute, for example <c>halcyon-userserver</c>.</param>
        protected void StartMetrics(Halcyon.Configuration.IConfigSource configuration, string serviceName)
        {
            m_metrics = MetricsExport.Start(MetricsSettings.FromConfig(configuration), serviceName, VersionInfo.Version);
        }

        /// <summary>The longest <c>shutdown_drain_seconds</c> a process accepts.</summary>
        public const int MaxShutdownDrainSeconds = 3600;

        /// <summary>
        /// How long the process keeps serving after readiness has turned 503 and before it stops (ADR 0032 point 6, handoff brief 35 stage 5): zero unless the process read
        /// <c>shutdown_drain_seconds</c> with <see cref="ConfigureShutdownDrain"/>. A balancer polls readiness every few seconds, so a process that closes its listeners at the
        /// moment readiness turns 503 still gets requests the balancer has not yet learned to withhold; the drain is the time to learn it. The simulator never sets it (a region is
        /// not behind a balancer).
        /// </summary>
        protected TimeSpan ShutdownDrain { get; private set; } = TimeSpan.Zero;

        /// <summary>
        /// Reads <c>[<paramref name="section"/>] shutdown_drain_seconds</c> (0 to <see cref="MaxShutdownDrainSeconds"/>, default 0) from <paramref name="source"/> and keeps it as
        /// <see cref="ShutdownDrain"/>. A value that is not a whole number in range stops the start-up with the setting named.
        /// </summary>
        /// <exception cref="InvalidOperationException">The value is not a whole number from 0 to 3600.</exception>
        protected void ConfigureShutdownDrain(Halcyon.Configuration.IConfigSource source, string section)
        {
            string text = source?.Configs[section]?.GetString("shutdown_drain_seconds", "0") ?? "0";
            if (!int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int seconds) || seconds > MaxShutdownDrainSeconds)
                throw new InvalidOperationException("[" + section + "] shutdown_drain_seconds is not a whole number of seconds from 0 to " + MaxShutdownDrainSeconds + ".");

            ShutdownDrain = TimeSpan.FromSeconds(seconds);
            if (seconds > 0)
                m_log.InfoFormat("[STARTUP]: On a stop this process turns readiness off and keeps serving for {0} seconds ([{1}] shutdown_drain_seconds); the container's stop grace period must be longer.", seconds, section);
        }

        /// <summary>
        /// Must be overriden by child classes for their own server specific startup behaviour.
        /// </summary>
        protected virtual void StartupSpecific()
        {
            if (m_console != null)
            {
                ILoggerRepository repository = LogManager.GetRepository();
                IAppender[] appenders = repository.GetAppenders();

                foreach (IAppender appender in appenders)
                {
                    if (appender.Name == "Console")
                    {
                        m_consoleAppender = (AnsiConsoleAppender)appender;
                        break;
                    }
                }

                if (null == m_consoleAppender)
                {
                    Notice("No appender named Console found (see the log4net config file for this executable)!");
                }
                else
                {
                    m_consoleAppender.Console = m_console;
                    
                    // If there is no threshold set then the threshold is effectively everything.
                    if (null == m_consoleAppender.Threshold)
                        m_consoleAppender.Threshold = Level.All;
                    
                    Notice(String.Format("Console log level is {0}", m_consoleAppender.Threshold));
                }                                          
                
                m_console.Commands.AddCommand("base", false, "quit",
                        "quit",
                        "Quit the application", HandleQuit);

                m_console.Commands.AddCommand("base", false, "shutdown",
                        "shutdown",
                        "Quit the application", HandleQuit);

                m_console.Commands.AddCommand("base", false, "forcegc",
                        "forcegc [ 0|1|2|*|now ]",
                        "Forces an immediate full garbage collection (testing/dev only)", HandleForceGC);

                m_console.Commands.AddCommand("base", false, "set log level",
                        "set log level <level>",
                        "Set the console logging level", HandleLogLevel);

                m_console.Commands.AddCommand("base", false, "show info",
                        "show info",
                        "Show general information", HandleShow);

                m_console.Commands.AddCommand("base", false, "show threads",
                        "show threads",
                        "Show thread status", HandleShow);

                m_console.Commands.AddCommand("base", false, "show uptime",
                        "show uptime",
                        "Show server uptime", HandleShow);

                m_console.Commands.AddCommand("base", false, "show version",
                        "show version",
                        "Show server version", HandleShow);
            }
        }
        
        /// <summary>
        /// Should be overriden and referenced by descendents if they need to perform extra shutdown processing
        /// </summary>      
        public virtual void ShutdownSpecific() {}
        
        /// <summary>
        /// Provides a list of help topics that are available.  Overriding classes should append their topics to the
        /// information returned when the base method is called.
        /// </summary>
        /// 
        /// <returns>
        /// A list of strings that represent different help topics on which more information is available
        /// </returns>
        protected virtual List<string> GetHelpTopics() { return new List<string>(); }

        /// <summary>
        /// Get a report about the registered threads in this server.
        /// </summary>
        protected string GetThreadsReport()
        {
            StringBuilder sb = new StringBuilder();

            List<Thread> threads = ThreadTracker.GetThreads();
            if (threads == null)
            {
                sb.Append("Thread tracking is only enabled in DEBUG mode.");
            }
            else
            {
                sb.Append(threads.Count + " threads are being tracked:" + Environment.NewLine);
                foreach (Thread t in threads)
                {
                    if (t.IsAlive)
                    {
                        sb.Append(
                            "ID: " + t.ManagedThreadId + ", Name: " + t.Name + ", Alive: " + t.IsAlive
                            + ", Pri: " + t.Priority + ", State: " + t.ThreadState + Environment.NewLine);
                    }
                    else
                    {
                        try
                        {
                            sb.Append("ID: " + t.ManagedThreadId + ", Name: " + t.Name + ", DEAD" + Environment.NewLine);
                        }
                        catch
                        {
                            sb.Append("THREAD ERROR" + Environment.NewLine);
                        }
                    }
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Return a report about the uptime of this server
        /// </summary>
        /// <returns></returns>
        protected string GetUptimeReport()
        {
            StringBuilder sb = new StringBuilder(String.Format("Time now is {0}\n", DateTime.Now));
            sb.Append(String.Format("Server has been running since {0}, {1}\n", m_startuptime.DayOfWeek, m_startuptime));
            sb.Append(String.Format("That is an elapsed time of {0}\n", DateTime.Now - m_startuptime));

            return sb.ToString();
        }

        /// <summary>
        /// Runs a file of console commands, one per line, as if they had been typed. A file that does not exist is
        /// not an error: the commands are optional.
        /// </summary>
        /// <param name="fileName"></param>
        protected void RunCommandScript(string fileName)
        {
            if (File.Exists(fileName))
            {
                m_log.Info("[COMMANDFILE]: Running " + fileName);

                using (StreamReader readFile = File.OpenText(fileName))
                {
                    string currentCommand;
                    while ((currentCommand = readFile.ReadLine()) != null)
                    {
                        if (!String.IsNullOrEmpty(currentCommand))
                        {
                            // Only the command's name is logged: a line such as "ensure user" carries a password.
                            string[] words = currentCommand.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                            m_log.Info("[COMMANDFILE]: Running '" + String.Join(' ', words, 0, Math.Min(2, words.Length)) + "'");
                            m_console.RunCommand(ExpandEnvironment(currentCommand));
                        }
                    }
                }
            }
        }

        private static readonly System.Text.RegularExpressions.Regex s_environmentReference =
            new System.Text.RegularExpressions.Regex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)\}", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// Replaces each ${NAME} in a command line with the environment variable of that name, so a command file need not
        /// hold a secret. A name that is not set is left as written.
        /// </summary>
        public static string ExpandEnvironment(string commandLine)
        {
            return s_environmentReference.Replace(commandLine, match =>
                Environment.GetEnvironmentVariable(match.Groups[1].Value) ?? match.Value);
        }

        /// <summary>
        /// Performs initialization of the scene, such as loading configuration from disk.
        /// </summary>
        public virtual void Startup()
        {
            m_log.Info("[STARTUP]: Beginning startup processing");

            StartupSpecific();

            m_startupFinished.Set();

            // Report the version number near the end so you can still see it after startup.
            m_log.Info("[STARTUP]: Version: " + VersionInfo.Version + "\n");

            TimeSpan timeTaken = DateTime.Now - m_startuptime;
            m_log.InfoFormat("[STARTUP]: Startup took {0}m {1}s", timeTaken.Minutes, timeTaken.Seconds);
        }

        /// <summary>
        /// Shut down in an orderly way and end the process. This is the explicit shutdown of the console's
        /// quit and shutdown commands, however they are sent: exit code 64, which a launch script
        /// can tell from a crash (the console's region restart exits with 63).
        /// SIGTERM and SIGINT use the same path with exit code 0.
        /// </summary>
        public virtual void Shutdown()
        {
            // Use a status of 64 (0b01000000) to indicate that this "error" is an explicit shutdown and not a real error.
            Shutdown(ExplicitShutdownExitCode);
        }

        /// <summary>
        /// Shutdown the server with the specified exit code. Readiness turns unhealthy first. Does not
        /// return: the process ends here, with <paramref name="exitCode"/> after a clean shutdown and
        /// with 1 if the shutdown itself failed. A second request while one is running is ignored.
        /// </summary>
        /// <param name="exitCode">The exit code to be returned once shutdown has completed.</param>
        public void Shutdown(int exitCode)
        {
            if (Interlocked.Exchange(ref m_shutdownStarted, 1) != 0)
            {
                // Ignored, as before (the first request decides the exit code), but not silently: an operator who typed quit during a drain wants to know why nothing happened.
                m_log.Info("[SHUTDOWN]: Already stopping; this request is ignored.");
                return;
            }

            Health.BeginShutdown();

            // Readiness is already 503. Keep serving while a balancer that polls it learns that, so no request goes to a closed port; then stop (ADR 0032 point 6).
            if (ShutdownDrain > TimeSpan.Zero)
            {
                m_log.InfoFormat("[SHUTDOWN]: Not ready; still serving for {0} seconds before stopping.", (int)ShutdownDrain.TotalSeconds);
                Thread.Sleep(ShutdownDrain);
            }

            try
            {
                ShutdownSpecific();
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[SHUTDOWN]: Shutdown failed: {0}", e);
                exitCode = 1;
            }

            // After the specific shutdown (the drain), so the values recorded up to here are sent.
            MetricsExport.Stop(m_metrics);
            m_metrics = null;

            m_log.Info("[SHUTDOWN]: Shutdown processing on main thread complete.  Exiting...");
            RemovePIDFile();

            Environment.Exit(exitCode);
        }

        /// <summary>
        /// For the thread that has nothing left to do in background mode. Shutdown ends the process
        /// itself, with its exit code; returning from Main while it runs would end the process early,
        /// part way through the shutdown, with the wrong code.
        /// </summary>
        protected static void WaitForProcessExit()
        {
            Thread.Sleep(Timeout.Infinite);
        }

        private void HandleQuit(string module, string[] args)
        {
            Shutdown();
        }

        private void HandleForceGC(string module, string[] args)
        {
            // Default is an full (gen2) but NON-forced GC.
            int gen = 2;
            GCCollectionMode mode = GCCollectionMode.Optimized;

            if (args.Length > 1)
            {
                // Any argument implies forced GC.
                mode = GCCollectionMode.Forced;
                switch (args[1].ToLower())
                {
                    case "now":
                    case "*":
                        gen = GC.MaxGeneration;
                        break;
                    case "0":
                    case "1":
                    case "2":
                        gen = Convert.ToInt32(args[1]);
                        break;
                    default:
                        m_log.Warn("Usage: forcegc [ 0|1|2|*|now ]");
                        return;
                }
            }

            GC.Collect(gen, mode, true);
        }

        private void HandleLogLevel(string module, string[] cmd)
        {
            if (null == m_consoleAppender)
            {
                Notice("No appender named Console found (see the log4net config file for this executable)!");
                return;
            }
      
            string rawLevel = cmd[3];
            
            ILoggerRepository repository = LogManager.GetRepository();
            Level consoleLevel = repository.LevelMap[rawLevel];
            
            if (consoleLevel != null)
                m_consoleAppender.Threshold = consoleLevel;
            else
                Notice(
                    String.Format(
                        "{0} is not a valid logging level.  Valid logging levels are ALL, DEBUG, INFO, WARN, ERROR, FATAL, OFF",
                        rawLevel));

            Notice(String.Format("Console log level is {0}", m_consoleAppender.Threshold));
        }

        /// <summary>
        /// Show help information
        /// </summary>
        /// <param name="helpArgs"></param>
        protected virtual void ShowHelp(string[] helpArgs)
        {
            Notice(String.Empty);
            
            if (helpArgs.Length == 0)
            {
                Notice("set log level [level] - change the console logging level only.  For example, off or debug.");
                Notice("show info - show server information (e.g. startup path).");

                Notice("show threads - list tracked threads");
                Notice("show uptime - show server startup time and uptime.");
                Notice("show version - show server version.");
                Notice(String.Empty);

                return;
            }
        }

        public virtual void HandleShow(string module, string[] cmd)
        {            
            List<string> args = new List<string>(cmd);

            args.RemoveAt(0);

            string[] showParams = args.ToArray();

            switch (showParams[0])
            {                       
                case "info":
                    Notice("Version: " + VersionInfo.Version);
                    Notice("Startup directory: " + m_startupDirectory);
                    break;

                case "threads":
                    Notice(GetThreadsReport());
                    break;

                case "uptime":
                    Notice(GetUptimeReport());
                    break;

                case "version":
                    Notice(
                        String.Format(
                            "Version: {0}", VersionInfo.Version));
                    break;
            }
        }

        public virtual void HandleNuke(string module, string[] cmd)
        {
        }

        public virtual void HandleBlacklistOwner(string module, string[] cmd)
        {
        }
        public virtual void HandleBlacklistCreator(string module, string[] cmd)
        {
        }
        public virtual void HandleBlacklistName(string module, string[] cmd)
        {
        }
        public virtual void HandleBlacklistUser(string module, string[] cmd)
        {
        }
        public virtual void HandleBlacklistRemove(string module, string[] cmd)
        {
        }
        public virtual void HandleBlacklistClear(string module, string[] cmd)
        {
        }
        public virtual void HandleBlacklistShow(string module, string[] cmd)
        {
        }

        /// <summary>
        /// Console output is only possible if a console has been established.
        /// That is something that cannot be determined within this class. So
        /// all attempts to use the console MUST be verified.
        /// </summary>
        protected void Notice(string msg)
        {
            if (m_console != null)
            {
                m_console.Notice(msg);
            }
        }

        protected void CreatePIDFile(string path)
        {
            try
            {
                string pidstring = System.Diagnostics.Process.GetCurrentProcess().Id.ToString();
                FileStream fs = File.Create(path);
                System.Text.ASCIIEncoding enc = new System.Text.ASCIIEncoding();
                Byte[] buf = enc.GetBytes(pidstring);
                fs.Write(buf, 0, buf.Length);
                fs.Close();
                m_pidFile = path;
            }
            catch (Exception)
            {
            }
        }
        
        protected void RemovePIDFile()
        {
            if (!String.IsNullOrEmpty(m_pidFile))
            {
                try
                {
                    File.Delete(m_pidFile);
                    m_pidFile = String.Empty;
                }
                catch (Exception)
                {
                }
            }
        }
    }
}
