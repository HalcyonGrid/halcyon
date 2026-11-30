using System;
using System.Collections.Generic;
using System.Threading;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// One in-process lock for each thing that can be sold once, an object (its group's id) or a parcel (its region and local id) (handoff brief 117, review finding F2). An object or a parcel belongs to one
    /// region process, so the lock covers what the database cannot: <b>re-check, charge, deliver and, when the delivery fails, reverse</b>, as one step, so a second buyer who asked while the first was between
    /// his charge and his delivery waits, then finds the thing sold and is not charged. It is held across inventory and storage calls on purpose and across no database row lock (the transfer takes and releases
    /// its own). A lock is dropped from the table when its last holder leaves, so the table does not grow with the number of objects ever sold. Re-entrant for the thread that holds it.
    /// </summary>
    public static class SaleLock
    {
        private sealed class Gate
        {
            public int Users;
        }

        private static readonly Dictionary<object, Gate> s_gates = new Dictionary<object, Gate>();

        /// <summary>Waits for the lock of <paramref name="key"/> (an object's group id, or a parcel's region id and local id) and returns what releases it.</summary>
        public static IDisposable Hold(object key)
        {
            Gate gate;
            lock (s_gates)
            {
                if (!s_gates.TryGetValue(key, out gate))
                {
                    gate = new Gate();
                    s_gates[key] = gate;
                }
                gate.Users++;
            }

            Monitor.Enter(gate);
            return new Release(key, gate);
        }

        /// <summary>How many things are locked or waited for at this moment (tests: the table empties).</summary>
        public static int InUse
        {
            get { lock (s_gates) { return s_gates.Count; } }
        }

        private sealed class Release : IDisposable
        {
            private readonly object m_key;
            private Gate m_gate;

            public Release(object key, Gate gate)
            {
                m_key = key;
                m_gate = gate;
            }

            public void Dispose()
            {
                Gate gate = Interlocked.Exchange(ref m_gate, null);
                if (gate == null)
                    return;

                Monitor.Exit(gate);
                lock (s_gates)
                {
                    if (--gate.Users == 0)
                        s_gates.Remove(m_key);
                }
            }
        }
    }
}
