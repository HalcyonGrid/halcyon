using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;

namespace Halcyon.Testing
{
    /// <summary>
    /// The invitation code tables in memory (ADR 0051 decision 5): the same contract as <see cref="SignUpInviteStore"/> over its two tables, for the tests of the layers above it (sign-up, the account service, the admin
    /// routes). The clock is the test's (<see cref="Now"/>). The store's own SQL is tested against MySQL (<c>SignUpInviteStoreTests</c>).
    /// </summary>
    public sealed class MemoryInviteStore : SignUpInviteStore
    {
        private sealed class Entry
        {
            public Guid Id;
            public string Hash;
            public Guid CreatedBy;
            public long Created;
            public long Expires;
            public int? MaxUses;
            public int Uses;
            public long Revoked;
            public string Label;
            public string ForFirst;
            public string ForLast;
        }

        private readonly List<Entry> m_rows = new List<Entry>();
        private readonly List<(Guid Invite, Guid User, long Used)> m_uses = new List<(Guid, Guid, long)>();
        private readonly object m_lock = new object();

        /// <summary>The database's clock, in seconds since the epoch.</summary>
        public long Now { get; set; } = 1800000000;

        /// <summary>Makes every call fail, as a database that is away does.</summary>
        public Exception Fails { get; set; }

        /// <summary>Every <see cref="TryUse"/> and <see cref="Find"/> asked: a test of "before the table is read" counts these.</summary>
        public int Reads { get; private set; }

        public IReadOnlyList<(Guid Invite, Guid User, long Used)> Uses
        {
            get { lock (m_lock) return m_uses.ToArray(); }
        }

        public int Count
        {
            get { lock (m_lock) return m_rows.Count; }
        }

        /// <summary>Every column the store holds of every code, as text: what a test searches for a code that must not be there.</summary>
        public string Everything()
        {
            lock (m_lock)
                return String.Join("\n", m_rows.Select(r => String.Join("|", r.Id, r.Hash, r.CreatedBy, r.Created, r.Expires, r.MaxUses, r.Uses, r.Revoked, r.Label, r.ForFirst, r.ForLast)));
        }

        /// <summary>A use taken and recorded in one step, as a sign-up that made an account does.</summary>
        public void TakeUse(Guid inviteId, Guid userId)
        {
            lock (m_lock)
            {
                m_rows.Single(r => r.Id == inviteId).Uses++;
                m_uses.Add((inviteId, userId, Now));
            }
        }

        /// <summary>Ends the code by time: its lifetime was over a second ago.</summary>
        public void Expire(Guid inviteId)
        {
            lock (m_lock)
                m_rows.Single(r => r.Id == inviteId).Expires = Now - 1;
        }

        private void Check()
        {
            if (Fails != null)
                throw Fails;
        }

        private InviteState StateOf(Entry e)
        {
            return InviteStates.Of(e.Revoked, e.Uses, e.MaxUses, e.Expires, Now);
        }

        private InviteRow Row(Entry e)
        {
            return new InviteRow(e.Id, e.CreatedBy, e.Created, e.Expires, e.MaxUses, e.Uses, e.Revoked, e.Label, e.ForFirst, e.ForLast, StateOf(e));
        }

        private bool Matches(Entry e, InviteFilter f)
        {
            InviteState state = StateOf(e);
            bool stateOk = f.State switch
            {
                InviteStateFilter.All => true,
                InviteStateFilter.Live => state == InviteState.Live,
                InviteStateFilter.PartlyUsed => state == InviteState.PartlyUsed,
                InviteStateFilter.UsedUp => state == InviteState.UsedUp,
                InviteStateFilter.Expired => state == InviteState.Expired,
                _ => state == InviteState.Revoked,
            };
            return stateOk && (f.CreatedBy == null || f.CreatedBy.Value == e.CreatedBy) && (f.CreatedBefore == null || e.Created < f.CreatedBefore.Value);
        }

        public override void Make(NewInvite invite)
        {
            Check();
            lock (m_lock)
            {
                if (m_rows.Any(r => r.Hash == invite.CodeHash || r.Id == invite.Id))
                    throw new InvalidOperationException("duplicate");
                m_rows.Add(new Entry { Id = invite.Id, Hash = invite.CodeHash, CreatedBy = invite.CreatedBy, Created = invite.Created, Expires = invite.Expires, MaxUses = invite.MaxUses, Label = invite.Label ?? String.Empty, ForFirst = invite.ForFirst ?? String.Empty, ForLast = invite.ForLast ?? String.Empty });
            }
        }

        public override bool MakeWithinLimit(NewInvite invite, int limit)
        {
            Check();
            lock (m_lock)
            {
                if (m_rows.Count(r => r.CreatedBy == invite.CreatedBy && r.Uses == 0 && StateOf(r) == InviteState.Live) >= limit)
                    return false;
                Make(invite);
                return true;
            }
        }

        public override int RevokeMany(IReadOnlyList<Guid> ids)
        {
            Check();
            lock (m_lock)
            {
                List<Entry> chosen = m_rows.Where(r => ids.Contains(r.Id) && InviteStates.CanBeUsed(StateOf(r))).ToList();
                foreach (Entry e in chosen)
                    e.Revoked = Now;
                return chosen.Count;
            }
        }

        public override Guid? TryUse(string codeHash, string forFirst, string forLast)
        {
            Check();
            lock (m_lock)
            {
                Reads++;
                Entry e = m_rows.FirstOrDefault(r => r.Hash == codeHash);
                if (e == null || !InviteStates.CanBeUsed(StateOf(e)))
                    return null;
                if (e.ForFirst.Length > 0 && !(String.Equals(e.ForFirst, forFirst, StringComparison.Ordinal) && String.Equals(e.ForLast, forLast, StringComparison.Ordinal)))
                    return null;
                e.Uses++;
                return e.Id;
            }
        }

        public override void RecordUse(Guid inviteId, Guid userId)
        {
            Check();
            lock (m_lock)
                m_uses.Add((inviteId, userId, Now));
        }

        public override void GiveBack(Guid inviteId)
        {
            Check();
            lock (m_lock)
            {
                Entry e = m_rows.FirstOrDefault(r => r.Id == inviteId);
                if (e != null && e.Uses > 0)
                    e.Uses--;
            }
        }

        public override InviteRow Find(Guid id)
        {
            Check();
            lock (m_lock)
            {
                Reads++;
                Entry e = m_rows.FirstOrDefault(r => r.Id == id);
                return e == null ? null : Row(e);
            }
        }

        public override InvitePage List(InviteFilter filter, int limit, string after)
        {
            Check();
            lock (m_lock)
            {
                List<Entry> all = m_rows.Where(r => Matches(r, filter)).OrderBy(r => r.Created).ThenBy(r => r.Id.ToString("D"), StringComparer.Ordinal).ToList();
                int start = after == null ? 0 : all.FindIndex(r => r.Id.ToString("D") == after) + 1;
                List<Entry> page = all.Skip(start).Take(limit).ToList();
                string next = start + page.Count < all.Count ? page.Last().Id.ToString("D") : null;
                return new InvitePage(page.Select(Row).ToList(), next);
            }
        }

        public override InviteRevokeResult Revoke(Guid id, Guid? madeBy)
        {
            Check();
            lock (m_lock)
            {
                Entry e = m_rows.FirstOrDefault(r => r.Id == id && (madeBy == null || r.CreatedBy == madeBy.Value));
                if (e == null)
                    return InviteRevokeResult.NotFound;
                if (!InviteStates.CanBeUsed(StateOf(e)))
                    return InviteRevokeResult.AlreadyEnded;
                e.Revoked = Now;
                return InviteRevokeResult.Revoked;
            }
        }

        public override InviteClearResult ClearOne(Guid id, Guid? madeBy)
        {
            Check();
            lock (m_lock)
            {
                Entry e = m_rows.FirstOrDefault(r => r.Id == id && (madeBy == null || r.CreatedBy == madeBy.Value));
                if (e == null)
                    return InviteClearResult.NotFound;
                if (InviteStates.CanBeUsed(StateOf(e)))
                    return InviteClearResult.StillUsable;
                m_rows.Remove(e);
                m_uses.RemoveAll(u => u.Invite == id);
                return InviteClearResult.Cleared;
            }
        }

        public override int Retire(InviteFilter filter)
        {
            Check();
            lock (m_lock)
            {
                List<Entry> chosen = m_rows.Where(r => InviteStates.CanBeUsed(StateOf(r)) && Matches(r, filter)).ToList();
                foreach (Entry e in chosen)
                    e.Revoked = Now;
                return chosen.Count;
            }
        }

        public override InviteClearCount Clear(InviteFilter filter)
        {
            Check();
            lock (m_lock)
            {
                List<Entry> chosen = m_rows.Where(r => !InviteStates.CanBeUsed(StateOf(r)) && Matches(r, filter)).ToList();
                HashSet<Guid> ids = chosen.Select(r => r.Id).ToHashSet();
                int uses = m_uses.RemoveAll(u => ids.Contains(u.Invite));
                m_rows.RemoveAll(r => ids.Contains(r.Id));
                return new InviteClearCount(chosen.Count, uses);
            }
        }

        /// <summary>Runs after <see cref="HeldBy"/> has counted and before it answers: the moment between a count and what is done with it, which a test fills with another call.</summary>
        public Action AfterHeldBy { get; set; }

        public override int HeldBy(Guid creator)
        {
            Check();
            int held;
            lock (m_lock)
                held = m_rows.Count(r => r.CreatedBy == creator && r.Uses == 0 && StateOf(r) == InviteState.Live);
            AfterHeldBy?.Invoke();
            return held;
        }

        public override InviteClearCount Sweep(int historyDays, int limit)
        {
            Check();
            lock (m_lock)
            {
                long cutoff = Now - historyDays * 86400L;
                List<Entry> old = m_rows.Where(r => !InviteStates.CanBeUsed(StateOf(r)) && EndedAt(r) < cutoff).Take(limit).ToList();
                HashSet<Guid> ids = old.Select(r => r.Id).ToHashSet();
                int uses = m_uses.RemoveAll(u => ids.Contains(u.Invite));
                m_rows.RemoveAll(r => ids.Contains(r.Id));
                return new InviteClearCount(old.Count, uses);
            }
        }

        private long EndedAt(Entry e)
        {
            long end = long.MaxValue;
            if (e.Revoked > 0)
                end = Math.Min(end, e.Revoked);
            if (e.Expires > 0)
                end = Math.Min(end, e.Expires);
            if (e.MaxUses != null && e.Uses >= e.MaxUses.Value)
                end = Math.Min(end, m_uses.Where(u => u.Invite == e.Id).Select(u => u.Used).DefaultIfEmpty(e.Created).Max());
            return end;
        }
    }
}
