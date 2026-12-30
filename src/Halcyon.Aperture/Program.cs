// Program.cs
//
// Author:
//       Ricky Curtice <ricky@rwcproductions.com>
//
// Copyright (c) 2017 Richard Curtice
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.

using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using log4net;
using log4net.Config;
using Halcyon.Configuration;
using Halcyon.Framework.Health;
using Halcyon.Framework.Metrics;

namespace Halcyon.Aperture {
	internal static class Program {
		private static readonly ILog LOG = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

		private static readonly string EXECUTABLE_DIRECTORY = AppContext.BaseDirectory;

		private static readonly TimeSpan ASSET_SERVER_RETRY = TimeSpan.FromSeconds(5);

		private static readonly string DEFAULT_INI_FILE = Path.Combine(EXECUTABLE_DIRECTORY, "aperture.toml");

		public static int Main(string[] args) {
			// The executable is its own container health probe; nothing else may run first (ADR 0028).
			if (HealthCheckCommand.IsRequested(args)) {
				return HealthCheckCommand.Run(args);
			}

			// Before a request is sent: the runtime would keep memory for each one.
			HttpClientMetrics.TurnOff();

			// First line, hook the appdomain to the crash reporter
			AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;

			// Add the arguments supplied when running the application to the configuration
			var configSource = new ArgvConfigSource(args);

			// Commandline switches
			configSource.AddSwitch("Startup", "config");
			configSource.AddSwitch("Startup", "inifile");
			configSource.AddSwitch("Startup", "logconfig");
			configSource.AddSwitch("Startup", "pidfile");

			var startupConfig = configSource.Configs["Startup"];

			var pidFileManager = new PIDFileManager(startupConfig.GetString("pidfile", string.Empty));

			// Configure Log4Net
			var logConfigFile = startupConfig.GetString("logconfig", string.Empty);
			if (string.IsNullOrEmpty(logConfigFile)) {
				XmlConfigurator.Configure(LogManager.GetRepository(Assembly.GetEntryAssembly()));
				LogBootMessage();
				LOG.Info("Configured log4net using the default configuration.");
			}
			else {
				XmlConfigurator.Configure(LogManager.GetRepository(Assembly.GetEntryAssembly()), new FileInfo(logConfigFile));
				LogBootMessage();
				LOG.Info($"Configured log4net using \"{logConfigFile}\" as configuration file.");
			}

			// Configure nIni aliases and locale
			Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("en-US", true);

			configSource.Alias.AddAlias("On", true);
			configSource.Alias.AddAlias("Off", false);
			configSource.Alias.AddAlias("True", true);
			configSource.Alias.AddAlias("False", false);
			configSource.Alias.AddAlias("Yes", true);
			configSource.Alias.AddAlias("No", false);

			// Ctrl-C and SIGTERM (a service manager's stop) end the program.
			using var shutdown = new ManualResetEventSlim(false);
			ApertureServer runningServer = null;

			void BeginShutdown() {
				// Readiness turns unhealthy first, then the server stops.
				Volatile.Read(ref runningServer)?.Health.BeginShutdown();
				shutdown.Set();
			}

			Console.CancelKeyPress += (sender, cargs) => {
				LOG.Debug("CTRL-C pressed, terminating.");
				cargs.Cancel = true;
				BeginShutdown();
			};
			using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => {
				LOG.Debug("SIGTERM received, terminating.");
				context.Cancel = true;
				BeginShutdown();
			});

			// Read in the ini file; or, until 11.0, the old aperture.cfg of the C++ Aperture if there is no ini file.
			var iniFound = ReadConfigurationFromINI(configSource);
			var legacyFile = Path.Combine(EXECUTABLE_DIRECTORY, ApertureSettings.LEGACY_FILE_NAME);

			// The metrics receiver's token is a secret: the environment may set it, the file may not (ADR 0038).
			var headersInFile = MetricsSettings.FileProblem(configSource, DEFAULT_INI_FILE);
			if (headersInFile != null) {
				LOG.Fatal(headersInFile);
				return 1;
			}

			// HALCYON__SECTION__KEY variables override the file (ADR 0016), so that the admin token and a WHIP password
			// need not be in a file. Logged by name, never by value.
			configSource.Merge(new EnvironmentConfigSource());
			foreach (var name in EnvironmentConfigSource.NamesIn(Environment.GetEnvironmentVariables())) {
				LOG.Info($"Configuration layer: environment variable {name}");
			}

			ApertureSettings settings;
			if (iniFound) {
				settings = ApertureSettings.FromIni(configSource);
			}
			else if (File.Exists(legacyFile)) {
				LOG.Warn($"There is no aperture.toml, so the old {legacyFile} is being read instead. This works until 11.0 only: " +
					"move its settings to aperture.toml (aperture.sample.toml shows how; docs/aperture/README.md has the table).");
				settings = ApertureSettings.FromLegacyCfg(File.ReadAllText(legacyFile), LOG.Warn);
			}
			else {
				LOG.Fatal($"No configuration found: neither the ini file nor {legacyFile}. Copy aperture.sample.toml to aperture.toml and edit it.");
				return 1;
			}

			if (settings.Debug) {
				var repository = (log4net.Repository.Hierarchy.Hierarchy)LogManager.GetRepository(Assembly.GetEntryAssembly());
				repository.Root.Level = log4net.Core.Level.Debug;
				repository.RaiseConfigurationChanged(EventArgs.Empty);
			}

			var problems = settings.Problems().ToList();

			// [Metrics] (ADR 0038): the same keys as every Halcyon process, read from the same layers.
			var metrics = MetricsSettings.FromConfig(configSource);
			problems.AddRange(metrics.Problems());
			if (problems.Count > 0) {
				foreach (var problem in problems) {
					LOG.Fatal(problem);
				}

				return 1;
			}

			var address = settings.Address;
			var port = settings.Port;

			// Off unless [Metrics] otlp_endpoint is set. Stopped after the server, so the last values are sent.
			var version = Assembly.GetExecutingAssembly().GetName().Version;
			var export = MetricsExport.Start(metrics, "halcyon-aperture", $"{version.Major}.{version.Minor}.{version.Build}");

			// The WHIP client connects when it is created. A WHIP server that is not up yet (a host that is just starting,
			// a restart) is waited for, as the C++ Aperture's connection retried, rather than ending Aperture.
			Chattel.ChattelReader chattelReader;
			while (true) {
				try {
					chattelReader = settings.CreateReader();
					break;
				}
				catch (Exception e) when (e is SocketException || e is IOException || e is TimeoutException || e is InvalidOperationException) {
					LOG.Error($"Could not connect to an asset server: {e.Message.TrimEnd('.')}. Trying again in {ASSET_SERVER_RETRY.TotalSeconds:0} seconds.");
					LOG.Debug("Asset server connection failure.", e);

					if (shutdown.Wait(ASSET_SERVER_RETRY)) {
						return 0;
					}
				}
			}

			using var server = new ApertureServer(settings.Options, chattelReader, address, port);
			Volatile.Write(ref runningServer, server);

			try {
				server.Start();
			}
			catch (Exception e) when (e is IOException || e is SocketException || e is InvalidOperationException) {
				LOG.Fatal($"Could not listen on {address}:{port}. Is another Aperture (or the old aperture.exe) already running?", e);
				return 2;
			}

			LOG.Info($"Listening on {string.Join(", ", server.Addresses)}");
			LOG.Info(settings.Options.MaxSendBytesPerSecond > 0
				? $"Sending at most {settings.Options.MaxSendBytesPerSecond} bytes per second to all viewers together, shared between the capabilities that are sending ([Server] {ApertureSettings.SEND_LIMIT_KEY})."
				: $"No send limit ([Server] {ApertureSettings.SEND_LIMIT_KEY} is 0 or not set): replies are sent as fast as the connections take them.");

			pidFileManager.SetStatus(PIDFileManager.Status.Running);

			shutdown.Wait();

			server.Health.BeginShutdown();
			server.Stop();

			MetricsExport.Stop(export);
			return 0;
		}

		#region Bootup utils

		private static void LogBootMessage() {
			LOG.Info("* * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * *");
			LOG.Info($"aperture v{Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? Assembly.GetExecutingAssembly().GetName().Version.ToString(3)}");
			LOG.Info($"OS: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}");
			LOG.Info($"Commandline: {Environment.CommandLine}");
			LOG.Info($"CWD: {Environment.CurrentDirectory}");
			LOG.Info($"Machine: {Environment.MachineName}");
			LOG.Info($"Processors: {Environment.ProcessorCount}");
			LOG.Info($"User: {Environment.UserDomainName}/{Environment.UserName}");
			LOG.Info("Interactive shell: " + (Environment.UserInteractive ? "yes" : "no"));
			LOG.Info("* * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * *");
		}

		/// <returns>True if an ini file was found and read.</returns>
		private static bool ReadConfigurationFromINI(IConfigSource configSource) {
			var startupConfig = configSource.Configs["Startup"];
			var iniFileName = startupConfig.GetString("config", startupConfig.GetString("inifile", DEFAULT_INI_FILE));

			// As given (relative to the working directory), then relative to the installation.
			foreach (var path in new[] { Path.GetFullPath(iniFileName), Path.GetFullPath(Path.Combine(EXECUTABLE_DIRECTORY, iniFileName)) }.Distinct()) {
				try {
					LOG.Info($"Attempting to read configuration file {path}");
					// aperture.toml; until 11.0 the aperture.ini beside it when there is no .toml. A name
					// that ends in .ini is read as the old format.
					var file = ConfigFiles.OpenWithLegacyFallback(path);
					if (file == null) {
						LOG.Warn($"Failure reading configuration file at {path}");
						continue;
					}
					startupConfig.ConfigSource.Merge(file);
					LOG.Info("Success reading configuration file.");
					return true;
				}
				catch (Exception e) when (e is IOException || e is ConfigException || e is UnauthorizedAccessException || e is ArgumentException) {
					LOG.Warn($"Failure reading configuration file at {path}" + (e is ConfigException ? ": " + e.Message : string.Empty));
				}
			}

			return false;
		}

		#endregion

		#region Crash handler

		private static bool _isHandlingException;

		/// <summary>
		/// Global exception handler -- all unhandled exceptions end up here :)
		/// </summary>
		private static void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e) {
			if (_isHandlingException) {
				return;
			}

			try {
				_isHandlingException = true;

				var msg = string.Empty;

				var ex = (Exception)e.ExceptionObject;
				if (ex.InnerException != null) {
					msg = $"InnerException: {ex.InnerException}\n";
				}

				msg = $"APPLICATION EXCEPTION DETECTED: {e}\n" +
					"\n" +
					$"Exception: {e.ExceptionObject}\n" +
					msg +
					$"\nApplication is terminating: {e.IsTerminating}\n";

				LOG.Fatal(msg);
			}
			catch (Exception ex) {
				LOG.Error("Exception logging the crash.", ex);
			}
			finally {
				_isHandlingException = false;

				if (e.IsTerminating) {
					Environment.Exit(1);
				}
			}
		}

		#endregion
	}
}
