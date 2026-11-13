using System;
using System.Diagnostics;
using System.Net;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Aperture.Tests.Api {
	/// <summary>A bandwidth limit spreads a large asset over time, over a real socket and the real clock.</summary>
	[TestFixture]
	public class LimitTests {
		private Guid _meshId;

		[OneTimeSetUp]
		public void Setup() {
			_meshId = ApiServer.Store("big mesh", 49, new byte[100000]).Id;
		}

		private static async Task<TimeSpan> Fetch(Guid capId, Guid meshId) {
			var watch = Stopwatch.StartNew();
			var response = await ApiServer.GetAsset(capId, meshId, "mesh_id");
			var body = await response.Content.ReadAsByteArrayAsync();
			watch.Stop();

			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
			Assert.AreEqual(100000, body.Length);
			return watch.Elapsed;
		}

		[Test]
		public async Task TestLimitedCapabilitySpreadsALargeAssetOverTime() {
			var capId = await ApiServer.NewCap();
			await ApiServer.LimitCap(capId, "50000"); // A second's worth goes at once; the other 50,000 bytes take about a second.

			var elapsed = await Fetch(capId, _meshId);

			Assert.GreaterOrEqual(elapsed, TimeSpan.FromMilliseconds(800));
			Assert.Less(elapsed, TimeSpan.FromSeconds(10));
		}

		[Test]
		public async Task TestLimitFromAddCapApplies() {
			var capId = await ApiServer.NewCap("50000");

			Assert.GreaterOrEqual(await Fetch(capId, _meshId), TimeSpan.FromMilliseconds(800));
		}

		[Test]
		public async Task TestCapabilityWithNoLimitIsNotSlowed() {
			var capId = await ApiServer.NewCap();

			Assert.Less(await Fetch(capId, _meshId), TimeSpan.FromMilliseconds(800));
		}

		[Test]
		public async Task TestLimitLiftedWithZeroIsNotSlowed() {
			var capId = await ApiServer.NewCap("50000");
			await ApiServer.LimitCap(capId, "0");

			Assert.Less(await Fetch(capId, _meshId), TimeSpan.FromMilliseconds(800));
		}
	}
}
