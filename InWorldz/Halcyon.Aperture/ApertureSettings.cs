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
using Nini.Config;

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

		/// <summary>Where assets read from the asset servers are kept; empty for nowhere.</summary>
		public string CachePath { get; set; } = string.Empty;

		/// <summary>The WHIP servers: groups are tried in order, the servers within a group at the same time.</summary>
		public List<List<WhipSource>> WhipServers { get; } = new List<List<WhipSource>>();

		/// <summary>Reads the [Server], [Cache] and [AssetsRead] sections, and the sections [AssetsRead] Servers names.</summary>
		public static ApertureSettings FromIni(IConfigSource configSource) {
			var settings = new ApertureSettings();

			var server = configSource.Configs["Server"];
			if (server != null) {
				settings.Address = server.GetString("Address", settings.Address);
				settings.Port = (uint)server.GetInt("Port", (int)settings.Port);
				settings.Options.AdminToken = server.GetString("AdminToken", string.Empty);
				settings.Options.ValidTypes = ParseTypes(server.GetString("AllowedAssetTypes", ApertureOptions.DEFAULT_VALID_ASSET_TYPES));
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
			return new System.Collections.Concurrent.ConcurrentBag<sbyte>(
				types.Split(',').Select(type => type.Trim()).Where(type => type.Length > 0).Select(type => sbyte.Parse(type, System.Globalization.CultureInfo.InvariantCulture))
			);
		}

		/// <summary>Anything wrong with the settings that would make Aperture useless or unsafe, one sentence each.</summary>
		public IEnumerable<string> Problems() {
			if (string.IsNullOrEmpty(Options.AdminToken)) {
				yield return "No AdminToken is set in [Server]. It must match aperture_server_caps_token in the simulator's configuration.";
			}

			if (WhipServers.Count == 0 && string.IsNullOrWhiteSpace(CachePath)) {
				yield return "Nothing to read assets from: set Servers in [AssetsRead] and describe each server in its own section, or set CachePath to serve what is already in a folder.";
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
