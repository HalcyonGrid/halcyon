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

namespace Halcyon.AdminApi.Tokens
{
    /// <summary>
    /// The token store for one process (ADR 0019 point 4; <c>[AdminApi] token_store = "memory"</c>, the default). The same
    /// semantics as <see cref="RespTokenStore"/>, kept in this process under one lock: tokens vanish when it stops and no
    /// other process sees them, so a grid with several processes needs a RESP server. Entries expire lazily when read, and
    /// a timer sweeps the rest once a minute so memory stays bounded.
    ///
    /// The document is kept as the same JSON the RESP store writes, so what validation returns has been through the same
    /// round trip. Once disposed it fails closed like an unreachable server.
    /// </summary>
    public sealed class MemoryTokenStore : ITokenStore
    {
        private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);

        private readonly object m_lock = new object();
        private readonly TimeProvider m_clock;
        private readonly ITimer m_sweep;

        private readonly Dictionary<string, Entry> m_documents = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly Dictionary<string, Entry> m_records = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly Dictionary<Guid, long> m_notBefore = new Dictionary<Guid, long>();
        private readonly Dictionary<Guid, Dictionary<string, double>> m_lists = new Dictionary<Guid, Dictionary<string, double>>();
        private readonly Dictionary<string, Throttle> m_throttles = new Dictionary<string, Throttle>(StringComparer.Ordinal);
        private bool m_disposed;

        public MemoryTokenStore()
            : this(TimeProvider.System)
        {
        }

        /// <param name="clock">The clock for issue times and expiry; tests pass one they can move.</param>
        public MemoryTokenStore(TimeProvider clock)
        {
            m_clock = clock ?? throw new ArgumentNullException(nameof(clock));
            m_sweep = m_clock.CreateTimer(_ => Sweep(), null, SweepInterval, SweepInterval);
        }

        public bool IsAvailable
        {
            get
            {
                lock (m_lock)
                    return !m_disposed;
            }
        }

        private DateTimeOffset Now
        {
            get { return TokenRules.Truncate(m_clock.GetUtcNow()); }
        }

        public Task<DateTimeOffset> NowAsync()
        {
            lock (m_lock)
            {
                ThrowIfDisposed();
                return Task.FromResult(Now);
            }
        }

        public Task<IssuedToken> CreateAsync(NewPrincipal principal)
        {
            TokenRules.Check(principal);

            string token = TokenRules.NewToken(principal.UserId);
            Guid userId;
            string hash;
            string tokenId;
            if (!TokenRules.TryParse(token, out userId, out hash, out tokenId))
                throw new InvalidOperationException("A new token does not parse.");

            lock (m_lock)
            {
                ThrowIfDisposed();
                DateTimeOffset now = Now;
                PrincipalDocument document = TokenRules.Build(principal, tokenId, TokenRules.IssueTime(principal, now));

                m_records[tokenId] = new Entry(TokenRules.Serialize(new TokenRecord { Hash = hash, UserId = userId }), Deadline(now, TokenRules.RecordLifetime(document, now)));
                Dictionary<string, double> list;
                if (!m_lists.TryGetValue(userId, out list))
                    m_lists[userId] = list = new Dictionary<string, double>(StringComparer.Ordinal);
                TrimList(list, now);
                list[tokenId] = TokenRules.ListScore(document);
                m_documents[hash] = new Entry(TokenRules.Serialize(document), Deadline(now, TokenRules.DocumentLifetime(document, now)));

                return Task.FromResult(new IssuedToken(token, TokenRules.DeserializeDocument(m_documents[hash].Value)));
            }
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
                lock (m_lock)
                    ThrowIfDisposed();
                return Task.FromResult(TokenCheck.Refused(TokenRefusal.Malformed));
            }

            lock (m_lock)
            {
                ThrowIfDisposed();
                DateTimeOffset now = Now;

                PrincipalDocument document = TokenRules.DeserializeDocument(Read(m_documents, hash, now));
                long notBefore;
                bool hasMarker = m_notBefore.TryGetValue(userId, out notBefore);
                TokenRefusal refusal = TokenRules.Judge(document, userId, tokenId, hasMarker ? notBefore : null, now);
                if (refusal != TokenRefusal.None)
                    return Task.FromResult(TokenCheck.Refused(refusal));

                TokenRecord record = TokenRules.DeserializeRecord(Read(m_records, tokenId, now));
                if (refresh && TokenRules.RefreshDue(record?.LastUsedAt, document.IdleTimeout, now))
                {
                    if (document.IdleTimeout != null)
                        m_documents[hash] = m_documents[hash].WithDeadline(Deadline(now, TokenRules.DocumentLifetime(document, now)));
                    if (record != null)
                    {
                        m_records[tokenId] = new Entry(TokenRules.Serialize(new TokenRecord { Hash = hash, UserId = userId, LastUsedAt = now }),
                            Deadline(now, TokenRules.RecordLifetime(document, now)));
                    }
                }

                return Task.FromResult(TokenCheck.Valid(document));
            }
        }

        public Task<bool> RevokeAsync(string tokenId)
        {
            lock (m_lock)
            {
                ThrowIfDisposed();
                if (!TokenRules.IsTokenId(tokenId))
                    return Task.FromResult(false);

                DateTimeOffset now = Now;
                TokenRecord record = TokenRules.DeserializeRecord(Read(m_records, tokenId, now));
                if (record == null)
                    return Task.FromResult(false);

                bool live = Read(m_documents, record.Hash, now) != null;
                m_documents.Remove(record.Hash);
                m_records.Remove(tokenId);
                Dictionary<string, double> list;
                if (m_lists.TryGetValue(record.UserId, out list))
                    list.Remove(tokenId);
                return Task.FromResult(live);
            }
        }

        public Task<DateTimeOffset> RevokeAllAsync(Guid userId)
        {
            lock (m_lock)
            {
                ThrowIfDisposed();
                long marker = TokenRules.NotBeforeFor(Now);
                long existing;
                if (m_notBefore.TryGetValue(userId, out existing) && existing > marker)
                    marker = existing;
                m_notBefore[userId] = marker;
                return Task.FromResult(DateTimeOffset.FromUnixTimeMilliseconds(marker));
            }
        }

        public Task<DateTimeOffset> RevokeAllAtAsync(Guid userId, DateTimeOffset at)
        {
            lock (m_lock)
            {
                ThrowIfDisposed();
                TokenRules.CheckRevokeTime(at, Now);
                long marker = TokenRules.NotBeforeFor(TokenRules.Truncate(at));
                long existing;
                if (m_notBefore.TryGetValue(userId, out existing) && existing > marker)
                    marker = existing;
                m_notBefore[userId] = marker;
                return Task.FromResult(DateTimeOffset.FromUnixTimeMilliseconds(marker));
            }
        }

        public Task<TokenSummary> FindAsync(string tokenId)
        {
            lock (m_lock)
            {
                ThrowIfDisposed();
                if (!TokenRules.IsTokenId(tokenId))
                    return Task.FromResult<TokenSummary>(null);
                return Task.FromResult(Summary(tokenId, Now));
            }
        }

        public Task<IReadOnlyList<TokenSummary>> ListAsync(Guid userId)
        {
            lock (m_lock)
            {
                ThrowIfDisposed();
                DateTimeOffset now = Now;
                List<TokenSummary> summaries = new List<TokenSummary>();
                Dictionary<string, double> list;
                if (m_lists.TryGetValue(userId, out list))
                {
                    TrimList(list, now);
                    foreach (string tokenId in list.OrderBy(p => p.Value).Select(p => p.Key).Take(TokenRules.MaxListed).ToList())
                    {
                        TokenSummary summary = Summary(tokenId, now);
                        if (summary == null)
                            list.Remove(tokenId);
                        else if (summary.Principal.UserId == userId)
                            summaries.Add(summary);
                    }
                }
                return Task.FromResult<IReadOnlyList<TokenSummary>>(summaries.OrderBy(s => s.Principal.IssuedAt).ToList());
            }
        }

        public Task<ThrottleCount> IncrementThrottleAsync(string key, TimeSpan window)
        {
            TokenRules.CheckThrottle(key, window);
            lock (m_lock)
            {
                ThrowIfDisposed();
                DateTimeOffset now = m_clock.GetUtcNow();
                Throttle throttle;
                if (!m_throttles.TryGetValue(key, out throttle) || throttle.Deadline <= now)
                    throttle = new Throttle(0, now + window);
                throttle = new Throttle(throttle.Count + 1, throttle.Deadline);
                m_throttles[key] = throttle;
                return Task.FromResult(new ThrottleCount(throttle.Count, throttle.Deadline - now));
            }
        }

        public Task<long> GetThrottleAsync(string key)
        {
            TokenRules.CheckThrottle(key, null);
            lock (m_lock)
            {
                ThrowIfDisposed();
                Throttle throttle;
                if (!m_throttles.TryGetValue(key, out throttle) || throttle.Deadline <= m_clock.GetUtcNow())
                    return Task.FromResult(0L);
                return Task.FromResult(throttle.Count);
            }
        }

        public Task ResetThrottleAsync(string key)
        {
            TokenRules.CheckThrottle(key, null);
            lock (m_lock)
            {
                ThrowIfDisposed();
                m_throttles.Remove(key);
                return Task.CompletedTask;
            }
        }

        /// <summary>The summary of a live token; null when it is not live. Under the lock.</summary>
        private TokenSummary Summary(string tokenId, DateTimeOffset now)
        {
            TokenRecord record = TokenRules.DeserializeRecord(Read(m_records, tokenId, now));
            if (record == null)
                return null;

            PrincipalDocument document = TokenRules.DeserializeDocument(Read(m_documents, record.Hash, now));
            long notBefore;
            bool hasMarker = m_notBefore.TryGetValue(record.UserId, out notBefore);
            if (TokenRules.Judge(document, record.UserId, tokenId, hasMarker ? notBefore : null, now) != TokenRefusal.None)
                return null;

            return new TokenSummary(document, record.LastUsedAt);
        }

        private static string Read(Dictionary<string, Entry> entries, string key, DateTimeOffset now)
        {
            Entry entry;
            if (!entries.TryGetValue(key, out entry))
                return null;
            if (entry.Deadline != null && entry.Deadline.Value <= now)
            {
                entries.Remove(key);
                return null;
            }
            return entry.Value;
        }

        private static void TrimList(Dictionary<string, double> list, DateTimeOffset now)
        {
            long nowMs = now.ToUnixTimeMilliseconds();
            foreach (string stale in list.Where(p => p.Value <= nowMs).Select(p => p.Key).ToList())
                list.Remove(stale);
        }

        private static DateTimeOffset? Deadline(DateTimeOffset now, TimeSpan? lifetime)
        {
            return lifetime == null ? null : now + lifetime.Value;
        }

        private void Sweep()
        {
            lock (m_lock)
            {
                if (m_disposed)
                    return;

                DateTimeOffset now = m_clock.GetUtcNow();
                foreach (Dictionary<string, Entry> entries in new[] { m_documents, m_records })
                {
                    foreach (string key in entries.Where(p => p.Value.Deadline != null && p.Value.Deadline.Value <= now).Select(p => p.Key).ToList())
                        entries.Remove(key);
                }

                foreach (string key in m_throttles.Where(p => p.Value.Deadline <= now).Select(p => p.Key).ToList())
                    m_throttles.Remove(key);

                foreach (KeyValuePair<Guid, Dictionary<string, double>> list in m_lists.ToList())
                {
                    TrimList(list.Value, now);
                    foreach (string tokenId in list.Value.Keys.Where(id => !m_records.ContainsKey(id)).ToList())
                        list.Value.Remove(tokenId);
                    if (list.Value.Count == 0)
                        m_lists.Remove(list.Key);
                }
            }
        }

        private void ThrowIfDisposed()
        {
            if (m_disposed)
                throw new TokenStoreUnavailableException();
        }

        public void Dispose()
        {
            lock (m_lock)
            {
                if (m_disposed)
                    return;
                m_disposed = true;
                m_documents.Clear();
                m_records.Clear();
                m_lists.Clear();
                m_throttles.Clear();
                m_notBefore.Clear();
            }
            m_sweep.Dispose();
        }

        private readonly record struct Entry(string Value, DateTimeOffset? Deadline)
        {
            public Entry WithDeadline(DateTimeOffset? deadline)
            {
                return new Entry(Value, deadline);
            }

            public override string ToString()
            {
                return "Entry";
            }
        }

        private readonly record struct Throttle(long Count, DateTimeOffset Deadline);
    }
}
