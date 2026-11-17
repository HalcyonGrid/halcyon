// ChattelWriter.cs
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
	public sealed class ChattelWriter {
		private static readonly Logging.ILog LOG = Logging.LogProvider.For<ChattelWriter>();

		private readonly ChattelConfiguration _config;
		private readonly IChattelLocalStorage? _localStorage;

		private readonly ConcurrentDictionary<Guid, Lazy<Task>> _activeWrites = new ConcurrentDictionary<Guid, Lazy<Task>>();

		private readonly WriteCache? _writeCache;

		/// <summary>
		/// Initializes a new instance of the <see cref="T:ChattelWriter"/> class.
		/// </summary>
		/// <param name="config">Instance of the configuration class.</param>
		/// <param name="localStorage">Instance of the IChattelLocalStorage interface. If left null, then the default AssetStorageSimpleFolderTree will be instantiated.</param>
		/// <param name="purgeLocalStorage">Whether or not to attempt to purge local storage.</param>
		/// <exception cref="!:ChattelConfigurationException">Thrown if the are pending assets to be sent upstream and there are no upstream servers configured.</exception>
		public ChattelWriter(ChattelConfiguration config, IChattelLocalStorage? localStorage, bool purgeLocalStorage) {
			_config = config ?? throw new ArgumentNullException(nameof(config));

			if (config.LocalStorageEnabled) {
				_localStorage = localStorage ?? new AssetStorageSimpleFolderTree(config);
			}

			if (purgeLocalStorage) {
				_localStorage?.PurgeAll(null);
			}

			if (config.LocalStorageEnabled && config.WriteCacheFile != null) {
				_writeCache = new WriteCache(config.WriteCacheFile, config.WriteCacheRecordCount, this, _localStorage);
			}
		}

		/// <summary>
		/// Initializes a new instance of the <see cref="T:ChattelWriter"/> class.
		/// </summary>
		/// <param name="config">Instance of the configuration class.</param>
		/// <param name="localStorage">Instance of the IChattelLocalStorage interface. If left null, then the default AssetStorageSimpleFolderTree will be instantiated.</param>
		/// <exception cref="!:ChattelConfigurationException">Thrown if the are pending assets to be sent upstream and there are no upstream servers configured.</exception>
		public ChattelWriter(ChattelConfiguration config, IChattelLocalStorage? localStorage) : this(config, localStorage, false) {
		}

		/// <summary>
		/// Initializes a new instance of the <see cref="T:ChattelWriter"/> class.
		/// </summary>
		/// <param name="config">Instance of the configuration class.</param>
		/// <param name="purgeLocalStorage">Whether or not to attempt to purge local storage.</param>
		/// <exception cref="!:ChattelConfigurationException">Thrown if the are pending assets to be sent upstream and there are no upstream servers configured.</exception>
		public ChattelWriter(ChattelConfiguration config, bool purgeLocalStorage) : this(config, null, purgeLocalStorage) {
		}

		/// <summary>
		/// Initializes a new instance of the <see cref="T:ChattelWriter"/> class.
		/// </summary>
		/// <param name="config">Instance of the configuration class.</param>
		/// <exception cref="!:ChattelConfigurationException">Thrown if the are pending assets to be sent upstream and there are no upstream servers configured.</exception>
		public ChattelWriter(ChattelConfiguration config) : this(config, null, false) {
		}

		/// <summary>
		/// Quick check for whether or not any upstream servers were configured.
		/// </summary>
		public bool HasUpstream => _config.SerialParallelAssetServers.Any();

		/// <summary>
		/// Sends the asset to the asset servers.
		/// Throws AssetExistsException or AggregateException.
		/// </summary>
		/// <param name="asset">The asset to store.</param>
		public void PutAssetSync(StratusAsset asset) => PutAssetAsync(asset).GetAwaiter().GetResult();

		/// <summary>Stores an asset. Cancellation stops the wait; an accepted write continues to completion.</summary>
		/// <remarks>This avoids abandoning a write after local persistence. A canceled wait does not imply rollback.</remarks>
		public Task PutAssetAsync(StratusAsset asset, CancellationToken cancellationToken = default) {
			ArgumentNullException.ThrowIfNull(asset);
			if (asset.Id == Guid.Empty) {
				throw new ArgumentException("Asset cannot have zero ID.", nameof(asset));
			}
			if (cancellationToken.IsCancellationRequested) {
				return Task.FromCanceled(cancellationToken);
			}
			var pending = _activeWrites.GetOrAdd(asset.Id, _ => new Lazy<Task>(() => Task.Run(async () => {
				try {
					await PutAssetCoreAsync(asset).ConfigureAwait(false);
				}
				finally {
					_activeWrites.TryRemove(asset.Id, out var removed);
				}
			})));
			var operation = pending.Value;
			AssetServerTasks.ObserveFailure(operation);
			return operation.WaitAsync(cancellationToken);
		}

		private async Task PutAssetCoreAsync(StratusAsset asset) {
			var duplicateCheckStarted = Stopwatch.GetTimestamp();
			if (_localStorage?.TryGetAsset(asset.Id, out var existing) ?? false) {
				ChattelMetrics.Record(ChattelMetrics.Write, ChattelMetrics.Exists, ChattelMetrics.Local, duplicateCheckStarted);
				throw new AssetExistsException(asset.Id);
			}
			var exceptions = new List<Exception>();
			WriteCacheNode? activeNode = null;
			try {
				if (_localStorage != null) {
					StoreLocal(_localStorage, asset);
				}
				if (HasUpstream) {
					activeNode = _writeCache?.WriteNode(asset);
				}
				else {
					if (_localStorage == null) {
						throw new ChattelConfigurationException("No local storage or upstream server is configured.");
					}
					return;
				}
			}
			catch (Exception error) {
				exceptions.Add(error);
			}
			await StoreUpstreamAsync(asset, exceptions).ConfigureAwait(false);
			if (activeNode != null) {
				_writeCache!.ClearNode(activeNode);
			}
		}

		private static void StoreLocal(IChattelLocalStorage localStorage, StratusAsset asset) {
			var started = Stopwatch.GetTimestamp();
			try {
				localStorage.StoreAsset(asset);
			}
			catch {
				ChattelMetrics.Record(ChattelMetrics.Write, ChattelMetrics.Error, ChattelMetrics.Local, started);
				throw;
			}
			ChattelMetrics.Record(ChattelMetrics.Write, ChattelMetrics.Stored, ChattelMetrics.Local, started);
		}

		// One metrics sample per server written to, timed until it answers.
		private static async Task TimedStoreAsync(IAssetServer server, StratusAsset asset) {
			var started = Stopwatch.GetTimestamp();
			try {
				await AssetServerTasks.StoreAsync(server, asset).ConfigureAwait(false);
			}
			catch (AssetExistsException) {
				ChattelMetrics.Record(ChattelMetrics.Write, ChattelMetrics.Exists, ChattelMetrics.SourceOf(server), started);
				throw;
			}
			catch {
				ChattelMetrics.Record(ChattelMetrics.Write, ChattelMetrics.Error, ChattelMetrics.SourceOf(server), started);
				throw;
			}
			ChattelMetrics.Record(ChattelMetrics.Write, ChattelMetrics.Stored, ChattelMetrics.SourceOf(server), started);
		}

		// Recovery must bypass the local duplicate check and must not allocate another pending record.
		internal void ReplayAsset(StratusAsset asset) => StoreUpstreamAsync(asset, new List<Exception>()).GetAwaiter().GetResult();

		private async Task StoreUpstreamAsync(StratusAsset asset, List<Exception> exceptions) {
			foreach (var servers in _config.SerialParallelAssetServers) {
				// Servers this asset is configured not to go to (ChattelConfiguration.SetUploadExclusions) are left out. A group
				// with every server left out is done: the asset is, by the configuration, not for this group.
				var targets = servers.Where(server => !_config.IsExcludedFrom(server, asset)).ToList();
				if (targets.Count == 0) {
					LOG.Log(Logging.LogLevel.Debug, () => $"Asset {asset.Id} is excluded from every server of a group, not sending it.");
					return;
				}
				var errors = await Task.WhenAll(targets.Select(async server => {
					try {
						await TimedStoreAsync(server, asset).ConfigureAwait(false);
						return (Exception?)null;
					}
                    catch (AssetExistsException) {
                        // A confirmed duplicate is already durable upstream: assets are immutable.
                        // Handle it before aggregation so replay can clear its original record.
                        return null;
                    }
					catch (Exception error) {
						return error;
					}
				})).ConfigureAwait(false);
				if (errors.Any(error => error == null)) {
					return;
				}
				foreach (var error in errors) {
					if (error is AggregateException aggregate) {
						exceptions.AddRange(aggregate.InnerExceptions);
					}
					else {
						exceptions.Add(error!);
					}
				}
			}
			throw new AggregateException("Unable to store asset anywhere. See inner exceptions for details.", exceptions);
		}
	}
}
