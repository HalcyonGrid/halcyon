using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;

namespace Halcyon.Configuration.Tests
{
    /// <summary>
    /// The ini to TOML converter (ADR 0016 decision 6). The proof that it is safe is the equivalence test: for the shipped
    /// samples and a corpus of awkward cases, what the legacy reader makes of the INI equals what the TOML reader makes of
    /// the conversion, for every section and key, as text and through every typed getter.
    /// </summary>
    [TestFixture]
    public class ConfigConverterTests
    {
        private static string RepositoryRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null);
            return dir.FullName;
        }

        private static string Outcome(Func<object> call)
        {
            try { return Convert.ToString(call(), System.Globalization.CultureInfo.InvariantCulture) + ":" + call().GetType().Name; }
            catch (Exception e) { return "throws " + e.GetType().Name; }
        }

        /// <summary>Converts, and asserts the legacy reading of the input equals the TOML reading of the output.</summary>
        private static string AssertEquivalent(string ini, string name = "test.ini")
        {
            ConversionResult result = ConfigConverter.ConvertIni(ini, name);
            Assert.That(result.Errors, Is.Empty, string.Join("\n", result.Errors));

            ConfigSource legacy = LegacyIniConfigSource.Parse(ini, name);
            ConfigSource converted = TomlConfigSource.Parse(result.Toml, "converted " + name);

            Assert.That(converted.Configs.Select(c => c.Name).ToArray(), Is.EqualTo(legacy.Configs.Select(c => c.Name).ToArray()), "sections, in order");
            foreach (IConfig section in legacy.Configs)
            {
                IConfig other = converted.Configs[section.Name];

                // A key the simulator removed (ADR 0030) is commented out of the output on purpose: the rest must still read back exactly.
                int[] kept = Enumerable.Range(0, section.GetKeys().Length).Where(i => !result.Dropped.Contains(section.Name + "." + section.GetKeys()[i], StringComparer.OrdinalIgnoreCase)).ToArray();
                Assert.That(other.GetKeys(), Is.EqualTo(kept.Select(i => section.GetKeys()[i]).ToArray()), "keys of [" + section.Name + "]");
                Assert.That(other.GetValues(), Is.EqualTo(kept.Select(i => section.GetValues()[i]).ToArray()), "values of [" + section.Name + "]");

                foreach (string key in other.GetKeys())
                {
                    Assert.That(Outcome(() => other.GetBoolean(key)), Is.EqualTo(Outcome(() => section.GetBoolean(key))), key + " as boolean");
                    Assert.That(Outcome(() => other.GetInt(key)), Is.EqualTo(Outcome(() => section.GetInt(key))), key + " as int");
                    Assert.That(Outcome(() => other.GetLong(key)), Is.EqualTo(Outcome(() => section.GetLong(key))), key + " as long");
                    Assert.That(Outcome(() => other.GetDouble(key)), Is.EqualTo(Outcome(() => section.GetDouble(key))), key + " as double");
                    Assert.That(Outcome(() => other.GetFloat(key)), Is.EqualTo(Outcome(() => section.GetFloat(key))), key + " as float");
                }
            }
            return result.Toml;
        }

        [TestCase("tests/Halcyon.Configuration.Tests/Fixtures/Halcyon.sample.ini")]
        [TestCase("tests/Halcyon.Configuration.Tests/Fixtures/aperture.sample.ini")]
        public void TheShippedSamplesConvertEquivalently(string path)
        {
            string toml = AssertEquivalent(File.ReadAllText(Path.Combine(RepositoryRoot(), path)), path);
            Assert.That(toml, Does.Not.Contain(";") .Or.Contain("#"), "comments are # now");
        }

        [Test]
        public void TheSampleKeepsEveryLineExceptItsRewrittenOnes()
        {
            string ini = File.ReadAllText(Path.Combine(RepositoryRoot(), "tests/Halcyon.Configuration.Tests/Fixtures/Halcyon.sample.ini"));
            string[] before = ini.Split('\n');
            string[] after = ConfigConverter.ConvertIni(ini, "sample").Toml.Split('\n');

            Assert.That(after.Length, Is.EqualTo(before.Length), "line by line: no line is added or lost");
            for (int i = 0; i < before.Length; i++)
            {
                string trimmed = before[i].TrimStart();
                if (trimmed.Length == 0 || trimmed[0] == ';')
                    Assert.That(after[i].TrimStart().Length == 0 || after[i].TrimStart()[0] == '#', "line " + (i + 1) + " is a comment or blank");
                if (trimmed.Length > 0 && trimmed[0] == ';')
                    Assert.That(after[i], Is.EqualTo(before[i].Replace(";", "#").Substring(0, before[i].IndexOf(';') + 1) + before[i].Substring(before[i].IndexOf(';') + 1)));
            }
        }

        /// <summary>Settings that choose a DLL, or switch off Aperture, and select nothing now (<see cref="ObsoleteSettings"/>); the samples do not carry them. The three [Groups] store settings are shown commented, with their defaults, so that groups work with none of them set.</summary>
        private static readonly HashSet<string> RemovedFromTheSamples = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Inventory.inventory_plugin", "StandAlone.userDatabase_plugin", "Startup.use_aperture_server",
            "Groups.Provider", "Groups.NativeProviderDBType", "Groups.NativeProviderConnString",
            "Network.default_location_x", "Network.default_location_y", "Startup.storage_plugin",
            // The region's HTTPS listener is removed (ADR 0030): the keys are gone from the shipped sample; [Network] public_url replaces them.
            "Network.http_listener_ssl", "Network.http_listener_cn", "Network.http_listener_sslport", "Network.http_listener_ssl_cert",
            // The grid key has no default: the sample does not set the four keys (they are
            // commented out with how to make one), and a region with no grid_send_key or grid_recv_key does not start.
            "Network.grid_send_key", "Network.grid_recv_key", "Network.user_send_key", "Network.user_recv_key",
            // Settings no code reads, removed from the sample before the 10.0 freeze (the dead-code sweep): the land tool address (the economy has no land tool).
            "Economy.LandServer",
        };

        /// <summary>
        /// Examples the ini sample set live and the shipped sample shows commented out, so that the sample used as a master file (the Compose grid's) gives the
        /// documented defaults and sets no address, token or connection string of its own. The values are still the ini sample's, in the comments.
        /// </summary>
        private static readonly HashSet<string> ExamplesCommentedOutOfTheSamples = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Startup.storage_connection_string", "Startup.core_connection_string", "Startup.rdb_connection_template", "Startup.aperture_server_caps_token",
            "Network.hostname", "Network.grid_server_url", "Network.user_server_url", "Network.messaging_server_url", "Network.asset_server_url", "Network.shard",
            "Wind.wind_update_rate", "Trees.tree_density",
            "GridInfo.login", "GridInfo.gridname", "GridInfo.gridnick",
            "Profile.ProfileConnString",
            "SimulatorFeatures.MapImageServerURI", "SimulatorFeatures.SearchServerURI",
            "GuestModule.GuestRegionName",
        };

        /// <summary>
        /// Standalone mode is removed (ADR 0040): the sample's <c>[StandAlone]</c> section and its <c>[Modules]</c> section (which only chose the
        /// standalone user connector) are gone, and the library's three keys moved from <c>[StandAlone]</c> to <c>[Library]</c> with their values. The
        /// frozen ini sample is not edited.
        /// </summary>
        private static readonly HashSet<string> SectionsRemovedFromTheHalcyonSample = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "StandAlone", "Modules",
            // The world map module's file export (no code reads these keys any more; removed with the dead-code sweep before the 10.0 freeze).
            "WorldMap",
        };

        private static readonly string[] LibraryKeysMovedToTheLibrarySection = { "LibraryName", "LibrariesXMLFile", "AssetSetsXMLFile" };

        /// <summary>Settings the shipped samples set that the ini samples never had: the packaged grid's offline message service address (ADR 0033 point 6), and the switch of chat across region borders.</summary>
        private static readonly HashSet<string> AddedToTheSamples = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Messaging.OfflineMessageService",
            "Chat.relay_across_borders",
        };

        [Test]
        public void TheShippedTomlSamplesKeepEverySettingOfTheIniSamples()
        {
            // The hand-polished samples may be reorganised, but no setting may be lost or changed on the way.
            foreach (string name in new[] { "Halcyon", "aperture" })
            {
                ConfigSource ini = LegacyIniConfigSource.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "tests/Halcyon.Configuration.Tests/Fixtures", name + ".sample.ini")), name);
                ConfigSource toml = new TomlConfigSource(Path.Combine(RepositoryRoot(), "bin", name + ".sample.toml"));

                int removedSections = 0;
                foreach (IConfig section in ini.Configs)
                {
                    if (name == "Halcyon" && SectionsRemovedFromTheHalcyonSample.Contains(section.Name))
                    {
                        removedSections++;
                        Assert.That(toml.Configs[section.Name], Is.Null, name + ": section [" + section.Name + "] is removed with standalone mode");
                        if (section.Name == "StandAlone")
                        {
                            foreach (string key in LibraryKeysMovedToTheLibrarySection)
                                Assert.That(toml.Configs["Library"].GetString(key), Is.EqualTo(section.GetString(key)), name + ": [Library] " + key + " moved with its value");
                        }
                        continue;
                    }

                    IConfig other = toml.Configs[section.Name];
                    Assert.That(other, Is.Not.Null, name + ": section [" + section.Name + "]");
                    string[] expected = section.GetKeys().Where(k => !RemovedFromTheSamples.Contains(section.Name + "." + k) && !ExamplesCommentedOutOfTheSamples.Contains(section.Name + "." + k)).ToArray();
                    Assert.That(other.GetKeys().Where(k => !AddedToTheSamples.Contains(section.Name + "." + k)), Is.EqualTo(expected), name + ": keys of [" + section.Name + "]");
                    foreach (string key in expected)
                    {
                        // The one deliberate edit: "yes" became true, which every boolean getter reads the same way.
                        string was = section.GetString(key);
                        string now = other.GetString(key);
                        if (was.Equals("yes", StringComparison.OrdinalIgnoreCase) && now == "true")
                            continue;
                        // The grid's name: there is no standalone grid any more (ADR 0040).
                        if (section.Name + "." + key == "GridInfo.gridname" && was == "Standalone Halcyon Grid" && now == "Halcyon Grid")
                            continue;
                        Assert.That(now, Is.EqualTo(was), name + ": [" + section.Name + "] " + key);
                    }
                }
                int addedSections = name == "Halcyon" ? 1 : 0;   // [Library]
                Assert.That(toml.Configs.Count, Is.EqualTo(ini.Configs.Count - removedSections + addedSections), name + ": no section added but [Library], none lost but the standalone ones");
                if (name == "Halcyon")
                    Assert.That(toml.Configs["Library"].GetKeys(), Is.EqualTo(LibraryKeysMovedToTheLibrarySection), name + ": the keys of [Library]");
            }
        }

        #region The corpus

        [TestCase("[S]\nk = \"a;b\"\n", "[S]\nk = \"a;b\"\n", TestName = "quoted value with ; inside")]
        [TestCase("[S]\nk = v ; trailing\n", "[S]\nk = \"v\" # trailing\n", TestName = "trailing comment")]
        [TestCase("[S]\nk = \"v\" ; trailing\n", "[S]\nk = \"v\" # trailing\n", TestName = "trailing comment after a quoted value")]
        [TestCase("[S]\nk =\n", "[S]\nk =\"\"\n", TestName = "key with no value")]
        [TestCase("[Empty]\n[Next]\n", "[Empty]\n[Next]\n", TestName = "empty section")]
        [TestCase("[S]\n;commented = 1\n    ; indented = 2\n", "[S]\n#commented = 1\n    # indented = 2\n", TestName = "commented-out settings")]
        [TestCase("[S]\nk = 0123\n", "[S]\nk = \"0123\"\n", TestName = "leading zero stays text")]
        [TestCase("[S]\nk = 1.50\n", "[S]\nk = \"1.50\"\n", TestName = "1.50 stays text")]
        [TestCase("[S]\nk = 1.5\nj = 1000.0\n", "[S]\nk = 1.5\nj = 1000.0\n", TestName = "a float whose text round-trips is a float")]
        [TestCase("[S]\na = yes\nb = True\nc = true\nd = false\n", "[S]\na = \"yes\"\nb = \"True\"\nc = true\nd = false\n", TestName = "yes and True stay text, true and false are booleans")]
        [TestCase("[S]\na = -5\nb = 0\nc = +5\nd = -0\n", "[S]\na = -5\nb = 0\nc = \"+5\"\nd = \"-0\"\n", TestName = "negative numbers")]
        [TestCase("[S]\nk = ünï ; ça\n", "[S]\nk = \"ünï\" # ça\n", TestName = "unicode")]
        [TestCase("[A B]\nk = 1\n[C.D]\nm = 2\n", "[\"A B\"]\nk = 1\n[\"C.D\"]\nm = 2\n", TestName = "section names with spaces and dots")]
        [TestCase("[S]\nmy key = 1\nk.x = 2\n", "[S]\n\"my key\" = 1\n\"k.x\" = 2\n", TestName = "key names that need quoting")]
        [TestCase("[S]\nk = a\\b \"c\"\n", "[S]\nk = \"a\\\\b\" # (ignored by the old reader: \"c\")\n", TestName = "a quote ends an unquoted value")]
        [TestCase("[S]\r\nk = 1\r\n; c\r\n", "[S]\r\nk = 1\r\n# c\r\n", TestName = "Windows line endings kept")]
        [TestCase("[S]\r\nk = 1\n; c\r\n", "[S]\r\nk = 1\n# c\r\n", TestName = "mixed line endings kept line by line")]
        [TestCase("[S]\nk = 1", "[S]\nk = 1", TestName = "no final newline")]
        public void CorpusCaseConvertsAsExpected(string ini, string expected)
        {
            Assert.That(AssertEquivalent(ini), Is.EqualTo(expected));
        }

        [Test]
        public void ADuplicateKeyKeepsTheFirstAndIsReported()
        {
            string ini = "[S]\nk = first\nk = second\nK = third\n";
            ConversionResult result = ConfigConverter.ConvertIni(ini, "d.ini");

            Assert.That(result.Toml, Is.EqualTo("[S]\nk = \"first\"\n# (not converted: repeats line 2; the old reader keeps the first value) k = second\n# (not converted: repeats line 2; the old reader keeps the first value) K = third\n"));
            Assert.That(result.Notes, Has.Some.Contain("line 3").And.Contain("keeps the first"));
            Assert.That(AssertEquivalent(ini), Is.EqualTo(result.Toml));
        }

        [Test]
        public void ARepeatedSectionKeepsOnlyTheLastAndIsReported()
        {
            string ini = "[T]\na = 1\n[S]\nx = 1\n[T]\nb = 2\n";
            string toml = AssertEquivalent(ini);

            Assert.That(toml, Does.StartWith("# (not converted: section repeated at line 5"));
            Assert.That(ConfigConverter.ConvertIni(ini, "d.ini").Notes, Has.Some.Contain("line 1").And.Contain("repeated at line 5"));
        }

        /// <summary>
        /// The converter carries names across unchanged and does not translate them (ADR 0039: no alias), so it says at conversion time which
        /// of them the simulator now ignores or renamed, instead of leaving the operator to find the start-up warning.
        /// </summary>
        [TestCase("[\"InWorldz.Phlox\"]\nAllowGodFunctions = false\n", "line 1", "[Phlox]")]
        [TestCase("[InWorldz.Thoosa]\nenable_serialization_engine = true\n", "line 1", "[Thoosa]")]
        [TestCase("[InWorldz.PhysxPhysics]\ngravity = -9.8\n", "line 1", "[Jolt]")]
        [TestCase("[Startup]\nstorage_plugin = \"x\"\n", "line 2", "the region always stores in MySQL")]
        [TestCase("[Modules]\nSetup_InWorldzPhloxEngine = disabled\n", "line 2", "Setup_PhloxEngine")]
        [TestCase("[Startup]\ndatabase_provider = x\n", "line 2", "removed")]
        [TestCase("[SMTP]\ninternal_object_host = lsl.example\n", "line 2", "nothing reads")]
        public void AnOldNameThatIsCarriedAcrossIsReportedWithWhatItBecame(string ini, string line, string what)
        {
            ConversionResult result = ConfigConverter.ConvertIni(ini, "Halcyon.ini");

            Assert.That(result.Notes, Has.Some.Contain(line).And.Contain("ADR 0039").And.Contain(what), string.Join("\n", result.Notes));
            Assert.That(result.Toml, Does.Contain(ini.Split('\n')[1].Split('=')[0].Trim()), "the name is carried across, not translated");
        }

        [Test]
        public void NothingIsSaidAboutNamesThatAreNotOld()
        {
            Assert.That(ConfigConverter.ConvertIni("[Phlox]\na = 1\n[Startup]\nphysical_prim = true\n", "Halcyon.ini").Notes, Is.Empty);
        }

        /// <summary>
        /// The HTTPS listener's settings are removed (ADR 0030 point 5: the spike showed they cannot work on Linux and fail silently). The converter does not carry them
        /// across: each is commented out with the reason, and a note names <c>public_url</c> and a proxy as the replacement.
        /// </summary>
        [TestCase("http_listener_ssl", "false")]
        [TestCase("http_listener_ssl", "true")]
        [TestCase("http_listener_sslport", "9001")]
        [TestCase("http_listener_cn", "localhost")]
        [TestCase("http_listener_ssl_cert", "")]
        [TestCase("http_listener_ssl_passwd", "secret")]
        [TestCase("https_ssl_protocol", "Tls12")]
        public void ARemovedHttpsListenerKeyIsCommentedOutAndNotConverted(string key, string value)
        {
            string ini = "[Network]\nhttp_listener_port = 9000\n" + key + " = " + value + "\n";

            ConversionResult result = ConfigConverter.ConvertIni(ini, "Halcyon.ini");

            Assert.That(result.Errors, Is.Empty, string.Join("\n", result.Errors));
            ConfigSource converted = TomlConfigSource.Parse(result.Toml, "converted");
            Assert.That(converted.Configs["Network"].Contains(key), Is.False, "the removed key is not in the output");
            Assert.That(converted.Configs["Network"].GetInt("http_listener_port"), Is.EqualTo(9000), "its neighbours are untouched");
            Assert.That(result.Toml, Does.Contain("# (not converted: ").And.Contain("ADR 0030"), "commented out, with the reason");
            Assert.That(result.Notes, Has.Some.Contain("line 3").And.Contain(key).And.Contain("public_url"), string.Join("\n", result.Notes));
            Assert.That(result.Dropped, Is.EqualTo(new[] { "Network." + key }));
            if (value == "secret")
                Assert.That(result.Notes.Any(n => n.Contains("secret")), Is.False, "a password in an obsolete line is not repeated in a note");
        }

        /// <summary>
        /// A removed key that is also skipped for another reason (a repeated key, or a section repeated later) must still never put its value in the
        /// output: the value may be a password.
        /// </summary>
        [TestCase("[Network]\nhttp_listener_ssl_passwd = hunter2\nhttp_listener_ssl_passwd = hunter3\nhttp_listener_port = 9000\n")]
        [TestCase("[Network]\nhttp_listener_ssl_passwd = hunter2\n[Other]\na = 1\n[Network]\nhttp_listener_port = 9000\nhttp_listener_ssl_passwd = hunter3\n")]
        [TestCase("[Network]\nhttp_listener_ssl_passwd = hunter2\nhttp_listener_port = 9000\n[Network]\nhttp_listener_port = 9000\n")]
        public void ARemovedKeyThatIsAlsoRepeatedNeverLeaksItsValue(string ini)
        {
            ConversionResult result = ConfigConverter.ConvertIni(ini, "Halcyon.ini");

            Assert.That(result.Errors, Is.Empty, string.Join("\n", result.Errors));
            Assert.That(result.Toml, Does.Not.Contain("hunter"), "no value of a removed key in the output");
            Assert.That(string.Join("\n", result.Notes), Does.Not.Contain("hunter"), "nor in a note");
            ConfigSource converted = TomlConfigSource.Parse(result.Toml, "converted");
            Assert.That(converted.Configs["Network"].Contains("http_listener_ssl_passwd"), Is.False);
            Assert.That(result.Dropped, Is.EqualTo(new[] { "Network.http_listener_ssl_passwd" }), "named once");
        }

        [Test]
        public void ARepeatedRemovedKeyKeepsTheMoreInformativeSkipText()
        {
            ConversionResult result = ConfigConverter.ConvertIni("[Network]\nhttp_listener_ssl = true\nhttp_listener_ssl = false\n", "Halcyon.ini");

            Assert.That(result.Notes, Has.Some.Contain("line 3").And.Contain("repeats line 2").And.Contain("removed"), string.Join("\n", result.Notes));
        }

        [Test]
        public void TheSameNameInAnotherSectionIsAnOrdinaryKey()
        {
            string toml = AssertEquivalent("[Other]\nhttp_listener_ssl = true\n");

            Assert.That(toml, Does.Contain("http_listener_ssl = true"));
        }

        [Test]
        public void TheFrozenIniSampleConvertsWithNoHttpsListenerKeyLeft()
        {
            string ini = File.ReadAllText(Path.Combine(RepositoryRoot(), "tests/Halcyon.Configuration.Tests/Fixtures/Halcyon.sample.ini"));

            ConversionResult result = ConfigConverter.ConvertIni(ini, "Halcyon.sample.ini");

            ConfigSource converted = TomlConfigSource.Parse(result.Toml, "converted");
            foreach (string key in new[] { "http_listener_ssl", "http_listener_sslport", "http_listener_cn", "http_listener_ssl_cert" })
                Assert.That(converted.Configs["Network"].Contains(key), Is.False, key);
            Assert.That(result.Dropped, Is.EquivalentTo(new[] { "Network.http_listener_ssl", "Network.http_listener_sslport", "Network.http_listener_cn", "Network.http_listener_ssl_cert" }));
        }

        [Test]
        public void AKeyBeforeTheFirstSectionIsCommentedOut()
        {
            string toml = AssertEquivalent("stray = 1\n[S]\nk = 1\n");

            Assert.That(toml, Does.StartWith("# (not converted: a key before the first [section]"));
        }

        [Test]
        public void ABomIsKeptByTheCommand()
        {
            string dir = Path.Combine(Path.GetTempPath(), "halcyon-convert-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "bom.ini");
                File.WriteAllBytes(path, new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("[S]\r\nk = \"é\" ; c\r\n")).ToArray());

                StringWriter output = new StringWriter();
                Assert.That(ConfigConvertCommand.Run(new[] { "--convert-config", path }, output), Is.EqualTo(0), output.ToString());

                byte[] bytes = File.ReadAllBytes(Path.Combine(dir, "bom.toml"));
                Assert.That(bytes.Take(3).ToArray(), Is.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }), "the BOM is kept");
                Assert.That(Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), Is.EqualTo("[S]\r\nk = \"é\" # c\r\n"));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public void AnInvalidFileIsAnErrorAndNothingIsWritten()
        {
            ConversionResult missingEquals = ConfigConverter.ConvertIni("[S]\nnovalue\n", "bad.ini");
            Assert.That(missingEquals.Success, Is.False);
            Assert.That(missingEquals.Errors[0], Does.Contain("line 2").And.Contain("assignment"));

            ConversionResult hashComment = ConfigConverter.ConvertIni("[S]\n# not a comment in the old format\n", "bad.ini");
            Assert.That(hashComment.Success, Is.False, "the old reader rejected it too");
        }

        #endregion

        #region The website toolkit's Region.ini (ADR 0018)

        [Test]
        public void TheWebsiteToolkitsTemplateConvertsWithItsPlaceholdersAsText()
        {
            string template = "[Startup]\n    region_info_source = \"webserver\"\n    regionload_webserver_url = \"%WebsiteURL%/Regxml.aspx?Port=[Port]\"\n" +
                "[Network]\n    http_listener_port = [Port]      ; Set to region port\n    internal_ip = %RegIntIP%\n";

            string toml = AssertEquivalent(template);
            ConfigSource converted = TomlConfigSource.Parse(toml, "template");

            Assert.That(converted.Configs["Network"].GetString("http_listener_port"), Is.EqualTo("[Port]"));
            Assert.That(converted.Configs["Network"].GetString("internal_ip"), Is.EqualTo("%RegIntIP%"));
            Assert.That(toml, Does.Contain("http_listener_port = \"[Port]\"      # Set to region port"));
        }

        [Test]
        public void AfterTheScriptSubstitutesThePortTheTypedGettersStillReadIt()
        {
            // The toolkit's script replaces [Port] in the converted file, between the quotes: http_listener_port = "9500".
            ConfigSource substituted = TomlConfigSource.Parse("[Network]\nhttp_listener_port = \"9500\"\n", "after");

            Assert.That(substituted.Configs["Network"].GetInt("http_listener_port"), Is.EqualTo(9500));
            Assert.That((uint)substituted.Configs["Network"].GetInt("http_listener_port", 9000), Is.EqualTo(9500u));
        }

        #endregion

        #region The other file kinds

        [Test]
        public void MySqlConnectionIniGetsAMySqlSection()
        {
            ConversionResult result = ConfigConverter.ConvertMySqlConnection("; the database\nhostname = localhost\ndatabase=db\npassword = p;w\nport = 3306\n", "mysql_connection.ini");

            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.Toml, Is.EqualTo("[MySql]\n# the database\nhostname = \"localhost\"\ndatabase = \"db\"\npassword = \"p;w\"\nport = 3306\n"));
            ConfigSource back = TomlConfigSource.Parse(result.Toml, "x");
            Assert.That(back.Configs["MySql"].GetString("port"), Is.EqualTo("3306"));
        }

        [Test]
        public void ARegionXmlFileGetsARegionSection()
        {
            string xml = "<Root>\n  <!-- c -->\n  <Config sim_UUID=\"11111111-2222-3333-4444-555555555555\" sim_name=\"My Region\" sim_location_x=\"1000\" " +
                "internal_ip_port=\"9500\" allow_alternate_ports=\"false\" outside_ip=\"\" />\n</Root>";

            ConversionResult result = ConfigConverter.ConvertRegionXml(xml, "Regions/default.xml");

            Assert.That(result.Errors, Is.Empty, string.Join("\n", result.Errors));
            ConfigSource back = TomlConfigSource.Parse(result.Toml, "x");
            Assert.That(back.Configs["Region"].GetString("sim_name"), Is.EqualTo("My Region"));
            Assert.That(back.Configs["Region"].GetInt("sim_location_x"), Is.EqualTo(1000));
            Assert.That(back.Configs["Region"].GetString("outside_ip"), Is.EqualTo(""));
            Assert.That(result.Notes, Has.Some.Contain("comments"));
        }

        [Test]
        public void AGridServerXmlFileIsNotConverted()
        {
            ConversionResult result = ConfigConverter.ConvertRegionXml("<Nini><Section Name=\"x\"/></Nini>", "UserServer_Config.xml");

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors[0], Does.Contain("grid servers"));
        }

        #endregion

        #region The command

        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "halcyon-convert-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_dir, true);
        }

        [Test]
        public void TheCommandWritesBesideTheInputAndNeverEditsOrOverwrites()
        {
            string ini = Path.Combine(_dir, "Halcyon.ini");
            string toml = Path.Combine(_dir, "Halcyon.toml");
            File.WriteAllText(ini, "[Startup]\ngridmode = true ; g\n");

            StringWriter output = new StringWriter();
            Assert.That(ConfigConvertCommand.Run(new[] { "--convert-config", ini }, output), Is.EqualTo(0), output.ToString());

            Assert.That(File.ReadAllText(ini), Is.EqualTo("[Startup]\ngridmode = true ; g\n"), "the input is not edited");
            Assert.That(File.ReadAllText(toml), Is.EqualTo("[Startup]\ngridmode = true # g\n"));
            Assert.That(output.ToString(), Does.Contain("1 sections, 1 keys (0 strings, 0 integers, 0 floats, 1 booleans)"));

            File.WriteAllText(toml, "mine");
            output = new StringWriter();
            Assert.That(ConfigConvertCommand.Run(new[] { "--convert-config", ini }, output), Is.EqualTo(1));
            Assert.That(File.ReadAllText(toml), Is.EqualTo("mine"), "an existing output is never overwritten");
            Assert.That(output.ToString(), Does.Contain("already exists"));
        }

        [Test]
        public void TheCommandReportsEachFileAndFailsIfAnyFails()
        {
            string good = Path.Combine(_dir, "good.ini");
            string bad = Path.Combine(_dir, "bad.ini");
            File.WriteAllText(good, "[S]\nk = 1\n");
            File.WriteAllText(bad, "[S]\nnovalue\n");

            StringWriter output = new StringWriter();
            Assert.That(ConfigConvertCommand.Run(new[] { "--convert-config", bad, good }, output), Is.EqualTo(1));

            Assert.That(File.Exists(Path.Combine(_dir, "good.toml")), Is.True, "the good file is converted anyway");
            Assert.That(File.Exists(Path.Combine(_dir, "bad.toml")), Is.False);
            Assert.That(output.ToString(), Does.Contain("NOT converted").And.Contain("1 file(s) were not converted"));
        }

        [Test]
        public void TheSwitchIsRecognisedFirstOnTheCommandLine()
        {
            Assert.That(ConfigConvertCommand.IsRequested(new[] { "--convert-config", "x.ini" }), Is.True);
            Assert.That(ConfigConvertCommand.IsRequested(new[] { "-convert-config", "x.ini" }), Is.True);
            Assert.That(ConfigConvertCommand.IsRequested(new[] { "-background=true" }), Is.False);
            Assert.That(ConfigConvertCommand.IsRequested(new string[0]), Is.False);
        }

        #endregion
    }
}
