extern alias framework;

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Chattel;
using Chattel.Stratus;
using NUnit.Framework;
using Halcyon.Framework.Health;
using FrameworkHealth = framework::Halcyon.Framework.Health;
using FrameworkHttp = framework::Halcyon.Framework.Servers.HttpServer;

namespace Halcyon.Aperture.Tests.Api {
	/// <summary>
	/// Aperture's health endpoints (Kestrel), and the check that they answer exactly as the simulator's and the grid
	/// servers' do (BaseHttpServer): ADR 0028 says the same paths, status codes, content type and body bytes on every process.
	/// </summary>
	[TestFixture]
	public sealed class HealthEndpointTests {
		private static readonly string[] PATHS = { "/health/live", "/health/startup", "/health/ready" };

		private string _cachePath;
		private ApertureServer _aperture;
		private HttpClient _apertureHttp;
		private FrameworkHttp.BaseHttpServer _baseServer;
		private FrameworkHealth.HealthState _baseState;
		private HttpClient _baseHttp;

		[SetUp]
		public void Start() {
			_cachePath = Path.Combine(TestContext.CurrentContext.WorkDirectory, "HealthTestsCache-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_cachePath);
			var config = new ChattelConfiguration(_cachePath);
			var reader = new ChattelReader(config, new AssetStorageSimpleFolderTree(config));

			_aperture = new ApertureServer(new ApertureOptions { AdminToken = "asdf" }, reader, "127.0.0.1", 0);
			_aperture.Start();
			_apertureHttp = new HttpClient { BaseAddress = new Uri(_aperture.Addresses.First()), Timeout = TimeSpan.FromSeconds(10) };

			var port = FreePort();
			_baseState = new FrameworkHealth.HealthState();
			_baseServer = new FrameworkHttp.BaseHttpServer(port, System.Net.IPAddress.Loopback);
			FrameworkHealth.HealthHttpHandler.Register(_baseServer, _baseState);
			_baseServer.Start();
			_baseHttp = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + port), Timeout = TimeSpan.FromSeconds(10) };
		}

		[TearDown]
		public void Stop() {
			_apertureHttp?.Dispose();
			_baseHttp?.Dispose();
			_baseServer?.Stop();
			_aperture?.Dispose();
		}

		private static uint FreePort() {
			var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			var port = (uint)((IPEndPoint)listener.LocalEndpoint).Port;
			listener.Stop();
			return port;
		}

		private static async Task<(int Status, string ContentType, byte[] Body)> GetAsync(HttpClient http, string path, HttpMethod method = null) {
			using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
			using var response = await http.SendAsync(request);
			return ((int)response.StatusCode, response.Content.Headers.ContentType?.ToString(), await response.Content.ReadAsByteArrayAsync());
		}

		[Test]
		public async Task ApertureIsHealthyOnceListening() {
			foreach (var path in PATHS) {
				var (status, contentType, body) = await GetAsync(_apertureHttp, path);

				Assert.That(status, Is.EqualTo(200), path);
				Assert.That(contentType, Is.EqualTo("application/json"), path);
				Assert.That(System.Text.Encoding.ASCII.GetString(body), Is.EqualTo("{\"status\":\"Healthy\"}"), path);
			}
		}

		[Test]
		public async Task HeadAnswersTheStatusAndNoBody() {
			foreach (var path in PATHS) {
				var (status, contentType, body) = await GetAsync(_apertureHttp, path, HttpMethod.Head);

				Assert.That(status, Is.EqualTo(200), path);
				Assert.That(contentType, Is.EqualTo("application/json"), path);
				Assert.That(body, Is.Empty, path);
			}
		}

		[Test]
		public async Task ReadinessTurns503DuringShutdownWhileLivenessDoesNot() {
			_aperture.Health.BeginShutdown();

			Assert.That((await GetAsync(_apertureHttp, "/health/ready")).Status, Is.EqualTo(503));
			Assert.That((await GetAsync(_apertureHttp, "/health/live")).Status, Is.EqualTo(200));
			Assert.That((await GetAsync(_apertureHttp, "/health/startup")).Status, Is.EqualTo(200), "startup latches");
		}

		[Test]
		public async Task OtherPathsAreNotHealthEndpoints() {
			Assert.That((await GetAsync(_apertureHttp, "/health/liveness")).Status, Is.EqualTo(404));
			Assert.That((await GetAsync(_apertureHttp, "/health")).Status, Is.EqualTo(404));
		}

		[Test]
		public async Task BothStacksAnswerIdenticallyWhenHealthy() {
			_baseState.AddFlag("started", FrameworkHealth.HealthCheckKind.Startup, true);

			await AssertSameAnswers();
		}

		[Test]
		public async Task BothStacksAnswerIdenticallyBeforeStartupHasFinished() {
			_aperture.Health.AddFlag("started", HealthCheckKind.Startup, false);
			_baseState.AddFlag("started", FrameworkHealth.HealthCheckKind.Startup, false);

			await AssertSameAnswers();

			Assert.That((await GetAsync(_apertureHttp, "/health/startup")).Status, Is.EqualTo(503));
		}

		[Test]
		public async Task BothStacksAnswerIdenticallyWhenALiveCheckFails() {
			_aperture.Health.AddFlag("ticking", HealthCheckKind.Live, false);
			_baseState.AddFlag("ticking", FrameworkHealth.HealthCheckKind.Live, false);

			await AssertSameAnswers();

			Assert.That((await GetAsync(_apertureHttp, "/health/live")).Status, Is.EqualTo(503));
		}

		[Test]
		public async Task BothStacksAnswerIdenticallyDuringShutdown() {
			_baseState.AddFlag("started", FrameworkHealth.HealthCheckKind.Startup, true);
			_aperture.Health.BeginShutdown();
			_baseState.BeginShutdown();

			await AssertSameAnswers();
		}

		private async Task AssertSameAnswers() {
			foreach (var path in PATHS) {
				var fromAperture = await GetAsync(_apertureHttp, path);
				var fromBase = await GetAsync(_baseHttp, path);

				Assert.That(fromAperture.Status, Is.EqualTo(fromBase.Status), path + " status");
				Assert.That(fromAperture.ContentType, Is.EqualTo(fromBase.ContentType), path + " content type");
				Assert.That(fromAperture.Body, Is.EqualTo(fromBase.Body), path + " body bytes");

				var headAperture = await GetAsync(_apertureHttp, path, HttpMethod.Head);
				var headBase = await GetAsync(_baseHttp, path, HttpMethod.Head);

				Assert.That(headAperture.Status, Is.EqualTo(headBase.Status), path + " HEAD status");
				Assert.That(headAperture.ContentType, Is.EqualTo(headBase.ContentType), path + " HEAD content type");
			}
		}

		[Test]
		public void TheContractIsTheSameSourceInBothAssemblies() {
			Assert.That(HealthResponse.HealthyJson, Is.EqualTo(FrameworkHealth.HealthResponse.HealthyJson));
			Assert.That(HealthResponse.UnhealthyJson, Is.EqualTo(FrameworkHealth.HealthResponse.UnhealthyJson));
			Assert.That(HealthResponse.LivePath, Is.EqualTo(FrameworkHealth.HealthResponse.LivePath));
		}
	}
}
