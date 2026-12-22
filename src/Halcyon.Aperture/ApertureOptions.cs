// ApertureOptions.cs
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

namespace Halcyon.Aperture {
	/// <summary>
	/// Everything Aperture's request handling is configured with. One instance is shared by the host and the
	/// capability administration; it replaces f-stop's static ConfigSingleton.
	/// </summary>
	public sealed class ApertureOptions {
		public const string DEFAULT_ADDRESS = "*";
		public const uint DEFAULT_PORT = 8000;
		public const string DEFAULT_ADMIN_TOKEN = "changemenow";
		public const uint DEFAULT_NC_LIFETIME_SECONDS = 120;
		public const string DEFAULT_VALID_ASSET_TYPES = AssetKinds.DEFAULT_VALID_ASSET_TYPES;

		/// <summary>The token the simulator sends with ADDCAP, REMCAP, PAUSE, RESUME and LIMIT.</summary>
		public string AdminToken { get; set; } = DEFAULT_ADMIN_TOKEN;

		/// <summary>How long an asset that turned out to be of a type that is not served is remembered. Zero disables.</summary>
		public TimeSpan NegativeCacheItemLifetime { get; set; } = TimeSpan.FromSeconds(DEFAULT_NC_LIFETIME_SECONDS);

		/// <summary>
		/// The most bytes per second this process sends to all viewers together, shared evenly between the capabilities that are sending
		/// ([Server] MaxSendBytesPerSecond, <see cref="SendLimit"/>); 0 for no limit.
		/// </summary>
		public long MaxSendBytesPerSecond { get; set; }

		/// <summary>The time source for the send limit. Tests replace it.</summary>
		public TimeProvider Clock { get; set; } = TimeProvider.System;

		/// <summary>The asset types that may be served at all.</summary>
		public ConcurrentBag<sbyte> ValidTypes { get; set; } = ApertureSettings.ParseTypes(DEFAULT_VALID_ASSET_TYPES);
	}
}
