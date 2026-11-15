using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.Configuration.Tests
{
    [TestFixture]
    public class ConfigSectionTests
    {
        private static IConfig NewSection(params string[] keyValues)
        {
            IConfig section = new ConfigSource().AddConfig("S");
            for (int i = 0; i < keyValues.Length; i += 2)
                section.Set(keyValues[i], keyValues[i + 1]);
            return section;
        }

        [Test]
        public void KeysAreFoundWithoutRegardToCaseAndKeepTheirFirstSpelling()
        {
            IConfig s = NewSection("GridMode", "true");
            s.Set("GRIDMODE", "false");

            Assert.That(s.GetKeys(), Is.EqualTo(new[] { "GridMode" }));
            Assert.That(s.GetBoolean("gridmode"), Is.False);
            Assert.That(s.Contains("gRiDmOdE"), Is.True);
            s.Remove("GRIDMODE");
            Assert.That(s.GetKeys(), Is.Empty);
        }

        [Test]
        public void SectionsAreFoundWithoutRegardToCase()
        {
            ConfigSource source = new ConfigSource();
            source.AddConfig("Startup");
            Assert.That(source.Configs["STARTUP"], Is.Not.Null);
            Assert.Throws<ArgumentException>(() => source.AddConfig("startup"));
        }

        [Test]
        public void AMalformedValueWithADefaultWarnsAndReturnsTheDefault()
        {
            using (LogCapture log = new LogCapture(Level.Warn))
            {
                IConfig s = NewSection("maxplayers", "ten", "ratio", "x", "flag", "maybe", "big", "99999999999");

                Assert.That(s.GetInt("maxplayers", 40), Is.EqualTo(40));
                Assert.That(s.GetInt("big", 3), Is.EqualTo(3));
                Assert.That(s.GetFloat("ratio", 0.5f), Is.EqualTo(0.5f));
                Assert.That(s.GetBoolean("flag", true), Is.True);

                Assert.That(log.Messages.Count, Is.EqualTo(4));
                Assert.That(log.Messages[0], Does.Contain("[S]").And.Contain("maxplayers").And.Contain("\"ten\"").And.Contain("an integer").And.Contain("40"));
            }
        }

        [Test]
        public void AMalformedValueWithoutADefaultThrowsAndLogsNothing()
        {
            using (LogCapture log = new LogCapture(Level.Warn))
            {
                IConfig s = NewSection("maxplayers", "ten", "flag", "maybe");
                Assert.Throws<FormatException>(() => s.GetInt("maxplayers"));
                Assert.Throws<ArgumentException>(() => s.GetBoolean("flag"));
                Assert.That(log.Messages, Is.Empty);
            }
        }

        [TestCase("password")]
        [TestCase("storage_connection_string")]
        [TestCase("aperture_server_caps_token")]
        [TestCase("jwt_signing_key")]
        [TestCase("client_secret")]
        public void TheValueOfASecretLookingKeyIsNeverLogged(string key)
        {
            using (LogCapture log = new LogCapture(Level.Warn))
            {
                IConfig s = NewSection(key, "hunter2");
                s.GetInt(key, 1);
                Assert.That(log.Messages.Count, Is.EqualTo(1));
                Assert.That(log.Messages[0], Does.Not.Contain("hunter2"));
                Assert.That(log.Messages[0], Does.Contain(key));
            }
        }

        [Test]
        public void ASecretUnderASectionNamedLikeCredentialsIsNotLoggedEither()
        {
            using (LogCapture log = new LogCapture(Level.Warn))
            {
                IConfig s = new ConfigSource().AddConfig("DatabasePassword");
                s.Set("value", "hunter2");
                s.GetInt("value", 1);
                Assert.That(log.Messages[0], Does.Not.Contain("hunter2"));
            }
        }

        [Test]
        public void SetStoresTheInvariantTextOfAnyValue()
        {
            IConfig s = NewSection();
            s.Set("f", 1.5f);
            s.Set("d", 0.25);
            s.Set("whole", 3.0);
            s.Set("b", true);
            s.Set("n", 12L);
            Assert.That(s.GetValues(), Is.EqualTo(new[] { "1.5", "0.25", "3.0", "true", "12" }));
        }

        [Test]
        public void ReadsAreSafeWhileAnotherThreadChangesTheSection()
        {
            IConfig s = NewSection("seed", "1");
            Task writer = Task.Run(() =>
            {
                for (int i = 0; i < 20000; i++)
                {
                    s.Set("k" + (i % 50), i);
                    if (i % 7 == 0)
                        s.Remove("k" + ((i + 3) % 50));
                }
            });
            Task reader = Task.Run(() =>
            {
                for (int i = 0; i < 20000; i++)
                {
                    s.Get("k" + (i % 50));
                    s.GetKeys();
                    s.GetValues();
                }
            });
            Assert.That(Task.WaitAll(new[] { writer, reader }, 20000), Is.True);
        }
    }
}
