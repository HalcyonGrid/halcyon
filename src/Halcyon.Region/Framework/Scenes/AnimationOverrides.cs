// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The animation overrides of one avatar (llSetAnimationOverride, handoff brief 123 item B9): for each of Second Life's 22 animation states, the animation a script chose to play in place of the default one. They
    /// belong to the avatar and not to the script or the object that set them: any script holding the permission reads, replaces or resets them, and they outlast the object, the script and the permission (the wiki:
    /// they end with a reset or when the avatar leaves the grid), and cross regions with the avatar (<see cref="AgentData.AnimationOverrides"/>).
    /// </summary>
    public sealed class AnimationOverrides
    {
        /// <summary>The name that resets every state.</summary>
        public const string All = "ALL";

        /// <summary>Second Life's 22 states, as the wiki spells them, and the name of the built-in animation each plays by default (what llGetAnimationOverride answers for a state with no override).</summary>
        private static readonly (string State, string Default)[] Table =
        {
            ("Crouching", "crouch"), ("CrouchWalking", "crouchwalk"), ("Falling Down", "falldown"), ("Flying", "fly"), ("FlyingSlow", "flyslow"), ("Hovering", "hover"),
            ("Hovering Down", "hover_down"), ("Hovering Up", "hover_up"), ("Jumping", "jump"), ("Landing", "land"), ("PreJumping", "prejump"), ("Running", "run"), ("Sitting", "sit"),
            ("Sitting on Ground", "sit_ground_constrained"), ("Standing", "stand"), ("Standing Up", "standup"), ("Striding", "stride"), ("Soft Landing", "soft_land"),
            ("Taking Off", "hover_up"), ("Turning Left", "turnleft"), ("Turning Right", "turnright"), ("Walking", "walk"),
        };

        /// <summary>A state by what a script may type: the spelling folded to lower case without spaces ("sittingonground", "hovering up" and "HoveringUp" are one), forgiving where Second Life's spelling is exact.</summary>
        private static readonly Dictionary<string, string> StatesByKey = Table.ToDictionary(t => Fold(t.State), t => t.State);

        private static readonly Dictionary<string, string> DefaultsByState = Table.ToDictionary(t => t.State, t => t.Default);

        /// <summary>
        /// The state each movement animation of the presence belongs to. "TAKEOFF" is the presence's name for Taking Off, whose built-in animation is hover_up (<see cref="BuiltInOf"/>); "STRIDE", "TURNLEFT" and
        /// "TURNRIGHT" are built-in animations of their own.
        /// </summary>
        private static readonly Dictionary<string, string> StatesByMovement = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["CROUCH"] = "Crouching", ["CROUCHWALK"] = "CrouchWalking", ["FALLDOWN"] = "Falling Down", ["FLY"] = "Flying", ["FLYSLOW"] = "FlyingSlow", ["HOVER"] = "Hovering",
            ["HOVER_DOWN"] = "Hovering Down", ["HOVER_UP"] = "Hovering Up", ["JUMP"] = "Jumping", ["LAND"] = "Landing", ["PREJUMP"] = "PreJumping", ["RUN"] = "Running",
            ["SIT"] = "Sitting", ["SIT_FEMALE"] = "Sitting", ["SIT_GENERIC"] = "Sitting", ["SIT_GROUND"] = "Sitting on Ground", ["SIT_GROUND_CONSTRAINED"] = "Sitting on Ground",
            ["STAND"] = "Standing", ["STAND_1"] = "Standing", ["STAND_2"] = "Standing", ["STAND_3"] = "Standing", ["STAND_4"] = "Standing", ["STANDUP"] = "Standing Up",
            ["SOFT_LAND"] = "Soft Landing", ["STRIDE"] = "Striding", ["TURNLEFT"] = "Turning Left", ["TURNRIGHT"] = "Turning Right", ["WALK"] = "Walking", ["FEMALE_WALK"] = "Walking", ["TAKEOFF"] = "Taking Off",
        };

        private readonly Dictionary<string, AnimationOverrideEntry> m_entries = new Dictionary<string, AnimationOverrideEntry>();

        private static string Fold(string text)
        {
            return new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();
        }

        /// <summary>Whether <paramref name="text"/> names one of the 22 states (any case, with or without spaces, surrounding space ignored); <paramref name="state"/> is then Second Life's spelling.</summary>
        public static bool TryParseState(string text, out string state)
        {
            state = null;
            return text != null && StatesByKey.TryGetValue(Fold(text), out state);
        }

        /// <summary>Whether <paramref name="text"/> is the name that resets every state ("ALL", any case, surrounding space ignored).</summary>
        public static bool IsAll(string text)
        {
            return text != null && string.Equals(text.Trim(), All, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The name of the animation a state plays by default, as the wiki's table gives it.</summary>
        public static string DefaultName(string state)
        {
            return DefaultsByState[state];
        }

        /// <summary>The state a movement animation of the presence ("WALK", "SIT_GROUND_CONSTRAINED") belongs to, or null for an animation that is no state's (a custom sit animation).</summary>
        public static string StateOfMovement(string movementAnimation)
        {
            return movementAnimation != null && StatesByMovement.TryGetValue(movementAnimation, out string state) ? state : null;
        }

        /// <summary>The name of the built-in animation a movement animation of the presence plays: its own, except Taking Off ("TAKEOFF"), which plays Hovering Up's.</summary>
        public static string BuiltInOf(string movementAnimation)
        {
            return movementAnimation == "TAKEOFF" ? "HOVER_UP" : movementAnimation;
        }

        /// <summary>The override of a state (<paramref name="state"/> in Second Life's spelling), or null.</summary>
        public AnimationOverrideEntry Get(string state)
        {
            lock (m_entries)
                return m_entries.TryGetValue(state, out AnimationOverrideEntry entry) ? entry : null;
        }

        public void Set(AnimationOverrideEntry entry)
        {
            lock (m_entries)
                m_entries[entry.State] = entry;
        }

        /// <summary>Takes the override of a state away; true when there was one.</summary>
        public bool Remove(string state)
        {
            lock (m_entries)
                return m_entries.Remove(state);
        }

        /// <summary>Takes away every override set by one of <paramref name="objectIds"/> (a revoked permission, "Stop Animating Me"); true when there was one.</summary>
        public bool RemoveSetBy(ICollection<LibreMetaverse.UUID> objectIds)
        {
            lock (m_entries)
            {
                string[] states = m_entries.Values.Where(e => objectIds.Contains(e.ObjectID)).Select(e => e.State).ToArray();
                foreach (string state in states)
                    m_entries.Remove(state);
                return states.Length > 0;
            }
        }

        /// <summary>Takes every override away; true when there was one.</summary>
        public bool Clear()
        {
            lock (m_entries)
            {
                bool any = m_entries.Count > 0;
                m_entries.Clear();
                return any;
            }
        }

        /// <summary>The overrides, for the update that carries the avatar to another region; null when there are none (the message then has no field).</summary>
        public AnimationOverrideEntry[] ToArray()
        {
            lock (m_entries)
                return m_entries.Count == 0 ? null : m_entries.Values.Select(e => new AnimationOverrideEntry { State = e.State, AnimID = e.AnimID, Name = e.Name, ObjectID = e.ObjectID }).ToArray();
        }

        /// <summary>
        /// Takes the overrides an update carried in place of the ones held. An entry that names no state, or no animation, is left out (a region's word is checked as far as it can be); null is none.
        /// </summary>
        public void Restore(AnimationOverrideEntry[] entries)
        {
            lock (m_entries)
            {
                m_entries.Clear();
                if (entries == null)
                    return;
                foreach (AnimationOverrideEntry entry in entries)
                {
                    if (entry != null && TryParseState(entry.State, out string state) && entry.AnimID != LibreMetaverse.UUID.Zero)
                        m_entries[state] = new AnimationOverrideEntry { State = state, AnimID = entry.AnimID, Name = entry.Name ?? string.Empty, ObjectID = entry.ObjectID };
                }
            }
        }
    }
}
