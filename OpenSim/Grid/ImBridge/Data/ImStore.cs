using System;
using System.Data;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using MySqlConnector;
using Halcyon.Security;

namespace Halcyon.ImBridge.Data
{
    internal enum LinkState : byte
    {
        Pending = 0,
        Active = 1,
        Revoked = 2,
    }

    /// <summary>One row of <c>im_links</c>: an avatar and the phone account it is linked to (core upgrade 9).</summary>
    internal sealed record ImLink(Guid AvatarId, string Account, LinkState State, uint CreatedAt, uint? ActivatedAt, uint? LastUsedAt, uint InviteExpiresAt);

    /// <summary>An account as the bridge needs it: its name words, and whether the grid's rule says it cannot log in (<see cref="PasswordVerifier.IsBlocked(string, string, string)"/>).</summary>
    internal sealed record AccountInfo(Guid Id, string First, string Last, bool Blocked);

    /// <summary>
    /// The bridge's MySQL access, on its own connection string and never through <c>ISimpleDB</c> (brief 37 decision 3, 41 decision 12): <c>im_links</c> (read and write),
    /// <c>mutelist</c> and <c>users</c> (read). Every method takes the caller's cancellation, runs under a command timeout, and keeps no connection open between calls (the
    /// driver pools them), so any copy of the bridge answers any call (ADR 0032). The methods are virtual so a test can stand in for the database with a class of its own
    /// (AGENTS.md rule 2: there is one store, a fake is a test class). A failure is the driver's exception, which the caller logs by type only: its message carries SQL and values.
    /// <para>
    /// The grants that make it least-privilege are in docs/in-world-messaging.md: <c>SELECT</c> on <c>mutelist</c>; <c>SELECT</c> on the columns of <c>users</c> read below
    /// (<c>UUID</c>, <c>username</c>, <c>lastname</c>, <c>passwordHash</c>, <c>passwordSalt</c>, <c>email</c>: the three that decide "blocked" are read only to be handed to
    /// <c>PasswordVerifier.IsBlocked</c> and are never kept, logged or returned); <c>SELECT</c>, <c>INSERT</c>, <c>UPDATE</c> and <c>DELETE</c> on <c>im_links</c>.
    /// </para>
    /// </summary>
    internal class ImStore
    {
        private readonly string m_connectionString;
        private readonly int m_commandTimeoutSeconds;

        public ImStore(string connectionString, int commandTimeoutSeconds = 10)
        {
            m_connectionString = connectionString;
            m_commandTimeoutSeconds = commandTimeoutSeconds;
        }

        private async Task<MySqlConnection> OpenAsync(CancellationToken cancellationToken)
        {
            MySqlConnection connection = new MySqlConnection(m_connectionString);
            try
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                return connection;
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        private MySqlCommand Command(MySqlConnection connection, string sql)
        {
            MySqlCommand command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = m_commandTimeoutSeconds;
            return command;
        }

        // The driver reads a char(36) column as a Guid by default, so the id is read as an object and parsed, whichever way the connection string says.
        private static ImLink ReadLink(MySqlDataReader reader)
        {
            return new ImLink(
                Guid.Parse(Convert.ToString(reader.GetValue(reader.GetOrdinal("avatarId")), CultureInfo.InvariantCulture)),
                reader.GetString("account"),
                (LinkState)Convert.ToByte(reader.GetValue(reader.GetOrdinal("state")), CultureInfo.InvariantCulture),
                reader.GetUInt32("createdAt"),
                reader.IsDBNull(reader.GetOrdinal("activatedAt")) ? null : reader.GetUInt32("activatedAt"),
                reader.IsDBNull(reader.GetOrdinal("lastUsedAt")) ? null : reader.GetUInt32("lastUsedAt"),
                reader.GetUInt32("inviteExpiresAt"));
        }

        private const string LinkColumns = "avatarId, account, state, createdAt, activatedAt, lastUsedAt, inviteExpiresAt";

        /// <summary>The link of a phone account (the local part of its address, lowercase), or null.</summary>
        public virtual async Task<ImLink> GetLinkByAccountAsync(string account, CancellationToken cancellationToken)
        {
            await using (MySqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (MySqlCommand command = Command(connection, "SELECT " + LinkColumns + " FROM im_links WHERE account = @account"))
            {
                command.Parameters.AddWithValue("@account", account);
                await using (MySqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                    return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadLink(reader) : null;
            }
        }

        /// <summary>The link of an avatar, or null.</summary>
        public virtual async Task<ImLink> GetLinkByAvatarAsync(Guid avatarId, CancellationToken cancellationToken)
        {
            await using (MySqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (MySqlCommand command = Command(connection, "SELECT " + LinkColumns + " FROM im_links WHERE avatarId = @avatar"))
            {
                command.Parameters.AddWithValue("@avatar", avatarId.ToString());
                await using (MySqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                    return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadLink(reader) : null;
            }
        }

        /// <summary>
        /// Whether <paramref name="recipient"/> has muted <paramref name="sender"/>, read the way the region reads it (<c>MuteListModule.IsMuted</c>): <c>AgentID</c> is the
        /// recipient and <c>MuteID</c> the sender, by avatar id. A mute by name is not honoured anywhere, and that does not change here.
        /// </summary>
        public virtual async Task<bool> IsMutedAsync(Guid recipient, Guid sender, CancellationToken cancellationToken)
        {
            await using (MySqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (MySqlCommand command = Command(connection, "SELECT COUNT(*) FROM mutelist WHERE AgentID = @agent AND MuteID = @mute"))
            {
                command.Parameters.AddWithValue("@agent", recipient.ToString());
                command.Parameters.AddWithValue("@mute", sender.ToString());
                object count = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                return Convert.ToInt64(count, CultureInfo.InvariantCulture) != 0;
            }
        }

        /// <summary>The account's name words and whether it is blocked by the grid's own rule, or null when there is no such account.</summary>
        public virtual async Task<AccountInfo> GetAccountAsync(Guid id, CancellationToken cancellationToken)
        {
            await using (MySqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (MySqlCommand command = Command(connection, "SELECT username, lastname, passwordHash, passwordSalt, email FROM users WHERE UUID = @id"))
            {
                command.Parameters.AddWithValue("@id", id.ToString());
                await using (MySqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        return null;

                    bool blocked = PasswordVerifier.IsBlocked(
                        reader.IsDBNull(2) ? null : reader.GetString(2),
                        reader.IsDBNull(3) ? null : reader.GetString(3),
                        reader.IsDBNull(4) ? null : reader.GetString(4));
                    return new AccountInfo(id, reader.GetString(0), reader.GetString(1), blocked);
                }
            }
        }

        /// <summary>Records that an IM crossed the bridge for this avatar's link, with the database's clock.</summary>
        public virtual async Task TouchLastUsedAsync(Guid avatarId, CancellationToken cancellationToken)
        {
            await using (MySqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (MySqlCommand command = Command(connection, "UPDATE im_links SET lastUsedAt = UNIX_TIMESTAMP() WHERE avatarId = @avatar AND state = 1"))
            {
                command.Parameters.AddWithValue("@avatar", avatarId.ToString());
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
