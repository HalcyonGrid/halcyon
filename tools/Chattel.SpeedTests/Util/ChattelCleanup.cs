// ChattelCleanup.cs
//
// Author:
//       Ricky Curtice <ricky@rwcproductions.com>
//
// Copyright (c) 2018 Richard Curtice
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
using System.IO;
using InWorldz.Data.Assets.Stratus;

namespace SpeedTests {
	public static class ChattelCleanup {
		public static void CleanLocalStorageFolder(DirectoryInfo localStorage) {
#pragma warning disable RECS0022 // A catch clause that catches System.Exception and has an empty body
			try {
				localStorage.Delete(true);
			}
			catch {
				// Failure to delete is fine.
			}
#pragma warning restore RECS0022 // A catch clause that catches System.Exception and has an empty body
			localStorage.Refresh();
		}

		public static void CreateLocalStorageFolder(DirectoryInfo localStorage) {
			localStorage.Create();
			localStorage.Refresh();
		}

		public static void CreateLocalStorageEntry(DirectoryInfo localStorage, StratusAsset asset) {
			var path = UuidToLocalPath(localStorage, asset.Id);

			Directory.GetParent(path)!.Create();
			using (var file = File.Create(path)) {
				ProtoBuf.Serializer.Serialize(file, asset);
			}
		}

		/// <summary>
		/// Converts a GUID to a path based on the local storage location.
		/// </summary>
		/// <returns>The path.</returns>
		/// <param name="id">Asset identifier.</param>
		private static string UuidToLocalPath(DirectoryInfo localStorage, Guid id) {
			var noPunctuationAssetId = id.ToString("N");
			var path = localStorage.FullName;
			for (var index = 0; index < noPunctuationAssetId.Length; index += 2) {
				path = Path.Combine(path, noPunctuationAssetId.Substring(index, 2));
			}
			return path + ".pbasset";
		}

	}
}
