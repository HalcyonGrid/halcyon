// Capability.cs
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
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using InWorldz.Data.Assets.Stratus;

namespace Halcyon.Aperture {
	internal class Capability {
		private static readonly log4net.ILog LOG = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

		public const uint MAX_QUEUED_REQUESTS = 50;

		private readonly Chattel.ChattelReader _reader;
		private readonly ApertureOptions _options;

		public Capability(Chattel.ChattelReader reader, ApertureOptions options) {
			_reader = reader;
			_options = options ?? throw new ArgumentNullException(nameof(options));
		}

		public bool IsActive { get; protected set; } = true;

		private uint _bandwidthLimit;
		private TokenBucket _bucket;

		/// <summary>Bytes per second this capability may send, shared by all its requests; 0 for no limit. Setting it starts a new bucket.</summary>
		public uint BandwidthLimit {
			get => _bandwidthLimit;
			set {
				_bandwidthLimit = value;
				System.Threading.Volatile.Write(ref _bucket, value == 0 ? null : new TokenBucket(value, _options.Clock));
			}
		}

		/// <summary>The bucket of the current limit, or null if there is none.</summary>
		public TokenBucket Bucket => System.Threading.Volatile.Read(ref _bucket);

		// Guards IsActive, _killed and _requests. Held only to look at or change them, never while an asset is read or an answer given.
		private readonly object _gate = new object();

		private bool _killed;

		private readonly Queue<AssetRequest> _requests = new Queue<AssetRequest>();

		public void RequestAsset(Guid assetId, AssetRequest.AssetRequestHandler handler, AssetRequest.AssetErrorHandler errHandler) {
			AssetRequest dropped = null;
			var cannotQueue = false;

			lock (_gate) {
				if (IsActive) {
					// Not paused: fall through to read it, below.
				}
				else if (_killed) {
					cannotQueue = true; // Removed. Nothing will ever resume this.
				}
				else {
					_requests.Enqueue(new AssetRequest(assetId, handler, errHandler));

					if (_requests.Count > MAX_QUEUED_REQUESTS) {
						dropped = _requests.Dequeue(); // The oldest goes, as in the C++ server.
					}

					if (dropped == null) {
						return;
					}
				}
			}

			if (!cannotQueue && dropped == null) {
				// Not paused, query Chattel.
				HandleRequest(assetId, handler, errHandler);
				return;
			}

			var errors = new Queue<Exception>(); // Have to make sure both operations below happen, even if they throw.

			if (cannotQueue) {
				try {
					errHandler(new AssetError {
						Error = AssetErrorType.QueueFilled,
					});
				}
				catch (Exception e) {
					errors.Enqueue(e);
				}
			}

			try {
				dropped?.Respond(new AssetError {
					Error = AssetErrorType.QueueFilled,
				});
			}
			catch (Exception e) {
				errors.Enqueue(e);
			}

			if (errors.Count > 0) {
				throw new AggregateException(errors);
			}
		}

		public void Pause() {
			lock (_gate) {
				IsActive = false;
			}
		}

		public void PurgeAndKill() {
			Queue<AssetRequest> queued;

			lock (_gate) { // Stops more requests being added to this cap, and waits on any being added.
				_killed = true;
				IsActive = false;
				queued = TakeQueue();
			}

			Fulfill(queued);
		}

		public void Resume() {
			Queue<AssetRequest> queued;

			lock (_gate) {
				IsActive = true;
				queued = TakeQueue();
			}

			Fulfill(queued);
		}

		private Queue<AssetRequest> TakeQueue() {
			var queued = new Queue<AssetRequest>(_requests);
			_requests.Clear();
			return queued;
		}

		/// <summary>
		/// Starts reading the assets for the requests that were held, in the order they came in; each is answered, once, when its
		/// read completes. The RESUME or REMCAP that released them does not wait for the reads, as the C++ server did not.
		/// </summary>
		private void Fulfill(Queue<AssetRequest> queued) {
			foreach (var assetRequest in queued) {
				HandleRequest(assetRequest.AssetId, assetRequest.Respond, assetRequest.Respond);
			}
		}

		/// <summary>
		/// Starts the read and returns; the answer goes to <paramref name="handler"/> or <paramref name="errHandler"/> when it is done.
		/// No thread waits on the asset server meanwhile.
		/// </summary>
		private void HandleRequest(Guid assetId, AssetRequest.AssetRequestHandler handler, AssetRequest.AssetErrorHandler errHandler) {
			var reader = _reader;
			if (reader == null) {
				// There's no Chattel. Fail.
				errHandler(new AssetError {
					Error = AssetErrorType.ConfigIncorrect,
					Message = "Chattel was null!",
				});
				return;
			}

			_ = ReadAndAnswerAsync(reader, assetId, handler, errHandler);
		}

		private async Task ReadAndAnswerAsync(Chattel.ChattelReader reader, Guid assetId, AssetRequest.AssetRequestHandler handler, AssetRequest.AssetErrorHandler errHandler) {
			StratusAsset asset;
			try {
				asset = await reader.GetAssetAsync(assetId).ConfigureAwait(false);
			}
			catch (Exception e) {
				// No asset server could answer: that is not evidence that the asset is missing.
				AnswerError(assetId, errHandler, AssetErrorType.ReadFailed, e.Message);
				return;
			}

			if (asset == null) {
				AnswerError(assetId, errHandler, AssetErrorType.AssetIdUnknown, $"Could not find any asset with ID {assetId}");
				return;
			}

			// Whether the type is served is judged by the handler (CapAdministration), which also remembers a type that is not in the
			// negative cache: rejecting it here first left that cache always empty.

			try {
				handler(asset);
			}
			catch (Exception e) when (!(e is AssetAlreadySetException)) {
				// Not answered (a held request's handler throws before it counts as answered), so answer it with the failure.
				AnswerError(assetId, errHandler, AssetErrorType.ReadFailed, e.Message);
			}
			catch (Exception e) {
				LOG.Error($"Answering the request for asset {assetId} failed.", e);
			}
		}

		/// <summary>Nobody is left to throw to once a read has completed, so a failure to answer is logged.</summary>
		private static void AnswerError(Guid assetId, AssetRequest.AssetErrorHandler errHandler, AssetErrorType error, string message) {
			try {
				errHandler(new AssetError {
					Error = error,
					Message = message,
				});
			}
			catch (Exception e) {
				LOG.Error($"Answering the request for asset {assetId} with {error} failed.", e);
			}
		}
	}
}
