using System;
using System.Collections.Generic;
using StackExchange.Redis;

namespace Halcyon.SharedStore
{
    /// <summary>What an id may be made of in a key (ADR 0034 point 5, bounded inputs).</summary>
    public enum SharedKeyRule
    {
        /// <summary>Lower-case hex digits and hyphens: a hash, a token identifier, a UUID in its "D" form.</summary>
        Hex,

        /// <summary>Letters, digits, underscore and hyphen.</summary>
        Word,

        /// <summary>
        /// Printable ASCII, space included, at most 256 characters. Only the throttle counters use it: their keys are built by
        /// the login throttle from a purpose, hashes and addresses (<c>viewer:pair:3fa4...:10.0.0.7</c>), which carry colons and dots.
        /// </summary>
        Text,
    }

    /// <summary>One namespace of keys: <c>halcyon:&lt;name&gt;:&lt;id&gt;</c>.</summary>
    public sealed class SharedKeyNamespace
    {
        internal SharedKeyNamespace(string name, SharedKeyRule rule)
        {
            throw new NotImplementedException();
        }

        public string Name { get { throw new NotImplementedException(); } }

        public SharedKeyRule Rule { get { throw new NotImplementedException(); } }

        /// <summary>The longest id this namespace takes.</summary>
        public int MaxIdLength { get { throw new NotImplementedException(); } }

        /// <summary><c>halcyon:name:</c>.</summary>
        public string Prefix { get { throw new NotImplementedException(); } }

        /// <exception cref="ArgumentException">The id is empty, too long or has a character the namespace's rule does not allow.</exception>
        public RedisKey Key(string id)
        {
            throw new NotImplementedException();
        }

        /// <summary>The key of a UUID, in its "D" form.</summary>
        public RedisKey Key(Guid id)
        {
            throw new NotImplementedException();
        }
    }

    /// <summary>
    /// Every namespace of keys the grid keeps in the shared store, in one file, and the bounds on what is put under them. A
    /// consumer adds its namespace here and builds every key through it; nothing else in the code concatenates a key.
    /// </summary>
    public static class SharedKeys
    {
        public const string Root = "halcyon";

        /// <summary>The default largest value, in bytes of its UTF-8 text.</summary>
        public const int DefaultMaxValueBytes = 64 * 1024;

        public static readonly TimeSpan MinTtl = TimeSpan.FromMilliseconds(1);

        public static readonly TimeSpan MaxTtl = TimeSpan.FromDays(400);

        /// <summary>The admin API's token documents, by the SHA-256 of the token.</summary>
        public static readonly SharedKeyNamespace Token = null;

        /// <summary>The admin API's token records, by token identifier.</summary>
        public static readonly SharedKeyNamespace TokenId = null;

        /// <summary>The admin API's per-user lists of token identifiers.</summary>
        public static readonly SharedKeyNamespace Tokens = null;

        /// <summary>The admin API's per-user not-valid-before markers.</summary>
        public static readonly SharedKeyNamespace NotBefore = null;

        /// <summary>Login-throttle counters.</summary>
        public static readonly SharedKeyNamespace Throttle = null;

        /// <summary>The inventory service's capability registrations, by capability id.</summary>
        public static readonly SharedKeyNamespace Registration = null;

        /// <summary>The start-up probe's own keys.</summary>
        public static readonly SharedKeyNamespace Probe = null;

        /// <summary>Every namespace.</summary>
        public static IReadOnlyList<SharedKeyNamespace> All { get { throw new NotImplementedException(); } }

        /// <exception cref="ArgumentException">The value is longer than <paramref name="maxBytes"/>.</exception>
        public static void CheckValue(string value, int maxBytes)
        {
            throw new NotImplementedException();
        }

        /// <exception cref="ArgumentOutOfRangeException">The lifetime is under a millisecond or over 400 days.</exception>
        public static void CheckTtl(TimeSpan ttl)
        {
            throw new NotImplementedException();
        }
    }
}
