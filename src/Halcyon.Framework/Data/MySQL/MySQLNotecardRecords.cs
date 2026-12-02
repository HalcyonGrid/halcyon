/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using log4net;
using LibreMetaverse;
using MySqlConnector;
using Halcyon.Framework;
using Halcyon.Data.SimpleDB;

namespace Halcyon.Data.MySQL
{
    /// <summary>An item embedded in a notecard that the record stands behind: the item as the saver's inventory held it (never the notecard's block).</summary>
    public sealed class NotecardEmbeddedRow
    {
        /// <summary>The item was accepted when the notecard was saved (rule (a) or (b) of ADR inventory/0004 decision 1).</summary>
        public const int SourceAcceptedAtSave = 1;

        /// <summary>The item was bridged from a notecard saved before the record existed (decision 7).</summary>
        public const int SourceBridged = 2;

        public UUID ItemId;
        public UUID AssetId;
        public int AssetType;
        public int InvType;
        public uint Flags;
        public string Name = string.Empty;
        public string Description = string.Empty;
        public string CreatorId = string.Empty;
        public UUID SaverId;
        public uint BaseMask;
        public uint CurrentMask;
        public uint NextMask;
        public int Source = SourceAcceptedAtSave;

        public static NotecardEmbeddedRow From(InventoryItemBase held, UUID saver, int source)
        {
            return new NotecardEmbeddedRow
            {
                ItemId = held.ID, AssetId = held.AssetID, AssetType = held.AssetType, InvType = held.InvType, Flags = held.Flags,
                Name = held.Name ?? string.Empty, Description = held.Description ?? string.Empty, CreatorId = held.CreatorId ?? string.Empty,
                SaverId = saver, BaseMask = held.BasePermissions, CurrentMask = held.CurrentPermissions, NextMask = held.NextPermissions, Source = source,
            };
        }

        /// <summary>The row as the item it describes, for the give rule: the masks and types a copy is cut from (not an item of anyone's inventory).</summary>
        public InventoryItemBase AsSourceItem()
        {
            return new InventoryItemBase
            {
                ID = ItemId, AssetID = AssetId, AssetType = AssetType, InvType = InvType, Flags = Flags, Name = Name, Description = Description, CreatorId = CreatorId,
                BasePermissions = BaseMask, CurrentPermissions = CurrentMask, NextPermissions = NextMask,
            };
        }
    }

    /// <summary>
    /// A read or a write of the notecard record failed (the store is away, the tables are missing: core upgrade 14). Its message is fixed: no id, no
    /// name, no SQL. The cause was logged where it happened (the type and the MySQL error number, never the message). A failed read is never "legacy".
    /// </summary>
    public sealed class NotecardRecordException : Exception
    {
        public NotecardRecordException()
            : base("The notecard record could not be read or written.")
        {
        }
    }

    public enum NotecardFindKind
    {
        /// <summary>A row stands behind the item.</summary>
        Accepted,

        /// <summary>The notecard was checked when it was saved and the item was not accepted: a copy is refused.</summary>
        NotAccepted,

        /// <summary>No record of the notecard at all: it was saved before the record existed (the bridge, ADR inventory/0004 decision 7).</summary>
        Legacy,
    }

    public sealed class NotecardFind
    {
        public NotecardFindKind Kind;
        public NotecardEmbeddedRow Row;
    }

    /// <summary>
    /// The record of the items embedded in notecards (core upgrade 14, ADR inventory/0004 decision 2): <c>notecard_checked</c> says a notecard asset was
    /// checked when it was saved, <c>notecard_embedded</c> holds what the check accepted, one row per item, from the saver's own inventory and never from the
    /// notecard's block. Rows are written once (<c>INSERT IGNORE</c> on the primary key, so a retried save writes the same rows) and never updated or
    /// deleted. Concrete, not an interface (AGENTS.md rule 2): the methods are virtual only so that a test can stand in for the database. Nothing here logs
    /// a name, a text or a value; ids stay out of the exceptions.
    /// </summary>
    public class MySQLNotecardRecords
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private const string RowColumns = "asset_id, asset_type, inv_type, flags, name, description, creator_id, saver_id, base_mask, current_mask, next_mask, source, item_id";

        private readonly ConnectionFactory m_connections;

        /// <summary>For a test double.</summary>
        protected MySQLNotecardRecords()
        {
        }

        /// <param name="connect">The inventory database's connection string (the schema that holds <c>inventoryitems</c> and, after core upgrade 14, the two record tables).</param>
        public MySQLNotecardRecords(string connect)
        {
            m_connections = new ConnectionFactory("MySQL", connect);
        }

        /// <summary>
        /// The items of <paramref name="owner"/> with these IDs, in one query: what the saver's inventory holds, for rule (a). An ID that is not the owner's
        /// is simply not in the answer.
        /// </summary>
        /// <exception cref="NotecardRecordException">The read failed.</exception>
        public virtual IReadOnlyCollection<InventoryItemBase> FindHeldItems(UUID owner, IReadOnlyCollection<UUID> itemIds)
        {
            if (itemIds == null || itemIds.Count == 0)
                return Array.Empty<InventoryItemBase>();

            Dictionary<string, object> parms = new Dictionary<string, object> { ["?owner"] = owner.ToString() };
            List<string> markers = new List<string>();
            int n = 0;
            foreach (UUID id in itemIds)
            {
                string marker = "?i" + n++;
                parms[marker] = id.ToString();
                markers.Add(marker);
            }

            return Guard("read the items a saver holds", () =>
            {
                List<InventoryItemBase> items = new List<InventoryItemBase>();
                using (ISimpleDB conn = m_connections.GetConnection())
                {
                    foreach (Dictionary<string, string> row in conn.QueryWithResults(
                        "SELECT inventoryID, avatarID, assetID, assetType, invType, inventoryBasePermissions, inventoryCurrentPermissions, inventoryNextPermissions, flags, "
                        + "inventoryName, inventoryDescription, creatorID FROM inventoryitems WHERE avatarID = ?owner AND inventoryID IN (" + string.Join(", ", markers) + ")", parms))
                    {
                        if (!UUID.TryParse(Get(row, "inventoryID"), out UUID id))
                            continue;
                        UUID.TryParse(Get(row, "assetID"), out UUID asset);
                        items.Add(new InventoryItemBase
                        {
                            ID = id, Owner = owner, AssetID = asset, AssetType = Int(row, "assetType"), InvType = Int(row, "invType"),
                            BasePermissions = Mask(row, "inventoryBasePermissions"), CurrentPermissions = Mask(row, "inventoryCurrentPermissions"),
                            NextPermissions = Mask(row, "inventoryNextPermissions"), Flags = Mask(row, "flags"),
                            Name = Get(row, "inventoryName"), Description = Get(row, "inventoryDescription"), CreatorId = Get(row, "creatorID"),
                        });
                    }
                }

                return (IReadOnlyCollection<InventoryItemBase>)items;
            });
        }

        /// <summary>The rows of a notecard asset: what rule (b) carries into the notecard that replaces it. Empty when it has none (or was never recorded).</summary>
        /// <exception cref="NotecardRecordException">The read failed.</exception>
        public virtual IReadOnlyList<NotecardEmbeddedRow> RowsOf(UUID notecardAsset)
        {
            return Guard("read the rows of a notecard", () =>
            {
                using (ISimpleDB conn = m_connections.GetConnection())
                {
                    return (IReadOnlyList<NotecardEmbeddedRow>)conn.QueryWithResults("SELECT " + RowColumns + " FROM notecard_embedded WHERE notecard_asset = ?a",
                        new Dictionary<string, object> { ["?a"] = notecardAsset.ToString() }).Select(ToRow).Where(r => r != null).ToList();
                }
            });
        }

        /// <summary>
        /// Writes the record of one save in one transaction, each row with <c>INSERT IGNORE</c> so that a retry writes the same rows: the checked row (unless
        /// <paramref name="markChecked"/> is false, for the rows a later step adds to an asset already checked at upload) and the accepted rows. The write is
        /// read back inside the transaction: an ignored error is not a stored row.
        /// </summary>
        /// <exception cref="NotecardRecordException">The write did not complete; nothing of it is stored.</exception>
        public virtual void Record(UUID notecardAsset, UUID saver, int embeddedCount, IReadOnlyCollection<NotecardEmbeddedRow> accepted, bool markChecked = true)
        {
            Guard("write the record of a notecard", () =>
            {
                using (ISimpleDB conn = m_connections.GetConnection())
                using (ITransaction transaction = conn.BeginTransaction())
                {
                    Dictionary<string, object> asset = new Dictionary<string, object> { ["?a"] = notecardAsset.ToString() };

                    if (markChecked)
                    {
                        conn.QueryNoResults("INSERT IGNORE INTO notecard_checked (notecard_asset, saver_id, checked_at, embedded_count, accepted_count) "
                            + "VALUES (?a, ?s, UNIX_TIMESTAMP(), ?e, ?c)",
                            new Dictionary<string, object> { ["?a"] = notecardAsset.ToString(), ["?s"] = saver.ToString(), ["?e"] = embeddedCount, ["?c"] = accepted.Count });
                    }

                    foreach (NotecardEmbeddedRow row in accepted)
                        InsertRow(conn, notecardAsset, row);

                    if (markChecked && conn.QueryWithResults("SELECT notecard_asset FROM notecard_checked WHERE notecard_asset = ?a", asset).Count == 0)
                        throw new InvalidOperationException("The checked row was not stored.");
                    if (accepted.Count > 0 && Convert.ToInt32(conn.QueryWithResults("SELECT COUNT(*) AS n FROM notecard_embedded WHERE notecard_asset = ?a", asset)[0]["n"], CultureInfo.InvariantCulture) < accepted.Select(r => r.ItemId).Distinct().Count())
                        throw new InvalidOperationException("The rows were not stored.");

                    transaction.Commit();
                }

                return 0;
            });
        }

        /// <summary>The answer a copy needs: the row for this item of this notecard asset, else whether the asset was checked when it was saved.</summary>
        /// <exception cref="NotecardRecordException">The read failed: the caller refuses and says to try again later (never "legacy").</exception>
        public virtual NotecardFind Find(UUID notecardAsset, UUID itemId)
        {
            return Guard("find an item of a notecard", () =>
            {
                using (ISimpleDB conn = m_connections.GetConnection())
                {
                    List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT " + RowColumns + " FROM notecard_embedded WHERE notecard_asset = ?a AND item_id = ?i",
                        new Dictionary<string, object> { ["?a"] = notecardAsset.ToString(), ["?i"] = itemId.ToString() });
                    NotecardEmbeddedRow row = rows.Count > 0 ? ToRow(rows[0]) : null;
                    if (row != null)
                        return new NotecardFind { Kind = NotecardFindKind.Accepted, Row = row };

                    bool wasChecked = conn.QueryWithResults("SELECT notecard_asset FROM notecard_checked WHERE notecard_asset = ?a",
                        new Dictionary<string, object> { ["?a"] = notecardAsset.ToString() }).Count > 0;
                    return new NotecardFind { Kind = wasChecked ? NotecardFindKind.NotAccepted : NotecardFindKind.Legacy };
                }
            });
        }

        /// <summary>
        /// Writes the row of an item bridged from a notecard saved before the record existed (<c>source</c> 2); the first writer wins, a second is ignored.
        /// No checked row: the notecard stays legacy for its other items.
        /// </summary>
        /// <exception cref="NotecardRecordException">The write failed (the caller logs it and goes on: the copy was made under the check the row would record).</exception>
        public virtual void RecordBridged(UUID notecardAsset, NotecardEmbeddedRow row)
        {
            Guard("write a bridged row of a notecard", () =>
            {
                using (ISimpleDB conn = m_connections.GetConnection())
                    InsertRow(conn, notecardAsset, row);
                return 0;
            });
        }

        /// <summary>
        /// Rule (b) for a save the region never sees (an AISv3 update that names an upload, ADR inventory/0004 decision 3): the rows of the notecard asset an item
        /// replaces are carried to the asset that replaces it, each as it is (its saver, masks and source), with <c>INSERT IGNORE</c> so that a retry or a row the
        /// region already wrote for the new asset changes nothing. Nothing is written when the replaced asset has no rows.
        /// </summary>
        /// <exception cref="NotecardRecordException">The write did not complete; nothing of it is stored.</exception>
        public virtual void CarryRows(UUID fromNotecardAsset, UUID toNotecardAsset)
        {
            Guard("carry the rows of a notecard", () =>
            {
                using (ISimpleDB conn = m_connections.GetConnection())
                {
                    conn.QueryNoResults("INSERT IGNORE INTO notecard_embedded (notecard_asset, item_id, asset_id, asset_type, inv_type, flags, name, description, creator_id, saver_id, "
                        + "base_mask, current_mask, next_mask, source, created) SELECT ?to, item_id, asset_id, asset_type, inv_type, flags, name, description, creator_id, saver_id, "
                        + "base_mask, current_mask, next_mask, source, created FROM notecard_embedded WHERE notecard_asset = ?from",
                        new Dictionary<string, object> { ["?from"] = fromNotecardAsset.ToString(), ["?to"] = toNotecardAsset.ToString() });
                }

                return 0;
            });
        }

        private static void InsertRow(ISimpleDB conn, UUID notecardAsset, NotecardEmbeddedRow row)
        {
            conn.QueryNoResults("INSERT IGNORE INTO notecard_embedded (notecard_asset, item_id, asset_id, asset_type, inv_type, flags, name, description, creator_id, saver_id, "
                + "base_mask, current_mask, next_mask, source, created) VALUES (?a, ?i, ?asset, ?at, ?it, ?f, ?n, ?d, ?cr, ?s, ?b, ?c, ?x, ?src, UNIX_TIMESTAMP())",
                new Dictionary<string, object>
                {
                    ["?a"] = notecardAsset.ToString(), ["?i"] = row.ItemId.ToString(), ["?asset"] = row.AssetId.ToString(), ["?at"] = row.AssetType, ["?it"] = row.InvType,
                    ["?f"] = row.Flags, ["?n"] = Truncate(row.Name, 255), ["?d"] = Truncate(row.Description, 255), ["?cr"] = Truncate(row.CreatorId, 36),
                    ["?s"] = row.SaverId.ToString(), ["?b"] = row.BaseMask, ["?c"] = row.CurrentMask, ["?x"] = row.NextMask, ["?src"] = row.Source,
                });
        }

        private static string Truncate(string text, int length)
        {
            text = text ?? string.Empty;
            return text.Length <= length ? text : text.Substring(0, length);
        }

        private static NotecardEmbeddedRow ToRow(Dictionary<string, string> row)
        {
            if (!UUID.TryParse(Get(row, "item_id"), out UUID item) || !UUID.TryParse(Get(row, "asset_id"), out UUID asset) || !UUID.TryParse(Get(row, "saver_id"), out UUID saver))
                return null;
            return new NotecardEmbeddedRow
            {
                ItemId = item, AssetId = asset, AssetType = Int(row, "asset_type"), InvType = Int(row, "inv_type"), Flags = Mask(row, "flags"), Name = Get(row, "name"),
                Description = Get(row, "description"), CreatorId = Get(row, "creator_id"), SaverId = saver, BaseMask = Mask(row, "base_mask"), CurrentMask = Mask(row, "current_mask"),
                NextMask = Mask(row, "next_mask"), Source = Int(row, "source"),
            };
        }

        private static string Get(Dictionary<string, string> row, string column)
        {
            return row.TryGetValue(column, out string value) && value != null ? value : string.Empty;
        }

        private static int Int(Dictionary<string, string> row, string column)
        {
            return int.TryParse(Get(row, column), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
        }

        private static uint Mask(Dictionary<string, string> row, string column)
        {
            return uint.TryParse(Get(row, column), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint value) ? value : 0;
        }

        /// <summary>Runs a store call; any failure is logged once (what was being done, the exception's type and, for MySQL, its number and state) and becomes the one exception.</summary>
        private static T Guard<T>(string what, Func<T> work)
        {
            try
            {
                return work();
            }
            catch (MySqlException e)
            {
                m_log.ErrorFormat("[NOTECARD RECORD]: Could not {0}: MySQL error {1} state {2}.", what, e.Number, e.SqlState);
                throw new NotecardRecordException();
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[NOTECARD RECORD]: Could not {0}: {1}.", what, e.GetType().Name);
                throw new NotecardRecordException();
            }
        }
    }
}
