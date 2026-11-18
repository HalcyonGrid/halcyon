// TokenBucket.cs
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

namespace Halcyon.Aperture {
	/// <summary>
	/// Rate limits outbound transfers, ported from the C++ Aperture's TokenBucket: one bucket per capability, holding at most
	/// one second's worth of bytes, which starts full and is refilled with time. It is the only thing that knows what time it is,
	/// through the <see cref="TimeProvider"/> it is given, so that tests can run it on a clock they control.
	/// </summary>
	internal sealed class TokenBucket {
		private readonly object _lock = new object();
		private readonly TimeProvider _clock;
		private readonly double _bytesPerSecond;

		private double _tokens;
		private long _lastDrip;

		/// <summary>The most tokens the bucket holds: a second's worth, which is also the largest piece sent at once.</summary>
		public long MaxBurst { get; }

		public TokenBucket(uint bytesPerSecond, TimeProvider clock) {
			if (bytesPerSecond == 0) {
				throw new ArgumentOutOfRangeException(nameof(bytesPerSecond), "A bucket needs a limit; no limit is no bucket.");
			}

			_clock = clock ?? throw new ArgumentNullException(nameof(clock));
			_bytesPerSecond = bytesPerSecond;
			MaxBurst = bytesPerSecond;
			_tokens = MaxBurst;
			_lastDrip = _clock.GetTimestamp();
		}

		/// <summary>Takes <paramref name="amount"/> tokens if the bucket has them.</summary>
		/// <returns>False, taking nothing, if it has not.</returns>
		public bool TryRemoveTokens(long amount) {
			lock (_lock) {
				Drip();

				if (_tokens >= amount) {
					_tokens -= amount;
					return true;
				}

				return false;
			}
		}

		// The C++ server added a whole number of tokens per millisecond (so a limit below 1000 bytes/s was really 1000);
		// this adds the exact fraction.
		private void Drip() {
			var now = _clock.GetTimestamp();
			var elapsed = _clock.GetElapsedTime(_lastDrip, now).TotalSeconds;

			if (elapsed <= 0) {
				return;
			}

			_tokens = Math.Min(_tokens + elapsed * _bytesPerSecond, MaxBurst);
			_lastDrip = now;
		}
	}
}
