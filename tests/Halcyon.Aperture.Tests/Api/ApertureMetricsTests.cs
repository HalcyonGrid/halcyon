using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Simulator.Tests.Metrics;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NUnit.Framework;
using Halcyon.Framework.Metrics;

namespace Halcyon.Aperture.Tests.Api {
	/// <summary>
	/// Aperture's instruments (docs/metrics.md) and their guard: Aperture does not reference Halcyon.Framework, so the
	/// check that the class and the catalog agree is here, as <c>MetricsGuardTests</c> does it for the other meters.
	/// </summary>
	[TestFixture]
	public class ApertureMetricsTests {
		private static readonly byte[] J2K = { 0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A };

		private Guid _capId;
		private MetricCollector<long> _requests;
		private MetricCollector<long> _sent;

		[SetUp]
		public async Task SetUp() {
			_capId = await ApiServer.NewCap();
			_requests = new MetricCollector<long>(null, ApertureMetrics.MeterName, "halcyon.aperture.requests");
			_sent = new MetricCollector<long>(null, ApertureMetrics.MeterName, "halcyon.aperture.sent");
		}

		[TearDown]
		public async Task TearDown() {
			// Nothing this test caused may be recorded after it ends, into the next test's collectors.
			await Sent();
			_requests.Dispose();
			_sent.Dispose();
		}

		/// <summary>
		/// What was sent, once every reply that was answered with success has been counted. Aperture counts a reply that sends an asset, and its
		/// bytes, after it has written the last of them, so the viewer (here an HttpClient) can have its answer in full before the server has recorded
		/// it: reading the measurement right after the response is a race that a loaded machine loses, and a late one lands in the next test. The
		/// meter is process-wide, so this, after <see cref="Answered"/>, is how a test knows its own requests are all in, with nothing from it still to come.
		/// </summary>
		private async Task<IReadOnlyList<CollectedMeasurement<long>>> Sent() {
			var deadline = DateTime.UtcNow.AddSeconds(30);
			while (_sent.GetMeasurementSnapshot().Count < Requests().Count(r => r.Outcome == "success") && DateTime.UtcNow < deadline) {
				await Task.Delay(10);
			}

			return _sent.GetMeasurementSnapshot();
		}

		/// <summary>The requests counted, once there are at least <paramref name="count"/> of them (a sent asset is counted after its last byte).</summary>
		private async Task<List<(string Kind, string Outcome)>> Answered(int count) {
			var deadline = DateTime.UtcNow.AddSeconds(30);
			while (Requests().Count < count && DateTime.UtcNow < deadline) {
				await Task.Delay(10);
			}

			return Requests();
		}

		private List<(string Kind, string Outcome)> Requests() =>
			_requests.GetMeasurementSnapshot().Select(m => ((string)m.Tags["halcyon.aperture.kind"], (string)m.Tags["halcyon.outcome"])).ToList();

		[Test]
		public async Task AFaultyMetricsListenerDoesNotChangeAViewersAnswer() {
			var texture = ApiServer.Store("texture", 0, J2K);
			using var listener = new System.Diagnostics.Metrics.MeterListener();
			listener.InstrumentPublished = (instrument, l) => {
				if (instrument.Meter.Name == ApertureMetrics.MeterName) {
					l.EnableMeasurementEvents(instrument);
				}
			};
			listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => throw new ApplicationException("a faulty listener"));
			listener.Start();

			var response = await ApiServer.GetAsset(_capId, texture.Id);

			Assert.AreEqual(System.Net.HttpStatusCode.OK, response.StatusCode);
			CollectionAssert.AreEqual(J2K, await response.Content.ReadAsByteArrayAsync());
			Assert.AreEqual(System.Net.HttpStatusCode.NotFound, (await ApiServer.GetAsset(_capId, Guid.NewGuid())).StatusCode);
		}

		[Test]
		public async Task ATextureThatIsServedIsASuccessWithItsBytesCounted() {
			var texture = ApiServer.Store("texture", 0, J2K);

			var response = await ApiServer.GetAsset(_capId, texture.Id);
			await response.Content.ReadAsByteArrayAsync();

			Assert.That(await Answered(1), Is.EqualTo(new[] { ("texture", "success") }));
			var sent = (await Sent()).Single();
			Assert.That(sent.Value, Is.EqualTo(J2K.Length));
			Assert.That((string)sent.Tags["halcyon.aperture.kind"], Is.EqualTo("texture"));
			Assert.That(sent.Tags.Keys, Is.EquivalentTo(new[] { "halcyon.aperture.kind" }));
		}

		[Test]
		public async Task AMeshIsItsOwnKindAndARangeSendsOnlyTheBytesOfTheRange() {
			var mesh = ApiServer.Store("mesh", 49, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

			var response = await ApiServer.GetAsset(_capId, mesh.Id, "mesh_id", range: "bytes=2-4");
			await response.Content.ReadAsByteArrayAsync();

			Assert.That(await Answered(1), Is.EqualTo(new[] { ("mesh", "success") }));
			var sent = (await Sent()).Single();
			Assert.That(sent.Value, Is.EqualTo(3));
			Assert.That((string)sent.Tags["halcyon.aperture.kind"], Is.EqualTo("mesh"));
		}

		[Test]
		public async Task AnythingElseAViewerAsksForIsOther() {
			var sound = ApiServer.Store("sound", 1, new byte[] { 9, 9, 9 });

			var response = await ApiServer.Http.GetAsync($"/CAPS/HTT/{_capId}/?sound_id={sound.Id}");
			await response.Content.ReadAsByteArrayAsync();

			Assert.That(await Answered(1), Is.EqualTo(new[] { ("other", "success") }));
		}

		[Test]
		public async Task ARequestThatCannotBeServedIsCountedByWhyAndSendsNothing() {
			var texture = ApiServer.Store("texture", 0, J2K);

			await ApiServer.GetAsset(_capId, Guid.NewGuid());                       // an asset nobody has
			await ApiServer.GetAsset(Guid.NewGuid(), texture.Id);                   // a capability nobody has
			await ApiServer.Http.GetAsync($"/CAPS/HTT/{_capId}/");                  // names nothing
			await ApiServer.Http.GetAsync($"/CAPS/HTT/{_capId}/?texture_id=nope"); // not a UUID
			await ApiServer.Http.GetAsync($"/CAPS/HTT/{_capId}/?script_id={Guid.NewGuid()}"); // a type that is never served

			Assert.That(Requests(), Is.EqualTo(new[] {
				("texture", "not_found"), ("texture", "not_found"), ("other", "bad_request"), ("texture", "bad_request"), ("other", "not_found"),
			}));
			Assert.That(await Sent(), Is.Empty);
		}

		private async Task<List<(string Kind, string Outcome)>> RequestsWhen(Func<bool> done) {
			for (var i = 0; i < 100 && !done(); i++) {
				await Task.Delay(100);
			}

			return Requests();
		}

		[Test]
		public async Task AViewerThatHangsUpWhileItsRequestIsHeldIsAborted() {
			var texture = ApiServer.Store("texture", 0, J2K);
			await ApiServer.PauseCap(_capId);

			using (var cancel = new System.Threading.CancellationTokenSource(300)) {
				var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, $"/CAPS/HTT/{_capId}/?texture_id={texture.Id}");
				await Assert.ThrowsAsync<TaskCanceledException>(() => ApiServer.Http.SendAsync(request, cancel.Token));
			}

			var requests = await RequestsWhen(() => Requests().Count > 0);
			await ApiServer.ResumeCap(_capId);

			Assert.That(requests, Is.EqualTo(new[] { ("texture", "aborted") }));
			Assert.That(await Sent(), Is.Empty);
		}

		/// <summary>Asks for an asset, reads the headers and the first bytes of the body, and goes away.</summary>
		private static async Task HangUpPartWay(System.Net.Http.HttpClient http, Guid cap, Guid meshId) {
			var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, $"/CAPS/HTT/{cap}/?mesh_id={meshId}");
			using (var response = await http.SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead)) {
				Assert.AreEqual(System.Net.HttpStatusCode.OK, response.StatusCode);
				using var body = await response.Content.ReadAsStreamAsync();
				Assert.That(await body.ReadAsync(new byte[4096]), Is.GreaterThan(0), "part of the body arrived");
			}
		}

		// Windows takes a send of any size whole while its socket buffer has room, and says at once that it is sent, so there the server may have nothing left to write when the viewer goes.
		// AReplyWhoseConnectionEndsDuringItsWriteIsCountedAsAbortedAndItsBytesAsNotSent covers the same path on every system.
		[Test, Platform(Exclude = "Win", Reason = "Windows' sockets may take the whole body before the viewer goes")]
		public async Task AReplyCutOffPartWayThroughItsBodyIsAborted() {
			// A viewer whose socket takes 64 KiB, and a mesh larger than that, the server's socket buffer and what HttpClient reads to the end to keep a
			// connection: the write is under way when the viewer goes.
			var mesh = ApiServer.Store("huge mesh", 49, new byte[16 * 1024 * 1024]);
			using var handler = new System.Net.Http.SocketsHttpHandler {
				ConnectCallback = async (context, cancellationToken) => {
					var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true, ReceiveBufferSize = 64 * 1024 };
					try {
						await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);
						return new System.Net.Sockets.NetworkStream(socket, true);
					}
					catch {
						socket.Dispose();
						throw;
					}
				},
			};
			using var http = new System.Net.Http.HttpClient(handler) { BaseAddress = ApiServer.Http.BaseAddress };

			await HangUpPartWay(http, _capId, mesh.Id);

			Assert.That(await RequestsWhen(() => Requests().Count > 0), Is.EqualTo(new[] { ("mesh", "aborted") }));
			Assert.That(await Sent(), Is.Empty);
		}

		[Test]
		public async Task AReplyWaitingForItsTurnUnderTheServerLimitWhenTheViewerGoesIsAborted() {
			var cachePath = System.IO.Path.Combine(TestContext.CurrentContext.WorkDirectory, "MetricsLimitCache-" + Guid.NewGuid().ToString("N"));
			System.IO.Directory.CreateDirectory(cachePath);
			try {
				var config = new Chattel.ChattelConfiguration(cachePath);
				var storage = new Chattel.AssetStorageSimpleFolderTree(config);
				var meshId = Guid.NewGuid();
				storage.StoreAsset(new Chattel.Stratus.StratusAsset { Id = meshId, Type = 49, Data = new byte[2 * 1024 * 1024], Name = "mesh", Description = string.Empty, CreateTime = DateTime.UtcNow, Local = true });
				using var server = new ApertureServer(new ApertureOptions { AdminToken = "t", MaxSendBytesPerSecond = 64 * 1024 }, new Chattel.ChattelReader(config, storage), "127.0.0.1", 0);
				server.Start();
				using var http = new System.Net.Http.HttpClient { BaseAddress = new Uri(server.Addresses.First()) };
				var cap = Guid.NewGuid();
				Assert.AreEqual(System.Net.HttpStatusCode.OK, (await http.GetAsync($"/CAPS/HTT/ADDCAP/t/{cap}")).StatusCode);

				await HangUpPartWay(http, cap, meshId);

				Assert.That(await RequestsWhen(() => Requests().Count > 0), Is.EqualTo(new[] { ("mesh", "aborted") }));
				Assert.That(await Sent(), Is.Empty);
			}
			finally {
				try {
					System.IO.Directory.Delete(cachePath, true);
				}
				catch (System.IO.DirectoryNotFoundException) {
				}
			}
		}

		[Test]
		public async Task AFullQueueOfAPausedCapabilityIsUnavailable() {
			var texture = ApiServer.Store("texture", 0, J2K);
			await ApiServer.PauseCap(_capId);

			var pending = new List<Task<System.Net.Http.HttpResponseMessage>>();
			for (var count = 0; count < 51; count++) { // The queue holds 50; the 51st drops the oldest.
				pending.Add(ApiServer.GetAsset(_capId, texture.Id));
				await Task.Delay(10);
			}

			var dropped = await pending[0].WaitAsync(TimeSpan.FromSeconds(10));
			var requests = await RequestsWhen(() => Requests().Count > 0);
			await ApiServer.ResumeCap(_capId);
			await Task.WhenAll(pending.Skip(1)).WaitAsync(TimeSpan.FromSeconds(30));

			Assert.AreEqual(System.Net.HttpStatusCode.ServiceUnavailable, dropped.StatusCode);
			Assert.That(requests.First(), Is.EqualTo(("texture", "unavailable")));
			await Answered(51);
			Assert.That(Requests().Count(r => r.Outcome == "unavailable"), Is.EqualTo(1));
			Assert.That(Requests().Count(r => r.Outcome == "success"), Is.EqualTo(50), "the other fifty were served once resumed");
		}

		private sealed class FailingAssetServer : Chattel.IAssetServer {
			public Chattel.Stratus.StratusAsset RequestAssetSync(Guid assetID) => throw new System.IO.IOException("Connection refused");
			public void StoreAssetSync(Chattel.Stratus.StratusAsset asset) => throw new NotSupportedException();
			public void Dispose() {
			}
		}

		[Test]
		public async Task AnAssetServerThatCannotBeReadIsAnError() {
			var reader = new Chattel.ChattelReader(new Chattel.ChattelConfiguration(new[] { new Chattel.IAssetServer[] { new FailingAssetServer() } }));
			using var server = new ApertureServer(new ApertureOptions { AdminToken = "t" }, reader, "127.0.0.1", 0);
			server.Start();
			using var http = new System.Net.Http.HttpClient { BaseAddress = new Uri(server.Addresses.First()) };
			var cap = Guid.NewGuid();
			Assert.AreEqual(System.Net.HttpStatusCode.OK, (await http.GetAsync($"/CAPS/HTT/ADDCAP/t/{cap}")).StatusCode);

			var response = await http.GetAsync($"/CAPS/HTT/{cap}/?texture_id={Guid.NewGuid()}");

			Assert.AreEqual(System.Net.HttpStatusCode.InternalServerError, response.StatusCode);
			Assert.That(Requests(), Is.EqualTo(new[] { ("texture", "error") }));
			Assert.That(await Sent(), Is.Empty);
		}

		[Test]
		public async Task EveryAttributeKeyIsListedInTheCatalogAndNoCapabilityOrAssetIdIsAnAttribute() {
			var texture = ApiServer.Store("texture", 0, J2K);
			var response = await ApiServer.GetAsset(_capId, texture.Id);
			await response.Content.ReadAsByteArrayAsync();
			await ApiServer.GetAsset(_capId, Guid.NewGuid());
			await Answered(2);
			await Sent();

			var catalog = MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument());
			Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, "halcyon.aperture.requests", _requests.GetMeasurementSnapshot().SelectMany(m => m.Tags.Keys)), Is.Empty);
			Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, "halcyon.aperture.sent", _sent.GetMeasurementSnapshot().SelectMany(m => m.Tags.Keys)), Is.Empty);
			var values = _requests.GetMeasurementSnapshot().Concat(_sent.GetMeasurementSnapshot()).SelectMany(m => m.Tags.Values).Select(v => v?.ToString());
			Assert.That(values, Has.None.Contains(_capId.ToString()));
			Assert.That(values, Has.None.Contains(texture.Id.ToString()));
		}

		[Test]
		public void TheClassAndTheCatalogAgreeAndTheExportListensToTheMeter() {
			var catalog = MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument()).Where(r => r.Meter == ApertureMetrics.MeterName).ToList();

			Assert.That(MetricsCatalog.Differences(MetricsCatalog.InstrumentsOf(typeof(ApertureMetrics)), catalog), Is.Empty);
			Assert.That(MetricsCatalog.InstrumentsOf(typeof(ApertureMetrics)), Is.Not.Empty);
			Assert.That(MetricsCatalog.MeterNameOf(typeof(ApertureMetrics)), Is.EqualTo(ApertureMetrics.MeterName));
			Assert.That(MetricsExport.HalcyonMeterNames, Does.Contain(ApertureMetrics.MeterName));
		}
	}
}
