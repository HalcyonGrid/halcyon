using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.Aperture.Tests.Unit {
	/// <summary>The old aperture.cfg of the C++ Aperture, read until 11.0 (ADR 0027 point 6, ADR 0047 point 7).</summary>
	[TestFixture]
	public class TestLegacyCfg {
		// aperture.sample.cfg from HalcyonGrid/aperture (fa9c7b1), with the placeholders filled in.
		private const string FILLED_IN_SAMPLE = @"http_listen_port = 8426
caps_token = 2960079
whip_url = whip://s3cret@10.1.2.3:32701
";

		private static ApertureSettings Read(string text, List<string> warnings = null) =>
			ApertureSettings.FromLegacyCfg(text, warning => warnings?.Add(warning));

		[Test]
		public void TestFilledInSampleGivesAWorkingConfiguration() {
			var warnings = new List<string>();

			var settings = Read(FILLED_IN_SAMPLE, warnings);

			Assert.AreEqual(8426u, settings.Port);
			Assert.AreEqual("2960079", settings.Options.AdminToken);
			Assert.AreEqual(1, settings.WhipServers.Count);
			var whip = settings.WhipServers[0].Single();
			Assert.AreEqual("10.1.2.3", whip.Host);
			Assert.AreEqual(32701, whip.Port);
			Assert.AreEqual("s3cret", whip.Password);
			Assert.AreEqual("*", settings.Address);
			Assert.IsFalse(settings.Debug);
			Assert.IsEmpty(settings.Problems());
			Assert.IsEmpty(warnings);
		}

		[Test]
		public void TestWindowsLineEndingsAndCommentsAndSpacing() {
			var settings = Read("# Aperture\r\n\r\n  http_listen_port=9000  \r\n   # a comment\r\ncaps_token =   tok en  \r\nwhip_url = whip://p@h:1\r\n");

			Assert.AreEqual(9000u, settings.Port);
			Assert.AreEqual("tok en", settings.Options.AdminToken);
			Assert.AreEqual("h", settings.WhipServers[0][0].Host);
		}

		[Test]
		public void TestCommentsStartAnywhereOnALineAsInBoost() {
			var settings = Read("http_listen_port = 9000 # the old port\ncaps_token = abc # note\nwhip_url = whip://p@h:1#primary\n[section] # comment\n");

			Assert.AreEqual(9000u, settings.Port);
			Assert.AreEqual("abc", settings.Options.AdminToken);
			Assert.AreEqual(1, settings.WhipServers[0][0].Port);
		}

		[Test]
		public void TestPortDefaultsTo8000() {
			Assert.AreEqual(8000u, Read("caps_token = x\nwhip_url = whip://p@h:1\n").Port);
		}

		[TestCase("true", true)]
		[TestCase("yes", true)]
		[TestCase("ON", true)]
		[TestCase("1", true)]
		[TestCase("false", false)]
		[TestCase("No", false)]
		public void TestDebugIsABoostBool(string value, bool expected) {
			Assert.AreEqual(expected, Read($"debug = {value}\n").Debug);
		}

		[Test]
		public void TestCloudFilesKeysAreIgnoredWithOneWarningListingThem() {
			var warnings = new List<string>();

			var settings = Read(FILLED_IN_SAMPLE + @"enable_cloudfiles = true
cf_username = someone
cf_api_key = abc
cf_container_prefix = p
cf_region_name = ORD
cf_use_internal_url = true
cf_worker_threads = 8
", warnings);

			Assert.AreEqual(1, warnings.Count);
			StringAssert.Contains("cf_api_key", warnings[0]);
			StringAssert.Contains("cf_container_prefix", warnings[0]);
			StringAssert.Contains("cf_region_name", warnings[0]);
			StringAssert.Contains("cf_use_internal_url", warnings[0]);
			StringAssert.Contains("cf_username", warnings[0]);
			StringAssert.Contains("cf_worker_threads", warnings[0]);
			StringAssert.Contains("enable_cloudfiles", warnings[0]);
			Assert.IsEmpty(settings.Problems(), "the rest of the file still works");
		}

		[Test]
		public void TestCacheSizeIsReadAndExplained() {
			var warnings = new List<string>();

			var settings = Read(FILLED_IN_SAMPLE + "cache_size = 104857600\n", warnings);

			Assert.AreEqual(1, warnings.Count);
			StringAssert.Contains("104857600", warnings[0]);
			StringAssert.Contains("CachePath", warnings[0]);
			Assert.AreEqual(string.Empty, settings.CachePath);
		}

		[Test]
		public void TestCacheSizeZeroSaysNothing() {
			var warnings = new List<string>();

			Read(FILLED_IN_SAMPLE + "cache_size = 0\n", warnings);

			Assert.IsEmpty(warnings);
		}

		[Test]
		public void TestWhipDisabledLeavesNoWhipServer() {
			var settings = Read(FILLED_IN_SAMPLE + "enable_whip = false\n");

			Assert.AreEqual(0, settings.WhipServers.Count);
			Assert.IsNotEmpty(settings.Problems());
		}

		[Test]
		public void TestMissingTokenIsAProblem() {
			var settings = Read("whip_url = whip://p@h:1\n");

			Assert.IsTrue(settings.Problems().Any(problem => problem.Contains("AdminToken")));
		}

		[TestCase("whip_url = http://p@h:1")]
		[TestCase("whip_url = whip://h:1")]
		[TestCase("whip_url = whip://p@h")]
		[TestCase("whip_url = whip://p@h:notaport")]
		[TestCase("whip_url = whip://p@h:99999")]
		public void TestBadWhipUrlIsWarnedAboutAndLeftOut(string line) {
			var warnings = new List<string>();

			var settings = Read($"caps_token = x\n{line}\n", warnings);

			Assert.AreEqual(0, settings.WhipServers.Count);
			StringAssert.Contains("whip_url", warnings.Single());
		}

		[Test]
		public void TestBadPortKeepsTheDefaultAndWarns() {
			var warnings = new List<string>();

			var settings = Read("http_listen_port = eighty\n", warnings);

			Assert.AreEqual(8000u, settings.Port);
			StringAssert.Contains("http_listen_port", warnings.Single());
		}

		[Test]
		public void TestUnknownKeysAreWarnedAbout() {
			var warnings = new List<string>();

			Read(FILLED_IN_SAMPLE + "mystery = 1\n", warnings);

			StringAssert.Contains("mystery", warnings.Single());
		}

		[Test]
		public void TestLineThatIsNotKeyValueIsWarnedAboutAndNothingIsRead() {
			var warnings = new List<string>();

			var settings = Read("this is not a setting\n", warnings);

			Assert.AreEqual(1, warnings.Count);
			Assert.IsNotEmpty(settings.Problems());
		}

		[Test]
		public void TestSectionHeadersPrefixKeysAsInBoost()  {
			var values = BoostConfigFile.Parse("[net]\nport = 1\n[other]\nport = 2\n");

			Assert.AreEqual("1", values["net.port"]);
			Assert.AreEqual("2", values["other.port"]);
		}
	}
}
