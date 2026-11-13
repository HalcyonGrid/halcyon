using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using InWorldz.Data.Assets.Stratus;
using NUnit.Framework;

namespace Halcyon.Aperture.Tests.Api {
	/// <summary>
	/// ViewerAsset: one capability URL for every asset type a viewer fetches by ID, with the parameter named "{asset type name}_id"
	/// (Linden Lab's LLViewerAssetStorage::getAssetURL; docs/aperture/api.md). It is the same capability, route, pausing and
	/// bandwidth bucket as GetTexture and GetMesh.
	/// </summary>
	[TestFixture]
	public class ViewerAssetTests {
		private Guid _capId;

		[OneTimeSetUp]
		public async Task Setup() {
			_capId = await ApiServer.NewCap();
		}

		private static byte[] Data(string name) => Encoding.UTF8.GetBytes("bytes of " + name + new string('x', 300));

		private static Task<HttpResponseMessage> Get(Guid capId, string parameter, Guid id, string range = null, string ifNoneMatch = null) {
			var request = new HttpRequestMessage(HttpMethod.Get, $"/CAPS/HTT/{capId}/?{parameter}={id}");
			if (range != null) {
				request.Headers.TryAddWithoutValidation("Range", range);
			}
			if (ifNoneMatch != null) {
				request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
			}
			return ApiServer.Http.SendAsync(request);
		}

		#region What is served: one test per type

		[TestCase("sound_id", (sbyte)1)]
		[TestCase("landmark_id", (sbyte)3)]
		[TestCase("clothing_id", (sbyte)5)]
		[TestCase("bodypart_id", (sbyte)13)]
		[TestCase("animatn_id", (sbyte)20)]
		[TestCase("gesture_id", (sbyte)21)]
		[TestCase("settings_id", (sbyte)56)]
		[TestCase("material_id", (sbyte)57)]
		[TestCase("gltf_id", (sbyte)58)]
		[TestCase("glbin_id", (sbyte)59)]
		public async Task TestServedType(string parameter, sbyte type) {
			var asset = ApiServer.Store(parameter, type, Data(parameter));

			var response = await Get(_capId, parameter, asset.Id);

			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
			CollectionAssert.AreEqual(asset.Data, await response.Content.ReadAsByteArrayAsync());
			Assert.AreEqual("application/octet-stream", response.Content.Headers.ContentType.MediaType);
			Assert.AreEqual(asset.Data.Length, response.Content.Headers.ContentLength);
			Assert.IsNull(response.Headers.TransferEncodingChunked);
		}

		[Test]
		public async Task TestTextureAndMeshThroughTheSameCapability() {
			var texture = ApiServer.Store("vt", 0, new byte[] { 0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A });
			var mesh = ApiServer.Store("vm", 49, new byte[] { 1, 2, 3 });

			var textureResponse = await Get(_capId, "texture_id", texture.Id);
			var meshResponse = await Get(_capId, "mesh_id", mesh.Id);

			Assert.AreEqual("image/x-j2c", textureResponse.Content.Headers.ContentType.MediaType);
			Assert.AreEqual("application/vnd.ll.mesh", meshResponse.Content.Headers.ContentType.MediaType);
		}

		[TestCase("sound_id")]
		[TestCase("animatn_id")]
		[TestCase("material_id")]
		public async Task TestServedTypeUnknownIdIsNotFound(string parameter) {
			Assert.AreEqual(HttpStatusCode.NotFound, (await Get(_capId, parameter, Guid.NewGuid())).StatusCode);
		}

		[Test]
		public async Task TestAssetAskedForUnderTheWrongTypeNameIsNotFound() {
			var sound = ApiServer.Store("a sound", 1, Data("sound"));

			Assert.AreEqual(HttpStatusCode.NotFound, (await Get(_capId, "clothing_id", sound.Id)).StatusCode);
			Assert.AreEqual(HttpStatusCode.NotFound, (await Get(_capId, "texture_id", sound.Id)).StatusCode);
			Assert.AreEqual(HttpStatusCode.NotFound, (await Get(_capId, "mesh_id", sound.Id)).StatusCode);
		}

		[Test]
		public async Task TestUnregisteredCapabilityIsNotFoundForEveryType() {
			var asset = ApiServer.Store("a gesture", 21, Data("gesture"));

			Assert.AreEqual(HttpStatusCode.NotFound, (await Get(Guid.NewGuid(), "gesture_id", asset.Id)).StatusCode);
		}

		[Test]
		public async Task TestRangeOnAnAnimation() {
			var asset = ApiServer.Store("an animation", 20, Enumerable.Range(0, 200).Select(i => (byte)i).ToArray());

			var response = await Get(_capId, "animatn_id", asset.Id, range: "bytes=10-19");

			Assert.AreEqual(HttpStatusCode.PartialContent, response.StatusCode);
			Assert.AreEqual("bytes 10-19/200", response.Content.Headers.ContentRange.ToString());
			CollectionAssert.AreEqual(asset.Data.Skip(10).Take(10), await response.Content.ReadAsByteArrayAsync());
		}

		[Test]
		public async Task TestRangeOnATextureWithTheViewerAssetUrl() {
			// What a viewer sends with ViewerAsset: the capability, "/?texture_id=", and a range.
			var data = new byte[] { 0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A, 1, 2, 3, 4 };
			var texture = ApiServer.Store("ranged texture", 0, data);

			var response = await Get(_capId, "texture_id", texture.Id, range: "bytes=12-15");

			Assert.AreEqual(HttpStatusCode.PartialContent, response.StatusCode);
			Assert.AreEqual("bytes 12-15/16", response.Content.Headers.ContentRange.ToString());
			CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, await response.Content.ReadAsByteArrayAsync());
		}

		[Test]
		public async Task TestUrlWithoutTheSlashBeforeTheQueryIsServed() {
			// Cool VL Viewer sends cap + "?{type}_id=" with no slash.
			var asset = ApiServer.Store("no slash", 5, Data("no slash"));

			var response = await ApiServer.Http.GetAsync($"/CAPS/HTT/{_capId}?clothing_id={asset.Id}");

			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
		}

		#endregion

		#region Caching

		[Test]
		public async Task TestAssetsCarryAnEtagAndCacheControl() {
			var asset = ApiServer.Store("cacheable", 3, Data("landmark"));

			var response = await Get(_capId, "landmark_id", asset.Id);

			Assert.AreEqual($"\"{asset.Id:N}\"", response.Headers.ETag.ToString());
			StringAssert.Contains("max-age=", response.Headers.CacheControl.ToString());
			StringAssert.Contains("public", response.Headers.CacheControl.ToString());
		}

		[Test]
		public async Task TestMatchingEtagIsNotModified() {
			var asset = ApiServer.Store("cacheable 2", 3, Data("landmark 2"));

			var response = await Get(_capId, "landmark_id", asset.Id, ifNoneMatch: $"\"{asset.Id:N}\"");

			Assert.AreEqual(HttpStatusCode.NotModified, response.StatusCode);
			Assert.AreEqual(0, (await response.Content.ReadAsByteArrayAsync()).Length);
		}

		[Test]
		public async Task TestOtherEtagGetsTheAsset() {
			var asset = ApiServer.Store("cacheable 3", 3, Data("landmark 3"));

			var response = await Get(_capId, "landmark_id", asset.Id, ifNoneMatch: "\"something-else\"");

			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
		}

		#endregion

		#region Never served

		// Scripts, notecards and anything else whose access needs an inventory permission check. Their types are
		// listed in the configuration of this test server on purpose (notecard 7 and script 10): still never served.
		[TestCase("callcard_id", (sbyte)2)]
		[TestCase("script_id", (sbyte)4)]
		[TestCase("object_id", (sbyte)6)]
		[TestCase("notecard_id", (sbyte)7)]
		[TestCase("category_id", (sbyte)8)]
		[TestCase("lsltext_id", (sbyte)10)]
		[TestCase("lslbyte_id", (sbyte)11)]
		[TestCase("simstate_id", (sbyte)22)]
		[TestCase("link_id", (sbyte)24)]
		[TestCase("link_f_id", (sbyte)25)]
		public async Task TestForbiddenTypeIsNotFoundWhetherOrNotItExists(string parameter, sbyte type) {
			var asset = ApiServer.Store(parameter, type, Data(parameter));

			var existing = await Get(_capId, parameter, asset.Id);
			var unknown = await Get(_capId, parameter, Guid.NewGuid());

			Assert.AreEqual(HttpStatusCode.NotFound, existing.StatusCode);
			Assert.AreEqual(HttpStatusCode.NotFound, unknown.StatusCode);
			Assert.AreEqual(await unknown.Content.ReadAsStringAsync(), await existing.Content.ReadAsStringAsync(), "the two cannot be told apart");
		}

		[TestCase((sbyte)2)]
		[TestCase((sbyte)4)]
		[TestCase((sbyte)6)]
		[TestCase((sbyte)7)]
		[TestCase((sbyte)8)]
		[TestCase((sbyte)10)]
		[TestCase((sbyte)11)]
		[TestCase((sbyte)22)]
		public async Task TestForbiddenTypeIsNotFoundThroughEveryServedParameter(sbyte type) {
			var asset = ApiServer.Store("forbidden " + type, type, Data("forbidden"));

			foreach (var parameter in new[] { "texture_id", "mesh_id", "sound_id", "clothing_id", "animatn_id", "settings_id", "gltf_id" }) {
				Assert.AreEqual(HttpStatusCode.NotFound, (await Get(_capId, parameter, asset.Id)).StatusCode, $"{parameter} for type {type}");
			}
		}

		[Test]
		public async Task TestForbiddenParameterIsNotFoundEvenWithoutAValidId() {
			var response = await ApiServer.Http.GetAsync($"/CAPS/HTT/{_capId}/?notecard_id=not-a-uuid");

			Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
		}

		[Test]
		public void TestForbiddenTypesInTheConfigurationAreDropped() {
			var types = ApertureSettings.ParseTypes("0, 7, 49, 10, 11, 4");

			CollectionAssert.AreEquivalent(new sbyte[] { 0, 49 }, types);
		}

		[Test]
		public void TestDefaultTypesAreEverythingViewersFetchAndNothingForbidden() {
			var types = ApertureSettings.ParseTypes(ApertureOptions.DEFAULT_VALID_ASSET_TYPES);

			CollectionAssert.AreEquivalent(new sbyte[] { 0, 1, 3, 5, 13, 20, 21, 49, 56, 57, 58, 59 }, types);
			Assert.That(types, Has.None.Matches<sbyte>(type => AssetKinds.NeverServedTypes.Contains(type)));
		}

		#endregion

		#region Mistakes

		[Test]
		public async Task TestTwoParametersIsBadRequest() {
			var asset = ApiServer.Store("two", 1, Data("two"));

			var response = await ApiServer.Http.GetAsync($"/CAPS/HTT/{_capId}/?sound_id={asset.Id}&landmark_id={asset.Id}");

			Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
		}

		[Test]
		public async Task TestUnknownParameterIsBadRequest() {
			var response = await ApiServer.Http.GetAsync($"/CAPS/HTT/{_capId}/?mystery_id={Guid.NewGuid()}");

			Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
		}

		[Test]
		public async Task TestServedParameterWithoutAUuidIsBadRequest() {
			var response = await ApiServer.Http.GetAsync($"/CAPS/HTT/{_capId}/?sound_id=nope");

			Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
		}

		#endregion

		[Test]
		public async Task TestPausedCapabilityHoldsViewerAssetRequestsToo() {
			var capId = await ApiServer.NewCap();
			var asset = ApiServer.Store("held", 1, Data("held"));
			await ApiServer.PauseCap(capId);

			var pending = Get(capId, "sound_id", asset.Id);
			Assert.AreNotSame(pending, await Task.WhenAny(pending, Task.Delay(400)));

			await ApiServer.ResumeCap(capId);

			Assert.AreEqual(HttpStatusCode.OK, (await pending.WaitAsync(TimeSpan.FromSeconds(10))).StatusCode);
		}
	}
}
