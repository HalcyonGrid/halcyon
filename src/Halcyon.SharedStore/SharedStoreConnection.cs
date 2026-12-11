using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using StackExchange.Redis;

namespace Halcyon.SharedStore
{
    /// <summary>
    /// A process's one connection to the shared store (ADR 0034), opened once at its composition root, given to every consumer
    /// in the process and disposed with it. Concrete, not an interface: there is one RESP connection (AGENTS.md rule 2); each
    /// consumer has its own memory implementation behind its own interface.
    ///
    /// The server is any RESP-compatible one: Valkey 9.1 and Garnet 2.2.12 are the supported servers, each in its default
    /// configuration (plain commands only: no scripting, no modules). Nothing here is specific to a consumer: a new one adds a
    /// namespace in <see cref="SharedKeys"/>, declares the command families it needs in <see cref="SharedStoreFeatures"/>, and
    /// uses the methods below or <see cref="Database"/> through <see cref="Guard{T}"/>.
    ///
    /// What a connection promises:
    /// <list type="bullet">
    /// <item>Every wrapped operation throws <see cref="SharedStoreUnavailableException"/> and nothing else for any failure of the
    /// client (a caller's own cancellation passes through), and logs the exception's type name, never its message.</item>
    /// <item>The connection string, which may hold a password, is never logged, quoted or put in an exception; only the host and port are.</item>
    /// <item>Start-up proves every command family the consumers declared works, and warns once when the server can evict keys.</item>
    /// </list>
    /// </summary>
    public sealed class SharedStoreConnection : IDisposable
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(typeof(SharedStoreConnection));

        private readonly ConnectionMultiplexer m_connection;
        private readonly IDatabase m_db;
        private readonly string m_server;
        private bool m_disposed;

        // One state for the whole connection: the client's own events and every failing operation feed it, so an outage is one warning
        // (however long it lasts and however many requests fail or reconnects are tried) and its end is one line.
        private int m_inOutage;
        private long m_failures;

        private SharedStoreConnection(ConnectionMultiplexer connection, IDatabase database, string server)
        {
            m_connection = connection;
            m_db = database;
            m_server = server;

            if (connection != null)
            {
                connection.ConnectionFailed += (sender, e) => EnterOutage(e.FailureType.ToString());
                // The event is not the end of the outage: a connection reports itself restored before it can answer, and an operation that
                // fails right after would start a second outage. The first operation that succeeds ends it.
                connection.ConnectionRestored += (sender, e) => m_log.Debug("[SHARED STORE]: The connection to the shared store was restored.");
            }
        }

        /// <summary>
        /// Opens the store <paramref name="settings"/> name: parses the connection, connects, proves the commands every consumer
        /// uses, and warns when the server can evict keys.
        /// </summary>
        /// <exception cref="ConfigException">
        /// The settings have a problem, the connection does not parse, the server cannot be reached, or it refuses a command a
        /// consumer needs. No message holds the connection string; they name the server's address.
        /// </exception>
        public static SharedStoreConnection Open(SharedStoreSettings settings, SharedStoreFeatures features = SharedStoreFeatures.None, string clientName = null)
        {
            if (settings == null)
                throw new ArgumentNullException(nameof(settings));

            string[] problems = settings.Problems().ToArray();
            if (problems.Length > 0)
                throw new ConfigException("The shared store cannot be used: " + String.Join(" ", problems));

            return Open(settings.EffectiveConnection(), features, TimeProvider.System, clientName);
        }

        /// <summary>
        /// Opens the store <c>[SharedStore]</c> names in <paramref name="source"/>, or returns null (after one log line saying so) when it
        /// names none: every consumer in the process then keeps its state in the process, and the grid runs one copy of it.
        /// </summary>
        /// <exception cref="ConfigException">See <see cref="Open(SharedStoreSettings, SharedStoreFeatures, string)"/>.</exception>
        public static SharedStoreConnection OpenFromConfig(IConfigSource source, SharedStoreFeatures features = SharedStoreFeatures.None, string clientName = null)
        {
            SharedStoreSettings settings = SharedStoreSettings.FromConfig(source);
            if (!settings.IsConfigured)
            {
                string[] problems = settings.Problems().ToArray();
                if (problems.Length > 0)
                    throw new ConfigException("The shared store cannot be used: " + String.Join(" ", problems));

                m_log.Info("[SHARED STORE]: no shared store ([SharedStore] connection is not set): tokens and registrations are kept in this process; run one copy.");
                return null;
            }

            return Open(settings, features, clientName);
        }

        /// <param name="connection">A StackExchange.Redis configuration string. A secret: it is never logged or quoted.</param>
        /// <param name="localClock">
        /// This process's clock, only to warn when it differs from the server's: nothing is ever judged by it. Tests pass a wrong one
        /// to show that.
        /// </param>
        internal static SharedStoreConnection Open(string connection, SharedStoreFeatures features, TimeProvider localClock, string clientName = null)
        {
            if (String.IsNullOrWhiteSpace(connection))
                throw new ConfigException("[SharedStore] connection is not set: name the shared store (Valkey or Garnet) in [SharedStore] connection or connection_file.");

            localClock ??= TimeProvider.System;

            // Only host:port endpoints and name=value options are accepted: any other form (a URI with a user and a password, user:pw@host, a
            // bare word) cannot be told from a secret, and the library would read it as a host name and this process would print it. The
            // message is fixed: nothing of the string is in it.
            const string NotPlain = "[SharedStore] connection is not a list of host:port endpoints and name=value options (for example valkey:6379,password=...); "
                + "what it holds is not printed. A URI (redis://user:password@host) is not accepted.";
            if (!SharedStoreSettings.IsHostsAndOptionsOnly(connection))
                throw new ConfigException(NotPlain);

            ConfigurationOptions options;
            try
            {
                options = ConfigurationOptions.Parse(connection);
            }
            catch (Exception e) when (e is ArgumentException || e is FormatException || e is NotSupportedException)
            {
                // The parser's message can quote the string, password and all.
                throw new ConfigException("[SharedStore] connection is not a StackExchange.Redis configuration string (" + e.GetType().Name + ").");
            }

            // Every endpoint is printed from here on (the start-up line, every error), so each must be a plain host and port.
            string servers = DescribeEndpoints(options);
            if (servers == null)
                throw new ConfigException(NotPlain);

            // Exceptions without key names, and nothing the library logs on its own.
            options.IncludeDetailInExceptions = false;
            options.IncludePerformanceCountersInExceptions = false;
            options.LoggerFactory = null;
            options.AbortOnConnectFail = true;

            // Fail at once while the server is away, rather than holding requests until a timeout.
            options.BacklogPolicy = BacklogPolicy.FailFast;
            if (String.IsNullOrEmpty(options.ClientName))
                options.ClientName = clientName ?? "halcyon-shared-store";

            ConnectionMultiplexer multiplexer;
            try
            {
                multiplexer = ConnectionMultiplexer.Connect(options);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // Any failure of the client at connect time, not only the ones it is known to throw: its messages can quote the options.
                throw new ConfigException("[SharedStore] the shared store at " + servers + " cannot be reached (" + e.GetType().Name + "). "
                    + "A process does not start without the store it is told to use; check connection and that the server is running.");
            }

            SharedStoreConnection store = new SharedStoreConnection(multiplexer, multiplexer.GetDatabase(), servers);
            DateTimeOffset serverNow = default;
            try
            {
                serverNow = store.ServerNowCore().GetAwaiter().GetResult();
                store.Probe(serverNow, features);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                store.Dispose();
                throw new ConfigException("[SharedStore] the shared store at " + servers + " refused a command the grid needs: " + store.m_probeFamily
                    + " (" + e.GetType().Name + "). Valkey, Garnet and Redis all have them by default; check the server's ACL or command filters.");
            }

            WarnIfKeysCanBeLost(options);

            // Every time is the store's, so a process whose own clock is off is still right; but its log times will not match the
            // store's, which is worth knowing when reading them.
            TimeSpan skew = localClock.GetUtcNow() - serverNow;
            if (skew.Duration() > TimeSpan.FromMinutes(1))
                m_log.WarnFormat("[SHARED STORE]: This process's clock is {0:F0} s {1} the shared store's; stored times are judged by the store's clock, "
                    + "but check the time synchronisation of this host.", skew.Duration().TotalSeconds, skew > TimeSpan.Zero ? "ahead of" : "behind");

            m_log.InfoFormat("[SHARED STORE]: Connected to the shared store at {0}.", servers);
            return store;
        }

        /// <summary>A connection over a database the caller supplies, for tests of the guard.</summary>
        internal static SharedStoreConnection ForTesting(IDatabase database)
        {
            return new SharedStoreConnection(null, database ?? throw new ArgumentNullException(nameof(database)), "(test)");
        }

        /// <summary>
        /// Runs every command family the plumbing's own methods use, and each the consumers declared, once, against keys of its own
        /// that expire at once, so a server with a command filter or an ACL refuses at start-up rather than at the first request.
        /// When something throws, <see cref="m_probeFamily"/> names the family that was being tried.
        /// </summary>
        private void Probe(DateTimeOffset serverNow, SharedStoreFeatures features)
        {
            m_probeFamily = "strings (SET PX, SET XX, MGET of two keys, PEXPIRE, PEXPIREAT, PTTL, DEL)";
            RedisKey probe = SharedKeys.Probe.Key(Guid.NewGuid());
            RedisKey other = SharedKeys.Probe.Key(Guid.NewGuid());
            RedisKey set = SharedKeys.Probe.Key(Guid.NewGuid());
            TimeSpan brief = TimeSpan.FromSeconds(10);
            IDatabase db = m_db;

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

            if ((features & SharedStoreFeatures.SortedSets) != 0)
            {
                m_probeFamily = "sorted sets (ZADD, ZRANGEBYSCORE LIMIT, ZREM, ZREMRANGEBYSCORE)";
                db.SortedSetAdd(set, "probe", Double.PositiveInfinity);
                db.KeyExpire(set, brief);
                db.SortedSetRangeByScore(set, take: 1);
                db.SortedSetRemove(set, "probe");
                db.SortedSetRemoveRangeByScore(set, Double.NegativeInfinity, 0);
                db.KeyDelete(set);
            }

            if ((features & SharedStoreFeatures.Hashes) != 0)
            {
                m_probeFamily = "hashes (HSET, HGETALL, HDEL, PEXPIRE, PTTL)";
                db.HashSet(set, "probe", "1");
                db.KeyExpire(set, brief);
                if (db.HashGetAll(set).Length != 1 || db.KeyTimeToLive(set) == null)
                    throw new RedisException("The hash probe did not read back.");
                db.HashDelete(set, "probe");
                db.KeyDelete(set);
            }

            if ((features & SharedStoreFeatures.SingleUse) != 0)
            {
                m_probeFamily = "single-use values (SET NX PX, GETDEL)";
                if (!db.StringSet(set, "1", brief, When.NotExists) || db.StringSet(set, "2", brief, When.NotExists))
                    throw new RedisException("SET NX did not hold.");
                if (db.StringGetDelete(set) != "1" || db.StringGetDelete(set).HasValue)
                    throw new RedisException("GETDEL did not read and delete.");
            }

            if ((features & (SharedStoreFeatures.Counters | SharedStoreFeatures.Transactions)) != 0)
            {
                m_probeFamily = "counters (MULTI/EXEC with INCR, SET NX, PTTL)";
                ITransaction transaction = db.CreateTransaction();
                _ = transaction.StringSetAsync(probe, 0, brief, When.NotExists);
                _ = transaction.StringIncrementAsync(probe);
                _ = transaction.KeyTimeToLiveAsync(probe);
                if (!transaction.Execute())
                    throw new RedisException("The probe transaction did not run.");
            }

            if ((features & SharedStoreFeatures.Transactions) != 0)
            {
                m_probeFamily = "WATCH (a transaction with a condition)";
                ITransaction conditional = db.CreateTransaction();
                conditional.AddCondition(Condition.StringEqual(probe, 1));
                _ = conditional.KeyDeleteAsync(probe);
                if (!conditional.Execute())
                    throw new RedisException("The conditional probe transaction did not run.");
            }

            db.KeyDelete(probe);
        }

        private string m_probeFamily = "TIME";

        /// <summary>
        /// Review M5: a not-valid-before marker has no expiry and a registration is written once a minute, so a server that
        /// evicts keys under memory pressure (any <c>allkeys-*</c> or <c>volatile-*</c> <c>maxmemory-policy</c>) can drop them: a
        /// revoked token comes back, a viewer's capability is unknown until the region renews it. Warns when the server says it may;
        /// says nothing when it will not say (managed servers often refuse <c>CONFIG</c>), and never stops start-up.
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
                admin.ClientName = "halcyon-shared-store-check";
                using ConnectionMultiplexer connection = ConnectionMultiplexer.Connect(admin);
                IServer server = connection.GetServer(connection.GetEndPoints().First());
                policy = ConfigValue(server, "maxmemory-policy");
                appendOnly = ConfigValue(server, "appendonly");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.DebugFormat("[SHARED STORE]: The server's eviction policy could not be checked ({0}).", e.GetType().Name);
                return;
            }

            if (policy == null)
            {
                m_log.Debug("[SHARED STORE]: The server did not say what its eviction policy is.");
            }
            else if (policy.StartsWith("allkeys-", StringComparison.OrdinalIgnoreCase) || policy.StartsWith("volatile-", StringComparison.OrdinalIgnoreCase))
            {
                m_log.WarnFormat("[SHARED STORE]: The shared store's maxmemory-policy is {0}: under memory pressure it can evict keys, which brings "
                    + "revoked admin tokens back (a user's not-valid-before marker) and makes a viewer's inventory capability unknown until its "
                    + "region renews it. Set maxmemory-policy noeviction on that server (docs/configuration.md, \"The shared store\").", policy);
            }

            if (appendOnly != null && String.Equals(appendOnly, "no", StringComparison.OrdinalIgnoreCase))
            {
                m_log.Info("[SHARED STORE]: The shared store does not keep an append-only file: a restart from an older snapshot "
                    + "forgets revocations made since it. appendonly yes (appendfsync everysec) keeps them (docs/configuration.md, \"The shared store\").");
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

        /// <summary>The endpoints as <c>host:port</c> for logs and errors, or null when one is not a plain host name or IP literal with a port.</summary>
        private static string DescribeEndpoints(ConfigurationOptions options)
        {
            if (options.EndPoints.Count == 0)
                return null;

            List<string> described = new List<string>();
            foreach (System.Net.EndPoint endpoint in options.EndPoints)
            {
                switch (endpoint)
                {
                    case System.Net.DnsEndPoint dns when SharedStoreSettings.IsPrintableHost(dns.Host) && dns.Port > 0 && dns.Port <= 65535:
                        described.Add(dns.Host + ":" + dns.Port);
                        break;
                    case System.Net.IPEndPoint ip when ip.Port > 0 && ip.Port <= 65535:
                        described.Add(ip.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "[" + ip.Address + "]:" + ip.Port : ip.Address + ":" + ip.Port);
                        break;
                    default:
                        return null;
                }
            }
            return String.Join(", ", described);
        }

        /// <summary>
        /// The raw database, for a consumer that needs more than the plumbing's methods (a transaction, a sorted set). Every call
        /// must go through <see cref="Guard{T}"/>, and the command families it uses must be declared in <see cref="SharedStoreFeatures"/>.
        /// </summary>
        public IDatabase Database
        {
            get { return m_db; }
        }

        /// <summary>The server's address, <c>host:port</c>, for logs. Never the connection string.</summary>
        public string Server
        {
            get { return m_server; }
        }

        /// <summary>
        /// The connection's own flag: no round trip. For logs and for a service's status output, never for <c>/health/live</c>,
        /// <c>/health/startup</c> or <c>/health/ready</c> (AGENTS.md rule 10).
        /// </summary>
        public bool IsAvailable
        {
            get { return !m_disposed && (m_connection == null || m_connection.IsConnected); }
        }

        /// <summary>The server's clock (<c>TIME</c>), in whole milliseconds, for any consumer that compares stored times.</summary>
        public Task<DateTimeOffset> ServerNowAsync()
        {
            return Guard(ServerNowCore);
        }

        private async Task<DateTimeOffset> ServerNowCore()
        {
            return ParseServerTime(await m_db.ExecuteAsync("TIME"));
        }

        /// <summary>A <c>TIME</c> reply as whole milliseconds; anything else is a failed store.</summary>
        internal static DateTimeOffset ParseServerTime(RedisResult result)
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

        /// <summary>
        /// Runs a store operation so that whatever goes wrong inside it (the client library's errors, a reply shorter or of another
        /// type than expected, a null, a fault inside <c>ExecuteAsync</c>) comes out as the one <see cref="SharedStoreUnavailableException"/>.
        /// The one exception: an <see cref="OperationCanceledException"/> whose token is <paramref name="caller"/> passes through as itself.
        /// Arguments are checked before this runs, so an <see cref="ArgumentException"/> here is a store reply that did not fit.
        /// </summary>
        public Task<T> Guard<T>(Func<Task<T>> operation, CancellationToken caller = default)
        {
            if (operation == null)
                throw new ArgumentNullException(nameof(operation));
            if (m_disposed)
                return Task.FromException<T>(new SharedStoreUnavailableException());
            return Run(operation, caller, OnFailure, LeaveOutage);
        }

        public async Task Guard(Func<Task> operation, CancellationToken caller = default)
        {
            if (operation == null)
                throw new ArgumentNullException(nameof(operation));
            await Guard(async () =>
            {
                await operation();
                return true;
            }, caller);
        }

        internal static async Task<T> Run<T>(Func<Task<T>> operation, CancellationToken caller = default, Action<Exception> onFailure = null, Action onSuccess = null)
        {
            try
            {
                T result = await operation();
                onSuccess?.Invoke();
                return result;
            }
            catch (SharedStoreUnavailableException)
            {
                throw;
            }
            catch (OperationCanceledException e) when (caller.CanBeCanceled && e.CancellationToken == caller)
            {
                throw;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The type only: the library's messages can name keys.
                (onFailure ?? LogFailureDebug)(e);
                throw new SharedStoreUnavailableException();
            }
        }

        private static void LogFailureDebug(Exception e)
        {
            m_log.DebugFormat("[SHARED STORE]: An operation failed ({0}).", e.GetType().Name);
        }

        /// <summary>
        /// A failed operation starts an outage (one warning) unless it is the server answering with an error for one command, which is
        /// not an outage; every one is a debug line with its exception's type name.
        /// </summary>
        private void OnFailure(Exception e)
        {
            LogFailureDebug(e);
            if (!(e is RedisServerException))
                EnterOutage(e.GetType().Name);
        }

        private void EnterOutage(string cause)
        {
            if (m_disposed)
                return;

            Interlocked.Increment(ref m_failures);
            if (Interlocked.CompareExchange(ref m_inOutage, 1, 0) == 0)
            {
                m_log.WarnFormat("[SHARED STORE]: The shared store cannot be reached ({0}); the services that use it answer as their documentation says until it is back. "
                    + "This is the only warning for this outage.", cause);
            }
        }

        private void LeaveOutage()
        {
            if (Volatile.Read(ref m_inOutage) == 0)
                return;
            if (Interlocked.CompareExchange(ref m_inOutage, 0, 1) == 1)
                m_log.InfoFormat("[SHARED STORE]: The shared store is reachable again ({0} failures during the outage).", Interlocked.Exchange(ref m_failures, 0));
        }

        /// <summary>Writes a value with a lifetime (<c>SET PX</c>, or <c>SET XX</c> with <paramref name="when"/>); false when the condition was not met.</summary>
        /// <exception cref="ArgumentException">The value is over <paramref name="maxBytes"/>, or the lifetime is out of range.</exception>
        public Task<bool> SetAsync(RedisKey key, string value, TimeSpan ttl, int maxBytes = SharedKeys.DefaultMaxValueBytes, When when = When.Always, CancellationToken caller = default)
        {
            SharedKeys.CheckValue(value, maxBytes);
            SharedKeys.CheckTtl(ttl);
            return Guard(() => m_db.StringSetAsync(key, value, ttl, when), caller);
        }

        /// <summary>The value under a key, or null.</summary>
        public Task<string> GetAsync(RedisKey key, CancellationToken caller = default)
        {
            return Guard(async () =>
            {
                RedisValue value = await m_db.StringGetAsync(key);
                return value.IsNull ? null : value.ToString();
            }, caller);
        }

        /// <summary>The value and the lifetime the store has left for it (<c>GET</c> and <c>PTTL</c> in one round trip); a null value when the key is absent.</summary>
        public Task<(string Value, TimeSpan? Ttl)> GetWithTtlAsync(RedisKey key, CancellationToken caller = default)
        {
            return Guard(async () =>
            {
                IBatch batch = m_db.CreateBatch();
                Task<RedisValue> value = batch.StringGetAsync(key);
                Task<TimeSpan?> ttl = batch.KeyTimeToLiveAsync(key);
                batch.Execute();
                RedisValue read = await value;
                TimeSpan? left = await ttl;
                return read.IsNull ? ((string)null, (TimeSpan?)null) : (read.ToString(), left);
            }, caller);
        }

        /// <summary>Removes a key; false when it was not there.</summary>
        public Task<bool> DeleteAsync(RedisKey key, CancellationToken caller = default)
        {
            return Guard(() => m_db.KeyDeleteAsync(key), caller);
        }

        /// <summary>
        /// Gives a key an absolute expiry (<c>PEXPIREAT</c>) so its lifetime does not depend on the writer's clock: pass a time from
        /// <see cref="ServerNowAsync"/> plus a lifetime. False when the key is absent.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">
        /// The time is more than 400 days after the store's clock, or more than a day before it (checked against <see cref="ServerNowAsync"/>,
        /// one more round trip: this host's own clock is not the one the time is relative to). Thrown from the returned task.
        /// </exception>
        public async Task<bool> ExpireAtAsync(RedisKey key, DateTimeOffset at, CancellationToken caller = default)
        {
            DateTimeOffset now = await Guard(ServerNowCore, caller);
            if (at > now + SharedKeys.MaxTtl || at < now - TimeSpan.FromDays(1))
                throw new ArgumentOutOfRangeException(nameof(at), "An expiry is within 400 days after the store's clock.");
            return await Guard(() => m_db.KeyExpireAsync(key, at.UtcDateTime), caller);
        }

        /// <summary>
        /// Counts one on a counter that lives <paramref name="ttlIfNew"/> from its first count, in one transaction so a failure between
        /// two commands cannot leave it with no expiry (review M3); returns the count and the lifetime it has left.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The lifetime is out of range.</exception>
        public Task<(long Count, TimeSpan Remaining)> IncrementAsync(RedisKey key, TimeSpan ttlIfNew, CancellationToken caller = default)
        {
            SharedKeys.CheckTtl(ttlIfNew);
            return Guard(async () =>
            {
                ITransaction transaction = m_db.CreateTransaction();
                _ = transaction.StringSetAsync(key, 0, ttlIfNew, When.NotExists);
                Task<long> counted = transaction.StringIncrementAsync(key);
                Task<TimeSpan?> left = transaction.KeyTimeToLiveAsync(key);
                if (!await transaction.ExecuteAsync())
                    throw new RedisException("The counter transaction did not run.");
                long count = await counted;
                TimeSpan? ttl = await left;

                // A counter written without an expiry by something else is given one here.
                if (ttl == null)
                {
                    await m_db.KeyExpireAsync(key, ttlIfNew);
                    ttl = ttlIfNew;
                }

                return (count, ttl.Value);
            }, caller);
        }

        public void Dispose()
        {
            if (m_disposed)
                return;
            m_disposed = true;
            m_connection?.Dispose();
        }
    }
}
