using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using log4net;
using MySqlConnector;

namespace Halcyon.OfflineMessages
{
    /// <summary>One position of a message (the viewer's coordinates, as the legacy protocol carries them).</summary>
    public sealed class MessagePosition
    {
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
    }

    /// <summary>The message object of the wire protocol, mirroring <c>GridInstantMessage</c> (docs/offline-messages/api.md).</summary>
    public class OfflineMessage
    {
        public string FromAgentId { get; set; }
        public string FromAgentName { get; set; }
        public string ToAgentId { get; set; }
        public int Dialog { get; set; }
        public bool FromGroup { get; set; }
        public string Message { get; set; }
        public string ImSessionId { get; set; }
        public int Offline { get; set; }
        public MessagePosition Position { get; set; } = new MessagePosition();
        /// <summary>Base64 text, as the table holds it; empty for none.</summary>
        public string BinaryBucket { get; set; }
        public long ParentEstateId { get; set; }
        public string RegionId { get; set; }
        public long Timestamp { get; set; }
    }

    /// <summary>A message a claim handed out: the message and the id of its row, which an acknowledgement names.</summary>
    public sealed class ClaimedMessage : OfflineMessage
    {
        public long Id { get; set; }
    }

    /// <summary>The answer to a store: stored (with the row's id), or refused with one of <see cref="StoreRefusal"/>.</summary>
    public sealed class StoreResult
    {
        public bool Stored { get; set; }
        public long Id { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>The reasons a store is refused: the region turns each into text for the sender (docs/offline-messages/api.md).</summary>
    public static class StoreRefusal
    {
        public const string MailboxFull = "mailbox_full";
        public const string RateLimited = "rate_limited";
        public const string TooLarge = "too_large";
        public const string NotAllowed = "not_allowed";
        public const string UnknownRecipient = "unknown_recipient";
    }

    /// <summary>What a claim returned: the lease's id and the messages, in the order stored.</summary>
    public sealed class ClaimResult
    {
        public string ClaimId { get; set; }
        public List<ClaimedMessage> Messages { get; } = new List<ClaimedMessage>();
    }

    /// <summary>What an acknowledgement did: the rows deleted and the rows released.</summary>
    public sealed class AckResult
    {
        public int Deleted { get; set; }
        public int Released { get; set; }
    }

    /// <summary>The operator's counts: every row held, the rows under a live claim, the rows past their expiry that the purge has not removed yet, and the exhausted ones.</summary>
    public sealed class OfflineCounts
    {
        public long Stored { get; set; }
        public long Claimed { get; set; }
        public long Expired { get; set; }

        /// <summary>Rows that have been handed out <c>max_attempts</c> times, are not held by a region now and have not expired: they will not be claimed again. An operator's signal.</summary>
        public long Exhausted { get; set; }
    }

    /// <summary>
    /// The service's MySQL access (ADR offline-messages/0001). There is no cache and no state in memory: every fact is a row of
    /// <c>offlines</c> or <c>offlinesenderrate</c>, and every comparison of time is the database's own clock (<c>UNIX_TIMESTAMP()</c>), so copies need
    /// no synchronised clocks. Statements are parameterised and carry the command timeout; a deadlock is retried a bounded number of times. The
    /// connection is MySqlConnector's, which connects as utf8mb4 like the shared data layer (never <c>ISimpleDB</c>, whose <c>SET NAMES utf8</c> would
    /// lose an emoji). No log line holds a message's text, a name, SQL or the connection string: ids, counts and exception types only.
    /// </summary>
    public sealed class OfflineStore
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        private const string LogTag = "OFFLINE MESSAGES";

        /// <summary>The most times a statement is tried when MySQL picks it as a deadlock's victim (as the inventory storage does).</summary>
        public const int MaxDeadlockAttempts = 8;

        /// <summary>The rows of one purge statement: small enough that the locks are short, large enough that 5,000 rows is ten statements.</summary>
        public const int PurgeBatch = 500;

        /// <summary>A rate-counter row is purged when its hour is more than this many hours old.</summary>
        public const int RateCounterHours = 2;

        // The claim. One atomic UPDATE: two copies claiming for one agent lock the same rows in the same order (IDX_toAgentId's entries end with
        // the primary key, so the scan is already in id order and there is no filesort), and the second finds the first's rows already leased.
        // A row is claimable when it is unleased or its lease has lapsed, has attempts left, is a dialog on the allow-list (OfflineRules.AllowedDialogs: a
        // lure, typing, a session message or any number the service does not store is never handed out, whoever wrote the row) and has not expired; a row
        // the toolkit wrote has no expiresAt and expires at its timestamp plus the system time to live. EVERY claim counts one attempt (a hand-over): a message that kills the region, or one whose acknowledgement never comes,
        // is handed out at most max_attempts times and not redelivered at every login for its whole life.
        public static readonly string ClaimSql =
            "UPDATE offlines SET claimId = @claim, claimUntil = UNIX_TIMESTAMP() + @lease, attempts = LEAST(attempts + 1, 255) " +
            "WHERE toAgentId = @agent AND (claimId IS NULL OR claimUntil <= UNIX_TIMESTAMP()) AND attempts < @maxAttempts " +
            "AND dialogVal IN (" + String.Join(",", OfflineRules.AllowedDialogs) + ") " +
            "AND COALESCE(expiresAt, messageTimestamp + @systemTtl) > UNIX_TIMESTAMP() " +
            "ORDER BY id LIMIT @limit";

        private const string ReadClaimedSql =
            "SELECT id, fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, " +
            "parentEstateId, regionId, messageTimestamp, offlineVal, attempts, expiresAt IS NULL AS writtenByTheToolkit " +
            "FROM offlines WHERE toAgentId = @agent AND claimId = @claim ORDER BY id";

        // The store: a count of what is waiting (two reads of IDX_toAgentId, no locks) and then a plain INSERT. The caps are therefore a bound and not a lock:
        // they can be exceeded by at most the number of stores for one recipient that are in flight at the same moment (docs/offline-messages/api.md). The
        // single-statement form (INSERT ... SELECT ... WHERE the counts are under the caps) is strict, but InnoDB's shared locks on the rows its subqueries read
        // make two concurrent stores for one recipient deadlock, and a burst of them (measured: 100 at once) runs the bounded retry out and answers 503 to the
        // senders who lost. A cap that is exceeded by a handful beats a message refused for a database reason.
        private static readonly string WaitingSql =
            "SELECT (SELECT COUNT(*) FROM offlines WHERE toAgentId = @to), (SELECT COUNT(*) FROM offlines WHERE toAgentId = @to AND fromAgentId = @from), " +
            "(SELECT COUNT(*) FROM offlines WHERE toAgentId = @to AND dialogVal IN (" + String.Join(",", OfflineRules.SystemDialogs) + "))";

        private const string InsertSql =
            "INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, " +
            "parentEstateId, regionId, messageTimestamp, offlineVal, expiresAt) " +
            "VALUES (@from, @name, @to, @dialog, @fromGroup, @message, @session, @x, @y, @z, @bucket, @estate, @region, @timestamp, @offline, UNIX_TIMESTAMP() + @ttl)";

        private readonly OfflineSettings m_settings;
        private readonly Lazy<string> m_connectionString;

        public OfflineStore(OfflineSettings settings)
        {
            m_settings = settings ?? throw new ArgumentNullException(nameof(settings));
            m_connectionString = new Lazy<string>(() =>
            {
                MySqlConnectionStringBuilder builder = new MySqlConnectionStringBuilder(m_settings.CoreConnectionString);
                builder.DefaultCommandTimeout = (uint)Math.Max(1, (int)m_settings.CommandTimeout.TotalSeconds);
                return builder.ConnectionString;
            });
        }

        private async Task<MySqlConnection> OpenAsync(CancellationToken cancellationToken)
        {
            MySqlConnection connection = new MySqlConnection(m_connectionString.Value);
            try
            {
                await connection.OpenAsync(cancellationToken);
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Runs a statement that takes row locks, trying again when MySQL picks it as a deadlock's victim (error 1213), up to
        /// <see cref="MaxDeadlockAttempts"/> times with a short random pause. The statement is one atomic unit, so a retry repeats nothing that was done.
        /// </summary>
        private static async Task<T> WithDeadlockRetry<T>(Func<Task<T>> statement, CancellationToken cancellationToken)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return await statement();
                }
                catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.LockDeadlock && attempt < MaxDeadlockAttempts)
                {
                    await Task.Delay(Random.Shared.Next(3, 30), cancellationToken);
                }
            }
        }

        private MySqlCommand Command(MySqlConnection connection, string sql, MySqlTransaction transaction = null)
        {
            return new MySqlCommand(sql, connection, transaction) { CommandTimeout = Math.Max(1, (int)m_settings.CommandTimeout.TotalSeconds) };
        }

        // ---- store ----

        /// <summary>
        /// Stores a message: refuses what is not allowed or too large, counts the attempt against the sender's hour, checks the recipient is an account,
        /// and stores it unless a cap is reached (a plain message, a notice or a system message at the mailbox cap first removes an unclaimed plain message of the recipient's,
        /// or failing that one from an object; the system class is held to half the cap). The caps are a bound, not a lock: see <see cref="WaitingSql"/>. The message's ids are valid GUIDs: the endpoint checked them.
        /// </summary>
        /// <exception cref="MySqlException">The database failed; nothing of it is in a message the caller may log.</exception>
        public async Task<StoreResult> StoreAsync(OfflineMessage message, CancellationToken cancellationToken)
        {
            byte dialog = (byte)message.Dialog;
            if (message.Dialog < 0 || message.Dialog > 255 || !OfflineRules.IsAllowed(dialog, message.FromGroup))
                return Refused(StoreRefusal.NotAllowed);

            string text = OfflineRules.CleanText(message.Message);
            string name = OfflineRules.CleanName(message.FromAgentName, OfflineRules.MaxNameCodePoints);
            string bucket = message.BinaryBucket ?? String.Empty;
            if (OfflineRules.Utf8Bytes(text) > m_settings.MaxMessageBytes || DecodedBucketBytes(bucket) > m_settings.MaxBucketBytes)
                return Refused(StoreRefusal.TooLarge);

            Guid from = Guid.Parse(message.FromAgentId);
            Guid to = Guid.Parse(message.ToAgentId);

            using (MySqlConnection connection = await OpenAsync(cancellationToken))
            {
                // The attempt counts whether or not the rest succeeds: a refused store is an attempt too.
                // The hour is a person's: the regions of the grid would share one among them. What they leave for one recipient is bounded below, as anybody's.
                if (!OfflineRules.IsFromTheGrid(from) && await CountAttemptAsync(connection, from, cancellationToken) > m_settings.MaxPerSenderPerHour)
                    return Refused(StoreRefusal.RateLimited);

                using (MySqlCommand recipient = Command(connection, "SELECT 1 FROM users WHERE UUID = @to LIMIT 1"))
                {
                    recipient.Parameters.AddWithValue("@to", to.ToString());
                    if (await recipient.ExecuteScalarAsync(cancellationToken) == null)
                        return Refused(StoreRefusal.UnknownRecipient);
                }

                (long waiting, long fromThisSender, long system) = await CountWaitingAsync(connection, from, to, cancellationToken);

                // The system class (friend and inventory offers, invitations, notices) holds at most half of the box: a crowd of throwaway senders cannot push real
                // mail out of a full mailbox and cannot fill it either.
                if (OfflineRules.IsSystem(dialog) && system >= OfflineRules.MaxSystemPerAgent(m_settings.MaxPerAgent))
                    return Refused(StoreRefusal.MailboxFull);

                if (waiting >= m_settings.MaxPerAgent)
                {
                    // The mailbox is full: a plain message or a system message may take unclaimed messages' places (a plain one first, then one from an object; the same
                    // sender's older ones before anyone else's), and only if its sender is within its own share. The removal and the insert are one transaction, so an
                    // insert that fails never costs a message.
                    if (!OfflineRules.MakesRoom(dialog) || fromThisSender >= m_settings.MaxPerSenderPerAgent)
                        return Refused(StoreRefusal.MailboxFull);

                    long madeRoom = await InsertMakingRoomAsync(connection, message, from, to, dialog, name, text, bucket, cancellationToken);
                    return madeRoom == 0 ? Refused(StoreRefusal.MailboxFull) : new StoreResult { Stored = true, Id = madeRoom };
                }
                else if (fromThisSender >= m_settings.MaxPerSenderPerAgent)
                {
                    return Refused(StoreRefusal.RateLimited);
                }

                return new StoreResult { Stored = true, Id = await InsertAsync(connection, message, from, to, dialog, name, text, bucket, cancellationToken) };
            }
        }

        private static StoreResult Refused(string reason)
        {
            return new StoreResult { Stored = false, Reason = reason };
        }

        /// <summary>Counts one more attempt in the sender's current hour and returns how many that makes: one statement, so concurrent attempts each get their own number.</summary>
        private async Task<long> CountAttemptAsync(MySqlConnection connection, Guid sender, CancellationToken cancellationToken)
        {
            return await WithDeadlockRetry(async () =>
            {
                using (MySqlCommand upsert = Command(connection,
                    "INSERT INTO offlinesenderrate (fromAgentId, hourBucket, attempts) VALUES (@from, UNIX_TIMESTAMP() DIV 3600, LAST_INSERT_ID(1)) " +
                    "ON DUPLICATE KEY UPDATE attempts = LAST_INSERT_ID(attempts + 1)"))
                {
                    upsert.Parameters.AddWithValue("@from", sender.ToString());
                    await upsert.ExecuteNonQueryAsync(cancellationToken);
                }
                using (MySqlCommand read = Command(connection, "SELECT LAST_INSERT_ID()"))
                    return Convert.ToInt64(await read.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
            }, cancellationToken);
        }

        /// <summary>What is waiting for the recipient, how much of it is this sender's and how much is the system class: one statement, reads that take no locks.</summary>
        private async Task<(long Waiting, long FromThisSender, long System)> CountWaitingAsync(MySqlConnection connection, Guid from, Guid to, CancellationToken cancellationToken)
        {
            using (MySqlCommand count = Command(connection, WaitingSql))
            {
                count.Parameters.AddWithValue("@to", to.ToString());
                count.Parameters.AddWithValue("@from", from.ToString());
                using (MySqlDataReader reader = await count.ExecuteReaderAsync(cancellationToken))
                {
                    await reader.ReadAsync(cancellationToken);
                    return (Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture), Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                        Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture));
                }
            }
        }

        private async Task<long> InsertAsync(MySqlConnection connection, OfflineMessage message, Guid from, Guid to, byte dialog, string name, string text,
            string bucket, CancellationToken cancellationToken, MySqlTransaction transaction = null)
        {
            // A plain INSERT takes a lock on the new row only, so concurrent stores for one recipient never deadlock each other.
            using (MySqlCommand insert = Command(connection, InsertSql, transaction))
            {
                insert.Parameters.AddWithValue("@from", from.ToString());
                insert.Parameters.AddWithValue("@name", name);
                insert.Parameters.AddWithValue("@to", to.ToString());
                insert.Parameters.AddWithValue("@dialog", dialog);
                insert.Parameters.AddWithValue("@fromGroup", message.FromGroup ? "true" : "false");
                insert.Parameters.AddWithValue("@message", text);
                insert.Parameters.AddWithValue("@session", Guid.Parse(message.ImSessionId).ToString());
                insert.Parameters.AddWithValue("@x", OfflineRules.FormatPosition(message.Position?.X ?? 0f));
                insert.Parameters.AddWithValue("@y", OfflineRules.FormatPosition(message.Position?.Y ?? 0f));
                insert.Parameters.AddWithValue("@z", OfflineRules.FormatPosition(message.Position?.Z ?? 0f));
                insert.Parameters.AddWithValue("@bucket", bucket);
                insert.Parameters.AddWithValue("@estate", (uint)Math.Clamp(message.ParentEstateId, 0L, (long)UInt32.MaxValue));
                insert.Parameters.AddWithValue("@region", Guid.Parse(message.RegionId).ToString());
                insert.Parameters.AddWithValue("@timestamp", (uint)Math.Clamp(message.Timestamp, 0L, (long)UInt32.MaxValue));
                insert.Parameters.AddWithValue("@offline", (byte)Math.Clamp(message.Offline, 0, 255));
                insert.Parameters.AddWithValue("@ttl", (long)OfflineRules.TtlDays(dialog, m_settings) * 86400);

                await insert.ExecuteNonQueryAsync(cancellationToken);
                return insert.LastInsertedId;
            }
        }

        /// <summary>
        /// Stores a message in a full mailbox by removing, in the same transaction, one unclaimed message of the recipient's: a plain one, and failing that one from an
        /// object, the same sender's oldest first and otherwise the recipient's oldest. Returns the new row's id, or 0 when there is nothing that may give way (the
        /// transaction is rolled back: nothing was removed). If the insert fails the removal is rolled back with it, so a message is never dropped for nothing. The whole
        /// transaction is retried on a deadlock.
        /// </summary>
        private async Task<long> InsertMakingRoomAsync(MySqlConnection connection, OfflineMessage message, Guid from, Guid to, byte dialog, string name, string text,
            string bucket, CancellationToken cancellationToken)
        {
            return await WithDeadlockRetry(async () =>
            {
                using (MySqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken))
                {
                    bool removed = false;
                    foreach (LibreMetaverse.InstantMessageDialog kind in new[] { LibreMetaverse.InstantMessageDialog.MessageFromAgent, LibreMetaverse.InstantMessageDialog.MessageFromObject })
                    {
                        removed = await RemoveOldestAsync(connection, transaction, to, kind, from, cancellationToken)
                            || await RemoveOldestAsync(connection, transaction, to, kind, null, cancellationToken);
                        if (removed)
                            break;
                    }

                    if (!removed)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return 0L;
                    }

                    long id = await InsertAsync(connection, message, from, to, dialog, name, text, bucket, cancellationToken, transaction);
                    await transaction.CommitAsync(cancellationToken);
                    return id;
                }
            }, cancellationToken);
        }

        private async Task<bool> RemoveOldestAsync(MySqlConnection connection, MySqlTransaction transaction, Guid recipient, LibreMetaverse.InstantMessageDialog kind, Guid? sender,
            CancellationToken cancellationToken)
        {
            using (MySqlCommand delete = Command(connection,
                "DELETE FROM offlines WHERE toAgentId = @to AND dialogVal = @kind AND (claimId IS NULL OR claimUntil <= UNIX_TIMESTAMP())" +
                (sender.HasValue ? " AND fromAgentId = @sender" : "") + " ORDER BY id LIMIT 1", transaction))
            {
                delete.Parameters.AddWithValue("@to", recipient.ToString());
                delete.Parameters.AddWithValue("@kind", (byte)kind);
                if (sender.HasValue)
                    delete.Parameters.AddWithValue("@sender", sender.Value.ToString());
                return await delete.ExecuteNonQueryAsync(cancellationToken) == 1;
            }
        }

        private static int DecodedBucketBytes(string bucket)
        {
            if (bucket.Length == 0)
                return 0;

            // Base64 text of n characters holds at most 3n/4 bytes; the exact length needs the padding.
            int padding = bucket.EndsWith("==", StringComparison.Ordinal) ? 2 : bucket.EndsWith("=", StringComparison.Ordinal) ? 1 : 0;
            return Math.Max(0, bucket.Length / 4 * 3 - padding);
        }

        // ---- claim ----

        /// <summary>A stored row that cannot be turned into a message; names the field and nothing of its value.</summary>
        private sealed class UnreadableRowException : Exception
        {
            public UnreadableRowException(string field) : base(field) { Field = field; }
            public string Field { get; }
        }

        /// <summary>The most statements one claim runs when a whole batch of rows turns out to be unreadable: 100 rows each, so 5,000 unreadable rows before a readable one.</summary>
        public const int MaxClaimStatements = 50;

        /// <summary>
        /// Leases up to <c>claim_batch</c> of an agent's messages to the caller and returns them in the order stored. Nothing is deleted: the rows go when
        /// the caller acknowledges them. A message that cannot be read (a row the toolkit wrote with an id that is not a GUID, a bucket that is not base64)
        /// is skipped, logged by id, released and <b>spent</b> (its attempts are set to <c>max_attempts</c>: nothing will make it readable, so it is not claimed
        /// again, and stays until it expires), so it never fails the others and can never block the rows behind it. When a whole batch is unreadable the claim goes
        /// on to the next rows (up to <see cref="MaxClaimStatements"/> statements), so a reply with no messages means the agent has nothing more that can be handed over.
        /// </summary>
        public async Task<ClaimResult> ClaimAsync(Guid agent, CancellationToken cancellationToken)
        {
            ClaimResult result = new ClaimResult { ClaimId = Guid.NewGuid().ToString() };

            using (MySqlConnection connection = await OpenAsync(cancellationToken))
            {
                for (int statement = 0; statement < MaxClaimStatements; statement++)
                {
                    int claimed = await WithDeadlockRetry(async () =>
                    {
                        using (MySqlCommand claim = Command(connection, ClaimSql))
                        {
                            claim.Parameters.AddWithValue("@claim", result.ClaimId);
                            claim.Parameters.AddWithValue("@lease", (long)m_settings.ClaimLease.TotalSeconds);
                            claim.Parameters.AddWithValue("@agent", agent.ToString());
                            claim.Parameters.AddWithValue("@maxAttempts", m_settings.MaxAttempts);
                            claim.Parameters.AddWithValue("@systemTtl", (long)m_settings.TtlDaysSystem * 86400);
                            claim.Parameters.AddWithValue("@limit", m_settings.ClaimBatch);
                            return await claim.ExecuteNonQueryAsync(cancellationToken);
                        }
                    }, cancellationToken);

                    if (claimed == 0)
                        return result;

                    List<long> unreadable = new List<long>();
                    using (MySqlCommand read = Command(connection, ReadClaimedSql))
                    {
                        read.Parameters.AddWithValue("@agent", agent.ToString());
                        read.Parameters.AddWithValue("@claim", result.ClaimId);
                        using (MySqlDataReader reader = await read.ExecuteReaderAsync(cancellationToken))
                        {
                            while (await reader.ReadAsync(cancellationToken))
                            {
                                long id = Convert.ToInt64(reader["id"], CultureInfo.InvariantCulture);
                                if (Convert.ToInt32(reader["attempts"], CultureInfo.InvariantCulture) >= m_settings.MaxAttempts)
                                {
                                    // This hand-over was the last: unless it is acknowledged the row is never claimed again, and nothing else says so. Once per row (an
                                    // exhausted row is not claimable), by id, never the text.
                                    m_log.WarnFormat("[{0}]: Message id {1} for agent {2} has been handed over max_attempts times; if it is not acknowledged it is not claimed again and stays until it expires",
                                        LogTag, id, agent);
                                }

                                try
                                {
                                    result.Messages.Add(ReadRow(reader, id));
                                }
                                catch (UnreadableRowException e)
                                {
                                    // The field's name, never its content.
                                    m_log.WarnFormat("[{0}]: Message id {1} for agent {2} cannot be read (field {3}) and is skipped", LogTag, id, agent, e.Field);
                                    unreadable.Add(id);
                                }
                                catch (Exception e) when (e is FormatException || e is OverflowException || e is InvalidCastException)
                                {
                                    m_log.WarnFormat("[{0}]: Message id {1} for agent {2} cannot be read ({3}) and is skipped", LogTag, id, agent, e.GetType().Name);
                                    unreadable.Add(id);
                                }
                            }
                        }
                    }

                    if (unreadable.Count > 0)
                        await ReleaseAsync(connection, agent, result.ClaimId, unreadable, spend: true, cancellationToken);

                    // Something readable, or the last rows there were: done. A batch of nothing but unreadable rows says nothing about the rows behind it, so go on.
                    if (result.Messages.Count > 0 || claimed < m_settings.ClaimBatch)
                        return result;
                }
            }

            return result;
        }

        private static ClaimedMessage ReadRow(MySqlDataReader reader, long id)
        {
            // Ids are GUIDs; the toolkit may have written anything. An id that is not one makes the row unreadable (a FormatException names the field).
            string fromId = ParseGuidField(reader.GetString("fromAgentId"), "fromAgentId");
            string toId = ParseGuidField(reader.GetString("toAgentId"), "toAgentId");
            string session = ParseGuidField(reader.GetString("messageId"), "imSessionId");
            string region = ParseGuidField(reader.GetString("regionId"), "regionId");
            string bucket = reader.GetString("binaryBucket").Trim();
            if (bucket.Length > 0 && !IsBase64(bucket))
                throw new UnreadableRowException("binaryBucket");

            bool legacy = Convert.ToInt64(reader["writtenByTheToolkit"], CultureInfo.InvariantCulture) != 0;
            return new ClaimedMessage
            {
                Id = id,
                FromAgentId = fromId,
                FromAgentName = OfflineRules.CleanName(reader.GetString("fromAgentName"), OfflineRules.MaxNameCodePoints),
                ToAgentId = toId,
                Dialog = Convert.ToInt32(reader["dialogVal"], CultureInfo.InvariantCulture),
                FromGroup = String.Equals(reader.GetString("fromGroupVal").Trim(), "true", StringComparison.OrdinalIgnoreCase),
                Message = OfflineRules.CleanText(OfflineRules.ReadStoredMessage(reader.GetString("offlineMessage"), legacy)),
                ImSessionId = session,
                Offline = Convert.ToInt32(reader["offlineVal"], CultureInfo.InvariantCulture),
                Position = new MessagePosition
                {
                    X = OfflineRules.ParsePosition(reader.GetString("xPos")),
                    Y = OfflineRules.ParsePosition(reader.GetString("yPos")),
                    Z = OfflineRules.ParsePosition(reader.GetString("zPos")),
                },
                BinaryBucket = bucket,
                ParentEstateId = Convert.ToInt64(reader["parentEstateId"], CultureInfo.InvariantCulture),
                RegionId = region,
                Timestamp = Convert.ToInt64(reader["messageTimestamp"], CultureInfo.InvariantCulture),
            };
        }

        private static string ParseGuidField(string value, string field)
        {
            if (!Guid.TryParse(value.Trim(), out Guid parsed))
                throw new UnreadableRowException(field);
            return parsed.ToString();
        }

        private static bool IsBase64(string text)
        {
            byte[] buffer = new byte[text.Length];
            return Convert.TryFromBase64String(text, buffer, out _);
        }

        // ---- acknowledge ----

        /// <summary>
        /// Deletes exactly the delivered rows that still carry this claim and this agent, and releases the failed ones (each loses its claim at once and
        /// is released: the claim already counted the hand-over). An acknowledgement that arrives after the lease lapsed and another claim took the rows matches nothing: it deletes nothing
        /// and is not an error. An id named both ways is deleted.
        /// </summary>
        public async Task<AckResult> AckAsync(Guid agent, string claimId, IReadOnlyCollection<long> delivered, IReadOnlyCollection<long> failed, CancellationToken cancellationToken)
        {
            AckResult result = new AckResult();
            long[] deliveredIds = delivered.Distinct().ToArray();
            long[] failedIds = failed.Distinct().Except(deliveredIds).ToArray();

            using (MySqlConnection connection = await OpenAsync(cancellationToken))
            {
                if (deliveredIds.Length > 0)
                {
                    result.Deleted = await WithDeadlockRetry(async () =>
                    {
                        // The ids are numbers the service parsed: nothing from the caller's text is in the statement.
                        using (MySqlCommand delete = Command(connection, "DELETE FROM offlines WHERE toAgentId = @agent AND claimId = @claim AND id IN (" + IdList(deliveredIds) + ")"))
                        {
                            delete.Parameters.AddWithValue("@agent", agent.ToString());
                            delete.Parameters.AddWithValue("@claim", claimId);
                            return await delete.ExecuteNonQueryAsync(cancellationToken);
                        }
                    }, cancellationToken);
                }

                if (failedIds.Length > 0)
                    result.Released = await ReleaseAsync(connection, agent, claimId, failedIds, spend: false, cancellationToken);
            }

            return result;
        }

        /// <param name="spend">Also set the rows' attempts to <c>max_attempts</c>: a row that cannot be read is never claimed again.</param>
        private async Task<int> ReleaseAsync(MySqlConnection connection, Guid agent, string claimId, IReadOnlyCollection<long> ids, bool spend, CancellationToken cancellationToken)
        {
            return await WithDeadlockRetry(async () =>
            {
                using (MySqlCommand release = Command(connection,
                    "UPDATE offlines SET claimId = NULL, claimUntil = NULL" + (spend ? ", attempts = GREATEST(attempts, @maxAttempts)" : "") + " " +
                    "WHERE toAgentId = @agent AND claimId = @claim AND id IN (" + IdList(ids) + ")"))
                {
                    release.Parameters.AddWithValue("@agent", agent.ToString());
                    release.Parameters.AddWithValue("@claim", claimId);
                    if (spend)
                        release.Parameters.AddWithValue("@maxAttempts", m_settings.MaxAttempts);
                    return await release.ExecuteNonQueryAsync(cancellationToken);
                }
            }, cancellationToken);
        }

        private static string IdList(IEnumerable<long> ids)
        {
            return String.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture)));
        }

        // ---- operator ----

        /// <summary>The operator's counts. A scan of the table: for a person to read now and then, not for a probe to poll.</summary>
        public async Task<OfflineCounts> CountsAsync(CancellationToken cancellationToken)
        {
            using (MySqlConnection connection = await OpenAsync(cancellationToken))
            using (MySqlCommand command = Command(connection,
                "SELECT COUNT(*), " +
                "COALESCE(SUM(claimId IS NOT NULL AND claimUntil > UNIX_TIMESTAMP()), 0), " +
                "COALESCE(SUM(COALESCE(expiresAt, messageTimestamp + @systemTtl) <= UNIX_TIMESTAMP()), 0), " +
                "COALESCE(SUM(attempts >= @maxAttempts AND (claimId IS NULL OR claimUntil <= UNIX_TIMESTAMP()) AND COALESCE(expiresAt, messageTimestamp + @systemTtl) > UNIX_TIMESTAMP()), 0) FROM offlines"))
            {
                command.Parameters.AddWithValue("@systemTtl", (long)m_settings.TtlDaysSystem * 86400);
                command.Parameters.AddWithValue("@maxAttempts", m_settings.MaxAttempts);
                using (MySqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken))
                {
                    await reader.ReadAsync(cancellationToken);
                    return new OfflineCounts
                    {
                        Stored = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                        Claimed = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                        Expired = Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                        Exhausted = Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture),
                    };
                }
            }
        }

        // ---- purge ----

        /// <summary>
        /// Removes every expired message and every rate-counter row older than <see cref="RateCounterHours"/> hours, in batches of <see cref="PurgeBatch"/>
        /// that walk an index in order, so any number of copies may run it at once: each takes the next rows or finds them gone, never an error, and the
        /// locks of one statement are few and in the same order for every copy. Idempotent and correctness never depends on it (every read ignores an expired
        /// row). Returns the number of messages removed.
        /// </summary>
        public async Task<int> PurgeAsync(CancellationToken cancellationToken)
        {
            int removed = 0;
            using (MySqlConnection connection = await OpenAsync(cancellationToken))
            {
                // Rows the service wrote carry their expiry, and IDX_expiresAt is walked in order.
                removed += await PurgeInBatchesAsync(connection, "DELETE FROM offlines WHERE expiresAt IS NOT NULL AND expiresAt <= UNIX_TIMESTAMP() ORDER BY expiresAt, id LIMIT " + PurgeBatch, null, cancellationToken);
                // Rows the toolkit wrote have none: they expire at their timestamp plus the system time to live.
                removed += await PurgeInBatchesAsync(connection, "DELETE FROM offlines WHERE expiresAt IS NULL AND messageTimestamp + @systemTtl <= UNIX_TIMESTAMP() ORDER BY id LIMIT " + PurgeBatch,
                    (long)m_settings.TtlDaysSystem * 86400, cancellationToken);
                await PurgeInBatchesAsync(connection, "DELETE FROM offlinesenderrate WHERE hourBucket < UNIX_TIMESTAMP() DIV 3600 - " + RateCounterHours + " ORDER BY hourBucket LIMIT " + PurgeBatch, null, cancellationToken);
            }

            return removed;
        }

        private async Task<int> PurgeInBatchesAsync(MySqlConnection connection, string sql, long? systemTtl, CancellationToken cancellationToken)
        {
            int total = 0;
            int batch;
            do
            {
                batch = await WithDeadlockRetry(async () =>
                {
                    using (MySqlCommand delete = Command(connection, sql))
                    {
                        if (systemTtl.HasValue)
                            delete.Parameters.AddWithValue("@systemTtl", systemTtl.Value);
                        return await delete.ExecuteNonQueryAsync(cancellationToken);
                    }
                }, cancellationToken);
                total += batch;
            }
            while (batch >= PurgeBatch);

            return total;
        }
    }
}
