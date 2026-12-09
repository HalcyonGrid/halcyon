using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;

namespace Halcyon.Testing
{
    /// <summary>
    /// The applications table in memory (ADR 0051 decision 6): the same contract as <see cref="SignUpApplicationStore"/>, for the tests of the layers above it (the account service, the admin routes). The clock is the test's
    /// (<see cref="Now"/>). A lapsed row is ignored by every read and replaced by an application for its name, as the SQL does; the store's own SQL is tested against MySQL (<c>SignUpApplicationStoreTests</c>).
    /// </summary>
    public sealed class MemoryApplicationStore : SignUpApplicationStore
    {
        private sealed class Entry
        {
            public Guid Id;
            public string Hash;
            public string First;
            public string Last;
            public string KeyA;
            public string KeyB;
            public string Note;
            public long Applied;
            public long Expires;
            public ApplicationState State = ApplicationState.Waiting;
            public long Decided;
            public Guid? DecidedBy;
        }

        private readonly List<Entry> m_rows = new List<Entry>();
        private readonly object m_lock = new object();

        /// <summary>The database's clock, in seconds since the epoch.</summary>
        public long Now { get; set; } = 1800000000;

        /// <summary>Makes every call fail, as a database that is away does.</summary>
        public Exception Fails { get; set; }

        /// <summary>Every <see cref="FindByCodeHash"/> asked: a test of "before the table is read" counts these.</summary>
        public int Reads { get; private set; }

        public int Count
        {
            get { lock (m_lock) return m_rows.Count; }
        }

        /// <summary>Every column the store holds of every application, as text: what a test searches for a code or a password that must not be there.</summary>
        public string Everything()
        {
            lock (m_lock)
                return String.Join("\n", m_rows.Select(r => String.Join("|", r.Id, r.Hash, r.First, r.Last, r.KeyA, r.KeyB, r.Note, r.Applied, r.Expires, (int)r.State, r.Decided, r.DecidedBy)));
        }

        /// <summary>Ends the application by time: it lapsed a second ago.</summary>
        public void Lapse(Guid id)
        {
            lock (m_lock)
                m_rows.Single(r => r.Id == id).Expires = Now - 1;
        }

        private void Check()
        {
            if (Fails != null)
                throw Fails;
        }

        private bool Live(Entry e)
        {
            return e.Expires > Now;
        }

        private static ApplicationRow Row(Entry e)
        {
            return new ApplicationRow(e.Id, e.First, e.Last, e.Note, e.Applied, e.Expires, e.State, e.Decided, e.DecidedBy);
        }

        public override ApplicationApplyResult Apply(NewApplication application, int pendingMax)
        {
            Check();
            lock (m_lock)
            {
                // A lapsed row holding the name's keys or the code goes first, as the statement does.
                m_rows.RemoveAll(r => !Live(r) && (Shares(r, application) || r.Hash == application.CodeHash));
                if (m_rows.Any(r => Shares(r, application) || r.Hash == application.CodeHash || r.Id == application.Id))
                    return ApplicationApplyResult.NameHeld;
                if (m_rows.Count(r => r.State == ApplicationState.Waiting && Live(r)) >= pendingMax)
                    return ApplicationApplyResult.Full;

                m_rows.Add(new Entry
                {
                    Id = application.Id, Hash = application.CodeHash, First = application.FirstName, Last = application.LastName, KeyA = application.KeyA, KeyB = application.KeyB,
                    Note = application.Note ?? String.Empty, Applied = Now, Expires = Now + application.LifetimeSeconds,
                });
                return ApplicationApplyResult.Stored;
            }
        }

        private static bool Shares(Entry e, NewApplication a)
        {
            return e.KeyA == a.KeyA || e.KeyA == a.KeyB || e.KeyB == a.KeyA || e.KeyB == a.KeyB;
        }

        public override ApplicationRow FindByCodeHash(string codeHash)
        {
            Check();
            lock (m_lock)
            {
                Reads++;
                Entry e = m_rows.FirstOrDefault(r => r.Hash == codeHash && Live(r));
                return e == null ? null : Row(e);
            }
        }

        public override string CodeHashOf(Guid id)
        {
            Check();
            lock (m_lock)
                return m_rows.FirstOrDefault(r => r.Id == id && Live(r))?.Hash;
        }

        public override ApplicationRow Find(Guid id)
        {
            Check();
            lock (m_lock)
            {
                Entry e = m_rows.FirstOrDefault(r => r.Id == id && Live(r));
                return e == null ? null : Row(e);
            }
        }

        public override ApplicationPage List(ApplicationStateFilter state, int limit, string after)
        {
            Check();
            lock (m_lock)
            {
                List<Entry> all = m_rows.Where(r => Live(r) && (state == ApplicationStateFilter.All || (int)r.State == (int)state)).OrderBy(r => r.Applied).ThenBy(r => r.Id.ToString("D"), StringComparer.Ordinal).ToList();
                int start = after == null ? 0 : all.FindIndex(r => r.Id.ToString("D") == after) + 1;
                List<Entry> page = all.Skip(start).Take(limit).ToList();
                string next = start + page.Count < all.Count ? page.Last().Id.ToString("D") : null;
                return new ApplicationPage(page.Select(Row).ToList(), next);
            }
        }

        private ApplicationDecideResult Decide(Guid id, Guid by, long keepSeconds, ApplicationState to)
        {
            Check();
            lock (m_lock)
            {
                Entry e = m_rows.FirstOrDefault(r => r.Id == id && Live(r));
                if (e == null)
                    return ApplicationDecideResult.NotFound;
                if (e.State == to)
                    return ApplicationDecideResult.AlreadyDecided;
                if (e.State != ApplicationState.Waiting)
                    return ApplicationDecideResult.Conflict;
                e.State = to;
                e.Decided = Now;
                e.DecidedBy = by;
                e.Expires = Now + keepSeconds;
                return ApplicationDecideResult.Decided;
            }
        }

        public override ApplicationDecideResult Approve(Guid id, Guid by, long keepSeconds)
        {
            return Decide(id, by, keepSeconds, ApplicationState.Approved);
        }

        public override ApplicationDecideResult Reject(Guid id, Guid by, long keepSeconds)
        {
            return Decide(id, by, keepSeconds, ApplicationState.Rejected);
        }

        public override IReadOnlyList<Guid> RejectWaiting(ApplicationFilter filter, Guid by, long keepSeconds, int limit)
        {
            Check();
            lock (m_lock)
            {
                List<Entry> chosen = m_rows
                    .Where(r => Live(r) && r.State == ApplicationState.Waiting && (filter.AppliedBefore == null || r.Applied < filter.AppliedBefore.Value) && (filter.AppliedAfter == null || r.Applied > filter.AppliedAfter.Value))
                    .OrderBy(r => r.Applied).ThenBy(r => r.Id.ToString("D"), StringComparer.Ordinal).Take(limit).ToList();
                foreach (Entry e in chosen)
                {
                    e.State = ApplicationState.Rejected;
                    e.Decided = Now;
                    e.DecidedBy = by;
                    e.Expires = Now + keepSeconds;
                }
                return chosen.Select(e => e.Id).ToList();
            }
        }

        public override bool Delete(Guid id)
        {
            Check();
            lock (m_lock)
                return m_rows.RemoveAll(r => r.Id == id) > 0;
        }

        public override int Sweep(int limit)
        {
            Check();
            lock (m_lock)
            {
                List<Entry> lapsed = m_rows.Where(r => !Live(r)).Take(limit).ToList();
                m_rows.RemoveAll(r => lapsed.Contains(r));
                return lapsed.Count;
            }
        }

        public override int PendingCount()
        {
            Check();
            lock (m_lock)
                return m_rows.Count(r => r.State == ApplicationState.Waiting && Live(r));
        }
    }
}
