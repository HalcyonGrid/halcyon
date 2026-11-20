// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Threading;

namespace Halcyon.Region.CoreModules.Avatar.Profiles
{
    /// <summary>
    /// How many profile pictures the process decodes at once, and for how long each may run (brief 20 session A review, item 1). Decoding is CPU-bound and what is decoded is a stranger's bytes, so the
    /// number of decodes in flight is a limit of the process, not of an agent or a region: <see cref="Shared"/> is the one every module uses. A decode that cannot get a slot within <see cref="SlotWait"/> is
    /// turned away (503), and one that holds its slot longer than <see cref="Budget"/> is cancelled.
    /// </summary>
    public sealed class ProfileImageDecodeGate
    {
        /// <summary>The slots every region module in the process shares.</summary>
        public static ProfileImageDecodeGate Shared { get; } = new ProfileImageDecodeGate(2, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3));

        private readonly object m_lock = new object();
        private SemaphoreSlim m_slots;
        private int m_limit;
        private int m_running;
        private int m_peak;
        private int m_started;

        /// <summary>How long a decode waits for a slot before it is turned away.</summary>
        public TimeSpan SlotWait { get; }

        /// <summary>The longest a decode may run once it has a slot.</summary>
        public TimeSpan Budget { get; }

        public ProfileImageDecodeGate(int slots, TimeSpan slotWait, TimeSpan budget)
        {
            if (slots < 1)
                throw new ArgumentOutOfRangeException(nameof(slots));
            m_limit = slots;
            m_slots = new SemaphoreSlim(slots, slots);
            SlotWait = slotWait;
            Budget = budget;
        }

        /// <summary>The number of slots.</summary>
        public int Limit { get { lock (m_lock) return m_limit; } }

        /// <summary>How many decodes have been given a slot since the gate was made (the tests' proof that a refusal decoded nothing).</summary>
        public int DecodesStarted { get { return Volatile.Read(ref m_started); } }

        /// <summary>The most decodes that held a slot at the same moment.</summary>
        public int PeakConcurrent { get { return Volatile.Read(ref m_peak); } }

        /// <summary>
        /// Sets the number of slots (from <c>[AgentProfile] MaxConcurrentImageDecodes</c>, when a region loads). A change applies to decodes that start afterwards; one in flight finishes on the slot it holds.
        /// </summary>
        public void Configure(int slots)
        {
            if (slots < 1)
                throw new ArgumentOutOfRangeException(nameof(slots));
            lock (m_lock)
            {
                if (slots == m_limit)
                    return;
                m_limit = slots;
                m_slots = new SemaphoreSlim(slots, slots);
            }
        }

        /// <summary>A slot to hold while decoding (dispose it to give it back), or null when none became free within <see cref="SlotWait"/>.</summary>
        public IDisposable TryEnter()
        {
            SemaphoreSlim slots;
            lock (m_lock)
                slots = m_slots;

            if (!slots.Wait(SlotWait))
                return null;

            Interlocked.Increment(ref m_started);
            int now = Interlocked.Increment(ref m_running);
            int peak;
            while (now > (peak = Volatile.Read(ref m_peak)) && Interlocked.CompareExchange(ref m_peak, now, peak) != peak)
            {
            }

            return new Slot(this, slots);
        }

        /// <summary>A token that is cancelled when the decode's time is up.</summary>
        public CancellationTokenSource NewBudget()
        {
            return new CancellationTokenSource(Budget);
        }

        private sealed class Slot : IDisposable
        {
            private readonly ProfileImageDecodeGate m_gate;
            private readonly SemaphoreSlim m_slots;
            private int m_released;

            public Slot(ProfileImageDecodeGate gate, SemaphoreSlim slots)
            {
                m_gate = gate;
                m_slots = slots;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref m_released, 1) != 0)
                    return;
                Interlocked.Decrement(ref m_gate.m_running);
                m_slots.Release();
            }
        }
    }
}
