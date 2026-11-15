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
using System.Linq;
using log4net;
using log4net.Appender;
using log4net.Config;
using log4net.Core;
using NUnit.Framework;
using OpenSim;
using OpenSim.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// Jolt is the only physics engine and Meshmerizer the only mesher (ADR physics/0003). A
    /// configuration file or launch line that still chooses one must keep working, with one
    /// warning that the choice does nothing.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class RetiredPhysicsSettingsTests
    {
        private string _directory;
        private string _previousDirectory;
        private MemoryAppender _log;

        [SetUp]
        public void SetUp()
        {
            _previousDirectory = Environment.CurrentDirectory;
            _directory = Path.Combine(Path.GetTempPath(), "halcyon-physics-settings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            Environment.CurrentDirectory = _directory;

            _log = new MemoryAppender();
            BasicConfigurator.Configure(LogManager.GetRepository(typeof(ConfigurationLoader).Assembly), _log);
        }

        [TearDown]
        public void TearDown()
        {
            LogManager.GetRepository(typeof(ConfigurationLoader).Assembly).ResetConfiguration();
            Environment.CurrentDirectory = _previousDirectory;
            Directory.Delete(_directory, true);
        }

        private string[] Warnings(string about)
        {
            return _log.GetEvents()
                .Where(e => e.Level >= Level.Warn && e.RenderedMessage.Contains(about))
                .Select(e => e.RenderedMessage)
                .ToArray();
        }

        private static void Load(string regionIni, params string[] extraArgs)
        {
            File.WriteAllText("Region.ini", regionIni);
            string[] args = new[] { "--inifile=Region.ini" }.Concat(extraArgs).ToArray();
            new ConfigurationLoader().LoadConfigSettings(Application.CreateArgumentSource(args), out ConfigSettings _, out NetworkServersInfo _);
        }

        [TestCase("basicphysics")]
        [TestCase("InWorldz.PhysxPhysics")]
        [TestCase("jolt")]
        public void APhysicsSettingInTheFileIsIgnoredWithOneWarning(string engine)
        {
            Load("[Startup]\n    physics = " + engine + "\n");

            string[] warnings = Warnings("Jolt is the only physics engine");
            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain(engine));
        }

        [Test]
        public void ThePhysicsSwitchIsIgnoredWithOneWarning()
        {
            Load("[Startup]\n", "-physics=basicphysics");

            Assert.That(Warnings("Jolt is the only physics engine"), Has.Length.EqualTo(1));
        }

        [Test]
        public void AMeshingSettingIsIgnoredWithOneWarning()
        {
            Load("[Startup]\n    meshing = ZeroMesher\n");

            Assert.That(Warnings("Meshmerizer is the only mesher"), Has.Length.EqualTo(1));
        }

        [Test]
        public void NothingIsSaidWhenNeitherIsSet()
        {
            Load("[Startup]\n");

            Assert.That(Warnings("is ignored"), Is.Empty, "the built-in defaults must not set physics or meshing");
        }
    }
}
