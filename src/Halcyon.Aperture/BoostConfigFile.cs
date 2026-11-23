// BoostConfigFile.cs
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

namespace Halcyon.Aperture {
	/// <summary>
	/// A reader for the file format of the C++ Aperture's aperture.cfg, which was read by Boost program_options:
	/// "key = value" lines, "#" comments and blank lines, and "[section]" headers that prefix the keys under them
	/// ("section.key"). It is not the format of aperture.toml, and it is read only to let an old configuration keep
	/// working until 11.0 (ADR 0027, ADR 0047 point 7).
	/// </summary>
	internal static class BoostConfigFile {
		/// <exception cref="FormatException">A line that is neither a comment, a section nor "key = value".</exception>
		public static Dictionary<string, string> Parse(string text) {
			var values = new Dictionary<string, string>(StringComparer.Ordinal);
			var section = string.Empty;
			var number = 0;

			foreach (var rawLine in text.Split('\n')) {
				number++;

				// As in Boost, a comment starts at a "#" anywhere on the line, so "caps_token = abc # note" is "abc", and no value can hold a "#".
				var hash = rawLine.IndexOf('#');
				var line = (hash < 0 ? rawLine : rawLine.Substring(0, hash)).Trim();

				if (line.Length == 0) {
					continue;
				}

				if (line[0] == '[') {
					if (line[line.Length - 1] != ']') {
						throw new FormatException($"Line {number}: a section header must end with ']'.");
					}

					section = line.Substring(1, line.Length - 2).Trim();
					continue;
				}

				var equals = line.IndexOf('=');
				if (equals <= 0) {
					throw new FormatException($"Line {number}: expected 'key = value'.");
				}

				var key = line.Substring(0, equals).Trim();
				values[section.Length == 0 ? key : $"{section}.{key}"] = line.Substring(equals + 1).Trim();
			}

			return values;
		}

		/// <summary>Boost's bool: true, yes, on, 1 and false, no, off, 0, in any case.</summary>
		public static bool TryParseBool(string value, out bool result) {
			switch (value.ToLowerInvariant()) {
				case "true": case "yes": case "on": case "1":
					result = true;
					return true;
				case "false": case "no": case "off": case "0":
					result = false;
					return true;
				default:
					result = false;
					return false;
			}
		}

		/// <summary>The C++ Aperture's WHIP URL: whip://PASSWORD@HOST:PORT, all three parts required.</summary>
		public static bool TryParseWhipUrl(string url, out string host, out int port, out string password) {
			host = null;
			port = 0;
			password = null;

			if (!url.StartsWith("whip://", StringComparison.Ordinal)) {
				return false;
			}

			var userAndHost = url.Substring(7).Split('@');
			if (userAndHost.Length != 2) {
				return false;
			}

			var hostAndPort = userAndHost[1].Split(':');
			if (hostAndPort.Length != 2 || hostAndPort[0].Length == 0 || !ushort.TryParse(hostAndPort[1], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedPort)) {
				return false;
			}

			password = userAndHost[0];
			host = hostAndPort[0];
			port = parsedPort;
			return true;
		}
	}
}
