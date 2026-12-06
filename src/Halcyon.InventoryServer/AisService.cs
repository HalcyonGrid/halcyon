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
using System.Linq;
using System.Reflection;
using log4net;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;

namespace Halcyon.InventoryServer
{
    /// <summary>An AISv3 answer: the HTTP status and the LLSD body.</summary>
    public sealed class AisResult
    {
        public int Status { get; }
        public OSD Body { get; }

        public AisResult(int status, OSD body)
        {
            Status = status;
            Body = body;
        }

        public static AisResult Ok(OSDMap body) { return new AisResult(200, body); }

        public static AisResult Error(int status, string message)
        {
            return new AisResult(status, new OSDMap { ["error"] = OSD.FromInteger(status), ["message"] = OSD.FromString(message) });
        }

        /// <summary>A refusal that carries the object as stored, so the viewer's copy is corrected (ADR inventory/0002 point 3).</summary>
        public static AisResult Refused(int status, string message, OSDMap stored)
        {
            stored["error"] = OSD.FromInteger(status);
            stored["message"] = OSD.FromString(message);
            return new AisResult(status, stored);
        }
    }

    /// <summary>One AISv3 request, as <see cref="AisEndpoints"/> parsed it.</summary>
    public sealed class AisRequest
    {
        public string Method { get; set; }
        public UUID AgentId { get; set; }
        public UUID SecureSessionId { get; set; }

        /// <summary>True for <c>LibraryAPIv3</c>, false for <c>InventoryAPIv3</c>.</summary>
        public bool Library { get; set; }

        /// <summary>The path below the capability's name, split on '/': <c>category/{id}/children</c> and so on.</summary>
        public IReadOnlyList<string> Path { get; set; } = Array.Empty<string>();

        public IReadOnlyDictionary<string, string> Query { get; set; } = new Dictionary<string, string>();

        /// <summary>The LLSD body, or null when there was none.</summary>
        public OSD Body { get; set; }

        /// <summary>The <c>Destination</c> header of a <c>COPY</c>.</summary>
        public string Destination { get; set; }
    }

    /// <summary>
    /// AISv3 for the requests the target viewers make (ADR inventory/0002 points 2, 3, 9 and 10;
    /// docs/inventory/inventory-service-survey.md section 1; the wire contract is docs/inventory/api.md). Every request acts
    /// as the capability's agent. Every write goes through <see cref="ICheckedInventoryStorage"/>, whose folder rules
    /// (<see cref="InventoryFolderRules"/>) decide every folder create, update, move, remove and purge; item updates are
    /// decided by <see cref="InventoryItemRules"/>, with "worn" read from the stored attachment list. A write reports the
    /// versions its own increments returned (<c>_updated_category_versions</c>). A write the store did not complete throws
    /// <see cref="InventoryWriteFailedException"/> (docs/inventory/write-failures.md) and is answered 503 with a fixed body; a write
    /// that raised no folder it must have raised (a folder removed between the check and the write) is answered 503 too.
    /// A request that makes several store calls is not rolled back when a later one fails: each completed call is a whole,
    /// versioned change, and the 503 tells the viewer to refetch.
    ///
    /// The agent's own capability (<c>InventoryAPIv3</c>) also reads the library, and only reads it: a GET of a library folder or item
    /// is answered from the library, any other verb against a library ID is 403, and nothing of another agent's inventory is reachable
    /// (Firestorm asks this capability for library folders, because its choice of capability tests for Second Life's library owner).
    ///
    /// Not served, because no target viewer makes them: <c>/category/{id}/categories</c>, <c>COPY</c> within the
    /// inventory, creating items (as opposed to folders and links), and the Trash shortcut's writes beyond the aliases.
    /// </summary>
    public sealed class AisService
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The deepest fetch served; what the viewers ask for at most (<c>MAX_FOLDER_DEPTH_REQUEST</c>).</summary>
        public const int MaxDepth = 50;

        private readonly ICheckedInventoryStorage m_storage;
        private readonly InventoryFolderImpl m_library;
        private readonly Func<UUID, ICollection<UUID>> m_wornItems;
        private readonly Func<UUID, UUID, bool> m_isGroupMember;
        private readonly int m_maxObjects;
        private readonly MySQLNotecardRecords m_notecards;

        /// <param name="storage">The checked inventory storage.</param>
        /// <param name="library">The library, or null for none.</param>
        /// <param name="wornItems">The item IDs an agent's stored attachment list names (<c>avatarattachments</c>). Throws when it cannot be read.</param>
        /// <param name="maxObjects">The most folders, items and links one fetch answers; more is 403, and the viewer asks again with less depth.</param>
        /// <param name="isGroupMember">
        /// Whether an agent is in a group, from the group data in the core database (<see cref="GroupMembership"/>): asked only when an item
        /// update sets a group other than the stored one, or the group-owned flag, and never cached. It throws when it cannot tell, and the
        /// update is then refused with 503. With none (null) a change to another group is not made: the stored group is kept.
        /// </param>
        /// <param name="notecardRecords">
        /// The record of the items embedded in notecards (core upgrade 14): an update that sets a notecard item's asset from an upload carries the rows of the asset it
        /// replaces to the new one (ADR inventory/0004 decision 3, rule (b)), and an update whose rows cannot be carried is not applied. Null: none is carried
        /// (a process with no record).
        /// </param>
        public AisService(ICheckedInventoryStorage storage, InventoryFolderImpl library, Func<UUID, ICollection<UUID>> wornItems, int maxObjects,
            Func<UUID, UUID, bool> isGroupMember = null, MySQLNotecardRecords notecardRecords = null)
        {
            m_notecards = notecardRecords;
            m_storage = storage ?? throw new ArgumentNullException(nameof(storage));
            m_library = library;
            m_wornItems = wornItems ?? (agent => Array.Empty<UUID>());
            m_isGroupMember = isGroupMember;
            m_maxObjects = maxObjects;
        }

        /// <summary>
        /// Answers one request. A refusal is 404 or 403; a write the store did not complete is 503 here. Throws only for a store
        /// that cannot be read, which the caller answers 503.
        /// </summary>
        public AisResult Handle(AisRequest request)
        {
            IReadOnlyList<string> path = request.Path;
            string method = request.Method.ToUpperInvariant();

            try
            {
                if (path.Count == 1 && path[0] == "orphans" && method == "GET" && !request.Library)
                    return FetchOrphans(request);

                if (path.Count == 2 && path[0] == "item")
                {
                    UUID itemId;
                    if (!UUID.TryParse(path[1], out itemId))
                        return AisResult.Error(400, "Not an item ID: " + path[1]);

                    if (method == "GET")
                        return FetchItem(request, itemId);
                    if (request.Library || IsLibraryItem(itemId))
                        return AisResult.Error(403, "The library cannot be changed.");
                    if (method == "PATCH")
                        return UpdateItem(request, itemId);
                    if (method == "DELETE")
                        return RemoveItem(request, itemId);
                    return AisResult.Error(405, method + " is not served on an item.");
                }

                if (path.Count >= 2 && path.Count <= 3 && path[0] == "category")
                {
                    string sub = path.Count == 3 ? path[2] : null;
                    if (sub != null && sub != "children" && sub != "links")
                        return AisResult.Error(404, "Not served: /category/{id}/" + sub);

                    // A library folder asked of the agent's own capability is answered from the library, read-only: Firestorm asks
                    // InventoryAPIv3 for every folder whose owner is not Second Life's library owner, and Halcyon's library has another.
                    UUID folderId;
                    bool libraryFolder = !request.Library && UUID.TryParse(path[1], out folderId) && LibraryTree().Folders.ContainsKey(folderId);
                    if (libraryFolder && method != "GET")
                        return AisResult.Error(403, "The library cannot be changed.");

                    FolderTree tree = request.Library || libraryFolder ? LibraryTree() : InventoryTree(request.AgentId);
                    InventoryFolderBase folder = tree.Resolve(path[1]);

                    if (method == "GET")
                    {
                        if (folder == null)
                            return AisResult.Error(404, "No such folder: " + path[1]);
                        return sub == "links" ? FetchLinks(request, tree, folder) : FetchChildren(request, tree, folder);
                    }

                    if (request.Library)
                    {
                        if (method == "COPY" && sub == null)
                            return CopyLibraryFolder(request, tree, folder, path[1]);
                        return AisResult.Error(403, "The library cannot be changed.");
                    }

                    switch (method)
                    {
                        case "POST":
                            if (sub == null)
                                return folder == null ? AisResult.Error(404, "No such folder: " + path[1]) : Create(request, folder);
                            break;
                        case "PUT":
                            if (sub == "links")
                                return folder == null ? AisResult.Error(404, "No such folder: " + path[1]) : SlamLinks(request, folder);
                            break;
                        case "PATCH":
                            if (sub == null)
                                return folder == null ? AisResult.Error(404, "No such folder: " + path[1]) : UpdateFolder(request, folder);
                            break;
                        case "DELETE":
                            if (sub == null)
                                return folder == null ? AisResult.Error(410, "The folder is already gone: " + path[1]) : RemoveFolder(request, tree, folder);
                            if (sub == "children")
                                return folder == null ? AisResult.Error(404, "No such folder: " + path[1]) : PurgeChildren(request, tree, folder);
                            break;
                    }
                    return AisResult.Error(405, method + " is not served on /category/{id}" + (sub == null ? "" : "/" + sub) + ".");
                }

                return AisResult.Error(404, "Not served: /" + String.Join("/", path));
            }
            catch (InventoryObjectMissingException e)
            {
                return AisResult.Error(404, e.Message);
            }
            catch (InventorySecurityException e)
            {
                m_log.WarnFormat("[AIS]: Refused for {0}: {1}", request.AgentId, e.Message);
                return AisResult.Error(403, e.Message);
            }
            catch (InventoryRuleException e)
            {
                return AisResult.Error(403, e.Message);
            }
            catch (InventoryWriteFailedException)
            {
                // A write the store did not complete (the storage logged the cause once). Only a write: a failed read is a plain
                // InventoryStorageException, goes up to the endpoint, which logs the whole exception and answers 503 "could not be
                // reached". 503, not 500: 500 is a bug in the service, and this is the temporary condition ADR inventory/0002
                // points 10 and 11 name. The body says nothing of the store.
                m_log.ErrorFormat("[AIS]: A write for {0} was not completed by the inventory store", request.AgentId);
                return AisResult.Error(503, WriteNotCompleted);
            }
            catch (MalformedRequest e)
            {
                return AisResult.Error(400, e.Message);
            }
        }

        private sealed class MalformedRequest : Exception
        {
            public MalformedRequest(string message) : base(message) { }
        }

        /// <summary>The body of a 503 for a write the store did not complete; fixed, so it carries nothing of the store.</summary>
        private const string WriteNotCompleted = "The inventory store did not complete the change.";

        /// <summary>The body of a 503 for an update whose group the service could not check; fixed.</summary>
        private const string GroupNotVerified = "The group membership could not be checked. Try again.";

        /// <summary>The membership source threw: carries the group asked about, and the cause (never put in a log line or an answer).</summary>
        private sealed class GroupLookupFailed : Exception
        {
            public readonly UUID Group;

            public GroupLookupFailed(UUID group, Exception cause) : base("The group membership lookup failed.", cause)
            {
                Group = group;
            }
        }

        /// <summary>
        /// The membership test one update gives the rules: asks the source as the request's agent (never as a name or an id from the
        /// request body), at most once for each group, and turns any failure into <see cref="GroupLookupFailed"/>. Null with no source.
        /// </summary>
        private Func<UUID, bool> GroupTest(UUID agentId)
        {
            if (m_isGroupMember == null)
                return null;

            Dictionary<UUID, bool> answers = new Dictionary<UUID, bool>();
            return group =>
            {
                bool member;
                if (answers.TryGetValue(group, out member))
                    return member;
                try
                {
                    member = m_isGroupMember(agentId, group);
                }
                catch (Exception e)
                {
                    throw new GroupLookupFailed(group, e);
                }
                answers[group] = member;
                return member;
            };
        }

        /// <summary>The store did not report the increment a write must make (a folder gone since the check): the write did nothing.</summary>
        private sealed class WriteFailed : Exception
        {
            public WriteFailed(string message) : base(message) { }
        }

        // ---- the folder tree a request reads ----

        /// <summary>
        /// The folders of one agent (or the library), indexed by parent, and the items of the folders loaded: what a fetch
        /// renders. An agent's folders are read in one query and their items in a few, whatever the depth.
        /// </summary>
        private sealed class FolderTree
        {
            public readonly Dictionary<UUID, InventoryFolderBase> Folders = new Dictionary<UUID, InventoryFolderBase>();
            public readonly Dictionary<UUID, List<InventoryFolderBase>> Children = new Dictionary<UUID, List<InventoryFolderBase>>();
            public readonly Dictionary<UUID, List<InventoryItemBase>> Items = new Dictionary<UUID, List<InventoryItemBase>>();
            public readonly Dictionary<UUID, InventoryItemBase> ItemsById = new Dictionary<UUID, InventoryItemBase>();
            public InventoryFolderBase Root;

            /// <summary>Loads the items of these folders, when they are not loaded already.</summary>
            public Action<IEnumerable<UUID>> LoadItems;

            /// <summary>Finds an item that is not in the loaded folders (a link's target), or null.</summary>
            public Func<UUID, InventoryItemBase> FindItem;

            public void Add(InventoryFolderBase folder)
            {
                Folders[folder.ID] = folder;
                List<InventoryFolderBase> siblings;
                if (!Children.TryGetValue(folder.ParentID, out siblings))
                    Children[folder.ParentID] = siblings = new List<InventoryFolderBase>();
                siblings.Add(folder);
            }

            public IReadOnlyList<InventoryFolderBase> ChildrenOf(UUID id)
            {
                List<InventoryFolderBase> children;
                return Children.TryGetValue(id, out children) ? (IReadOnlyList<InventoryFolderBase>)children : Array.Empty<InventoryFolderBase>();
            }

            public IReadOnlyList<InventoryItemBase> ItemsOf(UUID id)
            {
                List<InventoryItemBase> items;
                return Items.TryGetValue(id, out items) ? (IReadOnlyList<InventoryItemBase>)items : Array.Empty<InventoryItemBase>();
            }

            /// <summary>A folder by ID, or by the aliases AIS has: root, current (the current outfit), trash, lost_and_found.</summary>
            public InventoryFolderBase Resolve(string idOrAlias)
            {
                UUID id;
                if (UUID.TryParse(idOrAlias, out id))
                {
                    InventoryFolderBase folder;
                    return Folders.TryGetValue(id, out folder) ? folder : null;
                }

                switch (idOrAlias)
                {
                    case "root": return Root;
                    case "current": return SystemFolder(FolderType.CurrentOutfit);
                    case "trash": return SystemFolder(FolderType.Trash);
                    case "lost_and_found": return SystemFolder(FolderType.LostAndFound);
                    default: return null;
                }
            }

            private InventoryFolderBase SystemFolder(FolderType type)
            {
                if (Root == null)
                    return null;
                return ChildrenOf(Root.ID).FirstOrDefault(f => f.Type == (short)type);
            }

            /// <summary>The folder and every folder below it, the folder first. Stops at a loop in the data.</summary>
            public List<InventoryFolderBase> Subtree(InventoryFolderBase top)
            {
                List<InventoryFolderBase> result = new List<InventoryFolderBase> { top };
                HashSet<UUID> seen = new HashSet<UUID> { top.ID };
                for (int i = 0; i < result.Count; i++)
                {
                    foreach (InventoryFolderBase child in ChildrenOf(result[i].ID))
                    {
                        if (seen.Add(child.ID))
                            result.Add(child);
                    }
                }
                return result;
            }
        }

        private FolderTree InventoryTree(UUID agentId)
        {
            FolderTree tree = new FolderTree();
            foreach (InventoryFolderBase folder in m_storage.GetAllFolders(agentId))
            {
                if (folder.Owner == agentId)
                    tree.Add(folder);
            }

            // The root: the zero-parent folder of the root's type, or any zero-parent folder (the login repairs the rest).
            List<InventoryFolderBase> tops = tree.ChildrenOf(UUID.Zero).ToList();
            tree.Root = tops.FirstOrDefault(f => f.Type == (short)FolderType.Root) ?? tops.FirstOrDefault();

            tree.LoadItems = ids =>
            {
                List<UUID> wanted = ids.Where(id => !tree.Items.ContainsKey(id)).Distinct().ToList();
                if (wanted.Count == 0)
                    return;
                foreach (UUID id in wanted)
                    tree.Items[id] = new List<InventoryItemBase>();
                foreach (InventoryItemBase item in m_storage.GetItemsInFolders(agentId, wanted))
                {
                    List<InventoryItemBase> list;
                    if (tree.Items.TryGetValue(item.Folder, out list))
                    {
                        list.Add(item);
                        tree.ItemsById[item.ID] = item;
                    }
                }
            };

            tree.FindItem = id =>
            {
                InventoryItemBase found;
                if (tree.ItemsById.TryGetValue(id, out found))
                    return found;
                try
                {
                    return m_storage.GetItem(agentId, id, UUID.Zero);
                }
                catch (InventorySecurityException)
                {
                    // A link to another agent's item: its target is not shown.
                    return null;
                }
            };

            return tree;
        }

        private FolderTree m_libraryTree;

        private FolderTree LibraryTree()
        {
            FolderTree cached = m_libraryTree;
            if (cached != null)
                return cached;

            // The library is read-only and loaded once (ADR inventory/0002 point 7), so its tree is built once.
            FolderTree tree = new FolderTree();
            if (m_library != null)
            {
                tree.Root = m_library;
                tree.Add(m_library);
                List<InventoryFolderImpl> pending = new List<InventoryFolderImpl> { m_library };
                for (int i = 0; i < pending.Count; i++)
                {
                    tree.Items[pending[i].ID] = pending[i].RequestListOfItems();
                    foreach (InventoryFolderImpl child in pending[i].RequestListOfFolderImpls())
                    {
                        if (tree.Folders.ContainsKey(child.ID))
                            continue;
                        tree.Add(child);
                        pending.Add(child);
                    }
                }
            }
            tree.LoadItems = ids => { };
            tree.FindItem = id => m_library?.FindItem(id);
            foreach (List<InventoryItemBase> items in tree.Items.Values)
            {
                foreach (InventoryItemBase item in items)
                    tree.ItemsById[item.ID] = item;
            }

            m_libraryTree = tree;
            return tree;
        }

        /// <summary>Whether this item is one of the library's (indexed once, with the library's tree).</summary>
        private bool IsLibraryItem(UUID itemId)
        {
            return LibraryTree().ItemsById.ContainsKey(itemId);
        }

        // ---- fetches ----

        private static int DepthOf(AisRequest request)
        {
            string text;
            if (!request.Query.TryGetValue("depth", out text) || String.IsNullOrEmpty(text))
                return 0;
            if (text == "*")
                return MaxDepth;
            int depth;
            if (!Int32.TryParse(text, out depth) || depth < 0)
                throw new MalformedRequest("Not a depth: " + text);
            return Math.Min(depth, MaxDepth);
        }

        /// <summary>
        /// A folder with its contents to a depth, as the viewers parse it: each folder at most <paramref name="depth"/>
        /// levels below the one asked for carries <c>_embedded</c> with all of <c>categories</c>, <c>links</c> and
        /// <c>items</c> (so the viewer trusts its descendant count and version); the folders one level further come without.
        /// </summary>
        private AisResult FetchChildren(AisRequest request, FolderTree tree, InventoryFolderBase folder)
        {
            int depth = DepthOf(request);

            HashSet<UUID> subset = null;
            string children;
            if (request.Query.TryGetValue("children", out children) && !String.IsNullOrEmpty(children))
            {
                subset = new HashSet<UUID>();
                foreach (string piece in children.Split(','))
                {
                    UUID id;
                    if (!UUID.TryParse(piece.Trim(), out id))
                        throw new MalformedRequest("Not an ID in children: " + piece);
                    subset.Add(id);
                }
            }

            // The folders whose contents are shown, level by level; counted before any item is read.
            List<UUID> expanded = new List<UUID>();
            List<InventoryFolderBase> level = new List<InventoryFolderBase> { folder };
            int objects = 0;
            HashSet<UUID> seen = new HashSet<UUID> { folder.ID };
            for (int d = 0; d <= depth && level.Count > 0; d++)
            {
                List<InventoryFolderBase> next = new List<InventoryFolderBase>();
                foreach (InventoryFolderBase f in level)
                {
                    expanded.Add(f.ID);
                    foreach (InventoryFolderBase child in tree.ChildrenOf(f.ID))
                    {
                        if (d == 0 && subset != null && !subset.Contains(child.ID))
                            continue;
                        objects++;
                        if (seen.Add(child.ID))
                            next.Add(child);
                    }
                }
                if (objects > m_maxObjects)
                    return TooBig(request, folder, depth);
                level = next;
            }

            tree.LoadItems(expanded);
            foreach (UUID id in expanded)
                objects += tree.ItemsOf(id).Count;
            if (objects > m_maxObjects)
                return TooBig(request, folder, depth);

            OSDMap body = Render(tree, folder, depth, subset, new HashSet<UUID>());
            return AisResult.Ok(body);
        }

        private AisResult TooBig(AisRequest request, InventoryFolderBase folder, int depth)
        {
            m_log.InfoFormat("[AIS]: A fetch of folder {0} to depth {1} for {2} has more than {3} objects; answered 403", folder.ID, depth, request.AgentId, m_maxObjects);
            return AisResult.Error(403, "More than " + m_maxObjects + " objects; ask for less depth.");
        }

        private OSDMap Render(FolderTree tree, InventoryFolderBase folder, int depth, HashSet<UUID> subset, HashSet<UUID> rendered)
        {
            OSDMap category = AisLlsd.Category(folder);
            if (depth < 0 || !rendered.Add(folder.ID))
                return category;

            OSDMap categories = new OSDMap();
            OSDMap items = new OSDMap();
            OSDMap links = new OSDMap();

            foreach (InventoryFolderBase child in tree.ChildrenOf(folder.ID))
            {
                if (subset != null && !subset.Contains(child.ID))
                    continue;
                categories[child.ID.ToString()] = Render(tree, child, depth - 1, null, rendered);
            }

            foreach (InventoryItemBase item in tree.ItemsOf(folder.ID))
            {
                if (subset != null && !subset.Contains(item.ID))
                    continue;
                if (AisLlsd.IsLink(item))
                    links[item.ID.ToString()] = LinkWithTarget(tree, item);
                else
                    items[item.ID.ToString()] = AisLlsd.Item(item);
            }

            category["_embedded"] = new OSDMap { ["categories"] = categories, ["items"] = items, ["links"] = links };
            return category;
        }

        private OSDMap LinkWithTarget(FolderTree tree, InventoryItemBase link)
        {
            InventoryItemBase targetItem = null;
            InventoryFolderBase targetFolder = null;
            if (link.AssetType == (int)AssetType.LinkFolder)
                tree.Folders.TryGetValue(link.AssetID, out targetFolder);
            else
                targetItem = tree.FindItem(link.AssetID);

            // A link to a link is not followed.
            if (targetItem != null && AisLlsd.IsLink(targetItem))
                targetItem = null;

            return AisLlsd.WithTarget(AisLlsd.Item(link), targetItem, targetFolder);
        }

        /// <summary>A folder's links with their targets: what the viewer reads for the current outfit and an outfit.</summary>
        private AisResult FetchLinks(AisRequest request, FolderTree tree, InventoryFolderBase folder)
        {
            tree.LoadItems(new[] { folder.ID });
            OSDMap links = new OSDMap();
            foreach (InventoryItemBase item in tree.ItemsOf(folder.ID))
            {
                if (AisLlsd.IsLink(item))
                    links[item.ID.ToString()] = LinkWithTarget(tree, item);
            }

            OSDMap category = AisLlsd.Category(folder);
            category["_embedded"] = new OSDMap { ["links"] = links };
            return AisResult.Ok(category);
        }

        private AisResult FetchItem(AisRequest request, UUID itemId)
        {
            InventoryItemBase item;
            FolderTree tree;
            if (request.Library)
            {
                tree = LibraryTree();
                item = tree.FindItem(itemId);
            }
            else
            {
                item = OwnedItem(request.AgentId, itemId);
                tree = item != null && AisLlsd.IsLink(item) ? InventoryTree(request.AgentId) : null;

                // Not the agent's: a library item is answered too (as a library folder is, see Handle); nothing of another agent's.
                if (item == null && IsLibraryItem(itemId))
                {
                    tree = LibraryTree();
                    item = tree.FindItem(itemId);
                }
            }

            if (item == null)
                return AisResult.Error(404, "No such item: " + itemId);

            return AisResult.Ok(AisLlsd.IsLink(item) ? LinkWithTarget(tree, item) : AisLlsd.Item(item));
        }

        /// <summary>
        /// The agent's items whose folder does not exist. Each is reported with no parent, which makes the viewer move it to
        /// Lost And Found (over UDP, as it moves everything).
        /// </summary>
        private AisResult FetchOrphans(AisRequest request)
        {
            OSDMap items = new OSDMap();
            OSDMap links = new OSDMap();
            foreach (InventoryItemBase item in m_storage.GetOrphanItems(request.AgentId))
            {
                if (item.Owner != request.AgentId)
                    continue;
                if (AisLlsd.IsLink(item))
                    links[item.ID.ToString()] = AisLlsd.Item(item, UUID.Zero);
                else
                    items[item.ID.ToString()] = AisLlsd.Item(item, UUID.Zero);
            }
            return AisResult.Ok(new OSDMap { ["_embedded"] = new OSDMap { ["items"] = items, ["links"] = links, ["categories"] = new OSDMap() } });
        }

        // ---- writes ----

        private InventoryItemBase OwnedItem(UUID agentId, UUID itemId)
        {
            try
            {
                return m_storage.GetItem(agentId, itemId, UUID.Zero);
            }
            catch (InventorySecurityException)
            {
                return null;
            }
        }

        private InventoryFolderBase OwnedFolder(UUID agentId, UUID folderId)
        {
            try
            {
                return m_storage.GetFolderAttributes(agentId, folderId);
            }
            catch (InventorySecurityException)
            {
                return null;
            }
        }

        /// <summary>Adds what a write returned to the versions a response reports, keeping the highest for each folder.</summary>
        private static void Merge(Dictionary<UUID, int> into, IReadOnlyDictionary<UUID, int> versions)
        {
            foreach (KeyValuePair<UUID, int> version in versions)
            {
                int known;
                if (!into.TryGetValue(version.Key, out known) || version.Value > known)
                    into[version.Key] = version.Value;
            }
        }

        /// <summary>Throws <see cref="WriteFailed"/> unless the write raised every folder it must have raised.</summary>
        private static void Expect(IReadOnlyDictionary<UUID, int> versions, string what, params UUID[] folders)
        {
            foreach (UUID folder in folders)
            {
                if (folder != UUID.Zero && !versions.ContainsKey(folder))
                    throw new WriteFailed(what + " did not raise folder " + folder);
            }
        }

        /// <summary>Runs a write; one that did not raise the folders it must have raised is 503 (a folder gone since the check).</summary>
        private AisResult Write(AisRequest request, Func<AisResult> write)
        {
            try
            {
                return write();
            }
            catch (WriteFailed e)
            {
                m_log.ErrorFormat("[AIS]: A write for {0} failed: {1}", request.AgentId, e.Message);
                return AisResult.Error(503, WriteNotCompleted);
            }
        }

        private static OSDMap BodyMap(AisRequest request)
        {
            OSDMap map = request.Body as OSDMap;
            if (map == null)
                throw new MalformedRequest("The body must be an LLSD map.");
            return map;
        }

        private static OSDArray ArrayOf(OSDMap map, string key)
        {
            OSD value;
            if (!map.TryGetValue(key, out value) || value.Type == OSDType.Unknown)
                return new OSDArray();
            OSDArray array = value as OSDArray;
            if (array == null)
                throw new MalformedRequest(key + " must be an array.");
            return array;
        }

        /// <summary>A link to make, from a viewer's link LLSD: <c>linked_id</c>, <c>type</c> (24 or 25), <c>inv_type</c>, <c>name</c>, <c>desc</c>.</summary>
        private static InventoryItemBase NewLink(UUID agentId, UUID folderId, OSDMap spec)
        {
            OSD value;
            UUID linked = spec.TryGetValue("linked_id", out value) ? value.AsUUID() : UUID.Zero;
            if (linked == UUID.Zero)
                throw new MalformedRequest("A link needs a linked_id.");

            int type = spec.TryGetValue("type", out value) ? AisLlsd.AssetTypeOf(value) : (int)AssetType.Link;
            if (type != (int)AssetType.Link && type != (int)AssetType.LinkFolder)
                throw new MalformedRequest("A link's type is " + (int)AssetType.Link + " or " + (int)AssetType.LinkFolder + ", not " + type + ".");

            // The UDP LinkInventoryItem's link: the agent creates and owns it, full permissions, no group or everyone, now.
            uint all = (uint)(PermissionMask.All | PermissionMask.Export);
            return new InventoryItemBase(UUID.Random(), agentId)
            {
                CreatorId = agentId.ToString(),
                AssetID = linked,
                AssetType = type,
                InvType = spec.TryGetValue("inv_type", out value) ? AisLlsd.InventoryTypeOf(value) : 0,
                Name = AisLlsd.Cut(spec.TryGetValue("name", out value) ? value.AsString() : String.Empty, AisLlsd.MaxNameLength),
                Description = AisLlsd.Cut(spec.TryGetValue("desc", out value) ? value.AsString() : String.Empty, AisLlsd.MaxDescriptionLength),
                Folder = folderId,
                BasePermissions = all,
                CurrentPermissions = all,
                GroupPermissions = 0,
                EveryOnePermissions = 0,
                NextPermissions = (uint)PermissionMask.All,
                CreationDate = Util.UnixTimeSinceEpoch(),
                Flags = 0,
            };
        }

        private static bool IsDefaultWearable(UUID id)
        {
            return id == AvatarWearable.DEFAULT_EYES_ITEM || id == AvatarWearable.DEFAULT_BODY_ITEM || id == AvatarWearable.DEFAULT_HAIR_ITEM
                || id == AvatarWearable.DEFAULT_PANTS_ITEM || id == AvatarWearable.DEFAULT_SHIRT_ITEM || id == AvatarWearable.DEFAULT_SKIN_ITEM;
        }

        /// <summary>
        /// Creates the links one after another, as the UDP path does: a link to a default wearable is not made, and a folder
        /// link made in the current outfit folder replaces the folder links already there.
        /// </summary>
        private void CreateLinks(AisRequest request, InventoryFolderBase folder, OSDArray specs, bool replaceFolderLinks,
            List<InventoryItemBase> created, List<UUID> removed, Dictionary<UUID, int> versions)
        {
            foreach (OSD spec in specs)
            {
                OSDMap map = spec as OSDMap;
                if (map == null)
                    throw new MalformedRequest("A link must be an LLSD map.");

                InventoryItemBase link = NewLink(request.AgentId, folder.ID, map);
                if (IsDefaultWearable(link.AssetID))
                    continue;

                if (replaceFolderLinks && link.AssetType == (int)AssetType.LinkFolder)
                {
                    foreach (InventoryItemBase old in m_storage.GetItemsInFolders(request.AgentId, new[] { folder.ID }))
                    {
                        if (old.AssetType != (int)AssetType.LinkFolder || removed.Contains(old.ID) || created.Any(c => c.ID == old.ID))
                            continue;
                        IReadOnlyDictionary<UUID, int> purged = m_storage.PurgeItem(request.AgentId, old.ID);
                        Expect(purged, "Removing the folder link " + old.ID, folder.ID);
                        Merge(versions, purged);
                        removed.Add(old.ID);
                    }
                }

                IReadOnlyDictionary<UUID, int> raised = m_storage.CreateItem(request.AgentId, link);
                Expect(raised, "Creating the link " + link.ID, folder.ID);
                Merge(versions, raised);
                created.Add(link);
            }
        }

        private OSDMap Changes(Dictionary<UUID, int> versions)
        {
            return new OSDMap { ["_updated_category_versions"] = AisLlsd.Versions(versions) };
        }

        private InventoryFolderBase Reread(UUID agentId, InventoryFolderBase folder)
        {
            return OwnedFolder(agentId, folder.ID) ?? folder;
        }

        /// <summary>
        /// A new settings item (a sky, water or day cycle, brief 16) from a viewer's item LLSD: asset type 56, inventory type 25, the sub type in the low byte of the flags (0 sky, 1 water, 2 day
        /// cycle). Whatever asset the request names, the item is given the default asset of its kind, as the UDP <c>CreateInventoryItem</c> gives it; the settings are uploaded afterwards through the
        /// settings capability. Any other kind of item is not created through AIS and is refused.
        /// </summary>
        private static InventoryItemBase NewSettingsItem(UUID agentId, UUID folderId, OSDMap spec)
        {
            OSD value;
            int type = spec.TryGetValue("type", out value) ? (value.Type == OSDType.String && value.AsString() == "settings" ? (int)AssetType.Settings : AisLlsd.AssetTypeOf(value)) : -1;
            int invType = spec.TryGetValue("inv_type", out value) ? (value.Type == OSDType.String && value.AsString() == "settings" ? (int)InventoryType.Settings : AisLlsd.InventoryTypeOf(value)) : -1;
            if (type != (int)AssetType.Settings || invType != (int)InventoryType.Settings)
                throw new MalformedRequest("Only settings items are created through AIS here; viewers create the others over UDP.");

            uint flags = spec.TryGetValue("flags", out value) ? AisLlsd.UInt(value) : 0;
            UUID asset = DefaultSettingsAssets.ForSubType((int)(flags & 0xff));
            if (asset == UUID.Zero)
                throw new MalformedRequest("A settings item is a sky (0), a water (1) or a day cycle (2).");

            uint nextOwner = (uint)(PermissionMask.All | PermissionMask.Export);
            if (spec.TryGetValue("permissions", out value) && value is OSDMap permissions && permissions.TryGetValue("next_owner_mask", out OSD mask))
                nextOwner = AisLlsd.UInt(mask) & (uint)(PermissionMask.All | PermissionMask.Export);

            uint all = (uint)(PermissionMask.All | PermissionMask.Export);
            return new InventoryItemBase(UUID.Random(), agentId)
            {
                CreatorId = agentId.ToString(),
                AssetID = asset,
                AssetType = (int)AssetType.Settings,
                InvType = (int)InventoryType.Settings,
                Name = AisLlsd.Cut(spec.TryGetValue("name", out value) ? value.AsString() : "New Settings", AisLlsd.MaxNameLength),
                Description = AisLlsd.Cut(spec.TryGetValue("desc", out value) ? value.AsString() : String.Empty, AisLlsd.MaxDescriptionLength),
                Folder = folderId,
                BasePermissions = all,
                CurrentPermissions = all,
                GroupPermissions = 0,
                EveryOnePermissions = 0,
                NextPermissions = nextOwner,
                CreationDate = Util.UnixTimeSinceEpoch(),
                Flags = flags & 0xff,
            };
        }

        /// <summary>
        /// <c>POST /category/{parent}</c>: creates folders (the service assigns their IDs; the folder rules decide), links and settings items.
        /// Other items are not created through AIS by any target viewer, and are refused.
        /// </summary>
        private AisResult Create(AisRequest request, InventoryFolderBase parent)
        {
            OSDMap body = BodyMap(request);
            OSDArray categories = ArrayOf(body, "categories");
            OSDArray links = ArrayOf(body, "links");

            // Every item is checked before anything is written: one that is not a settings item refuses the request whole.
            List<InventoryItemBase> newItems = new List<InventoryItemBase>();
            foreach (OSD spec in ArrayOf(body, "items"))
            {
                OSDMap map = spec as OSDMap;
                if (map == null)
                    throw new MalformedRequest("An item must be an LLSD map.");
                newItems.Add(NewSettingsItem(request.AgentId, parent.ID, map));
            }

            return Write(request, () =>
            {
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                List<InventoryFolderBase> createdFolders = new List<InventoryFolderBase>();
                List<InventoryItemBase> createdLinks = new List<InventoryItemBase>();
                List<UUID> removed = new List<UUID>();

                foreach (OSD spec in categories)
                {
                    OSDMap map = spec as OSDMap;
                    if (map == null)
                        throw new MalformedRequest("A category must be an LLSD map.");

                    short type;
                    if (!AisLlsd.TryFolderType(map, out type))
                        type = (short)FolderType.None;
                    OSD name;
                    InventoryFolderBase folder = new InventoryFolderBase(UUID.Random(),
                        AisLlsd.Cut(map.TryGetValue("name", out name) ? name.AsString() : "New Folder", AisLlsd.MaxNameLength),
                        request.AgentId, type, parent.ID, 1);

                    IReadOnlyDictionary<UUID, int> raised = m_storage.CreateFolder(request.AgentId, folder);
                    Expect(raised, "Creating folder " + folder.ID, parent.ID);
                    Merge(versions, raised);
                    createdFolders.Add(folder);
                }

                CreateLinks(request, parent, links, parent.Type == (short)FolderType.CurrentOutfit, createdLinks, removed, versions);
                List<InventoryItemBase> createdItems = new List<InventoryItemBase>();
                foreach (InventoryItemBase item in newItems)
                {
                    IReadOnlyDictionary<UUID, int> raised = m_storage.CreateItem(request.AgentId, item);
                    Expect(raised, "Creating the settings item " + item.ID, parent.ID);
                    Merge(versions, raised);
                    createdItems.Add(item);
                }

                FolderTree tree = InventoryTree(request.AgentId);
                OSDMap embeddedCategories = new OSDMap();
                foreach (InventoryFolderBase folder in createdFolders)
                {
                    OSDMap category = AisLlsd.Category(tree.Folders.TryGetValue(folder.ID, out InventoryFolderBase stored) ? stored : folder);
                    category["_embedded"] = new OSDMap { ["categories"] = new OSDMap(), ["items"] = new OSDMap(), ["links"] = new OSDMap() };
                    embeddedCategories[folder.ID.ToString()] = category;
                }
                OSDMap embeddedLinks = new OSDMap();
                foreach (InventoryItemBase link in createdLinks)
                    embeddedLinks[link.ID.ToString()] = LinkWithTarget(tree, link);

                OSDMap result = AisLlsd.Category(tree.Folders.TryGetValue(parent.ID, out InventoryFolderBase parentNow) ? parentNow : parent);
                OSDMap embeddedItems = new OSDMap();
                foreach (InventoryItemBase item in createdItems)
                    embeddedItems[item.ID.ToString()] = AisLlsd.Item(item);
                result["_embedded"] = new OSDMap { ["categories"] = embeddedCategories, ["links"] = embeddedLinks, ["items"] = embeddedItems };
                result["_created_categories"] = AisLlsd.Ids(createdFolders.Select(f => f.ID));
                result["_created_items"] = AisLlsd.Ids(createdLinks.Select(l => l.ID).Concat(createdItems.Select(i => i.ID)));
                result["_updated_category_versions"] = AisLlsd.Versions(versions);
                if (removed.Count > 0)
                    result["_category_items_removed"] = AisLlsd.Ids(removed);
                return AisResult.Ok(result);
            });
        }

        /// <summary><c>PUT /category/{id}/links</c>: replaces every link in a folder (the current outfit, when an outfit is worn).</summary>
        private AisResult SlamLinks(AisRequest request, InventoryFolderBase folder)
        {
            OSDArray links = ArrayOf(BodyMap(request), "links");

            return Write(request, () =>
            {
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                List<UUID> removed = new List<UUID>();
                foreach (InventoryItemBase old in m_storage.GetItemsInFolders(request.AgentId, new[] { folder.ID }))
                {
                    if (!AisLlsd.IsLink(old))
                        continue;
                    IReadOnlyDictionary<UUID, int> purged = m_storage.PurgeItem(request.AgentId, old.ID);
                    Expect(purged, "Removing the link " + old.ID, folder.ID);
                    Merge(versions, purged);
                    removed.Add(old.ID);
                }

                List<InventoryItemBase> created = new List<InventoryItemBase>();
                CreateLinks(request, folder, links, false, created, removed, versions);

                FolderTree tree = InventoryTree(request.AgentId);
                OSDMap embeddedLinks = new OSDMap();
                foreach (InventoryItemBase link in created)
                    embeddedLinks[link.ID.ToString()] = LinkWithTarget(tree, link);

                OSDMap result = AisLlsd.Category(tree.Folders.TryGetValue(folder.ID, out InventoryFolderBase now) ? now : folder);
                result["_embedded"] = new OSDMap { ["links"] = embeddedLinks };
                result["_created_items"] = AisLlsd.Ids(created.Select(l => l.ID));
                result["_category_items_removed"] = AisLlsd.Ids(removed);
                result["_updated_category_versions"] = AisLlsd.Versions(versions);
                return AisResult.Ok(result);
            });
        }

        /// <summary>
        /// <c>PATCH /category/{id}</c>: the name, type and parent together, through the folder rules' update check; when the
        /// type or parent is refused the name alone is applied, and the folder as stored is returned.
        /// </summary>
        private AisResult UpdateFolder(AisRequest request, InventoryFolderBase stored)
        {
            OSDMap body = BodyMap(request);

            OSD value;
            string name = null;
            if (body.TryGetValue("name", out value) && value.Type == OSDType.String)
                name = AisLlsd.Cut(value.AsString(), AisLlsd.MaxNameLength);
            short type;
            bool hasType = AisLlsd.TryFolderType(body, out type);
            UUID parent = UUID.Zero;
            if (body.TryGetValue("parent_id", out value) && value.AsUUID() != UUID.Zero)
                parent = value.AsUUID();

            return Write(request, () =>
            {
                // The fields the request names, onto the folder as it is stored now: a move or rename another writer stored meanwhile is kept.
                IReadOnlyDictionary<UUID, int> raised = m_storage.ModifyFolder(request.AgentId, stored.ID, folder =>
                {
                    if (name != null)
                        folder.Name = name;
                    if (hasType)
                        folder.Type = type;
                    if (parent != UUID.Zero)
                        folder.ParentID = parent;
                    return true;
                });
                Expect(raised, "Updating folder " + stored.ID, stored.ID);

                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Merge(versions, raised);
                OSDMap result = AisLlsd.Category(Reread(request.AgentId, stored));
                result["_updated_categories"] = AisLlsd.Ids(new[] { stored.ID });
                result["_updated_category_versions"] = AisLlsd.Versions(versions);
                return AisResult.Ok(result);
            });
        }

        /// <summary><c>DELETE /category/{id}</c>: removes a folder and everything in it (the folder rules' remove check).</summary>
        private AisResult RemoveFolder(AisRequest request, FolderTree tree, InventoryFolderBase folder)
        {
            List<InventoryFolderBase> subtree = tree.Subtree(folder);
            List<UUID> folderIds = subtree.Select(f => f.ID).ToList();
            tree.LoadItems(folderIds);
            List<UUID> itemIds = folderIds.SelectMany(id => tree.ItemsOf(id)).Select(i => i.ID).ToList();

            return Write(request, () =>
            {
                IReadOnlyDictionary<UUID, int> raised = m_storage.PurgeFolder(request.AgentId, folder.ID);
                if (!raised.ContainsKey(folder.ParentID) && OwnedFolder(request.AgentId, folder.ID) != null)
                    throw new WriteFailed("Removing folder " + folder.ID + " did not remove it");

                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Merge(versions, raised);
                OSDMap result = Changes(versions);
                result["_categories_removed"] = AisLlsd.Ids(folderIds);
                result["_category_items_removed"] = AisLlsd.Ids(itemIds);
                return AisResult.Ok(result);
            });
        }

        /// <summary><c>DELETE /category/{id}/children</c>: empties a folder, the Trash included (the folder rules' purge check).</summary>
        private AisResult PurgeChildren(AisRequest request, FolderTree tree, InventoryFolderBase folder)
        {
            List<InventoryFolderBase> subtree = tree.Subtree(folder);
            List<UUID> folderIds = subtree.Select(f => f.ID).ToList();
            tree.LoadItems(folderIds);
            List<UUID> itemIds = folderIds.SelectMany(id => tree.ItemsOf(id)).Select(i => i.ID).ToList();

            return Write(request, () =>
            {
                IReadOnlyDictionary<UUID, int> raised = m_storage.PurgeFolderContents(request.AgentId, folder.ID);
                Expect(raised, "Purging the contents of folder " + folder.ID, folder.ID);

                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Merge(versions, raised);
                OSDMap result = AisLlsd.Category(Reread(request.AgentId, folder));
                result["_embedded"] = new OSDMap { ["categories"] = new OSDMap(), ["items"] = new OSDMap(), ["links"] = new OSDMap() };
                result["_categories_removed"] = AisLlsd.Ids(folderIds.Skip(1));
                result["_category_items_removed"] = AisLlsd.Ids(itemIds);
                result["_updated_category_versions"] = AisLlsd.Versions(versions);
                return AisResult.Ok(result);
            });
        }

        /// <summary><c>DELETE /item/{id}</c>: removes an item or a link; 410 when it is already gone.</summary>
        private AisResult RemoveItem(AisRequest request, UUID itemId)
        {
            InventoryItemBase item = OwnedItem(request.AgentId, itemId);
            if (item == null)
                return AisResult.Error(410, "The item is already gone: " + itemId);

            return Write(request, () =>
            {
                IReadOnlyDictionary<UUID, int> raised = m_storage.PurgeItem(request.AgentId, itemId);
                if (!raised.ContainsKey(item.Folder) && OwnedItem(request.AgentId, itemId) != null)
                    throw new WriteFailed("Removing item " + itemId + " did not remove it");

                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Merge(versions, raised);
                OSDMap result = Changes(versions);
                result["_removed_items"] = AisLlsd.Ids(new[] { itemId });
                return AisResult.Ok(result);
            });
        }

        /// <summary>
        /// <c>PATCH /item/{id}</c>: the properties a viewer may change, decided by <see cref="InventoryItemRules"/> (masks
        /// limited by base, the slam on an object, no permission change while worn); a <c>parent_id</c> that differs moves
        /// the item; a <c>hash_id</c> sets the asset to the upload the viewer made to the region (ADR inventory/0002 point 9).
        /// </summary>
        private AisResult UpdateItem(AisRequest request, UUID itemId)
        {
            OSDMap body = BodyMap(request);

            // The update is decided against the item as read, then decided again in the store's locked change against the item as it is
            // stored then, so a change another writer made in between (the region pointing the item at an upload) is kept. When what was
            // done between the two (the worn check, a notecard's rows carried) no longer fits the item, the whole update starts over.
            for (int attempt = 0; attempt < UpdateItemAttempts; attempt++)
            {
                bool stale;
                AisResult result = TryUpdateItem(request, itemId, body, out stale);
                if (!stale)
                    return result;
            }

            m_log.ErrorFormat("[AIS]: Item {0} kept changing under the update for {1}; the update was not made", itemId, request.AgentId);
            return AisResult.Error(503, WriteNotCompleted);
        }

        /// <summary>How many times <see cref="UpdateItem"/> decides an update whose item changed between its read and its write.</summary>
        private const int UpdateItemAttempts = 3;

        private AisResult TryUpdateItem(AisRequest request, UUID itemId, OSDMap body, out bool stale)
        {
            stale = false;
            InventoryItemBase stored = OwnedItem(request.AgentId, itemId);
            if (stored == null)
                return AisResult.Error(404, "No such item: " + itemId);

            // The rules ask whether the agent is in a group only when this request changes the item's group or sets the group-owned flag,
            // so an ordinary update costs no query. The answers are kept for this request, for the rule calls here and in the store's change.
            // A lookup that cannot tell is not an answer: the whole update is refused (503), so a group is never set on a guess.
            Func<UUID, bool> isMember = GroupTest(request.AgentId);
            InventoryItemUpdate decided;
            bool? worn = null;   // asked only when the update changes permissions
            try
            {
                decided = InventoryItemRules.CheckUpdate(request.AgentId, stored, AisLlsd.ApplyItemFields(stored, body), false, isMember);
                if (decided.PermissionsChanged)
                {
                    worn = m_wornItems(request.AgentId).Contains(itemId);
                    if (worn.Value)
                        decided = InventoryItemRules.CheckUpdate(request.AgentId, stored, AisLlsd.ApplyItemFields(stored, body), true, isMember);
                }
            }
            catch (GroupLookupFailed e)
            {
                return GroupNotVerifiedFor(request, itemId, e);
            }

            if (decided.Refused.HasValue)
                return RefusedUpdate(request, itemId, decided.Refused.Value, stored);

            // A group the agent is not in (or, with no membership source, any other group) is not set: the rules keep the item's group and
            // group-owned flag, and the rest of the update is applied. Clearing them is always allowed.
            if (decided.GroupKept)
                m_log.InfoFormat("[AIS]: {0} asked to set a group or the group-owned flag on item {1}; the agent is not in that group, so the item keeps its group", request.AgentId, itemId);

            OSD value;
            UUID asset = UUID.Zero;
            bool carried = false;
            if (body.TryGetValue("hash_id", out value) && value.AsUUID() != UUID.Zero)
            {
                // A saved wearable or gesture: the asset the region stored at the end of the upload (point 9). The viewer
                // cannot choose the ID, which is derived from its secure session.
                if ((stored.CurrentPermissions & (uint)PermissionMask.Modify) == 0)
                    return AisResult.Refused(403, "The item cannot be modified.", AisLlsd.Item(stored));
                asset = UUID.Combine(value.AsUUID(), request.SecureSessionId);

                // A notecard saved this way never passes through the region's item update, so the rows of the notecard it replaces are carried here, in the
                // inventory database the region's record lives in (ADR inventory/0004 decision 3, rule (b): the same rows, with their earlier saver and masks, so
                // an edit of the text keeps the embedded items copyable). The service does not read assets; it carries every row of the replaced asset. A carry
                // that fails refuses the update: the item keeps its old asset, as it does in the region.
                if (m_notecards != null && stored.AssetType == (int)AssetType.Notecard && stored.AssetID != UUID.Zero && stored.AssetID != asset)
                {
                    try
                    {
                        m_notecards.CarryRows(stored.AssetID, asset);
                        carried = true;
                    }
                    catch (NotecardRecordException)
                    {
                        // The record logged the cause once; ids only here.
                        m_log.ErrorFormat("[AIS]: The embedded-item rows of notecard asset {0} could not be carried for {1}; the update of item {2} was refused", stored.AssetID, request.AgentId, itemId);
                        return AisResult.Error(503, WriteNotCompleted);
                    }
                }
            }

            UUID newParent = UUID.Zero;
            if (body.TryGetValue("parent_id", out value) && value.AsUUID() != UUID.Zero && value.AsUUID() != stored.Folder)
            {
                newParent = value.AsUUID();
                if (OwnedFolder(request.AgentId, newParent) == null)
                    return AisResult.Error(404, "No such folder: " + newParent);
            }

            // The store's change: the same decision, on the item as it is stored now. It may run more than once, so it only decides and sets.
            AisResult refused = null;
            bool restart = false;
            InventoryItemBase written = null;
            UUID folderBefore = UUID.Zero;
            Func<InventoryItemBase, bool> change = current =>
            {
                refused = null;
                restart = false;
                written = null;
                folderBefore = current.Folder;
                try
                {
                    InventoryItemUpdate now = InventoryItemRules.CheckUpdate(request.AgentId, current, AisLlsd.ApplyItemFields(current, body), worn ?? false, isMember);
                    if (now.PermissionsChanged && !worn.HasValue)
                    {
                        restart = true;   // the permissions changed since the read, so whether the item is worn was not asked
                        return false;
                    }
                    if (now.Refused.HasValue)
                    {
                        refused = RefusedUpdate(request, itemId, now.Refused.Value, current);
                        return false;
                    }

                    InventoryItemBase item = now.Item;
                    if (asset != UUID.Zero)
                    {
                        if ((current.CurrentPermissions & (uint)PermissionMask.Modify) == 0)
                        {
                            refused = AisResult.Refused(403, "The item cannot be modified.", AisLlsd.Item(current));
                            return false;
                        }
                        if (carried && current.AssetID != stored.AssetID)
                        {
                            restart = true;   // another save replaced the notecard: its rows are the ones to carry
                            return false;
                        }
                        item.AssetID = asset;
                    }
                    if (newParent != UUID.Zero)
                        item.Folder = newParent;

                    CopyPatchedFields(item, current);
                    written = current;
                    return true;
                }
                catch (GroupLookupFailed e)
                {
                    refused = GroupNotVerifiedFor(request, itemId, e);
                    return false;
                }
            };

            AisResult outcome = Write(request, () =>
            {
                IReadOnlyDictionary<UUID, int> raised = m_storage.ModifyItem(request.AgentId, itemId, change);
                if (raised == null)
                    return refused;
                if (written.Folder != folderBefore)
                    Expect(raised, "Moving item " + itemId, folderBefore, written.Folder);
                else
                    Expect(raised, "Updating item " + itemId, written.Folder);

                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Merge(versions, raised);
                OSDMap result = AisLlsd.Item(OwnedItem(request.AgentId, itemId) ?? written);
                result["_updated_items"] = AisLlsd.Ids(new[] { itemId });
                result["_updated_category_versions"] = AisLlsd.Versions(versions);
                return AisResult.Ok(result);
            });
            stale = restart && outcome == null;
            return outcome ?? (stale ? null : AisResult.Error(503, WriteNotCompleted));
        }

        /// <summary>
        /// What an item <c>PATCH</c> may change (every field <see cref="InventoryItemRules.CheckUpdate"/> sets, the asset and the folder), from the
        /// decided item onto the copy the store locked: the store writes that copy.
        /// </summary>
        private static void CopyPatchedFields(InventoryItemBase from, InventoryItemBase to)
        {
            to.Name = from.Name;
            to.Description = from.Description;
            to.CurrentPermissions = from.CurrentPermissions;
            to.EveryOnePermissions = from.EveryOnePermissions;
            to.GroupPermissions = from.GroupPermissions;
            to.NextPermissions = from.NextPermissions;
            to.GroupID = from.GroupID;
            to.GroupOwned = from.GroupOwned;
            to.CreationDate = from.CreationDate;
            to.InvType = from.InvType;
            to.SalePrice = from.SalePrice;
            to.SaleType = from.SaleType;
            to.Flags = from.Flags;
            to.AssetID = from.AssetID;
            to.Folder = from.Folder;
        }

        private AisResult RefusedUpdate(AisRequest request, UUID itemId, InventoryItemRule rule, InventoryItemBase stored)
        {
            m_log.WarnFormat("[AIS]: Refused an update of item {0} for {1}: {2}", itemId, request.AgentId, rule);
            string message = rule == InventoryItemRule.WornPermissions ? InventoryItemRules.WornPermissionsMessage : "The item cannot be changed.";
            return AisResult.Refused(403, message, AisLlsd.Item(stored));
        }

        private AisResult GroupNotVerifiedFor(AisRequest request, UUID itemId, GroupLookupFailed e)
        {
            // Ids and the exception's type only: a database exception's text can name the server or the account.
            m_log.ErrorFormat("[AIS]: Could not verify that {0} is in group {1}, so the update of item {2} was refused: {3}", request.AgentId, e.Group, itemId, e.InnerException.GetType().Name);
            return AisResult.Error(503, GroupNotVerified);
        }

        /// <summary>
        /// <c>COPY /category/{library folder}</c> with <c>Destination: {folder}</c>, on the library capability: copies a library
        /// folder (and its folders, unless the request says <c>depth=0</c>) into the agent's inventory. The copies are the
        /// agent's, with the permissions the region's <c>CopyInventoryItem</c> gives a library item; a system folder type is
        /// copied as an ordinary folder, as a given folder is.
        /// </summary>
        private AisResult CopyLibraryFolder(AisRequest request, FolderTree library, InventoryFolderBase source, string sourceText)
        {
            if (source == null)
                return AisResult.Error(404, "No such library folder: " + sourceText);

            UUID destinationId;
            if (!UUID.TryParse((request.Destination ?? String.Empty).Trim().TrimEnd('/').Split('/').Last(), out destinationId))
                return AisResult.Error(400, "COPY needs a Destination header naming a folder.");
            InventoryFolderBase destination = OwnedFolder(request.AgentId, destinationId);
            if (destination == null)
                return AisResult.Error(404, "No such folder: " + destinationId);

            // The viewer asks for no subfolders with "?tid={tid},depth=0"; "&depth=0" is read the same way.
            string tid;
            bool subfolders = !(request.Query.TryGetValue("tid", out tid) && tid != null && tid.EndsWith(",depth=0", StringComparison.Ordinal));
            string depth;
            if (request.Query.TryGetValue("depth", out depth) && depth == "0")
                subfolders = false;

            return Write(request, () =>
            {
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                List<UUID> createdFolders = new List<UUID>();
                List<UUID> createdItems = new List<UUID>();
                OSDMap top = CopyFolder(request.AgentId, library, source, destination.ID, subfolders, versions, createdFolders, createdItems);

                top["_created_categories"] = AisLlsd.Ids(createdFolders);
                top["_created_items"] = AisLlsd.Ids(createdItems);
                top["_updated_category_versions"] = AisLlsd.Versions(versions);
                return AisResult.Ok(top);
            });
        }

        private OSDMap CopyFolder(UUID agentId, FolderTree library, InventoryFolderBase source, UUID parentId, bool subfolders,
            Dictionary<UUID, int> versions, List<UUID> createdFolders, List<UUID> createdItems)
        {
            short type = InventorySkeleton.IsSystemFolderType(source.Type) ? (short)FolderType.None : source.Type;
            InventoryFolderBase copy = new InventoryFolderBase(UUID.Random(), AisLlsd.Cut(source.Name, AisLlsd.MaxNameLength), agentId, type, parentId, 1);
            IReadOnlyDictionary<UUID, int> raised = m_storage.CreateFolder(agentId, copy);
            Expect(raised, "Creating the copy of library folder " + source.ID, parentId);
            Merge(versions, raised);
            createdFolders.Add(copy.ID);

            OSDMap items = new OSDMap();
            OSDMap links = new OSDMap();
            foreach (InventoryItemBase item in library.ItemsOf(source.ID))
            {
                if ((item.CurrentPermissions & (uint)PermissionMask.Copy) == 0)
                    continue;

                LibraryCopyMasks masks = LibraryRootFolder.CopyMasksOf(item);
                InventoryItemBase mine = new InventoryItemBase(UUID.Random(), agentId)
                {
                    CreatorId = item.CreatorId,
                    AssetID = item.AssetID,
                    AssetType = item.AssetType,
                    InvType = item.InvType,
                    Name = item.Name,
                    Description = item.Description,
                    Folder = copy.ID,
                    Flags = item.Flags,
                    // A library item is owned by the library: the copy has the permissions of its next owner, and never a right the item's own base does not hold.
                    BasePermissions = masks.Base,
                    CurrentPermissions = masks.Current,
                    EveryOnePermissions = masks.Everyone,
                    NextPermissions = masks.Next,
                    GroupPermissions = masks.Group,
                    CreationDate = Util.UnixTimeSinceEpoch(),
                };
                IReadOnlyDictionary<UUID, int> itemRaised = m_storage.CreateItem(agentId, mine);
                Expect(itemRaised, "Copying library item " + item.ID, copy.ID);
                Merge(versions, itemRaised);
                createdItems.Add(mine.ID);

                if (AisLlsd.IsLink(mine))
                    links[mine.ID.ToString()] = AisLlsd.Item(mine);
                else
                    items[mine.ID.ToString()] = AisLlsd.Item(mine);
            }

            OSDMap categories = new OSDMap();
            if (subfolders)
            {
                foreach (InventoryFolderBase child in library.ChildrenOf(source.ID))
                {
                    if (child.ID == source.ID)
                        continue;
                    OSDMap childCopy = CopyFolder(agentId, library, child, copy.ID, true, versions, createdFolders, createdItems);
                    categories[childCopy["category_id"].AsUUID().ToString()] = childCopy;
                }
            }

            InventoryFolderBase stored = OwnedFolder(agentId, copy.ID) ?? copy;
            int version;
            if (versions.TryGetValue(copy.ID, out version))
                stored.Version = Math.Max(stored.Version, version);
            OSDMap category = AisLlsd.Category(stored);
            category["_embedded"] = new OSDMap { ["categories"] = categories, ["items"] = items, ["links"] = links };
            return category;
        }
    }
}
