using System;
using System.Collections.Generic;
using System.Text;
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
        private const int DefaultMaxIdLength = 128;
        private const int TextMaxIdLength = 256;

        internal SharedKeyNamespace(string name, SharedKeyRule rule)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Rule = rule;
            MaxIdLength = rule == SharedKeyRule.Text ? TextMaxIdLength : DefaultMaxIdLength;
            Prefix = SharedKeys.Root + ":" + name + ":";
        }

        public string Name { get; }

        public SharedKeyRule Rule { get; }

        /// <summary>The longest id this namespace takes.</summary>
        public int MaxIdLength { get; }

        /// <summary><c>halcyon:name:</c>.</summary>
        public string Prefix { get; }

        /// <exception cref="ArgumentException">The id is empty, too long or has a character the namespace's rule does not allow.</exception>
        public RedisKey Key(string id)
        {
            if (String.IsNullOrEmpty(id))
                throw new ArgumentException("A key needs an id.", nameof(id));
            if (id.Length > MaxIdLength)
                throw new ArgumentException("A key's id in \"" + Name + "\" is at most " + MaxIdLength + " characters.", nameof(id));

            foreach (char c in id)
            {
                if (!Allowed(c))
                    throw new ArgumentException("A key's id in \"" + Name + "\" has a character its namespace does not allow.", nameof(id));
            }

            return Prefix + id;
        }

        /// <summary>The key of a UUID, in its "D" form.</summary>
        public RedisKey Key(Guid id)
        {
            return Key(id.ToString("D"));
        }

        private bool Allowed(char c)
        {
            switch (Rule)
            {
                case SharedKeyRule.Hex:
                    return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || c == '-';
                case SharedKeyRule.Word:
                    return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_' || c == '-';
                default:
                    return c >= ' ' && c <= '~';
            }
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
        public static readonly SharedKeyNamespace Token = new SharedKeyNamespace("token", SharedKeyRule.Hex);

        /// <summary>The admin API's token records, by token identifier.</summary>
        public static readonly SharedKeyNamespace TokenId = new SharedKeyNamespace("tokenid", SharedKeyRule.Hex);

        /// <summary>The admin API's per-user lists of token identifiers.</summary>
        public static readonly SharedKeyNamespace Tokens = new SharedKeyNamespace("tokens", SharedKeyRule.Hex);

        /// <summary>The admin API's per-user not-valid-before markers.</summary>
        public static readonly SharedKeyNamespace NotBefore = new SharedKeyNamespace("notbefore", SharedKeyRule.Hex);

        /// <summary>Login-throttle counters.</summary>
        public static readonly SharedKeyNamespace Throttle = new SharedKeyNamespace("throttle", SharedKeyRule.Text);

        /// <summary>The inventory service's capability registrations, by capability id.</summary>
        public static readonly SharedKeyNamespace Registration = new SharedKeyNamespace("invreg", SharedKeyRule.Hex);

        /// <summary>
        /// The instant-message bridge's rate counters and remembered recipients (handoff brief 41): <c>halcyon:imrate:&lt;kind&gt;-&lt;id&gt;</c>, the id a phone account or an avatar id (letters, digits and hyphens),
        /// or the hex of a hash of a source address, never the address. Every key has a lifetime (a window, or a day for a remembered recipient).
        /// </summary>
        public static readonly SharedKeyNamespace ImRate = new SharedKeyNamespace("imrate", SharedKeyRule.Word);

        /// <summary>
        /// The user server's registry of messaging servers (handoff brief 35 stage 3): <c>halcyon:msgsrv:&lt;first 32 hex digits of the SHA-256 of the server's URI&gt;</c>, one key per
        /// messaging server, holding its URI and its two keys as JSON, with the lease as its lifetime. The keys are credentials: the store holds them as it holds a viewer's secure session id.
        /// </summary>
        public static readonly SharedKeyNamespace MessageServer = new SharedKeyNamespace("msgsrv", SharedKeyRule.Hex);

        /// <summary>
        /// The index of the registry's keys, so a copy can list the messaging servers without scanning the whole keyspace: the one key <c>halcyon:msgsrvidx:0</c>, a sorted set of the
        /// <see cref="MessageServer"/> ids scored by the end of their lease on the store's clock.
        /// </summary>
        public static readonly SharedKeyNamespace MessageServerIndex = new SharedKeyNamespace("msgsrvidx", SharedKeyRule.Hex);

        /// <summary>The largest value of a registry entry: a URI and two keys of at most 256 characters each, as JSON.</summary>
        public const int MessageServerMaxValueBytes = 1536;

        /// <summary>
        /// The admin API's idempotency records (ADR 0037 decision 9, handoff brief 43): <c>halcyon:adminidem:&lt;SHA-256 of administrator id, route and key&gt;</c>, the recorded answer of a typed
        /// operation as JSON, set with <c>SET NX PX</c> and kept 24 hours. The answer holds no secret: the same body the caller was given.
        /// </summary>
        public static readonly SharedKeyNamespace AdminIdempotency = new SharedKeyNamespace("adminidem", SharedKeyRule.Hex);

        /// <summary>
        /// The user server's list of the regions that hold something of a session that its viewer is not attached to as a root (ADR 0048 point 5, A8 stage 4): <c>halcyon:held:&lt;agent id&gt;</c>, a hash of
        /// region handle to <c>&lt;session id&gt;|&lt;end of the entry, milliseconds on the store's clock&gt;</c>, with the key's lifetime the latest end. Only the user server reads and writes it.
        /// </summary>
        public static readonly SharedKeyNamespace Held = new SharedKeyNamespace("held", SharedKeyRule.Hex);

        /// <summary>
        /// The login service's sign-in tokens (ADR 0051 decision 10, brief 123 item C4 stage 1): <c>halcyon:websignin:&lt;SHA-256 of the token, 64 hex digits&gt;</c>, the account and the login session as JSON, with the token's
        /// life (two minutes) as the key's. The token itself is never stored.
        /// </summary>
        public static readonly SharedKeyNamespace WebSignIn = new SharedKeyNamespace("websignin", SharedKeyRule.Hex);

        /// <summary>
        /// The mark a sign-in token leaves when it is exchanged: <c>halcyon:websigninused:&lt;SHA-256 of the token&gt;</c>, holding the hash of the session that exchange made, so that a second exchange of the same token
        /// ends that session. It lives as long as the token could have (the token's life), and no longer.
        /// </summary>
        public static readonly SharedKeyNamespace WebSignInUsed = new SharedKeyNamespace("websigninused", SharedKeyRule.Hex);

        /// <summary>
        /// What links the two steps of a sign-in on the grid pages (ADR 0051 decision 10, the note of 2026-12-15, brief 123 item C6): <c>halcyon:websigninstep:&lt;SHA-256 of the step value&gt;</c>, the account whose password has passed and
        /// the tries left, as JSON, read and deleted in one step and kept for a few minutes. It holds no password and no code, and the value itself is never stored.
        /// </summary>
        public static readonly SharedKeyNamespace WebSignInStep = new SharedKeyNamespace("websigninstep", SharedKeyRule.Hex);

        /// <summary>
        /// The browser sessions: <c>halcyon:websession:&lt;SHA-256 of the session value&gt;</c>, the account, the login session, the anti-forgery value and the time it was made, as JSON, with the session's life (<c>max_hours</c>)
        /// as the key's. The value a browser holds is never stored.
        /// </summary>
        public static readonly SharedKeyNamespace WebSession = new SharedKeyNamespace("websession", SharedKeyRule.Hex);

        /// <summary>
        /// The index of an account's browser sessions: <c>halcyon:websessionof:&lt;account id&gt;</c>, a hash of session hash to <c>&lt;login session id&gt;|&lt;time made&gt;</c>, so that one call ends the sessions of a login
        /// session or of the whole account. At most eight entries; its life is the longest a session lives.
        /// </summary>
        public static readonly SharedKeyNamespace WebSessionOf = new SharedKeyNamespace("websessionof", SharedKeyRule.Hex);

        /// <summary>
        /// The browser sessions' generation: the one key <c>halcyon:websessiongen:0</c>, a number a user server that starts with the browser session off raises by one, so that every session made before is no longer one
        /// when the switch comes on again (review L3 of item C4). It has no lifetime: it is one small key that only ever grows.
        /// </summary>
        public static readonly SharedKeyNamespace WebSessionGeneration = new SharedKeyNamespace("websessiongen", SharedKeyRule.Hex);

        /// <summary>The largest value of a sign-in token's record or its used mark: two ids and a hash.</summary>
        public const int WebSignInMaxValueBytes = 256;

        /// <summary>The largest value of a browser session's record: two ids, an anti-forgery value and a time, as JSON.</summary>
        public const int WebSessionMaxValueBytes = 384;

        /// <summary>The start-up probe's own keys.</summary>
        public static readonly SharedKeyNamespace Probe = new SharedKeyNamespace("probe", SharedKeyRule.Hex);

        private static readonly SharedKeyNamespace[] s_all = { Token, TokenId, Tokens, NotBefore, Throttle, Registration, ImRate, MessageServer, MessageServerIndex, AdminIdempotency, Held, WebSignIn, WebSignInUsed, WebSignInStep, WebSession, WebSessionOf, WebSessionGeneration, Probe };

        /// <summary>Every namespace.</summary>
        public static IReadOnlyList<SharedKeyNamespace> All
        {
            get { return s_all; }
        }

        /// <exception cref="ArgumentException">The value is null or longer than <paramref name="maxBytes"/>.</exception>
        public static void CheckValue(string value, int maxBytes)
        {
            if (value == null)
                throw new ArgumentException("A value is required.", nameof(value));
            if (Encoding.UTF8.GetByteCount(value) > maxBytes)
                throw new ArgumentException("A value is at most " + maxBytes + " bytes.", nameof(value));
        }

        /// <exception cref="ArgumentOutOfRangeException">The lifetime is under a millisecond or over 400 days.</exception>
        public static void CheckTtl(TimeSpan ttl)
        {
            if (ttl < MinTtl || ttl > MaxTtl)
                throw new ArgumentOutOfRangeException(nameof(ttl), "A lifetime is from a millisecond to " + MaxTtl.TotalDays + " days.");
        }
    }
}
