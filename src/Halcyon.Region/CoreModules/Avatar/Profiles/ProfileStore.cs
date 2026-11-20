// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Data.SimpleDB;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Profiles
{
    /// <summary>
    /// The profile data that lives in its own tables of the core database (<c>usernotes</c>, <c>userpicks</c>), read and written by both ways a viewer reaches a profile: the generic messages the
    /// older viewers send (<see cref="OpenProfileModule"/>) and the capability <c>AgentProfile</c> (<see cref="AgentProfileModule"/>). One place for the SQL, so that a note written by one is the note
    /// the other reads. A note belongs to the one who wrote it: it is read and written only by that owner's id, whoever the target.
    /// </summary>
    public sealed class ProfileStore
    {
        /// <summary>The text a note had before the viewers stopped sending an empty one: filtered out, as it always was.</summary>
        private const string LegacyEmptyNote = "No notes currently for this avatar!";

        private readonly ConnectionFactory m_factory;

        public ProfileStore(ConnectionFactory factory) { m_factory = factory; }

        /// <summary>The private note <paramref name="owner"/> keeps about <paramref name="target"/>; empty when there is none.</summary>
        public string GetNotes(UUID owner, UUID target)
        {
            using (ISimpleDB db = m_factory.GetConnection())
            {
                List<Dictionary<string, string>> rows = db.QueryWithResults("SELECT notes FROM usernotes WHERE useruuid=?owner AND targetuuid=?target",
                    new Dictionary<string, object> { ["?owner"] = owner, ["?target"] = target });

                string notes = rows.Count > 0 ? rows[0]["notes"] : string.Empty;
                return notes == LegacyEmptyNote ? string.Empty : notes;
            }
        }

        /// <summary>
        /// Keeps <paramref name="notes"/> as <paramref name="owner"/>'s note about <paramref name="target"/>; a note that is empty once its trailing whitespace is gone deletes the row (always allowed).
        /// Leading spaces stay (they are formatting). A note for a target the owner has no note about yet is refused, with nothing written, when the owner already keeps
        /// <paramref name="maxNotesPerOwner"/>; changing an existing note is never refused. The count and the insert are one statement, so regions writing at the same moment cannot all pass the check
        /// on the same count (they can race past the limit by the number of writers at that instant). False when refused for the limit.
        /// </summary>
        public bool SetNotes(UUID owner, UUID target, string notes, int maxNotesPerOwner)
        {
            string text = (notes ?? string.Empty).TrimEnd();
            if (text == LegacyEmptyNote)
                text = string.Empty;

            Dictionary<string, object> parms = new Dictionary<string, object> { ["?owner"] = owner, ["?target"] = target, ["?notes"] = text, ["?max"] = maxNotesPerOwner };
            using (ISimpleDB db = m_factory.GetConnection())
            {
                if (text.Length == 0)
                {
                    db.QueryNoResults("DELETE FROM usernotes WHERE useruuid=?owner AND targetuuid=?target", parms);
                    return true;
                }

                // One statement: the row is written when the owner already has one for this target (an update) or has room for another.
                db.QueryNoResults(
                    "INSERT INTO usernotes(useruuid, targetuuid, notes) SELECT ?owner, ?target, ?notes FROM DUAL " +
                    "WHERE EXISTS (SELECT 1 FROM usernotes WHERE useruuid=?owner AND targetuuid=?target) OR (SELECT COUNT(*) FROM usernotes WHERE useruuid=?owner) < ?max " +
                    "ON DUPLICATE KEY UPDATE notes=?notes", parms);

                // The affected-row count cannot tell a refusal from a rewrite of the same text, so ask what is there.
                List<Dictionary<string, string>> rows = db.QueryWithResults("SELECT notes FROM usernotes WHERE useruuid=?owner AND targetuuid=?target", parms);
                return rows.Count > 0 && rows[0]["notes"] == text;
            }
        }

        /// <summary>True when a note of <paramref name="owner"/> about <paramref name="target"/> would be a new row over <paramref name="maxNotesPerOwner"/>: what a request asks before it writes anything else.</summary>
        public bool WouldExceedNoteLimit(UUID owner, UUID target, int maxNotesPerOwner)
        {
            using (ISimpleDB db = m_factory.GetConnection())
            {
                List<Dictionary<string, string>> rows = db.QueryWithResults(
                    "SELECT (SELECT COUNT(*) FROM usernotes WHERE useruuid=?owner) AS total, (SELECT COUNT(*) FROM usernotes WHERE useruuid=?owner AND targetuuid=?target) AS mine",
                    new Dictionary<string, object> { ["?owner"] = owner, ["?target"] = target });
                return rows.Count > 0 && long.Parse(rows[0]["mine"]) == 0 && long.Parse(rows[0]["total"]) >= maxNotesPerOwner;
            }
        }

        /// <summary>The picks an avatar made: id and name, as the profile lists them.</summary>
        public List<KeyValuePair<UUID, string>> GetPicks(UUID creator)
        {
            List<KeyValuePair<UUID, string>> picks = new List<KeyValuePair<UUID, string>>();
            using (ISimpleDB db = m_factory.GetConnection())
            {
                foreach (Dictionary<string, string> row in db.QueryWithResults("SELECT pickuuid, name FROM userpicks WHERE creatoruuid=?creator",
                    new Dictionary<string, object> { ["?creator"] = creator }))
                {
                    if (UUID.TryParse(row["pickuuid"], out UUID id))
                        picks.Add(new KeyValuePair<UUID, string>(id, row["name"]));
                }
            }

            return picks;
        }
    }
}
