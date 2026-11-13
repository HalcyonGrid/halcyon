using System;
using System.Diagnostics;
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
	/// Against an asset server that takes its time, no thread waits on a read: control requests answer at once, as the C++ server's
	/// did, and many viewer requests are read side by side, not as many at a time as there are pool threads.
	/// </summary>
	[TestFixture]
	public class SlowAssetServerTests {
		private const string TOKEN = "t";

		/// <summary>Every ID is a small texture, read after a delay that holds no thread.</summary>
		private sealed class SlowAssetServer : IAsyncAssetServer {
			private readonly TimeSpan _delay;

			public SlowAssetServer(TimeSpan delay) {
				_delay = delay;
			}

			public async Task<StratusAsset> RequestAssetAsync(Guid assetId, CancellationToken cancellationToken = default) {
				await Task.Delay(_delay, cancellationToken);
				return new StratusAsset { Id = assetId, Type = 0, Data = new byte[] { 1, 2, 3 }, Name = "n", Description = "d", CreateTime = DateTime.UtcNow };
			}

			public StratusAsset RequestAssetSync(Guid assetID) => throw new NotSupportedException("Chattel uses the task API of an asynchronous server.");

			public Task StoreAssetAsync(StratusAsset asset, CancellationToken cancellationToken = default) => throw new NotSupportedException();

			public void StoreAssetSync(StratusAsset asset) => throw new NotSupportedException();

			public void Dispose() {
			}
		}

		private static (ApertureServer Server, HttpClient Http) Start(TimeSpan readDelay) {
			var reader = new ChattelReader(new ChattelConfiguration(new[] { new IAssetServer[] { new SlowAssetServer(readDelay) } }));
			var server = new ApertureServer(new ApertureOptions { AdminToken = TOKEN }, reader, "127.0.0.1", 0);
			server.Start();

			return (server, new HttpClient { BaseAddress = new Uri(server.Addresses.First()), Timeout = TimeSpan.FromSeconds(60) });
		}

		private static Task<HttpResponseMessage> GetTexture(HttpClient http, Guid capId) =>
			http.GetAsync($"/CAPS/HTT/{capId}/?texture_id={Guid.NewGuid()}"); // A new ID each time: Chattel shares a read of one ID.

		private static async Task<Guid> NewCap(HttpClient http) {
			var capId = Guid.NewGuid();
			Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync($"/CAPS/HTT/ADDCAP/{TOKEN}/{capId}")).StatusCode);
			return capId;
		}

		/// <summary>Ten held requests at 300 ms a read: the verb that releases them answers well before 3 s, the time of reading them one after another.</summary>
		[TestCase("RESUME")]
		[TestCase("REMCAP")]
		public async Task TestReleasingHeldRequestsAnswersWithoutWaitingForTheirReads(string verb) {
			var (server, http) = Start(TimeSpan.FromMilliseconds(300));
			using (server) using (http) {
				var capId = await NewCap(http);
				Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync($"/CAPS/HTT/PAUSE/{TOKEN}/{capId}")).StatusCode);

				var held = Enumerable.Range(0, 10).Select(_ => GetTexture(http, capId)).ToList();
				await Task.Delay(500); // Let them all arrive and be held.
				Assert.That(held.Any(request => request.IsCompleted), Is.False, "the requests should be held while the capability is paused");

				var clock = Stopwatch.StartNew();
				Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync($"/CAPS/HTT/{verb}/{TOKEN}/{capId}")).StatusCode);
				Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1)), $"{verb} waited for the held requests' reads");

				var responses = await Task.WhenAll(held).WaitAsync(TimeSpan.FromSeconds(30));
				Assert.That(responses.Select(response => response.StatusCode), Is.All.EqualTo(HttpStatusCode.OK));
				Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)), "the held requests should be read side by side");
			}
		}

		/// <summary>300 requests at 500 ms a read finish in about the time of one read, however few cores the host has.</summary>
		[Test]
		public async Task TestManyConcurrentReadsDoNotWaitForThreads() {
			var (server, http) = Start(TimeSpan.FromMilliseconds(500));
			using (server) using (http) {
				var capId = await NewCap(http);
				Assert.AreEqual(HttpStatusCode.OK, (await GetTexture(http, capId)).StatusCode); // Warm up Kestrel and the client.

				var clock = Stopwatch.StartNew();
				var responses = await Task.WhenAll(Enumerable.Range(0, 300).Select(_ => GetTexture(http, capId))).WaitAsync(TimeSpan.FromSeconds(60));
				clock.Stop();

				Assert.That(responses.Select(response => response.StatusCode), Is.All.EqualTo(HttpStatusCode.OK));
				Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2.5)), "requests waited for threads, not for the asset server");
			}
		}
	}
}
