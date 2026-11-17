using System;
using LibreMetaverse;

namespace OpenSim.Region.OptionalModules.Avatar.FlexiGroups
{
    /// <summary>
    /// The notices with an attachment that this process has told a member about and not yet heard an answer to: the notice
    /// IM's random session id, which the viewer's accept or decline carries back, to the notice and the member it was sent to.
    /// Bounded (brief 38, decision 11): at most <see cref="DefaultCapacity"/> entries, the oldest going first, and no entry
    /// older than <see cref="DefaultLifetime"/>. Per process; a member who moves to another process asks again from the
    /// group's notice list.
    /// </summary>
    internal sealed class PendingNoticeAttachments
    {
        public const int DefaultCapacity = 1000;
        public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(24);

        public PendingNoticeAttachments(int capacity, TimeSpan lifetime, Func<DateTime> clock)
        {
        }

        public PendingNoticeAttachments() : this(DefaultCapacity, DefaultLifetime, () => DateTime.UtcNow)
        {
        }

        public int Count
        {
            get { throw new NotImplementedException(); }
        }

        public void Add(Guid session, UUID notice, UUID agent)
        {
            throw new NotImplementedException();
        }

        /// <summary>Takes the entry out when it is there, not too old and was made for this agent.</summary>
        public bool TryTake(Guid session, UUID agent, out UUID notice)
        {
            throw new NotImplementedException();
        }

        /// <summary>Takes the entry out (a decline) when it is there and was made for this agent.</summary>
        public bool Remove(Guid session, UUID agent)
        {
            throw new NotImplementedException();
        }
    }
}
