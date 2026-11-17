using System.Collections.Generic;
using System.Linq;
using LibreMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Communications;

namespace InWorldz.Testing
{
    /// <summary>
    /// An avatar service that keeps bot outfits in memory, as the user server's database does: what is saved is a copy
    /// (attachments included, with their source and name), and what is read is a new copy, so a test sees what a
    /// round trip through storage would keep and nothing it would not. Avatar appearances and baked textures are not
    /// kept (nothing in the tests that use this needs them).
    /// </summary>
    public class MemoryAvatarService : IAvatarService
    {
        private readonly Dictionary<UUID, Dictionary<string, AvatarAppearance>> m_outfits = new Dictionary<UUID, Dictionary<string, AvatarAppearance>>();

        /// <summary>How many times an outfit was written, for tests of what is not written.</summary>
        public int Writes { get; private set; }

        public AvatarAppearance GetUserAppearance(UUID user)
        {
            return null;
        }

        public AvatarAppearance GetBotOutfit(UUID user, string outfitName)
        {
            lock (m_outfits)
            {
                Dictionary<string, AvatarAppearance> byName;
                AvatarAppearance outfit;
                if (!m_outfits.TryGetValue(user, out byName) || !byName.TryGetValue(outfitName, out outfit))
                    return null;
                return Copy(outfit, user);
            }
        }

        public void UpdateUserAppearance(UUID user, AvatarAppearance appearance)
        {
        }

        /// <summary>Writes that are refused, as a store that fails would (the next ones, then it works again).</summary>
        public int FailNextWrites { get; set; }

        /// <summary>The next write answers this, and writes nothing (a store that refuses for its own reason).</summary>
        public BotOutfitStoreResult? NextWriteAnswers { get; set; }

        /// <summary>The next write throws, as a store that cannot be reached can.</summary>
        public bool ThrowOnNextWrite { get; set; }

        /// <summary>Stores an outfit with no limit on how many the owner has.</summary>
        public BotOutfitStoreResult AddOrUpdateBotOutfit(UUID userID, string outfitName, AvatarAppearance appearance)
        {
            return AddOrUpdateBotOutfit(userID, outfitName, appearance, int.MaxValue);
        }

        /// <summary>The list of an owner's outfits cannot be had: a store that cannot answer says null.</summary>
        public bool ListingFails { get; set; }

        public BotOutfitStoreResult AddOrUpdateBotOutfit(UUID userID, string outfitName, AvatarAppearance appearance, int maxOutfits)
        {
            lock (m_outfits)
            {
                if (ThrowOnNextWrite)
                {
                    ThrowOnNextWrite = false;
                    throw new System.InvalidOperationException("the store cannot be reached");
                }

                // as the database does: a name the owner has (the key is case insensitive) adds none, a new one is counted
                if (maxOutfits != int.MaxValue
                    && !(m_outfits.TryGetValue(userID, out var theirs) && theirs.Keys.Any(n => string.Equals(n, outfitName, System.StringComparison.OrdinalIgnoreCase)))
                    && (m_outfits.TryGetValue(userID, out var counted) ? counted.Count : 0) >= maxOutfits)
                    return BotOutfitStoreResult.LimitReached;

                if (NextWriteAnswers.HasValue)
                {
                    BotOutfitStoreResult answer = NextWriteAnswers.Value;
                    NextWriteAnswers = null;
                    return answer;
                }

                if (FailNextWrites > 0)
                {
                    FailNextWrites--;
                    return BotOutfitStoreResult.Failed;
                }

                Dictionary<string, AvatarAppearance> byName;
                if (!m_outfits.TryGetValue(userID, out byName))
                    m_outfits[userID] = byName = new Dictionary<string, AvatarAppearance>();
                byName[outfitName] = Copy(appearance, userID);
                Writes++;
                return BotOutfitStoreResult.Stored;
            }
        }

        public void RemoveBotOutfit(UUID userID, string outfitName)
        {
            lock (m_outfits)
            {
                Dictionary<string, AvatarAppearance> byName;
                if (m_outfits.TryGetValue(userID, out byName))
                    byName.Remove(outfitName);
            }
        }

        public List<string> GetBotOutfitsByOwner(UUID userID)
        {
            lock (m_outfits)
            {
                if (ListingFails)
                    return null;

                Dictionary<string, AvatarAppearance> byName;
                return m_outfits.TryGetValue(userID, out byName) ? byName.Keys.ToList() : new List<string>();
            }
        }

        public List<CachedAgentArgs> GetCachedBakedTextures(List<CachedAgentArgs> request)
        {
            return new List<CachedAgentArgs>();
        }

        public void SetCachedBakedTextures(Dictionary<UUID, UUID> request)
        {
        }

        private static AvatarAppearance Copy(AvatarAppearance appearance, UUID owner)
        {
            var copy = new AvatarAppearance(appearance);
            copy.Owner = owner;
            // the copy constructor shares the attachment objects; a store does not
            copy.SetAttachments(appearance.GetAttachments().Select(a => new AvatarAttachment(a)).ToList());
            return copy;
        }
    }
}
