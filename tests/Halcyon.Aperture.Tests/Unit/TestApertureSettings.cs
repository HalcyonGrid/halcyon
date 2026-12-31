using System;
using System.Linq;
using Halcyon.Configuration;
using NUnit.Framework;

namespace Halcyon.Aperture.Tests.Unit {
	[TestFixture]
	public class TestApertureSettings {
		private static ApertureSettings Read(string toml) {
			var source = TomlConfigSource.Parse(toml, "test");
			source.Alias.AddAlias("Yes", true);
			return ApertureSettings.FromIni(source);
		}

		[Test]
		public void TestEmptyIniGivesDefaultsAndProblems() {
			var settings = Read(string.Empty);

			Assert.AreEqual("*", settings.Address);
			Assert.AreEqual(8000u, settings.Port);
			Assert.AreEqual(TimeSpan.FromSeconds(120), settings.Options.NegativeCacheItemLifetime);
			Assert.AreEqual(2, settings.Problems().Count(), "no token and nothing to read from");
		}

		[Test]
		public void TestServerSectionIsRead() {
			var settings = Read(@"
[Server]
Address = ""127.0.0.1""
Port = 8426
AdminToken = ""secret""
AllowedAssetTypes = ""0, 12, 49""
[Cache]
NegativeCacheItemLifetimeSeconds = 0
");

			Assert.AreEqual("127.0.0.1", settings.Address);
			Assert.AreEqual(8426u, settings.Port);
			Assert.AreEqual("secret", settings.Options.AdminToken);
			CollectionAssert.AreEquivalent(new sbyte[] { 0, 12, 49 }, settings.Options.ValidTypes);
			Assert.AreEqual(TimeSpan.Zero, settings.Options.NegativeCacheItemLifetime);
		}

		[Test]
		public void TestAllowedAssetTypesCanBeATomlArray() {
			var settings = Read(@"
[Server]
AdminToken = ""secret""
AllowedAssetTypes = [0, 12, 49]
");

			CollectionAssert.AreEquivalent(new sbyte[] { 0, 12, 49 }, settings.Options.ValidTypes);
		}

		[Test]
		public void TestWhipServersGroupedSeriallyAndInParallel() {
			var settings = Read(@"
[Server]
AdminToken = ""secret""
[AssetsRead]
Servers = ""A & B, C""
[A]
Type = ""WHIP""
Host = ""a.example""
[B]
Type = ""whip""
Host = ""b.example""
Port = 1234
Password = ""pw""
[C]
Type = ""WHIP""
Host = ""c.example""
");

			Assert.AreEqual(0, settings.Problems().Count());
			Assert.AreEqual(2, settings.WhipServers.Count);
			CollectionAssert.AreEqual(new[] { "A", "B" }, settings.WhipServers[0].Select(s => s.Name));
			Assert.AreEqual("a.example", settings.WhipServers[0][0].Host);
			Assert.AreEqual(32700, settings.WhipServers[0][0].Port);
			Assert.AreEqual("changeme", settings.WhipServers[0][0].Password);
			Assert.AreEqual(1234, settings.WhipServers[0][1].Port);
			Assert.AreEqual("pw", settings.WhipServers[0][1].Password);
			CollectionAssert.AreEqual(new[] { "C" }, settings.WhipServers[1].Select(s => s.Name));
		}

		[Test]
		public void TestCloudFilesAndUnknownSectionsAreSkipped() {
			var settings = Read(@"
[Server]
AdminToken = ""secret""
[AssetsRead]
Servers = ""Lunacy, Mystery""
[Lunacy]
Type = ""CF""
Username = ""x""
[Mystery]
");

			Assert.AreEqual(0, settings.WhipServers.Count);
		}

		[Test]
		public void TestSendLimitIsOffByDefault() {
			var settings = Read(@"
[Server]
AdminToken = ""secret""
[AssetsRead]
CachePath = ""somewhere""
");

			Assert.AreEqual(0, settings.Options.MaxSendBytesPerSecond);
			Assert.AreEqual(0, settings.Problems().Count());
		}

		[TestCase("625000", 625000)]
		[TestCase("0", 0)]
		[TestCase("\"125000000\"", 125000000)] // the environment layer gives every value as text
		public void TestSendLimitIsRead(string value, long expected) {
			var settings = Read($@"
[Server]
AdminToken = ""secret""
MaxSendBytesPerSecond = {value}
[AssetsRead]
CachePath = ""somewhere""
");

			Assert.AreEqual(expected, settings.Options.MaxSendBytesPerSecond);
			Assert.AreEqual(0, settings.Problems().Count());
		}

		[TestCase("-1")]
		[TestCase("1.5")]
		[TestCase("\"fast\"")]
		[TestCase("\"\"")]
		[TestCase("\"99999999999999999999\"")]
		public void TestBadSendLimitIsAStartUpProblem(string value) {
			var settings = Read($@"
[Server]
AdminToken = ""secret""
MaxSendBytesPerSecond = {value}
[AssetsRead]
CachePath = ""somewhere""
");

			var problems = settings.Problems().ToList();
			Assert.AreEqual(1, problems.Count, string.Join(" | ", problems));
			StringAssert.Contains("MaxSendBytesPerSecond", problems[0]);
		}

		[Test]
		public void TestServerRefusesANegativeSendLimit() {
			var options = new ApertureOptions { AdminToken = "t", MaxSendBytesPerSecond = -1 };

			Assert.Throws<ArgumentOutOfRangeException>(() => new ApertureServer(options, null, "127.0.0.1", 0));
		}

		[Test]
		public void TestCachePathAloneIsEnoughToServeFrom() {
			var settings = Read(@"
[Server]
AdminToken = ""secret""
[AssetsRead]
CachePath = ""somewhere""
");

			Assert.AreEqual("somewhere", settings.CachePath);
			Assert.AreEqual(0, settings.Problems().Count());
		}
	}
}
