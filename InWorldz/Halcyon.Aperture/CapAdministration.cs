// CapAdministration.cs
//
// Author:
//       ricky <>
//
// Copyright (c) 2017 ${CopyrightHolder}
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
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Caching.Memory;

namespace Halcyon.Aperture {
	internal class CapAdministration {
		private static readonly log4net.ILog LOG = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

		private readonly ConcurrentDictionary<Guid, Capability> _caps = new ConcurrentDictionary<Guid, Capability>();

		/// <summary>
		/// Stores IDs that are invalid.  No need to disk backup, it's OK to lose this info in a restart.
		/// </summary>
		private readonly MemoryCache _negativeCache;
		private readonly MemoryCacheEntryOptions _negativeCachePolicy;
		private readonly ReaderWriterLockSlim _negativeCacheLock;

		private readonly ApertureOptions _options;
		private readonly Chattel.ChattelReader _reader;

		public CapAdministration(ApertureOptions options, Chattel.ChattelReader reader) {
			_options = options ?? throw new ArgumentNullException(nameof(options));
			_reader = reader;

			if (_options.NegativeCacheItemLifetime.TotalSeconds > 0) {
				_negativeCache = new MemoryCache(new MemoryCacheOptions());
				_negativeCacheLock = new ReaderWriterLockSlim();

				_negativeCachePolicy = new MemoryCacheEntryOptions {
					SlidingExpiration = _options.NegativeCacheItemLifetime,
				};
			}
		}

		private bool TokenMatches(string adminToken) {
			return adminToken != null && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
				System.Text.Encoding.UTF8.GetBytes(adminToken),
				System.Text.Encoding.UTF8.GetBytes(_options.AdminToken ?? string.Empty)
			);
		}

		/// <summary>Registers a capability. Registering one that exists is not an error (as in the C++ server); a bandwidth, if given, replaces its limit.</summary>
		public bool AddCap(string adminToken, Guid id, uint? bandwidth = null) {
			if (!TokenMatches(adminToken)) {
				throw new InvalidAdminTokenException();
			}

			var cap = _caps.GetOrAdd(id, _ => new Capability(_reader, _options));
			if (bandwidth != null) {
				cap.BandwidthLimit = bandwidth.Value;
			}

			return true;
		}

		public bool RemoveCap(string adminToken, Guid id) {
			if (!TokenMatches(adminToken)) {
				throw new InvalidAdminTokenException();
			}

			if (_caps.TryRemove(id, out Capability cap)) {
				cap.PurgeAndKill(); // Make sure to purge the cap.
			}

			return true; // Removing a capability that is already gone is fine: the simulator removes the one capability twice.
		}

		public bool PauseCap(string adminToken, Guid id) {
			if (!TokenMatches(adminToken)) {
				throw new InvalidAdminTokenException();
			}

			if (_caps.TryGetValue(id, out Capability cap)) {
				cap.Pause();
			}

			return true;
		}

		public bool ResumeCap(string adminToken, Guid id) {
			if (!TokenMatches(adminToken)) {
				throw new InvalidAdminTokenException();
			}

			if (_caps.TryGetValue(id, out Capability cap)) {
				cap.Resume();
			}

			return true;
		}

		/// <summary>The most the viewer's bandwidth slider can ask for (bytes per second).</summary>
		public const uint VIEWER_BANDWIDTH_MAX = 319000;

		/// <summary>What a request for the slider's maximum is raised to (at least): about 5 Mbit instead of 2.5.</summary>
		public const uint VIEWER_BANDWIDTH_MAX_REPLACEMENT = 625000;

		/// <summary>The bucket of a capability, or null if it is unknown or has no limit.</summary>
		public TokenBucket GetBucket(Guid id) {
			return _caps.TryGetValue(id, out Capability cap) ? cap.Bucket : null;
		}

		/// <summary>
		/// Sets the bandwidth limit of a capability, with the C++ server's rule: a viewer asking for the slider's maximum
		/// (319,000 bytes per second) is given at least 625,000. ADDCAP's limit is not adjusted, as in the C++ server.
		/// </summary>
		public bool LimitCap(string adminToken, Guid id, uint bandwidth = 0) {
			if (!TokenMatches(adminToken)) {
				throw new InvalidAdminTokenException();
			}

			if (bandwidth >= VIEWER_BANDWIDTH_MAX) {
				bandwidth = Math.Max(VIEWER_BANDWIDTH_MAX_REPLACEMENT, bandwidth);
			}

			if (_caps.TryGetValue(id, out Capability cap)) {
				cap.BandwidthLimit = bandwidth;

				return true;
			}

			return false;
		}

		public void RequestTextureAssetOnCap(Guid capId, Guid assetId, AssetRequest.AssetRequestHandler handler, AssetRequest.AssetErrorHandler errHandler) {
			handler = handler ?? throw new ArgumentNullException(nameof(handler));
			errHandler = errHandler ?? throw new ArgumentNullException(nameof(errHandler));

			if (_negativeCache != null) {
				_negativeCacheLock.EnterReadLock();
				var negCacheContainsId = false;
				try {
					negCacheContainsId = _negativeCache.TryGetValue(assetId.ToString("N"), out _);
				}
				finally {
					_negativeCacheLock.ExitReadLock();
				}

				if (negCacheContainsId) {
					errHandler(new AssetError {
						Error = AssetErrorType.AssetTypeWrong,
					});
					return;
				}
			}

			if (_caps.TryGetValue(capId, out Capability cap)) {
				cap.RequestAsset(
					assetId,
					(asset) => {
						if (!_options.ValidTypes.Any(type => type == asset.Type)) {
							if (_negativeCache != null) {
								_negativeCacheLock.EnterWriteLock();
								try {
									_negativeCache.Set(assetId.ToString("N"), 0, _negativeCachePolicy);
								}
								finally {
									_negativeCacheLock.ExitWriteLock();
								}
							}

							errHandler(new AssetError {
								Error = AssetErrorType.AssetTypeWrong,
							});
							return;
						}

						switch (asset.Type) {
							case 0:
							case 12:
							case 18:
							case 19:
								handler(asset);
							break;
							default:
								errHandler(new AssetError {
									Error = AssetErrorType.AssetTypeWrong,
								});
							break;
						}
					},
					errHandler
				);

				return;
			}

			errHandler(new AssetError {
				Error = AssetErrorType.CapabilityIdUnknown,
			});
		}

		public void RequestMeshAssetOnCap(Guid capId, Guid assetId, AssetRequest.AssetRequestHandler handler, AssetRequest.AssetErrorHandler errHandler) {
			handler = handler ?? throw new ArgumentNullException(nameof(handler));
			errHandler = errHandler ?? throw new ArgumentNullException(nameof(errHandler));

			if (_negativeCache != null) {
				_negativeCacheLock.EnterReadLock();
				var negCacheContainsId = false;
				try {
					negCacheContainsId = _negativeCache.TryGetValue(assetId.ToString("N"), out _);
				}
				finally {
					_negativeCacheLock.ExitReadLock();
				}

				if (negCacheContainsId) {
					errHandler(new AssetError {
						Error = AssetErrorType.AssetTypeWrong,
					});
					return;
				}
			}

			if (_caps.TryGetValue(capId, out Capability cap)) {
				cap.RequestAsset(
					assetId,
					(asset) => {
						if (!_options.ValidTypes.Any(type => type == asset.Type)) {
							if (_negativeCache != null) {
								_negativeCacheLock.EnterWriteLock();
								try {
									_negativeCache.Set(assetId.ToString("N"), 0, _negativeCachePolicy);
								}
								finally {
									_negativeCacheLock.ExitWriteLock();
								}
							}

							errHandler(new AssetError {
								Error = AssetErrorType.AssetTypeWrong,
							});
							return;
						}

						if (asset.Type == 49) {
							handler(asset);
						}
						else {
							errHandler(new AssetError {
								Error = AssetErrorType.AssetTypeWrong,
							});
						}
					},
					errHandler
				);

				return;
			}

			errHandler(new AssetError {
				Error = AssetErrorType.CapabilityIdUnknown,
			});
		}
	}
}
