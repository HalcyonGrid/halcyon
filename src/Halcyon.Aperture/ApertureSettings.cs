// ApertureSettings.cs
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
using Chattel;
using Halcyon.Configuration;

namespace Halcyon.Aperture {
	/// <summary>One WHIP server Aperture reads assets from.</summary>
	internal sealed class WhipSource {
		public string Name { get; set; }
		public string Host { get; set; }
		public int Port { get; set; } = 32700;
		public string Password { get; set; } = "changeme"; // Yes, that's the default password for WHIP.
	}

	/// <summary>
	/// What Aperture was told to do, read from its configuration file. Reading is separate from acting on it so
	/// that it can be tested without starting a server.
	/// </summary>
	internal sealed class ApertureSettings {
		private static readonly log4net.ILog LOG = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

		public string Address { get; set; } = ApertureOptions.DEFAULT_ADDRESS;
		public uint Port { get; set; } = ApertureOptions.DEFAULT_PORT;
		public ApertureOptions Options { get; set; } = new ApertureOptions { AdminToken = string.Empty };

		/// <summary>The key of the server's send limit in [Server] (<see cref="ApertureOptions.MaxSendBytesPerSecond"/>).</summary>
		public const string SEND_LIMIT_KEY = "MaxSendBytesPerSecond";

		private string _sendLimitProblem;

		/// <summary>Where assets read from the asset servers are kept; empty for nowhere.</summary>
		public string CachePath { get; set; } = string.Empty;

		/// <summary>The WHIP servers: groups are tried in order, the servers within a group at the same time.</summary>
		public List<List<WhipSource>> WhipServers { get; } = new List<List<WhipSource>>();

		/// <summary>Reads the [Server], [Cache] and [AssetsRead] sections, and the sections [AssetsRead] Servers names. A value that cannot be used is one of the <see cref="Problems"/>.</summary>
		public static ApertureSettings FromIni(IConfigSource configSource) {
			var settings = new ApertureSettings();

			var server = configSource.Configs["Server"];
			if (server != null) {
				settings.Address = server.GetString("Address", settings.Address);
				settings.Port = (uint)server.GetInt("Port", (int)settings.Port);
				settings.Options.AdminToken = server.GetString("AdminToken", string.Empty);
				settings.Options.ValidTypes = ParseTypes(server.GetString("AllowedAssetTypes", ApertureOptions.DEFAULT_VALID_ASSET_TYPES));

				var sendLimit = server.GetString(SEND_LIMIT_KEY, null);
				if (sendLimit != null) {
					if (long.TryParse(sendLimit, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bytesPerSecond)) {
						settings.Options.MaxSendBytesPerSecond = bytesPerSecond;
					}
					else {
						settings._sendLimitProblem = $"[Server] {SEND_LIMIT_KEY} is '{sendLimit}'; it must be a whole number of bytes per second, 0 or more (0, or leaving it out, is no limit).";
					}
				}
			}

			var cache = configSource.Configs["Cache"];
			if (cache != null) {
				settings.Options.NegativeCacheItemLifetime = TimeSpan.FromSeconds(Math.Max(0, cache.GetInt("NegativeCacheItemLifetimeSeconds", (int)ApertureOptions.DEFAULT_NC_LIFETIME_SECONDS)));
			}

			var assets = configSource.Configs["AssetsRead"];
			if (assets != null) {
				settings.CachePath = assets.GetString("CachePath", assets.GetString("DatabaseFolderPath", string.Empty));

				var groups = assets.GetString("Servers", string.Empty)
					.Split(',')
					.Select(group => group.Split('&').Select(name => name.Trim()).Where(name => name.Length > 0).ToList())
					.Where(group => group.Count > 0)
				;

				foreach (var group in groups) {
					var sources = new List<WhipSource>();

					foreach (var name in group) {
						var section = configSource.Configs[name];
						var type = section?.GetString("Type", string.Empty)?.ToLowerInvariant();

						switch (type) {
							case "whip":
								sources.Add(new WhipSource {
									Name = name,
									Host = section.GetString("Host", string.Empty),
									Port = section.GetInt("Port", 32700),
									Password = section.GetString("Password", "changeme"),
								});
							break;
							case "cf":
								LOG.Warn($"Section [{name}] is a Cloud Files server, which is no longer supported (move the assets to WHIP). Skipping server.");
							break;
							default:
								LOG.Warn($"Unknown or missing asset server type in section [{name}]. Skipping server.");
							break;
						}
					}

					if (sources.Count > 0) {
						settings.WhipServers.Add(sources);
					}
				}
			}

			return settings;
		}

		public static System.Collections.Concurrent.ConcurrentBag<sbyte> ParseTypes(string types) {
			var parsed = types.Split(',').Select(type => type.Trim()).Where(type => type.Length > 0).Select(type => sbyte.Parse(type, System.Globalization.CultureInfo.InvariantCulture)).ToList();

			var forbidden = parsed.Where(AssetKinds.NeverServedTypes.Contains).Distinct().ToList();
			if (forbidden.Count > 0) {
				LOG.Warn($"AllowedAssetTypes lists {string.Join(", ", forbidden)}, which are never served (scripts, notecards and other types whose access needs an inventory permission check). Ignoring them.");
			}

			return new System.Collections.Concurrent.ConcurrentBag<sbyte>(parsed.Except(forbidden));
		}

		/// <summary>Whether to log at debug level (the C++ server's debug option; aperture.toml sets the level in the log4net configuration).</summary>
		public bool Debug { get; set; }

		/// <summary>The file the old C++ Aperture was configured by, which is read, through all of 10.x and until 11.0, when there is no aperture.toml.</summary>
		public const string LEGACY_FILE_NAME = "aperture.cfg";

		/// <summary>The keys of the old aperture.cfg that mean something here.</summary>
		private static readonly string[] LEGACY_KEYS = { "http_listen_port", "caps_token", "whip_url", "cache_size", "debug", "enable_whip" };

		/// <summary>
		/// Reads the settings from an old aperture.cfg (Boost program_options format): http_listen_port, caps_token, whip_url
		/// (a WHIP read source), cache_size and debug. The Cloud Files keys (enable_cloudfiles and cf_*) are ignored, with one warning
		/// listing those present. Whatever is wrong is passed to <paramref name="warn"/>; what cannot be read is left out, so
		/// <see cref="Problems"/> says what is missing.
		/// </summary>
		public static ApertureSettings FromLegacyCfg(string text, Action<string> warn) {
			var settings = new ApertureSettings();
			Dictionary<string, string> values;

			try {
				values = BoostConfigFile.Parse(text);
			}
			catch (FormatException e) {
				warn($"{LEGACY_FILE_NAME} could not be read: {e.Message}");
				return settings;
			}

			if (values.TryGetValue("http_listen_port", out var port)) {
				if (ushort.TryParse(port, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsedPort)) {
					settings.Port = parsedPort;
				}
				else {
					warn($"{LEGACY_FILE_NAME}: http_listen_port '{port}' is not a port number; using {settings.Port}.");
				}
			}

			if (values.TryGetValue("caps_token", out var token)) {
				settings.Options.AdminToken = token;
			}

			var whipEnabled = true;
			if (values.TryGetValue("enable_whip", out var enableWhip)) {
				if (!BoostConfigFile.TryParseBool(enableWhip, out whipEnabled)) {
					warn($"{LEGACY_FILE_NAME}: enable_whip '{enableWhip}' is not true or false; using true.");
					whipEnabled = true;
				}
			}

			if (values.TryGetValue("whip_url", out var whipUrl) && whipEnabled) {
				if (BoostConfigFile.TryParseWhipUrl(whipUrl, out var host, out var whipPort, out var password)) {
					settings.WhipServers.Add(new List<WhipSource> {
						new WhipSource { Name = "whip_url", Host = host, Port = whipPort, Password = password },
					});
				}
				else {
					warn($"{LEGACY_FILE_NAME}: whip_url is not of the form whip://PASSWORD@HOST:PORT.");
				}
			}

			if (values.TryGetValue("debug", out var debug)) {
				if (BoostConfigFile.TryParseBool(debug, out var debugging)) {
					settings.Debug = debugging;
				}
				else {
					warn($"{LEGACY_FILE_NAME}: debug '{debug}' is not true or false; using false.");
				}
			}

			if (values.TryGetValue("cache_size", out var cacheSize) && cacheSize != "0") {
				warn($"{LEGACY_FILE_NAME}: cache_size = {cacheSize} was a cache in memory, which this Aperture does not have. " +
					"Set CachePath in [AssetsRead] of aperture.toml to keep the assets it reads in a folder on disk, which is not limited in size.");
			}

			var cloudFiles = values.Keys.Where(key => key == "enable_cloudfiles" || key.StartsWith("cf_", StringComparison.Ordinal)).OrderBy(key => key, StringComparer.Ordinal).ToList();
			if (cloudFiles.Count > 0) {
				warn($"{LEGACY_FILE_NAME}: Cloud Files is no longer supported (move the assets to WHIP); ignoring {string.Join(", ", cloudFiles)}.");
			}

			var unknown = values.Keys.Except(LEGACY_KEYS).Except(cloudFiles).OrderBy(key => key, StringComparer.Ordinal).ToList();
			if (unknown.Count > 0) {
				warn($"{LEGACY_FILE_NAME}: ignoring the unknown {(unknown.Count == 1 ? "key" : "keys")} {string.Join(", ", unknown)}.");
			}

			return settings;
		}

		/// <summary>Anything wrong with the settings that would make Aperture useless or unsafe, one sentence each.</summary>
		public IEnumerable<string> Problems() {
			if (string.IsNullOrEmpty(Options.AdminToken)) {
				yield return "No AdminToken is set in [Server]. It must match aperture_server_caps_token in the simulator's configuration.";
			}

			if (WhipServers.Count == 0 && string.IsNullOrWhiteSpace(CachePath)) {
				yield return "Nothing to read assets from: set Servers in [AssetsRead] and describe each server in its own section, or set CachePath to serve what is already in a folder.";
			}

			if (_sendLimitProblem != null) {
				yield return _sendLimitProblem;
			}
		}

		/// <summary>Builds the Chattel reader: the local cache folder (made if need be) in front of the WHIP servers.</summary>
		public ChattelReader CreateReader() {
			var servers = WhipServers
				.Select(group => group.Select(source => (IAssetServer)new AssetServerWHIP(source.Name, source.Host, source.Port, source.Password)).ToList())
				.ToList()
			;

			if (!string.IsNullOrWhiteSpace(CachePath)) {
				Directory.CreateDirectory(CachePath);
			}

			// Aperture only reads assets, so there is no write cache.
			return new ChattelReader(new ChattelConfiguration(CachePath, servers));
		}
	}
}
