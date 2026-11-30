using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MySqlConnector;

namespace Halcyon.Database
{
    /// <summary>One account whose cached total (<c>economy_totals.total</c>) is not the sum of the transactions that credit it.</summary>
    public sealed class EconomyMismatch
    {
        public EconomyMismatch(string account, long cached, long summed)
        {
            Account = account;
            Cached = cached;
            Summed = summed;
        }

        public string Account { get; }
        public long Cached { get; }
        public long Summed { get; }
    }

    /// <summary>
    /// The check the tool runs after the economy part of core upgrade 21 (handoff brief 117 stage 4): every account's cached balance row is compared with the sum of the transactions whose destination it is, and the
    /// ones that differ are <b>listed, never changed</b> (which of the two is right is the operator's decision: a total can be wrong because the old trigger lost a credit, or because someone edited it by hand to give
    /// an account money, and a rewrite would either destroy or invent money silently). The upgrade's back-fill has already made a row for every account that has transactions and none, so the comparison starts from the
    /// totals table.
    /// </summary>
    public static class EconomyAudit
    {
        /// <summary>The core upgrade after which the tool prints the check (the script that holds the economy part).</summary>
        public const int AfterCoreUpgrade = 21;

        /// <summary>How many accounts are listed; the count of the rest is given.</summary>
        public const int ListLimit = 50;

        private const string CompareSql =
            "SELECT t.`user_id`, t.`total`, COALESCE(s.`summed`, 0) AS `summed` FROM `economy_totals` t " +
            "LEFT JOIN (SELECT `destAvatarID` AS `account`, SUM(`transactionAmount`) AS `summed` FROM `economy_transaction` GROUP BY `destAvatarID`) s ON s.`account` = t.`user_id` " +
            "WHERE t.`total` <> COALESCE(s.`summed`, 0) ORDER BY t.`user_id`";

        /// <summary>
        /// Runs the comparison on the connection's current schema and writes the answer. Never changes a row, and <b>never throws</b>: the upgrade has already been applied and recorded when this runs,
        /// so whatever goes wrong here (a query, a value the driver returns as another type) is one line that says the check could not be run and why, and the tool still exits 0.
        /// </summary>
        public static void Run(MySqlConnection connection, TextWriter output)
        {
            Run(() => Find(connection), () => CountAccounts(connection), output);
        }

        /// <summary>The check over what finds the mismatches and counts the accounts (tests give both).</summary>
        public static void Run(Func<List<EconomyMismatch>> find, Func<int> count, TextWriter output)
        {
            try
            {
                List<EconomyMismatch> mismatches = find();
                int accounts = count();
                output.Write(Format(accounts, mismatches));
            }
            catch (Exception e)
            {
                output.WriteLine("Economy check: could not be run ({0}). The upgrade itself is done. Compare the totals by hand:", e.Message);
                output.WriteLine("    {0}", CompareSql);
            }
        }

        public static List<EconomyMismatch> Find(MySqlConnection connection)
        {
            using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandText = CompareSql;
                using (MySqlDataReader reader = command.ExecuteReader())
                    return Read(reader);
            }
        }

        /// <summary>
        /// The rows of the comparison. A <c>CHAR(36)</c> id comes back from MySqlConnector as a <see cref="Guid"/> (its default), and a <c>SUM</c> as a <see cref="decimal"/>: every value is read as an object and converted,
        /// never with <c>GetString</c> (which throws on a Guid: found by the run against MySQL).
        /// </summary>
        public static List<EconomyMismatch> Read(DbDataReader reader)
        {
            List<EconomyMismatch> found = new List<EconomyMismatch>();
            while (reader.Read())
            {
                found.Add(new EconomyMismatch(
                    Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture)));
            }
            return found;
        }

        public static int CountAccounts(MySqlConnection connection)
        {
            using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT COUNT(*) FROM `economy_totals`";
                return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
        }

        /// <summary>The text of the check: one line when every account agrees, otherwise the count, the first <see cref="ListLimit"/> accounts with both numbers, and how to set one total to its transactions.</summary>
        public static string Format(int accounts, IReadOnlyList<EconomyMismatch> mismatches)
        {
            StringBuilder text = new StringBuilder();
            if (mismatches.Count == 0)
            {
                text.AppendLine(string.Format(CultureInfo.InvariantCulture, "Economy check: the cached total of every account agrees with the sum of its transactions ({0} accounts).", accounts));
                return text.ToString();
            }

            text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "Economy check: {0} of {1} accounts have a cached total (economy_totals) that differs from the sum of their transactions. The totals were not changed; decide for each account which one is right.",
                mismatches.Count, accounts));
            text.AppendLine("    account                               cached total          sum of transactions");
            foreach (EconomyMismatch m in mismatches.Take(ListLimit))
                text.AppendLine(string.Format(CultureInfo.InvariantCulture, "    {0,-36}  {1,20}  {2,20}", m.Account, m.Cached, m.Summed));
            if (mismatches.Count > ListLimit)
                text.AppendLine(string.Format(CultureInfo.InvariantCulture, "    ... and {0} more", mismatches.Count - ListLimit));
            text.AppendLine("To set one account's total to the sum of its transactions:");
            text.AppendLine("    UPDATE economy_totals SET total = (SELECT COALESCE(SUM(transactionAmount), 0) FROM economy_transaction WHERE destAvatarID = '<account>') WHERE user_id = '<account>';");
            return text.ToString();
        }
    }
}
