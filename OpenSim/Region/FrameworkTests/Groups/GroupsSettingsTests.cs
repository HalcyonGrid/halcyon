using System;
using System.Reflection;
using Halcyon.Configuration;
using InWorldz.Testing;
using NUnit.Framework;
using OpenSim.Region.CoreModules.Avatar.Groups;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.OptionalModules.Avatar.FlexiGroups;

namespace Halcyon.Region.Tests.Groups
{
    /// <summary>
    /// Groups work with no [Groups] section (brief 38, decision 2): the core database is the default store, and the three modules
    /// that read the section (the groups module, group chat, and the stub) agree on which of them runs. A group data store that
    /// cannot be opened is a start-up error that names the setting and never prints the connection string (decision 3).
    /// </summary>
    [TestFixture]
    public class GroupsSettingsTests
    {
        private const ushort ScenePort = 9381;

        /// <summary>Nothing listens on port 1: a connection is refused at once.</summary>
        internal const string Unreachable = "Server=127.0.0.1;Port=1;Database=halcyon_secret_db;User ID=groupsecretuser;Password=hunter2secret;Pooling=False;Connection Timeout=3";

        private Scene m_scene;

        [OneTimeSetUp]
        public void StartScene()
        {
            m_scene = SceneHelper.CreateFullScene(ScenePort, 1000, 1000);
        }

        [OneTimeTearDown]
        public void StopScene()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private static IConfigSource With(string toml)
        {
            return TomlConfigSource.Parse(toml, "test");
        }

        private static string CoreString(string value)
        {
            return "[Startup]\ncore_connection_string = \"" + value + "\"\n";
        }

        [Test]
        public void WithNoGroupsSectionGroupsAreOnWithTheDefaults()
        {
            IConfigSource config = With(CoreString(Unreachable));

            Assert.That(GroupsSettings.Enabled(config), Is.True);
            Assert.That(GroupsSettings.Module(config), Is.EqualTo("FlexiGroups"));
            Assert.That(GroupsSettings.Provider(config), Is.EqualTo("Native"));
            Assert.That(GroupsSettings.NativeDbType(config), Is.EqualTo("MySQL"));
            Assert.That(GroupsSettings.NativeConnectionString(config), Is.EqualTo(Unreachable), "the core database is the default");
            Assert.That(GroupsSettings.ConnectionStringSetting(config), Is.EqualTo("[Startup] core_connection_string"));
        }

        [Test]
        public void AnExplicitConnectionStringWinsAndAnEmptyOneMeansTheCoreDatabase()
        {
            IConfigSource set = With(CoreString("core") + "[Groups]\nNativeProviderConnString = \"own\"\n");
            Assert.That(GroupsSettings.NativeConnectionString(set), Is.EqualTo("own"));
            Assert.That(GroupsSettings.ConnectionStringSetting(set), Is.EqualTo("[Groups] NativeProviderConnString"));

            IConfigSource empty = With(CoreString("core") + "[Groups]\nNativeProviderConnString = \"\"\n");
            Assert.That(GroupsSettings.NativeConnectionString(empty), Is.EqualTo("core"));
            Assert.That(GroupsSettings.ConnectionStringSetting(empty), Is.EqualTo("[Startup] core_connection_string"));
        }

        [Test]
        public void EnabledFalseTurnsGroupsOff()
        {
            Assert.That(GroupsSettings.Enabled(With("[Groups]\nEnabled = false\n")), Is.False);
        }

        [TestCase("", true, false)]
        [TestCase("[Groups]\n", true, false)]
        [TestCase("[Groups]\nEnabled = true\n", true, false)]
        [TestCase("[Groups]\nModule = \"FlexiGroups\"\n", true, false)]
        [TestCase("[Groups]\nModule = \"Default\"\n", false, true)]
        [TestCase("[Groups]\nEnabled = false\n", false, false)]
        [TestCase("[Groups]\nEnabled = false\nModule = \"Default\"\n", false, false)]
        [TestCase("[Groups]\nModule = \"Nonsense\"\n", false, false)]
        public void TheThreeModulesAgreeOnWhichOneRuns(string groups, bool flexi, bool stub)
        {
            IConfigSource config = With(CoreString(Unreachable) + groups);

            Assert.That(FlexiGroupsRuns(config), Is.EqualTo(flexi), "FlexiGroupsModule");
            Assert.That(MessagingRuns(config), Is.EqualTo(flexi), "XmlRpcGroupsMessaging");
            Assert.That(StubRuns(config), Is.EqualTo(stub), "the stub GroupsModule");
        }

        /// <summary>The module is on when it is enabled, even if what it does next is refuse to start.</summary>
        private static bool FlexiGroupsRuns(IConfigSource config)
        {
            FlexiGroupsModule module = new FlexiGroupsModule();
            try
            {
                module.Initialize(config);
            }
            catch (InvalidOperationException)
            {
                return true;
            }

            return (bool)typeof(FlexiGroupsModule).GetField("m_groupsEnabled", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(module);
        }

        private static bool MessagingRuns(IConfigSource config)
        {
            XmlRpcGroupsMessaging module = new XmlRpcGroupsMessaging();
            module.Initialize(config);
            return (bool)typeof(XmlRpcGroupsMessaging).GetField("m_groupMessagingEnabled", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(module);
        }

        private bool StubRuns(IConfigSource config)
        {
            GroupsModule module = new GroupsModule();
            module.Initialize(m_scene, config);
            System.Collections.ICollection scenes = (System.Collections.ICollection)typeof(GroupsModule).GetField("m_SceneList", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(module);
            return scenes.Count > 0;
        }

        // ---- start-up refusals ----

        private static InvalidOperationException Refusal(string toml)
        {
            FlexiGroupsModule module = new FlexiGroupsModule();
            return Assert.Throws<InvalidOperationException>(() => module.Initialize(With(toml)));
        }

        private static void AssertNoSecrets(string text)
        {
            Assert.That(text, Does.Not.Contain("hunter2secret"));
            Assert.That(text, Does.Not.Contain("groupsecretuser"));
            Assert.That(text, Does.Not.Contain("halcyon_secret_db"));
            Assert.That(text, Does.Not.Contain("127.0.0.1"));
        }

        [Test]
        public void AnUnreachableGroupDatabaseStopsStartUpAndNamesTheSettingAndTheCause()
        {
            InvalidOperationException e = Refusal("[Groups]\nNativeProviderConnString = \"" + Unreachable + "\"\n");

            Assert.That(e.Message, Does.Contain("Groups are enabled but the group database cannot be opened"));
            Assert.That(e.Message, Does.Contain("[Groups] NativeProviderConnString"));
            Assert.That(e.Message, Does.Contain("MySqlException"));
            Assert.That(e.Message, Does.Contain("[Groups] Enabled = false"));
            Assert.That(e.Message, Does.Not.Contain("placeholder"));
            AssertNoSecrets(e.ToString());
        }

        [Test]
        public void WithNoGroupsSettingsTheCoreConnectionStringIsTheOneNamed()
        {
            InvalidOperationException e = Refusal(CoreString(Unreachable));

            Assert.That(e.Message, Does.Contain("[Startup] core_connection_string"));
            AssertNoSecrets(e.ToString());
        }

        [Test]
        public void TheSamplesPlaceholderIsRecognised()
        {
            InvalidOperationException e = Refusal("[Groups]\nNativeProviderConnString = \"Data Source=SERVER;Database=DATABASE;User ID=USERNAME;password=PASSWORD;Pooling=True;Min Pool Size=5;Connection Timeout=3;\"\n");

            Assert.That(e.Message, Does.Contain("the sample's placeholder"));
            Assert.That(e.Message, Does.Not.Contain("PASSWORD"));
        }

        [Test]
        public void NoConnectionStringAtAllNamesBothSettings()
        {
            InvalidOperationException e = Refusal("[Startup]\n");

            Assert.That(e.Message, Does.Contain("[Groups] NativeProviderConnString"));
            Assert.That(e.Message, Does.Contain("[Startup] core_connection_string"));
        }

        [Test]
        public void AnUnknownProviderNamesTheValidOnes()
        {
            InvalidOperationException e = Refusal(CoreString(Unreachable) + "[Groups]\nProvider = \"Bogus\"\n");

            Assert.That(e.Message, Does.Contain("Provider"));
            Assert.That(e.Message, Does.Contain("Native"));
            Assert.That(e.Message, Does.Contain("XmlRpc"));
            AssertNoSecrets(e.ToString());
        }

        [Test]
        public void ADatabaseTypeOtherThanMySqlNamesTheValidOne()
        {
            InvalidOperationException e = Refusal(CoreString(Unreachable) + "[Groups]\nNativeProviderDBType = \"Oracle\"\n");

            Assert.That(e.Message, Does.Contain("NativeProviderDBType"));
            Assert.That(e.Message, Does.Contain("MySQL"));
        }

        [Test]
        public void GroupsTurnedOffNeedNoDatabase()
        {
            FlexiGroupsModule module = new FlexiGroupsModule();

            Assert.DoesNotThrow(() => module.Initialize(With(CoreString(Unreachable) + "[Groups]\nEnabled = false\n")));
        }
    }
}
