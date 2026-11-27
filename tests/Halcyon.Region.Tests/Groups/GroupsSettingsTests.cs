using System;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Testing;
using NUnit.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests.CoreModules;
using Halcyon.Region.OptionalModules.Avatar.FlexiGroups;

namespace Halcyon.Region.Tests.Groups
{
    /// <summary>
    /// Groups work with no [Groups] section (brief 38, decision 2): the core database is the default store, and the three modules
    /// that read the section (the groups module and group chat) agree on which of them runs. A group data store that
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

        [TestCase("", true)]
        [TestCase("[Groups]\n", true)]
        [TestCase("[Groups]\nEnabled = true\n", true)]
        [TestCase("[Groups]\nModule = \"FlexiGroups\"\n", true)]
        [TestCase("[Groups]\nEnabled = false\n", false)]
        [TestCase("[Groups]\nModule = \"Nonsense\"\n", false)]
        public void TheTwoModulesAgreeOnWhetherGroupsRun(string groups, bool runs)
        {
            IConfigSource config = With(CoreString(Unreachable) + groups);

            Assert.That(FlexiGroupsRuns(config), Is.EqualTo(runs), "FlexiGroupsModule");
            Assert.That(MessagingRuns(config), Is.EqualTo(runs), "XmlRpcGroupsMessaging");
        }

        /// <summary>
        /// The stub groups module (one fake group, <c>Module = "Default"</c>) is gone: the value is an unknown module like any
        /// other, groups are off, and the log says that FlexiGroups is the only one.
        /// </summary>
        [TestCase("Default")]
        [TestCase("Nonsense")]
        public void AnUnknownGroupsModuleTurnsGroupsOffAndNamesTheOnlyValidOne(string module)
        {
            IConfigSource config = With(CoreString(Unreachable) + "[Groups]\nModule = \"" + module + "\"\n");

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Error))
            {
                Assert.That(FlexiGroupsRuns(config), Is.False);
                Assert.That(MessagingRuns(config), Is.False);

                string message = string.Join("\n", log.Messages);
                Assert.That(message, Does.Contain("\"" + module + "\" is not known"), message);
                Assert.That(message, Does.Contain("The only valid value is FlexiGroups."), "the stub is gone, so it is not offered: " + message);
            }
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

        // ---- the limits of brief 38 stage 3 (decision 11) ----

        [Test]
        public void InvitationsLastNinetyDaysAndNoticesFourteenByDefault()
        {
            IConfigSource config = With(CoreString(Unreachable));

            Assert.That(GroupsSettings.InviteTtlDays(config), Is.EqualTo(90));
            Assert.That(GroupsSettings.NoticeTtlDays(config), Is.EqualTo(14), "the viewer's own dialog says notices are kept for 14 days");
            Assert.That(GroupsSettings.NoticeTtlDays(With("[Groups]\nEnabled = true\n")), Is.EqualTo(14), "a [Groups] section with no NoticeTtlDays is the default too");
            Assert.That(GroupsSettings.NoticeTtlDays(With("[Groups]\nNoticeTtlDays = \"\"\n")), Is.EqualTo(14), "an empty value is no value");
        }

        [Test]
        public void ANoticeLifeAnOperatorSetsIsKeptAndZeroStillMeansForEver()
        {
            Assert.That(GroupsSettings.NoticeTtlDays(With("[Groups]\nNoticeTtlDays = 0\n")), Is.Zero, "0 keeps notices for ever");
            Assert.That(GroupsSettings.NoticeTtlDays(With("[Groups]\nNoticeTtlDays = 1\n")), Is.EqualTo(1));
            Assert.That(GroupsSettings.NoticeTtlDays(With("[Groups]\nNoticeTtlDays = 14\n")), Is.EqualTo(14));
            Assert.That(GroupsSettings.NoticeTtlDays(With("[Groups]\nNoticeTtlDays = 365\n")), Is.EqualTo(365));
        }

        [Test]
        public void TheLimitsAreReadFromTheSection()
        {
            IConfigSource config = With("[Groups]\nInviteTtlDays = 30\nNoticeTtlDays = 365\n");

            Assert.That(GroupsSettings.InviteTtlDays(config), Is.EqualTo(30));
            Assert.That(GroupsSettings.NoticeTtlDays(config), Is.EqualTo(365));
        }

        [Test]
        public void ALifeAboveTenYearsIsNotAUsableValueAndMeansTheDefault()
        {
            // DATE_SUB with an interval past the range of a date gives NULL, and a comparison with NULL deletes and hides nothing.
            Assert.That(GroupsSettings.InviteTtlDays(With("[Groups]\nInviteTtlDays = 3650\n")), Is.EqualTo(3650));
            Assert.That(GroupsSettings.InviteTtlDays(With("[Groups]\nInviteTtlDays = 3651\n")), Is.EqualTo(90));
            Assert.That(GroupsSettings.InviteTtlDays(With("[Groups]\nInviteTtlDays = 2147483647\n")), Is.EqualTo(90));
            Assert.That(GroupsSettings.NoticeTtlDays(With("[Groups]\nNoticeTtlDays = 3650\n")), Is.EqualTo(3650));
            // A notice life is the one limit whose default deletes, so a life too long for the database is the longest usable one, never the default.
            Assert.That(GroupsSettings.NoticeTtlDays(With("[Groups]\nNoticeTtlDays = 3651\n")), Is.EqualTo(3650));
            Assert.That(GroupsSettings.NoticeTtlDays(With("[Groups]\nNoticeTtlDays = 2147483647\n")), Is.EqualTo(3650));
            Assert.That(GroupsSettings.NoticeTtlDays(With("[Groups]\nNoticeTtlDays = 99999999999\n")), Is.EqualTo(3650));
        }

        [Test]
        public void AnInvitationLifeOfZeroMeansForEverAndANegativeOrUnreadableValueMeansTheDefault()
        {
            Assert.That(GroupsSettings.InviteTtlDays(With("[Groups]\nInviteTtlDays = 0\n")), Is.Zero);
            Assert.That(GroupsSettings.InviteTtlDays(With("[Groups]\nInviteTtlDays = -5\n")), Is.EqualTo(90));
            Assert.That(GroupsSettings.InviteTtlDays(With("[Groups]\nInviteTtlDays = \"soon\"\n")), Is.EqualTo(90));
            Assert.That(GroupsSettings.NoticeTtlDays(With("[Groups]\nNoticeTtlDays = -1\n")), Is.EqualTo(14));
            Assert.That(GroupsSettings.NoticeTtlDays(With("[Groups]\nNoticeTtlDays = \"never\"\n")), Is.EqualTo(14));
        }
    }
}
