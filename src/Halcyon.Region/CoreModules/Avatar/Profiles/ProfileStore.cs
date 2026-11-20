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
        /// Keeps <paramref name="notes"/> as <paramref name="owner"/>'s note about <paramref name="target"/>; a note that is empty once its trailing whitespace is gone deletes the row.
        /// Leading spaces stay (they are formatting).
        /// </summary>
        public void SetNotes(UUID owner, UUID target, string notes)
        {
            string text = (notes ?? string.Empty).TrimEnd();
            if (text == LegacyEmptyNote)
                text = string.Empty;

            Dictionary<string, object> parms = new Dictionary<string, object> { ["?owner"] = owner, ["?target"] = target, ["?notes"] = text };
            using (ISimpleDB db = m_factory.GetConnection())
            {
                db.QueryNoResults(text.Length == 0
                    ? "DELETE FROM usernotes WHERE useruuid=?owner AND targetuuid=?target"
                    : "INSERT INTO usernotes(useruuid, targetuuid, notes) VALUES(?owner,?target,?notes) ON DUPLICATE KEY UPDATE notes=?notes", parms);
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
