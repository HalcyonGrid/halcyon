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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Chattel;
using log4net;
using log4net.Config;
using Nini.Config;

namespace Halcyon.Aperture {
	internal static class Program {
		private static readonly ILog LOG = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

		private static readonly string EXECUTABLE_DIRECTORY = AppContext.BaseDirectory;

		private static readonly string DEFAULT_INI_FILE = Path.Combine(EXECUTABLE_DIRECTORY, "aperture.ini");

		private const string DEFAULT_DB_FOLDER_PATH = "localStorage";

		public static int Main(string[] args) {
			// First line, hook the appdomain to the crash reporter
			AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;

			// Add the arguments supplied when running the application to the configuration
			var configSource = new ArgvConfigSource(args);

			// Commandline switches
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

			Console.CancelKeyPress += (sender, cargs) => {
				LOG.Debug("CTRL-C pressed, terminating.");
				cargs.Cancel = true;
				shutdown.Set();
			};
			using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => {
				LOG.Debug("SIGTERM received, terminating.");
				context.Cancel = true;
				shutdown.Set();
			});

			// Read in the ini file
			ReadConfigurationFromINI(configSource);

			var configRead = configSource.Configs["AssetsRead"];

			var serversRead = GetServers(configSource, configRead);

			var chattelConfigRead = GetConfig(configRead, serversRead);

			var chattelReader = new ChattelReader(chattelConfigRead);

			var serverConfig = configSource.Configs["Server"];

			var address = serverConfig?.GetString("Address", ApertureOptions.DEFAULT_ADDRESS) ?? ApertureOptions.DEFAULT_ADDRESS;
			var port = (uint?)serverConfig?.GetInt("Port", (int)ApertureOptions.DEFAULT_PORT) ?? ApertureOptions.DEFAULT_PORT;
			var validAssetTypes = serverConfig?.GetString("AllowedAssetTypes", ApertureOptions.DEFAULT_VALID_ASSET_TYPES) ?? ApertureOptions.DEFAULT_VALID_ASSET_TYPES;

			var cacheConfig = configSource.Configs["Cache"];

			var options = new ApertureOptions {
				AdminToken = serverConfig?.GetString("AdminToken", ApertureOptions.DEFAULT_ADMIN_TOKEN) ?? ApertureOptions.DEFAULT_ADMIN_TOKEN,
				NegativeCacheItemLifetime = TimeSpan.FromSeconds((uint?)cacheConfig?.GetInt("NegativeCacheItemLifetimeSeconds", (int)ApertureOptions.DEFAULT_NC_LIFETIME_SECONDS) ?? ApertureOptions.DEFAULT_NC_LIFETIME_SECONDS),
				ValidTypes = new System.Collections.Concurrent.ConcurrentBag<sbyte>(validAssetTypes.Split(',').Select(type => sbyte.Parse(type.Trim()))),
			};

			using var server = new ApertureServer(options, chattelReader, address, port);

			try {
				server.Start();
			}
			catch (Exception e) when (e is IOException || e is SocketException || e is InvalidOperationException) {
				LOG.Fatal($"Could not listen on {address}:{port}. Is another Aperture (or the old aperture.exe) already running?", e);
				return 2;
			}

			LOG.Info($"Listening on {string.Join(", ", server.Addresses)}");

			pidFileManager.SetStatus(PIDFileManager.Status.Running);

			shutdown.Wait();

			server.Stop();

			return 0;
		}

		#region Bootup utils

		private static void LogBootMessage() {
			LOG.Info("* * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * *");
			LOG.Info($"aperture v{Assembly.GetExecutingAssembly().GetName().Version}");
			LOG.Info($"OS: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}");
			LOG.Info($"Commandline: {Environment.CommandLine}");
			LOG.Info($"CWD: {Environment.CurrentDirectory}");
			LOG.Info($"Machine: {Environment.MachineName}");
			LOG.Info($"Processors: {Environment.ProcessorCount}");
			LOG.Info($"User: {Environment.UserDomainName}/{Environment.UserName}");
			LOG.Info("Interactive shell: " + (Environment.UserInteractive ? "yes" : "no"));
			LOG.Info("* * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * *");
		}

		private static void ReadConfigurationFromINI(IConfigSource configSource) {
			var startupConfig = configSource.Configs["Startup"];
			var iniFileName = startupConfig.GetString("inifile", DEFAULT_INI_FILE);

			var found_at_given_path = false;

			try {
				LOG.Info($"Attempting to read configuration file {Path.GetFullPath(iniFileName)}");
				startupConfig.ConfigSource.Merge(new IniConfigSource(iniFileName));
				LOG.Info($"Success reading configuration file.");
				found_at_given_path = true;
			}
			catch {
				LOG.Warn($"Failure reading configuration file at {Path.GetFullPath(iniFileName)}");
			}

			if (!found_at_given_path) {
				// Combine with true path to binary and try again.
				iniFileName = Path.Combine(EXECUTABLE_DIRECTORY, iniFileName);

				try {
					LOG.Info($"Attempting to read configuration file from installation path {Path.GetFullPath(iniFileName)}");
					startupConfig.ConfigSource.Merge(new IniConfigSource(iniFileName));
					LOG.Info($"Success reading configuration file.");
				}
				catch {
					LOG.Fatal($"Failure reading configuration file at {Path.GetFullPath(iniFileName)}");
				}
			}
		}

		/// <summary>Reads the WHIP servers named in [AssetsRead] Servers: groups separated by commas are tried in order, servers in a group joined by &amp; are asked at once.</summary>
		private static IEnumerable<IEnumerable<IAssetServer>> GetServers(IConfigSource configSource, IConfig assetConfig) {
			var serialParallelServerSources = assetConfig?
				.GetString("Servers", string.Empty)
				.Split(',')
				.Where(parallelSources => !string.IsNullOrWhiteSpace(parallelSources))
				.Select(parallelSources => parallelSources
					.Split('&')
					.Where(source => !string.IsNullOrWhiteSpace(source))
					.Select(source => source.Trim())
				)
				.Where(parallelSources => parallelSources.Any())
			;

			var serialParallelAssetServers = new List<List<IAssetServer>>();
			var serverList = new Dictionary<string, IAssetServer>();

			if (serialParallelServerSources != null && serialParallelServerSources.Any()) {
				foreach (var parallelSources in serialParallelServerSources) {
					var parallelServerConnectors = new List<IAssetServer>();
					foreach (var sourceName in parallelSources) {
						var sourceConfig = configSource.Configs[sourceName];
						var type = sourceConfig?.GetString("Type", string.Empty)?.ToLower(System.Globalization.CultureInfo.InvariantCulture);

						if (!serverList.TryGetValue(sourceName, out var serverConnector)) {
							try {
								switch (type) {
									case "whip":
										serverConnector = new AssetServerWHIP(
											sourceName,
											sourceConfig.GetString("Host", string.Empty),
											sourceConfig.GetInt("Port", 32700),
											sourceConfig.GetString("Password", "changeme") // Yes, that's the default password for WHIP.
										);
										break;
									case "cf":
										LOG.Warn($"Section [{sourceName}] is a Cloud Files server, which is no longer supported (move the assets to WHIP). Skipping server.");
										break;
									default:
										LOG.Warn($"Unknown asset server type in section [{sourceName}].");
										break;
								}

								if (serverConnector != null) {
									serverList.Add(sourceName, serverConnector);
								}
							}
							catch (SocketException e) {
								LOG.Error($"Asset server of type '{type}' defined in section [{sourceName}] failed setup. Skipping server.", e);
							}
						}

						if (serverConnector != null) {
							parallelServerConnectors.Add(serverConnector);
						}
					}

					if (parallelServerConnectors.Any()) {
						serialParallelAssetServers.Add(parallelServerConnectors);
					}
				}
			}
			else {
				LOG.Warn("Servers empty or not specified. No asset server sections configured.");
			}

			return serialParallelAssetServers;
		}

		private static ChattelConfiguration GetConfig(IConfig assetConfig, IEnumerable<IEnumerable<IAssetServer>> serialParallelAssetServers) {
			// Set up local storage
			var localStoragePathRead = assetConfig?.GetString("DatabaseFolderPath", DEFAULT_DB_FOLDER_PATH) ?? DEFAULT_DB_FOLDER_PATH;

			if (string.IsNullOrWhiteSpace(localStoragePathRead)) {
				LOG.Info($"DatabaseFolderPath is empty, local storage of assets disabled.");
			}
			else if (!Directory.Exists(localStoragePathRead)) {
				LOG.Info($"DatabaseFolderPath folder does not exist, local storage of assets disabled.");
			}
			else {
				LOG.Info($"Local storage of assets enabled at {new DirectoryInfo(localStoragePathRead).FullName}");
			}

			// Aperture only reads assets, so there is no write cache.
			return new ChattelConfiguration(localStoragePathRead, serialParallelAssetServers);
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
