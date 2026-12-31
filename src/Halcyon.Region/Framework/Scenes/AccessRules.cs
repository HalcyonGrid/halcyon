using System;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Land;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>The answer to "may this avatar occupy this position" (ADR 0050 point 3), with the reason when it may not.</summary>
    public enum AccessDecision
    {
        Allowed = 0,

        /// <summary>The position is not in this region or any of its eight neighbours (or is not a position).</summary>
        NoRegion,

        /// <summary>The position is in a neighbour this region holds no copy of (none yet, expired, a region of the previous minor, or a copy of another side).</summary>
        NoCopy,

        /// <summary>The position is deeper into the neighbour than the copy's band, or in a cell the copy has no parcel for.</summary>
        OutsideBand,

        /// <summary>This region's own region check refused the avatar (an avatar that enters, asked in the region it is in).</summary>
        RegionRefused,

        Blacklisted,
        EstateBanned,
        ProductAccess,
        NotOnEstateList,

        /// <summary>The parcel's ban list (and not an estate-wide exemption) keeps the avatar out, or the parcel's height rule for a ban is not met.</summary>
        ParcelBanned,

        /// <summary>The parcel is restricted to an access list or group the avatar is not in, or the height rule of such a parcel is not met.</summary>
        ParcelNotOnList,
    }

    /// <summary>
    /// What the evaluation needs to know of an avatar that is not in the snapshot (ADR 0050 point 4, "the avatar's own fact"): who it is, whether it is a bot and whose, whether its account is a Plus one, and whether it is
    /// in a group. The last two are asked only when the answer needs them (a profile read, a groups service), so a holder that never gets there pays nothing.
    /// </summary>
    public sealed class AccessAvatar
    {
        private readonly Func<bool> m_isPlusAccount;
        private readonly Func<UUID, UUID, bool> m_isInGroup;

        public AccessAvatar(UUID id, bool isBot, UUID botOwner, Func<bool> isPlusAccount, Func<UUID, UUID, bool> isInGroup)
        {
            Id = id;
            IsBot = isBot;
            BotOwner = botOwner;
            m_isPlusAccount = isPlusAccount ?? (() => false);
            m_isInGroup = isInGroup ?? ((agent, group) => false);
        }

        public UUID Id { get; }

        public bool IsBot { get; }

        /// <summary>The bot's owner; the owner's own checks ask about it as well as about the bot.</summary>
        public UUID BotOwner { get; }

        public bool IsPlusAccount() { return m_isPlusAccount(); }

        /// <summary>Whether the agent (the avatar, or a bot's owner) is in the group, by what the holder's groups service says.</summary>
        public bool IsInGroup(UUID agent, UUID group) { return m_isInGroup(agent, group); }
    }

    /// <summary>
    /// The access rules of a region as a pure function of a snapshot, an avatar's own facts and a position (ADR 0050 point 3: "may avatar X occupy global position P" answered on the copy). It mirrors
    /// <c>Scene.AuthorizeUserInRegion</c>, <c>Scene.TestBelowHeightLimit</c>, <c>LandObject.DenyParcelAccess</c> and the checks under it as they are, in the same order, so that the copy and the owner agree row by row; where
    /// the owner reads something the copy does not have (a god level, the number of avatars in the region) the copy never allows on it, so it is never more permissive.
    /// </summary>
    public static class AccessRules
    {
        /// <summary>
        /// Whether <paramref name="avatar"/> may be at (<paramref name="localX"/>, <paramref name="localY"/>, <paramref name="z"/>) in the region the snapshot is of (a position in that region's own frame), at
        /// <paramref name="nowUtc"/>: that region's rules, then the rules of the parcel that owns the cell, then the ban height over the cell's highest ground. A position outside the band is refused.
        /// </summary>
        public static AccessDecision Evaluate(AccessSnapshot snapshot, AccessAvatar avatar, float localX, float localY, float z, DateTime nowUtc)
        {
            AccessDecision region = EvaluateRegion(snapshot.Region, avatar, nowUtc);
            if (region != AccessDecision.Allowed)
                return region;

            if (!(localX >= 0f && localX < Constants.RegionSize && localY >= 0f && localY < Constants.RegionSize))
                return AccessDecision.OutsideBand;
            int cellX = (int)(localX / RideAlong.CellSize), cellY = (int)(localY / RideAlong.CellSize);
            if (!snapshot.TryGetCell(cellX, cellY, out AccessParcel parcel, out float ground))
                return AccessDecision.OutsideBand;

            return EvaluateParcel(snapshot.Region, parcel, ground, avatar, z, nowUtc);
        }

        /// <summary><c>Scene.AuthorizeUserInRegion</c> without what the copy does not have: the count of avatars in the region, a god level, the login check of the modules.</summary>
        public static AccessDecision EvaluateRegion(AccessRegionRules region, AccessAvatar avatar, DateTime nowUtc)
        {
            if (!region.StrictAccessControl)
                return AccessDecision.Allowed;

            // Under the permission module's bypass every account is a god (PermissionsModule.IsGod), and a god is let in. This is the owner's own setting, copied; a god level read from an account is not.
            if (region.BypassPermissions)
                return AccessDecision.Allowed;

            if (AccessRegionRules.Contains(region.Blacklist, avatar.Id))
                return AccessDecision.Blacklisted;

            if (AccessRegionRules.Contains(region.EstateBans, avatar.Id))
                return AccessDecision.EstateBanned;

            if (region.ProductAccess != ProductAccessUse.Anyone)
            {
                // RegionInfo.ProductAccessAllowed(PlusOnly) is "the product access has the Plus bit", and then the account class decides
                bool allowed = ((uint)region.ProductAccess & (uint)ProductAccessUse.PlusOnly) != 0 && avatar.IsPlusAccount();
                if (!allowed)
                    return AccessDecision.ProductAccess;
            }

            if (region.PublicAccess)
                return AccessDecision.Allowed;

            if (HasEstateAccess(region, avatar.Id))
                return AccessDecision.Allowed;

            for (int i = 0; i < region.EstateGroups.Length; i++)
            {
                if (avatar.IsInGroup(avatar.Id, region.EstateGroups[i]))
                    return AccessDecision.Allowed;
            }

            return AccessDecision.NotOnEstateList;
        }

        /// <summary><c>EstateSettings.HasAccess</c>: an estate manager (the estate owner included) or on the estate's access list.</summary>
        private static bool HasEstateAccess(AccessRegionRules region, UUID agent)
        {
            return IsEstateManager(region, agent) || AccessRegionRules.Contains(region.EstateAccess, agent);
        }

        /// <summary><c>EstateSettings.IsEstateManager</c>.</summary>
        private static bool IsEstateManager(AccessRegionRules region, UUID agent)
        {
            return agent == region.EstateOwner || AccessRegionRules.Contains(region.EstateManagers, agent);
        }

        /// <summary><c>Scene.TestBelowHeightLimit</c> with the parcel's rules and the cell's highest ground: refused when the parcel denies the avatar and the position is below the line over the ground.</summary>
        public static AccessDecision EvaluateParcel(AccessRegionRules region, AccessParcel parcel, float cellGround, AccessAvatar avatar, float z, DateTime nowUtc)
        {
            // the quick check of TestBelowHeightLimit: above the ban height nothing is restricted
            if (z > LandChannel.BAN_LINE_SAFETY_HEIGHT)
                return AccessDecision.Allowed;

            AccessDecision deny = DenyParcelAccess(region, parcel, avatar, nowUtc);
            if (deny == AccessDecision.Allowed)
                return AccessDecision.Allowed;

            float minZ = cellGround + (deny == AccessDecision.ParcelBanned ? LandChannel.BAN_LINE_SAFETY_HEIGHT : LandChannel.NON_PUBLIC_SAFETY_HEIGHT);
            return z < minZ ? deny : AccessDecision.Allowed;
        }

        /// <summary><c>LandObject.DenyParcelAccess(UUID)</c>: banned, else restricted, for the avatar and for a bot's owner.</summary>
        private static AccessDecision DenyParcelAccess(AccessRegionRules region, AccessParcel parcel, AccessAvatar avatar, DateTime nowUtc)
        {
            if (IsBannedFromLand(region, parcel, avatar, avatar.Id, nowUtc) || (avatar.IsBot && IsBannedFromLand(region, parcel, avatar, avatar.BotOwner, nowUtc)))
                return AccessDecision.ParcelBanned;

            if (IsRestrictedFromLand(region, parcel, avatar, avatar.Id, nowUtc) || (avatar.IsBot && IsRestrictedFromLand(region, parcel, avatar, avatar.BotOwner, nowUtc)))
                return AccessDecision.ParcelNotOnList;

            return AccessDecision.Allowed;
        }

        /// <summary><c>LandObject.isBannedFromLand</c>.</summary>
        private static bool IsBannedFromLand(AccessRegionRules region, AccessParcel parcel, AccessAvatar avatar, UUID agent, DateTime nowUtc)
        {
            if (region.BypassPermissions)
                return false;

            if (parcel.Owner == agent)
                return false;

            // on the ban list and not expired; an estate-wide exemption (a manager, the owner, the master avatar, the owner's partner) lifts it
            if (AccessParcel.IsOnList(parcel.Bans, agent, nowUtc))
            {
                if (!AllowAccessEstatewide(region, agent))
                    return true;
            }

            return false;
        }

        /// <summary><c>LandObject.isRestrictedFromLand</c>.</summary>
        private static bool IsRestrictedFromLand(AccessRegionRules region, AccessParcel parcel, AccessAvatar avatar, UUID agent, DateTime nowUtc)
        {
            if (region.BypassPermissions)
                return false;

            if (!parcel.UseAccessList)
                return false;

            if (parcel.Owner == agent)
                return false;

            if (AccessParcel.IsOnList(parcel.Access, agent, nowUtc))
                return false;

            if (AllowAccessEstatewide(region, agent))
                return false;

            if (parcel.Group != UUID.Zero)
            {
                if (parcel.IsGroupOwned || parcel.UseAccessGroup)
                {
                    // the avatar's own fact: the groups of the agent asked about (a bot's owner is asked too, by the holder's groups service)
                    if (avatar.IsInGroup(agent, parcel.Group))
                        return false;
                }
            }

            return true;
        }

        /// <summary>
        /// <c>LandObject.AllowAccessEstatewide</c> without the god level of a presence: the permission bypass, the master avatar, the estate owner, an estate manager and the estate owner's partner. (The owner also
        /// reads <c>Scene.IsEstateOwner</c>, which counts the master avatar once more, and the partner by an id compare; both are the rows above.)
        /// </summary>
        private static bool AllowAccessEstatewide(AccessRegionRules region, UUID agent)
        {
            if (region.BypassPermissions)
                return true;
            if (agent == region.MasterAvatar)
                return true;
            if (agent == region.EstateOwner)
                return true;
            if (IsEstateManager(region, agent))
                return true;
            if (region.EstateOwnerPartner != UUID.Zero && agent == region.EstateOwnerPartner)
                return true;
            return false;
        }
    }
}
