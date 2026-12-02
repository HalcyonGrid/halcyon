using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.Configuration.Tests
{
    /// <summary>
    /// The layer order of ADR 0016 decision 4, built from <c>Merge</c>: defaults, then the master file, then the
    /// drop-in directory, then the main file, then the environment, then the command line; a higher layer wins
    /// key by key. (The loader that reads the files is stage 2.)
    /// </summary>
    [TestFixture]
    public class MergeAndLayeringTests
    {
        private static IConfigSource Toml(string text)
        {
            return TomlConfigSource.Parse(text, "layer.toml");
        }

        [Test]
        public void EachLayerOverridesTheOnesBelowItKeyByKey()
        {
            ConfigSource effective = new ConfigSource();
            effective.Merge(Toml("[Startup]\ngridmode = false\nport = 9000\nname = \"defaults\"\nonly_default = 1\n"));
            effective.Merge(Toml("[Startup]\nname = \"master\"\nport = 9001\n"));
            effective.Merge(Toml("[Startup]\nname = \"dropin\"\n[Extra]\nx = 1\n"));
            effective.Merge(Toml("[Startup]\nport = 9002\n"));

            Hashtable env = new Hashtable { { "HALCYON__STARTUP__PORT", "9003" }, { "HALCYON__STARTUP__ENV_ONLY", "yes" } };
            effective.Merge(new EnvironmentConfigSource(env));

            ArgvConfigSource args = new ArgvConfigSource(new[] { "--gridmode=true" });
            args.AddSwitch("Startup", "gridmode");
            effective.Merge(args);

            IConfig startup = effective.Configs["Startup"];
            Assert.That(startup.GetBoolean("gridmode"), Is.True, "command line");
            Assert.That(startup.GetInt("port"), Is.EqualTo(9003), "environment beats the main file");
            Assert.That(startup.GetString("name"), Is.EqualTo("dropin"));
            Assert.That(startup.GetInt("only_default"), Is.EqualTo(1));
            Assert.That(startup.GetString("env_only"), Is.EqualTo("yes"));
            Assert.That(effective.Configs["Extra"].GetInt("x"), Is.EqualTo(1));
        }

        [Test]
        public void MergeCopiesSoLaterChangesToTheSourceDoNotShow()
        {
            ConfigSource effective = new ConfigSource();
            IConfigSource layer = Toml("[Only]\nk = 1\n");
            effective.Merge(layer);
            layer.Configs["Only"].Set("k", 2);
            Assert.That(effective.Configs["Only"].GetInt("k"), Is.EqualTo(1));
        }

        [Test]
        public void MergingTwiceIsHarmless()
        {
            ConfigSource effective = new ConfigSource();
            IConfigSource layer = Toml("[A]\nk = 1\n[B]\nj = 2\n");
            effective.Merge(layer);
            effective.Merge(layer);
            Assert.That(effective.Configs.Select(c => c.Name), Is.EqualTo(new[] { "A", "B" }));
        }

        [Test]
        public void MergingASourceIntoItselfDoesNothing()
        {
            ConfigSource source = new ConfigSource();
            source.AddConfig("A").Set("k", 1);
            source.Merge(source);
            Assert.That(source.Configs["A"].GetInt("k"), Is.EqualTo(1));
        }

        [Test]
        public void SectionsMergeWithoutRegardToCaseAndKeepTheFirstSpelling()
        {
            ConfigSource effective = new ConfigSource();
            effective.Merge(Toml("[Startup]\nGridMode = false\n"));
            effective.Merge(Toml("[STARTUP]\ngridmode = true\n"));
            Assert.That(effective.Configs.Count, Is.EqualTo(1));
            Assert.That(effective.Configs["startup"].Name, Is.EqualTo("Startup"));
            Assert.That(effective.Configs["startup"].GetKeys(), Is.EqualTo(new[] { "GridMode" }));
            Assert.That(effective.Configs["startup"].GetBoolean("GridMode"), Is.True);
        }

        [Test]
        public void BooleanAliasesOfAMergedSourceApplyToTheWholeResult()
        {
            ConfigSource effective = new ConfigSource();
            effective.Merge(Toml("[S]\nflag = \"yes\"\n"));

            ArgvConfigSource args = new ArgvConfigSource(new string[0]);
            args.Alias.AddAlias("Yes", true);
            effective.Merge(args);

            Assert.That(effective.Configs["S"].GetBoolean("flag"), Is.True);
        }

        [Test]
        public void ALegacyIniLayerAndATomlLayerMergeAlike()
        {
            ConfigSource effective = new ConfigSource();
            effective.Merge(LegacyIniConfigSource.Parse("[Startup]\nport = 9000\nname = old\n", "Halcyon.ini"));
            effective.Merge(Toml("[Startup]\nport = 9001\n"));
            Assert.That(effective.Configs["Startup"].GetInt("port"), Is.EqualTo(9001));
            Assert.That(effective.Configs["Startup"].GetString("name"), Is.EqualTo("old"));
        }
    }
}
