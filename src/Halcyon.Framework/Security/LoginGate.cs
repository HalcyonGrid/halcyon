using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using Halcyon.Configuration;

namespace Halcyon.Security
{
    /// <summary>Why <see cref="LoginGate.TryEnter(IPAddress, out GateRefusal)"/> gave no slot.</summary>
    public enum GateRefusal
    {
        /// <summary>A slot was given.</summary>
        None,

        /// <summary>Every slot of the process is taken (<c>login_max_pending</c>).</summary>
        Full,

        /// <summary>The caller's address already holds its share of the slots (<c>login_max_pending_per_address</c>); no slot was taken from anyone else.</summary>
        AddressShare,
    }

    /// <summary>
    /// Bounds how many logins a process looks at at once (review F10). A login checks a password with Argon2id, which holds a
    /// worker thread and 19 MiB while it runs and, past <c>argon2_max_concurrent</c>, waits for a slot on a thread of its own: an
    /// unauthenticated caller who opens a few hundred connections at once, each for a different name, would otherwise hold that
    /// many threads blocked and starve the process (the user server also serves every viewer). Past <see cref="Capacity"/> a login
    /// is refused at once, without being counted as a failure: the admin API answers <c>503</c> with <c>Retry-After</c>, a viewer
    /// is told the login server is busy. A slot is held while the login is counted and its password checked, never while the
    /// answer to a failure is held back (<see cref="ThrottleLimits"/>), so waiting for a delay cannot fill the gate.
    ///
    /// <para>A bound like that is a denial-of-service lever: whoever holds <see cref="Capacity"/> logins open at once makes every
    /// other login get "busy". So one client address may hold at most <see cref="PerAddress"/> of the slots (owner decision,
    /// 2026-11-18): an address that holds its share is refused without taking a slot from anyone else, and the lever can only be
    /// pulled by someone who holds enough addresses, or who sits behind the same NAT as the people they starve. The address is the
    /// one the login throttle counts (the client behind a trusted proxy; <see cref="LoginThrottle.AddressPart"/>: an IPv6 address
    /// by its /64, an IPv4-mapped one as IPv4). The per-address counts are in a table with an entry only while the address holds a
    /// slot, so it is never larger than the slots held and an attacker spraying addresses cannot grow it.</para>
    /// </summary>
    public sealed class LoginGate
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary><c>[Security] login_max_pending</c>: logins checking, or waiting for a hash slot, at once. Default eight per processor.</summary>
        public static int DefaultCapacity
        {
            get { return Math.Max(4, Environment.ProcessorCount * 8); }
        }

        /// <summary>
        /// <c>[Security] login_max_pending_per_address</c> when it is unset or 0: a quarter of the capacity, at least 2 (a login in flight
        /// is a password check of about a tenth of a second, so two is a household), and never above the capacity.
        /// </summary>
        public static int DefaultPerAddress(int capacity)
        {
            return Math.Min(capacity, Math.Max(2, capacity / 4));
        }

        /// <summary>The least time between two log lines about addresses refused for their share.</summary>
        public static readonly TimeSpan ShareLogInterval = TimeSpan.FromSeconds(30);

        private const int MaxCapacity = 100000;

        private readonly int m_capacity;
        private readonly int m_perAddress;
        private readonly TimeProvider m_time;
        private int m_inUse;

        // The slots each address holds, by LoginThrottle.AddressPart. An entry exists only while its count is above zero. Every change
        // is under the lock, which is what makes the check against the share and the take of the slot one step.
        private readonly Dictionary<string, int> m_held = new Dictionary<string, int>(StringComparer.Ordinal);
        private long m_lastShareLog;
        private long m_skippedShareLogs;

        /// <param name="capacity">1 to 100000.</param>
        /// <param name="perAddress">The most one address holds, 1 to <paramref name="capacity"/>; 0 is <see cref="DefaultPerAddress"/>.</param>
        /// <param name="time">The clock of the log's rate limit; tests set one.</param>
        public LoginGate(int capacity, int perAddress = 0, TimeProvider time = null)
        {
            if (capacity < 1 || capacity > MaxCapacity)
                throw new ArgumentOutOfRangeException(nameof(capacity), "A login gate holds 1 to " + MaxCapacity + " logins.");
            if (perAddress < 0 || perAddress > capacity)
                throw new ArgumentOutOfRangeException(nameof(perAddress), "An address may hold 1 to " + capacity + " of the logins (0 is the default).");
            m_capacity = capacity;
            m_perAddress = perAddress == 0 ? DefaultPerAddress(capacity) : perAddress;
            m_time = time ?? TimeProvider.System;
        }

        public int Capacity
        {
            get { return m_capacity; }
        }

        /// <summary>The most slots one address (<see cref="LoginThrottle.AddressPart"/>) holds at once.</summary>
        public int PerAddress
        {
            get { return m_perAddress; }
        }

        /// <summary>How many logins hold a slot now.</summary>
        public int InUse
        {
            get { return Volatile.Read(ref m_inUse); }
        }

        /// <summary>How many addresses hold a slot now: the size of the table, never more than <see cref="InUse"/>.</summary>
        public int AddressesHolding
        {
            get
            {
                lock (m_held)
                    return m_held.Count;
            }
        }

        /// <summary>How many slots the address (its /64 for IPv6) holds now.</summary>
        public int InUseBy(IPAddress address)
        {
            lock (m_held)
                return m_held.TryGetValue(LoginThrottle.AddressPart(address), out int held) ? held : 0;
        }

        /// <summary>A slot, to dispose when the password has been checked; null when every slot is taken. Counts no address: for a caller that has none.</summary>
        public IDisposable TryEnter()
        {
            if (Interlocked.Increment(ref m_inUse) > m_capacity)
            {
                Interlocked.Decrement(ref m_inUse);
                return null;
            }

            return new Slot(this, null);
        }

        /// <summary>
        /// A slot for a login from <paramref name="address"/>, to dispose when the password has been checked; null, with the reason in
        /// <paramref name="refusal"/>, when the address already holds its share or every slot is taken. An address over its share is
        /// refused without taking a slot from anyone else, and is told so even when the process is full too. With no address (null)
        /// only the capacity applies.
        /// </summary>
        public IDisposable TryEnter(IPAddress address, out GateRefusal refusal)
        {
            if (address == null)
            {
                IDisposable slot = TryEnter();
                refusal = slot == null ? GateRefusal.Full : GateRefusal.None;
                return slot;
            }

            string key = LoginThrottle.AddressPart(address);
            lock (m_held)
            {
                m_held.TryGetValue(key, out int held);
                if (held >= m_perAddress)
                {
                    refusal = GateRefusal.AddressShare;
                    return null;
                }

                if (Interlocked.Increment(ref m_inUse) > m_capacity)
                {
                    Interlocked.Decrement(ref m_inUse);
                    refusal = GateRefusal.Full;
                    return null;
                }

                m_held[key] = held + 1;
            }

            refusal = GateRefusal.None;
            return new Slot(this, key);
        }

        /// <summary>
        /// Whether the caller should write the log line for an address refused for its share: at most one in every
        /// <see cref="ShareLogInterval"/>, so that a flood of refusals cannot flood the log. <paramref name="skipped"/> is how many
        /// were refused without a line since the last one that had it.
        /// </summary>
        public bool ShouldLogShareRefusal(out long skipped)
        {
            long now = m_time.GetUtcNow().UtcTicks;
            long last = Volatile.Read(ref m_lastShareLog);
            if ((last != 0 && now - last < ShareLogInterval.Ticks) || Interlocked.CompareExchange(ref m_lastShareLog, now, last) != last)
            {
                Interlocked.Increment(ref m_skippedShareLogs);
                skipped = 0;
                return false;
            }

            skipped = Interlocked.Exchange(ref m_skippedShareLogs, 0);
            return true;
        }

        private sealed class Slot : IDisposable
        {
            private LoginGate m_gate;
            private readonly string m_key;

            public Slot(LoginGate gate, string key)
            {
                m_gate = gate;
                m_key = key;
            }

            public void Dispose()
            {
                LoginGate gate = Interlocked.Exchange(ref m_gate, null);
                if (gate == null)
                    return;

                if (m_key != null)
                {
                    lock (gate.m_held)
                    {
                        if (gate.m_held.TryGetValue(m_key, out int held))
                        {
                            if (held <= 1)
                                gate.m_held.Remove(m_key);
                            else
                                gate.m_held[m_key] = held - 1;
                        }
                    }
                }

                Interlocked.Decrement(ref gate.m_inUse);
            }
        }

        // ---- the process's gate, shared by the viewer login and the admin API's login ----

        private static volatile LoginGate s_shared = new LoginGate(DefaultCapacity);

        /// <summary>The process's gate: both logins use it, because both hash with the same CPUs.</summary>
        public static LoginGate Shared
        {
            get { return s_shared; }
        }

        /// <summary>
        /// Sets the process's gate from <c>[Security] login_max_pending</c> (1 to 100000) and <c>login_max_pending_per_address</c> (0, the
        /// default, or 1 to the capacity).
        /// </summary>
        /// <exception cref="ArgumentException">A value is out of range; the message names the key.</exception>
        public static void Configure(IConfig security)
        {
            int capacity = security == null ? DefaultCapacity : security.GetInt("login_max_pending", DefaultCapacity);
            if (capacity < 1 || capacity > MaxCapacity)
                throw new ArgumentException("[Security] login_max_pending must be 1 to " + MaxCapacity + ".");

            int share = security == null ? 0 : security.GetInt("login_max_pending_per_address", 0);
            if (share < 0 || share > MaxCapacity)
                throw new ArgumentException("[Security] login_max_pending_per_address must be 0 (the default) or 1 to " + MaxCapacity + ".");
            if (share > capacity)
                throw new ArgumentException("[Security] login_max_pending_per_address (" + share + ") must not be more than login_max_pending (" + capacity + ").");
            if (share == 0)
                share = DefaultPerAddress(capacity);

            if (capacity != s_shared.Capacity || share != s_shared.PerAddress)
            {
                s_shared = new LoginGate(capacity, share);
                m_log.InfoFormat("[LOGIN]: At most {0} logins are checked or waiting at once, and one client address holds at most {1} of them; further ones are told the server is busy.", capacity, share);
            }
        }
    }
}
