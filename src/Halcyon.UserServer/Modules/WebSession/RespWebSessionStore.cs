using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.SharedStore;
using StackExchange.Redis;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// The sign-in tokens and the browser sessions in the grid's shared store (ADR 0051 decisions 10 and 17, ADR 0034). Four namespaces, every key built from a hash or an account id and never from a value a browser holds:
    /// <c>halcyon:websignin:&lt;token hash&gt;</c> (the account and the login session, for the token's life), <c>halcyon:websigninused:&lt;token hash&gt;</c> (the hash of the session the exchange made, for the same life),
    /// <c>halcyon:websession:&lt;session hash&gt;</c> (the record, for the session's life) and <c>halcyon:websessionof:&lt;account id&gt;</c> (a hash of session hash to <c>&lt;login session&gt;|&lt;made&gt;</c>, so a login session's or an
    /// account's sessions end with one call). The token is read and deleted in one step (<c>GETDEL</c>): two copies of the user server cannot both have it. Every method blocks on the store's tasks (every caller is a thread of
    /// the user server's HTTP handler or of the login) and throws <see cref="SharedStoreUnavailableException"/> when the store cannot be reached.
    /// </summary>
    /// <remarks>
    /// The exchange is a take and an open, in that order, and it is safe against two posts of one token at the same time without a script: the first to set the used mark (<c>SET NX</c>) is the exchange; any other post,
    /// whether it arrives before or after, is the replay, which deletes the token if it is still there (first) and then the mark, and ends the session the mark names. The first exchange checks the mark is still its own after it has written its session: if a replay took the mark
    /// in between, it ends its own session, so that no session survives two posts of one token. A made-up token reads nothing and writes nothing.
    /// </remarks>
    public sealed class RespWebSessionStore : IWebSessionStore
    {
        /// <summary>The command families it uses beyond strings: a hash, and a value read and deleted in one step.</summary>
        public const SharedStoreFeatures RequiredFeatures = SharedStoreFeatures.Hashes | SharedStoreFeatures.SingleUse;

        private readonly SharedStoreConnection m_store;

        public RespWebSessionStore(SharedStoreConnection store)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
        }

        /// <summary>The key of the generation: one key, never scanned for (ADR 0034).</summary>
        private static RedisKey GenerationKey
        {
            get { return SharedKeys.WebSessionGeneration.Key("0"); }
        }

        /// <summary>The key of the page-made sessions' generation: a second key of the same namespace (so the same ACL pattern allows it), raised by a user server that starts with the sign-in page off.</summary>
        private static RedisKey PageGenerationKey
        {
            get { return SharedKeys.WebSessionGeneration.Key("1"); }
        }

        /// <summary>
        /// The generation the sessions are made under: the number in <c>halcyon:websessiongen:0</c>, or 0 when the key is not there. A value that is not a number is an error and not 0: reading it as 0 would bring back the
        /// sessions an earlier bump ended.
        /// </summary>
        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached.</exception>
        public long ReadGeneration()
        {
            RedisValue value = m_store.Guard(() => m_store.Database.StringGetAsync(GenerationKey)).GetAwaiter().GetResult();
            if (value.IsNull)
                return 0;
            if (!long.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out long generation))
                throw new InvalidOperationException("The generation of the browser sessions in the shared store is not a number.");
            return generation;
        }

        /// <summary>
        /// Raises the generation by one (one <c>INCR</c>, which makes the key at 1 when it is not there) and says what it is now: what a user server that starts with the browser session off does, so that a session made
        /// before is of an earlier generation and is no session when the switch comes on again (review L3 of item C4). The key has no lifetime.
        /// </summary>
        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached.</exception>
        public static long BumpGeneration(SharedStoreConnection store)
        {
            if (store == null)
                throw new ArgumentNullException(nameof(store));
            return store.Guard(() => store.Database.StringIncrementAsync(GenerationKey)).GetAwaiter().GetResult();
        }

        /// <summary>
        /// The generation of the sessions the sign-in page made: the number in <c>halcyon:websessiongen:1</c>, or 0 when the key is not there; a value that is not a number is an error and not 0, as for <see cref="ReadGeneration"/>.
        /// </summary>
        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached.</exception>
        public long ReadPageGeneration()
        {
            RedisValue value = m_store.Guard(() => m_store.Database.StringGetAsync(PageGenerationKey)).GetAwaiter().GetResult();
            if (value.IsNull)
                return 0;
            if (!long.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out long generation))
                throw new InvalidOperationException("The generation of the sign-in page's sessions in the shared store is not a number.");
            return generation;
        }

        /// <summary>Raises the page-made sessions' generation by one (one <c>INCR</c>): what a user server that starts with the sign-in page off does, so that a page session made before is no session if the page is switched on again.</summary>
        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached.</exception>
        public static long BumpPageGeneration(SharedStoreConnection store)
        {
            if (store == null)
                throw new ArgumentNullException(nameof(store));
            return store.Guard(() => store.Database.StringIncrementAsync(PageGenerationKey)).GetAwaiter().GetResult();
        }

        public void PutSignInStep(string stepHash, Guid account, int tries, string binding, TimeSpan life)
        {
            WebSessionRules.CheckLife(life, WebSessionRules.MaxStepLife, nameof(life));
            string value = JsonSerializer.Serialize(new { a = account.ToString("D"), t = tries, b = binding ?? String.Empty });
            SharedKeys.CheckValue(value, SharedKeys.WebSignInMaxValueBytes);
            m_store.SetAsync(SharedKeys.WebSignInStep.Key(stepHash), value, life, SharedKeys.WebSignInMaxValueBytes).GetAwaiter().GetResult();
        }

        public SignInStep? TakeSignInStep(string stepHash)
        {
            if (!WebSessionRules.LooksLikeHash(stepHash))
                return null;
            RedisKey key = SharedKeys.WebSignInStep.Key(stepHash);
            RedisValue taken = m_store.Guard(() => m_store.Database.StringGetDeleteAsync(key)).GetAwaiter().GetResult();
            if (taken.IsNull)
                return null;
            try
            {
                using JsonDocument document = JsonDocument.Parse(taken.ToString());
                JsonElement root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object && Guid.TryParseExact(root.GetProperty("a").GetString(), "D", out Guid account) && root.GetProperty("t").TryGetInt32(out int tries) && root.GetProperty("b").GetString() is string binding)
                    return new SignInStep(account, tries, binding);
            }
            catch (Exception e) when (e is JsonException || e is KeyNotFoundException || e is InvalidOperationException || e is FormatException)
            {
            }
            return null;
        }

        public void OpenPageSession(string sessionHash, WebSessionRecord record, TimeSpan life)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            if (record.Kind != WebSessionKind.Page)
                throw new ArgumentException("A session made by the sign-in page is of kind Page.", nameof(record));
            WebSessionRules.CheckLife(life, WebSessionRules.MaxSessionLife, nameof(life));
            string json = record.ToJson();
            SharedKeys.CheckValue(json, SharedKeys.WebSessionMaxValueBytes);
            RedisKey sessionKey = SharedKeys.WebSession.Key(sessionHash);
            RedisKey index = SharedKeys.WebSessionOf.Key(record.Account);
            m_store.Guard(() => OpenPageAsync(sessionKey, index, sessionHash, record, json, life)).GetAwaiter().GetResult();
        }

        private async Task<bool> OpenPageAsync(RedisKey sessionKey, RedisKey index, string sessionHash, WebSessionRecord record, string json, TimeSpan life)
        {
            IDatabase db = m_store.Database;

            // The account's page sessions that still exist; the oldest go when it already holds the most (a resident signing in again is not refused). Viewer-token sessions are not looked at.
            List<(RedisValue Field, long Created)> pages = new List<(RedisValue, long)>();
            List<RedisValue> drop = new List<RedisValue>();
            foreach (HashEntry entry in await db.HashGetAllAsync(index))
            {
                if (!TryParseEntry(entry.Value, out _, out long created, out bool page) || !WebSessionRules.LooksLikeHash(entry.Name.ToString()))
                    drop.Add(entry.Name);
                else if (page)
                    pages.Add((entry.Name, created));
            }
            if (pages.Count > 0)
            {
                RedisValue[] present = await db.StringGetAsync(pages.Select(p => SharedKeys.WebSession.Key(p.Field.ToString())).ToArray());
                List<(RedisValue Field, long Created)> live = new List<(RedisValue, long)>();
                for (int i = 0; i < present.Length; i++)
                {
                    if (present[i].IsNull)
                        drop.Add(pages[i].Field);
                    else
                        live.Add(pages[i]);
                }
                live.Sort((a, b) => a.Created.CompareTo(b.Created));
                for (int i = 0; live.Count - i >= WebSessionRules.MaxSessionsPerAccount; i++)
                {
                    await db.KeyDeleteAsync(SharedKeys.WebSession.Key(live[i].Field.ToString()));
                    drop.Add(live[i].Field);
                }
            }
            if (drop.Count > 0)
                await db.HashDeleteAsync(index, drop.ToArray());

            await db.StringSetAsync(sessionKey, json, life);
            await db.HashSetAsync(index, sessionHash, EntryOf(record));
            await db.KeyExpireAsync(index, WebSessionRules.MaxSessionLife);
            return true;
        }

        /// <summary>The index's value for a session: <c>&lt;login session&gt;|&lt;time made&gt;</c> for the viewer's token, and the same with <c>|p</c> after it for one the sign-in page made.</summary>
        private static string EntryOf(WebSessionRecord record)
        {
            return record.LoginSession.ToString("D") + "|" + record.Created.ToString(CultureInfo.InvariantCulture) + (record.Kind == WebSessionKind.Page ? "|p" : String.Empty);
        }

        public void PutSignIn(string tokenHash, Guid account, Guid loginSession, TimeSpan life)
        {
            WebSessionRules.CheckLife(life, WebSessionRules.MaxTokenLife, nameof(life));
            string value = JsonSerializer.Serialize(new { a = account.ToString("D"), l = loginSession.ToString("D") });
            SharedKeys.CheckValue(value, SharedKeys.WebSignInMaxValueBytes);
            RedisKey key = SharedKeys.WebSignIn.Key(tokenHash);
            m_store.SetAsync(key, value, life, SharedKeys.WebSignInMaxValueBytes).GetAwaiter().GetResult();
        }

        public SignInTake TakeSignIn(string tokenHash, string sessionHash, TimeSpan markLife)
        {
            WebSessionRules.CheckLife(markLife, WebSessionRules.MaxTokenLife, nameof(markLife));
            SharedKeys.CheckValue(sessionHash, SharedKeys.WebSignInMaxValueBytes);
            RedisKey token = SharedKeys.WebSignIn.Key(tokenHash);
            RedisKey used = SharedKeys.WebSignInUsed.Key(tokenHash);
            return m_store.Guard(() => TakeAsync(token, used, sessionHash, markLife)).GetAwaiter().GetResult();
        }

        private async Task<SignInTake> TakeAsync(RedisKey token, RedisKey used, string sessionHash, TimeSpan markLife)
        {
            IDatabase db = m_store.Database;
            // A made-up token is not there: nothing is written for it, and the only thing it can cost is a GETDEL of a mark that is not there either.
            if (await db.StringGetAsync(token) is { IsNull: false })
            {
                if (await db.StringSetAsync(used, sessionHash, markLife, When.NotExists))
                {
                    RedisValue taken = await db.StringGetDeleteAsync(token);
                    if (!taken.IsNull && TryParseToken(taken.ToString(), out Guid account, out Guid login))
                        return new SignInTake(SignInTakeOutcome.Taken, account, login);

                    // Expired between the read and the take, or taken by a faster post that lost the mark to a replay: leave no mark of ours behind.
                    if (await db.StringGetAsync(used) == sessionHash)
                        await db.KeyDeleteAsync(used);
                    return new SignInTake(SignInTakeOutcome.Unknown, Guid.Empty, Guid.Empty);
                }

                // Someone else's mark is there and the token has not been taken yet: this post is a replay. The token goes first, before the mark: once it is gone no post can be handed it, so a third post that
                // arrives after the mark is deleted cannot make a fresh mark and win the take (review L1 of item C4: with the mark deleted first, that third post got a session the replay had meant to prevent).
                await db.KeyDeleteAsync(token);
            }

            // Not there, or taken already: the mark, if there is one, names the session the first exchange made. Deleting it makes a third post Unknown, and ending that session is the point.
            RedisValue mark = await db.StringGetDeleteAsync(used);
            if (mark.IsNull)
                return new SignInTake(SignInTakeOutcome.Unknown, Guid.Empty, Guid.Empty);
            string session = mark.ToString();
            if (WebSessionRules.LooksLikeHash(session))
                await EndSessionAsync(db, session);
            return new SignInTake(SignInTakeOutcome.Replayed, Guid.Empty, Guid.Empty);
        }

        public bool OpenSession(string tokenHash, string sessionHash, WebSessionRecord record, TimeSpan life)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            WebSessionRules.CheckLife(life, WebSessionRules.MaxSessionLife, nameof(life));
            string json = record.ToJson();
            SharedKeys.CheckValue(json, SharedKeys.WebSessionMaxValueBytes);
            RedisKey used = SharedKeys.WebSignInUsed.Key(tokenHash);
            RedisKey sessionKey = SharedKeys.WebSession.Key(sessionHash);
            RedisKey index = SharedKeys.WebSessionOf.Key(record.Account);
            return m_store.Guard(() => OpenAsync(used, sessionKey, index, sessionHash, record, json, life)).GetAwaiter().GetResult();
        }

        private async Task<bool> OpenAsync(RedisKey used, RedisKey sessionKey, RedisKey index, string sessionHash, WebSessionRecord record, string json, TimeSpan life)
        {
            IDatabase db = m_store.Database;
            if (await db.StringGetAsync(used) != sessionHash)
                return false;

            // The account's sessions of other login sessions are dead (that login session is no longer the current one); entries whose session has lapsed or is not an entry are dropped.
            HashEntry[] entries = await db.HashGetAllAsync(index);
            List<RedisValue> drop = new List<RedisValue>();
            List<RedisKey> others = new List<RedisKey>();
            List<RedisValue> sameFields = new List<RedisValue>();
            foreach (HashEntry entry in entries)
            {
                if (!TryParseEntry(entry.Value, out Guid login, out _, out bool page) || !WebSessionRules.LooksLikeHash(entry.Name.ToString()))
                    drop.Add(entry.Name);
                else if (page)
                    continue;   // a session the sign-in page made has no login session: a viewer's new login does not end it
                else if (login != record.LoginSession)
                {
                    others.Add(SharedKeys.WebSession.Key(entry.Name.ToString()));
                    drop.Add(entry.Name);
                }
                else
                    sameFields.Add(entry.Name);
            }
            if (others.Count > 0)
                await db.KeyDeleteAsync(others.ToArray());

            if (sameFields.Count > 0)
            {
                RedisValue[] present = await db.StringGetAsync(sameFields.Select(f => SharedKeys.WebSession.Key(f.ToString())).ToArray());
                for (int i = 0; i < present.Length; i++)
                {
                    if (present[i].IsNull)
                        drop.Add(sameFields[i]);
                }
                if (sameFields.Count - present.Count(p => p.IsNull) >= WebSessionRules.MaxSessionsPerAccount)
                {
                    if (drop.Count > 0)
                        await db.HashDeleteAsync(index, drop.ToArray());
                    return false;
                }
            }
            if (drop.Count > 0)
                await db.HashDeleteAsync(index, drop.ToArray());

            await db.StringSetAsync(sessionKey, json, life);
            await db.HashSetAsync(index, sessionHash, EntryOf(record));
            await db.KeyExpireAsync(index, WebSessionRules.MaxSessionLife);

            // A replay that came between took the mark: then this exchange was one of two posts of one token and neither keeps a session.
            if (await db.StringGetAsync(used) != sessionHash)
            {
                await EndSessionAsync(db, sessionHash);
                return false;
            }
            return true;
        }

        public WebSessionRecord FindSession(string sessionHash)
        {
            if (!WebSessionRules.LooksLikeHash(sessionHash))
                return null;   // not a key of this store: never a lookup, and never an exception that could quote it
            RedisKey key = SharedKeys.WebSession.Key(sessionHash);
            string value = m_store.GetAsync(key).GetAwaiter().GetResult();
            return value == null ? null : WebSessionRecord.FromJson(value);
        }

        public bool EndSession(string sessionHash)
        {
            if (!WebSessionRules.LooksLikeHash(sessionHash))
                return false;
            return m_store.Guard(() => EndSessionAsync(m_store.Database, sessionHash)).GetAwaiter().GetResult();
        }

        private static async Task<bool> EndSessionAsync(IDatabase db, string sessionHash)
        {
            RedisValue value = await db.StringGetDeleteAsync(SharedKeys.WebSession.Key(sessionHash));
            if (value.IsNull)
                return false;
            WebSessionRecord record = WebSessionRecord.FromJson(value.ToString());
            if (record != null)
                await db.HashDeleteAsync(SharedKeys.WebSessionOf.Key(record.Account), sessionHash);
            return true;
        }

        public int EndLoginSession(Guid account, Guid loginSession)
        {
            // Only the viewer's token sessions have a login session; the nil id names none, and a page-made session is not ended by a viewer's log-off.
            if (loginSession == WebSessionRules.PageLogin)
                return 0;
            RedisKey index = SharedKeys.WebSessionOf.Key(account);
            return m_store.Guard(() => EndWhereAsync(index, (login, page) => !page && login == loginSession)).GetAwaiter().GetResult();
        }

        public int EndAccount(Guid account)
        {
            RedisKey index = SharedKeys.WebSessionOf.Key(account);
            // The index key is not deleted after the loop: a session opened since the loop read it would lose its entry and could not be ended by account (review L2 of item C4). The fields the loop saw are deleted one
            // by one, a hash with no field is no key, and a key that is left expires with the longest session.
            return m_store.Guard(() => EndWhereAsync(index, (login, page) => true)).GetAwaiter().GetResult();
        }

        public int EndAccountExcept(Guid account, string keepSessionHash)
        {
            RedisKey index = SharedKeys.WebSessionOf.Key(account);
            return m_store.Guard(() => EndWhereAsync(index, (login, page) => true, keepSessionHash)).GetAwaiter().GetResult();
        }

        private async Task<int> EndWhereAsync(RedisKey index, Func<Guid, bool, bool> match, string keep = null)
        {
            IDatabase db = m_store.Database;
            int ended = 0;
            List<RedisValue> fields = new List<RedisValue>();
            foreach (HashEntry entry in await db.HashGetAllAsync(index))
            {
                string name = entry.Name.ToString();
                if (keep != null && String.Equals(name, keep, StringComparison.Ordinal))
                    continue;   // the session the change was made from stays, and so does its entry in the index
                if (!WebSessionRules.LooksLikeHash(name))
                {
                    fields.Add(entry.Name);
                    continue;
                }
                if (TryParseEntry(entry.Value, out Guid login, out _, out bool page) && !match(login, page))
                    continue;
                if (await db.KeyDeleteAsync(SharedKeys.WebSession.Key(name)))
                    ended++;
                fields.Add(entry.Name);
            }
            if (fields.Count > 0)
                await db.HashDeleteAsync(index, fields.ToArray());
            return ended;
        }

        private static bool TryParseToken(string text, out Guid account, out Guid login)
        {
            account = login = Guid.Empty;
            try
            {
                using JsonDocument document = JsonDocument.Parse(text);
                JsonElement root = document.RootElement;
                return root.ValueKind == JsonValueKind.Object
                    && Guid.TryParseExact(root.GetProperty("a").GetString(), "D", out account)
                    && Guid.TryParseExact(root.GetProperty("l").GetString(), "D", out login);
            }
            catch (Exception e) when (e is JsonException || e is KeyNotFoundException || e is InvalidOperationException || e is FormatException)
            {
                return false;
            }
        }

        private static bool TryParseEntry(RedisValue value, out Guid login, out long created, out bool page)
        {
            login = Guid.Empty;
            created = 0;
            page = false;
            string text = value.ToString();
            int bar = text.IndexOf('|');
            if (bar != 36 || !Guid.TryParseExact(text.AsSpan(0, bar), "D", out login))
                return false;
            ReadOnlySpan<char> rest = text.AsSpan(bar + 1);
            if (rest.EndsWith("|p".AsSpan(), StringComparison.Ordinal))
            {
                page = true;
                rest = rest.Slice(0, rest.Length - 2);
            }
            return Int64.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out created);
        }
    }
}
