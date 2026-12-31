// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System.Collections.Generic;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Scripting
{
    /// <summary>
    /// What this script's object may see of an avatar (ADR 0049 point 8): <b>an avatar that is on a closed parcel below the line is absent to a script that is not in the same zone</b>, and every read answers as it
    /// answers for a key that is not in the region. The rule and its three relationships (sitters, owner and the owner's bots, wearer) are <see cref="ScriptPrivacy"/>; here is the way every lookup of an avatar
    /// of this class goes through it. A guard test (<c>ScriptPrivacyGuardTests</c>) lists every lookup of the scripting sources and what it is: this filter, or an exemption with its reason (a delivery, a permission
    /// the avatar granted, the land holder's authority, an avatar's own act).
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>The avatar of <paramref name="key"/> if the script's object may see it: null for a key that is not in the region and for an avatar in another zone.</summary>
        private ScenePresence VisiblePresence(UUID key)
        {
            return Visible(World.GetScenePresence(key));
        }

        /// <summary>The avatar a physics body belongs to (by its local id), as <see cref="VisiblePresence(UUID)"/>: for a ray's hit.</summary>
        private ScenePresence VisiblePresence(uint localId)
        {
            return Visible(World.GetScenePresence(localId));
        }

        /// <summary>Whether a hit of a ray is an avatar the script's object may not see.</summary>
        private bool HitsAHiddenAvatar(Halcyon.Physics.Manager.ContactResult hit)
        {
            if (hit.CollisionActor == null || hit.CollisionActor.PhysicsActorType != Halcyon.Physics.Manager.ActorType.Agent)
                return false;

            ScenePresence avatar = World.GetScenePresence(hit.CollisionActor.LocalID);
            return avatar != null && Visible(avatar) == null;
        }

        /// <summary>The avatar of a name, as <see cref="VisiblePresence(UUID)"/>.</summary>
        private ScenePresence VisiblePresence(string firstName, string lastName)
        {
            return Visible(World.GetScenePresence(firstName, lastName));
        }

        /// <summary>The avatar if the script's object may see it, else null. An interface with no object behind it (a tool that calls the functions directly) has no zone to be in, and sees what is there.</summary>
        private ScenePresence Visible(ScenePresence avatar)
        {
            if (avatar == null)
                return null;

            return m_host == null || ScriptPrivacy.MaySense(m_host, avatar) ? avatar : null;
        }

        /// <summary>
        /// The object of <paramref name="key"/>, except a hidden avatar's attachment: an attachment's position and owner are its wearer's, so a read of its key answers as for an object not in the region when the
        /// script may not see its wearer. Null for a key that is no object here.
        /// </summary>
        private SceneObjectPart VisiblePart(UUID key)
        {
            return VisiblePart(World.GetSceneObjectPart(key));
        }

        /// <summary>The part, or null when it belongs to a hidden avatar's attachment.</summary>
        private SceneObjectPart VisiblePart(SceneObjectPart part)
        {
            if (part == null)
                return null;

            SceneObjectGroup group = part.ParentGroup;
            if (m_host != null && group != null && group.IsAttachment)
            {
                ScenePresence wearer = World.GetScenePresence(group.AttachedAvatar);
                if (wearer != null && !ScriptPrivacy.MaySense(m_host, wearer))
                    return null;
            }

            return part;
        }

        /// <summary>
        /// Whether the script may see a bot: the owner's own bots always, any other bot as an avatar (<see cref="ScriptPrivacy"/>). A key that is no avatar here is not hidden (the manager answers for it as it does
        /// for any key that is not a bot).
        /// </summary>
        private bool BotIsVisible(Halcyon.Region.Framework.Interfaces.IBotManager manager, UUID botId)
        {
            ScenePresence bot = World.GetScenePresence(botId);
            return bot == null || m_host == null || manager.GetBotOwner(botId) == m_host.OwnerID || Visible(bot) != null;
        }

        /// <summary>The avatars of the region this script's object may see (the root avatars and the provisional roots of a crossing): its zone is read once, and each avatar costs one comparison.</summary>
        private List<ScenePresence> VisibleAvatars()
        {
            List<ScenePresence> all = World.GetAvatars();
            List<ScenePresence> visible = new List<ScenePresence>(all.Count);
            if (m_host == null)
                return all;

            ScriptPrivacy.Viewpoint view = ScriptPrivacy.From(m_host);
            foreach (ScenePresence avatar in all)
            {
                if (view.Sees(avatar))
                    visible.Add(avatar);
            }
            return visible;
        }
    }
}
