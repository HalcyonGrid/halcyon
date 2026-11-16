using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using Chattel;
using InWorldz.Data.Assets.Stratus;
using Halcyon.Whip.Client;
using NSubstitute;
using NUnit.Framework;
using ProtoBuf;

namespace ChattelTests {
	// Golden bytes were emitted by the unchanged legacy implementation, not computed by tests.
	[TestFixture, Category("Characterization")]
	public class TestLegacyFormats {
		private static readonly Guid AssetId = new Guid("00112233-4455-6677-8899-aabbccddeeff");
		private string _directory = null!; // Set in SetUp.

		[SetUp]
		public void SetUp() {
			_directory = Path.Combine(Path.GetTempPath(), "chattel-formats-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_directory);
		}

		[TearDown]
		public void TearDown() { Directory.Delete(_directory, true); }

		// Used by the explicit, offline fixture-capture tool as well as these tests.
		public static StratusAsset Sample(string name) {
			if (name == "defaults") { return new StratusAsset(); }
			var asset = new StratusAsset { Id = AssetId };
			if (name == "minimal") { return asset; }
			if (name == "empty") {
				asset.Name = ""; asset.Description = ""; asset.Data = new byte[0];
				return asset;
			}
			asset.Type = -128;
			asset.Local = true;
			asset.Temporary = true;
			asset.CreateTime = new DateTime(2018, 2, 1, 6, 20, 21, DateTimeKind.Utc);
			asset.Name = "café ☃";
			asset.Description = "description\0終";
			asset.Data = new byte[] { 0, 1, 127, 128, 254, 255 };
			asset.StorageFlags = 0x80000001;
			switch (name) {
				case "full": break;
				case "max-flags": asset.StorageFlags = uint.MaxValue; asset.Type = -1; break;
				case "fractional": asset.CreateTime = asset.CreateTime.AddTicks(1234567); break;
				case "epoch": asset.CreateTime = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc); break;
				case "epoch-max": asset.CreateTime = new DateTime(2038, 1, 19, 3, 14, 7, DateTimeKind.Utc); break;
				case "epoch-wrap": asset.CreateTime = new DateTime(2038, 1, 19, 3, 14, 8, DateTimeKind.Utc); break;
				case "before-epoch-fractional": asset.CreateTime = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(-5000000); break;
				case "before-epoch": asset.CreateTime = new DateTime(1969, 12, 31, 23, 59, 59, DateTimeKind.Utc); break;
				case "min-date": asset.CreateTime = DateTime.MinValue; break;
				case "max-date": asset.CreateTime = DateTime.MaxValue; break;
				case "unspecified": asset.CreateTime = DateTime.SpecifyKind(asset.CreateTime, DateTimeKind.Unspecified); break;
				case "local-kind": asset.CreateTime = DateTime.SpecifyKind(asset.CreateTime, DateTimeKind.Local); break;
				case "whip-empty": asset.Name = ""; asset.Description = ""; asset.Data = new byte[0]; break;
				default: throw new ArgumentException(name);
			}
			return asset;
		}

		private static void AssertAsset(StratusAsset actual, StratusAsset expected) {
			Assert.That(actual, Is.Not.Null);
			Assert.That(actual.Id, Is.EqualTo(expected.Id));
			Assert.That(actual.Type, Is.EqualTo(expected.Type));
			Assert.That(actual.Local, Is.EqualTo(expected.Local));
			Assert.That(actual.Temporary, Is.EqualTo(expected.Temporary));
			Assert.That(actual.CreateTime.Ticks, Is.EqualTo(expected.CreateTime.Ticks));
			Assert.That(actual.Name, Is.EqualTo(expected.Name));
			Assert.That(actual.Description, Is.EqualTo(expected.Description));
			Assert.That(actual.Data, Is.EqualTo(expected.Data));
			Assert.That(actual.StorageFlags, Is.EqualTo(expected.StorageFlags));
		}

		private static void SendAll(Socket socket, byte[] bytes) {
			var offset = 0;
			while (offset < bytes.Length) {
				var sent = socket.Send(bytes, offset, bytes.Length - offset, SocketFlags.None);
				if (sent == 0) { throw new EndOfStreamException(); }
				offset += sent;
			}
		}

		[TestCase("not-found", ServerResponseMsg.Result.NOT_FOUND)]
		[TestCase("ok", ServerResponseMsg.Result.OK), TestCase("error", ServerResponseMsg.Result.ERROR)]
		public void WhipResponseStatusAndErrorPayload(string name, ServerResponseMsg.Result status) {
			WithSockets((client, peer) => {
				SendAll(peer, Fixture("response-" + name));
				var response = new ServerResponseMsg(client);
				Assert.That(response.Status, Is.EqualTo(status));
				Assert.That(response.AssetUUID, Is.EqualTo(AssetId.ToString("N")));
				Assert.That(response.Data.data, Is.EqualTo(status == ServerResponseMsg.Result.ERROR ? Encoding.ASCII.GetBytes("legacy error") : new byte[0]));
				if (status == ServerResponseMsg.Result.ERROR) { Assert.That(response.ErrorMessage, Is.EqualTo("legacy error")); }
			});
		}

		[Test]
		public void WhipResponseAcceptsChunkedHeaderAndBody() {
			WithSockets((client, peer) => {
				var bytes = Fixture("response-found");
				var sender = Task.Run(() => {
					foreach (var value in bytes) {
						SendAll(peer, new[] { value });
						Thread.Sleep(1);
					}
				});
				try {
					var response = new ServerResponseMsg(client);
					Assert.That(response.Data.data, Is.EqualTo(Fixture("whip-full")));
				} finally { Assert.That(sender.Wait(5000), Is.True, "sender must finish"); }
			});
		}

		[TestCase(20), TestCase(40)]
		public void WhipResponseRejectsDisconnectedPartialHeaderOrBody(int length) {
			WithSockets((client, peer) => {
				SendAll(peer, Fixture("response-found").Take(length).ToArray());
				peer.Shutdown(SocketShutdown.Send);
				Assert.Throws<AssetServerError>(() => new ServerResponseMsg(client));
			});
		}

		[TestCase(9, 0), TestCase(14, 0), TestCase(10, -1), TestCase(10, 50331649)]
		public void WhipResponseRejectsInvalidStatusOrLength(int status, int size) {
			var bytes = Fixture("response-ok");
			bytes[0] = (byte)status;
			Buffer.BlockCopy(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(size)), 0, bytes, 33, 4);
			WithSockets((client, peer) => {
				SendAll(peer, bytes);
				Assert.Throws<AssetProtocolError>(() => new ServerResponseMsg(client));
			});
		}

		[TestCase(false), TestCase(true)]
		public void WhipMetadataLimitsCountUtf8BytesAndClientTruncates(bool description) {
			var asset = Sample("full");
			var limit = new string('é', 127) + "x"; // 255 UTF-8 bytes.
			if (description) { asset.Description = limit; } else { asset.Name = limit; }
			Assert.DoesNotThrow(() => StratusAsset.ToWHIPSerialized(asset));
			if (description) { asset.Description += "y"; } else { asset.Name += "y"; }
			Assert.Throws<ArgumentException>(() => StratusAsset.ToWHIPSerialized(asset));
			var client = StratusAsset.ToWHIPAsset(asset);
			Assert.That(description ? client.Description : client.Name, Is.EqualTo(limit));
		}

		[Test]
		public void WhipAssetDecoderToleratesTruncatedBody() {
			var bytes = Fixture("whip-full");
			var expected = Sample("full");
			expected.StorageFlags = 0;
			expected.Data = expected.Data!.Take(2).ToArray();
			AssertAsset(StratusAsset.FromWHIPSerialized(bytes.Take(bytes.Length - 4).ToArray()), expected);
		}

		[Test]
		public void CacheRestartRetainsPendingRecordWhenLocalAssetIsMissing() {
			var file = new FileInfo(Path.Combine(_directory, "missing.cache"));
			File.WriteAllBytes(file.FullName, Fixture("cache-pending"));
			var upstream = Substitute.For<IAssetServer>();
			var local = new AssetStorageSimpleFolderTree(new ChattelConfiguration(_directory));
			var writer = new ChattelWriter(new ChattelConfiguration(_directory, new[] { new[] { upstream } }), local);
			new WriteCache(file, 3, writer, local);
			Assert.That(File.ReadAllBytes(file.FullName), Is.EqualTo(Fixture("cache-pending")));
			Assert.That(upstream.ReceivedCalls(), Is.Empty);
		}

		private static byte[] Fixture(string name) {
			using (var stream = typeof(TestLegacyFormats).Assembly.GetManifestResourceStream("ChattelTests.Fixtures.LegacyFormats." + name + ".hex")) {
				Assert.That(stream, Is.Not.Null, name);
				using (var reader = new StreamReader(stream!)) {
					var hex = new string(reader.ReadToEnd().Where(c => !char.IsWhiteSpace(c)).ToArray());
					return Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
				}
			}
		}

		[TestCase("full"), TestCase("minimal"), TestCase("defaults"), TestCase("empty")]
		[TestCase("fractional"), TestCase("epoch"), TestCase("before-epoch"), TestCase("max-flags")]
		[TestCase("min-date"), TestCase("max-date"), TestCase("unspecified"), TestCase("local-kind")]
		public void ProtobufReadsLegacyBytesAndWritesIdenticalBytes(string name) {
			var expected = Sample(name);
			var bytes = Fixture("protobuf-" + name);
			using (var output = new MemoryStream()) {
				Serializer.Serialize(output, expected);
				Assert.That(output.ToArray(), Is.EqualTo(bytes), "serialization drift");
			}
			using (var input = new MemoryStream(bytes)) {
				var decoded = Serializer.Deserialize<StratusAsset>(input);
				AssertAsset(decoded, expected);
				// protobuf-net 2.x does not preserve DateTime.Kind by default.
				Assert.That(decoded.CreateTime.Kind, Is.EqualTo(DateTimeKind.Unspecified));
				using (var output = new MemoryStream()) {
					Serializer.Serialize(output, decoded);
					Assert.That(output.ToArray(), Is.EqualTo(bytes), "legacy read/write drift");
				}
			}
		}

		private string AssetPath() {
			return Path.Combine(_directory, "00/11/22/33/44/55/66/77/88/99/aa/bb/cc/dd/ee/ff.pbasset".Replace('/', Path.DirectorySeparatorChar));
		}

		[Test]
		public void LocalStorageReadsLegacyPathAndBytes() {
			var path = AssetPath();
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllBytes(path, Fixture("protobuf-full"));
			var storage = new AssetStorageSimpleFolderTree(new ChattelConfiguration(_directory));
			Assert.That(storage.TryGetAsset(AssetId, out var decoded), Is.True);
			AssertAsset(decoded!, Sample("full"));
		}

		[Test]
		public void LocalStorageWritesLegacyPathAndBytes() {
			var storage = new AssetStorageSimpleFolderTree(new ChattelConfiguration(_directory));
			storage.StoreAsset(Sample("full"));
			Assert.That(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories), Is.EqualTo(new[] { AssetPath() }));
			Assert.That(File.ReadAllBytes(AssetPath()), Is.EqualTo(Fixture("protobuf-full")));
		}

		[TestCase(false), TestCase(true)]
		public void CacheNodeReadsAndWritesLegacyGuidByteOrder(bool available) {
			var bytes = Fixture(available ? "node-free" : "node-pending");
			var node = new WriteCacheNode(bytes, 25);
			Assert.That(node.AssetId, Is.EqualTo(AssetId));
			Assert.That(node.IsAvailable, Is.EqualTo(available));
			Assert.That(node.FileOffset, Is.EqualTo(25UL));
			Assert.That(node.ToByteArray(), Is.EqualTo(bytes));
		}

		[Test]
		public void CacheInitializationExpansionPendingAndClearMatchLegacyFiles() {
			var file = new FileInfo(Path.Combine(_directory, "write.cache"));
			new WriteCache(file, 2);
			Assert.That(File.ReadAllBytes(file.FullName), Is.EqualTo(Fixture("cache-initial")));
			new WriteCache(new FileInfo(file.FullName), 3);
			Assert.That(File.ReadAllBytes(file.FullName), Is.EqualTo(Fixture("cache-expanded")));
			// Reopen: the expansion constructor uses stale FileInfo.Length when reading records.
			var cache = new WriteCache(new FileInfo(file.FullName), 3);
			var node = cache.WriteNode(Sample("full"));
			Assert.That(node.FileOffset, Is.EqualTo(25UL), "legacy bootstrap reserves the first slot in memory");
			Assert.That(File.ReadAllBytes(file.FullName), Is.EqualTo(Fixture("cache-pending")));
			Assert.Throws<ChattelConfigurationException>(() => new WriteCache(new FileInfo(file.FullName), 3));
			cache.ClearNode(node);
			Assert.That(File.ReadAllBytes(file.FullName), Is.EqualTo(Fixture("cache-cleared")));
			Assert.DoesNotThrow(() => new WriteCache(new FileInfo(file.FullName), 3));
		}

		[Test]
		public void CacheRestartUploadsPendingAssetBeforeClearingRecord() {
			// Regression: a local duplicate must not suppress delivery during replay.
			var file = new FileInfo(Path.Combine(_directory, "restart.cache"));
			File.WriteAllBytes(file.FullName, Fixture("cache-pending"));
			var upstream = Substitute.For<IAssetServer>();
			var local = new AssetStorageSimpleFolderTree(new ChattelConfiguration(_directory));
			Directory.CreateDirectory(Path.GetDirectoryName(AssetPath())!);
			File.WriteAllBytes(AssetPath(), Fixture("protobuf-full"));
			var config = new ChattelConfiguration(_directory, new[] { new[] { upstream } });
			var writer = new ChattelWriter(config, local);
			new WriteCache(file, 3, writer, local);
			Assert.That(File.ReadAllBytes(file.FullName), Is.EqualTo(Fixture("cache-cleared")));
			upstream.Received(1).StoreAssetSync(Arg.Is<StratusAsset>(asset => asset.Id == AssetId));
		}

		[TestCase("full"), TestCase("whip-empty"), TestCase("epoch"), TestCase("before-epoch"), TestCase("fractional")]
		[TestCase("epoch-max"), TestCase("epoch-wrap"), TestCase("before-epoch-fractional")]
		public void WhipAssetWritesAndReadsLegacyBytes(string name) {
			var expected = Sample(name);
			var bytes = Fixture("whip-" + name);
			Assert.That(StratusAsset.ToWHIPSerialized(expected), Is.EqualTo(bytes));
			Assert.That(StratusAsset.ToWHIPAsset(expected).Serialize().data, Is.EqualTo(bytes));
			expected.StorageFlags = 0; // WHIP carries no StorageFlags.
			expected.CreateTime = expected.CreateTime.AddTicks(-(expected.CreateTime.Ticks % TimeSpan.TicksPerSecond));
			if (name == "epoch-wrap") { expected.CreateTime = new DateTime(1901, 12, 13, 20, 45, 52, DateTimeKind.Utc); }
			if (name == "before-epoch-fractional") { expected.CreateTime = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc); }
			if (name == "whip-empty") { expected.Data = null; } // Legacy decoder leaves zero-length data unset.
			var decoded = StratusAsset.FromWHIPSerialized(bytes);
			AssertAsset(decoded, expected);
			Assert.That(decoded.CreateTime.Kind, Is.EqualTo(DateTimeKind.Utc));
		}

		private static void WithSockets(Action<Socket, Socket> action) {
			var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			try {
				using (var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)) {
					client.Connect(listener.LocalEndpoint);
					using (var peer = listener.AcceptSocket()) {
						client.ReceiveTimeout = peer.ReceiveTimeout = 3000;
						client.SendTimeout = peer.SendTimeout = 3000;
						action(client, peer);
					}
				}
			} finally { listener.Stop(); }
		}

		[TestCase(ClientRequestMsg.RequestType.GET, "get"), TestCase(ClientRequestMsg.RequestType.PUT, "put")]
		[TestCase(ClientRequestMsg.RequestType.PURGE, "purge"), TestCase(ClientRequestMsg.RequestType.TEST, "test")]
		[TestCase(ClientRequestMsg.RequestType.MAINT_PURGELOCALS, "maint"), TestCase(ClientRequestMsg.RequestType.STATUS_GET, "status")]
		[TestCase(ClientRequestMsg.RequestType.STORED_ASSET_IDS_GET, "ids"), TestCase(ClientRequestMsg.RequestType.GET_DONTCACHE, "get-dontcache")]
		public void WhipRequestsSentToSocketMatchLegacyFrames(ClientRequestMsg.RequestType type, string name) {
			var expected = Fixture("request-" + name);
			WithSockets((client, peer) => {
				var request = type != ClientRequestMsg.RequestType.PUT
					? new ClientRequestMsg(type, AssetId.ToString("N"))
					: new ClientRequestMsg(type, AssetId.ToString("N"), Fixture("whip-full"));
				request.Send(client);
				client.Shutdown(SocketShutdown.Send);
				var actual = new byte[expected.Length];
				var offset = 0;
				while (offset < actual.Length) {
					var received = peer.Receive(actual, offset, actual.Length - offset, SocketFlags.None);
					if (received == 0) { throw new EndOfStreamException(); }
					offset += received;
				}
				Assert.That(actual, Is.EqualTo(expected));
				Assert.That(peer.Receive(new byte[1]), Is.EqualTo(0), "request must not append trailing bytes");
			});
		}

		[Test]
		public void WhipResponseReadsFrozenFoundFrame() {
			WithSockets((client, peer) => {
				var bytes = Fixture("response-found");
				SendAll(peer, bytes);
				var response = new ServerResponseMsg(client);
				Assert.That(response.Status, Is.EqualTo(ServerResponseMsg.Result.FOUND));
				Assert.That(response.AssetUUID, Is.EqualTo(AssetId.ToString("N")));
				Assert.That(response.Data.data, Is.EqualTo(Fixture("whip-full")));
			});
		}
	}
}
