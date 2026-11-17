using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using MySqlConnector;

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

    internal enum PendingOutcome
    {
        /// <summary>The avatar's row is now a pending link with this account name.</summary>
        Created,

        /// <summary>The avatar already has a row that is not an expired pending one: <see cref="PendingResult.Existing"/> is it.</summary>
        AvatarHasLink,

        /// <summary>Another avatar's row holds that account name (draw another).</summary>
        AccountTaken,
    }

    internal sealed record PendingResult(PendingOutcome Outcome, ImLink Existing);

    /// <summary>A friend of a linked resident who is online and visible to that resident (<c>im_friend_presence</c>): the resident's avatar and phone account, the friend and its two name words.</summary>
    internal sealed record OnlineFriend(Guid Avatar, string Account, Guid Friend, string First, string Last, bool Online = true);

    /// <summary>A friendship as <c>im_friend_presence</c> shows it: the friend's name words and whether the resident may see the friend online right now.</summary>
    internal sealed record FriendState(Guid Friend, string First, string Last, bool Online);

    /// <summary>An account as the bridge needs it: its name words, and whether the grid's rule says it cannot log in (computed by the view <c>im_account_state</c> exactly as <c>PasswordVerifier.IsBlocked</c> does).</summary>
    internal sealed record AccountInfo(Guid Id, string First, string Last, bool Blocked);

    /// <summary>
    /// The bridge's MySQL access, on its own connection string and never through <c>ISimpleDB</c> (brief 37 decision 3, 41 decision 12): <c>im_links</c> (read and write),
    /// <c>mutelist</c> and the view <c>im_account_state</c> (read). Every method takes the caller's cancellation, runs under a command timeout, and keeps no connection open between calls (the
    /// driver pools them), so any copy of the bridge answers any call (ADR 0032). The methods are virtual so a test can stand in for the database with a class of its own
    /// (AGENTS.md rule 2: there is one store, a fake is a test class). A failure is the driver's exception, which the caller logs by type only: its message carries SQL and values.
    /// <para>
    /// The grants that make it least-privilege are in docs/in-world-messaging.md: <c>SELECT</c> on the view <c>im_account_state</c> (core upgrade 10: the id, the two name words and whether the
    /// account is blocked) and on <c>mutelist</c>; <c>SELECT</c> on the view <c>im_friend_presence</c> (core upgrade 12: friendships and who may be seen online, so no grant on <c>agents</c> or <c>userfriends</c>); <c>SELECT</c>, <c>INSERT</c>, <c>UPDATE</c> and <c>DELETE</c> on <c>im_links</c>. <b>No grant on <c>users</c></b>: no password hash, salt or email address
    /// is readable by this process.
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
                {
                    ImLink link = await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadLink(reader) : null;

                    // The column's collation folds case and accents, and a phone account is a name the bridge made: only the exact one is the link's, so a look-alike is no one's.
                    return link != null && String.Equals(link.Account, account, StringComparison.Ordinal) ? link : null;
                }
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

        /// <summary>
        /// The account's name words and whether the grid's rule says it is blocked, or null when there is no such account. Read from the view <c>im_account_state</c> (core upgrade 10), which
        /// computes <c>PasswordVerifier.IsBlocked</c> in the database: the bridge never reads <c>users</c>, so no password hash, salt or email address reaches this process.
        /// </summary>
        public virtual async Task<AccountInfo> GetAccountAsync(Guid id, CancellationToken cancellationToken)
        {
            await using (MySqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (MySqlCommand command = Command(connection, "SELECT username, lastname, blocked FROM im_account_state WHERE UUID = @id"))
            {
                command.Parameters.AddWithValue("@id", id.ToString());
                await using (MySqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        return null;

                    return new AccountInfo(id, reader.GetString(0), reader.GetString(1), Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture) != 0);
                }
            }
        }

        private async Task<ImLink> ReadOneAsync(MySqlConnection connection, string where, string key, CancellationToken cancellationToken)
        {
            await using (MySqlCommand command = Command(connection, "SELECT " + LinkColumns + " FROM im_links WHERE " + where))
            {
                command.Parameters.AddWithValue("@key", key);
                await using (MySqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                    return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadLink(reader) : null;
            }
        }

        /// <summary>One statement with named values; the number of rows it changed (or matched: the driver's default).</summary>
        private async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, object Value)[] values)
        {
            await using (MySqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (MySqlCommand command = Command(connection, sql))
            {
                foreach ((string name, object value) in values)
                    command.Parameters.AddWithValue(name, value);
                return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        // ---- pairing (brief 41 stage 1 item 6, session B) ----------------------------------------------------------------------------------------------

        /// <summary>How long after its invite expires a pending row is kept (and can still be activated): the sweep deletes it after this, never before.</summary>
        public const int PendingGraceSeconds = 120;

        /// <summary>
        /// Takes the avatar's one row as a pending link with a new invite window, atomically (the avatar id is the primary key, so two copies racing for one avatar make one
        /// row): <see cref="PendingOutcome.Created"/>, or <see cref="PendingOutcome.AvatarHasLink"/> with the row that was there (an unexpired pending row, an active one or a
        /// revoked one), or <see cref="PendingOutcome.AccountTaken"/> when another avatar's row holds that account name. A pending row whose invite has run out is replaced.
        /// </summary>
        public virtual async Task<PendingResult> TryCreatePendingAsync(Guid avatarId, string account, int inviteSeconds, CancellationToken cancellationToken)
        {
            await using (MySqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
            {
                // A pending row that has run out may be replaced, once; anything else is another caller's row. Three rounds cover a row vanishing between the statements.
                for (int round = 0; round < 3; round++)
                {
                    try
                    {
                        await using (MySqlCommand insert = Command(connection, "INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES (@avatar, @account, 0, UNIX_TIMESTAMP(), UNIX_TIMESTAMP() + @ttl)"))
                        {
                            insert.Parameters.AddWithValue("@avatar", avatarId.ToString());
                            insert.Parameters.AddWithValue("@account", account);
                            insert.Parameters.AddWithValue("@ttl", inviteSeconds);
                            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                            return new PendingResult(PendingOutcome.Created, null);
                        }
                    }
                    catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
                    {
                        // Either the avatar's row or the account name is taken. An expired pending row of this avatar is deleted (one copy's DELETE wins) and the insert is tried again.
                        await using (MySqlCommand expired = Command(connection, "DELETE FROM im_links WHERE avatarId = @avatar AND state = 0 AND inviteExpiresAt <= UNIX_TIMESTAMP()"))
                        {
                            expired.Parameters.AddWithValue("@avatar", avatarId.ToString());
                            if (await expired.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0)
                                continue;
                        }

                        ImLink existing = await ReadOneAsync(connection, "avatarId = @key", avatarId.ToString(), cancellationToken).ConfigureAwait(false);
                        if (existing != null)
                            return new PendingResult(PendingOutcome.AvatarHasLink, existing);
                        if (await ReadOneAsync(connection, "account = @key", account, cancellationToken).ConfigureAwait(false) != null)
                            return new PendingResult(PendingOutcome.AccountTaken, null);
                    }
                }

                throw new InvalidOperationException("The pending link could not be made.");
            }
        }

        /// <summary>Gives a pending row a new account name (the invite API said the first was reserved or taken). False when the row is no longer that pending row, or the name is taken.</summary>
        public virtual async Task<bool> ReplacePendingAccountAsync(Guid avatarId, string oldAccount, string newAccount, CancellationToken cancellationToken)
        {
            try
            {
                return await ExecuteAsync("UPDATE im_links SET account = @new WHERE avatarId = @avatar AND state = 0 AND account = @old", cancellationToken,
                    ("@new", newAccount), ("@avatar", avatarId.ToString()), ("@old", oldAccount)).ConfigureAwait(false) > 0;
            }
            catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
            {
                return false;
            }
        }

        /// <summary>Deletes the avatar's pending row with this account (the invite could not be made, or the reply could not be delivered). Never an active or revoked row.</summary>
        public virtual async Task<bool> DeletePendingAsync(Guid avatarId, string account, CancellationToken cancellationToken)
        {
            return await ExecuteAsync("DELETE FROM im_links WHERE avatarId = @avatar AND account = @account AND state = 0", cancellationToken, ("@avatar", avatarId.ToString()), ("@account", account)).ConfigureAwait(false) > 0;
        }

        /// <summary>
        /// Makes a pending row active, for exactly this account: only while its invite has not run out by more than <see cref="PendingGraceSeconds"/>. True when this call did it (a second
        /// call, from another copy, is false). Sets <c>activatedAt</c> from the database's clock.
        /// </summary>
        public virtual async Task<bool> ActivateAsync(string account, CancellationToken cancellationToken)
        {
            return await ExecuteAsync("UPDATE im_links SET state = 1, activatedAt = UNIX_TIMESTAMP(), inviteExpiresAt = 0 WHERE account = @account AND state = 0 AND inviteExpiresAt > UNIX_TIMESTAMP() - " + PendingGraceSeconds,
                cancellationToken, ("@account", account)).ConfigureAwait(false) > 0;
        }

        /// <summary>Removes the avatar's pending or active row (the resident's <c>unlink</c>); a revoked row stays. True when a row was removed.</summary>
        public virtual async Task<bool> UnlinkAsync(Guid avatarId, string account, CancellationToken cancellationToken)
        {
            return await ExecuteAsync("DELETE FROM im_links WHERE avatarId = @avatar AND account = @account AND state IN (0, 1)", cancellationToken, ("@avatar", avatarId.ToString()), ("@account", account)).ConfigureAwait(false) > 0;
        }

        /// <summary>Marks a pending or active link revoked (an operator, or the account-state sweep); the row stays so the phone account's name is not reused. True when this call changed it.</summary>
        public virtual async Task<bool> RevokeAsync(Guid avatarId, CancellationToken cancellationToken)
        {
            return await ExecuteAsync("UPDATE im_links SET state = 2, inviteExpiresAt = 0 WHERE avatarId = @avatar AND state IN (0, 1)", cancellationToken, ("@avatar", avatarId.ToString())).ConfigureAwait(false) > 0;
        }

        /// <summary>Deletes the pending rows whose invite ran out more than <see cref="PendingGraceSeconds"/> ago (idempotent: any number of copies may run it); returns how many this call deleted.</summary>
        public virtual async Task<int> SweepExpiredPendingAsync(CancellationToken cancellationToken)
        {
            return await ExecuteAsync("DELETE FROM im_links WHERE state = 0 AND inviteExpiresAt < UNIX_TIMESTAMP() - " + PendingGraceSeconds, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Links a page at a time in avatar-id order, optionally of one state, for the operator's list; one more than <paramref name="take"/> is returned so the caller knows whether there is a next page.</summary>
        public virtual async Task<IReadOnlyList<ImLink>> ListLinksAsync(LinkState? state, int skip, int take, CancellationToken cancellationToken)
        {
            await using (MySqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (MySqlCommand command = Command(connection, "SELECT " + LinkColumns + " FROM im_links" + (state == null ? String.Empty : " WHERE state = @state") + " ORDER BY avatarId LIMIT @take OFFSET @skip"))
            {
                if (state != null)
                    command.Parameters.AddWithValue("@state", (int)state.Value);
                command.Parameters.AddWithValue("@take", take);
                command.Parameters.AddWithValue("@skip", skip);
                List<ImLink> links = new List<ImLink>();
                await using (MySqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        links.Add(ReadLink(reader));
                }

                return links;
            }
        }

        /// <summary>The ids of active links after <paramref name="after"/> in id order, at most <paramref name="take"/> (the account-state sweep walks them in batches).</summary>
        public virtual async Task<IReadOnlyList<Guid>> ListActiveAvatarsAsync(Guid after, int take, CancellationToken cancellationToken)
        {
            await using (MySqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (MySqlCommand command = Command(connection, "SELECT avatarId FROM im_links WHERE state = 1 AND avatarId > @after ORDER BY avatarId LIMIT @take"))
            {
                command.Parameters.AddWithValue("@after", after.ToString());
                command.Parameters.AddWithValue("@take", take);
                List<Guid> ids = new List<Guid>();
                await using (MySqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        ids.Add(Guid.Parse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)));
                }

                return ids;
            }
        }

        // ---- presence (brief 41 stage 2 item 2) --------------------------------------------------------------------------------------------------------

        /// <summary>
        /// The online friends of the residents whose link is active, a page at a time in (avatar id, friend id) order after the cursor: each is a friend the resident may see online right now
        /// (the view <c>im_friend_presence</c> computes both the friendship and the right). Only online rows are read, so a pass costs what the online friends of linked residents cost, not
        /// the friend lists. The link's id is converted to the view's character set so the join can use the friends table's index.
        /// </summary>
        public virtual async Task<IReadOnlyList<OnlineFriend>> GetOnlineFriendsOfLinkedAsync(Guid? afterAvatar, Guid? afterFriend, int take, CancellationToken cancellationToken, bool onlineOnly = true)
        {
            string cursor = afterAvatar == null ? String.Empty : " AND (l.avatarId > @avatar OR (l.avatarId = @avatar AND p.friendId > @friend))";
            await using (MySqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (MySqlCommand command = Command(connection, "SELECT l.avatarId, l.account, p.friendId, p.username, p.lastname, p.online FROM im_links AS l JOIN im_account_state AS a ON a.UUID = CONVERT(l.avatarId USING utf8mb3) AND a.blocked = 0 "
                + "JOIN im_friend_presence AS p ON p.ownerId = CONVERT(l.avatarId USING utf8mb3) WHERE l.state = 1" + (onlineOnly ? " AND p.online = 1" : String.Empty) + cursor + " ORDER BY l.avatarId, p.friendId LIMIT @take"))
            {
                if (afterAvatar != null)
                {
                    command.Parameters.AddWithValue("@avatar", afterAvatar.Value.ToString());
                    command.Parameters.AddWithValue("@friend", (afterFriend ?? Guid.Empty).ToString());
                }

                command.Parameters.AddWithValue("@take", take);
                List<OnlineFriend> rows = new List<OnlineFriend>();
                await using (MySqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        rows.Add(new OnlineFriend(
                            Guid.Parse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)),
                            reader.GetString(1),
                            Guid.Parse(Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture)),
                            reader.GetString(3),
                            reader.GetString(4),
                            Convert.ToInt64(reader.GetValue(5), CultureInfo.InvariantCulture) != 0));
                    }
                }

                return rows;
            }
        }

        /// <summary>The friendship of <paramref name="owner"/> with <paramref name="friend"/> as the view <c>im_friend_presence</c> shows it, or null when the two are not friends.</summary>
        public virtual async Task<FriendState> GetFriendAsync(Guid owner, Guid friend, CancellationToken cancellationToken)
        {
            await using (MySqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
            await using (MySqlCommand command = Command(connection, "SELECT username, lastname, online FROM im_friend_presence WHERE ownerId = @owner AND friendId = @friend"))
            {
                command.Parameters.AddWithValue("@owner", owner.ToString());
                command.Parameters.AddWithValue("@friend", friend.ToString());
                await using (MySqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        return null;
                    return new FriendState(friend, reader.GetString(0), reader.GetString(1), Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture) != 0);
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
