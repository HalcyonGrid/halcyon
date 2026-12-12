// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Scripting.WorldComm;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Combat
{
    /// <summary>
    /// The combat log (handoff brief 123 item B6 stage 5, ADR scripting/0010 points 11 and 14): each settled damage event and each death is said on <c>COMBAT_CHANNEL</c> to the listens of the region, from
    /// <c>COMBAT_LOG_ID</c> with an empty name, as a JSON array of at most <see cref="DamageRules.CombatLogMaxBytes"/> bytes. Lines wait for the next saying, which is at most four times a second for a region
    /// (<see cref="DamageRules.CombatLogIntervalMilliseconds"/>); a death is said at once. Everything here runs on the region's frame.
    /// <para>
    /// <b>A listen hears only what it may see</b> (ADR 0049 point 8): a line names the avatars it concerns (the target, and the wearer of a source attachment), and a listen whose host may not see one of them does not
    /// get that line (<see cref="ScriptPrivacy.Viewpoint.Sees"/>, read when the lines are said: an avatar that has left the region cannot be seen, so its lines go to nobody). No line is built while no listen would hear
    /// it. The one text in a line that a person wrote is the name of a script that changed an amount.
    /// </para>
    /// </summary>
    public sealed partial class DamageModule
    {
        /// <summary>One line of the log waiting to be said: the JSON object, and the avatars it names (a listen that may not see any of them does not get it).</summary>
        private sealed class LogLine
        {
            public string Json;
            public UUID[] Avatars;
        }

        private readonly List<LogLine> m_logLines = new List<LogLine>();
        private long m_lastLogSaid;
        private bool m_logSaidBefore;
        private int m_logBuilds;

        /// <summary>For tests: how many log lines were built as JSON (none are built while nothing listens).</summary>
        internal int LogBuilds { get { return Volatile.Read(ref m_logBuilds); } }

        /// <summary>For tests: the most log lines that wait to be said (<see cref="DamageRules.CombatLogMaxPending"/> unless a test lowers it).</summary>
        internal int CombatLogCapacity { get; set; } = DamageRules.CombatLogMaxPending;

        private static WorldCommModule ListenersOf(Scene scene)
        {
            WorldCommModule comm = scene.RequestModuleInterface<IWorldComm>() as WorldCommModule;
            return comm != null && comm.HasCombatListeners() ? comm : null;
        }

        /// <summary>Logs a damage event that was applied with <paramref name="amount"/>: a <c>DAMAGE</c> line, for an avatar's health and for an object's scripts alike. Nothing is built while nothing listens.</summary>
        private void LogDamage(Scene scene, DamageEvent damage, float amount, DamageBatch.Entry entry)
        {
            if (ListenersOf(scene) == null)
                return;

            if (m_logLines.Count >= CombatLogCapacity)
            {
                scene.StatsReporter?.Measurements.DamageDropped(DamageDropReason.LogFull);
                return;
            }

            Interlocked.Increment(ref m_logBuilds);
            m_logLines.Add(new LogLine { Json = CombatLogJson.Damage(damage, amount, entry?.Changes), Avatars = Named(damage.TargetIsObject ? UUID.Zero : damage.Target, damage.SourceInfo) });
        }

        /// <summary>Logs a death and says the log at once, so that the line comes before the death's action (a bot that is sent home is removed).</summary>
        private void LogDeath(Scene scene, ScenePresence dead, DamageEvent killer, long now)
        {
            if (ListenersOf(scene) == null)
                return;

            if (m_logLines.Count >= CombatLogCapacity)
            {
                // A death is not lost to a full log: the oldest damage line makes room.
                m_logLines.RemoveAt(0);
                scene.StatsReporter?.Measurements.DamageDropped(DamageDropReason.LogFull);
            }

            Interlocked.Increment(ref m_logBuilds);
            m_logLines.Add(new LogLine { Json = CombatLogJson.Death(killer, dead.UUID, dead.AbsolutePosition), Avatars = Named(dead.UUID, killer?.SourceInfo) });
            SayLog(scene, now, force: true);
        }

        /// <summary>The avatars a line names: the target, if it is an avatar, and the wearer of the source, if the source is worn.</summary>
        private static UUID[] Named(UUID targetAvatar, DamageSourceInfo source)
        {
            UUID wearer = source?.Wearer ?? UUID.Zero;
            if (targetAvatar == UUID.Zero)
                return wearer == UUID.Zero ? Array.Empty<UUID>() : new[] { wearer };

            return wearer == UUID.Zero || wearer == targetAvatar ? new[] { targetAvatar } : new[] { targetAvatar, wearer };
        }

        /// <summary>Says the waiting lines if the region may say its log again (a quarter of a second after it last did) or it is told to.</summary>
        private void SayLog(Scene scene, long now, bool force)
        {
            if (m_logLines.Count == 0)
                return;

            if (!force && m_logSaidBefore && now - m_lastLogSaid < DamageRules.CombatLogIntervalMilliseconds)
                return;

            List<LogLine> lines = new List<LogLine>(m_logLines);
            m_logLines.Clear();

            WorldCommModule comm = scene.RequestModuleInterface<IWorldComm>() as WorldCommModule;
            if (comm == null)
                return;

            List<(ISceneEntity Host, ListenerInfo Info)> listeners = comm.CombatListeners();
            if (listeners.Count == 0)
                return;

            m_lastLogSaid = now;
            m_logSaidBefore = true;

            // A host's point of view is read once for all its listens, and each line is asked of it once.
            Dictionary<UUID, List<string>> seen = new Dictionary<UUID, List<string>>();
            foreach ((ISceneEntity host, ListenerInfo info) in listeners)
            {
                if (!seen.TryGetValue(host.UUID, out List<string> visible))
                {
                    ScriptPrivacy.Viewpoint viewpoint = ScriptPrivacy.From(host);
                    visible = new List<string>(lines.Count);
                    foreach (LogLine line in lines)
                    {
                        if (MaySeeAll(scene, viewpoint, line.Avatars))
                            visible.Add(line.Json);
                    }
                    seen[host.UUID] = visible;
                }

                if (visible.Count == 0)
                    continue;

                foreach (string message in CombatLogJson.Pack(visible))
                    comm.DeliverCombatLog(info, message);
            }
        }

        private static bool MaySeeAll(Scene scene, ScriptPrivacy.Viewpoint viewpoint, UUID[] avatars)
        {
            foreach (UUID id in avatars)
            {
                ScenePresence presence = scene.GetScenePresence(id);
                if (presence == null || !viewpoint.Sees(presence))
                    return false;
            }
            return true;
        }
    }
}
