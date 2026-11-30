// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using LSL_List = Halcyon.Phlox.Types.LSLList;
using LSL_Vector = LibreMetaverse.Vector3;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The link sound functions of handoff brief 105 batch S1-1 (docs/lsl-coverage.md): <c>llLinkPlaySound</c>, <c>llLinkStopSound</c>, <c>llLinkSetSoundQueueing</c>,
    /// <c>llLinkSetSoundRadius</c> and <c>llLinkAdjustSoundVolume</c> (each of the one-prim sound functions aimed at a link number or a <c>LINK_*</c> constant), the sound master and slaves
    /// (<c>llLoopSoundMaster</c>, <c>llLoopSoundSlave</c>, <c>llPlaySoundSlave</c>) and <c>llTriggerSoundLimited</c>, and the <c>PRIM_COLLISION_SOUND</c> rule. They go through the
    /// prim's own sound methods, so the one-prim and the link functions cannot disagree.
    /// <para>
    /// A sound is named the way llPlaySound names it, with two differences the wiki documents for these functions: only an item that is a sound counts, and a name that is neither such an item
    /// nor a key is an error shouted once on the debug channel (the call then does nothing). A link number that is no prim does nothing, quietly. The volume is held to 0 to 1, and one that is not a number or is infinite is 0 (the wiki
    /// does not say; llPlaySound's existing behaviour for the range, <see cref="SoundLimits"/> for the rest).
    /// </para>
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>
        /// The sound a script named, from the script's own prim (not the target's): an inventory sound by name first (so an item named like a key does not hide behind the key), then a key.
        /// An empty name or one that is neither shouts <paramref name="function"/>'s error on the debug channel and answers false.
        /// </summary>
        private bool TryFindSound(string sound, string function, out UUID soundId)
        {
            soundId = InventoryKey(sound, (int)AssetType.Sound);
            if (soundId != UUID.Zero || (sound.Length > 0 && UUID.TryParse(sound, out soundId) && soundId != UUID.Zero))
                return true;

            soundId = UUID.Zero;
            ScriptShoutError(function + ": the sound is not a sound in this prim's inventory and not a key");   // a fixed phrase: the script's string is not echoed
            return false;
        }

        /// <summary>The prims a link number names (a seated avatar is no prim and has no sound).</summary>
        private List<SceneObjectPart> SoundTargets(int link)
        {
            List<SceneObjectPart> parts = new List<SceneObjectPart>();
            foreach (object o in GetLinkParts(link, false))
            {
                if (o is SceneObjectPart part)
                    parts.Add(part);
            }
            return parts;
        }

        private static void SetSoundQueueing(SceneObjectPart part, int queue)
        {
            if (queue == 0)
                part.SoundOptions &= (byte)~SoundFlags.Queue;
            else
                part.SoundOptions |= (byte)SoundFlags.Queue;
            part.ParentGroup.HasGroupChanged = true;
            part.ScheduleFullUpdate(PrimUpdateFlags.Sound);
        }

        private static void SetSoundRadius(SceneObjectPart part, float radius)
        {
            part.SoundRadius = SoundLimits.Radius(radius);
            part.ScheduleFullUpdate(PrimUpdateFlags.Sound);
        }

        // The LSL flags of llLinkPlaySound are not the flags a viewer is sent: SOUND_LOOP loops, and SOUND_SYNC makes the sound a slave of the nearest master (a master is declared only by llLoopSoundMaster).
        private static SoundFlags ViewerFlags(int lslFlags)
        {
            SoundFlags flags = SoundFlags.None;
            if ((lslFlags & ScriptBaseClass.SOUND_LOOP) != 0)
                flags |= SoundFlags.Loop;
            if ((lslFlags & ScriptBaseClass.SOUND_SYNC) != 0)
                flags |= SoundFlags.SyncSlave;
            return flags;
        }

        public void llLinkPlaySound(int link, string sound, float volume, int flags)
        {
            if (!TryFindSound(sound, "llLinkPlaySound", out UUID soundId))
                return;

            foreach (SceneObjectPart part in SoundTargets(link))
            {
                if ((flags & ScriptBaseClass.SOUND_TRIGGER) != 0)
                    part.SendSound(soundId, volume, (byte)SoundFlags.None, true);   // triggered: it overrides every other flag
                else
                    part.UpdateSound(soundId, volume, ViewerFlags(flags));
            }
        }

        public void llLinkStopSound(int link)
        {
            foreach (SceneObjectPart part in SoundTargets(link))
                part.UpdateSound(UUID.Zero, 0.0f, SoundFlags.Stop);
        }

        public void llLinkSetSoundQueueing(int link, int queue)
        {
            foreach (SceneObjectPart part in SoundTargets(link))
                SetSoundQueueing(part, queue);
        }

        public void llLinkSetSoundRadius(int link, float radius)
        {
            foreach (SceneObjectPart part in SoundTargets(link))
                SetSoundRadius(part, radius);
        }

        public void llLinkAdjustSoundVolume(int link, float volume)
        {
            foreach (SceneObjectPart part in SoundTargets(link))
                part.AdjustSoundGain(volume);
            ScriptSleep(100);
        }

        public void llLoopSoundMaster(string sound, float volume)
        {
            if (TryFindSound(sound, "llLoopSoundMaster", out UUID soundId))
                m_host.UpdateSound(soundId, volume, SoundFlags.Loop | SoundFlags.SyncMaster);
        }

        public void llLoopSoundSlave(string sound, float volume)
        {
            if (TryFindSound(sound, "llLoopSoundSlave", out UUID soundId))
                m_host.UpdateSound(soundId, volume, SoundFlags.Loop | SoundFlags.SyncSlave);
        }

        public void llPlaySoundSlave(string sound, float volume)
        {
            if (TryFindSound(sound, "llPlaySoundSlave", out UUID soundId))
                m_host.UpdateSound(soundId, volume, SoundFlags.SyncSlave);
        }

        public void llTriggerSoundLimited(string sound, float volume, LSL_Vector top_north_east, LSL_Vector bottom_south_west)
        {
            if (TryFindSound(sound, "llTriggerSoundLimited", out UUID soundId))
                m_host.SendSoundLimited(soundId, volume, top_north_east, bottom_south_west);
        }

        // ---- PRIM_COLLISION_SOUND

        /// <summary>
        /// <c>[ PRIM_COLLISION_SOUND, string sound, float volume ]</c> for each linked prim: the sound and volume <c>llCollisionSound</c> sets (an empty sound turns the collision sound off).
        /// A name that is neither an inventory sound nor a key is an error and changes nothing.
        /// </summary>
        private void SetCollisionSoundRule(IReadOnlyCollection<object> links, string sound, float volume)
        {
            UUID soundId = UUID.Zero;
            if (sound.Length > 0 && !TryFindSound(sound, "PRIM_COLLISION_SOUND", out soundId))
                return;
            volume = SoundLimits.Volume(volume);

            foreach (object o in links)
            {
                if (o is SceneObjectPart part)
                {
                    part.CollisionSound = soundId;
                    part.CollisionSoundVolume = volume;
                    part.ParentGroup.HasGroupChanged = true;
                }
            }
        }

        private static void AddCollisionSoundRule(SceneObjectPart part, List<object> res)
        {
            res.Add(new Halcyon.Phlox.Types.LSLKeyValue(part.CollisionSound));
            res.Add(part.CollisionSoundVolume);
        }
    }
}
