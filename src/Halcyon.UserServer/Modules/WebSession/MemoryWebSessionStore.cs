using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.SharedStore;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// The sign-in tokens and the browser sessions in this process's memory: one copy of the user server, no shared store (ADR 0051 decision 17). It does everything <see cref="RespWebSessionStore"/> does, under one lock, so a
    /// token is taken once and a replay ends the session the first exchange made. Bounded: at most <see cref="MaxEntries"/> entries (tokens, marks and sessions together) are held, a flood of logins is refused with
    /// <see cref="InvalidOperationException"/> (the login goes on without a token), and entries that have lapsed are swept at least once a minute whether or not anyone asks about them.
    /// </summary>
    public sealed class MemoryWebSessionStore : IWebSessionStore
    {
        /// <summary>The most entries held: tokens, used marks and sessions together.</summary>
        public const int MaxEntries = 20_000;

        private static readonly long SweepIntervalMs = 60_000;

        private readonly TimeProvider m_time;
        private readonly object m_lock = new object();
        private readonly Dictionary<string, (Guid Account, Guid Login, long EndMs)> m_tokens = new Dictionary<string, (Guid, Guid, long)>(StringComparer.Ordinal);
        private readonly Dictionary<string, (string Session, long EndMs)> m_marks = new Dictionary<string, (string, long)>(StringComparer.Ordinal);
        private readonly Dictionary<string, (WebSessionRecord Record, long EndMs)> m_sessions = new Dictionary<string, (WebSessionRecord, long)>(StringComparer.Ordinal);
        private readonly Dictionary<string, (Guid Account, int Tries, string Binding, long EndMs)> m_steps = new Dictionary<string, (Guid, int, string, long)>(StringComparer.Ordinal);
        private long m_nextSweepMs;

        /// <summary>A process's memory starts empty at every start, so there is only one generation.</summary>
        public long ReadGeneration()
        {
            return 0;
        }

        /// <summary>As <see cref="ReadGeneration"/>: the page-made sessions of an earlier start are gone with the memory.</summary>
        public long ReadPageGeneration()
        {
            return 0;
        }

        public MemoryWebSessionStore(TimeProvider time = null)
        {
            m_time = time ?? TimeProvider.System;
            m_nextSweepMs = NowMs() + SweepIntervalMs;
        }

        /// <summary>How many entries are held now, lapsed ones not yet swept included (tests).</summary>
        internal int EntryCount
        {
            get { lock (m_lock) return Held(); }
        }

        private int Held()
        {
            return m_tokens.Count + m_marks.Count + m_sessions.Count + m_steps.Count;
        }

        private long NowMs()
        {
            return m_time.GetUtcNow().ToUnixTimeMilliseconds();
        }

        public void PutSignIn(string tokenHash, Guid account, Guid loginSession, TimeSpan life)
        {
            WebSessionRules.CheckLife(life, WebSessionRules.MaxTokenLife, nameof(life));
            long now = NowMs();
            lock (m_lock)
            {
                Sweep(now);
                if (Held() >= MaxEntries)
                    throw new InvalidOperationException("The in-memory store of sign-in tokens and sessions is full.");
                m_tokens[tokenHash] = (account, loginSession, now + (long)life.TotalMilliseconds);
            }
        }

        public SignInTake TakeSignIn(string tokenHash, string sessionHash, TimeSpan markLife)
        {
            WebSessionRules.CheckLife(markLife, WebSessionRules.MaxTokenLife, nameof(markLife));
            long now = NowMs();
            lock (m_lock)
            {
                Sweep(now);
                if (m_tokens.TryGetValue(tokenHash, out (Guid Account, Guid Login, long EndMs) token) && token.EndMs > now && !LiveMark(tokenHash, now))
                {
                    m_tokens.Remove(tokenHash);
                    m_marks[tokenHash] = (sessionHash, now + (long)markLife.TotalMilliseconds);
                    return new SignInTake(SignInTakeOutcome.Taken, token.Account, token.Login);
                }

                // Not there, or taken already: whoever else holds the mark made a session, and the token was not a viewer's alone.
                m_tokens.Remove(tokenHash);
                if (m_marks.Remove(tokenHash, out (string Session, long EndMs) mark) && mark.EndMs > now)
                {
                    RemoveSession(mark.Session);
                    return new SignInTake(SignInTakeOutcome.Replayed, Guid.Empty, Guid.Empty);
                }
                return new SignInTake(SignInTakeOutcome.Unknown, Guid.Empty, Guid.Empty);
            }
        }

        private bool LiveMark(string tokenHash, long now)
        {
            return m_marks.TryGetValue(tokenHash, out (string Session, long EndMs) mark) && mark.EndMs > now;
        }

        public bool OpenSession(string tokenHash, string sessionHash, WebSessionRecord record, TimeSpan life)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            WebSessionRules.CheckLife(life, WebSessionRules.MaxSessionLife, nameof(life));
            SharedKeys.CheckValue(record.ToJson(), SharedKeys.WebSessionMaxValueBytes);
            long now = NowMs();
            lock (m_lock)
            {
                Sweep(now);
                if (!m_marks.TryGetValue(tokenHash, out (string Session, long EndMs) mark) || mark.EndMs <= now || !String.Equals(mark.Session, sessionHash, StringComparison.Ordinal))
                    return false;

                // The account's sessions of other login sessions are dead: that login session is no longer the current one. A session made by the sign-in page has no login session and is not one of them.
                foreach (string other in m_sessions.Where(s => s.Value.Record.Kind == WebSessionKind.Token && s.Value.Record.Account == record.Account && s.Value.Record.LoginSession != record.LoginSession).Select(s => s.Key).ToList())
                    m_sessions.Remove(other);
                int same = m_sessions.Count(s => s.Value.Record.Kind == WebSessionKind.Token && s.Value.Record.Account == record.Account && s.Value.EndMs > now);
                if (same >= WebSessionRules.MaxSessionsPerAccount)
                    return false;
                if (Held() >= MaxEntries)
                    return false;

                m_sessions[sessionHash] = (record, now + (long)life.TotalMilliseconds);
                return true;
            }
        }

        public void OpenPageSession(string sessionHash, WebSessionRecord record, TimeSpan life)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            if (record.Kind != WebSessionKind.Page)
                throw new ArgumentException("A session made by the sign-in page is of kind Page.", nameof(record));
            WebSessionRules.CheckLife(life, WebSessionRules.MaxSessionLife, nameof(life));
            SharedKeys.CheckValue(record.ToJson(), SharedKeys.WebSessionMaxValueBytes);
            long now = NowMs();
            lock (m_lock)
            {
                Sweep(now);
                // At the cap the account's oldest page session goes: a resident who signs in again must not be refused, and a stranger's sign-ins cannot fill the store (the password has to be right).
                List<KeyValuePair<string, (WebSessionRecord Record, long EndMs)>> own = m_sessions
                    .Where(s => s.Value.Record.Kind == WebSessionKind.Page && s.Value.Record.Account == record.Account && s.Value.EndMs > now)
                    .OrderBy(s => s.Value.Record.Created).ToList();
                for (int i = 0; own.Count - i >= WebSessionRules.MaxSessionsPerAccount; i++)
                    m_sessions.Remove(own[i].Key);
                if (Held() >= MaxEntries)
                    throw new InvalidOperationException("The in-memory store of sign-in tokens and sessions is full.");
                m_sessions[sessionHash] = (record, now + (long)life.TotalMilliseconds);
            }
        }

        public void PutSignInStep(string stepHash, Guid account, int tries, string binding, TimeSpan life)
        {
            WebSessionRules.CheckLife(life, WebSessionRules.MaxStepLife, nameof(life));
            long now = NowMs();
            lock (m_lock)
            {
                Sweep(now);
                if (Held() >= MaxEntries)
                    throw new InvalidOperationException("The in-memory store of sign-in tokens and sessions is full.");
                m_steps[stepHash] = (account, tries, binding ?? String.Empty, now + (long)life.TotalMilliseconds);
            }
        }

        public SignInStep? TakeSignInStep(string stepHash)
        {
            long now = NowMs();
            lock (m_lock)
            {
                if (m_steps.Remove(stepHash, out (Guid Account, int Tries, string Binding, long EndMs) step) && step.EndMs > now)
                    return new SignInStep(step.Account, step.Tries, step.Binding);
                return null;
            }
        }

        public WebSessionRecord FindSession(string sessionHash)
        {
            long now = NowMs();
            lock (m_lock)
            {
                if (m_sessions.TryGetValue(sessionHash, out (WebSessionRecord Record, long EndMs) found))
                {
                    if (found.EndMs > now)
                        return found.Record;
                    m_sessions.Remove(sessionHash);
                }
                return null;
            }
        }

        public bool EndSession(string sessionHash)
        {
            long now = NowMs();
            lock (m_lock)
            {
                bool live = m_sessions.TryGetValue(sessionHash, out (WebSessionRecord Record, long EndMs) found) && found.EndMs > now;
                RemoveSession(sessionHash);
                return live;
            }
        }

        public int EndLoginSession(Guid account, Guid loginSession)
        {
            // Only the viewer's token sessions have a login session; the nil id names none, and a page-made session is not ended by a viewer's log-off.
            if (loginSession == WebSessionRules.PageLogin)
                return 0;
            return EndWhere(s => s.Kind == WebSessionKind.Token && s.Account == account && s.LoginSession == loginSession);
        }

        public int EndAccount(Guid account)
        {
            return EndWhere(s => s.Account == account);
        }

        public int EndAccountExcept(Guid account, string keepSessionHash)
        {
            return EndWhere(s => s.Account == account, keepSessionHash);
        }

        private int EndWhere(Func<WebSessionRecord, bool> match, string keep = null)
        {
            long now = NowMs();
            lock (m_lock)
            {
                int ended = 0;
                foreach (KeyValuePair<string, (WebSessionRecord Record, long EndMs)> session in m_sessions.Where(s => match(s.Value.Record) && !String.Equals(s.Key, keep, StringComparison.Ordinal)).ToList())
                {
                    if (session.Value.EndMs > now)
                        ended++;
                    m_sessions.Remove(session.Key);
                }
                return ended;
            }
        }

        private void RemoveSession(string sessionHash)
        {
            m_sessions.Remove(sessionHash);
        }

        /// <summary>Forgets what has lapsed, once a minute (called with the lock held, by the writers). A token nobody asks about again does not stay for as long as the process runs.</summary>
        private void Sweep(long now)
        {
            if (now < m_nextSweepMs)
                return;
            m_nextSweepMs = now + SweepIntervalMs;
            foreach (string key in m_tokens.Where(t => t.Value.EndMs <= now).Select(t => t.Key).ToList())
                m_tokens.Remove(key);
            foreach (string key in m_marks.Where(t => t.Value.EndMs <= now).Select(t => t.Key).ToList())
                m_marks.Remove(key);
            foreach (string key in m_sessions.Where(t => t.Value.EndMs <= now).Select(t => t.Key).ToList())
                m_sessions.Remove(key);
            foreach (string key in m_steps.Where(t => t.Value.EndMs <= now).Select(t => t.Key).ToList())
                m_steps.Remove(key);
        }
    }
}
