using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Chattel;
using InWorldz.Data.Assets.Stratus;
using NUnit.Framework;

namespace Halcyon.Aperture.Tests.Api {
	/// <summary>
	/// An asset of a type that is not served is remembered for NegativeCacheItemLifetimeSeconds, so asking again does not read it again.
	/// An asset of the wrong kind for the parameter (a mesh as texture_id) is not remembered: it is served under the right one.
	/// </summary>
	[TestFixture]
	public class NegativeCacheTests {
		private const string TOKEN = "t";

		private static readonly Guid NOTECARD = Guid.NewGuid();
		private static readonly Guid MESH = Guid.NewGuid();

		/// <summary>Has a notecard and a mesh, and counts how often it is asked.</summary>
		private sealed class CountingAssetServer : IAsyncAssetServer {
			public int Reads;

			public Task<StratusAsset> RequestAssetAsync(Guid assetId, CancellationToken cancellationToken = default) {
				Interlocked.Increment(ref Reads);
				sbyte? type = assetId == NOTECARD ? 7 : assetId == MESH ? 49 : null;
				return Task.FromResult(type == null ? null : new StratusAsset { Id = assetId, Type = type.Value, Data = new byte[] { 1, 2, 3 }, Name = "n", Description = "d", CreateTime = DateTime.UtcNow });
			}

			public StratusAsset RequestAssetSync(Guid assetID) => throw new NotSupportedException("Chattel uses the task API of an asynchronous server.");

			public Task StoreAssetAsync(StratusAsset asset, CancellationToken cancellationToken = default) => throw new NotSupportedException();

			public void StoreAssetSync(StratusAsset asset) => throw new NotSupportedException();

			public void Dispose() {
			}
		}

		private static async Task<(ApertureServer Server, HttpClient Http, Guid Cap)> Start(CountingAssetServer assetServer, TimeSpan negativeCacheLifetime) {
			// No local storage: every read reaches the asset server, so its count is what Aperture asked for.
			var reader = new ChattelReader(new ChattelConfiguration(new[] { new IAssetServer[] { assetServer } }));
			var server = new ApertureServer(new ApertureOptions { AdminToken = TOKEN, NegativeCacheItemLifetime = negativeCacheLifetime }, reader, "127.0.0.1", 0);
			server.Start();

			var http = new HttpClient { BaseAddress = new Uri(server.Addresses.First()) };
			var cap = Guid.NewGuid();
			Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync($"/CAPS/HTT/ADDCAP/{TOKEN}/{cap}")).StatusCode);
			return (server, http, cap);
		}

		private static async Task<HttpStatusCode> Get(HttpClient http, Guid cap, string parameter, Guid assetId) =>
			(await http.GetAsync($"/CAPS/HTT/{cap}/?{parameter}={assetId}")).StatusCode;

		[Test]
		public async Task TestUnservedTypeIsReadOnce() {
			var assets = new CountingAssetServer();
			var (server, http, cap) = await Start(assets, TimeSpan.FromSeconds(120));
			using (server) using (http) {
				for (var i = 0; i < 3; ++i) {
					Assert.AreEqual(HttpStatusCode.NotFound, await Get(http, cap, "texture_id", NOTECARD));
				}

				Assert.AreEqual(1, assets.Reads);
			}
		}

		[Test]
		public async Task TestUnservedTypeIsReadEachTimeWithTheCacheOff() {
			var assets = new CountingAssetServer();
			var (server, http, cap) = await Start(assets, TimeSpan.Zero);
			using (server) using (http) {
				for (var i = 0; i < 3; ++i) {
					Assert.AreEqual(HttpStatusCode.NotFound, await Get(http, cap, "texture_id", NOTECARD));
				}

				Assert.AreEqual(3, assets.Reads);
			}
		}

		[Test]
		public async Task TestWrongKindIsNotRemembered() {
			var assets = new CountingAssetServer();
			var (server, http, cap) = await Start(assets, TimeSpan.FromSeconds(120));
			using (server) using (http) {
				Assert.AreEqual(HttpStatusCode.NotFound, await Get(http, cap, "texture_id", MESH));
				Assert.AreEqual(HttpStatusCode.OK, await Get(http, cap, "mesh_id", MESH));
			}
		}
	}
}
