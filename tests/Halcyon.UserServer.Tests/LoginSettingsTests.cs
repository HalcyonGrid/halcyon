using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSim.Data.MySQL;
using OpenSim.Grid.UserServer.Modules;

namespace Halcyon.UserServer.Tests
{
    /// <summary>A <c>gridsettings</c> table in memory, shared by the "copies" of a test, that can fail and counts what is asked of it.</summary>
    internal sealed class FakeGridSettings : MySQLGridSettings
    {
        private readonly Dictionary<string, string> m_rows = new Dictionary<string, string>();

        public int Reads;

        /// <summary>Runs when a read is about to fail: a database that takes its time to fail.</summary>
        public Action BeforeFailing;
        public List<string[]> Writes = new List<string[]>();
        public Exception FailWith;

        /// <summary>Runs after a read has taken its answer and before it returns it.</summary>
        public Action WhileReading;

        /// <summary>A table that takes a write and keeps nothing (what a mis-keyed read looked like to the console).</summary>
        public bool SwallowWrites;

        public void Plant(string name, string value)
        {
            m_rows[name] = value;
        }

        public void Delete(string name)
        {
            m_rows.Remove(name);
        }

        public string Row(string name)
        {
            return m_rows.TryGetValue(name, out string value) ? value : null;
        }

        public override IReadOnlyDictionary<string, string> Get(params string[] names)
        {
            Reads++;
            if (FailWith != null)
            {
                BeforeFailing?.Invoke();
                throw FailWith;
            }
            Dictionary<string, string> answer = names.Where(m_rows.ContainsKey).ToDictionary(n => n, n => m_rows[n]);
            WhileReading?.Invoke();
            return answer;
        }

        public override void Set(IReadOnlyDictionary<string, string> values)
        {
            if (FailWith != null)
                throw FailWith;
            Writes.Add(values.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            if (SwallowWrites)
                return;
            foreach (KeyValuePair<string, string> row in values)
                m_rows[row.Key] = row.Value;
        }
    }

    /// <summary>
    /// The login level and message of the day (brief 35 stage 4, ADR 0032 point 4): in MySQL, read through a cache of 5 seconds that holds across copies (two
    /// <see cref="LoginSettings"/> over one table, a clock the test moves), and what is done when MySQL cannot answer.
    /// </summary>
    [TestFixture]
    public sealed class LoginSettingsTests
    {
        private static readonly TimeSpan Cache = TimeSpan.FromSeconds(5);

        private ManualTimeProvider m_time;
        private FakeGridSettings m_table;
        private LoginSettings m_a, m_b;

        [SetUp]
        public void TwoCopiesOverOneTable()
        {
            m_time = new ManualTimeProvider();
            m_table = new FakeGridSettings();
            m_a = New(configuredLevel: 0, configuredMessage: "Configured welcome");
            m_b = New(configuredLevel: 0, configuredMessage: "Configured welcome");
        }

        private LoginSettings New(int configuredLevel, string configuredMessage, TimeSpan? cacheFor = null)
        {
            return new LoginSettings(m_table, configuredLevel, configuredMessage, cacheFor ?? Cache, m_time);
        }

        // ---- what is read ----

        [Test]
        public void WithNoRowTheConfiguredLevelAndMessageAreUsed()
        {
            LoginSettings configured = New(configuredLevel: 100, configuredMessage: "From the configuration");

            Assert.That(configured.Level, Is.EqualTo(100));
            Assert.That(configured.Message, Is.EqualTo("From the configuration"));
        }

        [Test]
        public void ARowWinsOverTheConfiguration()
        {
            m_table.Plant(GridSettingNames.LoginLevel, "150");
            m_table.Plant(GridSettingNames.LoginMotd, "From MySQL");
            LoginSettings configured = New(configuredLevel: 100, configuredMessage: "From the configuration");

            Assert.That(configured.Level, Is.EqualTo(150));
            Assert.That(configured.Message, Is.EqualTo("From MySQL"));
        }

        [Test]
        public void ARowOfZeroIsZeroAndNotTheConfiguredLevelAndAnEmptyMessageIsEmpty()
        {
            m_table.Plant(GridSettingNames.LoginLevel, "0");
            m_table.Plant(GridSettingNames.LoginMotd, "");
            LoginSettings configured = New(configuredLevel: 100, configuredMessage: "From the configuration");

            Assert.That(configured.Level, Is.EqualTo(0), "login reset opened the grid; the configured 100 does not come back");
            Assert.That(configured.Message, Is.EqualTo(""));
        }

        [Test]
        public void ACopyThatRestartsGetsTheStoredLevelNotItsConfiguration()
        {
            m_a.Update(100, null);

            LoginSettings restarted = New(configuredLevel: 0, configuredMessage: "x");

            Assert.That(restarted.Level, Is.EqualTo(100), "from MySQL, so a restart does not reopen a closed grid");
        }

        // ---- the bound across copies ----

        [Test]
        public void ALevelSetThroughOneCopyIsSeenByAnotherThatHadReadItWithinTheCacheLifeAndNotBefore()
        {
            Assert.That(m_b.Level, Is.EqualTo(0), "B reads and caches 0");

            m_a.Update(100, null);

            m_time.Advance(TimeSpan.FromSeconds(4.999));
            Assert.That(m_b.Level, Is.EqualTo(0), "4.999 s after B's read, its cached value");
            m_time.Advance(TimeSpan.FromSeconds(0.001));
            Assert.That(m_b.Level, Is.EqualTo(100), "at 5 s B reads again: closing the grid on one copy takes effect on every copy within 5 seconds");
        }

        [Test]
        public void ResetThroughAnotherCopyReopensWithinTheSameBound()
        {
            m_a.Update(100, null);
            Assert.That(m_a.Level, Is.EqualTo(100));
            Assert.That(m_b.Level, Is.EqualTo(100));

            m_b.Update(0, null);

            Assert.That(m_b.Level, Is.EqualTo(0), "the copy that took the write sees it at once");
            m_time.Advance(Cache);
            Assert.That(m_a.Level, Is.EqualTo(0));
        }

        [Test]
        public void TheMessageHasTheSameBound()
        {
            Assert.That(m_b.Message, Is.EqualTo("Configured welcome"));

            m_a.Update(null, "Back at six");

            Assert.That(m_a.Message, Is.EqualTo("Back at six"));
            m_time.Advance(TimeSpan.FromSeconds(4.999));
            Assert.That(m_b.Message, Is.EqualTo("Configured welcome"));
            m_time.Advance(TimeSpan.FromSeconds(0.001));
            Assert.That(m_b.Message, Is.EqualTo("Back at six"));
        }

        [Test]
        public void BothRowsAreReadTogetherOncePerCacheLifeHoweverManyLoginsThereAre()
        {
            m_table.Reads = 0;

            for (int i = 0; i < 100; i++)
            {
                _ = m_a.Level;
                _ = m_a.Message;
            }
            Assert.That(m_table.Reads, Is.EqualTo(1), "a hundred logins inside one cache life: one query for both rows");

            m_time.Advance(Cache);
            _ = m_a.Level;
            Assert.That(m_table.Reads, Is.EqualTo(2));
        }

        [Test]
        public void ACacheLifeOfZeroReadsForEveryLogin()
        {
            LoginSettings none = New(0, "x", TimeSpan.Zero);
            m_table.Reads = 0;

            _ = none.Level;
            _ = none.Level;

            Assert.That(m_table.Reads, Is.EqualTo(2));
        }

        [Test]
        public void AWriteThatFinishesWhileAReadIsInFlightIsNotHiddenByThatReadsOlderAnswer()
        {
            m_time.Advance(Cache);
            bool once = false;
            m_table.WhileReading = () =>
            {
                if (once)
                    return;
                once = true;
                m_a.Update(100, null);
            };

            _ = m_a.Level;
            m_table.WhileReading = null;

            Assert.That(m_a.Level, Is.EqualTo(100), "the answer read before the write was not installed as the fresh value");
        }

        // ---- writing ----

        [Test]
        public void UpdateWritesBothRowsInOneStatementAndOnlyTheOnesGiven()
        {
            m_a.Update(100, "Closed for maintenance");
            m_a.Update(null, "Still closed");
            m_a.Update(0, null);

            Assert.That(m_table.Writes, Is.EqualTo(new[]
            {
                new[] { GridSettingNames.LoginLevel, GridSettingNames.LoginMotd },
                new[] { GridSettingNames.LoginMotd },
                new[] { GridSettingNames.LoginLevel },
            }));
            Assert.That(m_table.Row(GridSettingNames.LoginLevel), Is.EqualTo("0"));
            Assert.That(m_table.Row(GridSettingNames.LoginMotd), Is.EqualTo("Still closed"));
        }

        [Test]
        public void ANegativeLevelAndATooLongMessageAreRefusedAndNothingIsWritten()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => m_a.Update(-1, null));
            Assert.Throws<ArgumentException>(() => m_a.Update(null, new string('m', LoginSettings.MaxMessageLength + 1)));
            Assert.Throws<ArgumentException>(() => m_a.Update(null, "has a\0null"));
            Assert.DoesNotThrow(() => m_a.Update(null, new string('m', LoginSettings.MaxMessageLength)));
            Assert.DoesNotThrow(() => m_a.Update(null, "Ünïcode ✓ and 😀"));

            Assert.That(m_table.Writes, Has.Count.EqualTo(2));
        }

        [Test]
        public void AWriteThatFailsThrowsAndChangesNothingTheLoginsSee()
        {
            m_a.Update(100, null);
            m_table.FailWith = new InvalidOperationException("MySQL is away");

            Assert.Throws<InvalidOperationException>(() => m_a.Update(0, null));

            m_table.FailWith = null;
            Assert.That(m_a.Level, Is.EqualTo(100), "the grid stays closed when the write that would have opened it failed");
        }

        [Test]
        public void AWriteIsReadBackAndAValueThatIsNotTheOneWrittenIsAFailureNotASuccess()
        {
            m_table.SwallowWrites = true;

            Assert.Throws<InvalidOperationException>(() => m_a.Update(100, null), "the console must not print success for a row nobody reads");
            Assert.Throws<InvalidOperationException>(() => m_a.Update(null, "Back at six"));
        }

        [Test]
        public void AWriteThatIsStoredIsReadBackAndIsNotAFailure()
        {
            Assert.DoesNotThrow(() => m_a.Update(100, "Back at six"));
        }

        // ---- when MySQL cannot answer ----

        [Test]
        public void WhenMySqlCannotAnswerTheLastValuesAreUsedAndNotTheConfiguration()
        {
            LoginSettings configured = New(configuredLevel: 0, configuredMessage: "Configured");
            m_a.Update(100, "Closed");
            Assert.That(configured.Level, Is.EqualTo(100));
            m_table.FailWith = new InvalidOperationException("MySQL is away");

            m_time.Advance(TimeSpan.FromMinutes(10));

            Assert.That(configured.Level, Is.EqualTo(100), "a closed grid stays closed while MySQL is away, however long");
            Assert.That(configured.Message, Is.EqualTo("Closed"));
        }

        [Test]
        public void ACopyThatHasNeverReadAndCannotReadIsClosedAndUsesTheConfiguredMessage()
        {
            m_table.FailWith = new InvalidOperationException("MySQL is away");
            LoginSettings fresh = New(configuredLevel: 0, configuredMessage: "Configured");

            Assert.That(fresh.Level, Is.EqualTo(int.MaxValue), "no level is known: refuse, not admit");
            Assert.That(fresh.Message, Is.EqualTo("Configured"));
        }

        [Test]
        public void ABetterAnswerAfterAFailureIsUsedAtTheNextRead()
        {
            m_table.FailWith = new InvalidOperationException("MySQL is away");
            LoginSettings fresh = New(configuredLevel: 0, configuredMessage: "Configured");
            Assert.That(fresh.Level, Is.EqualTo(int.MaxValue));

            m_table.FailWith = null;
            m_time.Advance(TimeSpan.FromSeconds(3));

            Assert.That(fresh.Level, Is.EqualTo(0));
        }

        [Test]
        public void WhileMySqlIsAwayTheDatabaseIsNotAskedForEveryLogin()
        {
            _ = m_a.Level;
            m_table.FailWith = new InvalidOperationException("MySQL is away");
            m_time.Advance(Cache);
            m_table.Reads = 0;

            for (int i = 0; i < 500; i++)
                _ = m_a.Level;

            Assert.That(m_table.Reads, Is.EqualTo(1), "one attempt, then none until the retry gap");
            m_time.Advance(TimeSpan.FromSeconds(3));
            _ = m_a.Level;
            Assert.That(m_table.Reads, Is.EqualTo(2));
        }

        [Test]
        public void TheRetryGapRunsFromTheEndOfAFailureSoADatabaseThatTakes5SecondsToFailIsNotAskedAgainByTheNextLogin()
        {
            _ = m_a.Level;
            m_table.FailWith = new InvalidOperationException("MySQL is away");
            m_table.BeforeFailing = () => m_time.Advance(TimeSpan.FromSeconds(5));
            m_time.Advance(Cache);
            m_table.Reads = 0;

            _ = m_a.Level;
            _ = m_a.Level;
            _ = m_a.Level;

            Assert.That(m_table.Reads, Is.EqualTo(1), "every login would otherwise wait 5 seconds for the same failure");
        }

        [Test]
        public void ALoginMessageWrittenByHandThatUpdateWouldRefuseIsNotShownAndTheConfiguredOneIsUsed()
        {
            using LogCapture log = new LogCapture();
            LoginSettings reader = New(0, "Configured", TimeSpan.Zero);

            foreach (string bad in new[] { new string('m', LoginSettings.MaxMessageLength + 1), "has a\u0007bell", "esc\u001b[31mred", "nul\0byte" })
            {
                m_table.Plant(GridSettingNames.LoginMotd, bad);
                Assert.That(reader.Message, Is.EqualTo("Configured"), "a row that Update would not have stored is not what viewers are shown");
            }

            m_table.Plant(GridSettingNames.LoginMotd, "Fine, with a\ttab and a\nnewline");
            Assert.That(reader.Message, Is.EqualTo("Fine, with a\ttab and a\nnewline"));
            Assert.That(log.Warnings.Count(w => w.Contains(GridSettingNames.LoginMotd)), Is.EqualTo(1), "one warning that names the row and not its text");
            Assert.That(log.All, Does.Not.Contain("bell").And.Not.Contain("red"));
        }

        [Test]
        public void TheCacheLifeIsAskableSoTheConsoleCanSayTheTrueBound()
        {
            Assert.That(New(0, "x", TimeSpan.FromSeconds(30)).CacheFor, Is.EqualTo(TimeSpan.FromSeconds(30)));
        }

        [Test]
        public void ATableThatIsMissingIsTheConfigurationBecauseNothingWasEverSetInIt()
        {
            m_table.FailWith = new GridSettingsTableMissingException();
            LoginSettings configured = New(configuredLevel: 100, configuredMessage: "Configured");

            Assert.That(configured.Level, Is.EqualTo(100));
            Assert.That(configured.Message, Is.EqualTo("Configured"));
        }

        [TestCase("abc")]
        [TestCase("")]
        [TestCase("1.5")]
        [TestCase("99999999999")]
        [TestCase("-3")]
        [TestCase(" 5")]
        public void ALevelRowThatIsNotAWholeNumberFromZeroClosesTheGridAndLeavesTheMessage(string planted)
        {
            m_table.Plant(GridSettingNames.LoginLevel, planted);
            m_table.Plant(GridSettingNames.LoginMotd, "Hello");
            LoginSettings reader = New(configuredLevel: 0, configuredMessage: "Configured");

            Assert.That(reader.Level, Is.EqualTo(int.MaxValue), "somebody wrote this by hand; refuse rather than guess");
            Assert.That(reader.Message, Is.EqualTo("Hello"));
        }

        // ---- the log ----

        [Test]
        public void AnOutageIsOneWarningAndItsEndOneLineAndNoValueIsEverInALogLine()
        {
            m_a.Update(100, "Closed for the secret maintenance");
            _ = m_b.Level;
            using LogCapture log = new LogCapture();
            m_table.FailWith = new InvalidOperationException("Closed for the secret maintenance");

            for (int i = 0; i < 20; i++)
            {
                m_time.Advance(TimeSpan.FromSeconds(10));
                _ = m_b.Level;
                _ = m_b.Message;
            }
            m_table.FailWith = null;
            m_time.Advance(TimeSpan.FromSeconds(10));
            _ = m_b.Level;

            Assert.That(log.Warnings.Where(w => w.Contains("login settings")).ToList(), Has.Count.EqualTo(1), string.Join("\n", log.Warnings));
            Assert.That(log.Infos.Where(l => l.Contains("login settings") && l.Contains("again")).ToList(), Has.Count.EqualTo(1));
            Assert.That(log.All, Does.Not.Contain("secret maintenance"), "neither the message nor an exception's text");
        }

        [Test]
        public void AMissingTableIsOneErrorAMinuteWhichSaysWhatToRun()
        {
            using LogCapture log = new LogCapture();
            m_table.FailWith = new GridSettingsTableMissingException();
            LoginSettings configured = New(100, "x", TimeSpan.Zero);

            for (int i = 0; i < 50; i++)
            {
                _ = configured.Level;
                m_time.Advance(TimeSpan.FromSeconds(1));
            }

            string[] errors = log.Lines.Where(l => l.Contains("hc-database --upgrade")).ToArray();
            Assert.That(errors, Has.Length.EqualTo(1), "50 seconds");
            m_time.Advance(TimeSpan.FromMinutes(1));
            _ = configured.Level;
            Assert.That(log.Lines.Count(l => l.Contains("hc-database --upgrade")), Is.EqualTo(2));
        }

        [Test]
        public void AnUnreadableLevelRowIsOneWarningThatNamesTheRowAndNotItsValue()
        {
            m_table.Plant(GridSettingNames.LoginLevel, "closed-for-the-weekend");
            using LogCapture log = new LogCapture();
            LoginSettings reader = New(0, "x", TimeSpan.Zero);

            for (int i = 0; i < 5; i++)
                _ = reader.Level;

            Assert.That(log.Warnings.Where(w => w.Contains(GridSettingNames.LoginLevel)).ToList(), Has.Count.EqualTo(1));
            Assert.That(log.All, Does.Not.Contain("closed-for-the-weekend"));
        }
    }
}
