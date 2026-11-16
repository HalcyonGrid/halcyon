// ChattelConfiguration.cs
//
// Author:
//       Ricky Curtice <ricky@rwcproductions.com>
//
// Copyright (c) 2016 Richard Curtice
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
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using InWorldz.Data.Assets.Stratus;

namespace Chattel {
	/// <summary>
	/// Configuration parameters for Chattel classes.
	/// </summary>
	public class ChattelConfiguration {
		private static readonly Logging.ILog LOG = Logging.LogProvider.For<ChattelConfiguration>();

		internal IEnumerable<IEnumerable<IAssetServer>> SerialParallelAssetServers;

        private TimeSpan _readGroupTimeout = TimeSpan.FromSeconds(30);

        /// <summary>Maximum wait per parallel upstream read group. Set before constructing a reader.</summary>
        /// <remarks>Defaults to 30 seconds. Expiry permits serial fallback; it does not abort transport I/O.</remarks>
        public TimeSpan ReadGroupTimeout {
            get => _readGroupTimeout;
            set {
                if (value <= TimeSpan.Zero || value.TotalMilliseconds > uint.MaxValue - 1) {
                    throw new ArgumentOutOfRangeException(nameof(value), "Read group timeout must be positive and at most 4294967294 milliseconds.");
                }
                _readGroupTimeout = value;
            }
        }


		/// <summary>
		/// Gets the local storage folder info instance.
		/// </summary>
		public DirectoryInfo? LocalStorageFolder { get; private set; }

		/// <summary>
		/// Gets the write cache fil info instance.
		/// </summary>
		public FileInfo? WriteCacheFile { get; private set; }

		/// <summary>
		/// Gets the write cache record count. This is the total number available, not the number in use or the number remaining.
		/// </summary>
		public uint WriteCacheRecordCount { get; private set; }

		/// <summary>
		/// Initializes a new instance of the <see cref="T:ChattelConfiguration"/> class.
		/// If the localStoragePath is null, empty, or references a folder that doesn't exist or doesn't have write access, the local storage of assets will be disabled.
		/// The serialParallelServerConfigs parameter allows you to specify server groups that should be accessed serially with subgroups that should be accessed in parallel.
		/// Eg. if you have a new server you want to be hit for all operations, but to fallback to whichever of two older servers returns first, then set up a pattern like [ [ primary ], [ second1, second2 ] ].
		/// </summary>
		/// <param name="localStoragePath">Local storage folder path. Folder must exist or caching will be disabled.</param>
		/// <param name="writeCachePath">Path to the write cache file.</param>
		/// <param name="writeCacheRecordCount">Number of entries in the write cache file to support.</param>
		/// <param name="serialParallelServers">Serially-accessed parallel servers.</param>
		public ChattelConfiguration(string? localStoragePath, string? writeCachePath, uint writeCacheRecordCount, IEnumerable<IEnumerable<IAssetServer>>? serialParallelServers) {
			// Set up caching
			if (string.IsNullOrWhiteSpace(localStoragePath)) {
				LOG.Log(Logging.LogLevel.Info, () => $"Local storage path is empty, caching assets disabled.");
			}
			else if (!Directory.Exists(localStoragePath)) {
				LOG.Log(Logging.LogLevel.Info, () => $"Local storage path folder does not exist, caching assets disabled.");
			}
			else {
				var localStorageFolder = new DirectoryInfo(localStoragePath);
				LocalStorageFolder = localStorageFolder;
				LOG.Log(Logging.LogLevel.Info, () => $"Local storage of assets enabled at {localStorageFolder.FullName}");
			}

			// Set up server handlers
			var serialParallelAssetServers = new List<List<IAssetServer>>();
			SerialParallelAssetServers = serialParallelAssetServers;

			// Copy server handle lists so that the list cannot be changed from outside.
			if (serialParallelServers != null && serialParallelServers.Any()) {
				if (string.IsNullOrWhiteSpace(writeCachePath) || !LocalStorageEnabled || writeCacheRecordCount <= 0) { // Write cache only makes sense when there's both a cache AND upstream servers.
					LOG.Log(Logging.LogLevel.Warn, () => $"Write cache file path is empty, write cache record count is zero, or local storage is disabled. Crash recovery will be compromised.");
				}
				else {
					var writeCacheFile = new FileInfo(writeCachePath);
					WriteCacheFile = writeCacheFile;
					WriteCacheRecordCount = writeCacheRecordCount;
					LOG.Log(Logging.LogLevel.Info, () => $"Write cache enabled at {writeCacheFile.FullName} with {writeCacheRecordCount} records.");
				}

				foreach (var parallelServers in serialParallelServers) {
					var parallelServerConnectors = new List<IAssetServer>();
					foreach (var serverConnector in parallelServers) {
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
				LOG.Log(Logging.LogLevel.Warn, () => "Servers empty or not specified. No asset servers connectors configured.");
			}
		}

		/// <summary>
		/// Initializes a new instance of the <see cref="T:Chattel.ChattelConfiguration"/> class with both local storage and a series-parallel array of upstream servers.
		/// Not recommended: with no write cache file you'll have no automatic recovery if there's a process termination during or before the asset gets uploaded to the remote server(s).
		/// </summary>
		/// <param name="localStoragePath">Local storage path.</param>
		/// <param name="serialParallelServers">Serial parallel servers.</param>
		public ChattelConfiguration(string? localStoragePath, IEnumerable<IEnumerable<IAssetServer>>? serialParallelServers)
			: this(localStoragePath, null, 0, serialParallelServers) {
		}

		/// <summary>
		/// Initializes a new instance of the <see cref="T:Chattel.ChattelConfiguration"/> class with only local storage.
		/// Useful for when there's no upstream server.
		/// </summary>
		/// <param name="localStoragePath">Local storage path.</param>
		public ChattelConfiguration(string? localStoragePath)
			: this(localStoragePath, (IEnumerable<IEnumerable<IAssetServer>>?)null) {
		}

		/// <summary>
		/// Initializes a new instance of the <see cref="T:Chattel.ChattelConfiguration"/> class with a series-parallel array of upstream servers.
		/// Use this when you don't want to cache any assets locally. However, bw warned: you'll have no automatic recovery if there's a process termination during or before the asset gets uploaded to the remote server(s).
		/// </summary>
		/// <param name="serialParallelServers">Serial parallel servers.</param>
		public ChattelConfiguration(IEnumerable<IEnumerable<IAssetServer>>? serialParallelServers)
			: this(null, null, 0, serialParallelServers) {
		}

		/// <summary>
		/// Initializes a new instance of the <see cref="T:ChattelConfiguration"/> class.
		/// If the localStoragePath is null, empty, or references a folder that doesn't exist or doesn't have write access, the local storage of assets will be disabled.
		/// The assetServer parameter allows you to specify a single upstream server for assets to be set to or read from.
		/// </summary>
		/// <param name="localStoragePath">Local storage folder path. Folder must exist or caching will be disabled.</param>
		/// <param name="writeCachePath">Path to the write cache file.</param>
		/// <param name="writeCacheRecordCount">Number of entries in the write cache file to support.</param>
		/// <param name="assetServer">Singular upstream server.</param>
		public ChattelConfiguration(string? localStoragePath, string? writeCachePath, uint writeCacheRecordCount, IAssetServer? assetServer)
			: this(localStoragePath, writeCachePath, writeCacheRecordCount, assetServer != null ? new List<List<IAssetServer>> { new List<IAssetServer> { assetServer } } : null) {
		}

		/// <summary>
		/// Initializes a new instance of the <see cref="T:Chattel.ChattelConfiguration"/> class with both local storage and a singular upstream server.
		/// Not recommended: with no write cache file you'll have no automatic recovery if there's a process termination during or before the asset gets uploaded to the remote server.
		/// </summary>
		/// <param name="localStoragePath">Local storage path.</param>
		/// <param name="assetServer">Singular upstream server.</param>
		public ChattelConfiguration(string? localStoragePath, IAssetServer? assetServer)
			: this(localStoragePath, null, 0, assetServer) {
		}

		/// <summary>
		/// Initializes a new instance of the <see cref="T:Chattel.ChattelConfiguration"/> class with a singular upstream server.
		/// Use this when you don't want to cache any assets locally. However, bw warned: you'll have no automatic recovery if there's a process termination during or before the asset gets uploaded to the remote server.
		/// </summary>
		/// <param name="assetServer">Singular upstream server.</param>
		public ChattelConfiguration(IAssetServer? assetServer)
			: this(null, null, 0, assetServer) {
		}

		private readonly Dictionary<IAssetServer, IReadOnlyList<AssetFilter>> _uploadExclusions = new Dictionary<IAssetServer, IReadOnlyList<AssetFilter>>(ReferenceEqualityComparer.Instance);

		/// <summary>
		/// Says which assets a writer must not send to one upstream server (opt-in; by default every asset goes to every server).
		/// An asset that matches any of the filters is stored in local storage as usual and is not sent to that server, on a write
		/// or on the replay of the write cache after a crash. Set before constructing a writer; it does not affect readers.
		/// </summary>
		/// <remarks>
		/// An excluded asset exists only in this configuration's local storage: other processes (another region server, a texture
		/// server) that read from the upstream server will not find it, and losing the local storage loses it. So this needs local
		/// storage, and throws without it. A filter with nothing set matches nothing (<see cref="AssetFilter.MatchAsset"/>).
		/// If every server of a group is excluded for an asset, the group counts as done and later (fallback) groups are not tried.
		/// </remarks>
		/// <param name="server">One of the upstream servers of this configuration (the same instance).</param>
		/// <param name="doNotSend">The filters; an asset matching any one is not sent. Null or empty removes the exclusions.</param>
		/// <exception cref="ChattelConfigurationException">Local storage is not enabled.</exception>
		/// <exception cref="ArgumentException">The server is not one of this configuration's upstream servers.</exception>
		public void SetUploadExclusions(IAssetServer server, IEnumerable<AssetFilter>? doNotSend) {
			if (server == null) {
				throw new ArgumentNullException(nameof(server));
			}
			if (!SerialParallelAssetServers.Any(group => group.Any(s => ReferenceEquals(s, server)))) {
				throw new ArgumentException("The server is not an upstream server of this configuration.", nameof(server));
			}
			var filters = doNotSend?.ToList() ?? new List<AssetFilter>();
			if (filters.Count == 0) {
				_uploadExclusions.Remove(server);
				return;
			}
			if (!LocalStorageEnabled) {
				throw new ChattelConfigurationException("Assets can only be kept off an upstream server when local storage is enabled to hold them.");
			}
			_uploadExclusions[server] = filters;
		}

		/// <summary>True if this asset must not be sent to that server (see <see cref="SetUploadExclusions"/>).</summary>
		internal bool IsExcludedFrom(IAssetServer server, StratusAsset asset) {
			if (!_uploadExclusions.TryGetValue(server, out var filters)) {
				return false;
			}
			foreach (var filter in filters) {
				if (filter.MatchAsset(asset)) {
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// Simplified check to see if local storage is currently enabled.
		/// </summary>
		/// <value><c>true</c> if local storage is enabled; otherwise, <c>false</c>.</value>
		[MemberNotNullWhen(true, nameof(LocalStorageFolder))]
		public bool LocalStorageEnabled {
			get {
				return LocalStorageFolder != null;
			}
		}

		/// <summary>
		/// Disables the local storage system.
		/// </summary>
		public void DisableLocalStorage() {
			LocalStorageFolder = null;
		}
	}
}
