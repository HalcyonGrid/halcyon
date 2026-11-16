using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Chattel;
using InWorldz.Data.Assets.Stratus;
using NSubstitute;
using NUnit.Framework;

namespace ChattelTests {
	/// <summary>
	/// Keeping chosen assets off an upstream server (kf6kjg/chattel#5, handoff brief 23 item 7): opt-in, per server, a list of
	/// <see cref="AssetFilter"/>s. The default, no exclusions, sends everything as before.
	/// </summary>
	[TestFixture]
	public class TestUploadExclusions {
		private string _directory = "";

		[SetUp]
		public void SetUp() {
			_directory = Path.Combine(Path.GetTempPath(), "chattel-exclusions-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_directory);
		}

		[TearDown]
		public void TearDown() {
			try { Directory.Delete(_directory, true); } catch (IOException) { }
		}

		private static StratusAsset Asset(bool local = false, bool temporary = false) => new StratusAsset {
			Id = Guid.NewGuid(),
			Name = "x",
			Description = "y",
			Type = 0,
			Local = local,
			Temporary = temporary,
			Data = new byte[] { 1, 2, 3 },
		};

		private static AssetFilter Temporary() => new AssetFilter { TemporaryFilter = true };
		private static AssetFilter Local() => new AssetFilter { LocalFilter = true };

		private static ChattelConfiguration Config(string? dir, params IAssetServer[][] groups) => new ChattelConfiguration(dir, groups);

		[Test]
		public void ByDefaultEverythingIsSentToEveryServer() {
			var a = Substitute.For<IAssetServer>();
			var b = Substitute.For<IAssetServer>();
			var writer = new ChattelWriter(Config(_directory, new[] { a, b }));
			var asset = Asset(local: true, temporary: true);

			writer.PutAssetSync(asset);

			a.Received(1).StoreAssetSync(asset);
			b.Received(1).StoreAssetSync(asset);
		}

		[Test]
		public void AnExcludedAssetIsKeptLocallyAndNotSent() {
			var server = Substitute.For<IAssetServer>();
			var config = Config(_directory, new[] { server });
			config.SetUploadExclusions(server, new[] { Temporary() });
			var writer = new ChattelWriter(config);
			var asset = Asset(temporary: true);

			Assert.DoesNotThrow(() => writer.PutAssetSync(asset));

			server.DidNotReceiveWithAnyArgs().StoreAssetSync(null!);
			Assert.That(new AssetStorageSimpleFolderTree(config).TryGetAsset(asset.Id, out var stored), Is.True, "kept in local storage");
			Assert.That(stored!.Temporary, Is.True);
		}

		[Test]
		public void AnAssetThatMatchesNoFilterIsSentAsUsual() {
			var server = Substitute.For<IAssetServer>();
			var config = Config(_directory, new[] { server });
			config.SetUploadExclusions(server, new[] { Temporary() });
			var writer = new ChattelWriter(config);
			var asset = Asset(local: true, temporary: false);

			writer.PutAssetSync(asset);

			server.Received(1).StoreAssetSync(asset);
		}

		[Test]
		public void AnyOneFilterMatchingExcludes() {
			var server = Substitute.For<IAssetServer>();
			var config = Config(_directory, new[] { server });
			config.SetUploadExclusions(server, new[] { Temporary(), Local() });
			var writer = new ChattelWriter(config);

			writer.PutAssetSync(Asset(local: true));
			writer.PutAssetSync(Asset(temporary: true));
			writer.PutAssetSync(Asset());

			server.ReceivedWithAnyArgs(1).StoreAssetSync(null!);
		}

		[Test]
		public void AFilterWithSeveralConditionsNeedsAllOfThem() {
			var server = Substitute.For<IAssetServer>();
			var config = Config(_directory, new[] { server });
			config.SetUploadExclusions(server, new[] { new AssetFilter { LocalFilter = true, TemporaryFilter = true } });
			var writer = new ChattelWriter(config);

			writer.PutAssetSync(Asset(local: true));
			writer.PutAssetSync(Asset(temporary: true));
			writer.PutAssetSync(Asset(local: true, temporary: true));

			server.ReceivedWithAnyArgs(2).StoreAssetSync(null!);
		}

		[Test]
		public void AFilterWithNothingSetMatchesNothing() {
			var server = Substitute.For<IAssetServer>();
			var config = Config(_directory, new[] { server });
			config.SetUploadExclusions(server, new[] { new AssetFilter() });
			var writer = new ChattelWriter(config);

			writer.PutAssetSync(Asset(local: true, temporary: true));

			server.ReceivedWithAnyArgs(1).StoreAssetSync(null!);
		}

		[Test]
		public void TheExclusionIsPerServer() {
			var keep = Substitute.For<IAssetServer>();
			var other = Substitute.For<IAssetServer>();
			var config = Config(_directory, new[] { keep, other });
			config.SetUploadExclusions(keep, new[] { Temporary() });
			var writer = new ChattelWriter(config);
			var asset = Asset(temporary: true);

			writer.PutAssetSync(asset);

			keep.DidNotReceiveWithAnyArgs().StoreAssetSync(null!);
			other.Received(1).StoreAssetSync(asset);
		}

		[Test]
		public void WhenEveryServerOfAGroupIsExcludedLaterGroupsAreNotTried() {
			var primary = Substitute.For<IAssetServer>();
			var fallback = Substitute.For<IAssetServer>();
			var config = Config(_directory, new[] { primary }, new[] { fallback });
			config.SetUploadExclusions(primary, new[] { Temporary() });
			var writer = new ChattelWriter(config);

			writer.PutAssetSync(Asset(temporary: true));

			primary.DidNotReceiveWithAnyArgs().StoreAssetSync(null!);
			fallback.DidNotReceiveWithAnyArgs().StoreAssetSync(null!);
		}

		[Test]
		public void AFailureOfTheOnlyTargetStillFallsBackToTheNextGroup() {
			var primary = Substitute.For<IAssetServer>();
			var fallback = Substitute.For<IAssetServer>();
			primary.When(s => s.StoreAssetSync(Arg.Any<StratusAsset>())).Do(_ => throw new InvalidOperationException("down"));
			var config = Config(_directory, new[] { primary }, new[] { fallback });
			config.SetUploadExclusions(primary, new[] { Temporary() });
			var writer = new ChattelWriter(config);
			var asset = Asset(temporary: false);

			writer.PutAssetSync(asset);

			fallback.Received(1).StoreAssetSync(asset);
		}

		[Test]
		public void ExclusionsNeedLocalStorageToHoldTheAssets() {
			var server = Substitute.For<IAssetServer>();
			var config = new ChattelConfiguration(new[] { new[] { server } });

			Assert.Throws<ChattelConfigurationException>(() => config.SetUploadExclusions(server, new[] { Temporary() }));
		}

		[Test]
		public void ExclusionsAreForTheConfiguredServersOnly() {
			var config = Config(_directory, new[] { Substitute.For<IAssetServer>() });

			Assert.Throws<ArgumentException>(() => config.SetUploadExclusions(Substitute.For<IAssetServer>(), new[] { Temporary() }));
			Assert.Throws<ArgumentNullException>(() => config.SetUploadExclusions(null!, new[] { Temporary() }));
		}

		[Test]
		public void NullOrEmptyRemovesTheExclusions() {
			var server = Substitute.For<IAssetServer>();
			var config = Config(_directory, new[] { server });
			config.SetUploadExclusions(server, new[] { Temporary() });
			config.SetUploadExclusions(server, null);
			var writer = new ChattelWriter(config);

			writer.PutAssetSync(Asset(temporary: true));

			server.ReceivedWithAnyArgs(1).StoreAssetSync(null!);
		}

		[Test]
		public void TheWriteCacheOfAnExcludedAssetIsLeftAsAfterAnyOtherWrite() {
			// The write-cache file format is frozen by TestLegacyFormats (fixtures cache-*.hex); this checks that skipping the
			// upload still writes and clears the record exactly as a completed upload does: same bytes in the file afterwards.
			var id = Guid.NewGuid();
			var a = WriteCacheFileAfterOneWrite(excluded: false, id);
			var b = WriteCacheFileAfterOneWrite(excluded: true, id);

			Assert.That(b, Is.EqualTo(a));
		}

		private byte[] WriteCacheFileAfterOneWrite(bool excluded, Guid id) {
			string dir = Path.Combine(_directory, excluded ? "excluded" : "normal");
			Directory.CreateDirectory(dir);
			var server = Substitute.For<IAssetServer>();
			var config = new ChattelConfiguration(dir, Path.Combine(dir, "write.cache"), 4, new[] { new[] { server } });
			if (excluded) {
				config.SetUploadExclusions(server, new[] { Temporary() });
			}
			var asset = Asset(temporary: true);
			asset.Id = id;
			new ChattelWriter(config).PutAssetSync(asset);
			Assert.That(server.ReceivedCalls().Any(), Is.EqualTo(!excluded));
			return File.ReadAllBytes(Path.Combine(dir, "write.cache"));
		}

		[Test]
		public void ReplayingAPendingRecordOfAnExcludedAssetSendsNothingAndClearsTheRecord() {
			string cachePath = Path.Combine(_directory, "write.cache");
			var server = Substitute.For<IAssetServer>();
			var first = new ChattelConfiguration(_directory, cachePath, 4, new[] { new[] { server } });
			var local = new AssetStorageSimpleFolderTree(first);
			var asset = Asset(temporary: true);
			local.StoreAsset(asset);
			// a pending record, as a crash between the local store and the upload would leave it
			var cache = new WriteCache(new FileInfo(cachePath), 4);
			cache.WriteNode(asset);

			var restarted = new ChattelConfiguration(_directory, cachePath, 4, new[] { new[] { server } });
			restarted.SetUploadExclusions(server, new[] { Temporary() });
			// with the record pending, opening the cache with no writer to send it is an error (TestLegacyFormats pins this)
			Assert.Throws<ChattelConfigurationException>(() => new WriteCache(new FileInfo(cachePath), 4));
			Assert.DoesNotThrow(() => new ChattelWriter(restarted));
			Assert.DoesNotThrow(() => new WriteCache(new FileInfo(cachePath), 4), "the record is cleared: nothing is left to send");

			server.DidNotReceiveWithAnyArgs().StoreAssetSync(null!);
		}
	}
}
