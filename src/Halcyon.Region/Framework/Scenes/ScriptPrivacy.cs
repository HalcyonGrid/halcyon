using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// What a script may see of an avatar (ADR 0049 points 8 and 9): <b>an avatar is seen by an object's scripts exactly when the avatar's zone is the zone of the object</b>, the same comparison a viewer gets.
    /// An object's zone is the zone of its root prim's position, read at each call and never kept (an attachment or a HUD has its wearer's zone, so it sees what its wearer sees); an avatar's is the one its
    /// parcel gives it. Three relationships keep an avatar visible to an object whatever the zones: it sits on the object's linkset, it owns the object (and a bot is visible to its owner's scripts), and it wears the
    /// object (which is the rule itself). A hidden avatar is absent: the callers answer as for a key that is not in the region.
    /// </summary>
    public static class ScriptPrivacy
    {
        /// <summary>The zone of an object: its root prim's position, or its wearer's zone when it is worn. Read now.</summary>
        public static UUID ZoneOf(SceneObjectPart part)
        {
            SceneObjectGroup group = part?.ParentGroup;
            Scene scene = group?.Scene;
            if (scene == null)
                return UUID.Zero;

            if (group.IsAttachment)
            {
                ScenePresence wearer = scene.GetScenePresence(group.AttachedAvatar);
                if (wearer != null)
                    return ZoneOf(wearer);
            }

            SceneObjectPart root = group.RootPart ?? part;
            return ParcelPrivacy.ZoneAt(scene, root.AbsolutePosition);
        }

        /// <summary>
        /// The zone of an avatar now. A root's is the one its parcel gives it (looked at again here: the position a script reads and the zone are one moment); a provisional root of a crossing (a child agent the
        /// sensors see) has its zone from its position, as a root does; any other child agent's is the one its root region reported.
        /// </summary>
        public static UUID ZoneOf(ScenePresence avatar)
        {
            if (avatar == null)
                return UUID.Zero;

            if (avatar.IsChildAgent)
                return avatar.IsProvisionalRoot ? ParcelPrivacy.ZoneAt(avatar.Scene, avatar.AbsolutePosition) : avatar.Privacy.Zone;

            return avatar.RefreshPrivacy().Zone;
        }

        /// <summary>Whether the scripts of the object may see the avatar: the zones are equal, or the avatar sits on the object's linkset, or owns the object, or is the bot of its owner.</summary>
        public static bool MaySense(SceneObjectPart host, ScenePresence avatar)
        {
            return From(host).Sees(avatar);
        }

        /// <summary>
        /// The point of view of an object's scripts (or of a bot, which is an avatar that looks): its zone read once, for a sweep over many avatars that costs one comparison for each. Read at the moment it is made,
        /// as a call, a sweep or a delivery is; it is not kept.
        /// </summary>
        public static Viewpoint From(ISceneEntity host)
        {
            if (host is SceneObjectPart part)
                return new Viewpoint(part, null, ZoneOf(part), UUID.Zero);

            if (host is ScenePresence bot)
            {
                IBotManager bots = bot.Scene?.RequestModuleInterface<IBotManager>();
                return new Viewpoint(null, bot, ZoneOf(bot), bots == null ? UUID.Zero : bots.GetBotOwner(bot.UUID));
            }

            return default;
        }

        /// <summary>What an object's scripts, or a bot, may see: see <see cref="From"/>.</summary>
        public readonly struct Viewpoint
        {
            private readonly SceneObjectPart m_part;
            private readonly ScenePresence m_bot;
            private readonly UUID m_zone;
            private readonly UUID m_botOwner;

            internal Viewpoint(SceneObjectPart part, ScenePresence bot, UUID zone, UUID botOwner)
            {
                m_part = part;
                m_bot = bot;
                m_zone = zone;
                m_botOwner = botOwner;
            }

            /// <summary>Whether the avatar is visible: its zone is this one, or one of the relationships holds (sitter, owner, the owner's bot; for a bot looking, the bot's owner).</summary>
            public bool Sees(ScenePresence avatar)
            {
                if (avatar == null || (m_part == null && m_bot == null))
                    return false;

                if (m_zone == ZoneOf(avatar))
                    return true;

                if (m_part != null)
                    return HasRelationship(m_part, avatar);

                return avatar.UUID == m_botOwner;   // a bot sees its owner
            }
        }

        /// <summary>The relationships that keep an avatar visible to an object whatever the zones (the zone rule's exceptions, ADR 0049 point 8).</summary>
        private static bool HasRelationship(SceneObjectPart host, ScenePresence avatar)
        {
            if (host.OwnerID == avatar.UUID)
                return true;   // an owner is never hidden from their own objects

            SceneObjectGroup group = host.ParentGroup;
            SceneObjectPart seat = avatar.GetSitTargetPart();
            if (seat != null && group != null && ReferenceEquals(seat.ParentGroup, group))
                return true;   // its sitters, a held rider of ADR 0048 included

            if (avatar.IsBot)
            {
                IBotManager bots = group?.Scene?.RequestModuleInterface<IBotManager>();
                if (bots != null && bots.GetBotOwner(avatar.UUID) == host.OwnerID)
                    return true;   // the owner's own bots
            }

            return false;
        }

        /// <summary>
        /// Whether a listen of <paramref name="host"/> (the object of an <c>llListen</c>, or a bot's presence for <c>botListen</c>) hears the line of an avatar: the speaker's zone is the host's, or the speaker owns
        /// the host, or sits on it. <paramref name="speakerZone"/> is the speaker's zone as it was when the line was spoken (the open zone for a line relayed from another region).
        /// </summary>
        public static bool MayHear(ISceneEntity host, UUID speaker, UUID speakerZone)
        {
            if (host is SceneObjectPart part)
            {
                if (ZoneOf(part) == speakerZone || part.OwnerID == speaker)
                    return true;

                Scene scene = part.ParentGroup?.Scene;
                SceneObjectPart seat = scene?.GetScenePresence(speaker)?.GetSitTargetPart();
                return seat != null && ReferenceEquals(seat.ParentGroup, part.ParentGroup);
            }

            if (host is ScenePresence bot)
            {
                if (ZoneOf(bot) == speakerZone)
                    return true;

                IBotManager bots = bot.Scene?.RequestModuleInterface<IBotManager>();
                return bots != null && bots.GetBotOwner(bot.UUID) == speaker;
            }

            return true;
        }
    }
}
