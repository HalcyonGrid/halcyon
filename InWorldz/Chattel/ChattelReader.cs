// ChattelReader.cs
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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InWorldz.Data.Assets.Stratus;

namespace Chattel {
	public sealed class ChattelReader {
		private static readonly Logging.ILog LOG = Logging.LogProvider.For<ChattelReader>();

		public delegate void AssetHandler(StratusAsset asset);

		private readonly ChattelConfiguration _config;
        private readonly TimeSpan _readGroupTimeout;
		private readonly IChattelLocalStorage? _localStorage;

		private readonly ConcurrentDictionary<(Guid, CacheRule), Lazy<Task<StratusAsset?>>> _idsBeingFetched = new ConcurrentDictionary<(Guid, CacheRule), Lazy<Task<StratusAsset?>>>();

		/// <summary>
		/// Initializes a new instance of the <see cref="T:ChattelReader"/> class.
		/// If local storage is enabled, but no local storage instance was passed in, automatically sets up and uses the AssetStorageSimpleFolderTree for local storage.
		/// If purgeLocalStorage is set, purges all assets in the storage.
		/// </summary>
		/// <param name="config">Instance of the configuration class.</param>
		/// <param name="localStorage">Instance of the IChattelLocalStorage interface. If left null, then the default AssetStorageSimpleFolderTree will be instantiated.</param>
		/// <param name="purgeLocalStorage">Whether or not to attempt to purge local storage.</param>
		public ChattelReader(ChattelConfiguration config, IChattelLocalStorage? localStorage, bool purgeLocalStorage) {
			_config = config ?? throw new ArgumentNullException(nameof(config));
            _readGroupTimeout = config.ReadGroupTimeout;

			if (_config.LocalStorageEnabled) {
				_localStorage = localStorage ?? new AssetStorageSimpleFolderTree(config);
			}

			if (purgeLocalStorage) {
				_localStorage?.PurgeAll(null);
			}
		}

		/// <summary>
		/// Initializes a new instance of the <see cref="T:ChattelReader"/> class.
		/// If local storage is enabled, but no local storage instance was passed in, automatically sets up and uses the AssetStorageSimpleFolderTree for local storage.
		/// </summary>
		/// <param name="config">Instance of the configuration class.</param>
		/// <param name="localStorage">Instance of the IChattelLocalStorage interface. If left null, then the default AssetStorageSimpleFolderTree will be instantiated.</param>
		public ChattelReader(ChattelConfiguration config, IChattelLocalStorage? localStorage)
			: this(config, localStorage, false) {
		}

		/// <summary>
		/// Initializes a new instance of the <see cref="T:ChattelReader"/> class.
		/// Automatically sets up and uses the AssetStorageSimpleFolderTree.
		/// If purgeLocalStorage is set, purges all assets in the storage for local storage.
		/// </summary>
		/// <param name="config">Instance of the configuration class.</param>
		/// <param name="purgeLocalStorage">Whether or not to attempt to purge local storage.</param>
		public ChattelReader(ChattelConfiguration config, bool purgeLocalStorage)
			: this(config, config?.LocalStorageEnabled ?? false ? new AssetStorageSimpleFolderTree(config) : null, purgeLocalStorage)  {
		}

		/// <summary>
		/// Initializes a new instance of the <see cref="T:ChattelReader"/> class.
		/// Automatically sets up and uses the AssetStorageSimpleFolderTree.
		/// </summary>
		/// <param name="config">Instance of the configuration class.</param>
		public ChattelReader(ChattelConfiguration config)
			: this(config, new AssetStorageSimpleFolderTree(config), false) {
		}

		/// <summary>
		/// Quick check for whether or not any upstream servers were configured.
		/// </summary>
		public bool HasUpstream => _config.SerialParallelAssetServers.Any();

		/// <summary>
		/// Ruleset for local storage operations when used as a cache for remote servers.
		/// </summary>
		[Flags]
		public enum CacheRule : uint {
			Normal = 0,
			SkipRead = 1,
			SkipWrite = 2,
		}

		/// <summary>
		/// Gets the asset from the server.
		/// </summary>
		/// <returns>The asset.</returns>
		/// <param name="assetId">Asset identifier.</param>
		/// <param name="handler">Callback delegate to hand the asset to.</param>
		/// <param name="cacheRule">Bitfield controlling how local storage is to be handled when used as a cache for remote servers.</param>
		public void GetAssetAsync(Guid assetId, AssetHandler handler, CacheRule cacheRule) {
			ArgumentNullException.ThrowIfNull(handler);
			var asset = GetAssetAsync(assetId, cacheRule).GetAwaiter().GetResult();
			handler(asset!);
		}

		/// <summary>Gets an asset, or null when missing. Cancellation stops only this caller's wait.</summary>
		public Task<StratusAsset?> GetAssetAsync(Guid assetId, CancellationToken cancellationToken = default) =>
			GetAssetAsync(assetId, CacheRule.Normal, cancellationToken);

		/// <summary>Gets an asset using the specified cache policy. Identical in-flight reads are shared.</summary>
		public Task<StratusAsset?> GetAssetAsync(Guid assetId, CacheRule cacheRule, CancellationToken cancellationToken = default) {
			if (cancellationToken.IsCancellationRequested) {
				return Task.FromCanceled<StratusAsset?>(cancellationToken);
			}
			if (assetId == Guid.Empty) {
				return Task.FromResult<StratusAsset?>(null);
			}
			var key = (assetId, cacheRule);
			var pending = _idsBeingFetched.GetOrAdd(key, _ => new Lazy<Task<StratusAsset?>>(() => Task.Run(async () => {
				try {
					return await FetchAssetAsync(assetId, cacheRule).ConfigureAwait(false);
				}
				finally {
					_idsBeingFetched.TryRemove(key, out var removed);
				}
			})));
			var operation = pending.Value;
			AssetServerTasks.ObserveFailure(operation);
			return operation.WaitAsync(cancellationToken);
		}

		private async Task<StratusAsset?> FetchAssetAsync(Guid assetId, CacheRule cacheRule) {
			if (!(cacheRule.HasFlag(CacheRule.SkipRead) && HasUpstream) && _localStorage != null) {
				var localStarted = Stopwatch.GetTimestamp();
				StratusAsset? cached;
				bool hit;
				try {
					hit = _localStorage.TryGetAsset(assetId, out cached);
				}
				catch {
					ChattelMetrics.Record(ChattelMetrics.Read, ChattelMetrics.Error, ChattelMetrics.Local, localStarted);
					throw;
				}
				ChattelMetrics.Record(ChattelMetrics.Read, hit ? ChattelMetrics.Found : ChattelMetrics.NotFound, ChattelMetrics.Local, localStarted);
				if (hit) {
					return cached;
				}
			}
            var errors = new List<Exception>();
            foreach (var servers in _config.SerialParallelAssetServers) {
                var result = await ReadGroupAsync(servers, assetId, errors).ConfigureAwait(false);
                if (result != null) {
                    if (!cacheRule.HasFlag(CacheRule.SkipWrite)) {
                        _localStorage?.StoreAsset(result);
                    }
                    return result;
                }
            }
            if (errors.Count == 1) {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            }
            if (errors.Count > 1) {
                throw new AggregateException("Unable to read asset. See inner exceptions for details.", errors);
            }
            return null;
        }

        private async Task<StratusAsset?> ReadGroupAsync(IEnumerable<IAssetServer> servers, Guid assetId, List<Exception> errors) {
            // Offload connector entry too: a synchronous throw or blocking send must not
            // prevent starting the other replicas. Observe even the tasks we leave behind.
            var pending = servers.Select(server => Task.Run(() => TimedRequestAsync(server, assetId))).ToList();
            foreach (var request in pending) {
                AssetServerTasks.ObserveFailure(request);
            }
            using var deadlineCancellation = new CancellationTokenSource();
            var deadline = Task.Delay(_readGroupTimeout, deadlineCancellation.Token);
            try {
                while (pending.Count > 0) {
                    var completed = await Task.WhenAny(pending.Cast<Task>().Append(deadline)).ConfigureAwait(false);
                    if (completed == deadline) {
                        errors.Add(new TimeoutException($"Read group timed out for asset {assetId} after {_readGroupTimeout}."));
                        return null;
                    }
                    var request = (Task<StratusAsset?>)completed;
                    pending.Remove(request);
                    try {
                        var result = await request.ConfigureAwait(false);
                        if (result != null) {
                            return result;
                        }
                    }
                    catch (Exception error) {
                        errors.Add(error);
                    }
                }
                return null;
            }
            finally {
                // Stop our timer, not the accepted transport operations. Late responses
                // cannot replace or cache a winner, and late failures remain observed.
                deadlineCancellation.Cancel();
            }
        }

		// One metrics sample per server asked, timed until it answers (a late answer of a replica left behind is still recorded).
		private static async Task<StratusAsset?> TimedRequestAsync(IAssetServer server, Guid assetId) {
			var started = Stopwatch.GetTimestamp();
			try {
				var result = await AssetServerTasks.RequestAsync(server, assetId).ConfigureAwait(false);
				ChattelMetrics.Record(ChattelMetrics.Read, result != null ? ChattelMetrics.Found : ChattelMetrics.NotFound, ChattelMetrics.SourceOf(server), started);
				return result;
			}
			catch {
				ChattelMetrics.Record(ChattelMetrics.Read, ChattelMetrics.Error, ChattelMetrics.SourceOf(server), started);
				throw;
			}
		}

		/// <summary>
		/// Gets the asset from the server using CacheRule.Normal
		/// </summary>
		/// <returns>The asset.</returns>
		/// <param name="assetId">Asset identifier.</param>
		/// <param name="handler">Callback delegate to hand the asset to.</param>
		public void GetAssetAsync(Guid assetId, AssetHandler handler) {
			GetAssetAsync(assetId, handler, CacheRule.Normal);
		}
	}
}
