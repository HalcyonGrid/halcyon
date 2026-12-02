// ThrottledBody.cs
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
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Aperture {
	/// <summary>Writes a reply body, spreading it over time when its capability has a bandwidth limit.</summary>
	internal static class ThrottledBody {
		/// <summary>How long to wait before asking the bucket again, as the C++ server waited.</summary>
		public static readonly TimeSpan RETRY_PERIOD = TimeSpan.FromMilliseconds(15);

		/// <param name="getBucket">
		/// The capability's current bucket, or null for no limit. Asked before every piece, so that a LIMIT that arrives
		/// part way through a transfer takes effect on the rest of it.
		/// </param>
		public static async Task WriteAsync(Stream body, IEnumerable<ReadOnlyMemory<byte>> segments, Func<TokenBucket> getBucket, TimeProvider clock, CancellationToken cancellationToken) {
			foreach (var segment in segments) {
				var remaining = segment;

				while (!remaining.IsEmpty) {
					var bucket = getBucket();

					if (bucket == null) {
						await body.WriteAsync(remaining, cancellationToken);
						break;
					}

					var size = (int)Math.Min(remaining.Length, bucket.MaxBurst);

					if (bucket.TryRemoveTokens(size)) {
						await body.WriteAsync(remaining.Slice(0, size), cancellationToken);
						remaining = remaining.Slice(size);
					}
					else {
						await Task.Delay(RETRY_PERIOD, clock, cancellationToken);
					}
				}
			}
		}
	}
}
