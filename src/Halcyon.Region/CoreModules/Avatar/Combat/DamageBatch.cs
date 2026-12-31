// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Combat
{
    /// <summary>
    /// The damage events of one target that were gathered for one frame (ADR scripting/0010 point 7): at most <see cref="DamageRules.BatchSize"/> of them, shown to the target's scripts as <c>on_damage(n)</c> and settled
    /// when every script posted to has finished its handler or after <see cref="DamageRules.SettleMilliseconds"/>. What a script reads and changes goes through the interface; the frame creates, settles and closes it. The
    /// scripts run on the engine's threads, so every member the interface has takes the batch's own lock, which is never held across a call to the engine, a viewer or another module.
    /// </summary>
    internal sealed class DamageBatch : IDamageBatch
    {
        /// <summary>One change a script made to an amount (<c>llAdjustDamage</c>): the prim, the script's name and the amount it left (after the region's bounds), for the combat log.</summary>
        internal readonly struct Change
        {
            public readonly UUID Task;
            public readonly string Script;
            public readonly float NewAmount;

            public Change(UUID task, string script, float newAmount)
            {
                Task = task;
                Script = script;
                NewAmount = newAmount;
            }
        }

        /// <summary>One event of the batch: what it started as, what it is now, and who last changed it (the combat log's record of a script's change).</summary>
        internal sealed class Entry
        {
            public readonly DamageEvent Event;
            public float Amount;

            /// <summary>Not shown to the handler: the source is the avatar's own attachment or the object it sits on. It is applied as it came.</summary>
            public readonly bool Skipped;

            /// <summary>The prim and the script that last changed the amount; zero and empty when no script did.</summary>
            public UUID ChangedByTask;
            public string ChangedByScript = string.Empty;

            /// <summary>Every change in order, at most <see cref="CombatLogJson.MaxChanges"/> (the amount is the last change whatever was not kept); null when no script changed it.</summary>
            public List<Change> Changes;

            public Entry(DamageEvent evt, bool skipped)
            {
                Event = evt;
                Amount = evt.Amount;
                Skipped = skipped;
            }
        }

        private readonly object m_gate = new object();
        private readonly Func<RegionCombatSettings> m_settings;
        private readonly Entry[] m_entries;
        private readonly int[] m_view;
        private bool m_open = true;
        private int m_expected = -1;
        private int m_ended;

        /// <summary>The region's clock when the batch was posted: the deadline is <see cref="DamageRules.SettleMilliseconds"/> after it.</summary>
        public readonly long PostedAt;

        public DamageBatch(Entry[] entries, Func<RegionCombatSettings> settings, long postedAt)
        {
            m_entries = entries;
            m_settings = settings;
            PostedAt = postedAt;

            List<int> view = new List<int>(entries.Length);
            for (int i = 0; i < entries.Length; i++)
            {
                if (!entries[i].Skipped)
                    view.Add(i);
            }
            m_view = view.ToArray();
        }

        public Entry[] Entries { get { return m_entries; } }

        /// <summary>The number of events the handler is told of.</summary>
        public int Count { get { return m_view.Length; } }

        public bool IsOpen
        {
            get { lock (m_gate) return m_open; }
        }

        /// <summary>Whether a script has anything to be told of: some event is shown to the handler.</summary>
        public bool HasView { get { return m_view.Length > 0; } }

        public DamageDetail Read(int index)
        {
            if (index < 0 || index >= m_view.Length)
                return null;

            lock (m_gate)
                return Describe(m_entries[m_view[index]]);
        }

        /// <summary>The events shown to the handler, as they are now.</summary>
        public DamageDetail[] Details()
        {
            DamageDetail[] details = new DamageDetail[m_view.Length];
            lock (m_gate)
            {
                for (int i = 0; i < details.Length; i++)
                    details[i] = Describe(m_entries[m_view[i]]);
            }
            return details;
        }

        public bool Adjust(int index, float newAmount, UUID task, string script)
        {
            if (index < 0 || index >= m_view.Length || float.IsNaN(newAmount) || float.IsInfinity(newAmount))
                return false;

            RegionCombatSettings settings = m_settings();
            double? floor = settings.DamageAdjustFloor, ceiling = settings.DamageAdjustCeiling;
            double amount = newAmount;
            if (floor.HasValue && amount < floor.Value)
                amount = floor.Value;
            if (ceiling.HasValue && amount > ceiling.Value)
                amount = ceiling.Value;

            lock (m_gate)
            {
                if (!m_open)
                    return false;

                Entry entry = m_entries[m_view[index]];
                entry.Amount = (float)amount;
                entry.ChangedByTask = task;
                entry.ChangedByScript = script ?? string.Empty;
                if (entry.Changes == null)
                    entry.Changes = new List<Change>(2);
                if (entry.Changes.Count < CombatLogJson.MaxChanges)
                    entry.Changes.Add(new Change(task, entry.ChangedByScript, (float)amount));
                return true;
            }
        }

        /// <summary>Called by the engine for each script the event was posted to, whichever thread it finished on (and possibly before the post that made it returned).</summary>
        public void OnEnded()
        {
            lock (m_gate)
                m_ended++;
        }

        /// <summary>Tells how many scripts the post went to; the batch is complete when that many have reported.</summary>
        public void SetExpected(int scripts)
        {
            lock (m_gate)
                m_expected = scripts;
        }

        /// <summary>Whether every script posted to has reported (a batch not posted to anyone is complete at once).</summary>
        public bool IsComplete
        {
            get { lock (m_gate) return m_expected >= 0 && m_ended >= m_expected; }
        }

        /// <summary>Settles: from now a change is refused. The amounts the entries hold are the ones applied.</summary>
        public void Close()
        {
            lock (m_gate)
                m_open = false;
        }

        private static DamageDetail Describe(Entry entry)
        {
            return Describe(entry.Event, entry.Amount);
        }

        /// <summary>An event as a script sees it, with an amount.</summary>
        internal static DamageDetail Describe(DamageEvent evt, float amount)
        {
            DamageSourceInfo source = evt.SourceInfo;
            return new DamageDetail
            {
                Key = source?.Key ?? evt.SourcePart,
                Name = source?.Name ?? string.Empty,
                Owner = source?.Owner ?? evt.SourceOwner,
                Group = source?.Group ?? UUID.Zero,
                Rezzer = source?.Rezzer ?? UUID.Zero,
                Position = source?.Position ?? Vector3.Zero,
                Rotation = source?.Rotation ?? Quaternion.Identity,
                Velocity = source?.Velocity ?? Vector3.Zero,
                DetectedType = source?.DetectedType ?? 0,
                LinkNumber = source?.LinkNumber ?? 0,
                Amount = amount,
                DamageType = evt.Type,
                Original = evt.OriginalAmount,
            };
        }
    }
}
