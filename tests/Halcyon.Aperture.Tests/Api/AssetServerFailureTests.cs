using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Chattel;
using InWorldz.Data.Assets.Stratus;
using NUnit.Framework;

namespace Halcyon.Aperture.Tests.Api {
	/// <summary>An asset server that cannot be reached is a 500, as in the C++ server; one that does not have the asset is a 404.</summary>
	[TestFixture]
	public class AssetServerFailureTests {
		private sealed class FakeAssetServer : IAssetServer {
			private readonly Func<Guid, StratusAsset> _read;

			public FakeAssetServer(Func<Guid, StratusAsset> read) {
				_read = read;
			}

			public StratusAsset RequestAssetSync(Guid assetID) => _read(assetID);

			public void StoreAssetSync(StratusAsset asset) => throw new NotSupportedException();

			public void Dispose() {
			}
		}

		private static async Task<(ApertureServer Server, HttpClient Http)> Start(IAssetServer assetServer) {
			var reader = new ChattelReader(new ChattelConfiguration(new[] { new[] { assetServer } }));
			var server = new ApertureServer(new ApertureOptions { AdminToken = "t" }, reader, "127.0.0.1", 0);
			server.Start();

			var http = new HttpClient { BaseAddress = new Uri(server.Addresses.First()) };
			var cap = Guid.NewGuid();
			Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync($"/CAPS/HTT/ADDCAP/t/{cap}")).StatusCode);
			http.DefaultRequestHeaders.Add("X-Cap", cap.ToString());
			return (server, http);
		}

		private static Task<HttpResponseMessage> Get(HttpClient http, Guid assetId) =>
			http.GetAsync($"/CAPS/HTT/{http.DefaultRequestHeaders.GetValues("X-Cap").Single()}/?texture_id={assetId}");

		[Test]
		public async Task TestAssetServerThatCannotBeReachedIsInternalServerError() {
			var (server, http) = await Start(new FakeAssetServer(_ => throw new IOException("Connection refused")));
			using (server) using (http) {
				var response = await Get(http, Guid.NewGuid());

				Assert.AreEqual(HttpStatusCode.InternalServerError, response.StatusCode);
				StringAssert.Contains("500", await response.Content.ReadAsStringAsync());
			}
		}

		[Test]
		public async Task TestWhipServerThatDropsTheConnectionIsInternalServerError() {
			// The real WHIP adapter, not a fake: the read in flight when the connection goes, and the one after, which cannot be sent.
			await using var whip = new DroppingWhipServer();
			var (server, http) = await Start(new AssetServerWHIP("dropping", "127.0.0.1", whip.Port, "password"));
			using (server) using (http) {
				Assert.AreEqual(HttpStatusCode.InternalServerError, (await Get(http, Guid.NewGuid())).StatusCode);
				Assert.AreEqual(HttpStatusCode.InternalServerError, (await Get(http, Guid.NewGuid())).StatusCode);
			}
		}

		[Test]
		public async Task TestAssetServerThatDoesNotHaveTheAssetIsNotFound() {
			var (server, http) = await Start(new FakeAssetServer(_ => null));
			using (server) using (http) {
				Assert.AreEqual(HttpStatusCode.NotFound, (await Get(http, Guid.NewGuid())).StatusCode);
			}
		}

		[Test]
		public async Task TestServingContinuesAfterAnAssetServerFailure() {
			var failing = true;
			var asset = new StratusAsset { Id = Guid.NewGuid(), Type = 0, Data = new byte[] { 1, 2, 3 }, Name = "n", Description = "d", CreateTime = DateTime.UtcNow };
			var (server, http) = await Start(new FakeAssetServer(id => failing ? throw new IOException("down") : (id == asset.Id ? asset : null)));
			using (server) using (http) {
				Assert.AreEqual(HttpStatusCode.InternalServerError, (await Get(http, asset.Id)).StatusCode);

				failing = false;

				Assert.AreEqual(HttpStatusCode.OK, (await Get(http, asset.Id)).StatusCode);
			}
		}
	}
}
