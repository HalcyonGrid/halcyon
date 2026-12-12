// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Combat
{
    /// <summary>
    /// The region's limits on what is applied (handoff brief 123 item B6 stage 4, ADR scripting/0010 point 13 and Amendment A6): <c>damage_limit</c> caps each event's amount before <c>on_damage</c> and again after
    /// it; <c>damage_throttle</c> caps what one source does to one target in any one second; healing is capped by <c>hal_heal_throttle</c> alone, when it is set, for the target from all its sources together. All of it on the region's frame.
    /// </summary>
    public sealed partial class DamageModule
    {
        /// <summary>The length of "any one second" of the throttles.</summary>
        private const long WindowMilliseconds = 1000;

        /// <summary>What one source has done to one target in the last second: when and how much, oldest first. Touched only on the frame.</summary>
        private sealed class Window
        {
            public readonly List<(long At, float Amount)> Entries = new List<(long, float)>();

            public float Used(long now)
            {
                int stale = 0;
                while (stale < Entries.Count && now - Entries[stale].At >= WindowMilliseconds)
                    stale++;
                if (stale > 0)
                    Entries.RemoveRange(0, stale);

                float used = 0f;
                foreach ((long _, float amount) in Entries)
                    used += amount;
                return used;
            }
        }

        private readonly Dictionary<(UUID Source, UUID Target, bool Heal), Window> m_windows = new Dictionary<(UUID, UUID, bool), Window>();
        private long m_lastWindowPrune;

        /// <summary>The amount <c>damage_limit</c> allows: a damage over the limit is cut to it, a heal and a limit of 0 (off) are left alone.</summary>
        internal static float CapToLimit(RegionCombatSettings settings, float amount)
        {
            double limit = settings.DamageLimit;
            return limit > 0.0 && amount > limit ? (float)limit : amount;
        }

        /// <summary>The key of an event's source for the throttles: the root prim of its object when it is still in the scene (all the prims of an object are one source), else what the event recorded of it.</summary>
        private static UUID SourceOf(Scene scene, DamageEvent damage)
        {
            if (damage.SourcePart != UUID.Zero)
            {
                SceneObjectPart part = scene.GetSceneObjectPart(damage.SourcePart);
                if (part?.ParentGroup?.RootPart != null)
                    return part.ParentGroup.RootPart.UUID;
            }

            if (damage.SourceInfo != null && damage.SourceInfo.ObjectRoot != UUID.Zero)
                return damage.SourceInfo.ObjectRoot;

            return damage.SourcePart;
        }

        /// <summary>
        /// What the throttles leave of an amount that is about to be applied: a damage keeps what <c>damage_throttle</c> has not spent in the last second for this source and target, a heal what
        /// <c>hal_heal_throttle</c> has not spent in the last second on this target from all sources (and no heal is held back when it is unset). The result is 0 when nothing is left. Nothing is recorded: <see cref="Record"/> does that once the amount is applied.
        /// </summary>
        private float Allow(Scene scene, RegionCombatSettings settings, DamageEvent damage, float amount, long now, out (UUID Source, UUID Target, bool Heal) key)
        {
            key = (UUID.Zero, UUID.Zero, false);   // a zero target: nothing to record
            if (amount > 0f && settings.DamageThrottle > 0.0)
                key = (SourceOf(scene, damage), damage.Target, false);
            else if (amount < 0f && settings.HealThrottle.HasValue)
                key = (UUID.Zero, damage.Target, true);   // one bound for the target, whoever heals it
            else
                return amount;

            double budget = key.Heal ? settings.HealThrottle.Value : settings.DamageThrottle;
            float used = m_windows.TryGetValue(key, out Window window) ? window.Used(now) : 0f;
            float magnitude = Math.Abs(amount);
            float left = (float)Math.Max(0.0, budget - used);
            if (magnitude <= left)
                return amount;

            return key.Heal ? -left : left;
        }

        /// <summary>Notes what was applied against the throttle of its source and target.</summary>
        private void Record((UUID Source, UUID Target, bool Heal) key, float amount, long now)
        {
            if (key.Target == UUID.Zero || amount == 0f)
                return;

            if (!m_windows.TryGetValue(key, out Window window))
            {
                window = new Window();
                m_windows[key] = window;
            }

            window.Entries.Add((now, Math.Abs(amount)));
        }

        /// <summary>Forgets the pairs that have had a second of quiet, a few times a minute.</summary>
        private void PruneWindows(long now)
        {
            if (now - m_lastWindowPrune < 10_000)
                return;
            m_lastWindowPrune = now;

            if (m_windows.Count == 0)
                return;

            List<(UUID, UUID, bool)> idle = null;
            foreach (KeyValuePair<(UUID Source, UUID Target, bool Heal), Window> pair in m_windows)
            {
                if (pair.Value.Used(now) == 0f && pair.Value.Entries.Count == 0)
                    (idle ??= new List<(UUID, UUID, bool)>()).Add(pair.Key);
            }

            if (idle != null)
            {
                foreach ((UUID, UUID, bool) key in idle)
                    m_windows.Remove(key);
            }
        }
    }
}
