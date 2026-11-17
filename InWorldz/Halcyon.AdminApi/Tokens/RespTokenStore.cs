/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using StackExchange.Redis;

namespace Halcyon.AdminApi.Tokens
{
    /// <summary>
    /// The token store on a RESP server (ADR 0019 point 4; <c>[AdminApi] token_store = "resp"</c>): Valkey, Garnet or
    /// Redis, shared by every process of a grid, through StackExchange.Redis. Plain commands only (strings, sorted sets,
    /// <c>MULTI</c>/<c>EXEC</c> with <c>WATCH</c>, <c>TIME</c>): no scripting and no modules, so each server's default configuration works.
    ///
    /// Keys:
    /// <list type="bullet">
    /// <item><c>halcyon:token:&lt;sha256 hex&gt;</c>: the principal document, with the sliding lifetime as its TTL, never past the cap.</item>
    /// <item><c>halcyon:notbefore:&lt;user id&gt;</c>: the user's not-valid-before marker, Unix milliseconds, no TTL.</item>
    /// <item><c>halcyon:tokenid:&lt;token id&gt;</c>: the token's record (hash, user, last use), with the cap as its TTL.</item>
    /// <item><c>halcyon:tokens:&lt;user id&gt;</c>: a sorted set of the user's token ids scored by cap, trimmed lazily; for display only.</item>
    /// <item><c>halcyon:throttle:&lt;key&gt;</c>: a login-throttle counter with its window as TTL.</item>
    /// </list>
    /// Issue times and markers come from the server's clock (<c>TIME</c>), so processes whose clocks differ agree on them.
    /// </summary>
    public sealed class RespTokenStore : ITokenStore
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const string KeyPrefix = "halcyon:";

        private readonly ConnectionMultiplexer m_connection;
        private readonly IDatabase m_db;
        private bool m_disposed;

        private readonly TimeProvider m_localClock;

        private RespTokenStore(ConnectionMultiplexer connection, TimeProvider localClock)
        {
            m_connection = connection;
            m_localClock = localClock ?? TimeProvider.System;
            m_db = connection.GetDatabase();
            m_connection.ConnectionFailed += (sender, e) =>
                m_log.WarnFormat("[ADMIN API]: Lost the connection to the RESP token store ({0}); admin requests are refused until it is back.", e.FailureType);
            m_connection.ConnectionRestored += (sender, e) =>
                m_log.Info("[ADMIN API]: The RESP token store is reachable again.");
        }

        /// <summary>
        /// Connects to the server and checks that it answers the commands the store uses.
        /// </summary>
        /// <param name="connection">A StackExchange.Redis configuration string (<c>host:6379,password=...</c>). A secret: it is never logged or quoted.</param>
        /// <exception cref="ConfigException">The string does not parse, or the server cannot be reached or refuses a command. The message names the server's address, never the password.</exception>
        public static RespTokenStore Connect(string connection)
        {
            return Connect(connection, TimeProvider.System);
        }

        /// <param name="localClock">
        /// This process's clock, only to warn when it differs from the server's: no token is ever judged by it. Tests pass a
        /// wrong one to show that.
        /// </param>
        internal static RespTokenStore Connect(string connection, TimeProvider localClock)
        {
            if (String.IsNullOrWhiteSpace(connection))
                throw new ConfigException("[AdminApi] token_store is \"resp\" but no RESP server is configured.");

            ConfigurationOptions options;
            try
            {
                options = ConfigurationOptions.Parse(connection);
            }
            catch (Exception e) when (e is ArgumentException || e is FormatException || e is NotSupportedException)
            {
                // The parser's message can quote the string, password and all.
                throw new ConfigException("[AdminApi] resp_connection is not a StackExchange.Redis configuration string (" + e.GetType().Name + ").");
            }

            // Exceptions without key names (a key holds a hash) and nothing the library logs on its own.
            options.IncludeDetailInExceptions = false;
            options.IncludePerformanceCountersInExceptions = false;
            options.LoggerFactory = null;
            options.AbortOnConnectFail = true;

            // Fail closed at once while the server is away, rather than holding admin requests until a timeout.
            options.BacklogPolicy = BacklogPolicy.FailFast;
            if (String.IsNullOrEmpty(options.ClientName))
                options.ClientName = "halcyon-admin-api";

            string servers = options.EndPoints.Count == 0 ? "(no address)" : String.Join(", ", options.EndPoints.Select(Format));

            ConnectionMultiplexer multiplexer;
            try
            {
                multiplexer = ConnectionMultiplexer.Connect(options);
            }
            catch (Exception e) when (IsStoreFailure(e))
            {
                throw new ConfigException("[AdminApi] the RESP token store at " + servers + " cannot be reached (" + e.GetType().Name + "). "
                    + "The admin API does not start without its token store; check resp_connection and that the server is running.");
            }

            RespTokenStore store = new RespTokenStore(multiplexer, localClock);
            DateTimeOffset serverNow = default;
            string family = "TIME";
            try
            {
                // Every command the store uses, each family once (review L5), against keys of its own that expire at once, so a
                // server with a command filter or an ACL refuses at start-up rather than at the first login. A refusal names the
                // family, never a key.
                string probeId = Guid.NewGuid().ToString("N");
                RedisKey probe = KeyPrefix + "probe:" + probeId;
                RedisKey other = KeyPrefix + "probe:" + probeId + ":other";
                RedisKey set = KeyPrefix + "probe:" + probeId + ":set";
                IDatabase db = store.m_db;
                TimeSpan brief = TimeSpan.FromSeconds(10);

                serverNow = store.ServerNow().GetAwaiter().GetResult();

                family = "strings (SET PX, SET XX, MGET of two keys, PEXPIRE, PEXPIREAT, PTTL, DEL)";
                db.StringSet(probe, "1", brief);
                db.StringSet(other, "2", brief);
                if (!db.StringSet(probe, "3", brief, When.Exists))
                    throw new RedisException("SET XX did not write.");
                RedisValue[] both = db.StringGet(new[] { probe, other });
                if (both.Length != 2 || both[0] != "3" || both[1] != "2")
                    throw new RedisException("MGET did not read both keys.");
                db.KeyExpire(probe, brief);
                db.KeyExpire(other, (serverNow + brief).UtcDateTime);
                if (db.KeyTimeToLive(probe) == null)
                    throw new RedisException("PTTL did not see the expiry.");
                db.KeyDelete(new[] { probe, other });

                family = "sorted sets (ZADD, ZRANGEBYSCORE LIMIT, ZREM, ZREMRANGEBYSCORE)";
                db.SortedSetAdd(set, "probe", Double.PositiveInfinity);
                db.KeyExpire(set, brief);
                db.SortedSetRangeByScore(set, take: 1);
                db.SortedSetRemove(set, "probe");
                db.SortedSetRemoveRangeByScore(set, Double.NegativeInfinity, 0);
                db.KeyDelete(set);

                family = "transactions (MULTI/EXEC with INCR, SET NX, PTTL)";
                ITransaction transaction = db.CreateTransaction();
                _ = transaction.StringSetAsync(probe, 0, brief, When.NotExists);
                _ = transaction.StringIncrementAsync(probe);
                _ = transaction.KeyTimeToLiveAsync(probe);
                if (!transaction.Execute())
                    throw new RedisException("The probe transaction did not run.");

                family = "WATCH (a transaction with a condition)";
                ITransaction conditional = db.CreateTransaction();
                conditional.AddCondition(Condition.StringEqual(probe, 1));
                _ = conditional.KeyDeleteAsync(probe);
                if (!conditional.Execute())
                    throw new RedisException("The conditional probe transaction did not run.");
            }
            catch (Exception e) when (IsStoreFailure(e) || e is IndexOutOfRangeException || e is NullReferenceException)
            {
                store.Dispose();
                throw new ConfigException("[AdminApi] the RESP token store at " + servers + " refused a command the admin API needs: " + family
                    + " (" + e.GetType().Name + "). Valkey, Garnet and Redis all have them by default; check the server's ACL or command filters.");
            }

            WarnIfKeysCanBeLost(options);

            // The store judges every token by the server's clock, so a process whose own clock is off is still right; but its
            // log times will not match the store's, which is worth knowing when reading them.
            TimeSpan skew = store.m_localClock.GetUtcNow() - serverNow;
            if (skew.Duration() > TimeSpan.FromMinutes(1))
                m_log.WarnFormat("[ADMIN API]: This process's clock is {0:F0} s {1} the RESP token store's; tokens are judged by the store's clock, "
                    + "but check the time synchronisation of this host.", skew.Duration().TotalSeconds, skew > TimeSpan.Zero ? "ahead of" : "behind");

            m_log.InfoFormat("[ADMIN API]: Token store: the RESP server at {0}.", servers);
            return store;
        }

        /// <summary>
        /// Review M5: a not-valid-before marker has no expiry and is read, not written, by every request, so a server that
        /// evicts keys under memory pressure (any <c>maxmemory-policy</c> but <c>noeviction</c>, and the <c>volatile-*</c>
        /// ones only spare it by luck) can drop it and bring revoked tokens back. Warns when the server says it may; says
        /// nothing when it will not say (managed servers often refuse <c>CONFIG</c>), and never stops start-up.
        /// </summary>
        private static void WarnIfKeysCanBeLost(ConfigurationOptions options)
        {
            string policy;
            string appendOnly;
            try
            {
                // CONFIG is an admin command: a short connection of its own, so the store's connection never has admin mode.
                ConfigurationOptions admin = options.Clone();
                admin.AllowAdmin = true;
                admin.AbortOnConnectFail = true;
                admin.ClientName = "halcyon-admin-api-check";
                using ConnectionMultiplexer connection = ConnectionMultiplexer.Connect(admin);
                IServer server = connection.GetServer(connection.GetEndPoints().First());
                policy = ConfigValue(server, "maxmemory-policy");
                appendOnly = ConfigValue(server, "appendonly");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                return;
            }

            if (policy != null && !String.Equals(policy, "noeviction", StringComparison.OrdinalIgnoreCase))
            {
                m_log.WarnFormat("[ADMIN API]: The RESP token store's maxmemory-policy is {0}: under memory pressure it can evict a user's "
                    + "not-valid-before marker and so bring revoked tokens back. Set maxmemory-policy noeviction on that server (docs/configuration.md).",
                    policy);
            }

            if (appendOnly != null && String.Equals(appendOnly, "no", StringComparison.OrdinalIgnoreCase))
            {
                m_log.InfoFormat("[ADMIN API]: The RESP token store does not keep an append-only file: a restart from an older snapshot "
                    + "forgets revocations made since it. appendonly yes (appendfsync everysec) keeps them (docs/configuration.md).");
            }
        }

        /// <summary>One <c>CONFIG GET</c> value, or null when the server refuses or does not know the parameter.</summary>
        private static string ConfigValue(IServer server, string parameter)
        {
            try
            {
                KeyValuePair<string, string>[] pairs = server.ConfigGet(parameter);
                string value = pairs.Where(p => String.Equals(p.Key, parameter, StringComparison.OrdinalIgnoreCase)).Select(p => p.Value).FirstOrDefault();
                return String.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                return null;
            }
        }

        private static string Format(System.Net.EndPoint endpoint)
        {
            return endpoint is System.Net.DnsEndPoint dns ? dns.Host + ":" + dns.Port : endpoint.ToString();
        }

        public bool IsAvailable
        {
            get { return !m_disposed && m_connection.IsConnected; }
        }

        private static RedisKey DocumentKey(string hash)
        {
            return KeyPrefix + "token:" + hash;
        }

        private static RedisKey RecordKey(string tokenId)
        {
            return KeyPrefix + "tokenid:" + tokenId;
        }

        private static RedisKey NotBeforeKey(Guid userId)
        {
            return KeyPrefix + "notbefore:" + userId.ToString("D");
        }

        private static RedisKey ListKey(Guid userId)
        {
            return KeyPrefix + "tokens:" + userId.ToString("D");
        }

        private static RedisKey ThrottleKey(string key)
        {
            return KeyPrefix + "throttle:" + key;
        }

        public Task<DateTimeOffset> NowAsync()
        {
            return Guard(ServerNow);
        }

        public async Task<IssuedToken> CreateAsync(NewPrincipal principal)
        {
            TokenRules.Check(principal);
            DateTimeOffset now = await Guard(ServerNow);

            // Outside the guard: a hydration time that is not usable is the caller's mistake, not the store's failure.
            DateTimeOffset issuedAt = TokenRules.IssueTime(principal, now);

            return await Guard(async () =>
            {
                string token = TokenRules.NewToken(principal.UserId);
                Guid userId;
                string hash;
                string tokenId;
                if (!TokenRules.TryParse(token, out userId, out hash, out tokenId))
                    throw new InvalidOperationException("A new token does not parse.");

                PrincipalDocument document = TokenRules.Build(principal, tokenId, issuedAt);
                string json = TokenRules.Serialize(document);

                // One transaction: the record that lets it be revoked by identifier exists whenever the document does.
                ITransaction transaction = m_db.CreateTransaction();
                Task<bool> record = transaction.StringSetAsync(RecordKey(tokenId), TokenRules.Serialize(new TokenRecord { Hash = hash, UserId = userId }),
                    TokenRules.RecordLifetime(document, now), When.Always);
                Task<bool> listed = transaction.SortedSetAddAsync(ListKey(userId), tokenId, TokenRules.ListScore(document));
                Task<long> trimmed = transaction.SortedSetRemoveRangeByScoreAsync(ListKey(userId), Double.NegativeInfinity, now.ToUnixTimeMilliseconds());
                Task<bool> stored = transaction.StringSetAsync(DocumentKey(hash), json, TokenRules.DocumentLifetime(document, now), When.Always);
                if (!await transaction.ExecuteAsync())
                    throw new RedisException("The token transaction did not run.");
                await Task.WhenAll(record, listed, trimmed, stored);
                if (!stored.Result || !record.Result)
                    throw new RedisException("The token was not stored.");

                return new IssuedToken(token, TokenRules.DeserializeDocument(json));
            });
        }

        public Task<TokenCheck> ValidateAsync(string token)
        {
            return Judge(token, refresh: true);
        }

        public Task<TokenCheck> PeekAsync(string token)
        {
            return Judge(token, refresh: false);
        }

        private Task<TokenCheck> Judge(string token, bool refresh)
        {
            Guid userId;
            string hash;
            string tokenId;
            if (!TokenRules.TryParse(token, out userId, out hash, out tokenId))
            {
                ThrowIfDisposed();
                return Task.FromResult(TokenCheck.Refused(TokenRefusal.Malformed));
            }

            return Guard(async () =>
            {
                // One read: the document, the user's marker and the token's record, pipelined with the server's clock. Every
                // time a token is judged by, its issue, cap and last use, is on that clock, so a process whose own clock is
                // behind or ahead neither keeps a token past its cap nor skips a write-back (review M4).
                IBatch read = m_db.CreateBatch();
                Task<RedisValue[]> reading = read.StringGetAsync(new[] { DocumentKey(hash), NotBeforeKey(userId), RecordKey(tokenId) });
                Task<RedisResult> clock = read.ExecuteAsync("TIME");
                read.Execute();
                RedisValue[] values = await reading;
                DateTimeOffset now = ParseTime(await clock);
                if (values == null || values.Length != 3)
                    throw new RedisException("The token read came back short.");

                PrincipalDocument document = TokenRules.DeserializeDocument(values[0].IsNull ? null : values[0].ToString());
                if (document == null && !values[0].IsNull)
                    m_log.Warn("[ADMIN API]: A token's document in the store is not one the admin API wrote; the token is refused.");

                TokenRefusal refusal = TokenRules.Judge(document, userId, tokenId, ReadMarker(values[1]), now);
                if (refusal != TokenRefusal.None)
                    return TokenCheck.Refused(refusal);

                TokenRecord record = TokenRules.DeserializeRecord(values[2].IsNull ? null : values[2].ToString());
                if (refresh && TokenRules.RefreshDue(record?.LastUsedAt, document.IdleTimeout, now))
                {
                    if (BeforeWriteBack != null)
                        await BeforeWriteBack();

                    IBatch batch = m_db.CreateBatch();
                    // An absolute deadline on the server's clock (PEXPIREAT), so not even the round trip is added to the cap.
                    TimeSpan? lifetime = TokenRules.DocumentLifetime(document, now);
                    Task<bool> extended = document.IdleTimeout == null || lifetime == null
                        ? Task.FromResult(true)
                        : batch.KeyExpireAsync(DocumentKey(hash), (now + lifetime.Value).UtcDateTime);
                    Task<bool> touched = record == null
                        ? Task.FromResult(true)
                        : batch.StringSetAsync(RecordKey(tokenId), TokenRules.Serialize(new TokenRecord { Hash = hash, UserId = userId, LastUsedAt = now }),
                            TokenRules.RecordLifetime(document, now), When.Exists);
                    batch.Execute();
                    await Task.WhenAll(extended, touched);

                    // EXPIRE on a key that is gone does not bring it back: the token was revoked or lapsed while this read it.
                    if (!extended.Result)
                        return TokenCheck.Refused(TokenRefusal.Unknown);
                }

                return TokenCheck.Valid(document);
            });
        }

        public Task<bool> RevokeAsync(string tokenId)
        {
            if (!TokenRules.IsTokenId(tokenId))
            {
                ThrowIfDisposed();
                return Task.FromResult(false);
            }

            return Guard(async () =>
            {
                RedisValue value = await m_db.StringGetAsync(RecordKey(tokenId));
                TokenRecord record = TokenRules.DeserializeRecord(value.IsNull ? null : value.ToString());
                if (record == null)
                    return false;

                ITransaction transaction = m_db.CreateTransaction();
                Task<bool> deleted = transaction.KeyDeleteAsync(DocumentKey(record.Hash));
                Task<bool> forgotten = transaction.KeyDeleteAsync(RecordKey(tokenId));
                Task<bool> unlisted = transaction.SortedSetRemoveAsync(ListKey(record.UserId), tokenId);
                if (!await transaction.ExecuteAsync())
                    throw new RedisException("The revocation transaction did not run.");
                await Task.WhenAll(deleted, forgotten, unlisted);
                return deleted.Result;
            });
        }

        public Task<DateTimeOffset> RevokeAllAsync(Guid userId)
        {
            return RevokeAllCore(userId, null);
        }

        public async Task<DateTimeOffset> RevokeAllAtAsync(Guid userId, DateTimeOffset at)
        {
            at = TokenRules.Truncate(at);

            // Outside the guard: a time this far ahead is the caller's clock being wrong, not the store failing.
            TokenRules.CheckRevokeTime(at, await Guard(ServerNow));
            return await RevokeAllCore(userId, at);
        }

        /// <param name="at">The time to revoke up to; null: the store's clock now.</param>
        private Task<DateTimeOffset> RevokeAllCore(Guid userId, DateTimeOffset? at)
        {
            return Guard(async () =>
            {
                // The marker only ever moves forward: two revocations at once, or one after the server's clock stepped back,
                // must not write an older marker over a newer one and so bring tokens back (review M1). A compare-and-set
                // without scripting: WATCH the key (a transaction condition), and retry if another writer got in first.
                //
                // Review F6: this process's own callers take turns (a gate per store), so contention is between processes and
                // not between tasks: 200 callers at once used to lose the race 32 times over and report the store as down. A
                // retry waits a short random time first, so processes that collided do not collide again in step.
                if (!await m_markerGate.WaitAsync(MarkerGateTimeout))
                    throw new RedisException("The revocations queued for this store did not get their turn.");
                try
                {
                    RedisKey key = NotBeforeKey(userId);
                    for (int attempt = 0; attempt < MaxMarkerAttempts; attempt++)
                    {
                        long wanted = TokenRules.NotBeforeFor(at ?? await ServerNow());
                        RedisValue existing = await m_db.StringGetAsync(key);
                        long current;
                        if (!existing.IsNull && existing.TryParse(out current) && current >= wanted)
                            return DateTimeOffset.FromUnixTimeMilliseconds(current);

                        if (BetweenMarkerReadAndWrite != null)
                            await BetweenMarkerReadAndWrite();

                        // Absent, older, or not a number (which refuses everything until now, as the new marker does): replace it.
                        ITransaction transaction = m_db.CreateTransaction();
                        transaction.AddCondition(existing.IsNull ? Condition.KeyNotExists(key) : Condition.StringEqual(key, existing));
                        _ = transaction.StringSetAsync(key, wanted);
                        if (await transaction.ExecuteAsync())
                            return DateTimeOffset.FromUnixTimeMilliseconds(wanted);

                        await Task.Delay(Random.Shared.Next(1, 4 * (attempt + 2)));
                    }
                }
                finally
                {
                    m_markerGate.Release();
                }

                throw new RedisException("The not-valid-before marker kept changing under the revocation.");
            });
        }

        /// <summary>One revocation at a time from this store: see <see cref="RevokeAllCore"/>.</summary>
        private readonly SemaphoreSlim m_markerGate = new SemaphoreSlim(1, 1);

        private static readonly TimeSpan MarkerGateTimeout = TimeSpan.FromSeconds(30);

        private const int MaxMarkerAttempts = 32;

        /// <summary>Tests only: runs between a revocation's read of the marker and its write, to land another writer's marker in that gap.</summary>
        internal Func<Task> BetweenMarkerReadAndWrite { get; set; }

        /// <summary>Tests only: runs between a validation's read and its write-back, to race a revocation into that gap.</summary>
        internal Func<Task> BeforeWriteBack { get; set; }

        public Task<TokenSummary> FindAsync(string tokenId)
        {
            if (!TokenRules.IsTokenId(tokenId))
            {
                ThrowIfDisposed();
                return Task.FromResult<TokenSummary>(null);
            }

            return Guard(async () =>
            {
                RedisValue value = await m_db.StringGetAsync(RecordKey(tokenId));
                TokenRecord record = TokenRules.DeserializeRecord(value.IsNull ? null : value.ToString());
                if (record == null)
                    return null;
                IBatch read = m_db.CreateBatch();
                Task<RedisValue[]> reading = read.StringGetAsync(new[] { DocumentKey(record.Hash), NotBeforeKey(record.UserId) });
                Task<RedisResult> clock = read.ExecuteAsync("TIME");
                read.Execute();
                RedisValue[] values = await reading;
                if (values == null || values.Length != 2)
                    throw new RedisException("The token read came back short.");
                return Summary(record, tokenId, values[0], values[1], ParseTime(await clock));
            });
        }

        public Task<IReadOnlyList<TokenSummary>> ListAsync(Guid userId)
        {
            return Guard<IReadOnlyList<TokenSummary>>(async () =>
            {
                DateTimeOffset now = await ServerNow();
                RedisKey list = ListKey(userId);
                await m_db.SortedSetRemoveRangeByScoreAsync(list, Double.NegativeInfinity, now.ToUnixTimeMilliseconds());
                RedisValue[] ids = await m_db.SortedSetRangeByScoreAsync(list, take: TokenRules.MaxListed);
                string[] tokenIds = ids.Select(id => id.ToString()).Where(TokenRules.IsTokenId).ToArray();
                if (tokenIds.Length == 0)
                    return Array.Empty<TokenSummary>();

                RedisValue[] recordValues = await m_db.StringGetAsync(tokenIds.Select(RecordKey).ToArray());
                TokenRecord[] records = recordValues.Select(v => TokenRules.DeserializeRecord(v.IsNull ? null : v.ToString())).ToArray();

                List<RedisKey> keys = new List<RedisKey> { NotBeforeKey(userId) };
                keys.AddRange(records.Where(r => r != null).Select(r => DocumentKey(r.Hash)));
                RedisValue[] values = await m_db.StringGetAsync(keys.ToArray());
                if (recordValues == null || recordValues.Length != tokenIds.Length || values == null || values.Length != keys.Count)
                    throw new RedisException("The listing read came back short.");

                List<TokenSummary> summaries = new List<TokenSummary>();
                List<RedisValue> gone = new List<RedisValue>();
                int next = 1;
                for (int i = 0; i < tokenIds.Length; i++)
                {
                    if (records[i] == null)
                    {
                        gone.Add(tokenIds[i]);
                        continue;
                    }

                    TokenSummary summary = Summary(records[i], tokenIds[i], values[next++], values[0], now);
                    if (summary != null && summary.Principal.UserId == userId)
                        summaries.Add(summary);
                }

                // Lazy trimming: identifiers whose record has gone (revoked elsewhere, or lapsed).
                if (gone.Count > 0)
                    await m_db.SortedSetRemoveAsync(list, gone.ToArray());

                return summaries.OrderBy(s => s.Principal.IssuedAt).ToList();
            });
        }

        public Task<ThrottleCount> IncrementThrottleAsync(string key, TimeSpan window)
        {
            TokenRules.CheckThrottle(key, window);
            return Guard(async () =>
            {
                // One transaction (review M3): the counter is created with its window as expiry (SET 0 PX NX) and counted in the
                // same step, so no failure between two calls can leave it without one.
                RedisKey redisKey = ThrottleKey(key);
                ITransaction transaction = m_db.CreateTransaction();
                _ = transaction.StringSetAsync(redisKey, 0, window, When.NotExists);
                Task<long> counted = transaction.StringIncrementAsync(redisKey);
                Task<TimeSpan?> left = transaction.KeyTimeToLiveAsync(redisKey);
                if (!await transaction.ExecuteAsync())
                    throw new RedisException("The throttle transaction did not run.");
                long count = await counted;
                TimeSpan? ttl = await left;

                // A counter written without an expiry by something else (an older version) is given one here.
                if (ttl == null)
                {
                    await m_db.KeyExpireAsync(redisKey, window);
                    ttl = window;
                }

                return new ThrottleCount(count, ttl.Value);
            });
        }

        public Task<long> GetThrottleAsync(string key)
        {
            TokenRules.CheckThrottle(key, null);
            return Guard(async () =>
            {
                RedisKey redisKey = ThrottleKey(key);
                IBatch batch = m_db.CreateBatch();
                Task<RedisValue> read = batch.StringGetAsync(redisKey);
                Task<TimeSpan?> left = batch.KeyTimeToLiveAsync(redisKey);
                batch.Execute();
                RedisValue value = await read;
                TimeSpan? ttl = await left;
                if (value.IsNull)
                    return 0L;

                // A counter with no window would refuse for ever: it is dropped, not trusted (review M3).
                if (ttl == null)
                {
                    await m_db.KeyDeleteAsync(redisKey);
                    return 0L;
                }

                long count;
                return value.TryParse(out count) ? count : 0L;
            });
        }

        public Task ResetThrottleAsync(string key)
        {
            TokenRules.CheckThrottle(key, null);
            return Guard(async () =>
            {
                await m_db.KeyDeleteAsync(ThrottleKey(key));
                return true;
            });
        }

        /// <param name="now">The server's clock.</param>
        private static TokenSummary Summary(TokenRecord record, string tokenId, RedisValue documentValue, RedisValue markerValue, DateTimeOffset now)
        {
            PrincipalDocument document = TokenRules.DeserializeDocument(documentValue.IsNull ? null : documentValue.ToString());
            if (TokenRules.Judge(document, record.UserId, tokenId, ReadMarker(markerValue), now) != TokenRefusal.None)
                return null;
            return new TokenSummary(document, record.LastUsedAt);
        }

        private static long? ReadMarker(RedisValue value)
        {
            long marker;
            if (value.IsNull)
                return null;

            // A marker that is not a number cannot be trusted to be in the past: refuse everything for that user.
            return value.TryParse(out marker) ? marker : Int64.MaxValue;
        }

        /// <summary>The server's clock (<c>TIME</c>), whole milliseconds.</summary>
        private async Task<DateTimeOffset> ServerNow()
        {
            return ParseTime(await m_db.ExecuteAsync("TIME"));
        }

        /// <summary>A <c>TIME</c> reply as whole milliseconds; anything else is a failed store.</summary>
        private static DateTimeOffset ParseTime(RedisResult result)
        {
            RedisResult[] parts = result == null || result.IsNull ? null : (RedisResult[])result;
            if (parts == null || parts.Length != 2 || parts[0] == null || parts[1] == null)
                throw new RedisException("The server's TIME reply is not two numbers.");
            long seconds = (long)parts[0];
            long microseconds = (long)parts[1];
            if (seconds < 0 || seconds > 253402300799L || microseconds < 0 || microseconds >= 1000000)
                throw new RedisException("The server's TIME reply is out of range.");
            return DateTimeOffset.FromUnixTimeMilliseconds(seconds * 1000 + microseconds / 1000);
        }

        private Task<T> Guard<T>(Func<Task<T>> operation)
        {
            ThrowIfDisposed();
            return FailClosed(operation);
        }

        /// <summary>
        /// Runs a store operation so that whatever goes wrong inside it (the client library's errors, a reply shorter or of
        /// another type than expected, a null, a cancellation the library made) comes out as the one
        /// <see cref="TokenStoreUnavailableException"/> the contract promises (review L1). No caller can cancel these
        /// operations, so a cancellation is the store's failure too. The arguments are checked before this runs, so an
        /// <see cref="ArgumentException"/> here is a store reply that did not fit, not the caller's mistake.
        /// </summary>
        internal static async Task<T> FailClosed<T>(Func<Task<T>> operation)
        {
            try
            {
                return await operation();
            }
            catch (TokenStoreUnavailableException)
            {
                throw;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The type only: the library's messages can name keys, and a key holds a hash.
                m_log.WarnFormat("[ADMIN API]: The RESP token store failed ({0}); the request is refused.", e.GetType().Name);
                throw new TokenStoreUnavailableException();
            }
        }

        private static bool IsStoreFailure(Exception e)
        {
            return e is RedisException || e is TimeoutException || e is ObjectDisposedException || e is InvalidCastException
                || (e is AggregateException aggregate && aggregate.InnerExceptions.All(IsStoreFailure));
        }

        private void ThrowIfDisposed()
        {
            if (m_disposed)
                throw new TokenStoreUnavailableException();
        }

        public void Dispose()
        {
            if (m_disposed)
                return;
            m_disposed = true;
            m_connection.Dispose();
        }
    }
}
