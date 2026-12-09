using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Halcyon.Data.SimpleDB;

namespace Halcyon.Data.MySQL
{
    /// <summary>One acceptance of the terms: the version, when (seconds since the epoch, the database's clock) and how (<c>via</c>, see <see cref="Halcyon.Framework.Communications.Services.TermsRules"/>).</summary>
    public sealed record TermsAcceptance(string Version, long Accepted, int Via);

    /// <summary>
    /// The table <c>account_terms</c> of the core database (core upgrade 24, ADR 0051 decisions 8.2 and 15): one row per account and version, with the time and how it was accepted. An earlier version's row is kept: it is the
    /// account's history. Recording is one <c>INSERT IGNORE</c> on the key (account, version), so accepting twice keeps the first time and the first way however many callers race; the time is the database's own clock
    /// (<c>UNIX_TIMESTAMP()</c>), so that copies of the user server with clocks that differ agree. Nothing here logs a version or an id. The methods are virtual so that a test can stand in for the database.
    /// </summary>
    public class AccountTermsStore
    {
        private readonly ConnectionFactory m_connections;

        /// <summary>For a test double.</summary>
        protected AccountTermsStore()
        {
        }

        /// <param name="coreConnection">The core database's connection string.</param>
        public AccountTermsStore(string coreConnection)
        {
            m_connections = new ConnectionFactory("MySQL", coreConnection);
        }

        private static string Text(Guid id)
        {
            return id.ToString("D");
        }

        /// <summary>True when the account has accepted this version.</summary>
        public virtual bool Has(Guid user, string version)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults(
                    "SELECT 1 AS found FROM account_terms WHERE user_id = ?user AND version = ?version",
                    new Dictionary<string, object> { ["?user"] = Text(user), ["?version"] = version });
                return rows.Count > 0;
            }
        }

        /// <summary>Records the acceptance. True when a row was made; false when the account had accepted this version already (the first time and the first way stay).</summary>
        public virtual bool Record(Guid user, string version, int via)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                int made = conn.QueryNoResults(
                    "INSERT IGNORE INTO account_terms (user_id, version, accepted, via) VALUES (?user, ?version, UNIX_TIMESTAMP(), ?via)",
                    new Dictionary<string, object> { ["?user"] = Text(user), ["?version"] = version, ["?via"] = via });
                return made > 0;
            }
        }

        /// <summary>Every acceptance of the account, newest first.</summary>
        public virtual IReadOnlyList<TermsAcceptance> List(Guid user)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults(
                    "SELECT version, accepted, via FROM account_terms WHERE user_id = ?user ORDER BY accepted DESC, version DESC",
                    new Dictionary<string, object> { ["?user"] = Text(user) });
                return rows.Select(r => new TermsAcceptance(r["version"], long.Parse(r["accepted"], CultureInfo.InvariantCulture), int.Parse(r["via"], CultureInfo.InvariantCulture))).ToArray();
            }
        }
    }
}
