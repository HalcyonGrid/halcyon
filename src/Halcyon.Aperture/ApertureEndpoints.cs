// ApertureEndpoints.cs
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
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;

namespace Halcyon.Aperture {
	/// <summary>
	/// The HTTP surface of Aperture: the control routes the simulator calls and the asset route viewers call.
	/// The paths, status codes and headers are those of f-stop (and, before it, the C++ Aperture); see docs/aperture/api.md.
	/// </summary>
	internal static class ApertureEndpoints {
		private static readonly log4net.ILog LOG = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

		public const string BASE_PATH = "/CAPS/HTT";

		/// <summary>5 is arbitrary. In reality ranges should be few, lots of ranges usually mean an attack.</summary>
		private const int MAX_RANGES = 5;

		public static void Map(IEndpointRouteBuilder app) {
			var group = app.MapGroup(BASE_PATH);

			group.MapGet("/TEST", (HttpContext context) => {
				LOG.Debug($"Test called by {context.Connection.RemoteIpAddress}");

				return Results.Text("OK");
			});

			// The bandwidth of ADDCAP, and LIMIT, are checked and answered (the token, the number) and change nothing (ADR aperture/0001): a region of the
			// previous minor sends them during a rolling upgrade (ADR 0047). Until 11.0.
			group.MapGet("/ADDCAP/{adminToken}/{capId:guid}/{bandwidth?}", (HttpContext context, CapAdministration caps, string adminToken, Guid capId, string bandwidth) => {
				if (!TryParseBandwidth(context, capId, bandwidth, out var limit)) {
					return Reply.BadRequest();
				}

				return Control(context, () => caps.AddCap(adminToken, capId, limit));
			});

			group.MapGet("/REMCAP/{adminToken}/{capId:guid}", (HttpContext context, CapAdministration caps, string adminToken, Guid capId) =>
				Control(context, () => caps.RemoveCap(adminToken, capId)));

			group.MapGet("/PAUSE/{adminToken}/{capId:guid}", (HttpContext context, CapAdministration caps, string adminToken, Guid capId) =>
				Control(context, () => caps.PauseCap(adminToken, capId)));

			group.MapGet("/RESUME/{adminToken}/{capId:guid}", (HttpContext context, CapAdministration caps, string adminToken, Guid capId) =>
				Control(context, () => caps.ResumeCap(adminToken, capId)));

			group.MapGet("/LIMIT/{adminToken}/{capId:guid}/{bandwidth?}", (HttpContext context, CapAdministration caps, string adminToken, Guid capId, string bandwidth) => {
				if (!TryParseBandwidth(context, capId, bandwidth, out var limit)) {
					return Reply.BadRequest();
				}

				if (limit == null) { // The C++ Aperture answers a LIMIT without a limit with a bad request, not with "unlimited".
					LOG.Warn($"Invalid limit from {context.Connection.RemoteIpAddress} on cap {capId}: no bandwidth given");
					return Reply.BadRequest();
				}

				return Control(context, () => caps.LimitCap(adminToken, capId, limit.Value));
			});

			group.MapGet("/{capId:guid}", GetAssetAsync);
		}

		private static bool TryParseBandwidth(HttpContext context, Guid capId, string bandwidth, out uint? limit) {
			limit = null;

			if (bandwidth == null) {
				return true;
			}

			if (!uint.TryParse(bandwidth, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)) {
				LOG.Warn($"Invalid bandwidth spec from {context.Connection.RemoteIpAddress} on cap {capId}: bandwidth must be a non-negative whole number ({bandwidth})");
				return false;
			}

			limit = parsed;
			return true;
		}

		private static IResult Control(HttpContext context, Func<bool> action) {
			try {
				return action() ? Reply.Ok() : Reply.BadRequest();
			}
			catch (InvalidAdminTokenException) {
				LOG.Warn($"Invalid admin token from {context.Connection.RemoteIpAddress}");
			}

			return Reply.BadRequest();
		}

		private static async Task<IResult> GetAssetAsync(HttpContext context, CapAdministration caps, Guid capId) {
			var remote = context.Connection.RemoteIpAddress;
			var query = context.Request.Query;

			// Which asset the viewer is asking for is named by the query parameter: texture_id and mesh_id, and for ViewerAsset
			// "{asset type name}_id" (sound_id, animatn_id, ...). Exactly one is expected.
			var named = AssetKinds.AllParameters.Where(query.ContainsKey).ToList();

			if (named.Count == 0) {
				LOG.Warn($"Bad request for asset from {remote}: no asset ID parameter supplied");
				ApertureMetrics.Request(ApertureMetrics.Other, ApertureMetrics.BadRequest);
				return Reply.BadRequest();
			}

			if (named.Count > 1) {
				// Difference from the C++ Aperture, which continues and only uses the texture_id when both texture_id and mesh_id are specc'd.
				LOG.Warn($"Bad request for asset from {remote}: more than one asset ID parameter supplied: {string.Join(", ", named)}");
				ApertureMetrics.Request(ApertureMetrics.Other, ApertureMetrics.BadRequest);
				return Reply.BadRequest();
			}

			// What the request is called in the metrics: a texture, a mesh, or anything else a viewer asks for.
			var metricKind = named[0] == AssetKinds.Texture.Parameter ? ApertureMetrics.Texture
				: named[0] == AssetKinds.Mesh.Parameter ? ApertureMetrics.Mesh
				: ApertureMetrics.Other;

			if (AssetKinds.NeverServed.ContainsKey(named[0])) {
				// Scripts, notecards and the rest need an inventory permission check to read: answered like an unknown ID.
				LOG.Warn($"Request from {remote} for an asset type that is never served ({named[0]}) on cap {capId}");
				ApertureMetrics.Request(ApertureMetrics.Other, ApertureMetrics.NotFound);
				return Reply.NotFound();
			}

			var kind = AssetKinds.ByParameter(named[0]);
			if (!Guid.TryParse(query[named[0]].ToString(), out var assetId)) {
				LOG.Warn($"Bad request for asset from {remote}: the {named[0]} is not a UUID.");
				ApertureMetrics.Request(metricKind, ApertureMetrics.BadRequest);
				return Reply.BadRequest();
			}

			// As per RFC7233: "An origin server MUST ignore a Range header field that contains a range unit it does not understand."
			var rangeHeader = context.Request.Headers.Range.Count > 0 ? string.Join(",", context.Request.Headers.Range.ToArray()) : null;
			List<Range> ranges = null;
			var rangeBad = false;

			if (rangeHeader?.StartsWith("bytes=", StringComparison.Ordinal) ?? false) {
				try {
					ranges = Range.ParseRanges(rangeHeader).ToList();
				}
				catch (FormatException) {
					LOG.Warn($"Bad range header for asset from {remote}. Requested header doesn't match RFC7233: {rangeHeader}");
					rangeBad = true;
				}
				catch (ArgumentOutOfRangeException e) {
					LOG.Warn($"Bad range header for asset from {remote}: {rangeHeader}", e);
					rangeBad = true;
				}

				if ((ranges?.Count ?? 0) > MAX_RANGES) {
					LOG.Warn($"Too many ranges requested from {remote}: {rangeHeader}");
					rangeBad = true;
				}
			}

			// RunContinuationsAsynchronously: the callbacks below run where Chattel's read completes, or inside a control request (a full pause
			// queue); the rest of this request must not.
			var completion = new TaskCompletionSource<IResult>(TaskCreationOptions.RunContinuationsAsynchronously);
			using var aborted = context.RequestAborted.Register(() => completion.TrySetCanceled());

			// The request's outcome for the metrics: the one the answer that wins the race to complete it gives, counted once (for an asset that is sent,
			// by its reply: below).
			var answered = new object();
			string outcome = null;

			void answer(string answerOutcome, IResult result) {
				lock (answered) {
					if (outcome != null) {
						return;
					}

					outcome = answerOutcome;
				}

				completion.TrySetResult(result);
			}

			void errorHandler(AssetError error) {
				switch (error.Error) {
					case AssetErrorType.CapabilityIdUnknown:
						LOG.Warn($"Request on nonexistent cap from {remote} {error.Message}");
						answer(ApertureMetrics.NotFound, Reply.NotFound());
					break;
					case AssetErrorType.AssetTypeWrong:
						LOG.Warn($"Request for wrong kind of asset from {remote} {error.Message}");
						answer(ApertureMetrics.NotFound, Reply.NotFound());
					break;
					case AssetErrorType.ConfigIncorrect:
						LOG.Warn($"Configuration incomplete! {error.Message}");
						answer(ApertureMetrics.Error, Reply.InternalServerError());
					break;
					case AssetErrorType.AssetIdUnknown:
						LOG.Warn($"Request for unknown asset from {remote} {error.Message}");
						answer(ApertureMetrics.NotFound, Reply.NotFound());
					break;
					case AssetErrorType.QueueFilled:
						LOG.Warn($"Request from {remote} had to be dropped because cap {capId} is paused and filled. {error.Message}");
						answer(ApertureMetrics.Unavailable, Reply.ServiceUnavailable());
					break;
					case AssetErrorType.ReadFailed:
						// The asset server could not be read: 500, which viewers retry, as the C++ server answered while WHIP was down.
						LOG.Error($"Failed to get {named[0]} {assetId} for {remote} on cap {capId}: {error.Message}");
						answer(ApertureMetrics.Error, Reply.InternalServerError());
					break;
					default:
						LOG.Warn($"Request from {remote} had unexpected error! {error.Message}");
						answer(ApertureMetrics.Error, Reply.InternalServerError());
					break;
				}
			}

			void assetHandler(Chattel.Stratus.StratusAsset asset) {
				answer(rangeBad ? ApertureMetrics.BadRequest : ApertureMetrics.Success, AssetReply.Create(capId, asset, ranges, rangeBad, metricKind));
			}

			try {
				caps.RequestAssetOnCap(capId, assetId, kind, assetHandler, errorHandler);
			}
			catch (Exception e) {
				LOG.Error($"Failed to get {named[0]} {assetId} for {remote} on cap {capId}.", e);
				answer(ApertureMetrics.Error, Reply.InternalServerError());
			}

			try {
				var result = await completion.Task;

				// An asset that is sent is counted by its reply, when the body has been written or the viewer has gone (AssetReply); any other answer now.
				if (!(result is AssetReply)) {
					ApertureMetrics.Request(metricKind, outcome ?? ApertureMetrics.Error);
				}

				return result;
			}
			catch (TaskCanceledException) {
				// The viewer went away while its request was held (paused) or being read; nobody is left to answer.
				ApertureMetrics.Request(metricKind, ApertureMetrics.Aborted);
				return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
			}
		}
	}
}
