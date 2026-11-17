using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Data;
using Halcyon.Security;
using NUnit.Framework;
using static Halcyon.IntegrationTests.OfflineTestSupport;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The view <c>im_account_state</c> (core upgrade 10, review of session B, finding 1b): the bridge reads a resident's name and whether the grid's own rule calls the account blocked from this
    /// view, and never the <c>users</c> table, so its database account holds no grant on password hashes, salts or email addresses. The view must say <b>exactly</b> what
    /// <see cref="PasswordVerifier.IsBlocked(string, string, string)"/> says, for every form of the two markers, so the test runs both over a table of rows and asserts they agree: case, trailing
    /// space, accents, empty and null fields, upgraded and legacy accounts.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class ImAccountStateViewTests
    {
        // hash, salt, email (null is a NULL column), and the rule's answer, written out so a change to the rule fails here and not only the parity.
        private static readonly (string Name, string Hash, string Salt, string Email, bool Blocked)[] Rows =
        {
            ("an ordinary legacy account", "481d54e75f53379df619b4576030a101", "", "a@b.test", false),
            ("an ordinary account with a salt that is not the email", "481d54e75f53379df619b4576030a101", "saltsaltsalt", "a@b.test", false),
            ("NoPass", "NoPass", "", "a@b.test", true),
            ("NoPass with a salt that is something else", "NoPass", "other", "a@b.test", true),
            ("nopass in lower case", "nopass", "", "a@b.test", false),
            ("NOPASS in upper case", "NOPASS", "", "a@b.test", false),
            ("NoPass with a trailing space", "NoPass ", "", "a@b.test", false),
            ("a space before NoPass", " NoPass", "", "a@b.test", false),
            ("a prefix of NoPass", "NoPas", "", "a@b.test", false),
            ("the salt equals the email", "481d54e75f53379df619b4576030a101", "a@b.test", "a@b.test", true),
            ("the salt equals the email in another case", "481d54e75f53379df619b4576030a101", "A@B.TEST", "a@b.test", false),
            ("the salt equals the email but for a trailing space", "481d54e75f53379df619b4576030a101", "a@b.test ", "a@b.test", false),
            ("the email has a trailing space the salt lacks", "481d54e75f53379df619b4576030a101", "a@b.test", "a@b.test ", false),
            ("a salt of one space and an email of one space", "481d54e75f53379df619b4576030a101", " ", " ", true),
            ("an empty salt and an empty email", "481d54e75f53379df619b4576030a101", "", "", false),
            ("an empty salt and no email", "481d54e75f53379df619b4576030a101", "", null, false),
            ("a salt and no email", "481d54e75f53379df619b4576030a101", "a@b.test", null, false),
            ("the same accented text", "481d54e75f53379df619b4576030a101", "jürgen@b.test", "jürgen@b.test", true),
            ("accented in one and not the other", "481d54e75f53379df619b4576030a101", "jurgen@b.test", "jürgen@b.test", false),
            ("a different accent in each", "481d54e75f53379df619b4576030a101", "jürgen@b.test", "jùrgen@b.test", false),
            ("an upgraded account (a placeholder hash)", "0123456789abcdef0123456789abcdef", "", "a@b.test", false),
            ("an upgraded account blocked by the salt marker", "0123456789abcdef0123456789abcdef", "a@b.test", "a@b.test", true),
            ("an upgraded account blocked by NoPass", "NoPass", "", "a@b.test", true),
        };

        private static Guid Insert(string hash, string salt, string email, string first = "Im", string last = null)
        {
            Guid id = Guid.NewGuid();
            Sql("INSERT INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin, email, passwordHash2, passwordScheme, passwordMarker) VALUES ('" + id + "', '" + first + "', '"
                + (last ?? id.ToString().Substring(0, 8)) + "', '" + hash.Replace("'", "''") + "', '" + salt.Replace("'", "''") + "', 1, 1, " + (email == null ? "NULL" : "'" + email.Replace("'", "''") + "'") + ", NULL, NULL, NULL)");
            return id;
        }

        [Test]
        public async Task TheViewAgreesWithThePasswordVerifierOnEveryRow()
        {
            foreach ((string name, string hash, string salt, string email, bool blocked) in Rows)
            {
                Guid id = Insert(hash, salt, email);

                Assert.That(PasswordVerifier.IsBlocked(hash, salt, email), Is.EqualTo(blocked), "the table's own expectation is the verifier's: " + name);
                long view = Number("SELECT blocked FROM im_account_state WHERE UUID = '" + id + "'");
                Assert.That(view == 1, Is.EqualTo(PasswordVerifier.IsBlocked(hash, salt, email)), "the view and the verifier disagree: " + name);
            }

            await Task.CompletedTask;
        }

        [Test]
        public async Task TheViewHoldsOnlyTheIdTheNameWordsAndTheAnswer()
        {
            Guid id = Insert("481d54e75f53379df619b4576030a101", "", "a@b.test", "Zed", "Viewer" + Guid.NewGuid().ToString("N").Substring(0, 6));

            string[] columns = Text("SELECT GROUP_CONCAT(COLUMN_NAME ORDER BY ORDINAL_POSITION SEPARATOR ',') FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'im_account_state'").Split(',');

            Assert.That(columns, Is.EqualTo(new[] { "UUID", "username", "lastname", "blocked" }), "no hash, no salt, no email: a grant on the view reveals none of them");
            Assert.That(Text("SELECT username FROM im_account_state WHERE UUID = '" + id + "'"), Is.EqualTo("Zed"));
            await Task.CompletedTask;
        }

        [Test]
        public async Task TheBridgesStoreReadsAccountsThroughTheViewForEveryRow()
        {
            ImStore store = new ImStore(HalcyonDatabase.CoreConnectionString);
            foreach ((string name, string hash, string salt, string email, bool blocked) in Rows)
            {
                Guid id = Insert(hash, salt, email);

                AccountInfo account = await store.GetAccountAsync(id, CancellationToken.None);

                Assert.That(account.Blocked, Is.EqualTo(blocked), name);
                Assert.That(account.First, Is.EqualTo("Im"));
            }

            Assert.That(await store.GetAccountAsync(Guid.NewGuid(), CancellationToken.None), Is.Null);
        }

        [Test]
        public void ANarrowAccountCanReadTheViewAndNotTheTable()
        {
            // The grant the docs name: SELECT on the view and im_links, INSERT, UPDATE and DELETE on im_links, and nothing on users.
            string user = "imv" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string schema = Text("SELECT DATABASE()");
            Sql("CREATE USER '" + user + "'@'%' IDENTIFIED BY 'view-test-pw'");
            try
            {
                Sql("GRANT SELECT ON `" + schema + "`.im_account_state TO '" + user + "'@'%'");
                Sql("GRANT SELECT, INSERT, UPDATE, DELETE ON `" + schema + "`.im_links TO '" + user + "'@'%'");
                Guid id = Insert("NoPass", "", "a@b.test");
                string connection = HalcyonDatabase.CoreConnectionString;
                string narrow = System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(connection, "(?i)(User ID|Uid|User)=[^;]*", "User ID=" + user), "(?i)(Password|Pwd)=[^;]*", "Password=view-test-pw");

                using (MySqlConnector.MySqlConnection db = new MySqlConnector.MySqlConnection(narrow))
                {
                    db.Open();
                    using (MySqlConnector.MySqlCommand view = db.CreateCommand())
                    {
                        view.CommandText = "SELECT blocked FROM im_account_state WHERE UUID = '" + id + "'";
                        Assert.That(Convert.ToInt64(view.ExecuteScalar()), Is.EqualTo(1), "the view's definer reads users on the narrow account's behalf");
                    }

                    using (MySqlConnector.MySqlCommand table = db.CreateCommand())
                    {
                        table.CommandText = "SELECT passwordHash FROM users LIMIT 1";
                        MySqlConnector.MySqlException denied = Assert.Throws<MySqlConnector.MySqlException>(() => table.ExecuteScalar());
                        Assert.That(denied.ErrorCode, Is.EqualTo(MySqlConnector.MySqlErrorCode.TableAccessDenied));
                    }
                }
            }
            finally
            {
                Sql("DROP USER IF EXISTS '" + user + "'@'%'");
            }
        }
    }
}
