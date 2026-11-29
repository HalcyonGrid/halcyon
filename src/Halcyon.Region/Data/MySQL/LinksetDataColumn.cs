// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// The <c>prims.LinksetData</c> column (handoff brief 105 batch S2-1, ADR scripting/0003 point 10): the rules that map a group's linkset data to it, kept apart from the SQL so that they are tested
    /// without MySQL. The encoded store (Halcyon's one byte layout) is written on the row of the group's root prim only and every other row is NULL; a NULL, an absent value or one that fails a
    /// check of the layout is an empty store; and a statement is closed when the stores it carries reach 8 MiB.
    /// </summary>
    internal static class LinksetDataColumn
    {
        public const string Name = "LinksetData";

        /// <summary>The most linkset data one statement carries: 128 full stores would make one of 32 MiB against MySQL's 64 MiB default <c>max_allowed_packet</c>.</summary>
        public const int MaxStoreBytesPerStatement = 8 * 1024 * 1024;

        /// <summary>The prims in one statement before it is closed (129: the count the store has always used).</summary>
        private const int MaxPrimsPerStatement = 129;

        /// <summary>The question a region asks once when it loads its objects: does <c>prims</c> have the column.</summary>
        public const string PresenceQuery = "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'prims' AND column_name = 'LinksetData'";

        /// <summary>
        /// Stops a region that starts on a database that ran region upgrade 4 before the column was added to that (unreleased) script, with one clear message and not the driver's: the remedy is to
        /// reset the database (AGENTS.md rule 16, docs/developing.md).
        /// </summary>
        public static void RequirePresent(long columns)
        {
            if (columns <= 0)
                throw new InvalidOperationException("The region database has no prims.LinksetData column: it was made by an earlier build of region upgrade 4, which gained the column after it was unreleased. "
                    + "Reset the region database (drop and create it again with hc-database --init --type rdb; docs/developing.md, \"Resetting\").");
        }

        /// <summary>The bytes for the prim's row: the store for the root's row (null when the store is empty), null for every other row.</summary>
        public static byte[] ValueFor(SceneObjectGroup group, SceneObjectPart prim)
        {
            return prim.UUID == group.RootPart.UUID ? group.LinksetData.ToBytes() : null;
        }

        /// <summary>Whether a row is the root's: the row whose id is its group's id, the only one a store is read from.</summary>
        public static bool IsRootRow(UUID primId, UUID sceneGroupId)
        {
            return primId == sceneGroupId;
        }

        public static bool StatementIsFull(int primsInStatement, long storeBytes)
        {
            return primsInStatement >= MaxPrimsPerStatement || storeBytes >= MaxStoreBytesPerStatement;
        }

        /// <summary>Installs what the root's row held; NULL (or nothing) is an empty store, and a value that fails a check is dropped whole with one log line.</summary>
        public static void Restore(SceneObjectGroup group, object value)
        {
            group.LoadLinksetData(value as byte[], "the database");
        }
    }
}
