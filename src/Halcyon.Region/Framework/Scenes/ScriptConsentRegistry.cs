// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using log4net;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The consents the region asked a resident in a script dialog and has no answer to yet (ADR scripting/0006, brief 123 item B3, SECURITY). A target viewer cannot show a permission it does not know, so the
    /// region asks in the one thing every viewer shows, a script dialog, on a channel it draws at random, and reads the viewer's reply itself: <c>LLClientView</c> hands every <c>ScriptDialogReply</c> to
    /// <see cref="TryHandleReply"/> before it becomes chat. A match is consumed and no script ever hears it; chat typed on the channel is chat and never reaches here.
    /// <para>
    /// There is at most one pending consent for a script (its item): the next request of the same script replaces it. A reply on a channel the registry drew is always the region's: it answers the consent when the
    /// avatar, the object and the channel all match, and is dropped when they do not (another avatar, another object, a request that was replaced or cancelled), so that no reply to one of these dialogs is ever
    /// read as chat. The channels of replaced and cancelled consents are remembered up to a bound; a reply on one forgotten long ago is ordinary chat on a channel nobody can guess, and grants nothing, since
    /// nothing is pending for it. The registry is in memory only: a region restart loses every pending consent.
    /// </para>
    /// </summary>
    public sealed class ScriptConsentRegistry
    {
        private static readonly ILog m_log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>How many channels of consents that are over are remembered, so that a late reply to one is dropped and not chat.</summary>
        internal const int MaxRetired = 1024;

        /// <summary>The most consents that wait for one avatar's answer: a script that asks again and again, or many scripts, cannot pile dialogs up on the owner; the oldest are dropped first.</summary>
        internal const int MaxPendingPerAgent = 16;

        private sealed class Pending
        {
            public UUID ItemId;
            public UUID ObjectId;
            public UUID AgentId;
            public int Channel;
            public long Sequence;
            public Func<bool> StillValid;
            public Action<string> Answered;
        }

        private readonly object m_lock = new object();
        private readonly Dictionary<UUID, Pending> m_byItem = new Dictionary<UUID, Pending>();
        private readonly Dictionary<int, Pending> m_byChannel = new Dictionary<int, Pending>();
        private readonly HashSet<int> m_retired = new HashSet<int>();
        private readonly Queue<int> m_retiredOrder = new Queue<int>();
        private long m_sequence;

        /// <summary>
        /// Starts a consent: the avatar is to be asked about this object on the channel that is returned, and <paramref name="answered"/> is told the label of the button the avatar pressed. It replaces the pending
        /// consent of the same script. <paramref name="stillValid"/> says whether the script and its object still exist; a consent that is not is dropped when the next one starts.
        /// </summary>
        public int Begin(UUID itemId, UUID objectId, UUID agentId, Func<bool> stillValid, Action<string> answered)
        {
            lock (m_lock)
            {
                SweepLocked();
                RetireLocked(itemId);

                int channel;
                do
                {
                    channel = -RandomNumberGenerator.GetInt32(1, int.MaxValue);   // -1 to -2147483646: never 0, and never the debug channel (0x7FFFFFFF)
                }
                while (m_byChannel.ContainsKey(channel) || m_retired.Contains(channel));

                // no more than a few wait on one avatar: the oldest go (the replaced one of this script has gone already)
                while (true)
                {
                    int count = 0;
                    Pending oldest = null;
                    foreach (Pending other in m_byItem.Values)
                    {
                        if (other.AgentId != agentId)
                            continue;
                        count++;
                        if (oldest == null || other.Sequence < oldest.Sequence)
                            oldest = other;
                    }
                    if (count < MaxPendingPerAgent)
                        break;
                    RetireLocked(oldest.ItemId);
                }

                Pending pending = new Pending { ItemId = itemId, ObjectId = objectId, AgentId = agentId, Channel = channel, StillValid = stillValid, Answered = answered, Sequence = ++m_sequence };
                m_byItem[itemId] = pending;
                m_byChannel[channel] = pending;
                return channel;
            }
        }

        /// <summary>The script has asked again, was reset or removed: its pending consent, if any, is over.</summary>
        public void Cancel(UUID itemId)
        {
            lock (m_lock)
                RetireLocked(itemId);
        }

        /// <summary>The avatar left the region: every consent asked of it is over.</summary>
        public void CancelForAgent(UUID agentId)
        {
            lock (m_lock)
            {
                List<UUID> items = new List<UUID>();
                foreach (Pending pending in m_byItem.Values)
                {
                    if (pending.AgentId == agentId)
                        items.Add(pending.ItemId);
                }
                foreach (UUID item in items)
                    RetireLocked(item);
            }
        }

        /// <summary>
        /// A reply to a script dialog arrived from this avatar for this object on this channel. True when the region has dealt with it, because it answers a consent or is a reply to one of these dialogs that is
        /// dropped, and the reply is then not chat; false when it is none of the registry's and goes on as chat.
        /// </summary>
        public bool TryHandleReply(UUID agentId, UUID objectId, int channel, string label)
        {
            Action<string> answered;
            lock (m_lock)
            {
                if (!m_byChannel.TryGetValue(channel, out Pending pending))
                    return m_retired.Contains(channel);   // the dialog of a consent that is over: dropped

                if (pending.AgentId != agentId || pending.ObjectId != objectId)
                    return true;                           // not the avatar or not the object that was asked: dropped, and the question stays open

                RetireLocked(pending.ItemId);              // consumed: used once
                answered = pending.Answered;
            }

            try
            {
                answered(label);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[CONSENT]: a consent's answer for object {0} failed ({1})", objectId, e.GetType().Name);
            }
            return true;
        }

        /// <summary>The consents waiting for an answer.</summary>
        internal int PendingCount
        {
            get { lock (m_lock) return m_byItem.Count; }
        }

        /// <summary>The channels of consents that are over and still remembered.</summary>
        internal int RetiredCount
        {
            get { lock (m_lock) return m_retired.Count; }
        }

        private void RetireLocked(UUID itemId)
        {
            if (!m_byItem.TryGetValue(itemId, out Pending pending))
                return;

            m_byItem.Remove(itemId);
            m_byChannel.Remove(pending.Channel);
            if (m_retired.Add(pending.Channel))
                m_retiredOrder.Enqueue(pending.Channel);
            while (m_retiredOrder.Count > MaxRetired)
                m_retired.Remove(m_retiredOrder.Dequeue());
        }

        private void SweepLocked()
        {
            List<UUID> gone = null;
            foreach (Pending pending in m_byItem.Values)
            {
                bool valid;
                try
                {
                    valid = pending.StillValid();
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    valid = false;
                }
                if (!valid)
                    (gone ?? (gone = new List<UUID>())).Add(pending.ItemId);
            }
            if (gone != null)
            {
                foreach (UUID item in gone)
                    RetireLocked(item);
            }
        }
    }
}
