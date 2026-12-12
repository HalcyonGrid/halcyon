// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System.Collections.Generic;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LSL_List = Halcyon.Phlox.Types.LSLList;

namespace Halcyon.Scripting
{
    /// <summary>
    /// Damage and health as scripts see them (handoff brief 123 item B6, ADR scripting/0010). Stage 1 is the names and the prim's own values: <c>llGetHealth</c> reads, <c>llSetDamage</c> (in LSLSystemAPI.cs)
    /// sets what a prim does, and <c>llDamage</c>, <c>llAdjustDamage</c> and <c>llDetectedDamage</c> exist and do nothing yet (nothing is damaged until a later stage).
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>
        /// The health of an avatar (0 to 100, regenerating) or of an object's prim (the health the prim was given); 0.0 for a key that is neither here nor visible to the script's object, and for an
        /// avatar that is only a child agent in this region.
        /// </summary>
        public float llGetHealth(string id)
        {
            if (!UUID.TryParse(id, out UUID key) || key == UUID.Zero)
                return 0.0f;

            ScenePresence avatar = VisiblePresence(key);
            if (avatar != null)
                return avatar.IsChildAgent ? 0.0f : avatar.Health;

            SceneObjectPart part = VisiblePart(key);
            return part == null ? 0.0f : part.Health;
        }

        /// <summary>Sets the amount and the type of damage of every prim of <paramref name="links"/> (<c>PRIM_DAMAGE</c>); the prim cuts the amount to -100 to 100 and takes 0 for a number that is not finite.</summary>
        private static void SetDamageRule(IReadOnlyCollection<object> links, float damage, int damageType)
        {
            foreach (object o in links)
            {
                if (o is SceneObjectPart part)
                {
                    part.Damage = damage;
                    part.DamageType = damageType;
                }
            }
        }

        /// <summary>Sets the health of every prim of <paramref name="links"/> (<c>PRIM_HEALTH</c>); the prim takes 0 for a number that is not finite.</summary>
        private static void SetHealthRule(IReadOnlyCollection<object> links, float health)
        {
            foreach (object o in links)
            {
                if (o is SceneObjectPart part)
                    part.Health = health;
            }
        }

        /// <summary>True while the script runs an <c>on_damage</c> or a <c>final_damage</c> event.</summary>
        private PostedEvent RunningDamageEvent()
        {
            PostedEvent running = _thisScript?.ScriptState?.RunningEvent;
            return running != null && (running.EventType == SupportedEventList.Events.ON_DAMAGE || running.EventType == SupportedEventList.Events.FINAL_DAMAGE) ? running : null;
        }

        /// <summary>
        /// The damage of an event of the running <c>on_damage</c> or <c>final_damage</c> event, as <c>[amount, type, original amount]</c>; an empty list outside the two events and for a number outside the event. In <c>on_damage</c> it
        /// reads the region's open batch, so a change another script made already shows; in <c>final_damage</c>, and in an event that was carried to another region with its script (it has no batch there), it reads the record the event holds.
        /// </summary>
        public LSL_List llDetectedDamage(int number)
        {
            PostedEvent running = RunningDamageEvent();
            if (running == null || number < 0)
                return new LSL_List(new object[0]);

            if (running.Context is IDamageBatch batch)
            {
                DamageDetail detail = batch.Read(number);
                return detail == null ? new LSL_List(new object[0]) : new LSL_List(new object[] { detail.Amount, detail.DamageType, detail.Original });
            }

            DetectVariables[] vars = running.DetectVars;
            if (vars == null || number >= vars.Length || vars[number] == null)
                return new LSL_List(new object[0]);

            return new LSL_List(new object[] { vars[number].DamageAmount, vars[number].DamageType, vars[number].DamageOriginal });
        }

        /// <summary>
        /// Changes the amount of one event of the running <c>on_damage</c> event; the last script to change it decides, within the region's bounds. Outside <c>on_damage</c> (also in <c>final_damage</c>, where the amount is final) it says so
        /// on the debug channel. A number outside the event and an amount that is not finite are ignored without a word, and so is a call in an <c>on_damage</c> event carried to another region (its batch is that region's).
        /// </summary>
        public void llAdjustDamage(int number, float new_damage)
        {
            PostedEvent running = _thisScript?.ScriptState?.RunningEvent;
            if (running == null || running.EventType != SupportedEventList.Events.ON_DAMAGE)
            {
                ScriptShoutError("llAdjustDamage: it works in an on_damage event only");
                return;
            }

            if (!(running.Context is IDamageBatch batch) || float.IsNaN(new_damage) || float.IsInfinity(new_damage))
                return;

            batch.Adjust(number, new_damage, m_host.UUID, llGetScriptName() ?? string.Empty);
        }

        /// <summary>
        /// Damages an avatar or an object (ADR scripting/0010 point 8): the call goes through the region's gates and throttle (<see cref="DamageModule.PostScriptDamage"/>) and is applied on the region's next frame. What the script
        /// may not see (an avatar hidden from it, a key that is nobody's) is not there: nothing happens and nothing is said. The call tells only that it is throttled, on the debug channel.
        /// </summary>
        public void llDamage(string target, float damage, int damage_type)
        {
            DamageModule module = World?.Damage;
            if (module == null || !UUID.TryParse(target, out UUID key) || key == UUID.Zero)
                return;

            ScenePresence avatar = VisiblePresence(key);
            SceneObjectPart part = avatar == null ? VisiblePart(key) : null;
            if (avatar == null && part == null)
                return;

            if (module.PostScriptDamage(m_host, avatar, part, damage, damage_type) == ScriptDamageOutcome.ThrottledWarn)
                ScriptShoutError("llDamage: too many calls at this target: the damage is dropped (at most 20 at once, then 10 a second, for each object and each target)");
        }
    }
}
