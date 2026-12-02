using System;
using System.Net;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Aperture.Tests.Api {
	/// <summary>ADDCAP, REMCAP, PAUSE, RESUME and LIMIT: what the simulator calls. The answers follow the C++ Aperture.</summary>
	[TestFixture]
	public class ControlRouteTests {
		[Test]
		public async Task TestTestRouteSaysOk() {
			var response = await ApiServer.Http.GetAsync("/CAPS/HTT/TEST");

			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
			Assert.AreEqual("OK", await response.Content.ReadAsStringAsync());
		}

		[Test]
		public async Task TestEveryReplyAdvertisesByteRanges() {
			var response = await ApiServer.Http.GetAsync("/CAPS/HTT/TEST");
			Assert.AreEqual("bytes", string.Join(",", response.Headers.AcceptRanges));

			response = await ApiServer.AddCap(Guid.NewGuid());
			Assert.AreEqual("bytes", string.Join(",", response.Headers.AcceptRanges));

			response = await ApiServer.AddCap(Guid.NewGuid(), null, "badToken");
			Assert.AreEqual("bytes", string.Join(",", response.Headers.AcceptRanges));
		}

		[Test]
		public async Task TestControlRepliesAreEmptyWithContentLengthZero() {
			var response = await ApiServer.AddCap(Guid.NewGuid());

			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
			Assert.AreEqual(0, response.Content.Headers.ContentLength);
			Assert.IsNull(response.Headers.TransferEncodingChunked);
		}

		#region ADDCAP

		[TestCase(null)]
		[TestCase("0")]
		[TestCase("1024")]
		[TestCase("319000")]
		public async Task TestAddCapOk(string bandwidth) {
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.AddCap(Guid.NewGuid(), bandwidth)).StatusCode);
		}

		[TestCase("-1024")]
		[TestCase("abc")]
		[TestCase("1.5")]
		[TestCase("99999999999")]
		public async Task TestAddCapBadBandwidthBadRequest(string bandwidth) {
			Assert.AreEqual(HttpStatusCode.BadRequest, (await ApiServer.AddCap(Guid.NewGuid(), bandwidth)).StatusCode);
		}

		[TestCase("badToken")]
		[TestCase("ASDF")] // The token is compared exactly.
		[TestCase("asd")]
		public async Task TestAddCapWrongTokenBadRequest(string token) {
			Assert.AreEqual(HttpStatusCode.BadRequest, (await ApiServer.AddCap(Guid.NewGuid(), null, token)).StatusCode);
		}

		[Test]
		public async Task TestAddCapDuplicateOk() {
			var capId = await ApiServer.NewCap();

			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.AddCap(capId)).StatusCode);
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.AddCap(capId, "1000")).StatusCode);
		}

		[Test]
		public async Task TestAddCapAcceptsEitherUuidForm() {
			var capId = Guid.NewGuid();

			var response = await ApiServer.Http.GetAsync($"/CAPS/HTT/ADDCAP/{ApiServer.ADMIN_TOKEN}/{capId:N}");
			Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

			// ... and it is the same capability.
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.PauseCap(capId)).StatusCode);
			await ApiServer.ResumeCap(capId);
		}

		#endregion

		#region REMCAP

		[Test]
		public async Task TestRemoveCapOk() {
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.RemoveCap(await ApiServer.NewCap())).StatusCode);
		}

		[Test]
		public async Task TestRemoveCapTwiceOk() {
			// The simulator removes its one capability twice: GetTexture and GetMesh share it.
			var capId = await ApiServer.NewCap();
			await ApiServer.RemoveCap(capId);

			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.RemoveCap(capId)).StatusCode);
		}

		[Test]
		public async Task TestRemoveCapUnknownOk() {
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.RemoveCap(Guid.NewGuid())).StatusCode);
		}

		[Test]
		public async Task TestRemoveCapWrongTokenBadRequest() {
			var capId = await ApiServer.NewCap();

			Assert.AreEqual(HttpStatusCode.BadRequest, (await ApiServer.RemoveCap(capId, "badToken")).StatusCode);
		}

		#endregion

		#region PAUSE and RESUME

		[Test]
		public async Task TestPauseOkAndTwiceOk() {
			var capId = await ApiServer.NewCap();

			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.PauseCap(capId)).StatusCode);
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.PauseCap(capId)).StatusCode);
			await ApiServer.ResumeCap(capId);
		}

		[Test]
		public async Task TestPauseUnknownOk() {
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.PauseCap(Guid.NewGuid())).StatusCode);
		}

		[Test]
		public async Task TestPauseWrongTokenBadRequest() {
			Assert.AreEqual(HttpStatusCode.BadRequest, (await ApiServer.PauseCap(await ApiServer.NewCap(), "badToken")).StatusCode);
		}

		[Test]
		public async Task TestResumeNotPausedOk() {
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.ResumeCap(await ApiServer.NewCap())).StatusCode);
		}

		[Test]
		public async Task TestResumePausedOkAndTwiceOk() {
			var capId = await ApiServer.NewCap();
			await ApiServer.PauseCap(capId);

			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.ResumeCap(capId)).StatusCode);
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.ResumeCap(capId)).StatusCode);
		}

		[Test]
		public async Task TestResumeUnknownOk() {
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.ResumeCap(Guid.NewGuid())).StatusCode);
		}

		[Test]
		public async Task TestResumeWrongTokenBadRequest() {
			Assert.AreEqual(HttpStatusCode.BadRequest, (await ApiServer.ResumeCap(await ApiServer.NewCap(), "badToken")).StatusCode);
		}

		#endregion

		#region LIMIT

		[TestCase("0")]
		[TestCase("1024")]
		[TestCase("319000")]
		[TestCase("1000000")]
		public async Task TestLimitOk(string bandwidth) {
			Assert.AreEqual(HttpStatusCode.OK, (await ApiServer.LimitCap(await ApiServer.NewCap(), bandwidth)).StatusCode);
		}

		[TestCase("-1")]
		[TestCase("abc")]
		[TestCase(null)] // A LIMIT without a limit is not "unlimited"; the C++ Aperture refuses it.
		public async Task TestLimitBadBandwidthBadRequest(string bandwidth) {
			Assert.AreEqual(HttpStatusCode.BadRequest, (await ApiServer.LimitCap(await ApiServer.NewCap(), bandwidth)).StatusCode);
		}

		[Test]
		public async Task TestLimitUnknownCapBadRequest() {
			Assert.AreEqual(HttpStatusCode.BadRequest, (await ApiServer.LimitCap(Guid.NewGuid(), "1000")).StatusCode);
		}

		[Test]
		public async Task TestLimitWrongTokenBadRequest() {
			Assert.AreEqual(HttpStatusCode.BadRequest, (await ApiServer.LimitCap(await ApiServer.NewCap(), "1000", "badToken")).StatusCode);
		}

		#endregion
	}
}
