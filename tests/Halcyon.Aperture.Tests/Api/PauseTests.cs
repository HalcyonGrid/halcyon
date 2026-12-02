using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Aperture.Tests.Api {
	/// <summary>Pausing: a region crossing stops an avatar's asset traffic, and resuming lets it through again.</summary>
	[TestFixture]
	public class PauseTests {
		private static readonly byte[] J2K = { 0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A };

		private static readonly TimeSpan HELD = TimeSpan.FromMilliseconds(400);

		private Guid _assetId;

		[OneTimeSetUp]
		public void Setup() {
			_assetId = ApiServer.Store("texture", 0, J2K).Id;
		}

		private static async Task AssertStillWaiting(Task<HttpResponseMessage> request) {
			Assert.AreNotSame(request, await Task.WhenAny(request, Task.Delay(HELD)), "the request should be held while the capability is paused");
		}

		[Test]
		public async Task TestPausedRequestIsHeldUntilResumeThenServed() {
			var capId = await ApiServer.NewCap();
			await ApiServer.PauseCap(capId);

			var pending = ApiServer.GetAsset(capId, _assetId);
			await AssertStillWaiting(pending);

			await ApiServer.ResumeCap(capId);

			var response = await pending.WaitAsync(TimeSpan.FromSeconds(10));
			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
			CollectionAssert.AreEqual(J2K, await response.Content.ReadAsByteArrayAsync());
		}

		[Test]
		public async Task TestHoldingRequestsTakesNoThreadEach() {
			var capId = await ApiServer.NewCap();
			await ApiServer.PauseCap(capId);

			// Far more than the thread pool's minimum, but fewer than the queue allows.
			var pending = Enumerable.Range(0, 40).Select(_ => ApiServer.GetAsset(capId, _assetId)).ToList();
			await AssertStillWaiting(pending[0]);

			// The server is still answering others while they wait.
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.Http.GetAsync("/CAPS/HTT/TEST")).StatusCode);
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.GetAsset(await ApiServer.NewCap(), _assetId)).StatusCode);

			await ApiServer.ResumeCap(capId);

			var responses = await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(30));
			Assert.That(responses.Select(r => r.StatusCode), Is.All.EqualTo(HttpStatusCode.OK));
		}

		[Test]
		public async Task TestOtherCapabilitiesAreNotHeld() {
			var paused = await ApiServer.NewCap();
			var other = await ApiServer.NewCap();
			await ApiServer.PauseCap(paused);

			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.GetAsset(other, _assetId)).StatusCode);

			await ApiServer.ResumeCap(paused);
		}

		[Test]
		public async Task TestUnknownCapabilityIsNotFoundEvenWhilePausing() {
			var capId = Guid.NewGuid();
			await ApiServer.PauseCap(capId); // Pausing what does not exist changes nothing.

			Assert.AreEqual(HttpStatusCode.NotFound, (await ApiServer.GetAsset(capId, _assetId)).StatusCode);
		}

		[Test]
		public async Task TestFullQueueDropsTheOldestRequestWithServiceUnavailable() {
			var capId = await ApiServer.NewCap();
			await ApiServer.PauseCap(capId);

			var pending = new List<Task<HttpResponseMessage>>();
			for (var count = 0; count < 51; count++) { // The queue holds 50; the C++ server then drops the oldest.
				pending.Add(ApiServer.GetAsset(capId, _assetId));
				await Task.Delay(10); // Arrive in order.
			}

			var dropped = await pending[0].WaitAsync(TimeSpan.FromSeconds(10));
			Assert.AreEqual(HttpStatusCode.ServiceUnavailable, dropped.StatusCode);

			await ApiServer.ResumeCap(capId);

			var responses = await Task.WhenAll(pending.Skip(1)).WaitAsync(TimeSpan.FromSeconds(30));
			Assert.That(responses.Select(r => r.StatusCode), Is.All.EqualTo(HttpStatusCode.OK));
		}

		[Test]
		public async Task TestResumedCapabilityServesAtOnce() {
			var capId = await ApiServer.NewCap();
			await ApiServer.PauseCap(capId);
			await ApiServer.ResumeCap(capId);

			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.GetAsset(capId, _assetId)).StatusCode);
		}

		[Test]
		public async Task TestViewerThatHangsUpWhilePausedDoesNotBreakTheCapability() {
			var capId = await ApiServer.NewCap();
			await ApiServer.PauseCap(capId);

			using (var cancel = new System.Threading.CancellationTokenSource(HELD)) {
				var request = new HttpRequestMessage(HttpMethod.Get, $"/CAPS/HTT/{capId}/?texture_id={_assetId}");
				await Assert.ThrowsAsync<TaskCanceledException>(() => ApiServer.Http.SendAsync(request, cancel.Token));
			}

			await ApiServer.ResumeCap(capId);

			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.GetAsset(capId, _assetId)).StatusCode);
		}
	}
}
