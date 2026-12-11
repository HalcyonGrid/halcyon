using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Halcyon.GridPages
{
    /// <summary>
    /// The grid pages' one small memory (ADR 0051 decision 17): a cookie the account service has just answered "no session" for is remembered for one second, so that a flood of requests with one made-up cookie costs one
    /// question a second and not one each. It is a <b>cost brake</b>, not state: no request depends on it (an entry that is missing, or gone, only means the account service is asked, which is always right), it holds only the
    /// SHA-256 of a cookie and never the cookie, it is bounded (<see cref="Capacity"/> entries; a full memory remembers nothing more until a second has passed, and the next cookies simply cost a call), and each copy of the pages
    /// has its own, so any copy answers any request. A session that is good is never in it.
    /// </summary>
    internal sealed class UnknownSessions
    {
        /// <summary>How many entries the memory holds at most.</summary>
        public const int DefaultCapacity = 1024;

        /// <summary>How long an unknown cookie is remembered.</summary>
        public static readonly TimeSpan Life = TimeSpan.FromSeconds(1);

        private readonly TimeProvider m_time;
        private readonly Dictionary<string, long> m_until = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly object m_lock = new object();
        private long m_lastPurge;

        public UnknownSessions(TimeProvider time, int capacity = DefaultCapacity)
        {
            if (capacity < 1)
                throw new ArgumentOutOfRangeException(nameof(capacity));
            m_time = time ?? TimeProvider.System;
            Capacity = capacity;
        }

        public int Capacity { get; }

        /// <summary>How many cookies are remembered now (some may be past their second and not yet swept).</summary>
        public int Count
        {
            get { lock (m_lock) return m_until.Count; }
        }

        /// <summary>True when this very cookie was answered "no session" less than a second ago.</summary>
        public bool IsUnknown(string cookie)
        {
            string key = Key(cookie);
            long now = Now();
            lock (m_lock)
                return m_until.TryGetValue(key, out long until) && now < until;
        }

        /// <summary>Remembers that the account service said "no session" for this cookie. Does nothing when the memory is full of entries that are still within their second.</summary>
        public void Remember(string cookie)
        {
            string key = Key(cookie);
            long now = Now();
            lock (m_lock)
            {
                if (m_until.Count >= Capacity && now > m_lastPurge)
                {
                    m_lastPurge = now;
                    List<string> expired = new List<string>();
                    foreach (KeyValuePair<string, long> entry in m_until)
                    {
                        if (entry.Value <= now)
                            expired.Add(entry.Key);
                    }
                    foreach (string old in expired)
                        m_until.Remove(old);
                }

                if (m_until.Count < Capacity || m_until.ContainsKey(key))
                    m_until[key] = now + (long)Life.TotalMilliseconds;
            }
        }

        /// <summary>What is held, for a test that shows no cookie is: only hashes.</summary>
        internal IReadOnlyCollection<string> KeysForTest()
        {
            lock (m_lock)
                return new List<string>(m_until.Keys);
        }

        private long Now()
        {
            return m_time.GetUtcNow().ToUnixTimeMilliseconds();
        }

        private static string Key(string cookie)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cookie ?? String.Empty)));
        }
    }
}
