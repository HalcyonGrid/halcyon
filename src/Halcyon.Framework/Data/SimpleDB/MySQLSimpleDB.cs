/*
 * Copyright(C) 2009 Inworldz LLC
 * Initial Revision:  2009-12-14 David C. Daeschler
 */

using System;
using System.Collections.Generic;
using System.Text;
using MySqlConnector;
using System.Data;
using System.Threading;

namespace Halcyon.Data.SimpleDB
{
    ///
    /// <summary>Reprensents a MySQL datasource</summary>
    /// 
    public class MySQLSimpleDB : ISimpleDB
    {
        private string _connectionString;
        private MySqlConnection _conn;
        private int _commandTimeout = 30;
        private readonly Random _rand = Random.Shared;

        /// <summary>
        /// The minimum amount of time to pause before retrying a transaction the
        /// first time
        /// </summary>
        private const int MIN_RETRY_WAIT_INTERVAL = 3;

        /// <summary>
        /// The maximum amount of time to pause before retrying a transaction the
        /// first time
        /// </summary>
        private const int MAX_RETRY_WAIT_INTERVAL = 6;

        /// <summary>
        /// Maximum number of times to retry the transaction before giving up
        /// </summary>
        private const int MAX_RETRIES = 3;


        enum RetryableErrors
        {
            ER_LOCK_DEADLOCK = 1213,
            ER_LOCK_WAIT_TIMEOUT = 1205
        }

        public int QueryTimeout
        {
            get
            {
                return _commandTimeout;
            }

            set
            {
                _commandTimeout = value;
            }
        }

        internal MySqlConnection ConnectionImpl
        {
            get
            {
                return _conn;
            }
        }

        /// <summary>
        /// The transaction begun by <see cref="BeginTransaction"/> and not yet finished. MySqlConnector (since 2.0) does not
        /// attach it to the commands the connection makes, and refuses to run a command inside a transaction that it
        /// is not attached to, so every command made here is given it.
        /// </summary>
        internal MySqlTransaction ActiveTransaction { get; set; }

        public MySQLSimpleDB(string connectionString)
        {
            _connectionString = connectionString;
            this.OpenConnection();
        }

        public void CloseConnection()
        {
            _conn.Close();
        }

        private void OpenConnection()
        {
            if (_conn == null)
            {
                _conn = new MySqlConnection(_connectionString);
            }
            
            _conn.Open();
            using (var cmd = _conn.CreateCommand())
            {
                // The session's character set decides what the server does with a four-byte character (an emoji): a session that
                // says utf8 (three bytes) has it cut off, with the rest of the value, in a loose sql_mode, and one that says utf8mb4
                // keeps it. Whether it then fits is up to the column's own character set (utf8mb4 for a resident's text since core
                // upgrade 5 and region upgrade 1; an old three-byte column stores a question mark, or in a strict sql_mode refuses
                // the write). The collation is named so that literals compare as the columns do whatever the connector's handshake
                // chose (MySqlConnector always connects as utf8mb4, with the server's default collation).
                cmd.CommandText = "SET NAMES utf8mb4 COLLATE utf8mb4_unicode_520_ci;";
                cmd.ExecuteNonQuery();
            }
        }

        private void CheckConnection()
        {
            //ping will return false if the connection has failed
            if (! _conn.Ping() || _conn.State != ConnectionState.Open)
            {
                _conn.Close();
                this.OpenConnection();
            }
        }

        private MySqlCommand CreateCommand()
        {
            MySqlCommand cmd = _conn.CreateCommand();
            cmd.CommandTimeout = _commandTimeout;
            cmd.Transaction = ActiveTransaction;

            return cmd;
        }

        /// <summary>
        /// Converts a data reader to a result set
        /// </summary>
        /// <param name="r"></param>
        /// <returns></returns>
        private List<Dictionary<string, string>> ReaderToResultSet(IDataReader r)
        {
            List<Dictionary<string, string>> resultSet = new List<Dictionary<string, string>>();

            using (r)
            {
                while (r.Read())
                {
                    Dictionary<string, string> row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < r.FieldCount; i++)
                    {
                        // MySqlConnector's GetString throws on a column that is not text (COUNT(*), a
                        // bigint total, SUM()); every caller wants the value as a string.
                        if (!r.IsDBNull(i)) row[r.GetName(i)] = ValueToString(r.GetValue(i));
                        else row[r.GetName(i)] = null;
                    }

                    resultSet.Add(row);
                }

                r.Close();
            }
            return resultSet;
        }

        private static string ValueToString(object value)
        {
            if (value is byte[] bytes)
                return System.Text.Encoding.UTF8.GetString(bytes);

            return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        public List<Dictionary<string, string>> QueryWithResults(string queryText)
        {
            return this.ReaderToResultSet(this.QueryAndUseReader(queryText));
        }

        public List<Dictionary<string, string>> QueryWithResults(string queryText, Dictionary<string, object> parms)
        {
            return this.ReaderToResultSet(this.QueryAndUseReader(queryText, parms));
        }

        public IDataReader QueryAndUseReader(string queryText)
        {
            this.CheckConnection();

            MySqlCommand cmd = this.CreateCommand();

            using (cmd)
            {
                cmd.CommandText = queryText;
                return this.ExecuteReaderRetryable(cmd);
            }
        }

        public IDataReader QueryAndUseReader(string queryText, Dictionary<string, object> parms)
        {
            this.CheckConnection();

            MySqlCommand cmd = this.CreateCommand();

            using (cmd)
            {
                cmd.CommandText = queryText;

                foreach (KeyValuePair<string, object> parm in parms)
                {
                    cmd.Parameters.AddValue(parm.Key, parm.Value);
                }

                return this.ExecuteReaderRetryable(cmd);
            }
        }

        public int QueryNoResults(string queryText)
        {
            this.CheckConnection();

            MySqlCommand cmd = this.CreateCommand();

            using (cmd)
            {
                cmd.CommandText = queryText;

                return this.ExecuteNonQueryRetryable(cmd);
            }
        }

        public int QueryNoResults(string queryText, Dictionary<string, object> parms)
        {
            this.CheckConnection();

            MySqlCommand cmd = this.CreateCommand();

            using (cmd)
            {
                cmd.CommandText = queryText;

                foreach (KeyValuePair<string, object> parm in parms)
                {
                    cmd.Parameters.AddValue(parm.Key, parm.Value);
                }

                return this.ExecuteNonQueryRetryable(cmd);
            }
        }

        // ThrowsDeadlockInTransaction: when MySQL finds a deadlock it rolls back the whole transaction, not just the statement
        // that was waiting. Running that one statement again would run it outside the transaction (the connection is back in
        // autocommit), so every statement before it would be lost and the transaction's Commit would commit nothing. A
        // deadlock inside a transaction is therefore thrown, and whoever owns the transaction runs all of it again (the
        // inventory storage does: MySqlStorageImpl.Write). Lock wait timeouts roll back only the statement, and a
        // statement outside a transaction is a transaction of its own, so both are still retried here.
        private int ExecuteNonQueryRetryable(MySqlCommand cmd)
        {
            int retryCount = 0;
            int lastRetryWait = 0;

            while (true)
            {
                try
                {
                    return cmd.ExecuteNonQuery();
                }
                catch (MySqlException e)
                {
                    bool containsDeadlock = false;
                    bool containsTimeout = false;

                    if (e.InnerException != null)
                    {
                        containsDeadlock = e.InnerException.Message.ToLowerInvariant().Contains("deadlock");
                        containsTimeout = e.InnerException.Message.ToLowerInvariant().Contains("timeout");
                    }

                    if (ActiveTransaction != null && (e.Number == (int)RetryableErrors.ER_LOCK_DEADLOCK || containsDeadlock))
                        throw;   // see ThrowsDeadlockInTransaction

                    if (retryCount == MAX_RETRIES ||
                        (e.Number != (int)RetryableErrors.ER_LOCK_DEADLOCK &&
                         e.Number != (int)RetryableErrors.ER_LOCK_WAIT_TIMEOUT &&
                         !containsDeadlock &&
                         !containsTimeout))
                    {
                        throw;
                    }

                    e = null;
                    retryCount++;
                    lastRetryWait = this.RetryWait(lastRetryWait);
                }
            }
        }

        private int RetryWait(int lastRetryWait)
        {
            int waitTime = _rand.Next(MIN_RETRY_WAIT_INTERVAL, MAX_RETRY_WAIT_INTERVAL) + lastRetryWait;
            Thread.Sleep(waitTime * 1000);

            return waitTime;
        }

        /// <summary>
        /// Todo:  this method is a copy and paste of ExecuteNonQueryRetryable, however 
        /// every time I encapsulated it, it made the code a lot more difficult to read.
        /// refactor if possible
        /// </summary>
        /// <param name="cmd"></param>
        /// <returns></returns>
        private IDataReader ExecuteReaderRetryable(MySqlCommand cmd)
        {
            int retryCount = 0;
            int lastRetryWait = 0;

            while (true)
            {
                try
                {
                    return cmd.ExecuteReader();
                }
                catch (MySqlException e)
                {
                    bool containsDeadlock = false;
                    bool containsTimeout = false;

                    if (e.InnerException != null)
                    {
                        containsDeadlock = e.InnerException.Message.ToLowerInvariant().Contains("deadlock");
                        containsTimeout = e.InnerException.Message.ToLowerInvariant().Contains("timeout");
                    }

                    if (ActiveTransaction != null && (e.Number == (int)RetryableErrors.ER_LOCK_DEADLOCK || containsDeadlock))
                        throw;   // see ThrowsDeadlockInTransaction

                    if (retryCount == MAX_RETRIES ||
                        (e.Number != (int) RetryableErrors.ER_LOCK_DEADLOCK &&
                         e.Number != (int) RetryableErrors.ER_LOCK_WAIT_TIMEOUT &&
                         !containsDeadlock && 
                         !containsTimeout))
                    {
                        throw;
                    }

                    e = null;
                    retryCount++;
                    lastRetryWait = this.RetryWait(lastRetryWait);
                }
            }
        }

        #region IDisposable Members

        public void Dispose()
        {
            _conn.Close();
            _conn.Dispose();
        }

        #endregion

        public ITransaction BeginTransaction()
        {
            return new MySQLTransaction(this);
        }
    }
}
