using System;
using System.Linq;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>What the upgrade tool tells the operator when it refuses or fails (review of brief 42, findings 1 and 5).</summary>
    [TestFixture]
    public class UpgradeGuidanceTests
    {
        /// <summary>MySqlConnector makes its server errors itself; the constructor is not public.</summary>
        private static MySqlException ServerError(MySqlErrorCode code, string message)
        {
            foreach (System.Reflection.ConstructorInfo constructor in typeof(MySqlException).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
            {
                System.Reflection.ParameterInfo[] parameters = constructor.GetParameters();
                if (parameters.Length >= 2 && parameters[0].ParameterType == typeof(MySqlErrorCode) && parameters[1].ParameterType == typeof(string))
                {
                    object[] arguments = parameters.Select(p => p.ParameterType == typeof(MySqlErrorCode) ? (object)code : p.ParameterType == typeof(string) ? message : null).ToArray();
                    return (MySqlException)constructor.Invoke(arguments);
                }
            }
            throw new InvalidOperationException("MySqlException has no constructor taking an error code and a message.");
        }

        [TestCase("11.4.2-MariaDB", "mariadb.org binary distribution")]
        [TestCase("10.11.6-MariaDB-1:10.11.6+maria~ubu2204", "mariadb.org binary distribution")]
        [TestCase("5.5.5-10.6.12-MariaDB-0ubuntu0.22.04.1", "Ubuntu 22.04")]
        [TestCase("11.4.2", "MariaDB Server")]
        public void MariaDbIsRefusedWhicheverFieldNamesIt(string version, string comment)
        {
            string reason = ServerSupport.UnsupportedReason(version, comment);

            Assert.That(reason, Is.Not.Null);
            Assert.That(reason, Does.Contain("MariaDB").And.Contain("MySQL 8.4").And.Contain("not supported"));
        }

        [TestCase("8.4.13", "MySQL Community Server - GPL")]
        [TestCase("8.0.36", "MySQL Community Server - GPL")]
        [TestCase("9.1.0", "MySQL Community Server - GPL")]
        public void MySqlIsNotRefused(string version, string comment)
        {
            Assert.That(ServerSupport.UnsupportedReason(version, comment), Is.Null);
        }

        [Test]
        public void AMissingVersionIsNotMistakenForMariaDb()
        {
            Assert.That(ServerSupport.UnsupportedReason(null, null), Is.Null);
        }

        [Test]
        public void ADuplicateEntryTellsTheOperatorWhichNamesCollideAndHowToFindThem()
        {
            Exception failure = new InvalidOperationException("Upgrade core 5 failed",
                ServerError(MySqlErrorCode.DuplicateKeyEntry, "Duplicate entry 'o1-Strasse' for key 'botappearance.PRIMARY'"));

            string hint = Program.UpgradeHint(failure);

            Assert.That(hint, Does.Contain("Duplicate entry").Or.Contain("equal under the new collation"));
            Assert.That(hint, Does.Contain("SELECT").And.Contain("utf8mb4_unicode_520_ci").And.Contain("botappearance").And.Contain("osgroup"));
            Assert.That(hint, Does.Contain("rename").And.Contain("run").And.Contain("again"));
        }

        [Test]
        public void ARefusedPrivilegeStillGetsItsHint()
        {
            Exception failure = new InvalidOperationException("x", ServerError(MySqlErrorCode.TableAccessDenied, "ALTER command denied"));

            Assert.That(Program.UpgradeHint(failure), Does.Contain("administrative account"));
        }

        [Test]
        public void AnotherFailureHasNoHint()
        {
            Assert.That(Program.UpgradeHint(new InvalidOperationException("x")), Is.Empty);
        }
    }
}
