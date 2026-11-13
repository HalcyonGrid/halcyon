using System;
using System.IO;
using System.Linq;
using Chattel;
using InWorldz.Data.Assets.Stratus;
using NSubstitute;
using NUnit.Framework;

namespace ChattelTests {
	[TestFixture]
	public class TestBehaviorRegressions {
		private string _directory = null!;
		[SetUp] public void SetUp() {
			_directory = Path.Combine(Path.GetTempPath(), "chattel-behavior-" + Guid.NewGuid());
			Directory.CreateDirectory(_directory);
		}
		[TearDown] public void TearDown() => Directory.Delete(_directory, true);

		[Test] public void EmptyIdCallsBackOnceWithoutReadingStorage() {
			var server = Substitute.For<IAssetServer>();
			var local = Substitute.For<IChattelLocalStorage>();
			var reader = new ChattelReader(new ChattelConfiguration(_directory, server), local);
			var calls = 0;
			reader.GetAssetAsync(Guid.Empty, asset => { calls++; Assert.That(asset, Is.Null); });
			Assert.That(calls, Is.EqualTo(1));
			Assert.That(local.ReceivedCalls(), Is.Empty);
			Assert.That(server.ReceivedCalls(), Is.Empty);
		}

		[Test] public void NoWriteCacheDoesNotAddNullReferenceToUpstreamErrors() {
			var server = Substitute.For<IAssetServer>();
			server.When(s => s.StoreAssetSync(Arg.Any<StratusAsset>())).Do(_ => throw new IOException("offline"));
			var writer = new ChattelWriter(new ChattelConfiguration(server));
			var error = Assert.Throws<AggregateException>(() => writer.PutAssetSync(new StratusAsset { Id = Guid.NewGuid() }));
			Assert.That(error!.Flatten().InnerExceptions.Select(e => e.GetType()), Is.EqualTo(new[] { typeof(IOException) }));
		}

		[Test] public void DefaultLocalStorageReplaysPendingAssetOnRestart() {
			var file = Path.Combine(_directory, "pending.cache");
			var server = Substitute.For<IAssetServer>();
			var config = new ChattelConfiguration(_directory, file, 4, server);
			var asset = new StratusAsset { Id = Guid.NewGuid(), Data = new byte[] { 1 } };
			new AssetStorageSimpleFolderTree(config).StoreAsset(asset);
			new WriteCache(new FileInfo(file), 4).WriteNode(asset);
			Assert.DoesNotThrow(() => new ChattelWriter(config));
			server.Received(1).StoreAssetSync(Arg.Is<StratusAsset>(a => a.Id == asset.Id));
			Assert.DoesNotThrow(() => new WriteCache(new FileInfo(file), 4));
		}

		[Test] public void FailedReplayKeepsPendingRecord() {
			var file = Path.Combine(_directory, "pending.cache");
			var server = Substitute.For<IAssetServer>();
			var config = new ChattelConfiguration(_directory, file, 4, server);
			var asset = new StratusAsset { Id = Guid.NewGuid() };
			var local = new AssetStorageSimpleFolderTree(config);
			local.StoreAsset(asset);
			new WriteCache(new FileInfo(file), 4).WriteNode(asset);
			var pending = File.ReadAllBytes(file);
			server.When(s => s.StoreAssetSync(Arg.Any<StratusAsset>())).Do(_ => throw new IOException("offline"));
			Assert.Throws<AggregateException>(() => new ChattelWriter(config, local));
			Assert.That(File.ReadAllBytes(file), Is.EqualTo(pending));
		}
	}
}
