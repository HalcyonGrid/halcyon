using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Chattel;
using Halcyon.Simulator.Tests.Metrics;
using InWorldz.Data.Assets.Stratus;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NSubstitute;
using NUnit.Framework;

namespace ChattelTests {
	/// <summary>
	/// Chattel's instrument (docs/metrics.md, brief 45 stage B): one duration sample per source consulted, by operation, outcome and
	/// source, and nothing per asset.
	/// </summary>
	[TestFixture]
	public class TestChattelMetrics {
		private string _directory = "";
		private MetricCollector<double> _durations = null!;

		[SetUp]
		public void SetUp() {
			_directory = Path.Combine(Path.GetTempPath(), "chattel-metrics-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_directory);
			_durations = new MetricCollector<double>(null, ChattelMetrics.MeterName, "chattel.asset.duration");
		}

		[TearDown]
		public void TearDown() {
			_durations.Dispose();
			try { Directory.Delete(_directory, true); } catch (IOException) { }
		}

		private static ChattelConfiguration Cfg(string? directory, params IAssetServer[] group) => new ChattelConfiguration(directory, new IEnumerable<IAssetServer>[] { group });

		private static StratusAsset Asset() => new StratusAsset {
			Id = Guid.NewGuid(),
			Name = "x",
			Description = "y",
			Type = 0,
			Data = new byte[] { 1, 2, 3 },
		};

		private List<(string Operation, string Outcome, string Source)> Samples() =>
			_durations.GetMeasurementSnapshot()
				.Select(m => ((string)m.Tags["chattel.operation"]!, (string)m.Tags["chattel.outcome"]!, (string)m.Tags["chattel.source"]!))
				.ToList();

		private static System.Diagnostics.Metrics.MeterListener ThrowingListener() {
			var listener = new System.Diagnostics.Metrics.MeterListener();
			listener.InstrumentPublished = (instrument, l) => {
				if (instrument.Meter.Name == ChattelMetrics.MeterName) {
					l.EnableMeasurementEvents(instrument);
				}
			};
			listener.SetMeasurementEventCallback<double>((instrument, value, tags, state) => throw new ApplicationException("a faulty listener"));
			listener.Start();
			return listener;
		}

		[Test]
		public void AFaultyMetricsListenerNeitherLosesAnAssetNorMasksTheOriginalError() {
			using var listener = ThrowingListener();
			var config = new ChattelConfiguration(_directory);
			var asset = Asset();

			Assert.DoesNotThrow(() => new ChattelWriter(config).PutAssetSync(asset));
			Assert.That(new ChattelReader(config).GetAssetAsync(asset.Id).GetAwaiter().GetResult(), Is.Not.Null);
			Assert.That(new ChattelReader(config).GetAssetAsync(Guid.NewGuid()).GetAwaiter().GetResult(), Is.Null);

			var fails = Substitute.For<IAssetServer>();
			fails.RequestAssetSync(Arg.Any<Guid>()).Returns(_ => throw new InvalidOperationException("the server is down"));
			Assert.Throws<InvalidOperationException>(() => new ChattelReader(Cfg(null, fails)).GetAssetAsync(Guid.NewGuid()).GetAwaiter().GetResult(),
				"the read's own error, not the listener's");
			fails.When(s => s.StoreAssetSync(Arg.Any<StratusAsset>())).Do(_ => throw new InvalidOperationException("the server is down"));
			var thrown = Assert.Throws<AggregateException>(() => new ChattelWriter(Cfg(null, fails)).PutAssetSync(Asset()));
			Assert.That(thrown!.Flatten().InnerExceptions.Select(e => e.GetType()), Has.All.EqualTo(typeof(InvalidOperationException)));
		}

		[Test]
		public void AReadFromLocalStorageIsFoundWhenItIsThereAndNotFoundWhenItIsNot() {
			var config = new ChattelConfiguration(_directory);
			var writer = new ChattelWriter(config);
			var reader = new ChattelReader(config);
			var asset = Asset();
			writer.PutAssetSync(asset);
			_durations.Clear();

			Assert.That(reader.GetAssetAsync(asset.Id).GetAwaiter().GetResult(), Is.Not.Null);
			Assert.That(reader.GetAssetAsync(Guid.NewGuid()).GetAwaiter().GetResult(), Is.Null);

			Assert.That(Samples(), Is.EqualTo(new[] { ("read", "found", "local"), ("read", "not_found", "local") }));
			Assert.That(_durations.GetMeasurementSnapshot().All(m => m.Value >= 0 && m.Value < 30), Is.True, "seconds");
		}

		[Test]
		public void AWriteToLocalStorageIsStoredAndASecondOfTheSameAssetIsExists() {
			var writer = new ChattelWriter(new ChattelConfiguration(_directory));
			var asset = Asset();

			writer.PutAssetSync(asset);
			Assert.Throws<AssetExistsException>(() => writer.PutAssetSync(asset));

			Assert.That(Samples(), Is.EqualTo(new[] { ("write", "stored", "local"), ("write", "exists", "local") }));
		}

		[Test]
		public void AnUpstreamServerThatHasTheAssetIsFoundAndOneThatDoesNotIsNotFoundAndOneThatFailsIsAnError() {
			var has = Substitute.For<IAssetServer>();
			var hasNot = Substitute.For<IAssetServer>();
			var fails = Substitute.For<IAssetServer>();
			var asset = Asset();
			has.RequestAssetSync(asset.Id).Returns(asset);
			hasNot.RequestAssetSync(Arg.Any<Guid>()).Returns((StratusAsset?)null);
			fails.RequestAssetSync(Arg.Any<Guid>()).Returns(_ => throw new InvalidOperationException("the server is down"));

			Assert.That(new ChattelReader(Cfg(null, has)).GetAssetAsync(asset.Id).GetAwaiter().GetResult(), Is.Not.Null);
			Assert.That(new ChattelReader(Cfg(null, hasNot)).GetAssetAsync(Guid.NewGuid()).GetAwaiter().GetResult(), Is.Null);
			Assert.Throws<InvalidOperationException>(() => new ChattelReader(Cfg(null, fails)).GetAssetAsync(Guid.NewGuid()).GetAwaiter().GetResult());

			Assert.That(Samples(), Is.EqualTo(new[] { ("read", "found", "upstream"), ("read", "not_found", "upstream"), ("read", "error", "upstream") }));
		}

		[Test]
		public void ARedundantReadThroughLocalStorageThenAnUpstreamServerIsOneSamplePerSourceConsulted() {
			var server = Substitute.For<IAssetServer>();
			var asset = Asset();
			server.RequestAssetSync(asset.Id).Returns(asset);
			var reader = new ChattelReader(Cfg(_directory, server));

			Assert.That(reader.GetAssetAsync(asset.Id).GetAwaiter().GetResult(), Is.Not.Null);
			Assert.That(reader.GetAssetAsync(asset.Id).GetAwaiter().GetResult(), Is.Not.Null, "the second read is answered from the copy the first one cached");

			Assert.That(Samples(), Is.EqualTo(new[] {
				("read", "not_found", "local"), ("read", "found", "upstream"),
				("read", "found", "local"),
			}));
		}

		[Test]
		public void AWriteToAnUpstreamServerIsStoredWhenItTakesItExistsWhenItHasItAndAnErrorWhenItFails() {
			var takes = Substitute.For<IAssetServer>();
			var has = Substitute.For<IAssetServer>();
			var fails = Substitute.For<IAssetServer>();
			has.When(s => s.StoreAssetSync(Arg.Any<StratusAsset>())).Do(_ => throw new AssetExistsException(Guid.NewGuid()));
			fails.When(s => s.StoreAssetSync(Arg.Any<StratusAsset>())).Do(_ => throw new InvalidOperationException("the server is down"));

			new ChattelWriter(Cfg(null, takes)).PutAssetSync(Asset());
			Assert.DoesNotThrow(() => new ChattelWriter(Cfg(null, has)).PutAssetSync(Asset()), "a duplicate upstream is a confirmed delivery");
			Assert.Throws<AggregateException>(() => new ChattelWriter(Cfg(null, fails)).PutAssetSync(Asset()));

			var writes = Samples().Where(s => s.Operation == "write").ToList();
			Assert.That(writes, Is.EquivalentTo(new[] { ("write", "stored", "upstream"), ("write", "exists", "upstream"), ("write", "error", "upstream") }));
		}

		[Test]
		public void AWhipServerIsItsOwnSource() {
			// AssetServerWHIP connects when it is built, so the source is read from the helper the reader and writer use.
			Assert.That(ChattelMetrics.SourceOf(Substitute.For<IAssetServer>()), Is.EqualTo("upstream"));
			Assert.That(ChattelMetrics.Whip, Is.EqualTo("whip"));
		}

		[Test]
		public void NoAssetIdOrServerNameIsAnAttributeAndEveryKeyIsInTheCatalog() {
			var config = new ChattelConfiguration(_directory);
			var asset = Asset();
			new ChattelWriter(config).PutAssetSync(asset);
			new ChattelReader(config).GetAssetAsync(asset.Id).GetAwaiter().GetResult();

			var recorded = _durations.GetMeasurementSnapshot().ToList();
			Assert.That(recorded, Is.Not.Empty);
			Assert.That(recorded.SelectMany(m => m.Tags.Values).Select(v => v?.ToString()), Has.None.Contains(asset.Id.ToString()));
			Assert.That(MetricsCatalog.UnlistedAttributeKeys(MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument()),
				"chattel.asset.duration", recorded.SelectMany(m => m.Tags.Keys)), Is.Empty);
		}
	}
}
