using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Chattel;
using Chattel.Stratus;
using NUnit.Framework;

namespace Halcyon.Aperture.Tests.Api {
	/// <summary>
	/// What limits a download, over a real socket and the real clock: the server's own limit ([Server] MaxSendBytesPerSecond), and nothing the region sends.
	/// A region of the previous minor still sends <c>LIMIT</c> and a bandwidth with <c>ADDCAP</c> during a rolling upgrade (ADR 0047): both are accepted and
	/// ignored (ADR aperture/0001).
	/// </summary>
	[TestFixture]
	public class LimitTests {
		private Guid _meshId;

		[OneTimeSetUp]
		public void Setup() {
			_meshId = ApiServer.Store("big mesh", 49, new byte[100000]).Id;
		}

		private static async Task<TimeSpan> Fetch(HttpClient http, Guid capId, Guid meshId) {
			var watch = Stopwatch.StartNew();
			var response = await http.GetAsync($"/CAPS/HTT/{capId}/?mesh_id={meshId}");
			var body = await response.Content.ReadAsByteArrayAsync();
			watch.Stop();

			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
			Assert.AreEqual(100000, body.Length);
			return watch.Elapsed;
		}

		[Test]
		public async Task TestCapabilitySentALimitIsNotSlowed() {
			var capId = await ApiServer.NewCap();
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.LimitCap(capId, "50000")).StatusCode);

			// A limit of 50,000 bytes a second sent from an older region would make this take a second and more if it were applied.
			Assert.Less(await Fetch(ApiServer.Http, capId, _meshId), TimeSpan.FromMilliseconds(800));
		}

		[Test]
		public async Task TestBandwidthFromAddCapIsNotApplied() {
			var capId = await ApiServer.NewCap("50000");

			Assert.Less(await Fetch(ApiServer.Http, capId, _meshId), TimeSpan.FromMilliseconds(800));
		}

		[Test]
		public async Task TestCapabilityWithNoLimitIsNotSlowed() {
			var capId = await ApiServer.NewCap();

			Assert.Less(await Fetch(ApiServer.Http, capId, _meshId), TimeSpan.FromMilliseconds(800));
		}

		[Test]
		public async Task TestServerLimitSpreadsALargeAssetOverTime() {
			var cachePath = Path.Combine(TestContext.CurrentContext.WorkDirectory, "LimitTestsCache-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(cachePath);
			try {
				var config = new ChattelConfiguration(cachePath);
				var storage = new AssetStorageSimpleFolderTree(config);
				storage.StoreAsset(new StratusAsset { Id = _meshId, Type = 49, Data = new byte[100000], Name = "big mesh", Description = string.Empty, CreateTime = DateTime.UtcNow, Local = true });
				var options = new ApertureOptions { AdminToken = "t", MaxSendBytesPerSecond = 50000 };

				using var server = new ApertureServer(options, new ChattelReader(config, storage), "127.0.0.1", 0);
				server.Start();
				using var http = new HttpClient { BaseAddress = new Uri(server.Addresses.First()), Timeout = TimeSpan.FromSeconds(30) };
				var capId = Guid.NewGuid();
				Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync($"/CAPS/HTT/ADDCAP/t/{capId}")).StatusCode);

				// What the limit lets out at once (a piece and 50 ms worth) goes at once; the rest of the 100,000 bytes take most of two seconds.
				var elapsed = await Fetch(http, capId, _meshId);

				Assert.GreaterOrEqual(elapsed, TimeSpan.FromMilliseconds(1400));
				Assert.Less(elapsed, TimeSpan.FromSeconds(10));
			}
			finally {
				try {
					Directory.Delete(cachePath, true);
				}
				catch (DirectoryNotFoundException) {
				}
			}
		}
	}
}
