// Reply.cs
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


using System.Text;
using Microsoft.AspNetCore.Http;

namespace Halcyon.Aperture {
	/// <summary>The canned replies, with the bodies f-stop (and the C++ Aperture) sent.</summary>
	internal static class Reply {
		private static IResult Page(int status, string title, string heading) =>
			Results.Content($"<html>\n<head><title>{title}</title></head>\n<body><h1>{status} {heading}</h1></body>\n</html>", "text/html", Encoding.UTF8, status);

		/// <summary>An empty 200 with Content-Length: 0.</summary>
		public static IResult Ok() => Results.Content(string.Empty, "text/html", Encoding.UTF8, StatusCodes.Status200OK);

		public static IResult BadRequest() => Page(StatusCodes.Status400BadRequest, "Bad Request", "Bad Request");

		public static IResult NotFound() => Page(StatusCodes.Status404NotFound, "Not Found", "Not Found");

		public static IResult ServiceUnavailable() => Page(StatusCodes.Status503ServiceUnavailable, "Service Unavailable", "Service Unavailable");

		public static IResult InternalServerError() => Page(StatusCodes.Status500InternalServerError, "Internal Server Error", "Internal Server Error");

		public static IResult RangeNotSatisfiable(long assetSize) =>
			new HeaderedResult(
				Page(StatusCodes.Status416RangeNotSatisfiable, "Requested Range not satisfiable", "Requested Range not satisfiable"),
				// As the C++ Aperture does: the whole asset's extent, not RFC7233's "bytes */size".
				"Content-Range", assetSize > 0 ? $"bytes 0-{assetSize - 1}/{assetSize}" : "bytes */0"
			);

		private sealed class HeaderedResult : IResult {
			private readonly IResult _inner;
			private readonly string _name;
			private readonly string _value;

			public HeaderedResult(IResult inner, string name, string value) {
				_inner = inner;
				_name = name;
				_value = value;
			}

			public System.Threading.Tasks.Task ExecuteAsync(HttpContext httpContext) {
				httpContext.Response.Headers[_name] = _value;
				return _inner.ExecuteAsync(httpContext);
			}
		}
	}
}
