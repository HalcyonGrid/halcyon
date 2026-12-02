// AssetKinds.cs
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
using System.Linq;

namespace Halcyon.Aperture {
	/// <summary>
	/// What a viewer can ask for, by query parameter, and which asset types each parameter may be answered with.
	/// The parameter names are Linden Lab's: the viewer builds "{asset type name}_id" from LLAssetType::lookup
	/// (LLViewerAssetStorage::getAssetURL), and the texture and mesh fetchers use texture_id and mesh_id.
	/// docs/aperture/api.md has the file and line references.
	/// </summary>
	internal sealed class AssetKind {
		public string Parameter { get; }

		/// <summary>The asset types this parameter is answered with, before the configured set of valid types is applied.</summary>
		public IReadOnlyCollection<sbyte> Types { get; }

		public AssetKind(string parameter, params sbyte[] types) {
			Parameter = parameter;
			Types = types;
		}
	}

	internal static class AssetKinds {
		public static readonly AssetKind Texture = new AssetKind("texture_id", 0, 12, 18, 19);
		public static readonly AssetKind Mesh = new AssetKind("mesh_id", 49);

		/// <summary>
		/// What viewers fetch through ViewerAsset besides textures and meshes: the asset types whose "can fetch by ID" flag
		/// is set in LLAssetType. None of them needs an inventory permission check to read.
		/// </summary>
		public static readonly IReadOnlyList<AssetKind> ViewerAsset = new[] {
			new AssetKind("sound_id", 1),
			new AssetKind("landmark_id", 3),
			new AssetKind("clothing_id", 5),
			new AssetKind("bodypart_id", 13),
			new AssetKind("animatn_id", 20),
			new AssetKind("gesture_id", 21),
			new AssetKind("settings_id", 56),
			new AssetKind("material_id", 57),
			new AssetKind("gltf_id", 58),
			new AssetKind("glbin_id", 59),
		};

		/// <summary>
		/// Types that are never sent, whatever the configuration says: scripts, notecards and the rest whose access needs an
		/// inventory permission check (or that are not assets at all). A request for one is a 404, the same as for an unknown ID.
		/// </summary>
		public static readonly IReadOnlyDictionary<string, sbyte> NeverServed = new Dictionary<string, sbyte>(StringComparer.OrdinalIgnoreCase) {
			["callcard_id"] = 2,
			["script_id"] = 4,
			["object_id"] = 6,
			["notecard_id"] = 7,
			["category_id"] = 8,
			["lsltext_id"] = 10,
			["lslbyte_id"] = 11,
			["simstate_id"] = 22,
			["link_id"] = 24,
			["link_f_id"] = 25,
			["widget_id"] = 40,
			["person_id"] = 45,
		};

		public static readonly IReadOnlyCollection<sbyte> NeverServedTypes = NeverServed.Values.Concat(new sbyte[] { 26 }).ToArray();

		/// <summary>The types served when nothing is configured: every kind above.</summary>
		public const string DEFAULT_VALID_ASSET_TYPES = "0,1,3,5,13,20,21,49,56,57,58,59";

		/// <summary>Every query parameter that names an asset, served or not.</summary>
		public static IEnumerable<string> AllParameters =>
			new[] { Texture.Parameter, Mesh.Parameter }.Concat(ViewerAsset.Select(kind => kind.Parameter)).Concat(NeverServed.Keys);

		public static AssetKind ByParameter(string parameter) {
			if (string.Equals(parameter, Texture.Parameter, StringComparison.OrdinalIgnoreCase)) {
				return Texture;
			}

			if (string.Equals(parameter, Mesh.Parameter, StringComparison.OrdinalIgnoreCase)) {
				return Mesh;
			}

			return ViewerAsset.FirstOrDefault(kind => string.Equals(kind.Parameter, parameter, StringComparison.OrdinalIgnoreCase));
		}
	}
}
