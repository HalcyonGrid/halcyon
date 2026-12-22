/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using Halcyon.Testing;
using LibreMetaverse;
using MySqlConnector;
using Halcyon.Configuration;
using NUnit.Framework;
using Halcyon.Region.CoreModules.Avatar.Currency;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.IntegrationTests.OperatorTooling
{
    /// <summary>
    /// The economy tables the website toolkit reads and writes: economy_transaction and economy_totals.
    /// The website credits an account by inserting a transaction from the zero UUID (IPN.aspx.vb) and
    /// shows a balance from economy_totals and a history from the rows with a positive amount
    /// (TransHist.aspx.vb). Here the simulator's AvatarCurrency module does a transfer against a real MySQL
    /// and the rows are read the way the website reads them. A canary, not a guard: ADR 0018.
    /// <para>
    /// Changed on purpose with core upgrade 21 (handoff brief 117 stage 4, the owner's decision that the safety of money matters more than this canary): <c>economy_transaction.id</c> and
    /// <c>timeOccurred</c> are BIGINT (a driver hands them back as 64-bit numbers, which the reads below now take), and the trigger that keeps <c>economy_totals</c> is an upsert. The canary is KEPT, not removed:
    /// everything the website does here still works, a single INSERT that credits an account most of all, and now it works for the first two credits of a new account at the same moment too. What a toolkit
    /// has to change is in the 10.0.0 release notes ("For a website toolkit").
    /// </para>
    /// </summary>
    [TestFixture]
    public class EconomyTests
    {
        private const int ChargeType = 5009;

        private Scene _scene;
        private AvatarCurrency _currency;
        private UUID _bank;

        [OneTimeSetUp]
        public void CreateModule()
        {
            _bank = WebsiteAccountTests.RegisterLikeTheWebsite("World", "Bank" + Guid.NewGuid().ToString("N").Substring(0, 8), "bank", "bank@example.org");

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            ushort port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            _scene = SceneHelper.CreateFullScene(port, 1000, 1000);

            var config = new ConfigSource();
            IConfig economy = config.AddConfig("Economy");
            economy.Set("EconomyConnString", HalcyonDatabase.CoreConnectionString);
            economy.Set("CurrencyAccount", _bank.ToString());

            _currency = new AvatarCurrency();
            _currency.Initialize(_scene, config);
        }

        [OneTimeTearDown]
        public void TearDown()
        {
            if (_scene != null)
                SceneHelper.TearDownScene(_scene);
        }

        /// <summary>IPN.aspx.vb: Insert economy_transaction from the zero UUID. A trigger updates economy_totals.</summary>
        private static void CreditLikeTheWebsite(UUID avatar, int amount)
        {
            WebsiteAccountTests.Execute(
                "INSERT INTO economy_transaction (sourceAvatarID,destAvatarID,transactionAmount,transactionType,transactionDescription,timeOccurred) " +
                "VALUES ('00000000-0000-0000-0000-000000000000',@a,@n,5001,'Buy$ Exchange : test',UNIX_TIMESTAMP(NOW()))",
                ("@a", avatar.ToString()), ("@n", amount));
        }

        private static List<object[]> Query(string sql, params (string Name, object Value)[] parameters)
        {
            var rows = new List<object[]>();
            using (var connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (var command = new MySqlCommand(sql, connection))
                {
                    foreach (var p in parameters)
                        command.Parameters.AddWithValue(p.Name, p.Value);
                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            var row = new object[reader.FieldCount];
                            reader.GetValues(row);
                            rows.Add(row);
                        }
                    }
                }
            }
            return rows;
        }

        private static long Total(UUID avatar)
        {
            // Account.aspx.vb / TransHist.aspx.vb: Select total From economy_totals Where user_id = ...
            var rows = Query("SELECT total FROM economy_totals WHERE user_id=@a", ("@a", avatar.ToString()));
            return rows.Count == 0 ? 0 : Convert.ToInt64(rows[0][0]);
        }

        [Test]
        public void ABalanceTheWebsiteCreditedIsTheBalanceTheSimulatorSees()
        {
            UUID avatar = WebsiteAccountTests.RegisterLikeTheWebsite("Rich", WebsiteAccountTests.UniqueSurname(), "pw", "rich@example.org");
            CreditLikeTheWebsite(avatar, 100);

            Assert.That(Total(avatar), Is.EqualTo(100), "the website's own trigger-maintained total");
            Assert.That(_currency.AmountCovered(avatar, 100), Is.True);
            Assert.That(_currency.AmountCovered(avatar, 101), Is.False);
        }

        [Test]
        public void ATransferLeavesTheRowsAndTotalsTheWebsiteReads()
        {
            UUID payer = WebsiteAccountTests.RegisterLikeTheWebsite("Payer", WebsiteAccountTests.UniqueSurname(), "pw", "payer@example.org");
            CreditLikeTheWebsite(payer, 100);

            UUID transaction = _currency.ApplyCharge(payer, ChargeType, 40, "Upload fee");

            Assert.That(transaction, Is.Not.EqualTo(UUID.Zero), "a transaction id (the id of the first row, as a ulong in a UUID)");

            // Two rows per transfer: payer to bank for +40, then bank to payer for -40.
            var rows = Query(
                "SELECT id,sourceAvatarID,destAvatarID,transactionAmount,transactionType,transactionDescription,timeOccurred " +
                "FROM economy_transaction WHERE (sourceAvatarID=@p OR destAvatarID=@p) AND transactionDescription='Upload fee' ORDER BY id",
                ("@p", payer.ToString()));

            Assert.That(rows, Has.Count.EqualTo(2));
            Assert.That(rows[0][0], Is.TypeOf<long>(), "the id is a BIGINT: a 64-bit number to a reader");
            Assert.That(Convert.ToUInt64(rows[0][0]), Is.EqualTo(transaction.GetULong()));
            Assert.That(rows[0][1], Is.EqualTo(payer.ToString()));
            Assert.That(rows[0][2], Is.EqualTo(_bank.ToString()));
            Assert.That(Convert.ToInt32(rows[0][3]), Is.EqualTo(40));
            Assert.That(Convert.ToInt32(rows[0][4]), Is.EqualTo(ChargeType));
            Assert.That(rows[1][1], Is.EqualTo(_bank.ToString()));
            Assert.That(rows[1][2], Is.EqualTo(payer.ToString()));
            Assert.That(Convert.ToInt32(rows[1][3]), Is.EqualTo(-40));
            Assert.That(rows[1][6], Is.TypeOf<long>(), "timeOccurred is a BIGINT: past 2038 it does not wrap");
            Assert.That(Convert.ToInt64(rows[1][6]), Is.GreaterThan(1_600_000_000), "timeOccurred is a Unix time in seconds");

            // economy_totals, kept by the schema's trigger, as the website's Account page reads it.
            Assert.That(Total(payer), Is.EqualTo(60));

            // TransHist.aspx.vb lists only rows with a positive amount: one line per transfer.
            var history = Query(
                "SELECT transactionAmount FROM economy_transaction WHERE TransactionAmount>0 AND (sourceAvatarID=@p OR destAvatarID=@p) AND transactionDescription='Upload fee'",
                ("@p", payer.ToString()));
            Assert.That(history, Has.Count.EqualTo(1));

            Assert.That(_currency.AmountCovered(payer, 60), Is.True);
            Assert.That(_currency.AmountCovered(payer, 61), Is.False);
        }

        [Test]
        public void TheWebsitesSingleRowCreditsOfANewAccountAreBothCountedByTheTrigger()
        {
            // IPN.aspx.vb credits with one INSERT and nothing else: the upsert trigger makes the account's row at the first credit and adds the second to it.
            UUID avatar = WebsiteAccountTests.RegisterLikeTheWebsite("Fresh", WebsiteAccountTests.UniqueSurname(), "pw", "fresh@example.org");

            CreditLikeTheWebsite(avatar, 10);
            CreditLikeTheWebsite(avatar, 15);

            Assert.That(Total(avatar), Is.EqualTo(25));
            Assert.That(_currency.AmountCovered(avatar, 25), Is.True);
            Assert.That(_currency.AmountCovered(avatar, 26), Is.False);
        }

        [Test]
        public void ACreditTheWebsiteWritesAfterTheSimulatorsTransferAddsToTheSameTotal()
        {
            UUID avatar = WebsiteAccountTests.RegisterLikeTheWebsite("Mixed", WebsiteAccountTests.UniqueSurname(), "pw", "mixed@example.org");
            CreditLikeTheWebsite(avatar, 100);
            Assert.That(_currency.ApplyCharge(avatar, ChargeType, 30, "Upload fee"), Is.Not.EqualTo(UUID.Zero));

            CreditLikeTheWebsite(avatar, 5);

            Assert.That(Total(avatar), Is.EqualTo(75));
        }

        [Test]
        public void ATransferToAnAccountThatDoesNotExistWritesNothing()
        {
            UUID payer = WebsiteAccountTests.RegisterLikeTheWebsite("Payer", WebsiteAccountTests.UniqueSurname(), "pw", "payer@example.org");
            CreditLikeTheWebsite(payer, 100);

            UUID ghost = UUID.Random();
            UUID transaction = _currency.ApplyCharge(ghost, ChargeType, 10, "Nobody pays");

            Assert.That(transaction, Is.EqualTo(UUID.Zero));
            Assert.That(Query("SELECT COUNT(*) FROM economy_transaction WHERE transactionDescription='Nobody pays'")[0][0], Is.EqualTo(0L));
        }
    }
}
