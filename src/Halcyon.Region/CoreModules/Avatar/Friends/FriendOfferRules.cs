// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Friends
{
    /// <summary>What became of a friendship offer on its way to being recorded.</summary>
    public enum OfferIntake
    {
        /// <summary>On record: it may be sent.</summary>
        Recorded,
        /// <summary>The agent has made more offers this minute than <c>[Friends] OffersPerMinute</c>: not recorded, not sent.</summary>
        TooFast,
        /// <summary>The recipient is no account: nothing is recorded for an id nobody holds (a row for each random id would be a place to keep them).</summary>
        NoSuchAccount,
        /// <summary>The record could not be written: the offer is not made.</summary>
        Unavailable,
    }

    /// <summary>
    /// The rules for taking a friendship offer in and answering one (<c>docs/invitations.md</c>, the review of brief 20 session B), apart from the module so that they are tested with no scene and no
    /// database: the offer rate of an agent, the recipient being an account, and an accepted offer that is put back when what it should have done fails.
    /// </summary>
    public sealed class FriendOfferRules
    {
        private readonly AgentRateLimiter m_limiter;
        private readonly int m_perMinute;
        private readonly Func<UUID, bool> m_accountExists;
        private readonly Action<UUID, UUID> m_record;

        /// <param name="limiter">Counts the offers of an agent.</param>
        /// <param name="perMinute"><c>[Friends] OffersPerMinute</c>.</param>
        /// <param name="accountExists">Whether the id is an account.</param>
        /// <param name="record">Writes the offer (from, to) down; throws when it cannot.</param>
        public FriendOfferRules(AgentRateLimiter limiter, int perMinute, Func<UUID, bool> accountExists, Action<UUID, UUID> record)
        {
            m_limiter = limiter;
            m_perMinute = perMinute;
            m_accountExists = accountExists;
            m_record = record;
        }

        /// <summary>
        /// Takes an offer from <paramref name="from"/> to <paramref name="to"/> in: counted against the sender's minute (an offer to an id that is no account counts too, so a probe for accounts is
        /// bounded as well), then checked that the recipient is an account, then recorded.
        /// </summary>
        public OfferIntake Take(UUID from, UUID to)
        {
            if (!m_limiter.TryTake(from, m_perMinute))
                return OfferIntake.TooFast;

            try
            {
                if (!m_accountExists(to))
                    return OfferIntake.NoSuchAccount;

                m_record(from, to);
                return OfferIntake.Recorded;
            }
            catch (Exception)
            {
                return OfferIntake.Unavailable;
            }
        }

        /// <summary>
        /// Answers an offer with yes: the offer is taken first (<paramref name="take"/>, the conditional delete that only one answer can win), and when what accepting does
        /// (<paramref name="complete"/>) throws, the offer is <paramref name="putBack"/>, so that a failure of the friendship's own writes does not use the offer up for nothing, and the answer is
        /// <see cref="FriendshipCaps.Answer.Unavailable"/>. An offer from somebody who is already a friend is used up and nothing is made.
        /// </summary>
        public static FriendshipCaps.Answer Accept(Func<FriendshipCaps.Answer> take, Func<bool> alreadyFriends, Action complete, Action putBack, Action<Exception> failed)
        {
            FriendshipCaps.Answer taken = take();
            if (taken != FriendshipCaps.Answer.Done)
                return taken;

            try
            {
                if (alreadyFriends())
                    return FriendshipCaps.Answer.Done;

                complete();
                return FriendshipCaps.Answer.Done;
            }
            catch (Exception e)
            {
                failed(e);
                try
                {
                    putBack();
                }
                catch (Exception back)
                {
                    failed(back);
                }

                return FriendshipCaps.Answer.Unavailable;
            }
        }
    }
}
