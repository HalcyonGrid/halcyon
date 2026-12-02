using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.Configuration.Tests
{
    [TestFixture]
    public class TomlConfigSourceTests
    {
        private static IConfigSource Parse(string toml)
        {
            return TomlConfigSource.Parse(toml, "test.toml");
        }

        [Test]
        public void TablesAreSectionsAndKeysAreKeysInFileOrder()
        {
            IConfigSource source = Parse("[Zed]\nb = 1\na = 2\n\n[Alpha]\nk = \"v\"\n");
            Assert.That(source.Configs.Select(c => c.Name), Is.EqualTo(new[] { "Zed", "Alpha" }));
            Assert.That(source.Configs["Zed"].GetKeys(), Is.EqualTo(new[] { "b", "a" }));
        }

        [Test]
        public void NativeValuesAreReadAsCanonicalTextAndThroughTheTypedGetters()
        {
            IConfig c = Parse("[S]\ni = 42\nneg = -7\nf = 1.0\nf2 = 0.5\nb = true\ns = \"text\"\nbig = 3000000000\n").Configs["S"];

            Assert.That(c.Get("i"), Is.EqualTo("42"));
            Assert.That(c.GetInt("i"), Is.EqualTo(42));
            Assert.That(c.GetInt("neg"), Is.EqualTo(-7));
            Assert.That(c.Get("f"), Is.EqualTo("1.0"), "a float keeps its decimal point");
            Assert.That(c.GetFloat("f"), Is.EqualTo(1.0f));
            Assert.That(c.GetDouble("f2"), Is.EqualTo(0.5));
            Assert.That(c.Get("b"), Is.EqualTo("true"));
            Assert.That(c.GetBoolean("b"), Is.True);
            Assert.That(c.GetString("s"), Is.EqualTo("text"));
            Assert.That(c.GetLong("big"), Is.EqualTo(3000000000L));
        }

        [Test]
        public void NumericTextInAStringIsAcceptedByTheNumericGetters()
        {
            // A website toolkit substitutes the placeholder in a template with a quoted number: http_listener_port = "9500".
            IConfig c = Parse("[S]\nport = \"9500\"\nflag = \"true\"\nratio = \"0.25\"\n").Configs["S"];
            Assert.That(c.GetInt("port"), Is.EqualTo(9500));
            Assert.That(c.GetBoolean("flag"), Is.True);
            Assert.That(c.GetFloat("ratio"), Is.EqualTo(0.25f));
        }

        [Test]
        public void AnArrayIsReadAsItsElementsJoinedWithCommas()
        {
            IConfig c = Parse("[S]\nlist = [\"a\", \"b\", \"c\"]\nnums = [1, 2, 3]\nnone = []\n").Configs["S"];
            Assert.That(c.GetString("list"), Is.EqualTo("a,b,c"));
            Assert.That(c.GetString("nums"), Is.EqualTo("1,2,3"));
            Assert.That(c.GetString("none"), Is.EqualTo(""));
        }

        [Test]
        public void ADateIsReadAsIsoText()
        {
            IConfig c = Parse("[S]\nwhen = 2024-03-09T07:05:03Z\n").Configs["S"];
            Assert.That(c.GetString("when"), Does.StartWith("2024-03-09T07:05:03"));
        }

        [Test]
        public void LookupIgnoresCaseAndKeepsTheSpelling()
        {
            IConfigSource source = Parse("[Startup]\nGridMode = true\n");
            IConfig c = source.Configs["startup"];
            Assert.That(c, Is.Not.Null);
            Assert.That(c.Name, Is.EqualTo("Startup"));
            Assert.That(c.GetBoolean("GRIDMODE"), Is.True);
            Assert.That(c.GetKeys(), Is.EqualTo(new[] { "GridMode" }));
        }

        [Test]
        public void ASectionNameWithSpacesAndDotsIsOneSectionWhenQuoted()
        {
            IConfigSource source = Parse("[\"My Region.1\"]\nlocation = \"1000,1000\"\n");
            Assert.That(source.Configs["My Region.1"].GetString("location"), Is.EqualTo("1000,1000"));
        }

        [Test]
        public void AKeyNameWithSpacesAndDotsIsOneKeyWhenQuoted()
        {
            IConfig c = Parse("[S]\n\"my key.name\" = 1\n").Configs["S"];
            Assert.That(c.GetInt("my key.name"), Is.EqualTo(1));
        }

        [Test]
        public void AnEmptySectionExists()
        {
            IConfigSource source = Parse("[Empty]\n[Next]\nk = 1\n");
            Assert.That(source.Configs["Empty"], Is.Not.Null);
            Assert.That(source.Configs["Empty"].GetKeys(), Is.Empty);
        }

        [Test]
        public void ABOMAndWindowsLineEndingsAreFine()
        {
            IConfigSource source = Parse("﻿[S]\r\nk = 1 # trailing\r\n");
            Assert.That(source.Configs["S"].GetInt("k"), Is.EqualTo(1));
        }

        [Test]
        public void CommentsAndUnicodeAreFine()
        {
            IConfig c = Parse("# header\n[S] # about S\n# about k\nk = \"café ☃\" # why\n").Configs["S"];
            Assert.That(c.GetString("k"), Is.EqualTo("café ☃"));
        }

        [Test]
        public void ASyntaxErrorNamesTheFileTheLineAndTheColumn()
        {
            ConfigException e = Assert.Throws<ConfigException>(() => Parse("[S]\nk = \n"));
            Assert.That(e.Message, Does.Contain("test.toml"));
            Assert.That(e.Message, Does.Contain("2"));
        }

        [TestCase("[S]\ntoken = super-secret-unquoted-token-123456\n", "token", 2)]
        [TestCase("[S]\ncore_connection_string = Server=db;Password=hunter2-hunter2;\n", "core_connection_string", 2)]
        [TestCase("[S]\nk = 1\npassword = my password is here\n", "password", 3)]
        [TestCase("[S]\n  api_key   =   abc def ghi jkl\n", "api_key", 2)]
        public void ASyntaxErrorNamesTheFileTheLineAndTheKeyAndNeverFragmentsOfAValue(string text, string key, int line)
        {
            ConfigException e = Assert.Throws<ConfigException>(() => Parse(text));

            Assert.That(e.Message, Does.Contain("test.toml").And.Contain("line " + line).And.Contain("'" + key + "'"));
            // Tomlyn's own message quotes the tokens it did not understand: none of them may come through, in the message or the inner exception.
            foreach (string fragment in new[] { "super", "secret", "unquoted", "123456", "Server=", "hunter2", "my password", "abc def", "def", "here" })
                Assert.That(e.ToString(), Does.Not.Contain(fragment), "a fragment of the value was printed");
            Assert.That(e.InnerException, Is.Null);
        }

        // A secret pasted on a line of its own is parsed as a key, and a base64 token's padding makes the rest of the line a bad value: the text
        // before the first '=' is the secret itself, so a line that is not 'key = value' says so and shows nothing of itself.
        [TestCase("[S]\ndGhpcy1pcy1hLXNlY3JldC10b2tlbg==\n", 2, "dGhpcy1pcy1hLXNlY3JldC10b2tlbg")]
        [TestCase("[S]\nk = 1\nU2VjcmV0VG9rZW5Gb3JUaGVSZWdpb25z=\n", 3, "U2VjcmV0")]
        [TestCase("[S]\nsuper-secret-token-abcdef0123456789\n", 2, "super-secret")]
        [TestCase("[S]\n  a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8==  \n", 2, "a1b2c3d4e5f6")]
        [TestCase("S]\nk = 1\n", 1, "k = 1")]
        public void ALineThatIsNotKeyEqualsValueSaysSoAndEchoesNoFragmentOfIt(string text, int line, string fragment)
        {
            ConfigException e = Assert.Throws<ConfigException>(() => Parse(text));

            Assert.That(e.Message, Does.Contain("test.toml").And.Contain("line " + line + " is not key = value"), e.Message);
            Assert.That(e.ToString(), Does.Not.Contain(fragment), "a fragment of the line was printed");
            Assert.That(e.ToString(), Does.Not.Contain("'"), "no key is named when the line is not 'key = value'");
            Assert.That(e.InnerException, Is.Null);
        }

        // Outside any [section] a key = value line is valid TOML, and the old sentence quoted the key: which may be the secret.
        [TestCase("SECRETTOKENVALUE0123456789abcdef = 1\n[S]\nk = 1\n", "SECRETTOKENVALUE")]
        [TestCase("dGhpcy1pcy1hLXNlY3JldC10b2tlbg = 1\n[S]\nk = 1\n", "dGhpcy1pcy1hLXNlY3JldC10b2tlbg")]
        [TestCase("SECRET = 1\n[S]\nk = 1\n", "SECRET")]
        [TestCase("# a comment\n\nlongsecretlookingkeywithoutunderscore1234567 = \"x\"\n[S]\nk = 1\n", "longsecret")]
        public void AKeyOutsideAnySectionThatDoesNotLookLikeASettingIsNotEchoed(string text, string fragment)
        {
            ConfigException e = Assert.Throws<ConfigException>(() => Parse(text));

            Assert.That(e.Message, Does.Contain("is outside any [section]").And.Contain("line "), e.Message);
            Assert.That(e.ToString(), Does.Not.Contain(fragment));
            Assert.That(e.InnerException, Is.Null);
        }

        [Test]
        public void ASyntaxErrorInAHeaderHasNoKeyAndStillNoText()
        {
            ConfigException e = Assert.Throws<ConfigException>(() => Parse("[TestService\nport = 1\n"));

            Assert.That(e.Message, Does.Contain("test.toml").And.Contain("line 1"));
            Assert.That(e.Message, Does.Not.Contain("TestService"));
        }

        [Test]
        public void ADuplicateKeyIsAnErrorBecauseTomlForbidsIt()
        {
            Assert.Throws<ConfigException>(() => Parse("[S]\nk = 1\nk = 2\n"));
        }

        [Test]
        public void ADuplicateSectionIsAnErrorBecauseTomlForbidsIt()
        {
            Assert.Throws<ConfigException>(() => Parse("[S]\nk = 1\n[S]\nj = 2\n"));
        }

        [Test]
        public void AKeyOutsideAnySectionIsRejectedWithAnExplanation()
        {
            ConfigException e = Assert.Throws<ConfigException>(() => Parse("orphan = 1\n[S]\nk = 1\n"));
            Assert.That(e.Message, Does.Contain("orphan").And.Contain("outside any [section]"));
        }

        [Test]
        public void ANestedTableIsRejectedWithAnExplanation()
        {
            ConfigException e = Assert.Throws<ConfigException>(() => Parse("[Region.Sub]\nk = 1\n"));
            Assert.That(e.Message, Does.Contain("Region.Sub").And.Contain("quote"));
        }

        [Test]
        public void ADottedKeyInASectionIsANestedTableAndRejected()
        {
            Assert.Throws<ConfigException>(() => Parse("[S]\na.b = 1\n"));
        }

        [Test]
        public void AnArrayOfTablesIsRejected()
        {
            Assert.Throws<ConfigException>(() => Parse("[[S]]\nk = 1\n"));
        }

        [Test]
        public void ReadsAFileAndRemembersWhereFrom()
        {
            string path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "toml-source-" + Guid.NewGuid().ToString("N") + ".toml");
            File.WriteAllText(path, "[S]\nk = 7\n");
            try
            {
                TomlConfigSource source = new TomlConfigSource(path);
                Assert.That(source.Configs["S"].GetInt("k"), Is.EqualTo(7));
                Assert.That(source.SavePath, Is.EqualTo(path));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void AMissingFileIsAFileNotFoundException()
        {
            Assert.Throws<FileNotFoundException>(() => new TomlConfigSource(Path.Combine(TestContext.CurrentContext.WorkDirectory, "no-such-Halcyon.toml")));
        }

        [Test]
        public void SaveWritesTypedLiteralsOnlyWhereTheTextRoundTripsAndReadsBackTheSame()
        {
            ConfigSource source = new ConfigSource();
            IConfig s = source.AddConfig("Startup");
            s.Set("gridmode", "true");
            s.Set("port", "9500");
            s.Set("ratio", "0.5");
            s.Set("octal", "0123");
            s.Set("money", "1.50");
            s.Set("yes", "yes");
            s.Set("plus", "+5");
            s.Set("name", "Test \"quoted\" \\ back");
            s.Set("empty", "");
            s.Set("list", "a,b");
            source.AddConfig("Empty");
            source.AddConfig("My Region.1").Set("my key.1", "x");

            string toml = new TomlConfigSource().Also(t => t.Merge(source)).ToString();

            Assert.That(toml, Does.Contain("gridmode = true"));
            Assert.That(toml, Does.Contain("port = 9500"));
            Assert.That(toml, Does.Contain("ratio = 0.5"));
            Assert.That(toml, Does.Contain("octal = \"0123\""));
            Assert.That(toml, Does.Contain("money = \"1.50\""));
            Assert.That(toml, Does.Contain("yes = \"yes\""));
            Assert.That(toml, Does.Contain("plus = \"+5\""));

            IConfigSource back = TomlConfigSource.Parse(toml, "saved");
            Assert.That(back.Configs.Select(c => c.Name), Is.EqualTo(source.Configs.Select(c => c.Name)));
            foreach (IConfig original in source.Configs)
            {
                IConfig again = back.Configs[original.Name];
                Assert.That(again.GetKeys(), Is.EqualTo(original.GetKeys()), original.Name);
                Assert.That(again.GetValues(), Is.EqualTo(original.GetValues()), original.Name);
            }
        }

        [Test]
        public void SaveToAPathThenReadBack()
        {
            string path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "toml-save-" + Guid.NewGuid().ToString("N") + ".toml");
            try
            {
                TomlConfigSource source = new TomlConfigSource();
                source.AddConfig("S").Set("k", 5);
                source.Save(path);
                Assert.That(new TomlConfigSource(path).Configs["S"].GetInt("k"), Is.EqualTo(5));
                Assert.That(File.ReadAllBytes(path).Take(3), Is.Not.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }), "no BOM");
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    internal static class Extensions
    {
        public static T Also<T>(this T value, Action<T> action)
        {
            action(value);
            return value;
        }
    }
}
