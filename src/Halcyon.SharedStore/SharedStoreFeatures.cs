using System;

namespace Halcyon.SharedStore
{
    /// <summary>
    /// The command families a consumer uses beyond the plumbing's own (strings: <c>SET PX</c>, <c>SET XX</c>, <c>GET</c>, a
    /// two-key <c>MGET</c>, <c>PTTL</c>, <c>EXPIRE</c>, <c>PEXPIREAT</c>, <c>DEL</c> and <c>TIME</c>, which every connection
    /// checks). A consumer that uses <see cref="SharedStoreConnection.Database"/> directly declares what it needs, and the
    /// start-up probe exercises each, so a server whose ACL or command filter refuses one is found at start-up and the
    /// refusal names the family, never a key (ADR 0034 point 5).
    /// </summary>
    [Flags]
    public enum SharedStoreFeatures
    {
        /// <summary>Only the strings the plumbing's own methods use.</summary>
        None = 0,

        /// <summary><c>ZADD</c>, <c>ZRANGEBYSCORE</c> with <c>LIMIT</c>, <c>ZREM</c> and <c>ZREMRANGEBYSCORE</c>.</summary>
        SortedSets = 1,

        /// <summary><c>MULTI</c>/<c>EXEC</c>, and a transaction with a condition (<c>WATCH</c>).</summary>
        Transactions = 2,

        /// <summary><c>SET NX</c> with an expiry and <c>INCR</c>, as a counter with a lifetime.</summary>
        Counters = 4,

        /// <summary><c>HSET</c>, <c>HGETALL</c> and <c>HDEL</c> on one key: a hash.</summary>
        Hashes = 8,

        /// <summary><c>SET NX</c> with an expiry and <c>GETDEL</c>: a value that is read and deleted in one step, so that two callers cannot both have it (the login service's sign-in token, ADR 0051 decision 10).</summary>
        SingleUse = 16,
    }
}
