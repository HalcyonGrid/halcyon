using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// What a region has to tell owners about objects it returned to them. The first return is told at the next look; those that follow are collected and told in one message, which names each kind of object
    /// once with how many there were. The time they are collected for doubles from <see cref="FirstWait"/> to <see cref="LongestWait"/> while returns go on. It starts again at the first when, after a wait, none came for as long again.
    /// </summary>
    internal sealed class ReturnNotices
    {
        public static readonly TimeSpan FirstWait = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(60);

        /// <summary>The most bytes of UTF-8 a message takes: a viewer's message holds 1024 with its end.</summary>
        internal const int MaxMessageBytes = 1000;

        /// <summary>The most names kept for one owner and reason; objects of any further name are counted only.</summary>
        private const int MaxNames = 100;

        private sealed class Batch
        {
            public string Reason;
            public Vector3 Location;
            public int Count;
            public readonly Dictionary<string, int> Names = new Dictionary<string, int>(StringComparer.Ordinal);
        }

        private sealed class Owner
        {
            public readonly List<Batch> Batches = new List<Batch>();
            public TimeSpan Wait;
            public TimeSpan NotBefore;
        }

        private readonly Dictionary<UUID, Owner> m_owners = new Dictionary<UUID, Owner>();
        private readonly Func<TimeSpan> m_clock;

        /// <param name="clock">A time that only goes forward; null is the system's.</param>
        public ReturnNotices(Func<TimeSpan> clock = null)
        {
            m_clock = clock ?? (() => TimeSpan.FromMilliseconds(Environment.TickCount64));
        }

        public void Add(UUID owner, string objectName, Vector3 location, string reason)
        {
            lock (m_owners)
            {
                Owner to;
                if (!m_owners.TryGetValue(owner, out to)) m_owners[owner] = to = new Owner { NotBefore = m_clock() };

                Batch batch = to.Batches.Find(b => b.Reason == reason);
                if (batch == null) to.Batches.Add(batch = new Batch { Reason = reason, Location = location });

                batch.Count++;
                string name = objectName ?? String.Empty;
                int soFar;
                if (batch.Names.TryGetValue(name, out soFar) || batch.Names.Count < MaxNames) batch.Names[name] = soFar + 1;
            }
        }

        /// <summary>The messages to send now, one for each owner whose time has come, or for every owner with something to be told when <paramref name="all"/> is set (the region stops). They are not kept.</summary>
        public List<KeyValuePair<UUID, string>> Take(string regionName, bool all)
        {
            List<KeyValuePair<UUID, string>> messages = new List<KeyValuePair<UUID, string>>();
            lock (m_owners)
            {
                TimeSpan now = m_clock();
                foreach (KeyValuePair<UUID, Owner> each in m_owners.ToArray())
                {
                    Owner to = each.Value;
                    if (to.Batches.Count == 0)
                    {
                        if (now >= to.NotBefore + to.Wait) m_owners.Remove(each.Key);
                        continue;
                    }

                    if (!all && now < to.NotBefore) continue;

                    messages.Add(new KeyValuePair<UUID, string>(each.Key, Message(to.Batches, regionName)));
                    to.Batches.Clear();
                    to.Wait = to.Wait == TimeSpan.Zero ? FirstWait : TimeSpan.FromTicks(Math.Min(to.Wait.Ticks * 2, LongestWait.Ticks));
                    to.NotBefore = now + to.Wait;
                }
            }

            return messages;
        }

        /// <summary>How many objects each owner has still to be told of (a test looks).</summary>
        internal Dictionary<UUID, int> Waiting()
        {
            lock (m_owners) return m_owners.Where(o => o.Value.Batches.Count > 0).ToDictionary(o => o.Key, o => o.Value.Batches.Sum(b => b.Count));
        }

        private static string Message(List<Batch> batches, string regionName)
        {
            int count = batches.Sum(b => b.Count);
            Batch first = batches[0];
            if (count == 1)
                return String.Format(CultureInfo.InvariantCulture, "Your object {0} was returned from {1} in region {2} due to {3}", first.Names.Keys.First(), first.Location, regionName, first.Reason);

            StringBuilder message = new StringBuilder();
            message.AppendFormat(CultureInfo.InvariantCulture, "Your {0} objects were returned from region {1}", count, regionName);
            int left = MaxMessageBytes - Encoding.UTF8.GetByteCount(message.ToString());

            for (int i = 0; i < batches.Count; i++)
            {
                Batch batch = batches[i];
                string start = String.Format(CultureInfo.InvariantCulture, "\nDue to {0}, the first from {1}: ", batch.Reason, batch.Location);
                int room = left / (batches.Count - i);   // each reason gets its share, and what one leaves goes to the next
                string part = start + List(batch, room - Encoding.UTF8.GetByteCount(start));
                message.Append(part);
                left -= Encoding.UTF8.GetByteCount(part);
            }

            return message.ToString();
        }

        /// <summary>The names, the most frequent first, as far as there is room, and how many objects are not named.</summary>
        private static string List(Batch batch, int room)
        {
            const int ForTheRest = 32;
            StringBuilder list = new StringBuilder();
            int named = 0;
            foreach (KeyValuePair<string, int> each in batch.Names.OrderByDescending(n => n.Value).ThenBy(n => n.Key, StringComparer.Ordinal))
            {
                string item = (list.Length > 0 ? ", " : String.Empty) + (each.Value > 1 ? each.Value.ToString(CultureInfo.InvariantCulture) + " x " : String.Empty) + each.Key;
                int bytes = Encoding.UTF8.GetByteCount(item);
                if (bytes + ForTheRest > room) break;

                list.Append(item);
                room -= bytes;
                named += each.Value;
            }

            int rest = batch.Count - named;
            if (rest > 0) list.Append(named > 0 ? " and " : String.Empty).Append(rest.ToString(CultureInfo.InvariantCulture)).Append(named > 0 ? " more" : " objects");
            return list.ToString();
        }
    }
}
