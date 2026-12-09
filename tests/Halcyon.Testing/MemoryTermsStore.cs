using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;

namespace Halcyon.Testing
{
    /// <summary>
    /// The table <c>account_terms</c> in memory (ADR 0051 decision 8.2): the same contract as <see cref="AccountTermsStore"/>, for the tests of the layers above it (the login, sign-up, the account service, the admin routes). One row
    /// per account and version; recording twice keeps the first time and the first way. The store's own SQL is tested against MySQL (<c>AccountTermsStoreTests</c>).
    /// </summary>
    public sealed class MemoryTermsStore : AccountTermsStore
    {
        private readonly Dictionary<(Guid User, string Version), (long Accepted, int Via)> m_rows = new Dictionary<(Guid, string), (long, int)>();
        private readonly object m_lock = new object();

        /// <summary>The database's clock, in seconds since the epoch; it moves one second at each acceptance so that an order is visible.</summary>
        public long Now { get; set; } = 1800000000;

        /// <summary>Makes every call fail, as a database that is away does.</summary>
        public Exception Fails { get; set; }

        /// <summary>Makes only the writes fail (a read still answers).</summary>
        public Exception FailsOnRecord { get; set; }

        /// <summary>Every <see cref="Has"/> asked: a test of "not asked" counts these.</summary>
        public int Reads { get; private set; }

        /// <summary>Every <see cref="Record"/> asked, whether it made a row or not.</summary>
        public List<(Guid User, string Version, int Via)> Recorded { get; } = new List<(Guid, string, int)>();

        public int Count
        {
            get { lock (m_lock) return m_rows.Count; }
        }

        public override bool Has(Guid user, string version)
        {
            lock (m_lock)
            {
                Reads++;
                if (Fails != null)
                    throw Fails;
                return m_rows.ContainsKey((user, version));
            }
        }

        public override bool Record(Guid user, string version, int via)
        {
            lock (m_lock)
            {
                Recorded.Add((user, version, via));
                if (Fails != null)
                    throw Fails;
                if (FailsOnRecord != null)
                    throw FailsOnRecord;
                if (m_rows.ContainsKey((user, version)))
                    return false;
                m_rows[(user, version)] = (Now++, via);
                return true;
            }
        }

        public override IReadOnlyList<TermsAcceptance> List(Guid user)
        {
            lock (m_lock)
            {
                if (Fails != null)
                    throw Fails;
                return m_rows.Where(r => r.Key.User == user).OrderByDescending(r => r.Value.Accepted).Select(r => new TermsAcceptance(r.Key.Version, r.Value.Accepted, r.Value.Via)).ToArray();
            }
        }
    }
}
