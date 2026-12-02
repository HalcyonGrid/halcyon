// Explicit capture tool, excluded from normal builds. Run ONLY against archived legacy assemblies.
using System;
using System.IO;
using System.Reflection;
using ChattelTests;
using InWorldz.Data.Assets.Stratus;
using InWorldz.Whip.Client;
using ProtoBuf;

class CaptureLegacyFormats {
	static string output;
	static void Save(string name, byte[] bytes) {
		File.WriteAllText(Path.Combine(output, name + ".hex"), BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant() + "\n");
	}
	static byte[] Request(ClientRequestMsg request) {
		return ((AppendableByteArray)typeof(ClientRequestMsg).GetField("_data", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(request)).data;
	}
	static void Main(string[] args) {
		output = args[0]; Directory.CreateDirectory(output);
		foreach (var name in new[] { "full", "minimal", "defaults", "empty", "fractional", "epoch", "before-epoch", "min-date", "max-date", "unspecified", "local-kind", "max-flags" }) {
			using (var stream = new MemoryStream()) {
				Serializer.Serialize(stream, TestLegacyFormats.Sample(name));
				Save("protobuf-" + name, stream.ToArray());
			}
		}
		foreach (var name in new[] { "full", "whip-empty", "epoch", "before-epoch", "fractional", "epoch-max", "epoch-wrap", "before-epoch-fractional" }) {
			Save("whip-" + name, StratusAsset.ToWHIPSerialized(TestLegacyFormats.Sample(name)));
		}
		var full = TestLegacyFormats.Sample("full");
		Save("request-get", Request(new ClientRequestMsg(ClientRequestMsg.RequestType.GET, full.Id.ToString("N"))));
		foreach (var pair in new[] {
			Tuple.Create(ClientRequestMsg.RequestType.PURGE, "purge"), Tuple.Create(ClientRequestMsg.RequestType.TEST, "test"),
			Tuple.Create(ClientRequestMsg.RequestType.MAINT_PURGELOCALS, "maint"), Tuple.Create(ClientRequestMsg.RequestType.STATUS_GET, "status"),
			Tuple.Create(ClientRequestMsg.RequestType.STORED_ASSET_IDS_GET, "ids"), Tuple.Create(ClientRequestMsg.RequestType.GET_DONTCACHE, "get-dontcache") }) {
			Save("request-" + pair.Item2, Request(new ClientRequestMsg(pair.Item1, full.Id.ToString("N"))));
		}
		foreach (var status in new[] { Tuple.Create(11, "not-found"), Tuple.Create(13, "ok"), Tuple.Create(12, "error") }) {
			var body = status.Item1 == 12 ? System.Text.Encoding.ASCII.GetBytes("legacy error") : new byte[0];
			Save("response-" + status.Item2, Request(new ClientRequestMsg((ClientRequestMsg.RequestType)status.Item1, full.Id.ToString("N"), body)));
		}
		var payload = StratusAsset.ToWHIPAsset(full).Serialize().data;
		Save("request-put", Request(new ClientRequestMsg(ClientRequestMsg.RequestType.PUT, full.Id.ToString("N"), payload)));
		// FOUND's numeric value and framing match GET with a body. Synthetic peer frame, not a live server capture.
		Save("response-found", Request(new ClientRequestMsg(ClientRequestMsg.RequestType.GET, full.Id.ToString("N"), payload)));
		var assembly = typeof(StratusAsset).Assembly;
		var nodeType = assembly.GetType("Chattel.WriteCacheNode");
		var cacheType = assembly.GetType("Chattel.WriteCache");
		var node = Activator.CreateInstance(nodeType, new object[] { new byte[17], 25UL });
		nodeType.GetProperty("AssetId").SetValue(node, full.Id, null);
		Save("node-free", (byte[])nodeType.GetMethod("ToByteArray").Invoke(node, null));
		nodeType.GetProperty("IsAvailable").SetValue(node, false, null);
		Save("node-pending", (byte[])nodeType.GetMethod("ToByteArray").Invoke(node, null));
		var cachePath = Path.Combine(Path.GetTempPath(), "capture-" + Guid.NewGuid().ToString("N"));
		try {
			Activator.CreateInstance(cacheType, new object[] { new FileInfo(cachePath), 2U });
			Save("cache-initial", File.ReadAllBytes(cachePath));
			var cache = Activator.CreateInstance(cacheType, new object[] { new FileInfo(cachePath), 3U });
			Save("cache-expanded", File.ReadAllBytes(cachePath));
			cache = Activator.CreateInstance(cacheType, new object[] { new FileInfo(cachePath), 3U });
			node = cacheType.GetMethod("WriteNode").Invoke(cache, new object[] { full });
			Save("cache-pending", File.ReadAllBytes(cachePath));
			cacheType.GetMethod("ClearNode").Invoke(cache, new[] { node });
			Save("cache-cleared", File.ReadAllBytes(cachePath));
		} finally { File.Delete(cachePath); }
	}
}
