// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using LSL_List = Halcyon.Phlox.Types.LSLList;
using LSL_Rotation = LibreMetaverse.Quaternion;
using LSL_Vector = LibreMetaverse.Vector3;

namespace Halcyon.Scripting
{
    /// <summary>
    /// <c>llRezObjectWithParams</c>, <c>llGetStartString</c>, <c>llDerezObject</c> and <c>llDetectedRezzer</c> (handoff brief 105 batch S1-4, docs/lsl-coverage.md; SECURITY: they change what other
    /// residents own and see). The rez is the rez of <c>llRezObject</c> and <c>llRezAtRoot</c>, not a second one: it calls <see cref="iwRezAt"/>, so the distance rule, the parcel's rez rights, the
    /// object and prim counts, the no-copy rule, the item's next-owner permissions, the grey goo fence and the 0.1 s delay are those. What it adds is read from a list that is checked whole first
    /// (<see cref="RezParamSet"/>), and applied only after the scene accepted the object (<see cref="RezExtras.AfterAdd"/>), so no parameter can pass a check. The derez follows the wiki's rule
    /// exactly and refuses everything else, without telling why.
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>The most force a rez applies as a constant force, in newtons: far above any real use, so a script cannot hand the physics engine a number that breaks it. Not the wiki's (it states no limit).</summary>
        internal const float MaxRezForce = 100000f;

        /// <summary>The most an object is spun at (rad/s): the physics engine's own bound.</summary>
        internal const float MaxRezSpin = 100f;

        // ---------------------------------------------------------------- llRezObjectWithParams

        public void llRezObjectWithParams(string inventory, LSL_List options)
        {
            string ret = string.Empty;   // a failed rez answers the empty key, as the wiki says
            int sleepTime = 0;

            try
            {
                if (!RezParamSet.TryParse(options, out RezParamSet set, out string problem))
                    ScriptShoutError(problem);
                else
                    ret = RezWithParams(inventory, set, out sleepTime);
            }
            finally
            {
                m_ScriptEngine.SysReturn(m_itemID, ret, sleepTime);
            }
        }

        private string RezWithParams(string inventory, RezParamSet set, out int sleepTime)
        {
            LSL_Vector hostPos = llGetPos();
            LSL_Rotation hostRot = llGetRot();

            // where, how it faces and how fast it starts: relative values are the rezzing prim's frame; what the arithmetic cannot answer (a rezzer with no usable rotation) is refused
            LSL_Vector pos = !set.HasPos ? hostPos : set.PosRelative ? hostPos + set.Pos * hostRot : set.Pos;
            LSL_Rotation rot = !set.HasRot ? LSL_Rotation.Identity : set.RotRelative ? set.Rot * hostRot : set.Rot;
            LSL_Vector vel = LSL_Vector.Zero;
            if (set.HasVel)
            {
                vel = set.VelLocal ? set.Vel * hostRot : set.Vel;
                if (set.VelInherit)
                    vel += m_host.ParentGroup.RootPart.Velocity;
            }

            if (!IsFinite(pos) || !IsFinite(vel) || float.IsNaN(rot.X + rot.Y + rot.Z + rot.W))
            {
                ScriptShoutError(RezParamSet.RefusedText);
                sleepTime = 0;
                return string.Empty;
            }

            RezExtras extras = new RezExtras
            {
                StartString = set.StartString,
                AfterAdd = group => FinishRez(group, set, hostRot),
            };

            string result = iwRezAt(inventory, set.PosAtRoot, pos, RezLimits.BoundVelocity(vel), rot, set.StartParam, out sleepTime, extras);
            return result == UUID.Zero.ToString() ? string.Empty : result;
        }

        /// <summary>
        /// What the options set on an object the scene accepted, before its scripts run: the flags that change what it is (temporary, physical, phantom, grab), its start velocity once it is physical,
        /// the constant force, the spin, the locked axes and the two sounds. Every value was checked by the parser; the bounds that need the scene are applied here.
        /// </summary>
        private void FinishRez(SceneObjectGroup group, RezParamSet set, LSL_Rotation hostRot)
        {
            SceneObjectPart root = group.RootPart;
            if (root == null)
                return;

            // the flags: the three of the object's physics state in one change, so that it is made physical already moving; DIE_ON_COLLIDE, NO_COLLIDE_OWNER and NO_COLLIDE_FAMILY are kept on the root prim and
            // act on collisions (ADR scripting/0010 point 9); DIE_ON_NOENTRY is accepted and does nothing (it needs the parcel entry rules: docs/lsl-coverage.md)
            bool temporary = (set.Flags & ScriptBaseClass.REZ_FLAG_TEMP) != 0 || (root.Flags & PrimFlags.TemporaryOnRez) != 0;
            bool physical = (set.Flags & ScriptBaseClass.REZ_FLAG_PHYSICAL) != 0 || (root.Flags & PrimFlags.Physics) != 0;
            if (physical && (root.Flags & PrimFlags.Physics) == 0 && ExceedsPhysicalLimit(group))
                physical = false;   // llSetStatus(STATUS_PHYSICS) refuses an object with a part over the region's physical size limit, silently: so does this
            bool phantom = (set.Flags & ScriptBaseClass.REZ_FLAG_PHANTOM) != 0 || (root.Flags & PrimFlags.Phantom) != 0;
            if ((set.Flags & (ScriptBaseClass.REZ_FLAG_TEMP | ScriptBaseClass.REZ_FLAG_PHYSICAL | ScriptBaseClass.REZ_FLAG_PHANTOM)) != 0)
                group.UpdateFlags(physical, temporary, phantom, root.VolumeDetectActive, null);
            if ((set.Flags & ScriptBaseClass.REZ_FLAG_BLOCK_GRAB_OBJECT) != 0)
                root.SetBlockGrabObject(true);
            if ((set.Flags & ScriptBaseClass.REZ_FLAG_DIE_ON_COLLIDE) != 0)
                root.DieOnCollide = true;
            if ((set.Flags & ScriptBaseClass.REZ_FLAG_NO_COLLIDE_OWNER) != 0)
                root.NoCollideOwner = true;
            if ((set.Flags & ScriptBaseClass.REZ_FLAG_NO_COLLIDE_FAMILY) != 0)
                root.NoCollideFamily = true;

            if (set.HasVel)
            {
                LSL_Vector vel = set.VelLocal ? set.Vel * hostRot : set.Vel;
                if (set.VelInherit)
                    vel += m_host.ParentGroup.RootPart.Velocity;
                root.Velocity = RezLimits.BoundVelocity(vel);   // a physical object takes it now; any other keeps it as the rez gave it
            }

            if (set.HasAccel)
                root.SetForce(BoundForce(set.Accel), set.AccelLocal);

            if (set.HasOmega)
            {
                LSL_Vector axis = set.OmegaLocal ? set.OmegaAxis : set.OmegaAxis * Quaternion.Inverse(group.GroupRotation);
                // The object may be made physical, or not, after this moment (llSetStatus in a script of its own): llTargetOmega computes the speed one way for each state, so the smaller of the two bounds
                // holds whatever the physics state the caller reads now (the review of the derez batch: the earlier code bounded only the state it saw).
                float spin = BoundSpin(axis.Length(), set.OmegaSpin, set.OmegaGain, false);
                float whenPhysical = BoundSpin(axis.Length(), set.OmegaSpin, set.OmegaGain, true);
                if (Math.Abs(whenPhysical) < Math.Abs(spin))
                    spin = whenPhysical;
                PrimTargetOmega(root, axis, spin, set.OmegaGain);
            }

            if (set.HasLockAxes)
            {
                JoltPrim physics = root.PhysActor;
                if (physics != null)
                    physics.LockAngularMotion(new LSL_Vector(set.LockAxes.X != 0f ? 1f : 0f, set.LockAxes.Y != 0f ? 1f : 0f, set.LockAxes.Z != 0f ? 1f : 0f));
            }

            if (set.HasDamage || set.HasDamageType)
            {
                // every prim of the object: the template's own values stay for the one the options do not name, and the part cuts the amount to -100 to 100
                foreach (SceneObjectPart part in group.GetParts())
                {
                    if (set.HasDamage)
                        part.Damage = set.Damage;
                    if (set.HasDamageType)
                        part.DamageType = set.DamageType;
                }
            }

            if (set.HasSound && FindRezSound(set.Sound, out UUID sound))
                root.UpdateSound(sound, SoundLimits.Volume(set.SoundVolume), set.SoundLoop ? SoundFlags.Loop : SoundFlags.None);

            if (set.HasCollideSound && FindRezSound(set.CollideSound, out UUID collide))
            {
                root.CollisionSound = collide;
                root.CollisionSoundVolume = SoundLimits.Volume(set.CollideVolume);
            }
        }

        /// <summary>
        /// The spin <c>REZ_OMEGA</c> may pass to <c>llTargetOmega</c>: cut so that the speed the call computes never exceeds <see cref="MaxRezSpin"/> (the physics engine's own bound). The call computes
        /// |axis| * spin * gain for a physical object and |axis| * spin for any other, where the gain matters only when it is 0 (it stops the spin), so the bound is worked out for the case that is true.
        /// </summary>
        internal static float BoundSpin(float axisLength, float spin, float gain, bool physical)
        {
            double factor = physical ? Math.Abs((double)gain) : (gain == 0f ? 0.0 : 1.0);
            double speed = axisLength * Math.Abs((double)spin) * factor;
            if (speed <= MaxRezSpin)
                return spin;
            return (float)(spin * (MaxRezSpin / speed));
        }

        /// <summary>Whether a part of the object is larger than the region's physical size limit on any side (the test of <c>llSetStatus(STATUS_PHYSICS, TRUE)</c>).</summary>
        private bool ExceedsPhysicalLimit(SceneObjectGroup group)
        {
            foreach (SceneObjectPart part in group.GetParts())
            {
                if (part.Scale.X > World.m_maxPhys || part.Scale.Y > World.m_maxPhys || part.Scale.Z > World.m_maxPhys)
                    return true;
            }
            return false;
        }

        private static LSL_Vector BoundForce(LSL_Vector force)
        {
            float length = force.Length();
            return length > MaxRezForce ? force * (MaxRezForce / length) : force;
        }

        /// <summary>A sound a rez names: a sound in the rezzing prim's inventory by name first, then a key. One that is neither is one fixed phrase on the debug channel and the sound is left out (the object is still rezzed).</summary>
        private bool FindRezSound(string name, out UUID sound)
        {
            sound = InventoryKey(name, (int)AssetType.Sound);
            if (sound != UUID.Zero || (name.Length > 0 && UUID.TryParse(name, out sound) && sound != UUID.Zero))
                return true;
            sound = UUID.Zero;
            ScriptShoutError("llRezObjectWithParams: a sound of the options is not a sound in this prim's inventory and not a key; it was left out");
            return false;
        }

        // ---------------------------------------------------------------- llGetStartString and llDetectedRezzer

        public string llGetStartString()
        {
            SceneObjectGroup group = m_host.ParentGroup;
            // the string is held by the root prim: a script in any other prim of the object reads the empty string (the wiki)
            return group != null && group.RootPart == m_host ? group.StartString : string.Empty;
        }

        public string llDetectedRezzer(int number)
        {
            if (number < 0)
                return string.Empty;   // the wiki: no negative index
            Halcyon.Phlox.VM.DetectVariables detected = _thisScript.ScriptState.GetDetectVariables(number);
            if (detected == null)
                return string.Empty;
            return detected.Rezzer ?? UUID.Zero.ToString();
        }

        // ---------------------------------------------------------------- llDerezObject

        /// <summary>
        /// Takes an object this object rezzed out of the world (the wiki's rule, and nothing more): the target's root must have been rezzed by this very object (the rezzer the scene recorded), be owned by
        /// the owner of this script, not be an attachment and be copyable; <c>DEREZ_MAKE_TEMP</c> makes it temporary; <c>DEREZ_TO_INVENTORY</c> also needs this object not to be an attachment and to be
        /// modifiable, and the item the target was rezzed from to be still here (the target's state replaces it). Any other case, an unknown flag and a key that is no object answer FALSE and tell nothing
        /// of why, so a script cannot use the answer to learn about an object that is not its own.
        /// </summary>
        public int llDerezObject(string id, int flag)
        {
            if (flag != ScriptBaseClass.DEREZ_DIE && flag != ScriptBaseClass.DEREZ_MAKE_TEMP && flag != ScriptBaseClass.DEREZ_TO_INVENTORY)
                return 0;
            if (!UUID.TryParse(id, out UUID targetId) || targetId == UUID.Zero)
                return 0;

            Scene scene = m_host.ParentGroup?.Scene;
            if (scene == null || scene.IsBadUser(m_host.OwnerID))
                return 0;

            SceneObjectPart targetPart = scene.GetSceneObjectPart(targetId);
            SceneObjectGroup target = targetPart?.ParentGroup;
            SceneObjectGroup rezzer = m_host.ParentGroup;
            if (target == null || target == rezzer || target.IsDeleted || target.InTransit || target.IsBeingDerezzed || target.IsAttachment)
                return 0;

            // rezzed by this object: the key that was recorded when it was rezzed (never an avatar's, never an unrecorded zero), and the same owner (so never somebody else's object, whatever it holds)
            if (target.RezzerId == UUID.Zero || target.RezzerId != rezzer.UUID)
                return 0;
            if (target.OwnerID != m_host.OwnerID)
                return 0;

            if ((target.GetEffectivePermissions(true) & (uint)PermissionMask.Copy) == 0)
                return 0;

            switch (flag)
            {
                case ScriptBaseClass.DEREZ_DIE:
                    scene.DeleteSceneObject(target, false);
                    return 1;

                case ScriptBaseClass.DEREZ_MAKE_TEMP:
                    target.ScriptSetTemporaryStatus(true);   // the object is removed by the region's cleaner some time later
                    return 1;

                default:
                    if (rezzer.IsAttachment || (rezzer.GetEffectivePermissions(false) & (uint)PermissionMask.Modify) == 0)
                        return 0;
                    if (target.RezzedFromItemId == UUID.Zero)
                        return 0;
                    if (!scene.ReplaceTaskObjectItemWithRezzed(HolderOfTheItem(rezzer, target), target.RezzedFromItemId, target))
                        return 0;
                    ScriptSleep(100);   // an asset is written: a little delay the wiki does not state (listed for the check request)
                    return 1;
            }
        }

        /// <summary>The prim of the rezzing object that holds the item the target was rezzed from: this script's prim first, then any other prim of the object.</summary>
        private SceneObjectPart HolderOfTheItem(SceneObjectGroup rezzer, SceneObjectGroup target)
        {
            if (m_host.Inventory.GetInventoryItem(target.RezzedFromItemId) != null)
                return m_host;
            foreach (SceneObjectPart part in rezzer.GetParts())
            {
                if (part.Inventory.GetInventoryItem(target.RezzedFromItemId) != null)
                    return part;
            }
            return m_host;
        }
    }
}
