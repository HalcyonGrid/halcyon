using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Halcyon.Data.MySQL;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// What was one copy's memory is a row of <c>gridsettings</c> (ADR 0037, handoff brief 43 stage 2, the owner's decisions of 2026-11-17): the grid server's registration switch and the user server's two
    /// location lists. Two "copies" over one table with a clock the test moves: what one writes the other reads within the cache, nothing is lost by a restart (a new object over the same table), no row is
    /// the configuration, and a database that cannot answer keeps the last value in force.
    /// </summary>
    [TestFixture]
    public sealed class SharedGridSettingsTests
    {
        private static readonly TimeSpan Cache = TimeSpan.FromSeconds(5);

        private FakeGridSettings m_table;
        private ManualTimeProvider m_time;

        [SetUp]
        public void SetUp()
        {
            m_table = new FakeGridSettings();
            m_time = new ManualTimeProvider();
        }

        // ---- registration ----

        [Test]
        public void WithNoRowTheConfigurationDecidesAndARowOverridesIt()
        {
            RegistrationSetting copy = new RegistrationSetting(m_table, true, Cache, m_time);
            Assert.That(copy.Enabled, Is.True, "no row: allow_region_registration");
            Assert.That(new RegistrationSetting(m_table, false, Cache, m_time).Enabled, Is.False, "no row, configured off");

            copy.Set(false);
            Assert.That(m_table.Row("registration_enabled"), Is.EqualTo("false"));
            Assert.That(copy.Enabled, Is.False, "the copy that wrote sees it at once");
            Assert.That(new RegistrationSetting(m_table, true, Cache, m_time).Enabled, Is.False, "a row wins over a copy configured on, and a restarted copy (a new object) keeps it");
        }

        [Test]
        public void TheOtherCopySeesAChangeWithinTheCacheAndNotBefore()
        {
            RegistrationSetting a = new RegistrationSetting(m_table, true, Cache, m_time);
            RegistrationSetting b = new RegistrationSetting(m_table, true, Cache, m_time);
            Assert.That(b.Enabled, Is.True, "B reads and caches");

            a.Set(false);
            Assert.That(b.Enabled, Is.True, "inside the cache B still has what it read");
            m_time.Advance(Cache + TimeSpan.FromMilliseconds(1));
            Assert.That(b.Enabled, Is.False, "past it B reads the row: the bound across copies is the cache life");
        }

        [Test]
        public void ACacheOfZeroReadsForEveryRegistrationSoACloseIsSeenAtOnce()
        {
            RegistrationSetting a = new RegistrationSetting(m_table, true, TimeSpan.Zero, m_time);
            RegistrationSetting b = new RegistrationSetting(m_table, true, TimeSpan.Zero, m_time);
            Assert.That(b.Enabled, Is.True);

            a.Set(false);

            Assert.That(b.Enabled, Is.False);
        }

        [Test]
        public void ADatabaseThatCannotAnswerKeepsTheLastValueInForceAndOneThatCannotTakeAWriteChangesNothing()
        {
            RegistrationSetting copy = new RegistrationSetting(m_table, true, Cache, m_time);
            copy.Set(false);
            Assert.That(copy.Enabled, Is.False);
            m_time.Advance(Cache + TimeSpan.FromSeconds(1));

            m_table.FailWith = new InvalidOperationException("down");
            Assert.That(copy.Enabled, Is.False, "a closed registration stays closed while MySQL is away");
            Assert.That(() => copy.Set(true), Throws.InstanceOf<InvalidOperationException>(), "a write that cannot be stored is an error, not a success");
            m_table.FailWith = null;
            Assert.That(m_table.Row("registration_enabled"), Is.EqualTo("false"), "nothing changed");
        }

        [TestCase("true", true)]
        [TestCase("FALSE", false)]
        [TestCase("  False\n", false)]
        [TestCase(" TRUE ", true)]
        public void TheRowIsTrueOrFalseInAnyCaseAndTrimmed(string row, bool expected)
        {
            m_table.Plant("registration_enabled", row);
            Assert.That(new RegistrationSetting(m_table, !expected, Cache, m_time).Enabled, Is.EqualTo(expected));
        }

        [Test]
        public void ARowThatIsNeitherWordIsTheConfiguredValueAndTheWarningIsRepeatedEveryMinute()
        {
            m_table.Plant("registration_enabled", "maybe");
            Assert.That(new RegistrationSetting(m_table, false, Cache, m_time).Enabled, Is.False);
            using LogCapture log = new LogCapture();
            RegistrationSetting open = new RegistrationSetting(m_table, true, TimeSpan.Zero, m_time);
            Assert.That(open.Enabled, Is.True, "a bad hand-written row falls back to the configured value: it does not close registration");

            Assert.That(open.Enabled, Is.True);
            int first = log.Lines.Count(l => l.Contains("registration_enabled") && l.Contains("neither true nor false"));
            Assert.That(first, Is.EqualTo(1), "once, not at every registration");
            m_time.Advance(TimeSpan.FromSeconds(61));
            Assert.That(open.Enabled, Is.True);
            Assert.That(log.Lines.Count(l => l.Contains("neither true nor false")), Is.EqualTo(2), "re-armed after a minute: an operator who looks at the log sees it again");
            Assert.That(log.Lines.Where(l => l.Contains("neither")).All(l => !l.Contains("maybe")), Is.True, "the value is never logged");
        }

        [Test]
        public void ATableThatDoesNotExistIsNoRowAndAWriteToItIsRefused()
        {
            m_table.FailWith = new GridSettingsTableMissingException();
            RegistrationSetting copy = new RegistrationSetting(m_table, true, Cache, m_time);

            Assert.That(copy.Enabled, Is.True, "nothing was ever set in a table that is not there");
            Assert.That(() => copy.Set(false), Throws.InstanceOf<GridSettingsTableMissingException>());
        }

        // ---- the location lists ----

        private static readonly string[] FromFile = { "Welcome/128/128/25" };

        [Test]
        public void ALocationListIsTheFileWhileThereIsNoRowAndTheRowReplacesItEvenWhenEmpty()
        {
            LocationList regions = new LocationList(m_table, GridSettingNames.DefaultRegions, FromFile, Cache, m_time);
            Assert.That(regions.Current, Is.EqualTo(FromFile), "no row: defaultregions.txt as read at start-up");

            regions.Set(new[] { "Plaza/100/100/30", "Beach/20/20/22" });
            Assert.That(m_table.Row("default_regions"), Is.EqualTo("Plaza/100/100/30\nBeach/20/20/22"));
            Assert.That(regions.Current, Is.EqualTo(new[] { "Plaza/100/100/30", "Beach/20/20/22" }));
            Assert.That(new LocationList(m_table, GridSettingNames.DefaultRegions, FromFile, Cache, m_time).Current, Is.EqualTo(new[] { "Plaza/100/100/30", "Beach/20/20/22" }), "a restarted copy keeps it");

            regions.Set(Array.Empty<string>());
            Assert.That(regions.Current, Is.Empty, "an empty list is an empty list, not the file");
        }

        [Test]
        public void TheTwoListsAreTwoRowsAndTwoCopiesAgreeWithinTheCache()
        {
            LocationList regionsA = new LocationList(m_table, GridSettingNames.DefaultRegions, FromFile, Cache, m_time);
            LocationList loginsA = new LocationList(m_table, GridSettingNames.DefaultLogins, FromFile, Cache, m_time);
            LocationList regionsB = new LocationList(m_table, GridSettingNames.DefaultRegions, FromFile, Cache, m_time);
            Assert.That(regionsB.Current, Is.EqualTo(FromFile));

            regionsA.Set(new[] { "Plaza/1/2/3" });
            loginsA.Set(new[] { "Start/4/5/6" });
            m_time.Advance(Cache + TimeSpan.FromSeconds(1));

            Assert.That(regionsB.Current, Is.EqualTo(new[] { "Plaza/1/2/3" }));
            Assert.That(m_table.Row("default_logins"), Is.EqualTo("Start/4/5/6"), "the logins list is its own row");
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("Plaza")]
        [TestCase("Plaza/1/2")]
        [TestCase("Plaza/a/b/c")]
        [TestCase("Plaza/1/2/3&extra")]
        [TestCase("Pl&aza/1/2/3")]
        [TestCase("Plaza/1/2/3\nBeach/1/2/3")]
        [TestCase("Plaza/1/2/3\u0007")]
        public void ALocationThatIsNotRegionXYZIsRefusedAndNothingIsWritten(string location)
        {
            LocationList regions = new LocationList(m_table, GridSettingNames.DefaultRegions, FromFile, Cache, m_time);

            Assert.That(() => regions.Set(new[] { "Fine/1/2/3", location }), Throws.InstanceOf<ArgumentException>());

            Assert.That(m_table.Row("default_regions"), Is.Null);
            Assert.That(m_table.Writes, Is.Empty);
        }

        [Test]
        public void ThereAreAtMost100LocationsAndEachIsAtMost128Characters()
        {
            LocationList regions = new LocationList(m_table, GridSettingNames.DefaultRegions, FromFile, Cache, m_time);

            regions.Set(Enumerable.Range(0, LocationList.MaxLocations).Select(i => "R" + i + "/1/2/3").ToList());
            Assert.That(() => regions.Set(Enumerable.Range(0, LocationList.MaxLocations + 1).Select(i => "R" + i + "/1/2/3").ToList()), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => regions.Set(new[] { new string('x', LocationList.MaxLocationLength) + "/1/2/3" }), Throws.InstanceOf<ArgumentException>());
            Assert.That(m_table.Row("default_regions").Split('\n').Length, Is.EqualTo(LocationList.MaxLocations), "the refused writes left the accepted list");
        }

        [Test]
        public void EveryNewRowNameIsKnownToTheStoreAndAnUnknownNameStillIsNot()
        {
            foreach (string name in new[] { "registration_enabled", "default_regions", "default_logins", "login_level", "login_motd" })
                Assert.That(GridSettingNames.IsKnown(name), Is.True, name);
            Assert.That(GridSettingNames.IsKnown("something_else"), Is.False);
        }
    }
}
