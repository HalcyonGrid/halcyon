using System;
using System.Collections.Generic;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>When visibility changes (ADR 0049 point 4): the sweep that shows and hides avatars as their privacy zones change.</summary>
    public partial class Scene
    {
        private readonly object m_privacyLock = new object();
        private int m_privacyDirty;
        private int m_soundsDirty;

        /// <summary>
        /// Applies every change of a privacy zone since the last sweep (ADR 0049 point 4). Called by a presence whose record changed (its frame, or before it sends its position) and by the land hook.
        /// <para>
        /// For each pair of an observer (a presence with a viewer: a root, or a child agent) and a root avatar, visibility is whether their zones are equal, the same on both sides. Where it was visible and is not, the
        /// observer's view is told to hide the avatar (one kill with the avatar's and its attachments' ids, and the view forgets them); where it was not and is, the view shows the avatar again, whole. A pair that changed
        /// is changed once: all the zones of a land change are looked at before the sweep, and the sweep compares what each pair was with what it is now, so two avatars on one side of a changing edge never flicker.
        /// A root whose record changed in content is also told to its neighbours at once (the <c>parcel_privacy</c> map of its child agent update).
        /// </para>
        /// <para>
        /// A presence that crossed the border, teleported or came back is <b>settled</b> (<see cref="ScenePresence.SettlePrivacy"/>): what it was is no guide to what is drawn, so each of its pairs is compared with what the
        /// viewer was really sent (<see cref="ISceneView.HasDrawn"/>). An avatar that left is compared too while a viewer still has it from this region, by the zone its new region reports: the viewers of a pair that is
        /// hidden now are sent its kill here, because the region entered never shows it to them and so never takes it over. A pair that may see each other is sent nothing.
        /// </para>
        /// <para>
        /// The sweep never blocks a caller: a thread that cannot take the privacy lock at once (another thread is sweeping, or this one is already inside the sweep, being asked by something the sweep sent) only marks
        /// the work to do, and the thread that holds the lock runs another round before it leaves. So a caller that holds a lock of its own (the sending of a terse update runs inside the presence's position lock)
        /// can never take part in a cycle of locks.
        /// </para>
        /// </summary>
        internal void ApplyPrivacyChanges()
        {
            Volatile.Write(ref m_privacyDirty, 1);
            while (Volatile.Read(ref m_privacyDirty) == 1)
            {
                if (Monitor.IsEntered(m_privacyLock) || !Monitor.TryEnter(m_privacyLock))
                    return;   // the holder of the lock sees the mark and sweeps again before it leaves

                try
                {
                    while (Interlocked.Exchange(ref m_privacyDirty, 0) == 1)
                        SweepPrivacy();
                }
                finally
                {
                    Monitor.Exit(m_privacyLock);
                }
            }
        }

        /// <summary>
        /// The land changed (a parcel's options, a join, a subdivision, a sale, an abandon or a reclaim, the land loaded): every root's zone is looked at again, and the changes are applied together
        /// (ADR 0049 point 1, "for every root in the region, when the land changes"). The terrain is not here: a terrain edit moves the line, which each presence finds at its next frame.
        /// </summary>
        internal void ReconcilePrivacy()
        {
            if (m_sceneGraph == null)
                return;

            foreach (ScenePresence avatar in GetAvatars())
            {
                if (!avatar.IsDeleted)
                    avatar.RefreshPrivacyQuietly();
            }
            ApplyPrivacyChanges();
        }

        private static bool MayObserve(ScenePresence presence)
        {
            return MayBeHiddenFrom(presence) && (presence.IsChildAgent || presence.IsFullyInRegion);   // a root that is not yet fully in the region is shown the scene by its arrival
        }

        /// <summary>Whether the presence has a viewer that can be sent a kill: a held avatar's client is the region's stand-in, which is sent nothing (ADR 0048), and one in transit is settled when the transit ends.</summary>
        private static bool MayBeHiddenFrom(ScenePresence presence)
        {
            return !(presence.IsBot || presence.IsHeld || presence.IsDeleted || presence.Closed || presence.IsInTransit || presence.ControllingClient == null);
        }

        private static bool MaySubject(ScenePresence presence)
        {
            return !(presence.IsChildAgent || presence.IsDeleted || presence.IsInTransit);
        }

        private void SweepPrivacy()
        {
            List<ScenePresence> all = GetScenePresences();
            int count = all.Count;
            bool[] changed = new bool[count];
            UUID[] was = new UUID[count];
            UUID[] now = new UUID[count];
            bool any = false;
            PrivacySettling[] settling = new PrivacySettling[count];
            List<ScenePresence> toldToNeighbours = null;

            for (int i = 0; i < count; i++)
            {
                changed[i] = all[i].TakePrivacyChange(out PrivacyRecord before, out PrivacyRecord after);
                settling[i] = all[i].TakePrivacySettling(after, out bool tellNeighbours);
                any |= changed[i] || settling[i] != PrivacySettling.None;
                if ((changed[i] || tellNeighbours) && !all[i].IsChildAgent && !all[i].IsBot)
                    (toldToNeighbours ??= new List<ScenePresence>()).Add(all[i]);
                was[i] = before?.Zone ?? UUID.Zero;
                now[i] = after?.Zone ?? UUID.Zero;
            }

            bool soundsDirty = Interlocked.Exchange(ref m_soundsDirty, 0) == 1;
            if (!any && !soundsDirty)
                return;

            for (int o = 0; o < count; o++)
            {
                ScenePresence observer = all[o];
                bool hiding = MayBeHiddenFrom(observer);
                bool observing = MayObserve(observer);
                for (int s = 0; s < count && hiding; s++)
                {
                    PrivacySettling settled = settling[o] > settling[s] ? settling[o] : settling[s];
                    if (s == o || !(changed[o] || changed[s] || settled != PrivacySettling.None))
                        continue;

                    try
                    {
                        bool drawn = observer.SceneView.HasDrawn(all[s], out bool drawnAsItIs);
                        bool isHere = MaySubject(all[s]);
                        if (!isHere && !(drawn && all[s].IsChildAgent && !all[s].IsInTransit))
                            continue;   // not here, nor left behind in this viewer

                        bool before = was[o] == was[s] && (changed[o] || changed[s]) && isHere && observing;
                        bool after = now[o] == now[s];
                        if (!after)
                        {
                            if (before || drawn)
                                observer.SceneView.HideAvatar(all[s]);
                        }
                        else if (isHere && observing && ((was[o] != was[s]) || (settled == PrivacySettling.Whole && !drawnAsItIs)))
                            observer.SceneView.ShowAfterPrivacyChange(all[s]);
                    }
                    catch (Exception e)
                    {
                        m_log.WarnFormat("[SCENE]: a change of privacy zone could not be applied between {0} and {1}: {2}", observer.UUID, all[s].UUID, e.Message);
                    }
                }
            }

            // who hears whom may have changed with a zone, a parcel, its options or its group, or with a membership: the looping sounds are told again where it did (ADR 0049 point 7)
            try
            {
                ReconcileSounds(all);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[SCENE]: the looping sounds of attachments could not be reconciled with who hears whom: {0}", e.Message);
            }

            if (toldToNeighbours != null)
            {
                foreach (ScenePresence root in toldToNeighbours)
                {
                    try
                    {
                        root.SendChildAgentUpdate();   // the neighbours' child agents of this viewer hold its zone (ADR 0049 point 6)
                    }
                    catch (Exception e)
                    {
                        m_log.WarnFormat("[SCENE]: the neighbours of {0} could not be told its privacy zone: {1}", root.UUID, e.Message);
                    }
                }
            }
        }

        /// <summary>
        /// A membership of a group changed, so who hears whom may have (ADR 0049 point 7: a speaker is heard on a parcel that allows its group's members only while it is one of them). The groups module calls it
        /// after it has refreshed the viewers' lists; the scene finds the pairs whose hearing changed and tells them again, with the sweep and without blocking the caller.
        /// </summary>
        internal void ReconcileAvatarSounds()
        {
            Volatile.Write(ref m_soundsDirty, 1);
            ApplyPrivacyChanges();
        }

        private static bool HasLoopingSound(SceneObjectGroup attachment)
        {
            foreach (SceneObjectPart part in attachment.GetParts())
            {
                if (part.Sound != UUID.Zero)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// For each wearer with an attachment that has a looping sound and each viewer that may see the wearer: when what the viewer may hear of the wearer differs from what it was last sent (the viewer's note,
        /// <see cref="ScenePresence.SoundWithheldOf"/>), the wearer's attachments with a loop that the viewer has are sent again, which decides the sound afresh. A viewer that may not see the wearer is sent the
        /// attachments, with the sound decided, when it may (the show of point 4); an attachment the viewer was never sent is sent with its sound decided when it is. Nothing is sent when nothing about hearing changed.
        /// </summary>
        private void ReconcileSounds(List<ScenePresence> all)
        {
            foreach (ScenePresence wearer in all)
            {
                if (!MaySubject(wearer))
                    continue;

                List<SceneObjectGroup> loops = null;
                foreach (SceneObjectGroup attachment in wearer.GetAttachments())
                {
                    if (attachment != null && !attachment.IsDeleted && HasLoopingSound(attachment))
                        (loops ??= new List<SceneObjectGroup>()).Add(attachment);
                }
                if (loops == null)
                    continue;

                AvatarSound rule = ParcelPrivacy.SoundOf(this, wearer);
                foreach (ScenePresence listener in all)
                {
                    if (!MayObserve(listener) || !ParcelPrivacy.MaySee(listener, wearer))
                        continue;

                    bool withhold = !rule.MayHear(listener);
                    if (withhold == listener.SoundWithheldOf(wearer.UUID))
                        continue;

                    foreach (SceneObjectGroup attachment in loops)
                    {
                        bool own = ReferenceEquals(listener, wearer);
                        if (attachment.IsAttachedHUD && !own)
                            continue;   // a HUD is its wearer's alone
                        if (!own && !listener.SceneView.HasSentPart(attachment.RootPart.LocalId))
                            continue;   // never sent to this viewer: it is sent with the sound decided

                        try
                        {
                            listener.SceneView.SendGroupUpdate(attachment, PrimUpdateFlags.ForcedFullUpdate);
                        }
                        catch (Exception e)
                        {
                            m_log.WarnFormat("[SCENE]: a looping sound could not be told again to {0}: {1}", listener.UUID, e.Message);
                        }
                    }
                }
            }

            foreach (ScenePresence listener in all)
                listener.ForgetSoundWithheldOfWearersThatLeft();
        }
    }
}
