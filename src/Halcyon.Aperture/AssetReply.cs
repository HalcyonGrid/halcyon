// AssetReply.cs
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
using System.Text;
using System.Threading.Tasks;
using Chattel.Stratus;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Halcyon.Aperture {
	/// <summary>An asset (or ranges of it) going out to a viewer. Content-Length is always set, so the reply is never chunked.</summary>
	internal sealed class AssetReply : IResult {
		private readonly int _status;
		private readonly string _contentType;
		private readonly string _contentRange;
		private readonly IReadOnlyList<ReadOnlyMemory<byte>> _segments;
		private readonly Guid _capId;
		private readonly string _etag;
		private readonly string _kind;

		private AssetReply(Guid capId, string etag, int status, string contentType, string contentRange, IReadOnlyList<ReadOnlyMemory<byte>> segments, string kind) {
			_kind = kind;
			_capId = capId;
			_etag = etag;
			_status = status;
			_contentType = contentType;
			_contentRange = contentRange;
			_segments = segments;
		}

		/// <param name="kind">What the reply is called in the metrics (<see cref="ApertureMetrics"/>): texture, mesh or other.</param>
		public static IResult Create(Guid capId, StratusAsset asset, IReadOnlyCollection<Range> requestedRanges, bool rangeBad, string kind = ApertureMetrics.Other) {
			var size = asset.Data?.Length ?? 0;

			if (rangeBad) {
				return Reply.RangeNotSatisfiable(size);
			}

			IEnumerable<Range> ranges = requestedRanges;

			if (ranges != null) {
				try {
					// Sorting the ranges breaks RFC7233 Section 4.1's "the server SHOULD send the parts in the same order" that it got them,
					// but it also notes "a client cannot rely on receiving ... the same order that it requested."
					// The spec also says "A client that is requesting multiple ranges SHOULD list those ranges in ascending order..."
					// Thus I can sort how I deem fit, and I'm gonna.  Ask crazy byte orders expect a sane response or none at all.
					ranges = Range.SortAndCoalesceRanges(ranges, size).ToList();
				}
				catch (Exception e) when (e is IndexOutOfRangeException || e is ArgumentOutOfRangeException) {
					return Reply.RangeNotSatisfiable(size);
				}

				if (ranges.Count() == 1) {
					var only = ranges.First();
					if (only.Min == 0 && only.Max == size - 1) {
						ranges = null; // Same as if there was no range header sent.
					}
				}
			}

			var contentType = GetContentType(asset);
			var etag = $"\"{asset.Id:N}\""; // Assets are immutable: an ID is one set of bytes for ever.
			var data = asset.Data ?? Array.Empty<byte>();

			if (ranges == null) { // Everything was requested, so send it all!
				return new AssetReply(capId, etag, StatusCodes.Status200OK, contentType, null, new[] { new ReadOnlyMemory<byte>(data) }, kind);
			}

			if (ranges.Count() == 1) { // Single part partial response
				var range = ranges.First();

				return new AssetReply(capId, etag, 
					StatusCodes.Status206PartialContent,
					contentType,
					$"bytes {range.Min}-{range.Max}/{size}",
					new[] { new ReadOnlyMemory<byte>(data, range.Min.Value, range.Max.Value - range.Min.Value + 1) },
					kind
				);
			}

			// Multipart partial response.
			// Separator is a GUID with some constant strings to make it easier to see by humans and less likely to collide with any values in the data.
			var boundary = $"++++{Guid.NewGuid():N}++++";
			var segments = new List<ReadOnlyMemory<byte>> {
				Encoding.ASCII.GetBytes("\r\n"), // Because http://www.underealm.com/code/2015/08/rfc7233-is-wrong/
			};

			foreach (var range in ranges) {
				segments.Add(Encoding.ASCII.GetBytes($"\r\n--{boundary}\r\nContent-Type: {contentType}\r\nContent-Range: bytes {range.Min}-{range.Max}/{size}\r\n\r\n"));
				segments.Add(new ReadOnlyMemory<byte>(data, range.Min.Value, range.Max.Value - range.Min.Value + 1));
			}

			segments.Add(Encoding.ASCII.GetBytes($"\r\n--{boundary}-- \r\n"));

			return new AssetReply(capId, etag, StatusCodes.Status206PartialContent, $"multipart/byteranges; boundary={boundary}", null, segments, kind);
		}

		/// <summary>The content type the viewer expects for the asset's type, as the C++ Aperture sends them.</summary>
		private static string GetContentType(StratusAsset asset) {
			switch (asset.Type) {
				case 0: // Texture
					return "image/x-j2c";
				case 12: // TextureTGA
				case 18: // ImageTGA
					return "image/x-tga";
				case 19: // ImageJPEG
					return "image/jpeg";
				case 49: // Mesh
					return "application/vnd.ll.mesh";
				default: // What ViewerAsset sends: viewers read the body as raw bytes and never look at the content type.
					return "application/octet-stream";
			}
		}

		/// <summary>
		/// Writes the reply, and counts the request in <c>halcyon.aperture.requests</c> when the writing ends: <c>success</c> (and its bytes in
		/// <c>halcyon.aperture.sent</c>) when the body was written in full, <c>aborted</c> when the viewer went away before that, while the reply
		/// waited for a turn or part way through its body.
		/// </summary>
		public async Task ExecuteAsync(HttpContext httpContext) {
			var response = httpContext.Response;

			response.Headers.CacheControl = "public, max-age=86400";
			response.Headers.ETag = _etag;

			if (_status == StatusCodes.Status200OK && httpContext.Request.Headers.IfNoneMatch.Any(value => value == _etag || value == "*")) {
				response.StatusCode = StatusCodes.Status304NotModified; // No body, so no Content-Length.
				ApertureMetrics.Request(_kind, ApertureMetrics.Success);
				return;
			}

			response.StatusCode = _status;
			response.ContentType = _contentType;
			var length = _segments.Sum(segment => (long)segment.Length);
			response.ContentLength = length;
			if (_contentRange != null) {
				response.Headers.ContentRange = _contentRange;
			}

			var caps = httpContext.RequestServices.GetRequiredService<CapAdministration>();

			bool written;
			try {
				written = await ThrottledBody.WriteAsync(response.BodyWriter, _segments, caps.SendLimit, _capId, httpContext.RequestAborted);
			}
			catch (Exception e) when (e is OperationCanceledException || e is IOException) {
				// The viewer went away while the reply waited for a turn, or a write to its connection failed: nobody is left to answer.
				written = false;
			}
			catch {
				ApertureMetrics.Request(_kind, ApertureMetrics.Error);
				throw;
			}

			if (!written || httpContext.RequestAborted.IsCancellationRequested) {
				ApertureMetrics.Request(_kind, ApertureMetrics.Aborted);
				return;
			}

			ApertureMetrics.Request(_kind, ApertureMetrics.Success);
			// Once per reply, written in full: a reply the viewer cut off is not counted as sent.
			ApertureMetrics.BytesSent(_kind, length);
		}
	}
}
