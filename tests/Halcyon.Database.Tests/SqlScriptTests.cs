using System.Linq;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    [TestFixture]
    public class SqlScriptTests
    {
        [Test]
        public void StatementsAreSplitAtSemicolons()
        {
            Assert.That(SqlScript.Split("SELECT 1; SELECT 2;\nSELECT 3"), Is.EqualTo(new[] { "SELECT 1", "SELECT 2", "SELECT 3" }));
        }

        [Test]
        public void EmptyStatementsAndWhiteSpaceAreDropped()
        {
            Assert.That(SqlScript.Split(";;\n  \n;SELECT 1;\n\n"), Is.EqualTo(new[] { "SELECT 1" }));
        }

        [Test]
        public void ADelimiterLineChangesWhereStatementsEnd()
        {
            string sql = "DELIMITER ;;\nCREATE TRIGGER t\nBEGIN\n  SET x = 1;\n  SET y = 2;\nEND;;\nDELIMITER ;\nSELECT 1;\n";

            string[] statements = SqlScript.Split(sql).ToArray();

            Assert.That(statements, Has.Length.EqualTo(2));
            Assert.That(statements[0], Does.StartWith("CREATE TRIGGER t").And.Contain("SET x = 1;").And.Contain("SET y = 2;").And.EndWith("END"));
            Assert.That(statements[1], Is.EqualTo("SELECT 1"));
        }

        [Test]
        public void TheDelimiterKeywordIsCaseInsensitive()
        {
            Assert.That(SqlScript.Split("delimiter $$\nSELECT 1; SELECT 2$$\ndelimiter ;\nSELECT 3;"),
                Is.EqualTo(new[] { "SELECT 1; SELECT 2", "SELECT 3" }));
        }

        [Test]
        public void ASemicolonInQuotedTextDoesNotEndAStatement()
        {
            string[] statements = SqlScript.Split("INSERT INTO t VALUES ('a;b', \"c;d\", `e;f`, 'it''s;', 'back\\';slash'); SELECT 1;").ToArray();

            Assert.That(statements, Has.Length.EqualTo(2));
            Assert.That(statements[0], Does.EndWith("'back\\';slash')"));
        }

        [Test]
        public void CommentsAreDroppedAndVersionedCommentsKept()
        {
            string sql = "-- a comment; with a semicolon\n/* plain; comment */ SELECT 1; # another;\n/*!40101 SET NAMES utf8 */;\nSELECT 2 -- trailing\n;";

            Assert.That(SqlScript.Split(sql), Is.EqualTo(new[] { "SELECT 1", "/*!40101 SET NAMES utf8 */", "SELECT 2" }));
        }

        [Test]
        public void ADashDashWithoutASpaceIsNotAComment()
        {
            Assert.That(SqlScript.Split("SELECT 5--3;"), Is.EqualTo(new[] { "SELECT 5--3" }));
        }

        [Test]
        public void ACommentOnlyStatementIsNotSent()
        {
            Assert.That(SqlScript.Split("/* nothing */;\n-- nothing\n;"), Is.Empty);
        }

        [Test]
        public void UnterminatedQuotedTextIsAnError()
        {
            Assert.Throws<System.FormatException>(() => SqlScript.Split("SELECT 'abc;"));
        }

        [Test]
        public void DelimiterWithoutAnArgumentIsAnError()
        {
            Assert.Throws<System.FormatException>(() => SqlScript.Split("DELIMITER \nSELECT 1;"));
        }

        [TestCase(SchemaKind.Core, 65)]
        [TestCase(SchemaKind.Region, 12)]
        public void TheEmbeddedDumpsSplitIntoTheirTables(SchemaKind kind, int tables)
        {
            string[] statements = SqlScript.Split(Schemas.Read(kind)).ToArray();

            Assert.That(statements.Count(s => s.StartsWith("CREATE TABLE")), Is.EqualTo(tables));
            Assert.That(statements, Has.None.Empty);
            Assert.That(statements.Count(s => s.StartsWith("CREATE TABLE")) + statements.Count(s => s.StartsWith("DROP TABLE")), Is.GreaterThanOrEqualTo(tables));
        }

        [Test]
        public void TheCoreDumpTriggerIsOneStatementWithItsBody()
        {
            string[] triggers = SqlScript.Split(Schemas.Read(SchemaKind.Core)).Where(s => s.StartsWith("CREATE TRIGGER")).ToArray();

            Assert.That(triggers, Has.Length.EqualTo(1));
            Assert.That(triggers[0], Does.Contain("upd_total_on_new_trans").And.Contain("BEGIN").And.EndWith("END"));
        }

        [Test]
        public void TheEmbeddedDumpIsTheOneInTheRepository()
        {
            // The tool embeds /database/*.sql at build time; this fails if the embedding ever points elsewhere.
            string root = System.AppContext.BaseDirectory;
            while (root != null && !System.IO.File.Exists(System.IO.Path.Combine(root, "Halcyon.slnx")))
                root = System.IO.Path.GetDirectoryName(root);
            Assert.That(root, Is.Not.Null);

            Assert.That(Schemas.Read(SchemaKind.Core), Is.EqualTo(System.IO.File.ReadAllText(System.IO.Path.Combine(root, "database", "halcyon-core-base.sql"))));
            Assert.That(Schemas.Read(SchemaKind.Region), Is.EqualTo(System.IO.File.ReadAllText(System.IO.Path.Combine(root, "database", "halcyon-rdb-base.sql"))));
        }
    }
}
