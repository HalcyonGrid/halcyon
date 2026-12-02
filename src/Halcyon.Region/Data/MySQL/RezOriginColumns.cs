// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Text;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// The <c>prims.RezzerKey</c> and <c>prims.StartString</c> columns (handoff brief 105 batch S1-4): the rules that map a group's rez origin to them, kept apart from the SQL so that they are tested without
    /// MySQL. Both are written on the row of the group's root prim only and every other row is NULL. The key is the 16 bytes of the UUID (<c>binary(16)</c>) and the start string its UTF-8 bytes
    /// (<c>varbinary(1024)</c>): bytes, so that no collation can fold or trim what a script wrote. A NULL, an absent value or one that fails a check is none, and one fails alone.
    /// </summary>
    internal static class RezOriginColumns
    {
        public const string RezzerName = "RezzerKey";
        public const string StartStringName = "StartString";

        /// <summary>The question a region asks once when it loads its objects: how many of the two columns does <c>prims</c> have.</summary>
        public const string PresenceQuery = "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'prims' AND column_name IN ('RezzerKey', 'StartString')";

        /// <summary>
        /// Stops a region that starts on a database that ran region upgrade 4 before the columns were added to that (unreleased) script, with one clear message and not the driver's: the remedy is to reset
        /// the database (AGENTS.md rule 16, docs/developing.md).
        /// </summary>
        public static void RequirePresent(long columns)
        {
            if (columns < 2)
                throw new InvalidOperationException("The region database has no prims.RezzerKey and prims.StartString columns: it was made by an earlier build of region upgrade 4, which gained them after it was unreleased. "
                    + "Reset the region database (drop and create it again with hc-database --init --type rdb; docs/developing.md, \"Resetting\").");
        }

        /// <summary>The bytes of the rezzer's key for the prim's row: the root's row when there is one, null otherwise.</summary>
        public static byte[] RezzerValueFor(SceneObjectGroup group, SceneObjectPart prim)
        {
            if (prim.UUID != group.RootPart.UUID || group.RezzerId == UUID.Zero)
                return null;
            return group.RezzerId.GetBytes();
        }

        /// <summary>The UTF-8 bytes of the start string for the prim's row: the root's row when there is one, null otherwise.</summary>
        public static byte[] StartStringValueFor(SceneObjectGroup group, SceneObjectPart prim)
        {
            if (prim.UUID != group.RootPart.UUID || group.StartString.Length == 0)
                return null;
            return Encoding.UTF8.GetBytes(group.StartString);
        }

        /// <summary>Installs what the root's row held. NULL (or nothing, or a value of another type) is none; a key that is not 16 bytes or a string that fails a check is dropped, each alone.</summary>
        public static void Restore(SceneObjectGroup group, object rezzer, object startString)
        {
            group.LoadRezzerId(rezzer is byte[] key && key.Length == 16 ? new UUID(key, 0) : UUID.Zero);
            group.LoadStartString(startString as byte[], "the database");
        }
    }
}
