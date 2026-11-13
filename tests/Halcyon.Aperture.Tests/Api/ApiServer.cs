using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Chattel;
using InWorldz.Data.Assets.Stratus;
using NUnit.Framework;

namespace Halcyon.Aperture.Tests.Api {
	/// <summary>
	/// Hosts Aperture in-process on Kestrel (a free port, real sockets, so the pause tests can hold a request open)
	/// over a Chattel local store, and gives the tests an HttpClient and the calls the simulator makes.
	/// </summary>
	[SetUpFixture]
	public sealed class ApiServer {
		public const string ADMIN_TOKEN = "asdf";

		private static ApertureServer _server;
		private static string _cachePath;

		public static ApertureOptions Options { get; private set; }

		public static IChattelLocalStorage LocalStorage { get; private set; }

		public static HttpClient Http { get; private set; }

		[OneTimeSetUp]
		public void Init() {
			_cachePath = Path.Combine(TestContext.CurrentContext.WorkDirectory, "ApiTestsCache-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_cachePath);

			var config = new ChattelConfiguration(_cachePath);
			LocalStorage = new AssetStorageSimpleFolderTree(config);
			var reader = new ChattelReader(config, LocalStorage);

			Options = new ApertureOptions {
				AdminToken = ADMIN_TOKEN,
				NegativeCacheItemLifetime = TimeSpan.FromSeconds(120),
				// 18 and 19 are image types that exist but are not served, to test that. 7 (notecard) and 10 (script) are
				// listed on purpose: they must not be served whatever the configuration says.
				ValidTypes = new System.Collections.Concurrent.ConcurrentBag<sbyte> { 0, 12, 49, 1, 3, 5, 13, 20, 21, 56, 57, 58, 59, 7, 10 },
			};

			_server = new ApertureServer(Options, reader, "127.0.0.1", 0);
			_server.Start();

			Http = new HttpClient {
				BaseAddress = new Uri(_server.Addresses.First()),
				Timeout = TimeSpan.FromSeconds(30),
			};
		}

		[OneTimeTearDown]
		public void Cleanup() {
			Http?.Dispose();
			_server?.Dispose();

			try {
				Directory.Delete(_cachePath, true);
			}
			catch (DirectoryNotFoundException) {
			}
		}

		public static StratusAsset Store(string name, sbyte type, byte[] data, Guid? id = null) {
			var asset = new StratusAsset {
				CreateTime = DateTime.UtcNow,
				Data = data,
				Description = $"{name} description",
				Id = id ?? Guid.NewGuid(),
				Local = true,
				Name = name,
				StorageFlags = 0,
				Temporary = false,
				Type = type,
			};

			LocalStorage.StoreAsset(asset);

			return asset;
		}

		#region What the simulator sends (see AssetCapsModule)

		private static Task<HttpResponseMessage> Control(string verb, Guid capId, string token, string bandwidth = null) =>
			Http.GetAsync($"/CAPS/HTT/{verb}/{token}/{capId}" + (bandwidth != null ? $"/{bandwidth}" : string.Empty));

		public static Task<HttpResponseMessage> AddCap(Guid capId, string bandwidth = null, string token = ADMIN_TOKEN) => Control("ADDCAP", capId, token, bandwidth);

		public static Task<HttpResponseMessage> RemoveCap(Guid capId, string token = ADMIN_TOKEN) => Control("REMCAP", capId, token);

		public static Task<HttpResponseMessage> PauseCap(Guid capId, string token = ADMIN_TOKEN) => Control("PAUSE", capId, token);

		public static Task<HttpResponseMessage> ResumeCap(Guid capId, string token = ADMIN_TOKEN) => Control("RESUME", capId, token);

		public static Task<HttpResponseMessage> LimitCap(Guid capId, string bandwidth, string token = ADMIN_TOKEN) => Control("LIMIT", capId, token, bandwidth);

		#endregion

		/// <summary>What a viewer sends. The capability ID is in the path in either of the two UUID forms.</summary>
		public static Task<HttpResponseMessage> GetAsset(Guid capId, Guid assetId, string type = "texture_id", string range = null, HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead) {
			var request = new HttpRequestMessage(HttpMethod.Get, $"/CAPS/HTT/{capId}/?{type}={assetId}");
			if (range != null) {
				request.Headers.TryAddWithoutValidation("Range", range); // Not Headers.Range: some of the values tested are not valid ranges.
			}

			return Http.SendAsync(request, completion);
		}

		public static async Task<Guid> NewCap(string bandwidth = null) {
			var capId = Guid.NewGuid();
			var response = await AddCap(capId, bandwidth);
			Assert.AreEqual(System.Net.HttpStatusCode.OK, response.StatusCode);
			return capId;
		}
	}
}
