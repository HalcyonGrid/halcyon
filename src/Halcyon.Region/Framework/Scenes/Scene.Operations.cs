using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>How many objects, and how many prims, an operation would touch or touched.</summary>
    public readonly record struct ObjectCount(int Objects, int Prims);

    /// <summary>The four lists of a scene's blacklist (<c>blacklist.txt</c>).</summary>
    public enum BlacklistKind
    {
        /// <summary>Objects with this owner may not be rezzed.</summary>
        Owner,

        /// <summary>Objects with a part made by this creator may not be rezzed.</summary>
        Creator,

        /// <summary>Objects whose name starts with this text may not be rezzed.</summary>
        Name,

        /// <summary>Like <see cref="Owner"/>, and the user may not enter the region.</summary>
        User,
    }

    /// <summary>One entry of a blacklist: its kind and its value (a UUID, or the name's text).</summary>
    public sealed record BlacklistEntry(BlacklistKind Kind, string Value);

    /// <summary>
    /// The operator actions of a scene that the console and the admin API both call (ADR 0037 decision 1: a typed route calls a method, never a console command, and where the
    /// logic was only in a console handler it is extracted into one both use): kicking and teleporting an agent, persisting now with the outcome, counting and deleting an owner's
    /// objects (<c>nuke</c>), and the blacklist's entries, matches and purge. None of them takes a path or a command line.
    /// </summary>
    public partial class Scene
    {
        /// <summary>
        /// Tells the agent and closes its circuit on this side (the console's <c>kick user</c>). A null <paramref name="message"/> is the default text; otherwise the message is shown
        /// between two line breaks, as the console always did.
        /// </summary>
        public void KickAgent(ScenePresence presence, string message)
        {
            if (presence == null)
                throw new ArgumentNullException(nameof(presence));

            presence.ControllingClient.Kick(message == null ? "\nThe grid manager kicked you out.\n" : String.Format("\n{0}\n", message));
            presence.Scene.IncomingCloseAgent(presence.UUID);
        }

        /// <summary>
        /// The estate tools' kick (<c>kickestate</c>): the agent's circuit here is told <paramref name="message"/> and the agent is closed. A held avatar's session ends, with the message to its parked circuit if it
        /// still has one (the review of A8 stage 1: one whose circuit closed is found by its presence, not by a circuit). Returns false when there was no one to kick.
        /// </summary>
        public bool EstateKick(UUID agentId, string message)
        {
            ScenePresence presence = GetScenePresence(agentId);
            if (presence != null && presence.EndHeldSessionWith(message))
                return true;

            if (!TryGetClient(agentId, out IClientAPI client) || client == null)
                return false;

            client.Kick(message);
            IncomingCloseAgent(agentId);
            return true;
        }

        /// <summary>Alerts the agent and teleports it to a region by name and a position in it (the console's <c>teleport user</c>). The grid answers whether the region exists, to the viewer.</summary>
        public void ForceTeleportAgent(ScenePresence presence, string destinationRegion, Vector3 position)
        {
            if (presence == null)
                throw new ArgumentNullException(nameof(presence));

            presence.ControllingClient.SendAlertMessage("The grid manager has teleported you to another location.");
            if (destinationRegion != presence.Scene.RegionInfo.RegionName) // another region?
                presence.ControllingClient.SendTeleportLocationStart();
            presence.Scene.RequestTeleportLocation(presence.ControllingClient, destinationRegion, position, presence.Lookat, (uint)TeleportFlags.ViaLocation);
        }

        /// <summary>
        /// Persists every changed object now and says whether it worked (the console's <c>backup</c> does the same and says nothing). False: the store refused, the objects stay
        /// marked changed (they are tried again), and the reason is in the log.
        /// </summary>
        public bool BackupNow()
        {
            FlushPendingAssetUpdates();
            bool persisted = PerformBackup(true);
            PerformCleanup();
            SendReturnGridMessages();
            return persisted;
        }

        /// <summary>The number of objects (and the prims in them) <see cref="NukeObjectsOwnedBy"/> would delete: owned by <paramref name="owner"/>, or, with <see cref="UUID.Zero"/>, every object that is not an attachment.</summary>
        public ObjectCount CountObjectsOwnedBy(UUID owner)
        {
            int objects = 0;
            int prims = 0;
            foreach (SceneObjectGroup group in ObjectsOwnedBy(owner))
            {
                objects++;
                prims += group.LandImpact;
            }
            return new ObjectCount(objects, prims);
        }

        private List<SceneObjectGroup> ObjectsOwnedBy(UUID owner)
        {
            List<SceneObjectGroup> found = new List<SceneObjectGroup>();
            foreach (EntityBase entity in GetEntities())
            {
                // UUID.Zero is the wildcard for every owner, which spares attachments (an avatar's own).
                if (entity is SceneObjectGroup group && (owner == group.OwnerID || (owner == UUID.Zero && !group.IsAttachment)))
                    found.Add(group);
            }
            return found;
        }

        /// <summary>
        /// Deletes every object owned by <paramref name="owner"/> from this scene and from the database (with <see cref="UUID.Zero"/>: every object that is not an attachment), with
        /// physics paused so the CPU is there, and bars the owner from rezzing for an hour. It deletes **objects**, never the region, its parcels or its settings. It stops between
        /// objects when <paramref name="cancel"/> is cancelled (what was deleted stays deleted). Returns how many objects it deleted.
        /// </summary>
        /// <param name="progress">Called after each object with the number deleted and the number to delete.</param>
        public int NukeObjectsOwnedBy(UUID owner, CancellationToken cancel, Action<int, int> progress = null)
        {
            bool simulating = PhysicsScene.Simulating;
            PhysicsScene.Simulating = false;
            try
            {
                if (owner != UUID.Zero)
                    AddBadUser(owner); // lasts 1 hour: stops further rezzing, attachments included

                List<SceneObjectGroup> targets = ObjectsOwnedBy(owner);
                int deleted = 0;
                foreach (SceneObjectGroup group in targets)
                {
                    cancel.ThrowIfCancellationRequested();
                    DeleteSceneObject(group, false, false, true);
                    progress?.Invoke(++deleted, targets.Count);
                }
                return deleted;
            }
            finally
            {
                // Not forcing a region restart to re-enable: physics goes back as it was.
                PhysicsScene.Simulating = simulating;
            }
        }

        // ---- the blacklist ----

        /// <summary>Every entry of this scene's blacklist.</summary>
        public IReadOnlyList<BlacklistEntry> GetBlacklistEntries()
        {
            List<BlacklistEntry> entries = new List<BlacklistEntry>();
            lock (_blacklistLock)
            {
            entries.AddRange(_BlacklistedUsers.Select(u => new BlacklistEntry(BlacklistKind.User, u.ToString())));
            entries.AddRange(_BlacklistedOwners.Select(u => new BlacklistEntry(BlacklistKind.Owner, u.ToString())));
            entries.AddRange(_BlacklistedCreators.Select(u => new BlacklistEntry(BlacklistKind.Creator, u.ToString())));
            entries.AddRange(_BlacklistedNames.Select(n => new BlacklistEntry(BlacklistKind.Name, n)));
            }
            return entries;
        }

        /// <summary>
        /// Adds an entry **without deleting anything** (the console's <c>blacklist</c> add deletes the objects that match; the typed route does not, ADR 0037 decisions of 2026-11-17).
        /// A user entry also kicks that user if they are here, as it always did. Returns whether the entry is new.
        /// </summary>
        public bool AddBlacklistEntry(BlacklistKind kind, UUID id, string name)
        {
            lock (_blacklistLock)
            {
                switch (kind)
                {
                    case BlacklistKind.Owner:
                        if (_BlacklistedOwners.Contains(id))
                            return false;
                        break;
                    case BlacklistKind.Creator:
                        if (_BlacklistedCreators.Contains(id))
                            return false;
                        break;
                    case BlacklistKind.User:
                        if (_BlacklistedUsers.Contains(id))
                            return false;
                        break;
                    default:
                        if (_BlacklistedNames.Contains(name.Trim()))
                            return false;
                        break;
                }
            }

            switch (kind)
            {
                case BlacklistKind.Owner:
                    AddBlacklistedOwner(id);
                    AddBadUser(id);
                    return true;
                case BlacklistKind.Creator:
                    AddBlacklistedCreator(id);
                    return true;
                case BlacklistKind.User:
                    AddBlacklistedUser(id);
                    return true;
                default:
                    AddBlacklistedName(name);
                    return true;
            }
        }

        /// <summary>
        /// Removes one entry of one kind (the console's removal drops a UUID from every list). Returns whether it was there; <paramref name="persisted"/> is false when the file could not be written
        /// (the entry is gone from memory all the same).
        /// </summary>
        public bool RemoveBlacklistEntry(BlacklistKind kind, UUID id, string name, out bool persisted)
        {
            lock (_blacklistLock)
            {
                bool removed;
                switch (kind)
                {
                    case BlacklistKind.Owner:
                        removed = _BlacklistedOwners.Remove(id);
                        break;
                    case BlacklistKind.Creator:
                        removed = _BlacklistedCreators.Remove(id);
                        break;
                    case BlacklistKind.User:
                        removed = _BlacklistedUsers.Remove(id);
                        break;
                    default:
                        removed = _BlacklistedNames.Remove(name.Trim());
                        break;
                }

                persisted = !removed || SaveBlacklists();
                return removed;
            }
        }

        /// <summary>Whether an object is what a blacklist entry names (the match of the console's blacklist and of the typed purge).</summary>
        public static bool MatchesBlacklistEntry(SceneObjectGroup group, BlacklistKind kind, UUID id, string name)
        {
            switch (kind)
            {
                case BlacklistKind.Creator:
                    bool match = false;
                    group.ForEachPart(part => match |= part.CreatorID == id);
                    return match;
                case BlacklistKind.Owner:
                case BlacklistKind.User:
                    return group.OwnerID == id;
                default:
                    return !String.IsNullOrWhiteSpace(name) && group.Name.Trim().StartsWith(name, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>How many objects (root groups) the scene holds, attachments included: what a purge's share is measured against.</summary>
        public int CountAllObjects()
        {
            return GetEntities().OfType<SceneObjectGroup>().Count();
        }

        /// <summary>The objects of this scene an entry would delete if purged.</summary>
        public ObjectCount CountBlacklistMatches(BlacklistKind kind, UUID id, string name)
        {
            int objects = 0;
            int prims = 0;
            foreach (EntityBase entity in GetEntities())
            {
                if (entity is SceneObjectGroup group && MatchesBlacklistEntry(group, kind, id, name))
                {
                    objects++;
                    prims += group.LandImpact;
                }
            }
            return new ObjectCount(objects, prims);
        }

        /// <summary>Deletes the objects an entry names, from the scene and the database, with physics paused (the second half of the console's blacklist add). Returns how many.</summary>
        public int PurgeBlacklistMatches(BlacklistKind kind, UUID id, string name, CancellationToken cancel, Action<int, int> progress = null)
        {
            bool simulating = PhysicsScene.Simulating;
            PhysicsScene.Simulating = false;
            try
            {
                List<SceneObjectGroup> targets = GetEntities().OfType<SceneObjectGroup>().Where(g => MatchesBlacklistEntry(g, kind, id, name)).ToList();
                int deleted = 0;
                foreach (SceneObjectGroup group in targets)
                {
                    cancel.ThrowIfCancellationRequested();
                    DeleteSceneObject(group, false, false, true);
                    progress?.Invoke(++deleted, targets.Count);
                }
                return deleted;
            }
            finally
            {
                PhysicsScene.Simulating = simulating;
            }
        }

        /// <summary>Where the blacklist is kept: <c>blacklist.txt</c> under <see cref="Util.dataDir"/> (AGENTS.md rule 11: the working directory is not writable in a container).</summary>
        private static string BlacklistPath
        {
            get { return Path.Combine(Util.dataDir(), BLACKLIST_FILE); }
        }
    }
}
