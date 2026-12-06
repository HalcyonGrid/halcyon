/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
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
using System.Linq;
using System.Reflection;
using log4net;
using LibreMetaverse;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Data.SimpleDB;
using System.Data;

namespace Halcyon.Data.Inventory.MySQL
{
    /// <summary>
    /// A MySQL interface for the inventory server
    /// </summary>
    public class MysqlStorageImpl
    {
        private static readonly ILog m_log
            = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        ConnectionFactory _connFactory;

        private string _connectString;

        public MysqlStorageImpl(string connStr)
        {
            _connectString = connStr;
            _connFactory = new ConnectionFactory("MySQL", _connectString);
        }

        public InventoryFolderBase findUserFolderForType(UUID owner, int typeId)
        {
            InventoryFolderBase rootFolder = getUserRootFolder(owner);
            if (typeId == 8)    // by convention, this means root folder
                return rootFolder;
            if (rootFolder == null)
                return null;    // no root, so nothing is "under the root"

            string query = "SELECT * FROM inventoryfolders WHERE agentID = ?agentId AND type = ?type and parentFolderId = ?parent;";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?agentId", owner);
            parms.Add("?type", typeId);
            parms.Add("?parent", rootFolder.ID);

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    using (IDataReader reader = conn.QueryAndUseReader(query, parms))
                    {
                        if (reader.Read())
                        {
                            // A null item (because something went wrong) breaks everything in the folder
                            InventoryFolderBase folder = readInventoryFolder(reader);
                            folder.Level = InventoryFolderBase.FolderLevel.TopLevel;
                            return folder;
                        }
                        else
                        {
                            // m_log.WarnFormat("[Inventory]: findUserFolderForType folder for type {0} not found.", typeId);
                            return null;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        /// <summary>
        /// Returns the folder info for the given folder, or null if one could not be found.
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="type"></param>
        /// <returns></returns>
        public InventoryFolderBase findFolder(UUID owner, UUID folderID)
        {
            string query = "SELECT * FROM inventoryfolders WHERE agentID = ?agentId AND folderId = ?folderId;";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?agentId", owner);
            parms.Add("?folderId", folderID);

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    using (IDataReader reader = conn.QueryAndUseReader(query, parms))
                    {
                        if (reader.Read())
                        {
                            // A null item (because something went wrong) breaks everything in the folder
                            return readInventoryFolder(reader);
                        }
                        else
                        {
                            m_log.WarnFormat("[Inventory]: findUserTopLevelFolderFor: No top-level folders.");
                            return null;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        /// <summary>
        /// Works its way up the parentage and returns the most top-level folder for the given folder, or null if one could not be found.
        /// </summary>
        /// <param name="userId"></param>
        /// <param name="type"></param>
        /// <returns></returns>
        public InventoryFolderBase findUserTopLevelFolderFor(UUID owner, UUID folderID)
        {
            InventoryFolderBase rootFolder = getUserRootFolder(owner);
            if (rootFolder == null)
                return null;
            if (folderID == rootFolder.ID)
                return rootFolder;

            InventoryFolderBase folder = findFolder(owner, folderID);
            while (folder != null) {
                InventoryFolderBase parentFolder = findFolder(owner, folder.ParentID);
                if (parentFolder == null) return null;

                if (parentFolder.ID == rootFolder.ID)
                {
                    folder.Level = InventoryFolderBase.FolderLevel.TopLevel;
                    return folder;
                }
                // walk up the parentage chain
                folder = findFolder(owner, folder.ParentID);
            }
            return null;    // top-level folder not found
        }

        /// <summary>
        /// Returns a list of items in a specified folder
        /// </summary>
        /// <param name="folderID">The folder to search</param>
        /// <returns>A list containing inventory items</returns>
        public List<InventoryItemBase> getInventoryInFolder(UUID folderID)
        {
            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {

                    string query = "SELECT * FROM inventoryitems WHERE parentFolderID = ?uuid";
                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    parms.Add("?uuid", folderID.ToString());

                    List<InventoryItemBase> items = new List<InventoryItemBase>();
                    using (IDataReader reader = conn.QueryAndUseReader(query, parms))
                    {
                        while (reader.Read())
                        {
                            // A null item (because something went wrong) breaks everything in the folder
                            InventoryItemBase item = readInventoryItem(reader);
                            if (item != null)
                            {
                                items.Add(item);
                            }
                        }
                    }
                    return items;
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }


        /// <summary>
        /// The user's folders with a zero parent and the folders directly under them, one query. Unlike the other
        /// reads here, a database failure is thrown, not logged and answered with null: the login repairs what it
        /// finds, and must not mistake "the database did not answer" for "this account has no root".
        /// </summary>
        public List<InventoryFolderBase> getRootAndTopLevelFolders(UUID user)
        {
            string query =
                "SELECT * FROM inventoryfolders WHERE agentID = ?uuid AND parentFolderID = ?zero " +
                "UNION ALL " +
                "SELECT c.* FROM inventoryfolders c WHERE c.agentID = ?uuid AND c.parentFolderID IN " +
                "(SELECT r.folderID FROM inventoryfolders r WHERE r.agentID = ?uuid AND r.parentFolderID = ?zero)";
            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?uuid", user.ToString());
            parms.Add("?zero", UUID.Zero.ToString());
            return readFolders(query, parms);
        }

        /// <summary>Every folder of the user. Throws on a database failure (see <see cref="getRootAndTopLevelFolders"/>).</summary>
        public List<InventoryFolderBase> getAllFolders(UUID user)
        {
            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?uuid", user.ToString());
            return readFolders("SELECT * FROM inventoryfolders WHERE agentID = ?uuid", parms);
        }

        private List<InventoryFolderBase> readFolders(string query, Dictionary<string, object> parms)
        {
            using (ISimpleDB conn = _connFactory.GetConnection())
            using (IDataReader reader = conn.QueryAndUseReader(query, parms))
            {
                List<InventoryFolderBase> folders = new List<InventoryFolderBase>();
                while (reader.Read())
                {
                    // A row that cannot be read is logged by readInventoryFolder; it is left out, not made null.
                    InventoryFolderBase folder = readInventoryFolder(reader);
                    if (folder != null)
                        folders.Add(folder);
                }
                return folders;
            }
        }

        /// <summary>
        /// The items in the given folders, a few hundred folders per query. Throws on a database failure (see
        /// <see cref="getRootAndTopLevelFolders"/>): the inventory service answers 503 rather than an empty folder.
        /// </summary>
        public List<InventoryItemBase> getItemsInFoldersOrThrow(IEnumerable<UUID> folderIds)
        {
            List<InventoryItemBase> items = new List<InventoryItemBase>();
            List<UUID> all = new List<UUID>(folderIds);
            const int batch = 500;
            using (ISimpleDB conn = _connFactory.GetConnection())
            {
                for (int start = 0; start < all.Count; start += batch)
                {
                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    List<string> names = new List<string>();
                    for (int i = start; i < Math.Min(all.Count, start + batch); i++)
                    {
                        string name = "?f" + (i - start);
                        names.Add(name);
                        parms.Add(name, all[i].ToString());
                    }

                    string query = "SELECT * FROM inventoryitems WHERE parentFolderID IN (" + String.Join(",", names) + ")";
                    using (IDataReader reader = conn.QueryAndUseReader(query, parms))
                    {
                        while (reader.Read())
                        {
                            InventoryItemBase item = readInventoryItem(reader);
                            if (item != null)
                                items.Add(item);
                        }
                    }
                }
            }
            return items;
        }

        /// <summary>
        /// The user's items whose folder does not exist, one query. Throws on a database failure (see
        /// <see cref="getRootAndTopLevelFolders"/>).
        /// </summary>
        public List<InventoryItemBase> getOrphanItems(UUID user)
        {
            string query =
                "SELECT i.* FROM inventoryitems i LEFT JOIN inventoryfolders f ON f.folderID = i.parentFolderID " +
                "WHERE i.avatarID = ?uuid AND f.folderID IS NULL";
            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?uuid", user.ToString());

            List<InventoryItemBase> items = new List<InventoryItemBase>();
            using (ISimpleDB conn = _connFactory.GetConnection())
            using (IDataReader reader = conn.QueryAndUseReader(query, parms))
            {
                while (reader.Read())
                {
                    InventoryItemBase item = readInventoryItem(reader);
                    if (item != null)
                        items.Add(item);
                }
            }
            return items;
        }

        /// <summary>Sets a folder's parent and nothing else. No rules: the login's repair of a damaged root.</summary>
        public void setFolderParent(UUID folderId, UUID parentId)
        {
            using (ISimpleDB conn = _connFactory.GetConnection())
            {
                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?folderID", folderId.ToString());
                parms.Add("?parentFolderID", parentId.ToString());
                conn.QueryNoResults("UPDATE inventoryfolders SET parentFolderID=?parentFolderID WHERE folderID=?folderID", parms);
            }
        }

        /// <summary>
        /// see <see cref="InventoryItemBase.getUserRootFolder"/>
        /// </summary>
        /// <param name="user">The user UUID</param>
        /// <returns></returns>
        public InventoryFolderBase getUserRootFolder(UUID user)
        {
            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {

                    string query = "SELECT * FROM inventoryfolders WHERE parentFolderID = ?zero AND agentID = ?uuid";
                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    parms.Add("?uuid", user.ToString());
                    parms.Add("?zero", UUID.Zero.ToString());

                    using (IDataReader reader = conn.QueryAndUseReader(query, parms))
                    {
                        List<InventoryFolderBase> items = new List<InventoryFolderBase>();
                        while (reader.Read())
                        {
                            InventoryFolderBase read = readInventoryFolder(reader);
                            if (read != null)
                                items.Add(read);
                        }

                        InventoryFolderBase rootFolder = null;

                        // There should only ever be one root folder for a user.  However, if there's more
                        // than one we'll simply use the first one rather than failing.  It would be even
                        // nicer to print some message to this effect, but this feels like it's too low a
                        // to put such a message out, and it's too minor right now to spare the time to
                        // suitably refactor.
                        if (items.Count > 0)
                        {
                            rootFolder = items[0];
                            rootFolder.Level = InventoryFolderBase.FolderLevel.Root;
                        }

                        // An account with no folder that has a zero parent has no root: null, not a NullReferenceException.
                        return rootFolder;
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        /// <summary>
        /// Return a list of folders in a users inventory contained within the specified folder.
        /// This method is only used in tests - in normal operation the user always have one,
        /// and only one, root folder.
        /// </summary>
        /// <param name="parentID">The folder to search</param>
        /// <returns>A list of inventory folders</returns>
        public List<InventoryFolderBase> getInventoryFolders(UUID parentID)
        {
            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    string query = "SELECT * FROM inventoryfolders WHERE parentFolderID = ?uuid";
                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    parms.Add("?uuid", parentID.ToString());

                    using (IDataReader reader = conn.QueryAndUseReader(query, parms))
                    {
                        List<InventoryFolderBase> items = new List<InventoryFolderBase>();
                        while (reader.Read())
                        {
                            InventoryFolderBase folder = readInventoryFolder(reader);
                            items.Add(folder);
                        }
                        return items;
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        /// <summary>
        /// Reads a one item from an SQL result
        /// </summary>
        /// <param name="reader">The SQL Result</param>
        /// <returns>the item read</returns>
        private static InventoryItemBase readInventoryItem(IDataReader reader)
        {
            try
            {
                InventoryItemBase item = new InventoryItemBase();

                // TODO: this is to handle a case where NULLs creep in there, which we are not sure is indemic to the system, or legacy.  It would be nice to live fix these.
                if (reader["creatorID"] == null)
                {
                    item.CreatorId = UUID.Zero.ToString();
                }
                else
                {
                    item.CreatorId = (string)reader["creatorID"];
                }

                // Be a bit safer in parsing these because the
                // database doesn't enforce them to be not null, and
                // the inventory still works if these are weird in the
                // db
                UUID Owner = UUID.Zero;
                UUID GroupID = UUID.Zero;
                UUID.TryParse(Convert.ToString(reader["avatarID"]), out Owner);
                UUID.TryParse(Convert.ToString(reader["groupID"]), out GroupID);
                item.Owner = Owner;
                item.GroupID = GroupID;

                // Rest of the parsing.  If these UUID's fail, we're dead anyway                
                item.ID = new UUID(Convert.ToString(reader["inventoryID"]));
                item.AssetID = new UUID(Convert.ToString(reader["assetID"]));
                item.AssetType = (int)reader["assetType"];
                item.Folder = new UUID(Convert.ToString(reader["parentFolderID"]));
                item.Name = (string)reader["inventoryName"];
                item.Description = (string)reader["inventoryDescription"];
                item.NextPermissions = (uint)reader["inventoryNextPermissions"];
                item.CurrentPermissions = (uint)reader["inventoryCurrentPermissions"];
                item.InvType = (int)reader["invType"];
                item.BasePermissions = (uint)reader["inventoryBasePermissions"];
                item.EveryOnePermissions = (uint)reader["inventoryEveryOnePermissions"];
                item.GroupPermissions = (uint)reader["inventoryGroupPermissions"];
                item.SalePrice = (int)reader["salePrice"];
                item.SaleType = Convert.ToByte(reader["saleType"]);
                item.CreationDate = (int)reader["creationDate"];
                item.GroupOwned = Convert.ToBoolean(reader["groupOwned"]);
                item.Flags = (uint)reader["flags"];

                return item;
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
            }

            return null;
        }

        /// <summary>
        /// Returns a specified inventory item
        /// </summary>
        /// <param name="item">The item to return</param>
        /// <returns>An inventory item</returns>
        public InventoryItemBase getInventoryItem(UUID itemID)
        {
            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {

                    string query = "SELECT * FROM inventoryitems WHERE inventoryID = ?uuid";
                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    parms.Add("?uuid", itemID.ToString());

                    using (IDataReader reader = conn.QueryAndUseReader(query, parms))
                    {
                        InventoryItemBase item = null;
                        if (reader.Read())
                            item = readInventoryItem(reader);

                        return item;
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
            }

            return null;
        }

        /// <summary>
        /// Returns a specified inventory item, null when there is none. Throws on a database failure or a row that cannot
        /// be read, where <see cref="getInventoryItem"/> logs it and answers null.
        /// </summary>
        public InventoryItemBase getInventoryItemOrThrow(UUID itemID)
        {
            using (ISimpleDB conn = _connFactory.GetConnection())
            {
                string query = "SELECT * FROM inventoryitems WHERE inventoryID = ?uuid";
                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?uuid", itemID.ToString());

                using (IDataReader reader = conn.QueryAndUseReader(query, parms))
                {
                    if (!reader.Read())
                        return null;

                    InventoryItemBase item = readInventoryItem(reader);
                    if (item == null)
                        throw new InvalidOperationException("The row of item " + itemID + " could not be read");
                    return item;
                }
            }
        }

        /// <summary>
        /// Reads a list of inventory folders returned by a query.
        /// </summary>
        /// <param name="reader">A MySQL Data Reader</param>
        /// <returns>A List containing inventory folders</returns>
        protected static InventoryFolderBase readInventoryFolder(IDataReader reader)
        {
            try
            {
                InventoryFolderBase folder = new InventoryFolderBase();
                folder.Owner = new UUID(Convert.ToString(reader["agentID"]));
                folder.ParentID = new UUID(Convert.ToString(reader["parentFolderID"]));
                folder.ID = new UUID(Convert.ToString(reader["folderID"]));
                folder.Name = (string)reader["folderName"];
                folder.Type = (short)reader["type"];
                folder.Version = Convert.ToInt32(reader["version"]);
                return folder;
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
            }
            return null;
        }

        /// <summary>
        /// Returns a specified inventory folder
        /// </summary>
        /// <param name="folder">The folder to return</param>
        /// <returns>A folder class</returns>
        public InventoryFolderBase getInventoryFolder(UUID folderID)
        {
            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {

                    string query = "SELECT * FROM inventoryfolders WHERE folderID = ?uuid";
                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    parms.Add("?uuid", folderID.ToString());

                    using (IDataReader reader = conn.QueryAndUseReader(query, parms))
                    {
                        if (reader.Read())
                        {
                            InventoryFolderBase folder = readInventoryFolder(reader);

                            return folder;
                        }
                        else
                        {
                            return null;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        private static Dictionary<string, object> ItemParameters(InventoryItemBase item)
        {
            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?inventoryID", item.ID.ToString());
            parms.Add("?assetID", item.AssetID.ToString());
            parms.Add("?assetType", item.AssetType.ToString());
            parms.Add("?parentFolderID", item.Folder.ToString());
            parms.Add("?avatarID", item.Owner.ToString());
            parms.Add("?inventoryName", item.Name);
            parms.Add("?inventoryDescription", item.Description);
            parms.Add("?inventoryNextPermissions", item.NextPermissions.ToString());
            parms.Add("?inventoryCurrentPermissions", item.CurrentPermissions.ToString());
            parms.Add("?invType", item.InvType);
            parms.Add("?creatorID", item.CreatorId);
            parms.Add("?inventoryBasePermissions", item.BasePermissions);
            parms.Add("?inventoryEveryOnePermissions", item.EveryOnePermissions);
            parms.Add("?inventoryGroupPermissions", item.GroupPermissions);
            parms.Add("?salePrice", item.SalePrice);
            parms.Add("?saleType", item.SaleType);
            parms.Add("?creationDate", item.CreationDate);
            parms.Add("?groupID", item.GroupID);
            parms.Add("?groupOwned", item.GroupOwned);
            parms.Add("?flags", item.Flags);
            return parms;
        }

        /// <summary>
        /// Runs a write and the version increments it makes in one transaction, so a change and the versions that record
        /// it are stored together or not at all. Returns the new version of each folder raised (ADR inventory/0002 point 8).
        /// A deadlock reruns the whole write (up to <see cref="MaxDeadlockAttempts"/> attempts). A write that still does not commit,
        /// or fails for any other reason, throws <see cref="InventoryWriteFailedException"/>: the fixed text and nothing else
        /// (handoff brief 36). The cause is logged once, here: the write's description (a verb and ids), the number of attempts,
        /// and for a MySQL error its type, number and state and never its message, which may quote SQL or data; any other
        /// exception is a bug of ours with no SQL in it and is logged whole. An empty result is not a failure: a write that has
        /// nothing to write (an item with no folder, a folder row that is gone) still returns no versions.
        /// A limit that cannot be removed: a connection that drops while the commit is on its way may have committed, so a throw
        /// means "did not report a commit", and a caller that must not lose something prefers a duplicate.
        /// </summary>
        private Dictionary<UUID, int> Write(string what, Action<ISimpleDB, Dictionary<UUID, int>> write)
        {
            Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using (ISimpleDB conn = _connFactory.GetConnection())
                    using (ITransaction transaction = conn.BeginTransaction())
                    {
                        write(conn, versions);
                        transaction.Commit();
                    }
                    return versions;
                }
                catch (MySqlConnector.MySqlException e) when (IsDeadlock(e) && attempt < MaxDeadlockAttempts)
                {
                    // Two writers (a region, a copy of the inventory service) took the same two folder rows in opposite
                    // orders, and MySQL rolled one of them back, all of it. The writer that lost runs the whole write again.
                    m_log.WarnFormat("[Inventory]: {0} was the deadlock victim (attempt {1}); running it again", what, attempt);
                    versions.Clear();
                    System.Threading.Thread.Sleep(Random.Shared.Next(5, 40) * attempt);
                }
                catch (Exception e)
                {
                    MySqlConnector.MySqlException mysql = e as MySqlConnector.MySqlException;
                    if (mysql != null)
                        m_log.ErrorFormat("[Inventory]: {0} failed after {1} attempt(s): {2}, error {3}, state {4}", what, attempt, mysql.GetType().Name, mysql.Number, mysql.SqlState);
                    else
                        m_log.ErrorFormat("[Inventory]: {0} failed after {1} attempt(s): {2}", what, attempt, e);
                    throw new InventoryWriteFailedException();
                }
            }
        }

        private const int MaxDeadlockAttempts = 8;

        private static bool IsDeadlock(MySqlConnector.MySqlException e)
        {
            // 1213, ER_LOCK_DEADLOCK.
            return e.Number == 1213 || (e.InnerException != null && e.InnerException.Message.Contains("deadlock", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Raises a folder's version by one and records the new value: the only way a version changes (ADR inventory/0002
        /// point 8). The increment is done by the database, so two writers (a region and the inventory service) cannot lose
        /// one, and <c>LAST_INSERT_ID(expr)</c> hands back this statement's value on this connection whatever other
        /// connections do. A zero ID, or a folder that does not exist, raises nothing.
        /// </summary>
        private static void IncrementFolderVersion(ISimpleDB conn, UUID folderId, Dictionary<UUID, int> versions)
        {
            if (folderId == UUID.Zero)
                return;

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?folderID", folderId.ToString());
            int matched = conn.QueryNoResults("UPDATE inventoryfolders SET version = LAST_INSERT_ID(version + 1) WHERE folderID = ?folderID", parms);
            if (matched == 0)
                return;

            using (IDataReader reader = conn.QueryAndUseReader("SELECT LAST_INSERT_ID()"))
            {
                if (reader.Read())
                    versions[folderId] = Convert.ToInt32(reader.GetValue(0));
            }
        }

        /// <summary>
        /// Raises several folders, in ascending order of ID whatever order the caller names them. Two writers that raise the
        /// same two folders (an item moved from A to B and another from B to A) would otherwise take the two rows in opposite
        /// orders, and MySQL would roll one of them back as a deadlock; in one order, the second waits for the first.
        /// </summary>
        private static void IncrementFolderVersions(ISimpleDB conn, Dictionary<UUID, int> versions, params UUID[] folders)
        {
            foreach (UUID folder in folders.OrderBy(f => f.ToString(), StringComparer.Ordinal))
                IncrementFolderVersion(conn, folder, versions);
        }

        /// <summary>The stored parent of a folder, locked for the rest of the transaction; null when the folder does not exist.</summary>
        private static UUID? LockFolderParent(ISimpleDB conn, UUID folderId)
        {
            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?folderID", folderId.ToString());
            using (IDataReader reader = conn.QueryAndUseReader("SELECT parentFolderID FROM inventoryfolders WHERE folderID = ?folderID FOR UPDATE", parms))
            {
                if (!reader.Read())
                    return null;
                return new UUID(Convert.ToString(reader["parentFolderID"]));
            }
        }

        /// <summary>The stored folder of an item, locked for the rest of the transaction; null when the item does not exist.</summary>
        private static UUID? LockItemFolder(ISimpleDB conn, UUID itemId)
        {
            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?inventoryID", itemId.ToString());
            using (IDataReader reader = conn.QueryAndUseReader("SELECT parentFolderID FROM inventoryitems WHERE inventoryID = ?inventoryID FOR UPDATE", parms))
            {
                if (!reader.Read())
                    return null;
                return new UUID(Convert.ToString(reader["parentFolderID"]));
            }
        }

        /// <summary>
        /// Adds a specified item to the database, and raises the version of its folder.
        /// </summary>
        /// <param name="item">The inventory item</param>
        /// <returns>The new version of each folder raised</returns>
        public Dictionary<UUID, int> addInventoryItem(InventoryItemBase item)
        {
            string query =
                "REPLACE INTO inventoryitems (inventoryID, assetID, assetType, parentFolderID, avatarID, inventoryName"
                    + ", inventoryDescription, inventoryNextPermissions, inventoryCurrentPermissions, invType"
                    + ", creatorID, inventoryBasePermissions, inventoryEveryOnePermissions, inventoryGroupPermissions, salePrice, saleType"
                    + ", creationDate, groupID, groupOwned, flags) VALUES ";
            query +=
                "(?inventoryID, ?assetID, ?assetType, ?parentFolderID, ?avatarID, ?inventoryName, ?inventoryDescription"
                    + ", ?inventoryNextPermissions, ?inventoryCurrentPermissions, ?invType, ?creatorID"
                    + ", ?inventoryBasePermissions, ?inventoryEveryOnePermissions, ?inventoryGroupPermissions, ?salePrice, ?saleType, ?creationDate"
                    + ", ?groupID, ?groupOwned, ?flags)";

            return Write("Adding item " + item.ID, (conn, versions) =>
            {
                conn.QueryNoResults(query, ItemParameters(item));
                IncrementFolderVersion(conn, item.Folder, versions);
            });
        }

        /// <summary>
        /// Updates the specified inventory item. When the item's folder changes (a move), the folder it left and the
        /// folder it entered are each raised once; otherwise its folder is raised once.
        /// </summary>
        /// <param name="item">Inventory item to update</param>
        /// <returns>The new version of each folder raised</returns>
        public Dictionary<UUID, int> updateInventoryItem(InventoryItemBase item)
        {
            string query =
                "UPDATE inventoryitems SET assetID=?assetID, assetType=?assetType, parentFolderID=?parentFolderID, "
                 + "avatarID=?avatarID, inventoryName=?inventoryName, inventoryDescription=?inventoryDescription, inventoryNextPermissions=?inventoryNextPermissions, "
                + "inventoryCurrentPermissions=?inventoryCurrentPermissions, invType=?invType, creatorID=?creatorID, inventoryBasePermissions=?inventoryBasePermissions, "
                + "inventoryEveryOnePermissions=?inventoryEveryOnePermissions, inventoryGroupPermissions=?inventoryGroupPermissions, salePrice=?salePrice, "
                + "saleType=?saleType, creationDate=?creationDate, groupID=?groupID, groupOwned=?groupOwned, flags=?flags "
                + "WHERE inventoryID=?inventoryID";

            return Write("Updating item " + item.ID, (conn, versions) =>
            {
                UUID? oldFolder = LockItemFolder(conn, item.ID);
                conn.QueryNoResults(query, ItemParameters(item));

                if (oldFolder.HasValue && oldFolder.Value != item.Folder)
                    IncrementFolderVersions(conn, versions, item.Folder, oldFolder.Value);
                else
                    IncrementFolderVersion(conn, item.Folder, versions);
            });
        }

        /// <summary>
        /// Changes an item in one transaction: its row is read <c>FOR UPDATE</c>, so every other writer of it (a region, a copy of
        /// the inventory service) waits, <paramref name="change"/> changes that copy, and the copy is written back with its folders
        /// raised (both, for a move). Nothing is written when the item does not exist or the change returns false; then the answer
        /// is null. The change may run more than once: a deadlock reruns the whole write.
        /// </summary>
        public Dictionary<UUID, int> modifyInventoryItem(UUID itemId, Func<InventoryItemBase, bool> change)
        {
            string query =
                "UPDATE inventoryitems SET assetID=?assetID, assetType=?assetType, parentFolderID=?parentFolderID, "
                 + "avatarID=?avatarID, inventoryName=?inventoryName, inventoryDescription=?inventoryDescription, inventoryNextPermissions=?inventoryNextPermissions, "
                + "inventoryCurrentPermissions=?inventoryCurrentPermissions, invType=?invType, creatorID=?creatorID, inventoryBasePermissions=?inventoryBasePermissions, "
                + "inventoryEveryOnePermissions=?inventoryEveryOnePermissions, inventoryGroupPermissions=?inventoryGroupPermissions, salePrice=?salePrice, "
                + "saleType=?saleType, creationDate=?creationDate, groupID=?groupID, groupOwned=?groupOwned, flags=?flags "
                + "WHERE inventoryID=?inventoryID";

            bool written = false;
            Dictionary<UUID, int> result = Write("Changing item " + itemId, (conn, versions) =>
            {
                written = false;
                Dictionary<string, object> key = new Dictionary<string, object>();
                key.Add("?uuid", itemId.ToString());

                InventoryItemBase item;
                using (IDataReader reader = conn.QueryAndUseReader("SELECT * FROM inventoryitems WHERE inventoryID = ?uuid FOR UPDATE", key))
                {
                    if (!reader.Read())
                        return;
                    item = readInventoryItem(reader);
                    if (item == null)
                        throw new InvalidOperationException("The row of item " + itemId + " could not be read");
                }

                UUID oldFolder = item.Folder;
                UUID owner = item.Owner;
                if (!change(item))
                    return;
                if (item.ID != itemId || item.Owner != owner)
                    throw new InvalidOperationException("A change of item " + itemId + " changed its ID or owner");

                conn.QueryNoResults(query, ItemParameters(item));
                if (oldFolder != item.Folder)
                    IncrementFolderVersions(conn, versions, item.Folder, oldFolder);
                else
                    IncrementFolderVersion(conn, item.Folder, versions);
                written = true;
            });
            return written ? result : null;
        }

        /// <summary>
        /// Moves an item: writes its folder and nothing else of the row, and raises the folder it left and the folder it entered.
        /// Nothing is written when the item does not exist.
        /// </summary>
        public Dictionary<UUID, int> moveInventoryItem(UUID itemId, UUID folderId)
        {
            return Write("Moving item " + itemId + " to folder " + folderId, (conn, versions) =>
            {
                UUID? oldFolder = LockItemFolder(conn, itemId);
                if (!oldFolder.HasValue)
                    return;

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?inventoryID", itemId.ToString());
                parms.Add("?parentFolderID", folderId.ToString());
                conn.QueryNoResults("UPDATE inventoryitems SET parentFolderID = ?parentFolderID WHERE inventoryID = ?inventoryID", parms);

                if (oldFolder.Value != folderId)
                    IncrementFolderVersions(conn, versions, folderId, oldFolder.Value);
                else
                    IncrementFolderVersion(conn, folderId, versions);
            });
        }

        /// <summary>
        /// Sets (or clears) the active flag, bit 0 of the flags, of a gesture item of <paramref name="ownerId"/>, and raises its folder.
        /// The row is found by its ID, its owner and the gesture asset type together, and only the flags column is written: an
        /// item of anyone else, or of another type, is not touched. False when no such item exists.
        /// </summary>
        public bool setGestureActive(UUID ownerId, UUID itemId, bool active)
        {
            bool found = false;
            Write((active ? "Activating" : "Deactivating") + " gesture " + itemId, (conn, versions) =>
            {
                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?inventoryID", itemId.ToString());
                parms.Add("?avatarID", ownerId.ToString());
                parms.Add("?assetType", (int)AssetType.Gesture);

                UUID folder;
                using (IDataReader reader = conn.QueryAndUseReader(
                    "SELECT parentFolderID FROM inventoryitems WHERE inventoryID = ?inventoryID AND avatarID = ?avatarID AND assetType = ?assetType FOR UPDATE", parms))
                {
                    found = reader.Read();
                    if (!found)
                        return;
                    folder = new UUID(Convert.ToString(reader["parentFolderID"]));
                }

                conn.QueryNoResults(active
                    ? "UPDATE inventoryitems SET flags = flags | 1 WHERE inventoryID = ?inventoryID"
                    : "UPDATE inventoryitems SET flags = flags & 4294967294 WHERE inventoryID = ?inventoryID", parms);
                IncrementFolderVersion(conn, folder, versions);
            });
            return found;
        }

        /// <summary>
        /// Detele the specified inventory item, and raises the version of its folder.
        /// </summary>
        /// <param name="item">The inventory item UUID to delete</param>
        /// <returns>The new version of each folder raised</returns>
        public Dictionary<UUID, int> deleteInventoryItem(InventoryItemBase item)
        {
            return Write("Deleting item " + item.ID, (conn, versions) =>
            {
                UUID? folder = LockItemFolder(conn, item.ID);

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?uuid", item.ID.ToString());
                conn.QueryNoResults("DELETE FROM inventoryitems WHERE inventoryID=?uuid", parms);

                IncrementFolderVersion(conn, folder ?? item.Folder, versions);
            });
        }

        /// <summary>
        /// Creates a new inventory folder with <c>INSERT</c>, so a create can never overwrite a folder that exists (it fails,
        /// and is logged, instead), and raises the version of its parent.
        /// </summary>
        /// <param name="folder">Folder to create</param>
        /// <returns>The new version of each folder raised</returns>
        public Dictionary<UUID, int> addInventoryFolder(InventoryFolderBase folder)
        {
            if (folder.ID == UUID.Zero)
            {
                // What the checked storage says, so the raw storage (the user server's skeleton, the account repair) behaves as it does.
                throw new InventoryRuleException("ZeroFolderId", String.Format("Not creating folder {0} for user {1}: {2}", folder.ID, folder.Owner, InventoryFolderRules.Describe(InventoryFolderRule.ZeroFolderId)));
            }

            string query =
                "INSERT INTO inventoryfolders (folderID, agentID, parentFolderID, folderName, type, version) VALUES ";
            query += "(?folderID, ?agentID, ?parentFolderID, ?folderName, ?type, ?version)";

            return Write("Adding folder " + folder.ID, (conn, versions) =>
            {
                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?folderID", folder.ID.ToString());
                parms.Add("?agentID", folder.Owner.ToString());
                parms.Add("?parentFolderID", folder.ParentID.ToString());
                parms.Add("?folderName", folder.Name);
                parms.Add("?type", (short)folder.Type);
                parms.Add("?version", folder.Version);

                conn.QueryNoResults(query, parms);

                IncrementFolderVersion(conn, folder.ParentID, versions);
            });
        }

        /// <summary>
        /// Updates an inventory folder: its name, type and parent, as the caller (the folder rules, through
        /// <c>CheckedInventoryStorage</c>) decided. The folder's own version is raised once; when its parent changes, the old
        /// and the new parent are raised once each, as for a move.
        /// </summary>
        /// <param name="folder">Folder to update</param>
        /// <returns>The new version of each folder raised</returns>
        public Dictionary<UUID, int> updateInventoryFolder(InventoryFolderBase folder)
        {
            string query =
                "UPDATE inventoryfolders SET folderName=?folderName, type=?type, parentFolderID=?parentFolderID WHERE folderID=?folderID";

            return Write("Updating folder " + folder.ID, (conn, versions) =>
            {
                UUID? oldParent = LockFolderParent(conn, folder.ID);
                if (!oldParent.HasValue)
                    return;

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?folderName", folder.Name);
                parms.Add("?type", (short)folder.Type);
                parms.Add("?parentFolderID", folder.ParentID.ToString());
                parms.Add("?folderID", folder.ID.ToString());

                conn.QueryNoResults(query, parms);

                if (oldParent.Value != folder.ParentID)
                    IncrementFolderVersions(conn, versions, folder.ID, oldParent.Value, folder.ParentID);
                else
                    IncrementFolderVersion(conn, folder.ID, versions);
            });
        }

        /// <summary>
        /// Changes a folder's name, type or parent in one transaction, as <see cref="modifyInventoryItem"/> changes an item: the row is
        /// read <c>FOR UPDATE</c>, <paramref name="change"/> changes that copy, and its name, type and parent are written; the folder is
        /// raised, and on a change of parent the old and new parents too. Null when the folder does not exist or the change returns false.
        /// </summary>
        public Dictionary<UUID, int> modifyInventoryFolder(UUID folderId, Func<InventoryFolderBase, bool> change)
        {
            bool written = false;
            Dictionary<UUID, int> result = Write("Changing folder " + folderId, (conn, versions) =>
            {
                written = false;
                Dictionary<string, object> key = new Dictionary<string, object>();
                key.Add("?folderID", folderId.ToString());

                InventoryFolderBase folder;
                using (IDataReader reader = conn.QueryAndUseReader("SELECT * FROM inventoryfolders WHERE folderID = ?folderID FOR UPDATE", key))
                {
                    if (!reader.Read())
                        return;
                    folder = readInventoryFolder(reader);
                    if (folder == null)
                        throw new InvalidOperationException("The row of folder " + folderId + " could not be read");
                }

                UUID oldParent = folder.ParentID;
                if (!change(folder))
                    return;

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?folderName", folder.Name);
                parms.Add("?type", (short)folder.Type);
                parms.Add("?parentFolderID", folder.ParentID.ToString());
                parms.Add("?folderID", folderId.ToString());
                conn.QueryNoResults("UPDATE inventoryfolders SET folderName=?folderName, type=?type, parentFolderID=?parentFolderID WHERE folderID=?folderID", parms);

                if (oldParent != folder.ParentID)
                    IncrementFolderVersions(conn, versions, folderId, oldParent, folder.ParentID);
                else
                    IncrementFolderVersion(conn, folderId, versions);
                written = true;
            });
            return written ? result : null;
        }

        /// <summary>
        /// Move an inventory folder. The folder it left and the folder it entered are each raised once.
        /// </summary>
        /// <param name="folder">Folder to move; its <c>ParentID</c> is set to <paramref name="parentId"/> when the move is stored</param>
        /// <returns>The new version of each folder raised</returns>
        public Dictionary<UUID, int> moveInventoryFolder(InventoryFolderBase folder, UUID parentId)
        {
            string query = "UPDATE inventoryfolders SET parentFolderID=?parentFolderID WHERE folderID=?folderID";

            Dictionary<UUID, int> result = Write("Moving folder " + folder.ID, (conn, versions) =>
            {
                UUID? oldParent = LockFolderParent(conn, folder.ID);
                if (!oldParent.HasValue)
                    return;

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?folderID", folder.ID.ToString());
                parms.Add("?parentFolderID", parentId.ToString());

                conn.QueryNoResults(query, parms);

                IncrementFolderVersions(conn, versions, oldParent.Value, parentId);
            });

            // A failed write threw above, so nothing is set for it. An empty result is a folder row that was gone: nothing changed.
            if (result.Count > 0)
                folder.ParentID = parentId;

            return result;
        }

        /// <summary>
        /// Append a list of all the child folders of a parent folder
        /// </summary>
        /// <param name="folders">list where folders will be appended</param>
        /// <param name="parentID">ID of parent</param>
        protected void getInventoryFolders(ref List<InventoryFolderBase> folders, UUID parentID)
        {
            List<InventoryFolderBase> subfolderList = getInventoryFolders(parentID);

            foreach (InventoryFolderBase f in subfolderList)
                folders.Add(f);
        }


        /// <summary>
        /// See IInventoryDataPlugin
        /// </summary>
        /// <param name="parentID"></param>
        /// <returns></returns>
        public List<InventoryFolderBase> getFolderHierarchy(UUID parentID)
        {
            /* Note: There are subtle changes between this implementation of getFolderHierarchy and the previous one
                 * - We will only need to hit the database twice instead of n times.
                 * - We assume the database is well-formed - no stranded/dangling folders, all folders in heirarchy owned
                 *   by the same person, each user only has 1 inventory heirarchy
                 * - The returned list is not ordered, instead of breadth-first ordered
               There are basically 2 usage cases for getFolderHeirarchy:
                 1) Getting the user's entire inventory heirarchy when they log in
                 2) Finding a subfolder heirarchy to delete when emptying the trash.
               This implementation will pull all inventory folders from the database, and then prune away any folder that
               is not part of the requested sub-heirarchy. The theory is that it is cheaper to make 1 request from the
               database than to make n requests. This pays off only if requested heirarchy is large.
               By making this choice, we are making the worst case better at the cost of making the best case worse.
               This way is generally better because we don't have to rebuild the connection/sql query per subfolder,
               even if we end up getting more data from the SQL server than we need.
                 - Francis
             */
            try
            {
                List<InventoryFolderBase> folders = new List<InventoryFolderBase>();
                Dictionary<UUID, List<InventoryFolderBase>> hashtable
                    = new Dictionary<UUID, List<InventoryFolderBase>>(); ;
                List<InventoryFolderBase> parentFolder = new List<InventoryFolderBase>();

                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    bool buildResultsFromHashTable = false;

                    /* Fetch the parent folder from the database to determine the agent ID, and if
                     * we're querying the root of the inventory folder tree */

                    string query = "SELECT * FROM inventoryfolders WHERE folderID = ?uuid";
                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    parms.Add("?uuid", parentID.ToString());

                    IDataReader reader;
                    using (reader = conn.QueryAndUseReader(query, parms))
                    {
                        while (reader.Read())          // Should be at most 1 result
                            parentFolder.Add(readInventoryFolder(reader));
                    }

                    if (parentFolder.Count >= 1)   // No result means parent folder does not exist
                    {
                        if (parentFolder[0].ParentID == UUID.Zero) // We are querying the root folder
                        {
                            /* Get all of the agent's folders from the database, put them in a list and return it */
                            parms.Clear();
                            query = "SELECT * FROM inventoryfolders WHERE agentID = ?uuid";
                            parms.Add("?uuid", parentFolder[0].Owner.ToString());

                            using (reader = conn.QueryAndUseReader(query, parms))
                            {
                                while (reader.Read())
                                {
                                    InventoryFolderBase curFolder = readInventoryFolder(reader);
                                    if (curFolder.ID != parentID) // Do not need to add the root node of the tree to the list
                                        folders.Add(curFolder);
                                }
                            }
                        } // if we are querying the root folder
                        else // else we are querying a subtree of the inventory folder tree
                        {
                            /* Get all of the agent's folders from the database, put them all in a hash table
                             * indexed by their parent ID */
                            parms.Clear();
                            query = "SELECT * FROM inventoryfolders WHERE agentID = ?uuid";
                            parms.Add("?uuid", parentFolder[0].Owner.ToString());

                            using (reader = conn.QueryAndUseReader(query, parms))
                            {
                                while (reader.Read())
                                {
                                    InventoryFolderBase curFolder = readInventoryFolder(reader);
                                    if (hashtable.ContainsKey(curFolder.ParentID))      // Current folder already has a sibling
                                        hashtable[curFolder.ParentID].Add(curFolder);   // append to sibling list
                                    else // else current folder has no known (yet) siblings
                                    {
                                        List<InventoryFolderBase> siblingList = new List<InventoryFolderBase>();
                                        siblingList.Add(curFolder);
                                        // Current folder has no known (yet) siblings
                                        hashtable.Add(curFolder.ParentID, siblingList);
                                    }
                                } // while more items to read from the database
                            }

                            // Set flag so we know we need to build the results from the hash table after
                            // we unlock the database
                            buildResultsFromHashTable = true;

                        } // else we are querying a subtree of the inventory folder tree
                    } // if folder parentID exists

                    if (buildResultsFromHashTable)
                    {
                        /* We have all of the user's folders stored in a hash table indexed by their parent ID
                         * and we need to return the requested subtree. We will build the requested subtree
                         * by performing a breadth-first-search on the hash table */
                        if (hashtable.ContainsKey(parentID))
                            folders.AddRange(hashtable[parentID]);
                        for (int i = 0; i < folders.Count; i++) // **Note: folders.Count is *not* static
                            if (hashtable.ContainsKey(folders[i].ID))
                                folders.AddRange(hashtable[folders[i].ID]);
                    }
                } // lock (database)
                return folders;
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        /// <summary>
        /// Delete a folder from database. Must be called from within a using{} block for the database connection.
        /// </summary>
        /// Passing in the connection allows for consolidation of the DB connections, important as this method is often called from an inner loop.
        /// <param name="folderID">the folder UUID</param>
        /// <param name="conn">the database connection</param>
        private void deleteOneFolder(ISimpleDB conn, InventoryFolderBase folder)
        {
            string query = "DELETE FROM inventoryfolders WHERE folderID=?uuid";
            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?uuid", folder.ID.ToString());

            conn.QueryNoResults(query, parms);

            // As the callers of this function will increment the version, there's no need to do so here.
        }

        /// <summary>
        /// Delete all subfolders and items in a folder. Must be called from within a using{} block for the database connection.
        /// </summary>
        /// Passing in the connection allows for consolidation of the DB connections, important as this method is often called from an inner loop.
        /// <param name="folderID">the folder UUID</param>
        /// <param name="conn">the database connection</param>
        private void deleteFolderContents(ISimpleDB conn, UUID folderID)
        {
            // Get a flattened list of all subfolders.
            List<InventoryFolderBase> subFolders = getFolderHierarchy(folderID);

            // Delete all sub-folders
            foreach (InventoryFolderBase f in subFolders)
            {
                deleteFolderContents(conn, f.ID); // Recurse!
                deleteOneFolder(conn, f);
            }

            // Delete the actual items in this folder.
            string query = "DELETE FROM inventoryitems WHERE parentFolderID=?uuid";
            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?uuid", folderID.ToString());

            conn.QueryNoResults(query, parms);

            // As the callers of this function will increment the version, there's no need to do so here where this is most often ceing called from an inner loop!
        }

        /// <summary>
        /// Delete all subfolders and items in a folder, and raises the folder's version.
        /// </summary>
        /// <param name="folderID">the folder UUID</param>
        /// <returns>The new version of each folder raised</returns>
        public Dictionary<UUID, int> deleteFolderContents(UUID folderID)
        {
            // One transaction: it'd be bad to have a partial delete of the tree!
            return Write("Purging the contents of folder " + folderID, (conn, versions) =>
            {
                deleteFolderContents(conn, folderID);
                IncrementFolderVersion(conn, folderID, versions);
            });
        }

        /// <summary>
        /// Deletes an inventory folder and everything in it, and raises the version of its parent.
        /// </summary>
        /// <param name="folderId">Id of folder to delete</param>
        /// <returns>The new version of each folder raised</returns>
        public Dictionary<UUID, int> deleteInventoryFolder(InventoryFolderBase folder)
        {
            // Get a flattened list of all subfolders.
            List<InventoryFolderBase> subFolders = getFolderHierarchy(folder.ID);
            if (subFolders == null)
            {
                // The hierarchy could not be read (getFolderHierarchy logged why): purging with a list that is not there would
                // delete the folder and leave what is under it. Nothing is written.
                m_log.ErrorFormat("[Inventory]: Purging folder {0} failed: its subfolders could not be read", folder.ID);
                throw new InventoryWriteFailedException();
            }

            // One transaction: it'd be bad to have a partial delete of the tree!
            return Write("Purging folder " + folder.ID, (conn, versions) =>
            {
                UUID? parent = LockFolderParent(conn, folder.ID);

                // Since the DB doesn't currently have foreign key constraints the order of delete ops doean't matter, 
                //  however it's better practice to remove the contents and then remove the folder itself.

                // Delete all sub-folders
                foreach (InventoryFolderBase f in subFolders)
                {
                    deleteFolderContents(conn, f.ID);
                    deleteOneFolder(conn, f);
                }

                // Delete the actual row
                deleteFolderContents(conn, folder.ID);
                deleteOneFolder(conn, folder);

                // Increment the version of the parent of the purged folder.
                IncrementFolderVersion(conn, parent ?? folder.ParentID, versions);
            });
        }

        public List<InventoryItemBase> fetchActiveGestures(UUID avatarID)
        {
            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    string query = "SELECT * FROM inventoryitems WHERE avatarId = ?uuid AND assetType = ?type and flags & 1";
                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    parms.Add("?uuid", avatarID.ToString());
                    parms.Add("?type", (int)AssetType.Gesture);

                    using (IDataReader result = conn.QueryAndUseReader(query, parms))
                    {
                        List<InventoryItemBase> list = new List<InventoryItemBase>();
                        while (result.Read())
                        {
                            InventoryItemBase item = readInventoryItem(result);
                            if (item != null)
                                list.Add(item);
                        }

                        return list;
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return new List<InventoryItemBase>();
            }
        }

    }
}
