using System;
using System.Linq;
using Halcyon.Security;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Data.MySQL;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The pending token revocations in the core database (core upgrade 4; review F4 of brief 10 stage 3): what survives a
    /// restart of the process that could not reach the token store.
    /// </summary>
    [TestFixture]
    public class PendingRevocationsTests
    {
        private static readonly DateTimeOffset s_time = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_123);

        private static MySQLPendingRevocations Open()
        {
            return new MySQLPendingRevocations(HalcyonDatabase.CoreConnectionString);
        }

        [Test]
        public void ARecordedRevocationSurvivesAReopenedConnectionAndKeepsTheMillisecond()
        {
            Guid user = Guid.NewGuid();

            Open().Record(user, s_time);   // the process that recorded it ends

            PendingRevocation found = Open().Load().Single(p => p.UserId == user);
            Assert.That(found.At, Is.EqualTo(s_time));
            Open().Forget(user, s_time);
        }

        [Test]
        public void ALaterTimeReplacesAnEarlierOneAndNeverTheReverse()
        {
            Guid user = Guid.NewGuid();
            MySQLPendingRevocations pending = Open();

            pending.Record(user, s_time);
            pending.Record(user, s_time + TimeSpan.FromSeconds(10));
            pending.Record(user, s_time + TimeSpan.FromSeconds(3));

            Assert.That(pending.Load().Single(p => p.UserId == user).At, Is.EqualTo(s_time + TimeSpan.FromSeconds(10)));
            pending.Forget(user, s_time + TimeSpan.FromSeconds(10));
        }

        [Test]
        public void ForgettingAnAppliedTimeKeepsALaterRecording()
        {
            Guid user = Guid.NewGuid();
            MySQLPendingRevocations pending = Open();
            pending.Record(user, s_time + TimeSpan.FromSeconds(5));

            pending.Forget(user, s_time);
            Assert.That(pending.Load().Any(p => p.UserId == user), Is.True, "recorded after the one that was applied");

            pending.Forget(user, s_time + TimeSpan.FromSeconds(5));
            Assert.That(pending.Load().Any(p => p.UserId == user), Is.False);
        }

        [Test]
        public void TheTableHoldsOnlyAnIdAndTimes()
        {
            Guid user = Guid.NewGuid();
            Open().Record(user, s_time);

            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'adminapi_pending_revocations'", connection))
                    Assert.That(Convert.ToInt32(command.ExecuteScalar()), Is.EqualTo(3), "userId, notBefore, recorded");
            }

            Open().Forget(user, s_time);
        }
    }
}
