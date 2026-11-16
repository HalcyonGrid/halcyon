using System;
using System.Threading;
using Halcyon.Configuration;

namespace Halcyon.Security
{
    /// <summary>
    /// Bounds how many logins a process looks at at once (review F10). A login checks a password with Argon2id, which holds a
    /// worker thread and 19 MiB while it runs and, past <c>argon2_max_concurrent</c>, waits for a slot on a thread of its own: an
    /// unauthenticated caller who opens a few hundred connections at once, each for a different name, would otherwise hold that
    /// many threads blocked and starve the process (the user server also serves every viewer). Past <see cref="Capacity"/> a login
    /// is refused at once, without being counted as a failure: the admin API answers <c>503</c> with <c>Retry-After</c>, a viewer
    /// is told the login server is busy. A slot is held while the login is counted and its password checked, never while the
    /// answer to a failure is held back (<see cref="ThrottleLimits"/>), so waiting for a delay cannot fill the gate.
    ///
    /// <para>The residual: someone who can hold <see cref="Capacity"/> logins open at once can make every other login get "busy"
    /// for as long as they keep it up. They could already make every other login wait behind their hashes (that is what the
    /// slot limit of Argon2id does); this turns the wait into a quick, honest refusal and keeps the process alive.</para>
    /// </summary>
    public sealed class LoginGate
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary><c>[Security] login_max_pending</c>: logins checking, or waiting for a hash slot, at once. Default eight per processor.</summary>
        public static int DefaultCapacity
        {
            get { return Math.Max(4, Environment.ProcessorCount * 8); }
        }

        private const int MaxCapacity = 100000;

        private readonly int m_capacity;
        private int m_inUse;

        public LoginGate(int capacity)
        {
            if (capacity < 1 || capacity > MaxCapacity)
                throw new ArgumentOutOfRangeException(nameof(capacity), "A login gate holds 1 to " + MaxCapacity + " logins.");
            m_capacity = capacity;
        }

        public int Capacity
        {
            get { return m_capacity; }
        }

        /// <summary>How many logins hold a slot now.</summary>
        public int InUse
        {
            get { return Volatile.Read(ref m_inUse); }
        }

        /// <summary>A slot, to dispose when the password has been checked; null when every slot is taken.</summary>
        public IDisposable TryEnter()
        {
            if (Interlocked.Increment(ref m_inUse) > m_capacity)
            {
                Interlocked.Decrement(ref m_inUse);
                return null;
            }

            return new Slot(this);
        }

        private sealed class Slot : IDisposable
        {
            private LoginGate m_gate;

            public Slot(LoginGate gate)
            {
                m_gate = gate;
            }

            public void Dispose()
            {
                LoginGate gate = Interlocked.Exchange(ref m_gate, null);
                if (gate != null)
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

        /// <summary>Sets the process's gate from <c>[Security] login_max_pending</c> (1 to 100000).</summary>
        /// <exception cref="ArgumentException">The value is out of range; the message names the key.</exception>
        public static void Configure(IConfig security)
        {
            int capacity = security == null ? DefaultCapacity : security.GetInt("login_max_pending", DefaultCapacity);
            if (capacity < 1 || capacity > MaxCapacity)
                throw new ArgumentException("[Security] login_max_pending must be 1 to " + MaxCapacity + ".");

            if (capacity != s_shared.Capacity)
            {
                s_shared = new LoginGate(capacity);
                m_log.InfoFormat("[LOGIN]: At most {0} logins are checked or waiting at once; further ones are told the server is busy.", capacity);
            }
        }
    }
}
