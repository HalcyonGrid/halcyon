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
 *     * Neither the name of the OpenSimulator Project nor the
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
using System.IO;
using System.Net;
using System.Reflection;
using log4net;
using log4net.Config;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Console;
using Halcyon.Framework.Health;

namespace Halcyon
{
    /// <summary>
    /// Starting class for the Halcyon region simulator
    /// </summary>
    public static class Application
    {
        /// <summary>
        /// Text Console Logger
        /// </summary>
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        
        /// <summary>
        /// Save Crashes in the bin/crashes folder.  Configurable with m_crashDir
        /// </summary>
        public static bool m_saveCrashDumps = false;

        /// <summary>
        /// Directory to save crash reports to.  Relative to bin/
        /// </summary>
        public static string m_crashDir = "crashes";

        /// <summary>
        /// The simulator.  This could be a HalcyonSimulator or an HalcyonBackground depending on the configuration
        /// </summary>
        private static HalcyonBase m_sim = null;

        /// <summary>
        /// The command line as configuration: every switch the simulator accepts, as [Startup] keys,
        /// in either spelling (-name value, --name=value). Operator launch scripts depend on these
        /// names (see docs/compatibility.md), so a switch is not removed or renamed lightly.
        /// </summary>
        public static ArgvConfigSource CreateArgumentSource(string[] args)
        {
            var configSource = new ArgvConfigSource(args);

            configSource.AddSwitch("Startup", "pidfile");
            configSource.AddSwitch("Startup", "logconfig");

            configSource.Alias.AddAlias("On", true);
            configSource.Alias.AddAlias("Off", false);
            configSource.Alias.AddAlias("True", true);
            configSource.Alias.AddAlias("False", false);
            configSource.Alias.AddAlias("Yes", true);
            configSource.Alias.AddAlias("No", false);

            configSource.AddSwitch("Startup", "background");
            // The settings were renamed (ADR 0016); the old spellings stay because launch scripts use them.
            configSource.AddSwitch("Startup", "config_file");
            configSource.AddSwitch("Startup", "config_master");
            configSource.AddSwitch("Startup", "config_directory");
            configSource.AddSwitch("Startup", "config");
            configSource.AddSwitch("Startup", "inifile");
            configSource.AddSwitch("Startup", "inimaster");
            configSource.AddSwitch("Startup", "inidirectory");
            configSource.AddSwitch("Startup", "gridmode");
            // Does nothing now that Jolt is the only engine; kept so that -physics is warned about, not silently dropped.
            configSource.AddSwitch("Startup", "physics");
            configSource.AddSwitch("Startup", "gui");
            configSource.AddSwitch("Startup", "console");
            configSource.AddSwitch("Startup", "save_crashes");
            configSource.AddSwitch("Startup", "crash_dir");

            configSource.AddConfig("Network");

            return configSource;
        }

        //could move our main function into HalcyonSimulator and kill this class
        public static void Main(string[] args)
        {
            // The executable is its own container health probe; nothing else may run first (ADR 0028).
            if (HealthCheckCommand.IsRequested(args))
            {
                Environment.ExitCode = HealthCheckCommand.Run(args);
                return;
            }

            // Before a request is sent: the runtime would keep memory for each one.
            Halcyon.Framework.Metrics.HttpClientMetrics.TurnOff();

            // A one-off tool, not a start-up: converts old configuration files to TOML (ADR 0016).
            if (Halcyon.Configuration.ConfigConvertCommand.IsRequested(args))
            {
                Environment.ExitCode = Halcyon.Configuration.ConfigConvertCommand.Run(args, Console.Out);
                return;
            }

            // Under any circumstance other than an explicit exit the exit code should be 1.
            Environment.ExitCode = 1;

            // A region paces its heartbeat, physics and packets by sleeping: on Windows, sleep to the millisecond, as on Linux, not to the 15.6 ms default tick.
            TimerResolution.UseOneMillisecondTimer();

            // First line, hook the appdomain to the crash reporter
            AppDomain.CurrentDomain.UnhandledException +=
                new UnhandledExceptionEventHandler(CurrentDomain_UnhandledException);

            // Limits only the HttpWebRequest calls that remain; the calls between Halcyon processes go through GridKeyRequest.Pooled, which has no connection limit.
            ServicePointManager.DefaultConnectionLimit = 12;

            // Add the arguments supplied when running the application to the configuration
            var configSource = CreateArgumentSource(args);

            var pidFile = new PIDFileManager(configSource.Configs["Startup"].GetString("pidfile", string.Empty));

            pidFile.SetStatus(PIDFileManager.Status.Starting);
            // Configure Log4Net
            string logConfigFile = configSource.Configs["Startup"].GetString("logconfig", String.Empty);
            if (!String.IsNullOrEmpty(logConfigFile))
            {
                XmlConfigurator.Configure(new System.IO.FileInfo(logConfigFile));
                m_log.InfoFormat("[HALCYON MAIN]: configured log4net using \"{0}\" as configuration file", 
                                 logConfigFile);
            } 
            else
            {
                XmlConfigurator.Configure();
                m_log.Info("[HALCYON MAIN]: configured log4net using default Halcyon.exe.config");
            }

            m_log.Info("Performing compatibility checks... ");
            string supported = String.Empty;
            if (Util.IsEnvironmentSupported(ref supported))
            {
                m_log.Info("Environment is compatible.\n");
            }
            else
            {
                m_log.Warn("Environment is unsupported (" + supported + ")\n");
            }

            // Configure nIni aliases and localles
            Culture.SetCurrentCulture();
            Culture.SetDefaultCulture(); // for the worker threads too: see Culture.SetDefaultCulture

            // Check if we're running in the background or not
            bool background = configSource.Configs["Startup"].GetBoolean("background", false);
            TerminalAvailability.Background = background;

            // Check if we're saving crashes
            m_saveCrashDumps = configSource.Configs["Startup"].GetBoolean("save_crashes", false);

            // load Crash directory config
            m_crashDir = configSource.Configs["Startup"].GetString("crash_dir", m_crashDir);           

            if (background)
            {
                m_sim = new HalcyonBackground(configSource);
                pidFile.SetStatus(PIDFileManager.Status.Running);
                m_sim.Startup();
            }
            else
            {                       
                m_sim = new HalcyonSimulator(configSource);
                          
                m_sim.Startup();

                pidFile.SetStatus(PIDFileManager.Status.Running);
                while (true)
                {
                    try
                    {
                        // Block thread here for input
                        MainConsole.Instance.Prompt();
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat("Command error: {0}", e);
                    }
                }
            }
        }

        private static bool _IsHandlingException = false; // Make sure we don't go recursive on ourself

        /// <summary>
        /// Global exception handler -- all unhandlet exceptions end up here :)
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private static void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (_IsHandlingException)
            {
                return;
            }

            _IsHandlingException = true;
            // TODO: Add config option to allow users to turn off error reporting
            // TODO: Post error report (disabled for now)

            string msg = String.Empty;
            msg += "\r\n";
            msg += "APPLICATION EXCEPTION DETECTED: " + e.ToString() + "\r\n";
            msg += "\r\n";

            msg += "Exception: " + e.ExceptionObject.ToString() + "\r\n";
            Exception ex = (Exception) e.ExceptionObject;
            if (ex.InnerException != null)
            {
                msg += "InnerException: " + ex.InnerException.ToString() + "\r\n";
            }

            msg += "\r\n";
            msg += "Application is terminating: " + e.IsTerminating.ToString() + "\r\n";

            m_log.ErrorFormat("[APPLICATION]: {0}", msg);

            if (m_saveCrashDumps)
            {
                // Log exception to disk
                try
                {
                    if (!Directory.Exists(m_crashDir))
                    {
                        Directory.CreateDirectory(m_crashDir);
                    }
                    string log = Util.GetUniqueFilename(ex.GetType() + ".txt");
                    using (StreamWriter m_crashLog = new StreamWriter(Path.Combine(m_crashDir, log)))
                    {
                        m_crashLog.WriteLine(msg);
                    }

                    File.Copy(ApplicationBase.iniFilePath, Path.Combine(m_crashDir, log + "_" + Path.GetFileName(ApplicationBase.iniFilePath)), true);
                }
                catch (Exception e2)
                {
                    m_log.ErrorFormat("[CRASH LOGGER CRASHED]: {0}", e2);
                }
            }

            _IsHandlingException = false;
        }
    }
}
