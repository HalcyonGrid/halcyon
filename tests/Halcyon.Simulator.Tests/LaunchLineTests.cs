/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.IO;
using NUnit.Framework;
using Nini.Config;
using OpenSim;
using OpenSim.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// The launch line the website toolkit's setup guide gives every region is
    ///     Halcyon.bat --inimaster=..\Halcyon.ini --inifile=Region.ini
    /// started in the region's own folder (C:\Grid\9500): a shared master file, then a per-region file
    /// that overrides it. These tests pin that: every spelling of the two switches, master read first,
    /// the region file winning. A canary, not a guard (ADR 0018): a deliberate change to the switches
    /// or the layering edits these tests, docs/upgrading.md and the release notes together.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class LaunchLineTests
    {
        private string _root;
        private string _regionDir;
        private string _previousDirectory;

        private const string MasterIni =
            "[Startup]\n" +
            "    region_info_source = \"filesystem\"\n" +
            "    from_master = \"yes\"\n" +
            "    shared = \"master\"\n" +
            "\n" +
            "[Network]\n" +
            "    http_listener_port = 9000\n";

        // The shape of the setup guide's Region.ini template with its placeholders replaced.
        private const string RegionIni =
            "[Startup]\n" +
            "    ; Determine where to load the region information from.\n" +
            "    region_info_source = \"webserver\"\n" +
            "    regionload_webserver_url = \"http://www.example.org/Regxml.aspx?Port=9500\"\n" +
            "    shared = \"region\"\n" +
            "\n" +
            "[Network]\n" +
            "    http_listener_port = 9500      ; Set to region port\n";

        [SetUp]
        public void SetUp()
        {
            _previousDirectory = Environment.CurrentDirectory;
            _root = Path.Combine(Path.GetTempPath(), "halcyon-launch-" + Guid.NewGuid().ToString("N"));
            _regionDir = Path.Combine(_root, "9500");
            Directory.CreateDirectory(_regionDir);

            File.WriteAllText(Path.Combine(_root, "Halcyon.ini"), MasterIni);
            File.WriteAllText(Path.Combine(_regionDir, "Region.ini"), RegionIni);

            // "Start in: C:\Grid\9500"
            Environment.CurrentDirectory = _regionDir;
        }

        [TearDown]
        public void TearDown()
        {
            Environment.CurrentDirectory = _previousDirectory;
            Directory.Delete(_root, true);
        }

        /// <summary>The switches Application.Main registers, then the real ConfigurationLoader.</summary>
        private static OpenSimConfigSource Load(string[] args, out ConfigSettings settings, out NetworkServersInfo network)
        {
            var configSource = new ArgvConfigSource(args);
            configSource.AddSwitch("Startup", "inifile");
            configSource.AddSwitch("Startup", "inimaster");
            configSource.AddSwitch("Startup", "inidirectory");
            configSource.AddConfig("StandAlone");
            configSource.AddConfig("Network");

            return new ConfigurationLoader().LoadConfigSettings(configSource, out settings, out network);
        }

        private static string[] Split(string commandLine)
        {
            return commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        }

        private static readonly string[] s_launchLines =
        {
            "--inimaster=../Halcyon.ini --inifile=Region.ini",
            "-inimaster=../Halcyon.ini -inifile=Region.ini",
            "--inimaster ../Halcyon.ini --inifile Region.ini",
            "-inimaster ../Halcyon.ini -inifile Region.ini",
            "--inimaster=../Halcyon.ini -inifile Region.ini",
            "-inimaster ../Halcyon.ini --inifile=Region.ini",
        };

        [TestCaseSource(nameof(s_launchLines))]
        public void MasterIsReadFirstAndTheRegionFileOverridesIt(string launchLine)
        {
            OpenSimConfigSource config = Load(Split(launchLine), out ConfigSettings settings, out NetworkServersInfo network);

            IConfig startup = config.Source.Configs["Startup"];
            Assert.That(startup.GetString("from_master"), Is.EqualTo("yes"), "a key only the master has is kept");
            Assert.That(startup.GetString("shared"), Is.EqualTo("region"), "the region file wins over the master");
            Assert.That(startup.GetString("region_info_source"), Is.EqualTo("webserver"));
            Assert.That(startup.GetString("regionload_webserver_url"), Is.EqualTo("http://www.example.org/Regxml.aspx?Port=9500"));

            Assert.That(config.Source.Configs["Network"].GetInt("http_listener_port"), Is.EqualTo(9500), "a trailing ; comment is not part of the value");
            Assert.That(network.HttpListenerPort, Is.EqualTo(9500u), "and it reaches the simulator's network settings");
        }

        [Test]
        [Platform("Win")]
        public void TheWindowsBackslashFormOfTheSetupGuideWorks()
        {
            // Literally the setup guide's launch line. Only Windows reads a backslash as a separator;
            // on Linux an operator writes ../Halcyon.ini (the forms above).
            OpenSimConfigSource config = Load(new[] { "--inimaster=..\\Halcyon.ini", "--inifile=Region.ini" }, out _, out _);

            Assert.That(config.Source.Configs["Startup"].GetString("from_master"), Is.EqualTo("yes"));
            Assert.That(config.Source.Configs["Startup"].GetString("shared"), Is.EqualTo("region"));
        }

        [Test]
        public void ADefaultsKeyThatNeitherFileSetsIsKept()
        {
            OpenSimConfigSource config = Load(Split("--inimaster=../Halcyon.ini --inifile=Region.ini"), out _, out _);

            Assert.That(config.Source.Configs["Startup"].GetBoolean("EventQueue"), Is.True);
        }

        [Test]
        public void TheRegionFileAloneWorksWithoutAMaster()
        {
            OpenSimConfigSource config = Load(Split("--inifile Region.ini"), out _, out NetworkServersInfo network);

            IConfig startup = config.Source.Configs["Startup"];
            Assert.That(startup.GetString("shared"), Is.EqualTo("region"));
            Assert.That(startup.GetString("from_master", "absent"), Is.EqualTo("absent"));
            Assert.That(network.HttpListenerPort, Is.EqualTo(9500u));
        }

        [Test]
        public void AbsolutePathsWorkToo()
        {
            string master = Path.Combine(_root, "Halcyon.ini");
            string region = Path.Combine(_regionDir, "Region.ini");

            OpenSimConfigSource config = Load(new[] { "--inimaster=" + master, "--inifile=" + region }, out _, out _);

            Assert.That(config.Source.Configs["Startup"].GetString("from_master"), Is.EqualTo("yes"));
            Assert.That(config.Source.Configs["Startup"].GetString("shared"), Is.EqualTo("region"));
        }

        [Test]
        public void AFileOfTheSameNameInTheMasterFolderIsNotConfusedWithTheRegionFile()
        {
            // Region.ini is looked up in the folder the region starts in, not next to the master.
            File.WriteAllText(Path.Combine(_root, "Region.ini"), "[Startup]\n    shared = \"wrong one\"\n");

            OpenSimConfigSource config = Load(Split("--inimaster=../Halcyon.ini --inifile=Region.ini"), out _, out _);

            Assert.That(config.Source.Configs["Startup"].GetString("shared"), Is.EqualTo("region"));
        }

        [Test]
        public void TheTemplateWithItsPlaceholdersStillInPlaceLoadsAsText()
        {
            // Before the operator's script replaces them, [Port] and %Tags% must not break the reader.
            File.WriteAllText(Path.Combine(_regionDir, "Region.ini"),
                "[Startup]\n" +
                "    region_info_source = \"webserver\"\n" +
                "    regionload_webserver_url = \"%WebsiteURL%/Regxml.aspx?Port=[Port]\"\n" +
                "[Network]\n" +
                "    http_listener_port = 9500\n" +
                "    internal_ip = \"%RegIntIP%\"\n");

            OpenSimConfigSource config = Load(Split("--inimaster=../Halcyon.ini --inifile=Region.ini"), out _, out _);

            Assert.That(config.Source.Configs["Startup"].GetString("regionload_webserver_url"), Is.EqualTo("%WebsiteURL%/Regxml.aspx?Port=[Port]"));
            Assert.That(config.Source.Configs["Network"].GetString("internal_ip"), Is.EqualTo("%RegIntIP%"));
        }

        [Test]
        public void TheSwitchesAreStillRegisteredByTheApplication()
        {
            // Load() above registers the switches itself, because Application.Main cannot be called from a
            // test. This guards the real registration: removing or renaming one is a change the toolkit can see.
            string source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "InWorldz", "Halcyon", "Application.cs"));

            Assert.That(source, Does.Contain("AddSwitch(\"Startup\", \"inifile\")"));
            Assert.That(source, Does.Contain("AddSwitch(\"Startup\", \"inimaster\")"));
            Assert.That(source, Does.Contain("AddSwitch(\"Startup\", \"inidirectory\")"));
        }

        private static string FindRepositoryRoot()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;

            if (directory == null)
                throw new InvalidOperationException("Could not find Halcyon.slnx above " + AppContext.BaseDirectory);

            return directory.FullName;
        }
    }
}
