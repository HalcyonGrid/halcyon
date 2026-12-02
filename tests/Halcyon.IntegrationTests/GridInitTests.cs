using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.GridInit;
using Halcyon.Security;
using MySqlConnector;
using NUnit.Framework;
using Testcontainers.MySql;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// <c>grid init</c> (handoff brief 12 stage 2) against a real MySQL 8.4 server with its default <c>sql_mode</c>: the schemas, the limited account and exactly what it may do, the first administrator (made through
    /// the framework's data layer, hashed with Argon2id, holding every scope of the <c>administrator</c> template), a second run that changes nothing, a dry run that touches nothing, and runs that fail before
    /// they have written anything. The generated grid itself is brought up in <c>tests/Halcyon.ContainerTests/GridInitComposeTests.cs</c>.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class GridInitTests
    {
        private const string RootPassword = "grid-init-root";
        private const string AdminPassword = "an administrator password";

        private MySqlContainer m_container;
        private string m_directory;

        [OneTimeSetUp]
        public async Task StartServer()
        {
            m_container = new MySqlBuilder("mysql:8.4").WithUsername("root").WithPassword(RootPassword).WithLabel("halcyon.integration-tests", "mysql-grid-init").Build();
            await m_container.StartAsync();
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-grid-init-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
        }

        [OneTimeTearDown]
        public async Task StopServer()
        {
            MySqlConnection.ClearAllPools();
            if (m_container != null)
                await m_container.DisposeAsync();
            if (m_directory != null && Directory.Exists(m_directory))
                Directory.Delete(m_directory, true);
        }

        private int Port => m_container.GetMappedPublicPort(3306);

        private sealed class Grid
        {
            public string Suffix;
            public string Core => "core_" + Suffix;
            public string Rdb => "rdb_" + Suffix;
            public string User => "gi_" + Suffix;
            public string Output;
            public StringWriter Out = new StringWriter();
            public StringWriter Error = new StringWriter();
        }

        private Grid NewGrid()
        {
            string suffix = Guid.NewGuid().ToString("N").Substring(0, 10);
            return new Grid { Suffix = suffix, Output = Path.Combine(m_directory, "out-" + suffix) };
        }

        private GridAnswers Answers(Grid grid, string adminPassword = AdminPassword, string rootPassword = RootPassword, params (string, string)[] changes)
        {
            AnswerSet set = AnswerSet.WithDefaults();
            set.Set("database-host", m_container.Hostname);
            set.Set("database-port", Port.ToString());
            set.Set("schema", grid.Core);
            set.Set("rdb-schema", grid.Rdb);
            set.Set("limited-user", grid.User);
            set.Set("whip-host", "whip.example.org");
            set.Set("admin-name", "Grid Owner");
            set.Set("output", grid.Output);
            set.Set("emit", "systemd");
            set.Set("limited-user-host", "%");
            foreach ((string name, string value) in changes)
                set.Set(name, value);
            return GridAnswers.From(set, new SecretInputs { DatabaseAdminPassword = rootPassword, AdminPassword = adminPassword, WhipPassword = "whip-password-1" });
        }

        private GridInitResult Run(Grid grid, GridAnswers answers)
        {
            grid.Out = new StringWriter();
            grid.Error = new StringWriter();
            return GridInitRunner.Run(answers, new GridInitEnvironment { Out = grid.Out, Error = grid.Error, DefaultOutfit = Shipped(), DefaultOutfitGiven = true });
        }

        private static Halcyon.Data.DefaultOutfit Shipped(string library = null)
        {
            return Halcyon.Data.DefaultOutfit.FromLibraryFiles(library ?? Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "inventory", "Libraries.xml"), "Library", Halcyon.Data.DefaultOutfit.ShippedFolder);
        }

        private GridInitResult RunWithOutfit(Grid grid, Halcyon.Data.DefaultOutfit outfit)
        {
            grid.Out = new StringWriter();
            grid.Error = new StringWriter();
            return GridInitRunner.Run(Answers(grid), new GridInitEnvironment { Out = grid.Out, Error = grid.Error, DefaultOutfit = outfit, DefaultOutfitGiven = true });
        }

        private string RootConnection(string database = null) =>
            "Server=" + m_container.Hostname + ";Port=" + Port + ";User ID=root;Password=" + RootPassword + ";Pooling=False;" + (database != null ? "Database=" + database + ";" : string.Empty);

        private List<string> Query(string sql, string database = null, string connection = null)
        {
            using MySqlConnection c = new MySqlConnection(connection ?? RootConnection(database));
            c.Open();
            using MySqlCommand command = new MySqlCommand(sql, c);
            using MySqlDataReader reader = command.ExecuteReader();
            List<string> rows = new List<string>();
            while (reader.Read())
                rows.Add(reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture));
            return rows;
        }

        private string LimitedConnection(Grid grid, string database)
        {
            string password = EnvFileValue(grid, "DATABASE_PASSWORD");
            return "Server=" + m_container.Hostname + ";Port=" + Port + ";User ID=" + grid.User + ";Password=" + password + ";Pooling=False;Database=" + database + ";";
        }

        private static string EnvFileValue(Grid grid, string name) => EnvFile.Parse(File.ReadAllText(Path.Combine(grid.Output, "secrets", "secrets.env")))[name];

        [Test]
        public void ARunCreatesTheSchemasTheLimitedAccountAndTheFirstAdministratorAndWritesTheGrid()
        {
            Grid grid = NewGrid();

            GridInitResult result = Run(grid, Answers(grid));

            Assert.That(result.ExitCode, Is.EqualTo(0), grid.Error + "\n" + grid.Out);
            Assert.That(Query("SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = '" + grid.Core + "'").Single(), Is.Not.EqualTo("0"));
            Assert.That(Query("SELECT table_name FROM information_schema.tables WHERE table_schema = '" + grid.Rdb + "'"), Does.Contain("prims"));
            Assert.That(Query("SELECT COUNT(*) FROM schema_version", grid.Core).Single(), Is.Not.EqualTo("0"), "the upgrade scripts are recorded");

            // The first administrator: Argon2id, every scope of the administrator template, its starting inventory, and the regions it owns.
            List<string> ids = Query("SELECT UUID FROM users WHERE username = 'Grid' AND lastname = 'Owner'", grid.Core);
            Assert.That(ids, Has.Count.EqualTo(1));
            Guid id = Guid.Parse(ids[0]);
            string hash = Query("SELECT passwordHash2 FROM users WHERE UUID = '" + id + "'", grid.Core).Single();
            Assert.That(hash, Does.StartWith("$argon2id$"));
            Assert.That(Query("SELECT COUNT(*) FROM inventoryfolders WHERE agentID = '" + id + "'", grid.Core).Single(), Is.EqualTo("22"), "the 21 of the skeleton and the default outfit's folder in My Outfits");
            Assert.That(Query("SELECT serial FROM avatarappearance WHERE owner = '" + id + "'", grid.Core).Single(), Is.EqualTo("1"), "dressed in the default outfit");
            Assert.That(Query("SELECT COUNT(*) FROM inventoryitems WHERE avatarID = '" + id + "'", grid.Core).Single(), Is.EqualTo("18"), "six wearables and their twelve links");
            Assert.That(result.Report.Steps.Single(s => s.Step == "first administrator: the default outfit").Outcome, Is.EqualTo(StepOutcome.Done));

            MySQLAdminAccess access = new MySQLAdminAccess(RootConnection(grid.Core));
            Assert.That(access.GrantsOf(id).Select(g => g.Scope), Is.EquivalentTo(AdminScopes.Administrator));
            Assert.That(access.GrantsOf(id).Select(g => g.Scope), Does.Contain(AdminScopes.AuthLogin), "it can log in to the API");

            MySQLUserData users = new MySQLUserData();
            users.Initialize(RootConnection(grid.Core));
            Assert.That(PasswordVerifier.Default.Check(users.GetUserByUUID(new LibreMetaverse.UUID(id)), AdminPassword).Accepted, Is.True);
            Assert.That(PasswordVerifier.Default.Check(users.GetUserByUUID(new LibreMetaverse.UUID(id)), "wrong password").Accepted, Is.False);

            string region = File.ReadAllText(Path.Combine(grid.Output, "config", "region-9000", "Regions", "region.toml"));
            Assert.That(region, Does.Contain("master_avatar_uuid = \"" + id + "\""));

            // The summary names secrets by name and shows no value of one.
            string summary = grid.Out.ToString();
            Assert.That(summary, Does.Contain("GRID_KEY").And.Contain("DATABASE_PASSWORD").And.Contain("never printed"));
            foreach (string value in EnvFile.Parse(File.ReadAllText(Path.Combine(grid.Output, "secrets", "secrets.env"))).Values)
                Assert.That(summary + grid.Error, Does.Not.Contain(value));
            Assert.That(summary + grid.Error, Does.Not.Contain(AdminPassword).And.Not.Contain(RootPassword));
        }

        [Test]
        public void AGridThatChoseNoDefaultOutfitHasAnAdministratorWithTheEmptyAppearance()
        {
            Grid grid = NewGrid();

            GridInitResult result = RunWithOutfit(grid, null);

            Assert.That(result.ExitCode, Is.EqualTo(0), grid.Error + "\n" + grid.Out);
            string id = Query("SELECT UUID FROM users WHERE username = 'Grid' AND lastname = 'Owner'", grid.Core).Single();
            Assert.That(Query("SELECT COUNT(*) FROM avatarappearance WHERE owner = '" + id + "'", grid.Core).Single(), Is.EqualTo("0"));
            Assert.That(Query("SELECT COUNT(*) FROM inventoryfolders WHERE agentID = '" + id + "'", grid.Core).Single(), Is.EqualTo("21"));
            Assert.That(result.Report.Steps.Single(s => s.Step == "first administrator: the default outfit").Outcome, Is.EqualTo(StepOutcome.Kept));
        }

        [Test]
        public void ALibraryThatIsNotThereIsAWarningAndTheRunStillFinishesWithTheAdministratorMade()
        {
            Grid grid = NewGrid();

            GridInitResult result = RunWithOutfit(grid, Shipped(Path.Combine(m_directory, "no-library", "Libraries.xml")));

            Assert.That(result.ExitCode, Is.EqualTo(0), grid.Error + "\n" + grid.Out);
            StepResult step = result.Report.Steps.Single(s => s.Step == "first administrator: the default outfit");
            Assert.That(step.Outcome, Is.EqualTo(StepOutcome.Warning));
            Assert.That(step.Detail, Does.Contain("[Library] default_outfit"));
            string id = Query("SELECT UUID FROM users WHERE username = 'Grid' AND lastname = 'Owner'", grid.Core).Single();
            Assert.That(Query("SELECT COUNT(*) FROM avatarappearance WHERE owner = '" + id + "'", grid.Core).Single(), Is.EqualTo("0"));
            Assert.That(Query("SELECT COUNT(*) FROM inventoryfolders WHERE agentID = '" + id + "'", grid.Core).Single(), Is.EqualTo("21"));
        }

        [Test]
        public void TheLimitedAccountMayReadAndWriteTheSchemasAndDoNothingElse()
        {
            Grid grid = NewGrid();
            Assert.That(Run(grid, Answers(grid, AdminPassword, RootPassword, ("website-schema", "site_" + grid.Suffix))).ExitCode, Is.EqualTo(0), grid.Error.ToString());
            Execute("CREATE DATABASE site_" + grid.Suffix);
            Execute("CREATE TABLE t (id INT PRIMARY KEY)", "site_" + grid.Suffix);

            List<string> grants = Query("SHOW GRANTS FOR '" + grid.User + "'@'%'");

            string dml = "GRANT SELECT, INSERT, UPDATE, DELETE ON `";
            Assert.That(grants, Has.Count.EqualTo(4), string.Join("\n", grants));
            Assert.That(grants, Has.Some.StartsWith("GRANT USAGE ON *.*"));
            Assert.That(grants.Where(g => g.StartsWith(dml, StringComparison.Ordinal)).Select(g => g.Substring(dml.Length, g.IndexOf('`', dml.Length) - dml.Length).Replace("\\_", "_")),
                Is.EquivalentTo(new[] { grid.Core, grid.Rdb, "site_" + grid.Suffix }));
            Assert.That(string.Join("\n", grants), Does.Not.Contain("GRANT OPTION").And.Not.Contain("ALL PRIVILEGES"));

            // What it can do ...
            string limited = LimitedConnection(grid, grid.Core);
            Assert.That(Query("SELECT COUNT(*) FROM users", connection: limited).Single(), Is.EqualTo("1"));
            using (MySqlConnection c = new MySqlConnection(limited))
            {
                c.Open();
                foreach (string sql in new[] { "INSERT INTO gridsettings (name, value) VALUES ('probe', '1')", "UPDATE gridsettings SET value = '2' WHERE name = 'probe'", "DELETE FROM gridsettings WHERE name = 'probe'" })
                    using (MySqlCommand command = new MySqlCommand(sql, c))
                        Assert.That(command.ExecuteNonQuery(), Is.EqualTo(1), sql);
            }

            // ... and what it cannot: change tables, create or drop, read the account list or the system schema, grant, or touch another schema.
            using (MySqlConnection c = new MySqlConnection(limited))
            {
                c.Open();
                foreach (string sql in new[]
                {
                    "CREATE TABLE evil (id INT)", "DROP TABLE gridsettings", "ALTER TABLE users ADD COLUMN x INT", "CREATE INDEX probe_ix ON users (email)", "TRUNCATE TABLE gridsettings",
                    "SELECT * FROM mysql.user", "GRANT ALL ON *.* TO '" + grid.User + "'@'%'", "CREATE USER 'other'@'%'", "DROP DATABASE " + grid.Rdb, "CREATE DATABASE other_" + grid.Suffix,
                    "SELECT * FROM " + grid.Rdb + ".prims LIMIT 1 INTO OUTFILE '/tmp/x'",
                })
                {
                    using MySqlCommand command = new MySqlCommand(sql, c);
                    Assert.Throws<MySqlException>(() => command.ExecuteNonQuery(), sql + " must be refused");
                }
            }

            // The website schema is granted the same four, and no more.
            using (MySqlConnection c = new MySqlConnection(LimitedConnection(grid, "site_" + grid.Suffix)))
            {
                c.Open();
                using MySqlCommand insert = new MySqlCommand("INSERT INTO t (id) VALUES (1)", c);
                Assert.That(insert.ExecuteNonQuery(), Is.EqualTo(1));
                using MySqlCommand drop = new MySqlCommand("DROP TABLE t", c);
                Assert.Throws<MySqlException>(() => drop.ExecuteNonQuery());
            }
        }

        [Test]
        public void AnUnderscoreInASchemaNameIsNotAWildcardInTheGrant()
        {
            // GRANT ... ON `rdb_x`.* matches `rdbXx` unless the underscore is escaped: a sibling schema the account must have no access to.
            Grid grid = NewGrid();
            Assert.That(Run(grid, Answers(grid)).ExitCode, Is.EqualTo(0), grid.Error.ToString());
            string sibling = grid.Rdb.Replace('_', 'X');
            Execute("CREATE DATABASE " + sibling);
            Execute("CREATE TABLE secret (id INT)", sibling);
            Execute("INSERT INTO secret VALUES (1)", sibling);

            using MySqlConnection c = new MySqlConnection(LimitedConnection(grid, grid.Core));
            c.Open();
            using MySqlCommand read = new MySqlCommand("SELECT * FROM " + sibling + ".secret", c);
            Assert.Throws<MySqlException>(() => read.ExecuteScalar(), "the account reads a schema it was never granted");
        }

        private void Execute(string sql, string database = null)
        {
            using MySqlConnection c = new MySqlConnection(RootConnection(database));
            c.Open();
            using MySqlCommand command = new MySqlCommand(sql, c);
            command.ExecuteNonQuery();
        }

        [Test]
        public void ASecondRunChangesNothingAndSaysWhatItKept()
        {
            Grid grid = NewGrid();
            Assert.That(Run(grid, Answers(grid)).ExitCode, Is.EqualTo(0), grid.Error.ToString());
            Dictionary<string, string> before = Snapshot(grid.Output);
            string secrets = File.ReadAllText(Path.Combine(grid.Output, "secrets", "secrets.env"));
            string users = Query("SELECT GROUP_CONCAT(UUID, passwordHash2) FROM users", grid.Core).Single();
            string grants = string.Join("|", Query("SHOW GRANTS FOR '" + grid.User + "'@'%'"));

            // The second run does not need the new administrator's password (the account exists) and may be given a different one: it is not used.
            GridInitResult second = Run(grid, Answers(grid, adminPassword: null));

            Assert.That(second.ExitCode, Is.EqualTo(0), grid.Error + "\n" + grid.Out);
            Assert.That(Snapshot(grid.Output), Is.EqualTo(before), "every file is as it was, and nothing is added (no .bak, no temporary file)");
            Assert.That(File.ReadAllText(Path.Combine(grid.Output, "secrets", "secrets.env")), Is.EqualTo(secrets));
            Assert.That(second.Report.Files.Select(f => f.Outcome), Has.All.EqualTo(FileOutcome.Unchanged));
            Assert.That(second.Report.Steps.Where(s => s.Step.StartsWith("database: the", StringComparison.Ordinal) || s.Step.StartsWith("first administrator", StringComparison.Ordinal)).Select(s => s.Outcome), Has.All.EqualTo(StepOutcome.Kept).Or.EqualTo(StepOutcome.Done));
            Assert.That(second.Report.Steps.Where(s => s.Outcome == StepOutcome.Done).Select(s => s.Step), Has.All.Contain("can read the core schema"),
                "nothing but the read-only check does anything the second time: " + string.Join("\n", second.Report.Steps.Select(s => s.Outcome + " " + s.Step)));
            Assert.That(Query("SELECT GROUP_CONCAT(UUID, passwordHash2) FROM users", grid.Core).Single(), Is.EqualTo(users));
            Assert.That(string.Join("|", Query("SHOW GRANTS FOR '" + grid.User + "'@'%'")), Is.EqualTo(grants));
            Assert.That(grid.Out.ToString(), Does.Contain("kept").And.Contain("unchanged"));
        }

        private static Dictionary<string, string> Snapshot(string directory) =>
            Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(directory, f), f => File.ReadAllText(f));

        [Test]
        public void ADryRunMakesNoConnectionAndChangesNothing()
        {
            Grid grid = NewGrid();
            // A port nothing listens on, and no password: a dry run needs neither.
            GridAnswers answers = Answers(grid, AdminPassword, null, ("database-port", "1"), ("dry-run", "true"));

            GridInitResult result = Run(grid, answers);

            Assert.That(result.ExitCode, Is.EqualTo(0), grid.Error.ToString());
            Assert.That(Directory.Exists(grid.Output), Is.False);
            Assert.That(Query("SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name = '" + grid.Core + "'").Single(), Is.EqualTo("0"));
            Assert.That(grid.Out.ToString(), Does.Contain("dry run").And.Contain("would write").And.Contain("would").And.Contain(grid.User));

            GridAnswers dry = Answers(grid, AdminPassword, RootPassword, ("dry-run", "true"));
            Assert.That(Run(grid, dry).ExitCode, Is.EqualTo(0));
            Assert.That(Directory.Exists(grid.Output), Is.False);
            Assert.That(Query("SELECT COUNT(*) FROM mysql.user WHERE User = '" + grid.User + "'").Single(), Is.EqualTo("0"));
        }

        [Test]
        public void AWrongAdministratorPasswordLeavesNothingBehindNotEvenTheOutputDirectory()
        {
            Grid grid = NewGrid();

            GridInitResult result = Run(grid, Answers(grid, rootPassword: "not the password"));

            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(grid.Error.ToString(), Does.Contain("Unable to connect to the database").And.Contain("Nothing was changed"));
            Assert.That(grid.Error.ToString(), Does.Not.Contain("not the password"));
            Assert.That(Directory.Exists(grid.Output), Is.False, "no file, no directory");
            Assert.That(Query("SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name = '" + grid.Core + "'").Single(), Is.EqualTo("0"));
            Assert.That(Query("SELECT COUNT(*) FROM mysql.user WHERE User = '" + grid.User + "'").Single(), Is.EqualTo("0"));
        }

        [Test]
        public void ALimitedAccountThatExistsWithAPasswordNobodyKnowsStopsTheRunBeforeAnythingIsWritten()
        {
            Grid grid = NewGrid();
            Execute("CREATE USER '" + grid.User + "'@'%' IDENTIFIED BY 'somebody-elses-password'");

            GridInitResult result = Run(grid, Answers(grid));

            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(grid.Error.ToString(), Does.Contain("already exists").And.Contain("never changes an account's password").And.Contain("Nothing was changed"));
            Assert.That(Directory.Exists(grid.Output), Is.False);
            Assert.That(Query("SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name = '" + grid.Core + "'").Single(), Is.EqualTo("0"));

            // Given its password, the run keeps the account, grants it, and does not change the password.
            GridInitResult given = Run(grid, GridAnswersWithLimitedPassword(grid, "somebody-elses-password"));
            Assert.That(given.ExitCode, Is.EqualTo(0), grid.Error.ToString());
            Assert.That(given.Report.Steps.Single(s => s.Step.StartsWith("database: limited account", StringComparison.Ordinal)).Outcome, Is.EqualTo(StepOutcome.Kept));
            Assert.That(Query("SELECT COUNT(*) FROM users", connection: LimitedConnection(grid, grid.Core)).Single(), Is.EqualTo("1"));
        }

        [Test]
        public void AnExistingLimitedAccountWithMorePrivilegesIsWarnedAboutAndNeverCalledNothingElse()
        {
            Grid grid = NewGrid();
            Execute("CREATE USER '" + grid.User + "'@'%' IDENTIFIED BY 'known-password-1'");
            Execute("GRANT FILE ON *.* TO '" + grid.User + "'@'%' WITH GRANT OPTION");
            Execute("GRANT SELECT ON mysql.* TO '" + grid.User + "'@'%'");

            GridInitResult result = Run(grid, GridAnswersWithLimitedPassword(grid, "known-password-1"));

            Assert.That(result.ExitCode, Is.EqualTo(0), grid.Error.ToString());
            StepResult step = result.Report.Steps.Single(s => s.Step.StartsWith("database: limited account", StringComparison.Ordinal));
            Assert.That(step.Outcome, Is.EqualTo(StepOutcome.Warning));
            Assert.That(string.Join("\n", step.Lines), Does.Contain("FILE").And.Contain("`mysql`"));
            Assert.That(step.Detail, Does.Not.Contain("nothing else"));
            Assert.That(grid.Out.ToString(), Does.Contain("it also holds").And.Not.Contain("and nothing else"));
        }

        [Test]
        public void ASuppliedLimitedPasswordThatTheServerRefusesIsAFailure()
        {
            Grid grid = NewGrid();
            Execute("CREATE USER '" + grid.User + "'@'%' IDENTIFIED BY 'the-real-password-1'");

            GridInitResult result = Run(grid, GridAnswersWithLimitedPassword(grid, "a-wrong-password-1"));

            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(grid.Error.ToString(), Does.Contain("refused the password").And.Not.Contain("a-wrong-password-1").And.Not.Contain("the-real-password-1"));
        }

        private GridAnswers GridAnswersWithLimitedPassword(Grid grid, string password)
        {
            GridAnswers a = Answers(grid);
            // Rebuilt with the secret input; the helper above does not take one.
            AnswerSet set = AnswerSet.WithDefaults();
            foreach ((string name, string value) in new[]
            {
                ("database-host", m_container.Hostname), ("database-port", Port.ToString()), ("schema", grid.Core), ("rdb-schema", grid.Rdb), ("limited-user", grid.User),
                ("whip-host", "whip.example.org"), ("admin-name", "Grid Owner"), ("output", grid.Output), ("emit", "systemd"), ("limited-user-host", "%"),
            })
                set.Set(name, value);
            return GridAnswers.From(set, new SecretInputs { DatabaseAdminPassword = RootPassword, AdminPassword = AdminPassword, WhipPassword = "whip-password-1", LimitedUserPassword = password });
        }

        [Test]
        public void AnAdministratorAccountThatExistsIsKeptItsPasswordIsNotChangedAndItStillGetsTheRole()
        {
            Grid first = NewGrid();
            Assert.That(Run(first, Answers(first)).ExitCode, Is.EqualTo(0), first.Error.ToString());
            Guid id = Guid.Parse(Query("SELECT UUID FROM users WHERE username = 'Grid'", first.Core).Single());
            string hash = Query("SELECT passwordHash2 FROM users WHERE UUID = '" + id + "'", first.Core).Single();
            Execute("DELETE FROM adminapi_account_scopes WHERE userId = '" + id + "'", first.Core);

            // The same database, a new output directory, a different password: the account is the one that exists.
            Grid again = new Grid { Suffix = first.Suffix, Output = Path.Combine(m_directory, "again-" + first.Suffix) };
            Execute("DROP USER '" + first.User + "'@'%'");
            GridInitResult result = Run(again, Answers(again, "a different password", RootPassword, ("allow-existing-grid", "true"), ("promote-existing", "true")));

            Assert.That(result.ExitCode, Is.EqualTo(0), again.Error.ToString());
            Assert.That(Query("SELECT passwordHash2 FROM users WHERE UUID = '" + id + "'", first.Core).Single(), Is.EqualTo(hash), "the password was not changed");
            Assert.That(Query("SELECT COUNT(*) FROM users WHERE username = 'Grid'", first.Core).Single(), Is.EqualTo("1"));
            Assert.That(new MySQLAdminAccess(RootConnection(first.Core)).GrantsOf(id).Select(g => g.Scope), Is.EquivalentTo(AdminScopes.Administrator));
            Assert.That(File.ReadAllText(Path.Combine(again.Output, "config", "region-9000", "Regions", "region.toml")), Does.Contain(id.ToString()));
        }

        [Test]
        public void AnExistingAccountIsNotPromotedWithoutPromoteExistingAndAnExistingGridNeedsItsOwnFlag()
        {
            Grid first = NewGrid();
            Assert.That(Run(first, Answers(first)).ExitCode, Is.EqualTo(0), first.Error.ToString());
            Guid id = Guid.Parse(Query("SELECT UUID FROM users WHERE username = 'Grid'", first.Core).Single());
            Execute("DELETE FROM adminapi_account_scopes WHERE userId = '" + id + "'", first.Core);
            Execute("DROP USER '" + first.User + "'@'%'");

            // Users in the database and no secrets file here: the generated grid key would not match the running grid.
            Grid second = new Grid { Suffix = first.Suffix, Output = Path.Combine(m_directory, "second-" + first.Suffix) };
            GridInitResult noGridFlag = Run(second, Answers(second));
            Assert.That(noGridFlag.ExitCode, Is.EqualTo(2));
            Assert.That(second.Error.ToString(), Does.Contain("--allow-existing-grid").And.Contain("nothing was done"));
            Assert.That(Directory.Exists(second.Output), Is.False);

            // The account exists and does not hold the template: promoting it is a decision.
            GridInitResult noPromote = Run(second, Answers(second, AdminPassword, RootPassword, ("allow-existing-grid", "true")));
            Assert.That(noPromote.ExitCode, Is.EqualTo(2));
            Assert.That(second.Error.ToString(), Does.Contain("--promote-existing").And.Contain("nothing was done"));
            Assert.That(Directory.Exists(second.Output), Is.False);
            Assert.That(new MySQLAdminAccess(RootConnection(first.Core)).GrantsOf(id), Is.Empty, "nothing was granted");

            GridInitResult promoted = Run(second, Answers(second, AdminPassword, RootPassword, ("allow-existing-grid", "true"), ("promote-existing", "true")));
            Assert.That(promoted.ExitCode, Is.EqualTo(0), second.Error.ToString());
            Assert.That(promoted.Report.Steps.Single(x => x.Step.Contains("administrator role template")).Outcome, Is.EqualTo(StepOutcome.Warning));
            Assert.That(second.Out.ToString(), Does.Contain("[ADMIN API]").And.Contain("access.grant"), "the audit lines of the grants are in the summary");
            Assert.That(new MySQLAdminAccess(RootConnection(first.Core)).GrantsOf(id).Select(g => g.Scope), Is.EquivalentTo(AdminScopes.Administrator));
        }

        [Test]
        public void AHalfLoadedSchemaIsRefusedBeforeAnythingIsWrittenAndACompleteOneStillIsLeftAlone()
        {
            Grid grid = NewGrid();
            // An interrupted load: a database with a table or two of the dump and not the rest.
            Execute("CREATE DATABASE " + grid.Core);
            Execute("CREATE TABLE users (UUID varchar(36))", grid.Core);
            Execute("CREATE TABLE regions (uuid varchar(36))", grid.Core);

            GridInitResult result = Run(grid, Answers(grid));

            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(grid.Error.ToString(), Does.Contain("has 2 tables but not all of a core schema's").And.Contain("never drops a schema").And.Contain("Nothing was changed"));
            Assert.That(Directory.Exists(grid.Output), Is.False);
            Assert.That(Query("SELECT COUNT(*) FROM mysql.user WHERE User = '" + grid.User + "'").Single(), Is.EqualTo("0"));
            Assert.That(Query("SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = '" + grid.Core + "'").Single(), Is.EqualTo("2"), "nothing was loaded over it");

            // Once it is dropped the same command makes a complete one, and a rerun leaves a complete schema alone.
            Execute("DROP DATABASE " + grid.Core);
            Assert.That(Run(grid, Answers(grid)).ExitCode, Is.EqualTo(0), grid.Error.ToString());
            Assert.That(Run(grid, Answers(grid, null)).ExitCode, Is.EqualTo(0), grid.Error.ToString());
        }

        [Test]
        public void ANewAdministratorWithNoPasswordGivenAndNoTerminalIsAProblemFoundBeforeAnythingIsWritten()
        {
            Grid grid = NewGrid();

            GridInitResult result = Run(grid, Answers(grid, adminPassword: null));

            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(grid.Error.ToString(), Does.Contain("password"));
            Assert.That(Directory.Exists(grid.Output), Is.False);
            Assert.That(Query("SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name = '" + grid.Core + "'").Single(), Is.EqualTo("0"));
        }
    }
}
