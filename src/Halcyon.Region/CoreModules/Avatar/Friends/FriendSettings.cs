// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Configuration;

namespace Halcyon.Region.CoreModules.Avatar.Friends
{
    /// <summary>
    /// The friendship offer rules of a grid (handoff brief 20 session B item 3, <c>docs/invitations.md</c>), read from <c>[Friends]</c>. Every key is optional.
    /// </summary>
    public sealed class FriendSettings
    {
        /// <summary>The section the settings are read from.</summary>
        public const string Section = "Friends";

        /// <summary>
        /// Days a friendship offer stays good, 1 to 365. After that the offer is not one: an accept or a decline of it finds nothing. Chosen, not measured: Second Life keeps an offline friendship
        /// offer as long as the offline message queue holds it (Recalled), and Halcyon's offline messages live 90 days at the longest.
        /// </summary>
        public int OfferTtlDays { get; private set; } = 30;

        /// <summary>The most offers one account may have waiting, and the most one recipient may hold, 1 to 1000: the oldest goes when a new one arrives.</summary>
        public int MaxOffersPerAgent { get; private set; } = 200;

        /// <summary>Calls one agent may make to <c>AcceptFriendship</c> and <c>DeclineFriendship</c> in a minute, 1 to 600 (a viewer answers each offer it was given when it logged in, one request each).</summary>
        public int RequestsPerMinute { get; private set; } = 60;

        /// <summary>Friendship offers one agent may make in a minute, 1 to 600: more are neither recorded nor sent (a flood of offers is a flood of messages to strangers).</summary>
        public int OffersPerMinute { get; private set; } = 10;

        public int OfferTtlSeconds { get { return OfferTtlDays * 86400; } }

        public static FriendSettings FromConfig(IConfigSource source)
        {
            FriendSettings settings = new FriendSettings();
            IConfig config = source == null ? null : source.Configs[Section];
            if (config == null)
                return settings;

            settings.OfferTtlDays = Clamp(config.GetInt("OfferTtlDays", settings.OfferTtlDays), 1, 365);
            settings.MaxOffersPerAgent = Clamp(config.GetInt("MaxOffersPerAgent", settings.MaxOffersPerAgent), 1, 1000);
            settings.RequestsPerMinute = Clamp(config.GetInt("RequestsPerMinute", settings.RequestsPerMinute), 1, 600);
            settings.OffersPerMinute = Clamp(config.GetInt("OffersPerMinute", settings.OffersPerMinute), 1, 600);
            return settings;
        }

        private static int Clamp(int value, int min, int max)
        {
            return Math.Max(min, Math.Min(max, value));
        }
    }
}
