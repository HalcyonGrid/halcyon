using System;
using System.Linq;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// The <c>major</c> row of <c>schema_version</c> and the session's lock wait (ADR 0047 points 2 and 8, handoff brief 65 R3): <c>--init</c> and <c>--upgrade</c> record the tool's
    /// product major; <c>--upgrade</c> refuses a database whose recorded major is above its own; a database with no <c>major</c> row counts as 10; an upgrade does not queue behind a long
    /// transaction. The paths that reach a server are in Halcyon.IntegrationTests (HalcyonDatabaseToolTests.MajorRecord).
    /// </summary>
    [TestFixture]
    public class MajorRecordTests
    {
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

        [Test]
        public void TheToolRecordsItsProductMajorWhichIsTheInterfaceVersion()
        {
            Assert.That(SchemaUpgrader.ToolMajor, Is.EqualTo(Halcyon.VersionInfo.MajorInterfaceVersion));
            Assert.That(SchemaUpgrader.MajorSeries, Is.EqualTo("major"));
        }

        [TestCase(10, 10)]
        [TestCase(10, 11)]
        [TestCase(9, 10)]
        public void ADatabaseOfTheToolsMajorOrOlderIsUpgraded(int databaseMajor, int toolMajor)
        {
            Assert.That(SchemaUpgrader.NewerMajorProblem(databaseMajor, toolMajor), Is.Null);
        }

        [Test]
        public void ADatabaseOfANewerMajorIsRefusedNamingBothMajors()
        {
            string problem = SchemaUpgrader.NewerMajorProblem(11, 10);

            Assert.That(problem, Is.Not.Null);
            Assert.That(problem, Does.Contain("Halcyon 11").And.Contain("Halcyon 10").And.Contain("newer major"));
            Assert.That(problem, Does.Not.Contain("\n"), "one line, like the processes' refusal");
        }

        [Test]
        public void TheUpgradeWaitsForALockOnlyBrieflySoItDoesNotQueueTheGridBehindIt()
        {
            // An ALTER that cannot take its metadata lock makes every later statement on the table wait behind it. 10 seconds outlasts any ordinary transaction and ends the
            // queue before a viewer's request gives up; a script that fails on it is safe to run again (nothing is recorded for it).
            Assert.That(SchemaUpgrader.LockWaitTimeoutSeconds, Is.InRange(1, 30));
            Assert.That(SchemaUpgrader.LockWaitTimeoutStatement, Is.EqualTo("SET SESSION lock_wait_timeout = " + SchemaUpgrader.LockWaitTimeoutSeconds));
        }

        [Test]
        public void ALockWaitTimeoutOfTheUpgradeTellsTheOperatorWhatHappenedAndToRunItAgain()
        {
            string hint = Program.UpgradeHint(new InvalidOperationException("Upgrade core 22 failed", ServerError(MySqlErrorCode.LockWaitTimeout, "Lock wait timeout exceeded; try restarting transaction")));

            Assert.That(hint, Does.Contain("lock").And.Contain("seconds").And.Contain("not recorded").And.Contain("again"));
            Assert.That(hint, Does.Contain(SchemaUpgrader.LockWaitTimeoutSeconds.ToString()));
        }
    }
}
