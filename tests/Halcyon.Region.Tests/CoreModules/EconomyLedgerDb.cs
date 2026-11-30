using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Halcyon.Data.SimpleDB;
using LibreMetaverse;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// A stand-in economy database for the tests of <c>AvatarCurrency</c> (handoff brief 117): the <c>users</c>, <c>economy_transaction</c> and <c>economy_totals</c> tables and the trigger that keeps the totals
    /// (an insert credits the row's destination: an upsert, <c>ON DUPLICATE KEY UPDATE total = total + NEW.transactionAmount</c>, as core upgrade 21 leaves it), behind the statements the module sends.
    /// Every account that has rows has a totals row (core upgrade 21 back-fills the accounts of an older database), so the stand-in knows no statement that makes a balance from a sum: a module that sent one fails the test. A connection is one session: a transaction undoes its writes when it is rolled back (the session's autocommit otherwise),
    /// and a <c>SELECT ... FOR UPDATE</c> of a totals row holds that row until the transaction ends, so another session's locking read waits, as a row lock does. A read that does not lock lets other sessions
    /// in before it answers, so a payment that reads a balance without holding it is overdrawn by a second thread. A statement the module is not known to send fails the test.
    /// </summary>
    internal sealed class EconomyLedger
    {
        public sealed class Row
        {
            public long Id;
            public UUID Source, Dest;
            public long Amount;
            public int Type;
            public string Description;
            public long Time;
            public bool Seed;
        }

        private readonly object m_gate = new object();
        private readonly HashSet<UUID> m_users = new HashSet<UUID>();
        private readonly List<(UUID Id, string First, string Last)> m_names = new List<(UUID, string, string)>();
        private readonly List<Row> m_rows = new List<Row>();
        private readonly Dictionary<UUID, long> m_totals = new Dictionary<UUID, long>();
        private readonly Dictionary<UUID, object> m_rowLocks = new Dictionary<UUID, object>();
        private readonly List<string> m_log = new List<string>();
        private readonly List<UUID> m_lockOrder = new List<UUID>();
        private long m_nextId = 1;
        private int m_inserts;

        /// <summary>The system account the seeded balances come from.</summary>
        public static readonly UUID Mint = UUID.Random();

        /// <summary>The balance rows locked with <c>FOR UPDATE</c>, in the order they were asked for.</summary>
        public IReadOnlyList<UUID> LockOrder
        {
            get { lock (m_gate) { return m_lockOrder.ToList(); } }
        }

        /// <summary>How many lock requests gave up waiting (a deadlock would show here: the stand-in does not detect one).</summary>
        public int LockTimeouts;

        /// <summary>Whether the account has a balance row (an account that never took part in a payment has none).</summary>
        public bool HasTotalsRow(UUID id)
        {
            lock (m_gate) { return m_totals.ContainsKey(id); }
        }

        /// <summary>Once any transaction has committed, a read that does not lock throws, as a database that went away after the commit does (brief 117 review F1: the balance sent to the viewer is read on a new connection).</summary>
        public bool FailPlainReadsAfterCommit;

        /// <summary>
        /// How many locking reads (<c>SELECT ... FOR UPDATE</c>) found no row. Under REPEATABLE READ such a read on a key that is not there locks the gap it would be in, and first touches of different new accounts
        /// in the same gap then deadlock (clean, but a failed payment): a transfer makes the rows it needs before its transaction begins, so this stays 0 (brief 117 review F6).
        /// </summary>
        public int MissingRowLockReads;

        /// <summary>Whether any transaction has been committed.</summary>
        public bool Committed;

        /// <summary>The nth insert into <c>economy_transaction</c> (1 is the first after this is set; 0 is never) throws, as a database failing between the two rows of a transfer does.</summary>
        public int FailOnInsertNumber;

        /// <summary>The next this many lock requests are a deadlock victim (the session's transaction is rolled back by the server).</summary>
        public int DeadlockVictims;

        /// <summary>How many statements looked an account up by its name (<c>username</c> and <c>lastname</c>): the module does it once, at start, never per payment (the fee account's setting may be a name).</summary>
        public int NameLookups;

        /// <summary>The next this many lookups by name fail as a database that is not there does.</summary>
        public int FailNameLookups;

        public ISimpleDB Open() { return new Connection(this); }

        public void AddUser(UUID id)
        {
            lock (m_gate) { m_users.Add(id); }
        }

        /// <summary>An account with a name (<c>users.username</c> and <c>lastname</c>; a single-name account's last name is <c>Resident</c>). Two may share a name: the stand-in compares as the column's collation does, ignoring case.</summary>
        public void AddUser(UUID id, string first, string last)
        {
            lock (m_gate)
            {
                m_users.Add(id);
                m_names.Add((id, first, last));
            }
        }

        /// <summary>An account that holds <paramref name="balance"/>: a user row and, when not zero, a deposit from the mint.</summary>
        public void Seed(UUID id, long balance)
        {
            lock (m_gate)
            {
                m_users.Add(id);
                m_users.Add(Mint);
                if (balance != 0)
                    Insert(null, Mint, id, balance, 1, "seed", 1700000000, seed: true);
            }
        }

        public long BalanceOf(UUID id)
        {
            lock (m_gate) { return m_totals.TryGetValue(id, out long total) ? total : 0L; }
        }

        /// <summary>The sum of an account's rows: what the totals row must equal.</summary>
        public long SumOf(UUID id)
        {
            lock (m_gate) { return m_rows.Where(r => r.Dest == id).Sum(r => r.Amount); }
        }

        /// <summary>The rows written by the code under test (not the seeded deposits).</summary>
        public IReadOnlyList<Row> Moved
        {
            get { lock (m_gate) { return m_rows.Where(r => !r.Seed).ToList(); } }
        }

        public IReadOnlyList<string> Log
        {
            get { lock (m_gate) { return m_log.ToList(); } }
        }

        /// <summary>The statements sent since the last <see cref="ClearLog"/>, in order.</summary>
        public void ClearLog()
        {
            lock (m_gate) { m_log.Clear(); }
        }

        private void Insert(Connection by, UUID source, UUID dest, long amount, int type, string description, long time, bool seed = false)
        {
            if (!seed)
            {
                m_inserts++;
                if (FailOnInsertNumber != 0 && m_inserts == FailOnInsertNumber)
                    throw new InvalidOperationException("the database failed on this insert");
            }

            Row row = new Row { Id = m_nextId++, Source = source, Dest = dest, Amount = amount, Type = type, Description = description, Time = time, Seed = seed };
            m_rows.Add(row);
            if (by != null)
            {
                by.LastInsertId = row.Id;
                by.Undo(() => m_rows.Remove(row));
            }

            // the trigger: an upsert, the destination's row is made with this amount on its first credit and otherwise added to
            bool had = m_totals.TryGetValue(dest, out long old);
            m_totals[dest] = had ? old + amount : amount;
            if (by != null)
                by.Undo(() => { if (had) m_totals[dest] = old; else m_totals.Remove(dest); });
        }

        private sealed class Tx : ITransaction
        {
            private readonly Connection m_connection;
            public Tx(Connection connection) { m_connection = connection; }
            public void Commit() { m_connection.End(true); }
            public void Rollback() { m_connection.End(false); }
            public void Dispose() { if (m_connection.InTransaction) m_connection.End(false); }
        }

        private sealed class Connection : ISimpleDB
        {
            private readonly EconomyLedger m_ledger;
            private List<Action> m_undo;
            private readonly List<UUID> m_held = new List<UUID>();
            public long LastInsertId;

            public Connection(EconomyLedger ledger) { m_ledger = ledger; }

            public bool InTransaction { get { return m_undo != null; } }
            public int QueryTimeout { get; set; }
            public void CloseConnection() { }
            public void Dispose() { if (InTransaction) End(false); }
            public IDataReader QueryAndUseReader(string queryText) { throw new NotSupportedException(); }
            public IDataReader QueryAndUseReader(string queryText, Dictionary<string, object> parms) { throw new NotSupportedException(); }

            public void Undo(Action undo)
            {
                if (m_undo != null)
                    m_undo.Add(undo);
            }

            public ITransaction BeginTransaction()
            {
                lock (m_ledger.m_gate)
                {
                    m_ledger.m_log.Add("BEGIN");
                    m_undo = new List<Action>();
                }
                return new Tx(this);
            }

            public void End(bool commit)
            {
                lock (m_ledger.m_gate)
                {
                    m_ledger.m_log.Add(commit ? "COMMIT" : "ROLLBACK");
                    if (commit)
                        m_ledger.Committed = true;
                    if (!commit)
                    {
                        for (int i = m_undo.Count - 1; i >= 0; i--)
                            m_undo[i]();
                    }
                    m_undo = null;
                    foreach (UUID id in m_held)
                        m_ledger.m_rowLocks.Remove(id);
                    m_held.Clear();
                    Monitor.PulseAll(m_ledger.m_gate);
                }
            }

            public List<Dictionary<string, string>> QueryWithResults(string queryText) { return QueryWithResults(queryText, new Dictionary<string, object>()); }

            public int QueryNoResults(string queryText) { return QueryNoResults(queryText, new Dictionary<string, object>()); }

            private static UUID Id(Dictionary<string, object> parms, string name)
            {
                return (UUID)parms[name];
            }

            private static Dictionary<string, string> Row(string name, object value)
            {
                return new Dictionary<string, string> { { name, Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) } };
            }

            public List<Dictionary<string, string>> QueryWithResults(string queryText, Dictionary<string, object> parms)
            {
                bool slipIn = false;
                List<Dictionary<string, string>> result;
                lock (m_ledger.m_gate)
                {
                    m_ledger.m_log.Add(queryText);
                    if (queryText.Contains("FROM users WHERE username"))
                    {
                        // SELECT UUID FROM users WHERE username = ?first AND lastname = ?last LIMIT 2
                        m_ledger.NameLookups++;
                        if (m_ledger.FailNameLookups > 0)
                        {
                            m_ledger.FailNameLookups--;
                            throw new InvalidOperationException("the database is not there");
                        }
                        string first = ((string)parms["?first"]).Normalize(System.Text.NormalizationForm.FormC);
                        string last = ((string)parms["?last"]).Normalize(System.Text.NormalizationForm.FormC);
                        result = m_ledger.m_names
                            .Where(n => string.Equals(n.First.Normalize(System.Text.NormalizationForm.FormC), first, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(n.Last.Normalize(System.Text.NormalizationForm.FormC), last, StringComparison.OrdinalIgnoreCase))
                            .Take(queryText.Contains("LIMIT 2") ? 2 : int.MaxValue)
                            .Select(n => Row("UUID", n.Id.ToString())).ToList();
                    }
                    else if (queryText.Contains("FROM users"))
                    {
                        HashSet<UUID> asked = new HashSet<UUID> { Id(parms, "?sourceAvatarID"), Id(parms, "?destAvatarID") };
                        result = new List<Dictionary<string, string>> { Row("matchCount", asked.Count(m_ledger.m_users.Contains)) };
                    }
                    else if (queryText.Contains("FROM economy_totals"))
                    {
                        UUID who = Id(parms, "?avatarID");
                        bool forUpdate = queryText.Contains("FOR UPDATE");
                        if (!forUpdate && m_ledger.FailPlainReadsAfterCommit && m_ledger.Committed)
                            throw new InvalidOperationException("the database went away after the commit");
                        if (forUpdate)
                        {
                            if (m_ledger.DeadlockVictims > 0)
                            {
                                m_ledger.DeadlockVictims--;
                                End(false);
                                throw m_ledger.DeadlockException();
                            }
                            m_ledger.m_lockOrder.Add(who);
                            Lock(who);
                        }
                        result = m_ledger.m_totals.TryGetValue(who, out long total) ? new List<Dictionary<string, string>> { Row("total", total) } : new List<Dictionary<string, string>>();
                        if (forUpdate && result.Count == 0)
                            m_ledger.MissingRowLockReads++;
                        slipIn = !forUpdate;   // a read that holds nothing lets another session in before the caller acts on it
                    }
                    else if (queryText.Contains("LAST_INSERT_ID"))
                    {
                        result = new List<Dictionary<string, string>> { Row("id", LastInsertId) };
                    }
                    else
                    {
                        throw new NotSupportedException("the stand-in economy database does not know: " + queryText);
                    }
                }

                if (slipIn)
                    Thread.Sleep(2);
                return result;
            }

            // the caller holds the ledger's gate
            private void Lock(UUID row)
            {
                if (!m_ledger.m_rowLocks.TryGetValue(row, out object owner) || owner == this)
                {
                    m_ledger.m_rowLocks[row] = this;
                    if (!m_held.Contains(row))
                        m_held.Add(row);
                    return;
                }

                DateTime until = DateTime.UtcNow.AddSeconds(3);
                while (m_ledger.m_rowLocks.TryGetValue(row, out owner) && owner != this)
                {
                    if (!Monitor.Wait(m_ledger.m_gate, 100) && DateTime.UtcNow > until)
                    {
                        m_ledger.LockTimeouts++;
                        throw new TimeoutException("a row lock was never released");
                    }
                }
                m_ledger.m_rowLocks[row] = this;
                m_held.Add(row);
            }

            public int QueryNoResults(string queryText, Dictionary<string, object> parms)
            {
                lock (m_ledger.m_gate)
                {
                    m_ledger.m_log.Add(queryText);
                    if (queryText.StartsWith("INSERT IGNORE INTO economy_totals", StringComparison.OrdinalIgnoreCase))
                    {
                        // only the empty row: core upgrade 21 back-fills every account that has rows, so no statement sums them
                        if (queryText.IndexOf("SUM(", StringComparison.OrdinalIgnoreCase) >= 0 || !Regex.IsMatch(queryText, @"VALUES\s*\(\s*\?avatarID\s*,\s*0\s*\)", RegexOptions.IgnoreCase))
                            throw new NotSupportedException("the stand-in economy database makes a balance row only empty: " + queryText);
                        UUID who = Id(parms, "?avatarID");
                        if (m_ledger.m_totals.ContainsKey(who))
                            return 0;
                        m_ledger.m_totals[who] = 0;
                        Undo(() => m_ledger.m_totals.Remove(who));
                        return 1;
                    }

                    if (queryText.IndexOf("INTO economy_transaction", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        // VALUES (?source, ?dest, ?amount, ?type, ?description, ?time): the names say which parameter is which
                        string[] names = Regex.Matches(queryText.Substring(queryText.IndexOf("VALUES", StringComparison.OrdinalIgnoreCase)), @"\?\w+").Select(m => m.Value).ToArray();
                        m_ledger.Insert(this, (UUID)parms[names[0]], (UUID)parms[names[1]], Convert.ToInt64(parms[names[2]]), Convert.ToInt32(parms[names[3]]),
                            Convert.ToString(parms[names[4]]), Convert.ToInt64(parms[names[5]]));
                        return 1;
                    }
                }

                throw new NotSupportedException("the stand-in economy database does not know: " + queryText);
            }
        }

        /// <summary>The exception a deadlock victim sees (set by the test file that knows the driver).</summary>
        public Func<Exception> DeadlockExceptionFactory = () => new InvalidOperationException("deadlock");

        private Exception DeadlockException() { return DeadlockExceptionFactory(); }
    }
}
