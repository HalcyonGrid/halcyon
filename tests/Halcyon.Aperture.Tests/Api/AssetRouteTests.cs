using System;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using InWorldz.Data.Assets.Stratus;
using NUnit.Framework;

namespace Halcyon.Aperture.Tests.Api {
	/// <summary>/CAPS/HTT/{cap}/?texture_id= and ?mesh_id=: what viewers call.</summary>
	[TestFixture]
	public class AssetRouteTests {
		private static readonly byte[] J2K = { 0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A }; // JPEG-2000 magic numbers, 12 bytes
		private static readonly byte[] TGA = new byte[40];
		private static readonly byte[] MESH = { 0xfa, 0xfb, 0xfc };

		private Guid _capId;
		private StratusAsset _texture;
		private StratusAsset _textureTga;
		private StratusAsset _imageTga;
		private StratusAsset _imageJpeg;
		private StratusAsset _mesh;
		private StratusAsset _notecard;
		private StratusAsset _script;

		[OneTimeSetUp]
		public async Task Setup() {
			_capId = await ApiServer.NewCap();

			_texture = ApiServer.Store("texture", 0, J2K);
			_textureTga = ApiServer.Store("textureTga", 12, TGA);
			_imageTga = ApiServer.Store("imageTga", 18, TGA);
			_imageJpeg = ApiServer.Store("imageJpeg", 19, new byte[] { 0xFF, 0xD8, 0xFF, 0xE1 });
			_mesh = ApiServer.Store("mesh", 49, MESH);
			_notecard = ApiServer.Store("notecard", 7, Encoding.UTF8.GetBytes("Just some text."));
			_script = ApiServer.Store("script", 10, Encoding.UTF8.GetBytes("default { }"));
		}

		#region What is served

		[Test]
		public async Task TestTextureIsServedWithTheJ2cContentType() {
			var response = await ApiServer.GetAsset(_capId, _texture.Id);

			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
			Assert.AreEqual("image/x-j2c", response.Content.Headers.ContentType.MediaType);
			CollectionAssert.AreEqual(J2K, await response.Content.ReadAsByteArrayAsync());
		}

		[Test]
		public async Task TestMeshIsServedWithTheMeshContentType() {
			var response = await ApiServer.GetAsset(_capId, _mesh.Id, "mesh_id");

			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
			Assert.AreEqual("application/vnd.ll.mesh", response.Content.Headers.ContentType.MediaType);
			CollectionAssert.AreEqual(MESH, await response.Content.ReadAsByteArrayAsync());
		}

		[Test]
		public async Task TestTgaTextureIsServedAsTga() {
			var response = await ApiServer.GetAsset(_capId, _textureTga.Id);

			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
			Assert.AreEqual("image/x-tga", response.Content.Headers.ContentType.MediaType);
		}

		[Test]
		public async Task TestIdsMayBeDashedOrNot() {
			var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, $"/CAPS/HTT/{_capId:N}?texture_id={_texture.Id:N}");
			var response = await ApiServer.Http.SendAsync(request);

			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
		}

		[Test]
		public async Task TestQueryNamesAreNotCaseSensitive() {
			var response = await ApiServer.Http.GetAsync($"/CAPS/HTT/{_capId}/?Texture_ID={_texture.Id}");

			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
		}

		[Test]
		public async Task TestContentLengthIsSetAndTheReplyIsNotChunked() {
			var response = await ApiServer.GetAsset(_capId, _texture.Id);

			Assert.AreEqual(J2K.Length, response.Content.Headers.ContentLength);
			Assert.IsNull(response.Headers.TransferEncodingChunked);
			Assert.AreEqual("bytes", string.Join(",", response.Headers.AcceptRanges));
		}

		[TestCase("mesh")] // A mesh asset is not a texture, and the other way round.
		[TestCase("notecard")]
		[TestCase("script")]
		[TestCase("imageTga")] // Not in the allowed types of this test server.
		[TestCase("imageJpeg")]
		public async Task TestAssetThatIsNotServedIsNotFoundAsATexture(string which) {
			var asset = which switch {
				"mesh" => _mesh, "notecard" => _notecard, "script" => _script, "imageTga" => _imageTga, _ => _imageJpeg,
			};

			Assert.AreEqual(HttpStatusCode.NotFound, (await ApiServer.GetAsset(_capId, asset.Id)).StatusCode);
			Assert.AreEqual(HttpStatusCode.NotFound, (await ApiServer.GetAsset(_capId, asset.Id)).StatusCode, "also when it is remembered");
		}

		[TestCase("texture")]
		[TestCase("notecard")]
		[TestCase("script")]
		public async Task TestAssetThatIsNotServedIsNotFoundAsAMesh(string which) {
			var asset = which switch { "texture" => _texture, "notecard" => _notecard, _ => _script };

			Assert.AreEqual(HttpStatusCode.NotFound, (await ApiServer.GetAsset(_capId, asset.Id, "mesh_id")).StatusCode);
		}

		#endregion

		#region Mistakes

		[Test]
		public async Task TestNoIdIsBadRequest() {
			var response = await ApiServer.Http.GetAsync($"/CAPS/HTT/{_capId}/");

			Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
		}

		[Test]
		public async Task TestBothIdsIsBadRequest() {
			// The C++ server uses the texture here; f-stop refuses, and viewers never send both (docs/aperture/api.md).
			var response = await ApiServer.Http.GetAsync($"/CAPS/HTT/{_capId}/?texture_id={_texture.Id}&mesh_id={_mesh.Id}");

			Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
		}

		[TestCase("not-a-uuid")]
		[TestCase("")]
		[TestCase("0123456789abcdef")]
		public async Task TestIdThatIsNotAUuidIsBadRequest(string id) {
			var response = await ApiServer.Http.GetAsync($"/CAPS/HTT/{_capId}/?texture_id={id}");

			Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
		}

		[Test]
		public async Task TestUnknownAssetIsNotFound() {
			Assert.AreEqual(HttpStatusCode.NotFound, (await ApiServer.GetAsset(_capId, Guid.NewGuid())).StatusCode);
		}

		[Test]
		public async Task TestZeroUuidIsNotFound() {
			Assert.AreEqual(HttpStatusCode.NotFound, (await ApiServer.GetAsset(_capId, Guid.Empty)).StatusCode);
		}

		[Test]
		public async Task TestUnknownCapabilityIsNotFound() {
			Assert.AreEqual(HttpStatusCode.NotFound, (await ApiServer.GetAsset(Guid.NewGuid(), _texture.Id)).StatusCode);
		}

		[Test]
		public async Task TestRemovedCapabilityIsNotFoundAgain() {
			var capId = await ApiServer.NewCap();
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.GetAsset(capId, _texture.Id)).StatusCode);

			await ApiServer.RemoveCap(capId);

			Assert.AreEqual(HttpStatusCode.NotFound, (await ApiServer.GetAsset(capId, _texture.Id)).StatusCode);
		}

		[Test]
		public async Task TestCapabilityPathThatIsNotAUuidIsNotFound() {
			var response = await ApiServer.Http.GetAsync($"/CAPS/HTT/nothing-here/?texture_id={_texture.Id}");

			Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
		}

		#endregion

		#region Ranges (the texture is 12 bytes long)

		[TestCase("bytes=0-0", 0, 0)]
		[TestCase("bytes=0-4", 0, 4)]
		[TestCase("bytes=3-", 3, 11)]
		[TestCase("bytes=5-5", 5, 5)]
		[TestCase("bytes=5-10", 5, 10)]
		[TestCase("bytes=5-9999", 5, 11)] // Clamped to the size.
		[TestCase("bytes=5-4294967295", 5, 11)] // An end past int.MaxValue is clamped too, as by the C++ server.
		[TestCase("bytes=-3", 9, 11)] // The last three bytes (RFC 7233). The C++ server sent the first four.
		[TestCase("bytes=0-8,2-3", 0, 8)] // A range inside another coalesces into it.
		public async Task TestSingleRangeIsPartialContent(string range, int first, int last) {
			var response = await ApiServer.GetAsset(_capId, _texture.Id, range: range);

			Assert.AreEqual(HttpStatusCode.PartialContent, response.StatusCode);
			Assert.AreEqual($"bytes {first}-{last}/12", response.Content.Headers.ContentRange.ToString());
			Assert.AreEqual("image/x-j2c", response.Content.Headers.ContentType.MediaType);
			CollectionAssert.AreEqual(J2K.Skip(first).Take(last - first + 1), await response.Content.ReadAsByteArrayAsync());
			Assert.AreEqual(last - first + 1, response.Content.Headers.ContentLength);
		}

		[TestCase("bytes=0-")]
		[TestCase("bytes=0-11")]
		[TestCase("bytes=0-9999")]
		[TestCase("bytes=-9999")]
		[TestCase("bytes=0-4294967295")]
		[TestCase("bytes=0-99999999999999999999")]
		[TestCase("bytes=-99999999999999999999")]
		[TestCase("bytes=0-1,1-")] // Coalesces to everything.
		[TestCase("asdf=0-3")] // RFC 7233: ignore a range unit that is not understood.
		public async Task TestRangeCoveringEverythingIsOk(string range) {
			var response = await ApiServer.GetAsset(_capId, _texture.Id, range: range);

			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
			Assert.IsNull(response.Content.Headers.ContentRange);
			CollectionAssert.AreEqual(J2K, await response.Content.ReadAsByteArrayAsync());
		}

		[TestCase("bytes=0")]
		[TestCase("bytes=3")]
		[TestCase("bytes=asdf")]
		[TestCase("bytes=9999-")]
		[TestCase("bytes=9999-99999")]
		[TestCase("bytes=4294967295-")]
		[TestCase("bytes=8-3")]
		[TestCase("bytes=-3-5")]
		[TestCase("bytes=0--5")]
		[TestCase("bytes=0-0,2-2,4-4,6-6,8-8,10-10")] // More than five ranges.
		public async Task TestRangeThatCannotBeSatisfied(string range) {
			var response = await ApiServer.GetAsset(_capId, _texture.Id, range: range);

			Assert.AreEqual(HttpStatusCode.RequestedRangeNotSatisfiable, response.StatusCode);
			// As the C++ server answers: the whole asset's extent, not RFC 7233's "bytes */12".
			Assert.AreEqual("bytes 0-11/12", response.Content.Headers.ContentRange.ToString());
		}

		[Test]
		public async Task TestRangeOnAnUnknownAssetIsStillNotFound() {
			var response = await ApiServer.GetAsset(_capId, Guid.NewGuid(), range: "bytes=asdf");

			Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
		}

		[Test]
		public async Task TestSeveralRangesAreSentAsMultipartByteRanges() {
			var response = await ApiServer.GetAsset(_capId, _texture.Id, range: "bytes=5-8,0-1");

			Assert.AreEqual(HttpStatusCode.PartialContent, response.StatusCode);
			Assert.AreEqual("multipart/byteranges", response.Content.Headers.ContentType.MediaType);
			Assert.IsNull(response.Headers.TransferEncodingChunked);

			var body = await response.Content.ReadAsByteArrayAsync();
			Assert.AreEqual(body.Length, response.Content.Headers.ContentLength);

			var text = Encoding.Latin1.GetString(body);
			var boundary = response.Content.Headers.ContentType.Parameters.Single(p => p.Name == "boundary").Value.Trim('"');
			StringAssert.Contains($"--{boundary}--", text);
			// In ascending order, whatever order they were asked for.
			Assert.Less(text.IndexOf("Content-Range: bytes 0-1/12", StringComparison.Ordinal), text.IndexOf("Content-Range: bytes 5-8/12", StringComparison.Ordinal));
			StringAssert.Contains("Content-Type: image/x-j2c", text);
			StringAssert.Contains(Encoding.Latin1.GetString(J2K, 5, 4), text);
		}

		[Test]
		public async Task TestRangeOnAMesh() {
			var response = await ApiServer.GetAsset(_capId, _mesh.Id, "mesh_id", "bytes=1-");

			Assert.AreEqual(HttpStatusCode.PartialContent, response.StatusCode);
			Assert.AreEqual("bytes 1-2/3", response.Content.Headers.ContentRange.ToString());
			Assert.AreEqual("application/vnd.ll.mesh", response.Content.Headers.ContentType.MediaType);
		}

		#endregion
	}
}
