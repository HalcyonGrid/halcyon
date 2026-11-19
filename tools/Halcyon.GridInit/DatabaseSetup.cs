using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.Data.MySQL;
using Halcyon.Database;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Security;
using LibreMetaverse;
using MySqlConnector;

namespace Halcyon.GridInit
{
    public enum StepOutcome
    {
        Done,
        Kept,
        Would,
        Warning,
    }

    public sealed class StepResult
    {
        public string Step { get; init; }

        public StepOutcome Outcome { get; init; }

        public string Detail { get; init; }

        /// <summary>More lines to show under the step (the audit lines of a grant); never a secret.</summary>
        public IReadOnlyList<string> Lines { get; init; } = Array.Empty<string>();
    }

    /// <summary>A step failed. The message is safe to print: it names what failed and never a password (it may carry the database server's own error text, which names hosts and accounts and no secret).</summary>
    public sealed class GridInitException : Exception
    {
        public GridInitException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// What grid init does to the database, in order: the two schemas (hc-database's code, in this process, <c>--init --if-empty</c>: a schema that has tables is left alone), the limited
    /// account and its grants, the upgrade scripts (<c>--upgrade</c>, whatever exists: no list of them here), and the first administrator (the framework's user data layer and
    /// <c>MySQLAdminAccess</c>, the library behind <c>hc-database --access-apply</c>: direct database mode, no process of the grid needed). Every step is safe to repeat.
    ///
    /// <para><b>The database administrator's credential</b> is read from the environment, a file or a prompt by the caller, held here only as a connection string for the length of the run, and never
    /// written, logged or put in an exception. (hc-database is called with it as an argument in this process's memory, not on a command line another process could read.)</para>
    ///
    /// <para><b>The limited account</b> gets SELECT, INSERT, UPDATE and DELETE on the core schema, the region schema and, if asked, a website schema, and nothing else: no CREATE, ALTER, DROP,
    /// INDEX, TRIGGER, EXECUTE, FILE, GRANT OPTION, no global privilege. That is what the Compose test grid has run on since brief 26 (<c>deploy/compose/config/mysql/10-halcyon-user.sh</c>) and what docs/database.md states.</para>
    /// </summary>
    public sealed class DatabaseSetup
    {
        private static readonly Regex s_identifier = new Regex("^[A-Za-z][A-Za-z0-9_]{0,63}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_host = new Regex("^[A-Za-z0-9_.%:-]{1,60}\\z", RegexOptions.CultureInvariant);

        private readonly GridAnswers m_answers;
        private readonly string m_adminPassword;

        private readonly Halcyon.Data.DefaultOutfit m_outfit;

        /// <param name="outfit">What the first administrator is dressed in when its account is made; null dresses no one (see <see cref="OutfitFromEnvironment"/>).</param>
        public DatabaseSetup(GridAnswers answers, string databaseAdminPassword, Halcyon.Data.DefaultOutfit outfit = null)
        {
            m_answers = answers;
            m_adminPassword = databaseAdminPassword ?? string.Empty;
            m_outfit = outfit;
        }

        /// <summary>
        /// The default outfit as the user server would read it from its environment (<c>[Library] default_outfit</c>, <c>LibrariesXMLFile</c>, <c>LibraryName</c> as <c>HALCYON__LIBRARY__...</c> variables), the library
        /// being <c>./inventory/Libraries.xml</c> or the one beside the executable when the variable is not set. Null when the grid chose no default outfit.
        /// </summary>
        public static Halcyon.Data.DefaultOutfit OutfitFromEnvironment()
        {
            Halcyon.Configuration.IConfig library = new Halcyon.Configuration.EnvironmentConfigSource().Configs["Library"];
            string folder = Halcyon.Data.DefaultOutfit.ParseSetting(library);
            if (folder == null)
                return null;
            string file = library?.GetString("LibrariesXMLFile", null);
            if (string.IsNullOrEmpty(file))
            {
                file = Path.Combine("inventory", "Libraries.xml");
                if (!File.Exists(file))
                    file = Path.Combine(AppContext.BaseDirectory, "inventory", "Libraries.xml");
            }
            return Halcyon.Data.DefaultOutfit.FromLibraryFiles(file, library?.GetString("LibraryName", "Library") ?? "Library", folder);
        }

        public static IReadOnlyList<string> Grants => new[] { "SELECT", "INSERT", "UPDATE", "DELETE" };

        private MySqlConnection Open()
        {
            try
            {
                MySqlConnection connection = SchemaInstaller.Connect(m_answers.DatabaseHost, m_answers.DatabasePort, m_answers.DatabaseAdminUser, m_adminPassword, m_answers.AdminSslMode);
                ServerSupport.Require(connection);
                return connection;
            }
            catch (MySqlException e)
            {
                throw new GridInitException("Unable to connect to the database as " + m_answers.DatabaseAdminUser + " at " + m_answers.DatabaseHost + ":" + m_answers.DatabasePort.ToString(CultureInfo.InvariantCulture) + ": " + e.Message);
            }
            catch (InvalidOperationException e)
            {
                throw new GridInitException(e.Message);
            }
        }

        /// <summary>Connects as the administrator (and checks it is MySQL, not MariaDB) and says whether the limited account exists. Changes nothing: run before anything is written.</summary>
        public bool CheckConnectionAndLimitedAccount()
        {
            using MySqlConnection connection = Open();
            return LimitedAccountExists(connection);
        }

        private bool LimitedAccountExists(MySqlConnection connection)
        {
            try
            {
                using MySqlCommand command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM mysql.user WHERE User = @user AND Host = @host";
                command.Parameters.AddWithValue("@user", m_answers.LimitedUser);
                command.Parameters.AddWithValue("@host", m_answers.LimitedUserHost);
                return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
            }
            catch (MySqlException e)
            {
                throw new GridInitException("The database administrator cannot read the account list (mysql.user): " + e.Message);
            }
        }

        // ---- the schemas and the upgrade ---------------------------------------------------------------------------------------------------------------

        private int Tool(IEnumerable<string> arguments, out string output, out string error)
        {
            StringWriter o = new StringWriter(), e = new StringWriter();
            int code = Halcyon.Database.Program.Run(arguments.ToArray(), o, e);
            output = o.ToString();
            error = e.ToString();
            return code;
        }

        private IEnumerable<string> ConnectionArguments(string schema)
        {
            yield return "--host";
            yield return m_answers.DatabaseHost;
            yield return "--port";
            yield return m_answers.DatabasePort.ToString(CultureInfo.InvariantCulture);
            yield return "--user";
            yield return m_answers.DatabaseAdminUser;
            yield return "--password";
            yield return m_adminPassword;
            yield return "--schema";
            yield return schema;
            if (m_answers.AdminSslMode != null)
            {
                yield return "--ssl-mode";
                yield return m_answers.AdminSslMode;
            }
        }

        /// <summary>
        /// A schema that has some tables but not every table of its dump is a load that stopped half way (or a database that is not Halcyon's): "already has tables" must not be taken for "done".
        /// Returns one sentence for each such schema (empty when each is empty or complete). Changes nothing.
        /// </summary>
        public IReadOnlyList<string> IncompleteSchemas()
        {
            List<string> problems = new List<string>();
            using MySqlConnection connection = Open();
            foreach ((string schema, SchemaKind kind) in new[] { (m_answers.CoreSchema, SchemaKind.Core), (m_answers.RdbSchema, SchemaKind.Region) })
            {
                HashSet<string> have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT table_name FROM information_schema.tables WHERE table_schema = @schema";
                    command.Parameters.AddWithValue("@schema", schema);
                    using MySqlDataReader reader = command.ExecuteReader();
                    while (reader.Read())
                        have.Add(reader.GetString(0));
                }

                if (have.Count == 0)
                    continue;

                string[] missing = Regex.Matches(Schemas.Read(kind), "CREATE TABLE `([A-Za-z0-9_]+)`").Select(m => m.Groups[1].Value).Where(t => !have.Contains(t)).Distinct().ToArray();
                if (missing.Length > 0)
                    problems.Add("The schema " + schema + " has " + have.Count.ToString(CultureInfo.InvariantCulture) + " tables but not all of a " + (kind == SchemaKind.Core ? "core" : "region") + " schema's (missing "
                        + string.Join(", ", missing.Take(5)) + (missing.Length > 5 ? " and " + (missing.Length - 5).ToString(CultureInfo.InvariantCulture) + " more" : string.Empty) + "): a load that stopped half way, or a database that is not Halcyon's. Grid init never drops a schema: drop it yourself and run again.");
            }
            return problems;
        }

        public StepResult EnsureSchema(string schema, string type)
        {
            IReadOnlyList<string> incomplete = IncompleteSchemas().Where(p => p.StartsWith("The schema " + schema + " ", StringComparison.Ordinal)).ToList();
            if (incomplete.Count > 0)
                throw new GridInitException(incomplete[0]);

            string step = "the " + (type == "core" ? "core" : "region") + " schema " + schema;
            int code = Tool(new[] { "--init", "--if-empty", "--type", type }.Concat(ConnectionArguments(schema)), out string output, out string error);
            if (code != 0)
                throw new GridInitException("Could not create " + step + ": " + FirstLine(error));
            bool left = output.Contains("left as it is", StringComparison.Ordinal);
            return new StepResult { Step = "database: " + step, Outcome = left ? StepOutcome.Kept : StepOutcome.Done, Detail = left ? "already has tables: left as it is" : "created and loaded" };
        }

        public IReadOnlyList<StepResult> Upgrade()
        {
            List<StepResult> results = new List<StepResult>();
            foreach ((string schema, string type) in new[] { (m_answers.CoreSchema, "core"), (m_answers.RdbSchema, "rdb") })
            {
                int code = Tool(new[] { "--upgrade", "--type", type }.Concat(ConnectionArguments(schema)), out string output, out string error);
                if (code != 0)
                    throw new GridInitException("Could not upgrade the " + type + " schema " + schema + ": " + FirstLine(error));
                int applied = output.Split('\n').Count(l => l.StartsWith("Applied ", StringComparison.Ordinal));
                results.Add(new StepResult
                {
                    Step = "database: upgrade scripts of " + schema,
                    Outcome = applied == 0 ? StepOutcome.Kept : StepOutcome.Done,
                    Detail = applied == 0 ? "up to date" : applied.ToString(CultureInfo.InvariantCulture) + " applied",
                });
            }
            return results;
        }

        private static string FirstLine(string text)
        {
            string line = (text ?? string.Empty).Split('\n').FirstOrDefault(l => l.Trim().Length > 0) ?? "no message";
            return line.Trim();
        }

        // ---- the limited account ---------------------------------------------------------------------------------------------------------------------

        private static string Ident(string value)
        {
            if (!s_identifier.IsMatch(value))
                throw new GridInitException("A name that is not a plain identifier was about to be written into SQL: refused.");
            return value;
        }

        // In a GRANT's database name an unescaped underscore matches any one character (`halcyon_rdb` would also grant `halcyonXrdb`): written as \_ it is an underscore.

        private static string HostPart(string value)
        {
            if (!s_host.IsMatch(value))
                throw new GridInitException("A host that is not a plain host pattern was about to be written into SQL: refused.");
            return value;
        }

        /// <summary>
        /// Creates the limited account when it does not exist and grants it SELECT, INSERT, UPDATE and DELETE on the schemas. An account that exists keeps its password (the run never changes one) and is
        /// only granted again, which MySQL does idempotently.
        /// </summary>
        public StepResult EnsureLimitedAccount(string password)
        {
            if (!GridAnswers.IsSafeSecret(password))
                throw new GridInitException("The limited account's password has a character that cannot be written into SQL safely.");

            using MySqlConnection connection = Open();
            string account = "'" + Ident(m_answers.LimitedUser) + "'@'" + HostPart(m_answers.LimitedUserHost) + "'";
            bool existed = LimitedAccountExists(connection);
            try
            {
                if (!existed)
                    Execute(connection, "CREATE USER " + account + " IDENTIFIED BY '" + password + "'");

                foreach (string schema in new[] { m_answers.CoreSchema, m_answers.RdbSchema, m_answers.WebsiteSchema }.Where(s => s != null))
                    Execute(connection, "GRANT " + string.Join(", ", Grants) + " ON `" + Ident(schema).Replace("_", "\\_") + "`.* TO " + account);
            }
            catch (MySqlException e)
            {
                // The statement carries the password; the server's message may quote it. Say what failed and nothing of it.
                throw new GridInitException("Could not create or grant the limited account " + m_answers.LimitedUser + " (MySQL error " + ((int)e.ErrorCode).ToString(CultureInfo.InvariantCulture) + ").");
            }

            string where = string.Join(", ", new[] { m_answers.CoreSchema, m_answers.RdbSchema, m_answers.WebsiteSchema }.Where(s => s != null));
            string step = "database: limited account " + m_answers.LimitedUser + "@" + m_answers.LimitedUserHost;
            if (!existed)
                return new StepResult { Step = step, Outcome = StepOutcome.Done, Detail = "created; " + string.Join(", ", Grants) + " on " + where + " and nothing else" };

            // An account this run did not create may hold more than this run grants: say what, and never claim it holds nothing else.
            List<string> extra = ExtraPrivileges(connection, account);
            return new StepResult
            {
                Step = step,
                Outcome = extra.Count == 0 ? StepOutcome.Kept : StepOutcome.Warning,
                Detail = "exists (its password is kept); " + string.Join(", ", Grants) + " granted on " + where + "; "
                    + (extra.Count == 0 ? "no other privilege found on it" : extra.Count.ToString(CultureInfo.InvariantCulture) + " other grant(s) it already holds, which grid init did not make and does not remove"),
                Lines = extra.Select(e => "it also holds: " + e).ToArray(),
            };
        }

        /// <summary>The grants of the account beyond USAGE and the four privileges on exactly the schemas of this grid (the privilege list and the schema, never the account's text).</summary>
        private List<string> ExtraPrivileges(MySqlConnection connection, string account)
        {
            // SHOW GRANTS writes a schema name with its underscores escaped; an unescaped one in a grant is a wildcard and is not "exactly this schema".
            HashSet<string> expected = new HashSet<string>(
                new[] { m_answers.CoreSchema, m_answers.RdbSchema, m_answers.WebsiteSchema }.Where(s => s != null).Select(s => "GRANT SELECT, INSERT, UPDATE, DELETE ON `" + s.Replace("_", "\\_") + "`.*"), StringComparer.Ordinal);
            List<string> extra = new List<string>();
            using MySqlCommand command = connection.CreateCommand();
            command.CommandText = "SHOW GRANTS FOR " + account;
            using MySqlDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                string grant = reader.GetString(0);
                int to = grant.IndexOf(" TO ", StringComparison.Ordinal);
                string what = to > 0 ? grant.Substring(0, to) : "an unrecognised grant";
                if (what == "GRANT USAGE ON *.*" || expected.Contains(what))
                    continue;
                extra.Add(what.Length > 200 ? what.Substring(0, 200) : what);
            }
            return extra;
        }

        private static void Execute(MySqlConnection connection, string sql)
        {
            using MySqlCommand command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        /// <summary>Connects as the limited account with its password and reads one row of the core schema: a warning when it cannot (a host part narrower than this machine, a firewall), never a failure.</summary>
        public StepResult VerifyLimitedAccount(string password, bool suppliedNow)
        {
            try
            {
                MySqlConnectionStringBuilder builder = new MySqlConnectionStringBuilder
                {
                    Server = m_answers.DatabaseHost, Port = (uint)m_answers.DatabasePort, UserID = m_answers.LimitedUser, Password = password, Database = m_answers.CoreSchema, Pooling = false,
                    SslMode = m_answers.AdminSslMode == null ? MySqlSslMode.Preferred : Enum.Parse<MySqlSslMode>(m_answers.AdminSslMode),
                };
                using MySqlConnection connection = new MySqlConnection(builder.ConnectionString);
                connection.Open();
                using MySqlCommand command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM users";
                command.ExecuteScalar();
                return new StepResult { Step = "database: the limited account can read the core schema", Outcome = StepOutcome.Done, Detail = "checked from this machine" };
            }
            catch (MySqlException e)
            {
                // A password the operator gave this run that the server refuses is a failure (the grid would not start); one generated or kept may only be a host part that does not include this machine.
                if (suppliedNow && e.ErrorCode == MySqlErrorCode.AccessDenied)
                    throw new GridInitException("The limited account " + m_answers.LimitedUser + "@" + m_answers.LimitedUserHost + " refused the password given for it (MySQL error 1045): it is wrong, or the account's host part does not include this machine.");
                return new StepResult
                {
                    Step = "database: the limited account can read the core schema",
                    Outcome = StepOutcome.Warning,
                    Detail = "could not be checked from this machine (MySQL error " + ((int)e.ErrorCode).ToString(CultureInfo.InvariantCulture) + "): the account's host part " + m_answers.LimitedUserHost + " may not include this machine; the grid's processes connect from where it does",
                };
            }
        }

        // ---- the first administrator -----------------------------------------------------------------------------------------------------------------

        private string AdminConnection()
        {
            return new MySqlConnectionStringBuilder
            {
                Server = m_answers.DatabaseHost, Port = (uint)m_answers.DatabasePort, UserID = m_answers.DatabaseAdminUser, Password = m_adminPassword, Database = m_answers.CoreSchema, Pooling = false,
                SslMode = m_answers.AdminSslMode == null ? MySqlSslMode.Preferred : Enum.Parse<MySqlSslMode>(m_answers.AdminSslMode),
            }.ConnectionString;
        }

        /// <summary>How many accounts the core schema has (0 when it or its users table does not exist yet).</summary>
        public long CountAccounts()
        {
            try
            {
                using MySqlConnection connection = new MySqlConnection(AdminConnection());
                connection.Open();
                using MySqlCommand command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM users";
                return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.UnknownDatabase || e.ErrorCode == MySqlErrorCode.NoSuchTable)
            {
                return 0;
            }
            catch (MySqlException e)
            {
                throw new GridInitException("Could not count the accounts: " + e.Message);
            }
        }

        /// <summary>Whether the account already holds every scope of the administrator template.</summary>
        public bool HoldsAdministratorTemplate(Guid id)
        {
            MySQLAdminAccess access = new MySQLAdminAccess(AdminConnection());
            HashSet<string> held = new HashSet<string>(access.GrantsOf(id).Select(g => g.Scope), StringComparer.Ordinal);
            return AdminScopes.Administrator.All(held.Contains);
        }

        /// <summary>The id of the account of that name, or null (also when the core schema or its users table does not exist yet: nothing to find).</summary>
        public Guid? FindAccount(string first, string last)
        {
            try
            {
                using MySqlConnection connection = new MySqlConnection(AdminConnection());
                connection.Open();
                using MySqlCommand command = connection.CreateCommand();
                command.CommandText = "SELECT UUID FROM users WHERE username = @first AND lastname = @last";
                command.Parameters.AddWithValue("@first", first);
                command.Parameters.AddWithValue("@last", last);
                object found = command.ExecuteScalar();
                return found != null && Guid.TryParse(Convert.ToString(found, CultureInfo.InvariantCulture), out Guid id) ? id : null;
            }
            catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.UnknownDatabase || e.ErrorCode == MySqlErrorCode.NoSuchTable)
            {
                return null;
            }
            catch (MySqlException e)
            {
                throw new GridInitException("Could not look for the account " + first + " " + last + ": " + e.Message);
            }
        }

        /// <summary>
        /// The first administrator: the account is made through the framework's user data layer (the same fields and the same Argon2id hashing as the console's <c>create user</c> and the API's
        /// <c>POST /v1/users</c>) when no account has that name, with its starting inventory; an account that exists is left as it is (its password is not changed). Then the <c>administrator</c> role
        /// template is applied with <c>hc-database --access-apply</c>'s code, which grants each scope the account lacks and nothing else. A login with <c>halcyon-admin login</c> is all that is left.
        /// </summary>
        public IReadOnlyList<StepResult> EnsureAdministrator(string password, out Guid id)
        {
            List<StepResult> results = new List<StepResult>();
            string name = m_answers.AdminFirstName + " " + m_answers.AdminLastName;
            string connect = AdminConnection();

            MySQLUserData users = new MySQLUserData();
            try
            {
                users.Initialize(connect);
            }
            catch (Exception e) when (e is InvalidOperationException || e is MySqlException)
            {
                throw new GridInitException("The core schema is not ready for accounts: " + FirstLine(e.Message));
            }

            UserProfileData existing = users.GetUserByName(m_answers.AdminFirstName, m_answers.AdminLastName);
            bool promotedExisting = existing != null && !HoldsAdministratorTemplate(existing.ID.Guid);
            if (existing != null)
            {
                id = existing.ID.Guid;
                results.Add(new StepResult { Step = "first administrator: the account " + name, Outcome = StepOutcome.Kept, Detail = "exists (id " + id + "; its password is not changed)" });
            }
            else
            {
                if (!AccountRules.IsValidPassword(password))
                    throw new GridInitException("The first administrator's password must be 8 to 128 characters with no control character.");

                UUID uuid = UUID.Random();
                PasswordVerifier.Default.HashNewPassword(password, out string phc, out string placeholder);
                UserProfileData user = new UserProfileData
                {
                    HomeLocation = new Vector3(128, 128, 100),
                    ID = uuid,
                    FirstName = m_answers.AdminFirstName,
                    SurName = m_answers.AdminLastName,
                    PasswordHash = placeholder,
                    PasswordSalt = string.Empty,
                    PasswordHash2 = phc,
                    PasswordScheme = 1,
                    PasswordMarker = placeholder,
                    Created = Util.UnixTimeSinceEpoch(),
                    HomeLookAt = new Vector3(100, 100, 100),
                    HomeRegionX = (uint)m_answers.RegionLocationX,
                    HomeRegionY = (uint)m_answers.RegionLocationY,
                    Email = m_answers.AdminEmail ?? string.Empty,
                };

                users.AddNewUserProfile(user);
                if (users.GetUserByUUID(uuid) == null)
                    throw new GridInitException("The account " + name + " could not be created (the user data layer stored nothing; see its log).");
                id = uuid.Guid;

                string inventory = "its starting inventory was made";
                StepOutcome outcome = StepOutcome.Done;
                StepResult outfitStep = null;
                try
                {
                    MySqlInventoryStorage storage = new MySqlInventoryStorage(connect);
                    foreach (InventoryFolderBase folder in Halcyon.Data.InventorySkeleton.Create(uuid))
                        storage.CreateFolder(folder);
                    outfitStep = DressAdministrator(uuid, name, users, storage);
                }
                catch (Exception e) when (e is InventoryStorageException || e is MySqlException)
                {
                    inventory = "its inventory could not be made; its first login builds it";
                    outcome = StepOutcome.Warning;
                }

                results.Add(new StepResult { Step = "first administrator: the account " + name, Outcome = outcome, Detail = "created (id " + id + "); " + inventory });
                if (outfitStep != null)
                    results.Add(outfitStep);
            }

            int code = Tool(new[] { "--access-apply", "administrator", "--account", name }.Concat(ConnectionArguments(m_answers.CoreSchema)), out string output, out string error);
            if (code != 0)
                throw new GridInitException("Could not give " + name + " the administrator role: " + FirstLine(error));
            int granted = ParseGranted(output);
            string[] audit = output.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("[ADMIN API]", StringComparison.Ordinal) && !l.EndsWith("already held", StringComparison.Ordinal)).ToArray();
            results.Add(new StepResult
            {
                Step = "first administrator: the administrator role template applied",
                Outcome = granted == 0 ? StepOutcome.Kept : promotedExisting ? StepOutcome.Warning : StepOutcome.Done,
                Detail = granted == 0 ? "every scope of the template is already held" : granted.ToString(CultureInfo.InvariantCulture) + " scopes granted" + (promotedExisting ? " to an account that existed and did not hold them (--promote-existing)" : string.Empty),
                Lines = audit,
            });
            return results;
        }

        /// <summary>
        /// Dresses the account just made in the default outfit, through the code the user server uses for every account it makes; a grid that chose no outfit says so and nothing else is written. Never
        /// fails the run: an account that cannot be dressed is a warning and starts with the empty appearance.
        /// </summary>
        private StepResult DressAdministrator(UUID uuid, string name, MySQLUserData users, MySqlInventoryStorage storage)
        {
            string step = "first administrator: the default outfit";
            if (m_outfit == null)
                return new StepResult { Step = step, Outcome = StepOutcome.Kept, Detail = "none ([Library] default_outfit is empty): the account starts with the empty appearance" };

            Halcyon.Data.DefaultOutfitResult result = m_outfit.Apply(uuid, storage, users.GetUserAppearance, users.UpdateUserAppearance);
            switch (result.Outcome)
            {
                case Halcyon.Data.DefaultOutfitOutcome.Applied:
                    return new StepResult { Step = step, Outcome = StepOutcome.Done, Detail = result.ItemsCopied + " items from the library folder \"" + m_outfit.FolderPath + "\" worn by " + name };
                case Halcyon.Data.DefaultOutfitOutcome.AlreadyDressed:
                    return new StepResult { Step = step, Outcome = StepOutcome.Kept, Detail = "the account already had an appearance or a worn item" };
                default:
                    return new StepResult { Step = step, Outcome = StepOutcome.Warning, Detail = "the account is not dressed (it starts with the empty appearance): " + result.Message
                        + " Run grid init where the library is (a directory with inventory/Libraries.xml) or set HALCYON__LIBRARY__LIBRARIESXMLFILE." };
            }
        }

        private static int ParseGranted(string output)
        {
            Match m = Regex.Match(output, "Applied the template administrator to account [0-9a-f-]+: (\\d+) granted");
            return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }
    }
}
