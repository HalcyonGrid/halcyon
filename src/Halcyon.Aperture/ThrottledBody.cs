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
using System.Buffers;
using System.Collections.Generic;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Aperture {
	/// <summary>Writes a reply body: straight out with no send limit, or in pieces, each when the server's send limit gives the capability a turn and
	/// this reply is the capability's oldest waiting.</summary>
	internal static class ThrottledBody {
		/// <param name="limit">The server's send limit, or null for none.</param>
		/// <param name="capability">Whose turn the pieces are taken in.</param>
		/// <returns>True when the whole body was written; false when the viewer's connection is gone, and the rest is not written.</returns>
		public static async Task<bool> WriteAsync(PipeWriter body, IEnumerable<ReadOnlyMemory<byte>> segments, SendLimit limit, Guid capability, CancellationToken cancellationToken) {
			long? order = null; // the reply's place in its capability's order: its oldest reply is sent first

			foreach (var segment in segments) {
				if (limit == null) {
					if (!await WritePieceAsync(body, segment, cancellationToken)) {
						return false;
					}

					continue;
				}

				order ??= limit.NextOrder();
				var remaining = segment;

				while (!remaining.IsEmpty) {
					var granted = await limit.WaitTurnAsync(capability, order.Value, Math.Min(remaining.Length, SendLimit.PIECE_BYTES), cancellationToken);

					if (!await WritePieceAsync(body, remaining.Slice(0, granted), cancellationToken)) {
						return false;
					}

					remaining = remaining.Slice(granted);
				}
			}

			return true;
		}

		/// <summary>
		/// Writes and flushes one piece. False when the connection is gone: Kestrel takes a write to a connection the viewer has closed without an error and
		/// without cancelling the request, and says so only in the result of a flush.
		/// </summary>
		private static async Task<bool> WritePieceAsync(PipeWriter body, ReadOnlyMemory<byte> piece, CancellationToken cancellationToken) {
			body.Write(piece.Span);
			var result = await body.FlushAsync(cancellationToken);
			return !result.IsCompleted && !result.IsCanceled;
		}
	}
}
