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

		private readonly ConcurrentDictionary<Guid, Capability> _caps = new ConcurrentDictionary<Guid, Capability>();

		/// <summary>
		/// Stores IDs that are invalid.  No need to disk backup, it's OK to lose this info in a restart.
		/// </summary>
		private readonly MemoryCache _negativeCache;
		private readonly MemoryCacheEntryOptions _negativeCachePolicy;
		private readonly ReaderWriterLockSlim _negativeCacheLock;

		private readonly ApertureOptions _options;
		private readonly Chattel.ChattelReader _reader;

		/// <summary>The server's send limit, shared by every capability's replies; null when there is none.</summary>
		public SendLimit SendLimit { get; }

		public CapAdministration(ApertureOptions options, Chattel.ChattelReader reader) {
			_options = options ?? throw new ArgumentNullException(nameof(options));
			_reader = reader;

			if (_options.MaxSendBytesPerSecond > 0) {
				SendLimit = new SendLimit(_options.MaxSendBytesPerSecond, _options.Clock);
			}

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

		/// <summary>
		/// Registers a capability. Registering one that exists is not an error (as in the C++ server). A bandwidth is accepted and ignored: a region
		/// of the previous minor sends one during a rolling upgrade (ADR 0047), and nothing limits one capability (ADR aperture/0001). Until 11.0.
		/// </summary>
		public bool AddCap(string adminToken, Guid id, uint? bandwidth = null) {
			if (!TokenMatches(adminToken)) {
				throw new InvalidAdminTokenException();
			}

			_caps.GetOrAdd(id, _ => new Capability(_reader, _options));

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

		/// <summary>
		/// Answers LIMIT and changes nothing: true for a registered capability, false (a bad request) for one that is not. A region of the
		/// previous minor sends it during a rolling upgrade (ADR 0047); nothing limits one capability (ADR aperture/0001). Until 11.0.
		/// </summary>
		public bool LimitCap(string adminToken, Guid id, uint bandwidth = 0) {
			if (!TokenMatches(adminToken)) {
				throw new InvalidAdminTokenException();
			}

			return _caps.ContainsKey(id);
		}

		public void RequestTextureAssetOnCap(Guid capId, Guid assetId, AssetRequest.AssetRequestHandler handler, AssetRequest.AssetErrorHandler errHandler) =>
			RequestAssetOnCap(capId, assetId, AssetKinds.Texture, handler, errHandler);

		public void RequestMeshAssetOnCap(Guid capId, Guid assetId, AssetRequest.AssetRequestHandler handler, AssetRequest.AssetErrorHandler errHandler) =>
			RequestAssetOnCap(capId, assetId, AssetKinds.Mesh, handler, errHandler);

		/// <summary>
		/// Reads an asset for a capability and hands it to <paramref name="handler"/> if it is of a type that <paramref name="kind"/> is
		/// answered with, is among the configured valid types, and is not one that is never served; anything else goes to
		/// <paramref name="errHandler"/>, once.
		/// </summary>
		public void RequestAssetOnCap(Guid capId, Guid assetId, AssetKind kind, AssetRequest.AssetRequestHandler handler, AssetRequest.AssetErrorHandler errHandler) {
			kind = kind ?? throw new ArgumentNullException(nameof(kind));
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
						Message = $"{kind.Parameter}={assetId}: an asset of a type that is not served (remembered from an earlier request)",
					});
					return;
				}
			}

			if (_caps.TryGetValue(capId, out Capability cap)) {
				cap.RequestAsset(
					assetId,
					(asset) => {
						if (AssetKinds.NeverServedTypes.Contains(asset.Type) || !_options.ValidTypes.Any(type => type == asset.Type)) {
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
								Message = $"{kind.Parameter}={assetId}: the asset is of type {asset.Type}, which is never served or not among the allowed types",
							});
							return;
						}

						if (kind.Types.Contains(asset.Type)) {
							handler(asset);
						}
						else {
							errHandler(new AssetError {
								Error = AssetErrorType.AssetTypeWrong,
								Message = $"{kind.Parameter}={assetId}: the asset is of type {asset.Type}, which a {kind.Parameter} request is not answered with",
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
