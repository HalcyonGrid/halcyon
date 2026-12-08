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
 * 
 * 2009.9.12 - Heavily modified version of XmlRpcGroups by D. Daeschler for inworldz 
 */

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Timers;

using log4net;
using Halcyon.Configuration;

using LibreMetaverse;
using LibreMetaverse.StructuredData;

using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.CoreModules.Capabilities;

using DirFindFlags = LibreMetaverse.DirectoryManager.DirFindFlags;
using System.Text.RegularExpressions;


namespace Halcyon.Region.OptionalModules.Avatar.FlexiGroups
{
    public class FlexiGroupsModule : ISharedRegionModule, IGroupsModule
    {
        /// <summary>
        /// ; To use this module, you must specify the following in your Halcyon.ini
        /// [GROUPS]
        /// Enabled = true
        /// Module  = XmlRpcGroups
        /// XmlRpcServiceURL = http://osflotsam.org/xmlrpc.php
        /// XmlRpcMessagingEnabled = true
        /// XmlRpcNoticesEnabled = true
        /// XmlRpcDebugEnabled = true
        /// XmlRpcServiceReadKey = 1234
        /// XmlRpcServiceWriteKey = 1234
        /// 
        /// ; Disables HTTP Keep-Alive for Groups Module HTTP Requests, work around for
        /// ; a problem discovered on some Windows based region servers.  Only disable
        /// ; if you see a large number (dozens) of the following Exceptions:
        /// ; System.Net.WebException: The request was aborted: The request was canceled.
        ///
        /// XmlRpcDisableKeepAlive = false
        /// </summary>

        private static readonly ILog m_log =
            LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private List<Scene> m_sceneList = new List<Scene>();

        private IMessageTransferModule m_msgTransferModule = null;
        private IMuteListModule m_muteListModule = null;

        private IGroupDataProvider m_groupData = null;

        // Configuration settings
        //private const string m_defaultXmlRpcServiceURL = "http://osflotsam.org/xmlrpc.php";
        private bool m_groupsEnabled = false;
        private bool m_groupNoticesEnabled = true;
        private bool m_debugEnabled = false;

        /// <summary>The notices with an attachment this process is waiting for an answer to.</summary>
        internal readonly PendingNoticeAttachments PendingAttachments = new PendingNoticeAttachments();

        /// <summary>Finds the root client of an agent in this process, or null. A test sets it; the default looks in the scenes.</summary>
        internal Func<UUID, IClientAPI> RootClientOf;

        private Timer m_purgeTimer;

        // A role change is announced to the members through this, at most once a second for each group (review item 1).
        private readonly CoalescedPushes m_pushes;

        public FlexiGroupsModule()
        {
            m_pushes = new CoalescedPushes(PushGroupData);
        }
        private static readonly TimeSpan PurgeInterval = TimeSpan.FromDays(1);

        /// <summary>
        /// Deletes the invitations (and notices, when a notice life is set) that are past their time; returns how many rows went. Every region
        /// runs it once at start-up and then daily; it is the same statements on the age alone, so any number of regions may (ADR 0032, point 3).
        /// </summary>
        internal int PurgeExpired()
        {
            int removed;
            try
            {
                removed = m_groupData.DeleteExpired();
            }
            catch (Exception e)
            {
                // The type only: the message of a database error can carry a host or a user name.
                m_log.ErrorFormat("[GROUPS]: Removing expired invitations and notices failed ({0}); it is tried again tomorrow", e.GetType().Name);
                return 0;
            }

            if (removed > 0)
                m_log.InfoFormat("[GROUPS]: Removed {0} expired group invitations and notices", removed);
            return removed;
        }

        #region IRegionModuleBase Members

        public void Initialize(IConfigSource config)
        {
            // Groups are on unless [Groups] Enabled = false, and need no other setting: the store is the core database
            // (GroupsSettings, brief 38). A store that cannot be opened stops the region with a message that says why.
            m_groupsEnabled = GroupsSettings.RunsFlexiGroups(config);
            if (!m_groupsEnabled)
            {
                if (GroupsSettings.Enabled(config))
                    m_log.ErrorFormat("[GROUPS]: [Groups] Module = \"{0}\" is not known; groups are off. The only valid value is {1}.",
                        GroupsSettings.Module(config), GroupsSettings.FlexiGroups);
                return;
            }

            m_log.Info("[GROUPS]: Initializing FlexiGroups");

            m_groupData = ProviderFactory.GetProvider(m_log, config);
            m_groupData.InviteTtlDays = GroupsSettings.InviteTtlDays(config);
            m_groupData.NoticeTtlDays = GroupsSettings.NoticeTtlDays(config);
            if (m_groupData.NoticeTtlDays == 0)
                m_log.Info("[GROUPS]: Group notices are kept for ever ([Groups] NoticeTtlDays = 0)");
            else
                m_log.InfoFormat("[GROUPS]: Group notices older than {0} days are deleted by the purge that runs at start-up and then daily ({1}; [Groups] NoticeTtlDays = 0 keeps them for ever)",
                    m_groupData.NoticeTtlDays, GroupsSettings.NoticeTtlDaysIsSet(config) ? "[Groups] NoticeTtlDays" : "the default, as the setting is not set");

            IConfig groupsConfig = config.Configs["Groups"];
            if (groupsConfig != null)
            {
                m_groupNoticesEnabled   = groupsConfig.GetBoolean("XmlRpcNoticesEnabled", true);
                m_debugEnabled          = groupsConfig.GetBoolean("XmlRpcDebugEnabled", true);
            }
        }

        public void AddRegion(Scene scene)
        {
            if (m_groupsEnabled)
                scene.RegisterModuleInterface<IGroupsModule>(this);
        }

        public void RegionLoaded(Scene scene)
        {
            if (!m_groupsEnabled)
                return;

            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            if (m_msgTransferModule == null)
            {
                m_msgTransferModule = scene.RequestModuleInterface<IMessageTransferModule>();

                // No message transfer module, no notices, group invites, rejects, ejects, etc
                if (m_msgTransferModule == null)
                {
                    m_groupsEnabled = false;
                    m_log.Error("[GROUPS]: Could not get MessageTransferModule");
                    Close();
                    return;
                }
            }

            lock (m_sceneList)
            {
                m_sceneList.Add(scene);
            }

            scene.EventManager.OnNewClient += OnNewClient;
            scene.EventManager.OnIncomingInstantMessage += OnGridInstantMessage;
            if (!m_bansChecked)
            {
                m_bansChecked = true;
                m_bansAvailable = m_groupData.GroupBansAvailable();
                if (!m_bansAvailable)
                    m_log.Warn("[GROUPS]: There is no group ban list (core upgrade 18 has not been run, or the groups provider has none), so GroupAPIv1 is not offered and no group bans anybody: run hc-database --upgrade --type core, then restart the region.");
            }

            scene.EventManager.OnRegisterCaps += (agentId, caps) => RegisterInvitationCaps(scene, agentId, caps);
            scene.EventManager.OnCompleteMovementToRegion += OnCompleteMovementToRegion;

            // The InstantMessageModule itself doesn't do this, 
            // so lets see if things explode if we don't do it
            // scene.EventManager.OnClientClosed += OnClientClosed;

        }

        public void RemoveRegion(Scene scene)
        {
            if (!m_groupsEnabled)
                return;

            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            lock (m_sceneList)
            {
                m_sceneList.Remove(scene);
            }
        }

        public void Close()
        {
            if (!m_groupsEnabled)
                return;

            if (m_debugEnabled) m_log.Debug("[GROUPS]: Shutting down XmlRpcGroups module.");

            Timer timer = m_purgeTimer;
            m_purgeTimer = null;
            if (timer != null)
                timer.Dispose();
        }

        public string Name
        {
            get { return "XmlRpcGroupsModule"; }
        }

        public Type ReplaceableInterface
        {
            get { return null; }
        }

        #endregion

        #region ISharedRegionModule Members

        public void PostInitialize()
        {
            if (!m_groupsEnabled)
                return;

            // Once now and then once a day, off the start-up thread: a region does not wait for a DELETE.
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { PurgeExpired(); });
            m_purgeTimer = new Timer(PurgeInterval.TotalMilliseconds) { AutoReset = true };
            m_purgeTimer.Elapsed += delegate { PurgeExpired(); };
            m_purgeTimer.Start();
        }

        #endregion

        #region EventHandlers
        private void OnNewClient(IClientAPI client)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            client.OnUUIDGroupNameRequest += HandleUUIDGroupNameRequest;
            client.OnAgentDataUpdateRequest += OnAgentDataUpdateRequest;
            client.OnDirFindQuery += OnDirFindQuery;
            client.OnRequestAvatarProperties += OnRequestAvatarProperties;

            // Used for Notices and Group Invites/Accept/Reject
            client.OnInstantMessage += OnInstantMessage;

            //client.OnRegionHandShakeReply += OnRegionHandShakeReply;
//            SendAgentGroupDataUpdate(client, client.AgentId); // should NOT be called for child agents, so let logins handle this via IGroupsModule interface
        }

        /*private void OnRegionHandShakeReply(IClientAPI client)
        {
            SendAgentGroupDataUpdate(client, client.AgentId);
        }*/

        private void OnRequestAvatarProperties(IClientAPI remoteClient, UUID avatarID)
        {
//            m_log.WarnFormat("[GROUPS]: RequestAvatarProperties for [{0}] by user {1}...", avatarID, remoteClient.AgentId);
            GroupMembershipData[] avatarGroups = m_groupData.GetAgentGroupMemberships(GetClientGroupRequestID(remoteClient), avatarID).ToArray();
            remoteClient.SendAvatarGroupsReply(avatarID, avatarGroups);
        }

        /*
         * This becomes very problematic in a shared module.  In a shared module you may have more then one
         * reference to IClientAPI's, one for 0 or 1 root connections, and 0 or more child connections.
         * The OnClientClosed event does not provide anything to indicate which one of those should be closed
         * nor does it provide what scene it was from so that the specific reference can be looked up.
         * The InstantMessageModule.cs does not currently worry about unregistering the handles, 
         * and it should be an issue, since it's the client that references us not the other way around
         * , so as long as we don't keep a reference to the client laying around, the client can still be GC'ed
        private void OnClientClosed(UUID AgentId)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            lock (m_ActiveClients)
            {
                if (m_ActiveClients.ContainsKey(AgentId))
                {
                    IClientAPI client = m_ActiveClients[AgentId];
                    client.OnUUIDGroupNameRequest -= HandleUUIDGroupNameRequest;
                    client.OnAgentDataUpdateRequest -= OnAgentDataUpdateRequest;
                    client.OnDirFindQuery -= OnDirFindQuery;
                    client.OnInstantMessage -= OnInstantMessage;

                    m_ActiveClients.Remove(AgentId);
                }
                else
                {
                    if (m_debugEnabled) m_log.WarnFormat("[GROUPS]: Client closed that wasn't registered here.");
                }

                
            }
        }
        */


        void OnDirFindQuery(IClientAPI remoteClient, UUID queryID, string queryText, uint queryFlags, int queryStart)
        {
            if (((DirFindFlags)queryFlags & DirFindFlags.Groups) == DirFindFlags.Groups)
            {
                if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called with queryText({1}) queryFlags({2}) queryStart({3})", System.Reflection.MethodBase.GetCurrentMethod().Name, queryText, (DirFindFlags)queryFlags, queryStart);
                queryText = (queryText ?? String.Empty).Trim();   // newer viewers sometimes append a space

                // TODO: This currently ignores pretty much all the query flags including Mature and sort order
                DirGroupsReplyData[] found;
                try
                {
                    found = m_groupData.FindGroups(GetClientGroupRequestID(remoteClient), queryText).ToArray();
                }
                catch (Exception e)
                {
                    // The packet thread must not see it, and the text a resident typed is not logged.
                    m_log.WarnFormat("[GROUPS]: A group search by {0} failed ({1})", remoteClient.AgentId, e.GetType().Name);
                    found = new DirGroupsReplyData[0];
                }
                remoteClient.SendDirGroupsReply(queryID, found);
            }
            
        }

        private void OnAgentDataUpdateRequest(IClientAPI remoteClient, UUID dataForAgentID, UUID sessionID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            UUID activeGroupID = UUID.Zero;
            string activeGroupTitle = String.Empty;
            string activeGroupName = String.Empty;
            ulong activeGroupPowers  = (ulong)0;

            GroupMembershipData membership = m_groupData.GetAgentActiveMembership(GetClientGroupRequestID(remoteClient), dataForAgentID);
            if (membership != null)
            {
                activeGroupID = membership.GroupID;
                activeGroupTitle = membership.GroupTitle;
                activeGroupPowers = membership.GroupPowers;
            }

            SendAgentDataUpdate(remoteClient, dataForAgentID, activeGroupID, activeGroupName, activeGroupPowers, activeGroupTitle);

            SendScenePresenceUpdate(dataForAgentID, activeGroupTitle);
        }

        private void HandleUUIDGroupNameRequest(UUID GroupID,IClientAPI remoteClient)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            string GroupName;
            
            GroupRecord group = m_groupData.GetGroupRecord(GetClientGroupRequestID(remoteClient), GroupID, null);
            if (group != null)
            {
                GroupName = group.GroupName;
            }
            else
            {
                GroupName = "Unknown";
            }

            remoteClient.SendGroupNameReply(GroupID, GroupName);
        }

        private void SendGroupNoticeIM(UUID NoticeID, UUID AgentID, LibreMetaverse.InstantMessageDialog dialog, bool checkMuted)
        {
            // Build notice IIM
            GridInstantMessage msg = CreateGroupNoticeIM(UUID.Zero, NoticeID, (byte)dialog);
            if (msg == null)
                return;     // old bad one stored from offlines?
            UUID sender = new UUID(msg.fromAgentID);

            if (checkMuted)
            {
                m_muteListModule = m_sceneList[0].RequestModuleInterface<IMuteListModule>();
                if (m_muteListModule != null)
                    if (m_muteListModule.IsMuted(sender, AgentID))
                        return;
            }

            bool HasAttachment = (msg.binaryBucket[0] != 0);
            if (HasAttachment)  // save the notice with the session ID, for the member it is sent to
                PendingAttachments.Add(msg.imSessionID, NoticeID, AgentID);

            msg.toAgentID = AgentID.Guid;

            IClientAPI localClient = GetActiveClient(AgentID);
            if (localClient != null)
            {
                if (m_debugEnabled) m_log.InfoFormat("[GROUPS]: Recipient ({0}) is local, delivering group notice directly", localClient.Name);
                localClient.SendInstantMessage(msg);
            }
            else
            {
                // send for offline storage
                if (HasAttachment)  // clean up the cache item added above
                    PendingAttachments.Remove(msg.imSessionID, AgentID);
                // need to reformat this with db storage bucket, not the viewer IM bucket
                // format for database storage
                msg.binaryBucket = GroupNoticeBuckets.WrapOffline(NoticeID, msg.binaryBucket);
                if (m_debugEnabled) m_log.InfoFormat("[GROUPS]: Recipient ({0}) is not local, delivering group notice via TransferModule", msg.toAgentID);
                m_msgTransferModule.SendInstantMessage(msg, delegate(bool success) { if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: Message Sent: {0}", success ? "Succeeded" : "Failed"); });
            }
        }

        private InventoryFolderBase FindRootFolder(ICheckedInventoryStorage storage, UUID groupId)
        {
            try
            {
                return storage.FindFolderForType(groupId, (AssetType)FolderType.Root);
            }
            catch (InventoryStorageException)
            {
            }
            return null;
        }

        private InventoryFolderBase FindCreateGroupStorage(ICheckedInventoryStorage storage, UUID groupId)
        {
            InventoryFolderBase rootFolder = null;
            try
            {
                rootFolder = FindRootFolder(storage, groupId);
                if (rootFolder == null)
                {
                    rootFolder = new InventoryFolderBase();
                    rootFolder.Level = InventoryFolderBase.FolderLevel.Root;
                    rootFolder.Type = (short)FolderType.Root;
                    rootFolder.Owner = groupId;
                    rootFolder.ID = UUID.Random();
                    storage.CreateFolder(groupId, rootFolder);
                }
                return rootFolder;
            }
            catch (InventoryStorageException e)
            {
                m_log.ErrorFormat("[INVENTORY] Exception finding or creating inventory storage for group {0}: {1}\n{2}", groupId.ToString(), e.Message, e.StackTrace);
            }
            return null;
        }

        /// <summary>Stores the item in the group's inventory; false (and logged) when it could not be.</summary>
        private bool StoreGroupItem(UUID groupId, InventoryItemBase item)
        {
            try
            {
                ICheckedInventoryStorage storage = ProviderRegistry.Instance.Get<InventoryProviders>().GetGroupsProvider();
                InventoryFolderBase rootFolder = FindCreateGroupStorage(storage, groupId);
                if (rootFolder != null)
                {
                    // Tell storage to store it in the folder we found above.
                    item.Folder = rootFolder.ID;

                    // In case it's useful for reporting etc, store the original owner.
                    // Since there's no LastOwner field here, store it in the unused group ID field.
                    item.GroupID = item.Owner;
                    item.Owner = groupId;   // required by the Cassandra group storage
                    // A write the store did not complete throws (InventoryWriteFailedException), caught below: a notice must never point
                    // at an item that is not there (issue #77), and that is now the store's doing and not a read-back's (brief 36).
                    storage.CreateItem(groupId, item);
                    return true;
                }
                m_log.ErrorFormat("[INVENTORY] No inventory root for group {0}; item {1} not stored", groupId, item.ID);
            }
            catch (InventoryStorageException e)
            {
                m_log.ErrorFormat("[INVENTORY] Exception adding new group inventory item for group {0}: {1}\n{2}", groupId.ToString(), e.Message, e.StackTrace);
            }
            return false;
        }

        /// <summary>Removes an item from the group's inventory, for a notice that was not created; logged when it cannot be.</summary>
        private void PurgeGroupItem(UUID groupId, UUID itemId)
        {
            try
            {
                ProviderRegistry.Instance.Get<InventoryProviders>().GetGroupsProvider().PurgeItem(groupId, itemId);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[INVENTORY] Could not remove item {0} from the inventory of group {1}; it may remain there without a notice: {2}", itemId, groupId, e.Message);
            }
        }

        /// <summary>Whether the agent's roles in the group let them send notices.</summary>
        private bool CanSendNotices(GroupRequestID requestID, UUID agentId, UUID groupId)
        {
            GroupMembershipData membership = m_groupData.GetAgentGroupMembership(requestID, agentId, groupId);
            return membership != null && (membership.GroupPowers & (ulong)GroupPowers.SendNotices) != 0;
        }

        private InventoryItemBase FetchGroupItem(UUID groupId, UUID itemId)
        {
            InventoryItemBase item;
            try
            {
                ICheckedInventoryStorage storage = ProviderRegistry.Instance.Get<InventoryProviders>().GetGroupsProvider();
                item = storage.GetItem(groupId, itemId, UUID.Zero);
                if (item != null)   // the storage returns null for an item that is not there
                {
                    // owner field is the group, let's restore the owner ID we stored in the group field
                    item.Owner = item.GroupID;
                    item.GroupID = UUID.Zero;
                }
            }
            catch (InventoryStorageException e)
            {
                // Seen by an operator when a recipient is told "item not found" (brief 33): ids and the reason, nothing of the notice.
                m_log.WarnFormat("[INVENTORY] Could not fetch inventory item {0} for group {1}: {2}", itemId, groupId, e.Message);
                item = null;
            }
            return item;
        }

        private InventoryItemBase AddToGroupInventory(IClientAPI remoteClient, GroupRecord group, InventoryItemBase item)
        {
            Scene scene = (Scene)remoteClient.Scene;
            InventoryItemBase itemCopy = scene.InventoryItemForGroup(group.GroupID, remoteClient.AgentId, item.ID);
            if (itemCopy != null && StoreGroupItem(group.GroupID, itemCopy))
                return itemCopy;

            return null;
        }

        private InventoryItemBase DeliverGroupInventory(IClientAPI remoteClient, UUID groupId, InventoryItemBase item)
        {
            Scene scene = (Scene)remoteClient.Scene;
            // When delivering from a group notice, senderID is the group ID and senderUserInfo is null. Item is delivered to user.
            return scene.CheckDeliverGroupItem(item, remoteClient.AgentId, groupId, null);
        }

        private InventoryItemBase FindInventoryItem(UUID ownerId, UUID itemId)
        {
            try
            {
                ICheckedInventoryStorage provider = ProviderRegistry.Instance.Get<InventoryProviders>().GetGroupsProvider();
                return provider.GetItem(ownerId, itemId, UUID.Zero);
            }
            catch (InventoryStorageException)
            {
                // don't report "not found" errors here.
            }

            return null;
        }

        private void OnInstantMessage(IClientAPI remoteClient, GridInstantMessage im)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            // A message that comes from the grid (OnGridInstantMessage) has no client behind it, and anyone who can post to the region's XML-RPC port can
            // write one. Everything below that acts for an agent, answering an invitation or sending a notice, is done only for the agent's own client.

            // Group invitations
            if (remoteClient != null && ((im.dialog == (byte)InstantMessageDialog.GroupInvitationAccept) || (im.dialog == (byte)InstantMessageDialog.GroupInvitationDecline)))
            {
                UUID inviteID = new UUID(im.imSessionID);
                BeginAction();
                GroupInviteInfo inviteInfo = m_groupData.GetAgentToGroupInvite(GetClientGroupRequestID(remoteClient), inviteID);

                if (inviteInfo == null)
                {
                    // Unknown invitation, or the group database is away: the second says so to the resident.
                    AlertIfUnavailable(remoteClient);
                }
                else
                {
                    if (m_debugEnabled)
                        m_log.DebugFormat("[GROUPS]: Invite is for Agent {0} to Group {1}.", inviteInfo.AgentID, inviteInfo.GroupID);

                    // The client's own agent answers, whatever the message says it is from; an invitation sent to somebody else is not answered at all.
                    AnswerInvitation(remoteClient, inviteInfo, im.dialog == (byte)InstantMessageDialog.GroupInvitationAccept);
                }
            }

            // Group notices
            if ((im.dialog == (byte)InstantMessageDialog.GroupNotice))
            {
                if (!m_groupNoticesEnabled)
                {
                    return;
                }
                if (im.offline != 0)
                {
                    // Delivery of stored (offline) IMs is handled by the caller
                    return;
                }
                if (remoteClient == null)
                    return;   // a notice is sent by a member's own viewer; one that arrives from the grid is nobody's

                UUID GroupID = new UUID(im.toAgentID);
                BeginAction();
                GroupRecord group = m_groupData.GetGroupRecord(GetClientGroupRequestID(remoteClient), GroupID, null);
                if (group == null)
                {
                    if (!AlertIfUnavailable(remoteClient))
                        m_log.ErrorFormat("[GROUPS]: Failed to find notice group {0}", GroupID);
                    return;
                }

                // Before anything is copied or stored: only a member whose role may send notices gets to put an item in the
                // group's inventory (the provider checks again when it stores the notice, which is too late for the item).
                if (!CanSendNotices(GetClientGroupRequestID(remoteClient), remoteClient.AgentId, GroupID))
                {
                    if (AlertIfUnavailable(remoteClient))
                        return;

                    m_log.WarnFormat("[GROUPS]: {0} has no permission to send notices for group {1}; notice refused", remoteClient.AgentId, GroupID);
                    remoteClient.SendAgentAlertMessage("You do not have permission to send notices to this group.", false);
                    return;
                }

                UUID NoticeID = UUID.Random();
                // The viewer sends "subject|message". Input from the viewer: a message without the bar is refused, never thrown on.
                int bar = im.message == null ? -1 : im.message.IndexOf('|');
                if (bar < 0)
                {
                    // Ids and the length only: an IM can be private.
                    m_log.ErrorFormat("[GROUPS]: Notice for group {0} from {1} has no subject separator ({2} characters); refused",
                        GroupID, im.fromAgentID, im.message == null ? 0 : im.message.Length);
                    if (remoteClient != null)
                        remoteClient.SendAgentAlertMessage("Notice could not be read.", false);
                    return;
                }
                string Subject = im.message.Substring(0, bar);
                string Message = im.message.Substring(bar + 1);

                byte[] bucket;
                InventoryItemBase groupItem = null;

                UUID itemId, ownerID;
                GroupNoticeBuckets.ViewerBucketKind bucketKind = GroupNoticeBuckets.ParseViewerBucket(im.binaryBucket, out itemId, out ownerID);
                if (bucketKind == GroupNoticeBuckets.ViewerBucketKind.Unreadable)
                {
                    // Not logged with its content: an IM can be private. The length is enough to recognise it.
                    m_log.ErrorFormat("[GROUPS]: Notice for group {0} from {1} has an attachment bucket that cannot be read ({2} bytes); refused",
                        GroupID, im.fromAgentID, im.binaryBucket == null ? 0 : im.binaryBucket.Length);
                    if (remoteClient != null)
                        remoteClient.SendAgentAlertMessage("Notice attachment could not be read.", false);
                    return;
                }

                if (bucketKind == GroupNoticeBuckets.ViewerBucketKind.NoAttachment)
                {
                    // Sending a notice without an attachment
                    bucket = GroupNoticeBuckets.FormatStoredWithoutAttachment(GroupID);
                }
                else
                {
                    // Sending a notice with an attachment
                    if (ownerID != remoteClient.AgentId)
                    {
                        m_log.ErrorFormat("[GROUPS]: Notice attachment in group {0} not owned {1} by the user sending it {2}", GroupID.ToString(), ownerID.ToString(), remoteClient.AgentId);
                        return;
                    }

                    CachedUserInfo ownerUserInfo = m_sceneList[0].CommsManager.UserService.GetUserDetails(ownerID);
                    if (ownerUserInfo == null)
                    {
                        m_log.ErrorFormat("[GROUPS]: Failed to find notice sender {0} for item {1}", ownerID, itemId);
                        return;
                    }

                    InventoryItemBase item = ownerUserInfo.FindItem(itemId);
                    if (item == null)
                    {
                        m_log.ErrorFormat("[GROUPS]: Item {0} not found for notice sender {1}", itemId, ownerID);
                        return;
                    }

                    if (!m_sceneList[0].Permissions.BypassPermissions())
                    {
                        if (((item.CurrentPermissions & (uint)PermissionMask.Transfer) == 0) ||
                            ((item.CurrentPermissions & (uint)PermissionMask.Copy) == 0))
                        {
                            remoteClient.SendAgentAlertMessage("Notice attachments must be copyable and transferable.", false);
                            return;
                        }
                    }

                    // Clone the item for storage as a group-owned item in the db that is NOT in any user's inventory.
                    groupItem = AddToGroupInventory(remoteClient, group, item);
                    if (groupItem == null)
                    {
                        // No notice that points at an item that is not there (the recipient would be told "item not found").
                        m_log.ErrorFormat("[GROUPS]: Notice attachment item {0} from {1} could not be saved to the inventory of group {2}; notice not created", itemId, remoteClient.AgentId, GroupID);
                        remoteClient.SendAgentAlertMessage("Attachment could not be saved to the group's inventory.", false);
                        return;
                    }

                    // format for database storage
                    bucket = GroupNoticeBuckets.FormatStored(true, (byte)groupItem.AssetType, GroupID, groupItem.ID, NoticeID, item.Name);
                }
                bool noticeAdded = false;
                try
                {
                    noticeAdded = m_groupData.AddGroupNotice(GetClientGroupRequestID(remoteClient), GroupID, NoticeID, remoteClient.Name, Subject, Message, bucket);
                }
                catch (Exception e)
                {
                    // Ids and the reason: the text of the notice is not logged.
                    m_log.ErrorFormat("[GROUPS]: Notice {0} for group {1} from {2} could not be stored: {3}", NoticeID, GroupID, remoteClient.AgentId, e.Message);
                }
                if (!noticeAdded && groupItem != null)
                {
                    // The item was copied for this notice and nothing points at it now: take it out again, and say so.
                    PurgeGroupItem(GroupID, groupItem.ID);
                }
                if (!noticeAdded)
                {
                    if (!AlertIfUnavailable(remoteClient))
                        remoteClient.SendAgentAlertMessage("Notice could not be saved.", false);
                }
                else
                {
                    // Once added to the DB above with owner ID, replace that with the GroupID that the viewers need
                    GroupID.ToBytes(bucket, 2);         // 16-byte UUID
                    if (OnNewGroupNotice != null)
                    {
                        OnNewGroupNotice(GroupID, NoticeID);
                    }

                    // Get the list of users who have this sender muted.
                    List<UUID> muters;
                    m_muteListModule = m_sceneList[0].RequestModuleInterface<IMuteListModule>();
                    if (m_muteListModule != null)
                        muters = m_muteListModule.GetInverseMuteList(remoteClient.AgentId);
                    else
                        muters = new List<UUID>();
                    // Send notice out to everyone that wants notices
                    foreach (GroupMembersData member in m_groupData.GetGroupMembers(GetClientGroupRequestID(remoteClient), GroupID, false))
                    {
                        // GP_NOTICES_RECEIVE: "Receive Notices and View Notice History". A member whose roles lack it is not sent the notice.
                        if (member.AcceptNotices && (member.AgentPowers & (ulong)GroupPowers.ReceiveNotices) != 0 && !muters.Contains(member.AgentID))
                        {
                            SendGroupNoticeIM(NoticeID, member.AgentID, LibreMetaverse.InstantMessageDialog.GroupNotice, false);
                        }
                    }
                }
            }
            if (im.dialog == (byte)InstantMessageDialog.GroupNoticeInventoryDeclined && remoteClient != null)
            {
                if (m_debugEnabled) m_log.InfoFormat("[GROUPS]: Declined - removing session {0}", im.imSessionID);
                PendingAttachments.Remove(im.imSessionID, remoteClient.AgentId);
            }
            if (im.dialog == (byte)InstantMessageDialog.GroupNoticeInventoryAccepted && remoteClient != null)
            {
                // The entry is the member's own: the IM session id is random but it travels in the clear to the viewer, and it is no right to someone else's notice.
                UUID NoticeID;
                if (!PendingAttachments.TryTake(im.imSessionID, remoteClient.AgentId, out NoticeID))
                {
                    m_log.WarnFormat("[GROUPS]: Accepted attachment for session {0} - not pending in this process", im.imSessionID);
                    remoteClient.SendAgentAlertMessage(NoticeNotPending, false);
                    return;
                }

                if (m_debugEnabled) m_log.InfoFormat("[GROUPS]: Accepted attachment for session {0} notice {1}", im.imSessionID, NoticeID);

                GroupNoticeInfo notice = m_groupData.GetGroupNotice(GetClientGroupRequestID(remoteClient), NoticeID);
                if (notice == null)
                {
                    remoteClient.SendAgentAlertMessage("Could not find the required group notice.", false);
                    return;
                }
                InitializeNoticeFromBucket(notice);

                UUID groupId = notice.GroupID;
                UUID itemId = notice.noticeData.ItemID;

                // The notice was sent to them, perhaps a while ago: they must still be in the group and still hold the power to receive its notices, and they
                // take an attachment once (an accept of a notice opened again is the same attachment), per process and per day.
                if (!MayReadNotices(remoteClient, groupId))
                {
                    remoteClient.SendAgentAlertMessage(AttachmentNotAllowed, false);
                    return;
                }
                if (PendingAttachments.HasTaken(NoticeID, remoteClient.AgentId))
                {
                    remoteClient.SendAgentAlertMessage(AttachmentAlreadyTaken, false);
                    return;
                }

                // we need a userInfo structure to get the sessionID to use in case the inventory service needs a secure service connection
                CachedUserInfo userInfo = m_sceneList[0].CommsManager.UserService.GetUserDetails(remoteClient.AgentId);
                if (userInfo == null)
                {
                    m_log.ErrorFormat("[GROUPS]: Failed to find notice recipient {0} for item {1}", remoteClient.AgentId, itemId);
                    remoteClient.SendAgentAlertMessage("Attachment not saved - user profile not found.", false);
                    return;
                }
                
                InventoryItemBase groupItem = FetchGroupItem(groupId, itemId);
                if (groupItem == null)  // For now support fallback to the legacy inventory system.
                    groupItem = FindInventoryItem(groupId, itemId);

                if (groupItem != null) {
                    InventoryItemBase deliveredItem = DeliverGroupInventory(remoteClient, groupId, groupItem);
                    if (deliveredItem != null)
                    {
                        PendingAttachments.MarkTaken(NoticeID, remoteClient.AgentId);
                        remoteClient.SendInventoryItemCreateUpdate(deliveredItem, 0);
                        remoteClient.SendAgentAlertMessage("Group notice attachment '"+groupItem.Name+"' saved to inventory.", false);
                    }
                    else
                    {
                        remoteClient.SendAgentAlertMessage("Attachment not saved - delivery failed.", false);
                        m_log.ErrorFormat("[GROUPS]: Failed to deliver notice attachment {0} for {1}", itemId, remoteClient.AgentId);
                    }
                }
                else
                {
                    remoteClient.SendAgentAlertMessage("Attachment not saved - item not found.", false);
                    m_log.ErrorFormat("[GROUPS]: Missing notice attachment {0} for {1}", itemId, remoteClient.AgentId);
                }
                if (m_debugEnabled) m_log.InfoFormat("[GROUPS]: Accepted and completed for session {0}", im.imSessionID);
            }
            
            // Dialog 210 was a note to the ejector about an ejection. EjectGroupMemberRequest gives it to the ejector's own client directly (the ejector is the
            // one who asked, in this region), so it never needs to arrive here; and this handler took the sender field for a group and told the "ejectee" in
            // it to drop that group and showed them the text. Nothing but a forger sends one to a viewer or posts one through the grid, so it is ignored.
            if (im.dialog == 210)
            {
                m_log.WarnFormat("[GROUPS]: A message of dialog 210 for {0} {1} was ignored", im.toAgentID, remoteClient == null ? "from the grid" : "from client " + remoteClient.AgentId);
            }
        }

        private void OnGridInstantMessage(GridInstantMessage msg)
        {
            if (m_debugEnabled) m_log.InfoFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            // Trigger the above event handler
            OnInstantMessage(null, msg);

            // If a message from a group arrives here, it may need to be forwarded to a local client
            if (msg.fromGroup == true)
            {
                switch (msg.dialog)
                {
                    case (byte)InstantMessageDialog.GroupInvitation:
                    case (byte)InstantMessageDialog.GroupNotice:
                        UUID toAgentID = new UUID(msg.toAgentID);
                        IClientAPI localClient = GetActiveClient(toAgentID);
                        if (localClient != null)
                        {
                            if (msg.dialog == (byte)InstantMessageDialog.GroupInvitation)
                            {
                                localClient.SendInstantMessage(msg);    // send it directly
                            }
                            if (msg.dialog == (byte)InstantMessageDialog.GroupNotice)
                            {
                                // offline format has 0xFF000000 and noticeID before the viewer IM bucket
                                UUID NoticeID;
                                byte[] bucket;
                                if (!GroupNoticeBuckets.TryUnwrapOffline(msg.binaryBucket, out NoticeID, out bucket))
                                    localClient.SendInstantMessage(msg);    // send it directly
                                else
                                {   // convert from offline bucket to viewer IM bucket; only the notice id is needed, the rest is rebuilt
                                    msg.binaryBucket = bucket;
                                    SendGroupNoticeIM(NoticeID, localClient.AgentId, LibreMetaverse.InstantMessageDialog.GroupNotice, true);
                                }
                            }
                        }
                        break;
                }
            }
        }

        private void OnCompleteMovementToRegion(ScenePresence SP)
        {
            SendAgentGroupDataUpdate(SP.ControllingClient, SP.UUID);
        }

        #endregion

        #region IGroupsModule Members

        public event NewGroupNotice OnNewGroupNotice;

        public GroupRecord GetGroupRecord(UUID GroupID)
        {
            return m_groupData.GetGroupRecord(null, GroupID, null);
        }

        public void ActivateGroup(IClientAPI remoteClient, UUID groupID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            if (groupID != UUID.Zero)
                if (!m_groupData.IsAgentInGroup(groupID, remoteClient.AgentId))
                    return;

            m_groupData.SetAgentActiveGroup(GetClientGroupRequestID(remoteClient), remoteClient.AgentId, groupID);

            // Changing active group changes title, active powers, all kinds of things
            // anyone who is in any region that can see this client, should probably be 
            // updated with new group info.  At a minimum, they should get ScenePresence
            // updated with new title.
            UpdateAllClientsWithGroupInfo(remoteClient.AgentId);
        }

        public bool IsAgentInGroup(UUID agentID, UUID groupID)
        {
            return m_groupData.IsAgentInGroup(groupID, agentID);
        }

        public bool IsAgentInGroup(IClientAPI remoteClient, UUID groupID)
        {
            if (remoteClient == null)
                return false;   // we don't know who to check

            // Use the known in-memory group membership data if available before going to db.
            return remoteClient.IsGroupMember(groupID);
        }

        /// <summary>
        /// Get the Role Titles for an Agent, for a specific group
        /// </summary>
        public List<GroupTitlesData> GroupTitlesRequest(IClientAPI remoteClient, UUID groupID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            GroupRequestID grID = GetClientGroupRequestID(remoteClient);

            List<GroupRolesData> agentRoles = m_groupData.GetAgentGroupRoles(grID, remoteClient.AgentId, groupID);
            GroupMembershipData agentMembership = m_groupData.GetAgentGroupMembership(grID, remoteClient.AgentId, groupID);

            List<GroupTitlesData> titles = new List<GroupTitlesData>();
            foreach (GroupRolesData role in agentRoles)
            {
                GroupTitlesData title = new GroupTitlesData();
                title.Name = role.Name;
                if (agentMembership != null)
                {
                    title.Selected = agentMembership.ActiveRole == role.RoleID;
                }
                title.UUID = role.RoleID;

                titles.Add(title);
            }

            return titles;
        }

        // Internal system calls to this will pass null, null, UUID.Zero, groupID
        public List<GroupMembersData> GroupMembersRequest(IClientAPI remoteClient, Scene scene, UUID agentID, UUID groupID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            GroupRequestID requestID = new GroupRequestID();

            bool ownersOnly = false; // assume it's a system request unless a specific client was passed in
            if (remoteClient != null)
            {
                requestID = GetClientGroupRequestID(remoteClient);
                if (scene == null)
                    scene = (Scene)remoteClient.Scene;
                agentID = remoteClient.AgentId;
            }
            if (scene != null)
                ownersOnly = !(scene.Permissions.IsGod(agentID) || IsAgentInGroup(agentID, groupID));

            List<GroupMembersData> data = m_groupData.GetGroupMembers(requestID, groupID, ownersOnly);
            if (m_debugEnabled)
            {
                foreach (GroupMembersData member in data)
                {
                    m_log.DebugFormat("[GROUPS]: {0} {1}", member.AgentID, member.Title);
                }
            }

            return data;
        }

        public List<GroupRolesData> GroupRoleDataRequest(IClientAPI remoteClient, UUID groupID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            // A non-member may read a group's profile, as the viewer's group search shows it, and nothing else (brief 38, decision 8a).
            if (!IsMemberOrGod(remoteClient, groupID))
                return new List<GroupRolesData>();

            List<GroupRolesData> data = m_groupData.GetGroupRoles(GetClientGroupRequestID(remoteClient), groupID);

            if (m_debugEnabled)
            {
                foreach (GroupRolesData member in data)
                {
                    m_log.DebugFormat("[GROUPS]: {0} {1}", member.Title, member.Members);
                }
            }

            return data;

        }

        public List<GroupRoleMembersData> GroupRoleMembersRequest(IClientAPI remoteClient, UUID groupID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            if (!IsMemberOrGod(remoteClient, groupID))
                return new List<GroupRoleMembersData>();

            List<GroupRoleMembersData> data = m_groupData.GetGroupRoleMembers(GetClientGroupRequestID(remoteClient), groupID);

            if (m_debugEnabled)
            {
                foreach (GroupRoleMembersData member in data)
                {
                    m_log.DebugFormat("[GROUPS]: Av: {0}  Role: {1}", member.MemberID, member.RoleID);
                }
            }
            
            return data;


        }

        public GroupProfileData GroupProfileRequest(IClientAPI remoteClient, UUID groupID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            GroupProfileData profile = new GroupProfileData();

            GroupRequestID grID = GetClientGroupRequestID(remoteClient);

            GroupRecord groupInfo = m_groupData.GetGroupRecord(GetClientGroupRequestID(remoteClient), groupID, null);
            if (groupInfo != null)
            {
                profile.AllowPublish = groupInfo.AllowPublish;
                profile.Charter = groupInfo.Charter;
                profile.FounderID = groupInfo.FounderID;
                profile.GroupID = groupID;
                profile.GroupMembershipCount = m_groupData.GetGroupMembers(grID, groupID, false).Count;
                profile.GroupRolesCount = m_groupData.GetGroupRoles(grID, groupID).Count;
                profile.InsigniaID = groupInfo.GroupPicture;
                profile.MaturePublish = groupInfo.MaturePublish;
                profile.MembershipFee = groupInfo.MembershipFee;
                profile.Money = 0; // TODO: Get this from the currency server?
                profile.Name = groupInfo.GroupName;
                profile.OpenEnrollment = groupInfo.OpenEnrollment;
                profile.OwnerRole = groupInfo.OwnerRoleID;
                profile.ShowInList = groupInfo.ShowInList;
            }

            GroupMembershipData memberInfo = m_groupData.GetAgentGroupMembership(grID, remoteClient.AgentId, groupID);
            if (memberInfo != null)
            {
                profile.MemberTitle = memberInfo.GroupTitle;
                profile.PowersMask = memberInfo.GroupPowers;
            }

            return profile;
        }

        public GroupMembershipData[] GetMembershipData(UUID agentID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            return m_groupData.GetAgentGroupMemberships(null, agentID).ToArray();
        }

        public GroupMembershipData GetMembershipData(UUID groupID, UUID agentID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            return m_groupData.GetAgentGroupMembership(null, agentID, groupID);
        }

        // Returns null on error, empty list if not in any groups.
        public List<UUID> GetAgentGroupList(UUID agentID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            return m_groupData.GetAgentGroupList(null, agentID);
        }

        public void UpdateGroupInfo(IClientAPI remoteClient, UUID groupID, string charter, bool showInList, UUID insigniaID, int membershipFee, bool openEnrollment, bool allowPublish, bool maturePublish)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            // TODO: Security Check?

            m_groupData.UpdateGroup(GetClientGroupRequestID(remoteClient), groupID, charter, showInList, insigniaID, membershipFee, openEnrollment, allowPublish, maturePublish);
        }

        public void SetGroupAcceptNotices(IClientAPI remoteClient, UUID groupID, bool acceptNotices, bool listInProfile)
        {
            // TODO: Security Check?
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            m_groupData.SetAgentGroupInfo(GetClientGroupRequestID(remoteClient), remoteClient.AgentId, groupID, acceptNotices, listInProfile);
        }

        public UUID CreateGroup(IClientAPI remoteClient, string name, string charter, bool showInList, UUID insigniaID, int membershipFee, bool openEnrollment, bool allowPublish, bool maturePublish)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            GroupRequestID grID = GetClientGroupRequestID(remoteClient);

            // The name that is stored is the one that is looked for: one line, nothing invisible (GroupText), and composed (NFC), so the same name typed decomposed is the same name.
            name = GroupText.Name(name).Normalize(System.Text.NormalizationForm.FormC);
            BeginAction();
            if (m_groupData.GetGroupRecord(grID, UUID.Zero, name) != null)
            {
                remoteClient.SendCreateGroupReply(UUID.Zero, false, "A group with the same name already exists.");
                return UUID.Zero;
            }

            IScene scene = (remoteClient == null) ? m_sceneList[0] : remoteClient.Scene;
            IMoneyModule mm = scene.RequestModuleInterface<IMoneyModule>();
            if (mm == null)
            {
                remoteClient.SendAgentAlertMessage("Server configuration error - cannot create group without money module.", false);
                return UUID.Zero;
            }

            if (!mm.GroupCreationCovered(remoteClient.AgentId)) {
                remoteClient.SendAgentAlertMessage("Unable to create group. Insufficient funds.", false);
                return UUID.Zero;
            }

            // Charge first, create second (handoff brief 117): a group is created only once it is paid for, and the charge goes back when it could not be created (a name that cannot be used
            // included: when creation is priced, such an attempt leaves a charge and its refund on the record). Where creation is free (the default) there is nothing to charge or give back.
            if (!mm.ApplyGroupCreationCharge(remoteClient.AgentId))
            {
                remoteClient.SendAgentAlertMessage("Unable to create group. The fee could not be charged.", false);
                return UUID.Zero;
            }

            UUID groupID;
            try
            {
                groupID = m_groupData.CreateGroup(grID, name, charter, showInList, insigniaID, membershipFee, openEnrollment, allowPublish, maturePublish, remoteClient.AgentId);
            }
            catch (Exception e)
            {
                // The store threw after the fee was taken (review F5(c)): no group was made that this code knows of, so the fee goes back, and the viewer is told as for any other failure.
                m_log.ErrorFormat("[GROUPS]: Creating a group failed after its fee was charged ({0}); the fee is refunded", e.GetType().Name);
                mm.RefundCharge(remoteClient.AgentId, mm.GetEconomyData().PriceGroupCreate, "Group creation charge refunded");
                remoteClient.SendCreateGroupReply(UUID.Zero, false, "Server error attempting to create group (try again later).");
                return UUID.Zero;
            }
            if (groupID == UUID.Zero && (m_groupData as NativeGroupDataProvider)?.TakeNameRefusal() == true)
            {
                // A look-alike of another group's name, or a reserved one (handoff brief 62, part B): one answer that says neither which rule nor which group. The fee goes back.
                mm.RefundCharge(remoteClient.AgentId, mm.GetEconomyData().PriceGroupCreate, "Group creation charge refunded");
                remoteClient.SendCreateGroupReply(UUID.Zero, false, "That group name cannot be used.");
                return UUID.Zero;
            }

            if (groupID == UUID.Zero)
            {
                mm.RefundCharge(remoteClient.AgentId, mm.GetEconomyData().PriceGroupCreate, "Group creation charge refunded");
                AlertIfUnavailable(remoteClient);
                remoteClient.SendCreateGroupReply(groupID, true, "Server error attempting to create group (try again later).");
                return UUID.Zero;
            }

            remoteClient.SendCreateGroupReply(groupID, true, "Group created successfully.");

            // Update the founder with new group information.
            SendAgentGroupDataUpdate(remoteClient, remoteClient.AgentId);
            ReconcileSoundsOf(remoteClient);
            return groupID;
        }

        public GroupNoticeData[] GroupNoticesListRequest(IClientAPI remoteClient, UUID groupID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            // The UDP handler asks the client's own cache of its groups first; this is the check that does not depend on it (brief 38, decision 8a).
            if (!MayReadNotices(remoteClient, groupID))
                return new GroupNoticeData[0];

            return m_groupData.GetGroupNotices(GetClientGroupRequestID(remoteClient), groupID).ToArray();
        }

        /// <summary>
        /// Get the title of the agent's current role.
        /// </summary>
        public string GetGroupTitle(UUID avatarID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            GroupMembershipData membership = m_groupData.GetAgentActiveMembership(null, avatarID);
            if (membership != null)
            {
                return membership.GroupTitle;
            } 
            return String.Empty;
        }

        /// <summary>
        /// Change the current Active Group Role for Agent
        /// </summary>
        public void GroupTitleUpdate(IClientAPI remoteClient, UUID groupID, UUID titleRoleID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            m_groupData.SetAgentActiveGroupRole(GetClientGroupRequestID(remoteClient), remoteClient.AgentId, groupID, titleRoleID);

            // TODO: Not sure what all is needed here, but if the active group role change is for the group
            // the client currently has set active, then we need to do a scene presence update too
            // if (m_groupData.GetAgentActiveMembership(remoteClient.AgentId).GroupID == GroupID)
                
            UpdateAllClientsWithGroupInfo(remoteClient.AgentId);
        }


        public void GroupRoleUpdate(IClientAPI remoteClient, UUID groupID, UUID roleID, string name, string description, string title, ulong powers, byte updateType)
        {
            // One line, no control, bidi or zero width characters (GroupText; the provider does the same on every write).
            name = GroupText.Name(name);
            description = GroupText.Name(description);
            title = GroupText.Name(title);

            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            // TODO: Security Checks?

            GroupRequestID grID = GetClientGroupRequestID(remoteClient);

            bool changed = false;

            switch ((LibreMetaverse.GroupRoleUpdate)updateType)
            {
                case LibreMetaverse.GroupRoleUpdate.Create:
                    changed = m_groupData.AddGroupRole(grID, groupID, UUID.Random(), name, description, title, powers, false);
                    if (!changed && remoteClient != null && m_groupData.GetGroupRoles(grID, groupID).Count >= NativeGroupDataProvider.MaximumRolesPerGroup
                        && m_groupData.IsAgentInGroup(groupID, remoteClient.AgentId))
                        remoteClient.SendAgentAlertMessage("A group can have at most " + NativeGroupDataProvider.MaximumRolesPerGroup + " roles.", false);
                    break;

                case LibreMetaverse.GroupRoleUpdate.Delete:
                    changed = m_groupData.RemoveGroupRole(grID, groupID, roleID);
                    break;

                case LibreMetaverse.GroupRoleUpdate.UpdateAll:
                case LibreMetaverse.GroupRoleUpdate.UpdateData:
                case LibreMetaverse.GroupRoleUpdate.UpdatePowers:
                    changed = m_groupData.UpdateGroupRole(grID, groupID, roleID, name, description, title, powers);
                    break;

                case LibreMetaverse.GroupRoleUpdate.NoUpdate:
                default:
                    // No Op
                    break;

            }

            // Only a stored change is announced, and at most once a second for the group, whichever packets or blocks made it.
            if (changed)
                m_pushes.Request(groupID);
        }

        public void GroupRoleChanges(IClientAPI remoteClient, UUID groupID, UUID roleID, UUID memberID, uint changes)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);
            // Todo: Security check

            GroupRequestID grID = GetClientGroupRequestID(remoteClient);

            bool changed = false;

            switch (changes)
            {
                case 0:
                    // Add
                    changed = m_groupData.AddAgentToGroupRole(grID, grID.AgentID, memberID, groupID, roleID, false);

                    break;
                case 1:
                    // Remove
                    changed = m_groupData.RemoveAgentFromGroupRole(grID, memberID, groupID, roleID);
                    
                    break;
                default:
                    m_log.ErrorFormat("[GROUPS]: {0} does not understand changes == {1}", System.Reflection.MethodBase.GetCurrentMethod().Name, changes);
                    break;
            }

            if (changed)
                m_pushes.Request(groupID);
        }

        public void GroupNoticeRequest(IClientAPI remoteClient, UUID groupNoticeID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            GroupRequestID grID = GetClientGroupRequestID(remoteClient);

            GroupNoticeInfo notice = m_groupData.GetGroupNotice(grID, groupNoticeID);
            if (notice != null)
            {
                if (!MayReadNotices(remoteClient, notice.GroupID))
                    return;

                InitializeNoticeFromBucket(notice);

                SendGroupNoticeIM(groupNoticeID, remoteClient.AgentId, LibreMetaverse.InstantMessageDialog.GroupNoticeRequested, true);
            }

        }

        // The bucket formats are in GroupNoticeBuckets: the database-stored one (two layouts), the viewer's IM one and the offline one.
        private void InitializeNoticeFromBucket(GroupNoticeInfo notice)
        {
            GroupNoticeBuckets.StoredNotice stored = GroupNoticeBuckets.ReadStored(notice.BinaryBucket);

            // Initialize the remaining notice fields from bucket data.
            notice.noticeData.HasAttachment = stored.HasAttachment;
            notice.noticeData.AssetType = stored.AssetType;
            notice.noticeData.OwnerID = stored.OwnerId;
            notice.noticeData.ItemID = stored.ItemId;
            notice.noticeData.Attachment = stored.Name;
        }

        public GridInstantMessage CreateGroupNoticeIM(UUID agentID, UUID groupNoticeID, byte dialog)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            GridInstantMessage msg = new GridInstantMessage();
            msg.imSessionID = UUID.Random().Guid;
            msg.toAgentID = agentID.Guid;
            msg.dialog = dialog;
            msg.fromGroup = true;
            msg.offline = (byte)1; // Allow this message to be stored offline for fetch on login
            msg.ParentEstateID = 0;
            msg.Position = Vector3.Zero;
            msg.RegionID = UUID.Zero.Guid;
    
            GroupNoticeInfo notice = m_groupData.GetGroupNotice(null, groupNoticeID);
            if (notice == null)
                return null;
            InitializeNoticeFromBucket(notice);

            msg.fromAgentID = notice.GroupID.Guid;
            msg.timestamp = notice.noticeData.Timestamp;
            msg.fromAgentName = notice.noticeData.FromName;
            msg.message = notice.noticeData.Subject + "|" + notice.Message;

            bool HasAttachment = notice.noticeData.HasAttachment;
            int nameLen = notice.noticeData.Attachment.Length;
            if (nameLen < 1)
            {
                HasAttachment = false;
                nameLen = 0;
            }

            msg.binaryBucket = GroupNoticeBuckets.FormatForIM(HasAttachment, notice.noticeData.AssetType, notice.GroupID, notice.noticeData.Attachment);

            return msg;
        }

        public void SendAgentGroupDataUpdate(IClientAPI remoteClient)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            // Send agent information about his groups
            SendAgentGroupDataUpdate(remoteClient, remoteClient.AgentId);
        }

        public void JoinGroupRequest(IClientAPI remoteClient, UUID groupID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            // Should check to see if OpenEnrollment, or if there's an outstanding invitation
            BeginAction();
            if (m_groupData.AddAgentToGroup(GetClientGroupRequestID(remoteClient), remoteClient.AgentId, groupID, UUID.Zero, false))
            {

                remoteClient.SendJoinGroupReply(groupID, true);

                // Should this send updates to everyone in the group?
                SendAgentGroupDataUpdate(remoteClient, remoteClient.AgentId);
                ReconcileSoundsOf(remoteClient);
            }
            else
            {
                AlertIfUnavailable(remoteClient);
                remoteClient.SendJoinGroupReply(groupID, false);
            }
        }

        public void LeaveGroupRequest(IClientAPI remoteClient, UUID groupID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            int rc = m_groupData.RemoveAgentFromGroup(GetClientGroupRequestID(remoteClient), remoteClient.AgentId, remoteClient.AgentId, groupID);
            if (rc == 0)
            {

                remoteClient.SendLeaveGroupReply(groupID, true);

                remoteClient.SendAgentDropGroup(groupID);

                // SL sends out notifcations to the group messaging session that the person has left
                // Should this also update everyone who is in the group?
                SendAgentGroupDataUpdate(remoteClient, remoteClient.AgentId);
                ReconcileSoundsOf(remoteClient);
            }
        }

        /// <summary>
        /// A membership of the client's agent changed and its lists of groups are fresh: who hears whom on a parcel that allows a group's members only may have changed in its region (ADR 0049 point 7). Every place
        /// that sends an agent its groups after a change of its memberships asks this, as <see cref="UpdateAllClientsWithGroupInfo"/> does for every scene.
        /// </summary>
        private static void ReconcileSoundsOf(IClientAPI client)
        {
            (client?.Scene as Scene)?.ReconcileAvatarSounds();
        }

        // agentID and agentName are only used if remoteClient is null.
        // agentID/agentName is the requesting user, typically owner of the script requesting it.
        public int EjectGroupMemberRequest(IClientAPI remoteClient, UUID agentID, string agentName, UUID groupID, UUID ejecteeID)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            GroupRequestID grID = GetClientGroupRequestID(remoteClient);
            IScene scene = m_sceneList[0];
            if (remoteClient != null)
            {
                agentID = remoteClient.AgentId;
                agentName = remoteClient.Name;
                scene = remoteClient.Scene;
            }

            int rc = m_groupData.RemoveAgentFromGroup(grID, agentID, ejecteeID, groupID);
            if (rc != 0)
                return rc;
            // After this point, always return SUCCESS.

            if (remoteClient != null)
                remoteClient.SendEjectGroupMemberReply(remoteClient.AgentId, groupID, true);

            GroupRecord groupInfo = m_groupData.GetGroupRecord(grID, groupID, null);
            UserProfileData userProfile = m_sceneList[0].CommsManager.UserService.GetUserProfile(ejecteeID);

            if ((groupInfo == null) || (userProfile == null))
            {
                // The user was removed from the group but we don't have the data to notify them.
                // This is not likely to ever happen in practice or the RemoveAgentFromGroup call 
                // would have returned false, however, this is here for safety and to indicate to
                // the calling script that the actual eject succeeded.
                return (int)Constants.GenericReturnCodes.SUCCESS;
            }

            // Send Message to Ejectee
            GridInstantMessage msg = new GridInstantMessage();

            msg.imSessionID = UUID.Zero.Guid;
            msg.fromAgentID = agentID.Guid;
            // msg.fromAgentID = info.GroupID;
            msg.toAgentID = ejecteeID.Guid;
            //msg.timestamp = (uint)Util.UnixTimeSinceEpoch();
            msg.timestamp = 0;
            msg.fromAgentName = agentName;
            msg.message = string.Format("You have been ejected from '{1}' by {0}.", agentName, groupInfo.GroupName);
            msg.dialog = (byte)LibreMetaverse.InstantMessageDialog.MessageFromAgent;
            msg.fromGroup = false;
            msg.offline = (byte)1; // Allow this message to be stored offline for fetch on login
            msg.ParentEstateID = 0;
            msg.Position = Vector3.Zero;
            msg.RegionID = scene.RegionInfo.RegionID.Guid;
            msg.binaryBucket = new byte[0];
            OutgoingInstantMessage(msg, ejecteeID);


            // Message to ejector
            // Interop, received special 210 code for ejecting a group member
            // this only works within the comms servers domain, and won't work hypergrid
            // TODO:FIXME: Use a presense server of some kind to find out where the 
            // client actually is, and try contacting that region directly to notify them,
            // or provide the notification via xmlrpc update queue

            msg = new GridInstantMessage();
            msg.imSessionID = UUID.Zero.Guid;
            msg.fromAgentID = agentID.Guid;
            msg.toAgentID = agentID.Guid;
            msg.timestamp = 0;
            msg.fromAgentName = agentName;
            if (userProfile != null)
            {
                msg.message = string.Format("{2} has been ejected from '{1}' by {0}.", agentName, groupInfo.GroupName, userProfile.Name);
            }
            else
            {
                msg.message = string.Format("{2} has been ejected from '{1}' by {0}.", agentName, groupInfo.GroupName, "Unknown member");
            }
            msg.dialog = (byte)210; //interop
            msg.fromGroup = false;
            msg.offline = (byte)0;
            msg.ParentEstateID = 0;
            msg.Position = Vector3.Zero;
            msg.RegionID = scene.RegionInfo.RegionID.Guid;
            msg.binaryBucket = new byte[0];
            OutgoingInstantMessage(msg, agentID);

            // SL sends out messages to everyone in the group
            // Who all should receive updates and what should they be updated with?
            UpdateAllClientsWithGroupInfo(ejecteeID);
            return (int)Constants.GenericReturnCodes.SUCCESS;
        }

        // agentID and agentName are only used if remoteClient is null.
        // agentID/agentName is the requesting user, typically owner of the script requesting it.
        public int InviteGroupRequest(IClientAPI remoteClient, UUID agentID, string agentName, UUID groupID, UUID invitedAgentID, UUID roleID)
        {
            GroupRequestID grID = GetClientGroupRequestID(remoteClient);
            BeginAction();
            GroupRecord groupInfo = m_groupData.GetGroupRecord(grID, groupID, null);
            IScene scene = m_sceneList[0];

            if (remoteClient != null)
            {
                agentID = remoteClient.AgentId;
                agentName = remoteClient.Name;
                scene = remoteClient.Scene;
            }

            string groupName;
            if (groupInfo != null)
                groupName = groupInfo.GroupName;
            else
                groupName = "(unknown)";

            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            // Get the list of users who have this sender muted.
            m_muteListModule = m_sceneList[0].RequestModuleInterface<IMuteListModule>();
            if (m_muteListModule != null)
            {
                if (m_muteListModule.IsMuted(agentID, invitedAgentID))
                {
                    if (remoteClient != null)
                        remoteClient.SendAlertMessage("You cannot invite someone who has you muted into a group.");
                    return (int)Constants.GenericReturnCodes.MUTED;
                }
            }

            // Send notice out to everyone that wants notices

            // Todo: Security check, probably also want to send some kind of notification
            UUID InviteID = UUID.Random();
            string reason = String.Empty;
            int rc = m_groupData.AddAgentToGroupInvite(grID, agentID, InviteID, groupID, roleID, invitedAgentID, out reason);
            if (rc != 0)
            {
                // "No permission" or "MySQL connection failed" is not what a resident should read when the database is away.
                if (AlertIfUnavailable(remoteClient))
                    return rc;
                if (!(remoteClient == null || String.IsNullOrEmpty(reason)))
                    remoteClient.SendAlertMessage(reason);
                return rc;
            }

            if (m_msgTransferModule == null)
            {
                if (remoteClient != null)
                    remoteClient.SendAlertMessage("Error sending group invitation.");
                return (int)Constants.GenericReturnCodes.ERROR;
            }

            Guid inviteUUID = InviteID.Guid;

            GridInstantMessage msg = new GridInstantMessage();

            msg.imSessionID = inviteUUID;

            // msg.fromAgentID = agentId.Guid;
            msg.fromAgentID = groupID.Guid;
            msg.toAgentID = invitedAgentID.Guid;
            //msg.timestamp = (uint)Util.UnixTimeSinceEpoch();
            msg.timestamp = 0;
            msg.fromAgentName = agentName;
            msg.message = string.Format("{0} has invited you to join a group: {1}. There is no cost to join this group.", agentName, groupName);
            msg.dialog = (byte)LibreMetaverse.InstantMessageDialog.GroupInvitation;
            msg.fromGroup = true;
            msg.offline = (byte)1; //yes, store for fetching missed IMs on login
            msg.ParentEstateID = 0;
            msg.Position = Vector3.Zero;
            msg.RegionID = scene.RegionInfo.RegionID.Guid;
            msg.binaryBucket = new byte[20];

            OutgoingInstantMessage(msg, invitedAgentID);
            if (!(remoteClient == null || String.IsNullOrEmpty(reason)))
                remoteClient.SendAlertMessage(reason);
            return (int)Constants.GenericReturnCodes.SUCCESS;
        }
        #endregion

        #region Client/Update Tools

        /// <summary>
        /// Try to find an active IClientAPI reference for agentID giving preference to root connections
        /// </summary>
        private IClientAPI GetActiveClient(UUID agentID)
        {
            IClientAPI child = null;

            // Try root avatar first
            foreach (Scene scene in m_sceneList)
            {
                if (scene.Entities.ContainsKey(agentID) &&
                        scene.Entities[agentID] is ScenePresence)
                {
                    ScenePresence user = (ScenePresence)scene.Entities[agentID];
                    if (!user.ControllingClient.IsActive)
                        continue;   // closing: a message handed to it would be dropped (the transfer module does the same)

                    if (!user.IsChildAgent)
                    {
                        return user.ControllingClient;
                    }
                    else
                    {
                        child = user.ControllingClient;
                    }
                }
            }

            // If we didn't find a root, then just return whichever child we found, or null if none
            return child;
        }

        private const string GroupsUnavailable = "Groups are temporarily unavailable. Please try again later.";
        private const string InvitationExpired = "This invitation has expired.";
        private const string AttachmentNotAllowed = "You can no longer take this notice's attachment.";
        private const string AttachmentAlreadyTaken = "You have already taken this attachment.";
        private const string InvitationNoLongerValid = "This invitation is no longer valid.";
        private const string JoinFailed = "You could not join the group. You may already be in as many groups as there can be.";
        private const string NoticeNotPending = "The notice is no longer pending; open it again from the group's notice list.";

        /// <summary>Clears what an earlier request on this thread left, before an action whose failure may be the database's.</summary>
        private void BeginAction()
        {
            m_groupData.TakeConnectionFailure();
        }

        /// <summary>What answering an invitation came to.</summary>
        internal enum InvitationResult
        {
            /// <summary>Accepted (the agent is a member now) or declined (the invitation is gone).</summary>
            Done,
            /// <summary>Nothing happened: the invitation was not the agent's, had expired, named a role that is gone, or the agent could not join (the agent was told why, as the UDP path always did).</summary>
            Refused,
        }

        /// <summary>
        /// Answers an invitation: the one place it is done, for the instant message a viewer sends (<c>GroupInvitationAccept</c>, <c>GroupInvitationDecline</c>) and for the capabilities
        /// <c>AcceptGroupInvite</c> and <c>DeclineGroupInvite</c>, so that every path applies the same rules. The invitation must have been sent to the client's own agent (the id on the invitation,
        /// never one the message or request carries), must not be past its life, and the role it names must still be there; the join itself still stops at the number of groups an agent may be in.
        /// An invitation that is refused for a reason of its own (expired, role gone) is removed, so it is answered no more than once whatever the outcome. The resident is told why in an alert.
        /// </summary>
        internal InvitationResult AnswerInvitation(IClientAPI remoteClient, GroupInviteInfo inviteInfo, bool accept)
        {
            UUID inviteID = inviteInfo.InviteID;
            GroupRequestID inviteRequest = GetClientGroupRequestID(remoteClient);

            if (inviteInfo.AgentID != remoteClient.AgentId)
                return InvitationResult.Refused;   // somebody else's invitation: not read, not removed, not told of

            if (inviteInfo.Expired)
            {
                // Past its life (decision 11 of brief 38): it makes no member, it is removed, and the one who answers is told why.
                m_groupData.RemoveAgentToGroupInvite(inviteRequest, inviteID);
                if (accept)
                    remoteClient.SendAgentAlertMessage(InvitationExpired, false);
                return InvitationResult.Refused;
            }

            if (!accept)
            {
                if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: Received a reject invite notice.");
                if (!m_groupData.TakeAgentToGroupInvite(inviteRequest, inviteID))
                {
                    AlertIfUnavailable(remoteClient);
                    return InvitationResult.Refused;   // answered by somebody else a moment ago, or gone
                }

                return InvitationResult.Done;
            }

            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: Received an accept invite notice.");

            // The invitation names a role (RoleID; Zero is Everyone). Checked again now, because the group may have changed since it was sent.
            UUID joinRole = inviteInfo.RoleID;
            string joinNote = String.Empty;
            if (joinRole != UUID.Zero)
            {
                GroupRecord inviteGroup = m_groupData.GetGroupRecord(inviteRequest, inviteInfo.GroupID, null);
                if (inviteGroup == null || !m_groupData.GetGroupRoles(inviteRequest, inviteInfo.GroupID).Exists(r => r.RoleID == joinRole))
                {
                    // The role was deleted (that also deletes its invitations: this is the one that raced it) or the group is gone.
                    m_groupData.RemoveAgentToGroupInvite(inviteRequest, inviteID);
                    remoteClient.SendAgentAlertMessage(InvitationNoLongerValid, false);
                    return InvitationResult.Refused;
                }

                if (joinRole == inviteGroup.OwnerRoleID)
                {
                    // The invitation does not record who sent it, so that they are still an owner cannot be checked: the invitee joins as a member and
                    // an owner gives them the Owners role.
                    joinRole = UUID.Zero;
                    joinNote = " The Owners role has to be given to you by an owner.";
                }
            }

            // A ban made after the invitation was sent holds against it: the invitation goes and the invitee is told it is no longer good (the provider refuses the join too, whatever is asked of it).
            if (m_groupData.IsAgentBanned(inviteInfo.GroupID, inviteInfo.AgentID))
            {
                m_groupData.RemoveAgentToGroupInvite(inviteRequest, inviteID);
                remoteClient.SendAgentAlertMessage(InvitationNoLongerValid, false);
                return InvitationResult.Refused;
            }

            // The invitation is taken first, by a conditional delete that only one answer can win, so that two answers made at the same moment cannot both add the member and both say so; when the join
            // then fails it is put back (its life starts again), as an invitation that could not be honoured always stayed.
            if (!m_groupData.TakeAgentToGroupInvite(inviteRequest, inviteID))
            {
                AlertIfUnavailable(remoteClient);
                return InvitationResult.Refused;
            }

            bool joined;
            try
            {
                // The invitation was checked above (it is the invitee's, it is not past its life, its role is there): the join itself still stops at the number of groups.
                joined = m_groupData.AddAgentToGroup(inviteRequest, inviteInfo.AgentID, inviteInfo.GroupID, joinRole, true);
            }
            catch (Exception)
            {
                m_groupData.RestoreAgentToGroupInvite(inviteInfo);
                throw;
            }

            if (!joined)
            {
                m_groupData.RestoreAgentToGroupInvite(inviteInfo);
                if (!AlertIfUnavailable(remoteClient))
                    remoteClient.SendAgentAlertMessage(JoinFailed, false);
                return InvitationResult.Refused;
            }

            GridInstantMessage msg = new GridInstantMessage();
            msg.imSessionID = UUID.Zero.Guid;
            msg.fromAgentID = UUID.Zero.Guid;
            msg.toAgentID = inviteInfo.AgentID.Guid;
            msg.timestamp = (uint)Util.UnixTimeSinceEpoch();
            msg.fromAgentName = "Groups";
            msg.message = "You have been added to the group." + joinNote;
            msg.dialog = (byte)LibreMetaverse.InstantMessageDialog.MessageBox;
            msg.fromGroup = false;
            msg.offline = (byte)0;  // don't bother storing this one to fetch on login if user offline
            msg.ParentEstateID = 0;
            msg.Position = Vector3.Zero;
            msg.RegionID = UUID.Zero.Guid;
            msg.binaryBucket = new byte[0];

            OutgoingInstantMessage(msg, inviteInfo.AgentID);

            UpdateAllClientsWithGroupInfo(inviteInfo.AgentID);

            // TODO: If the inviter is still online, they need an agent dataupdate
            // and maybe group membership updates for the invitee

            m_groupData.RemoveAgentToGroupInvite(inviteRequest, inviteID);
            return InvitationResult.Done;
        }

        /// <summary>
        /// <c>AcceptGroupInvite</c> and <c>DeclineGroupInvite</c> (docs/invitations.md): finds the invitation sent to this agent for this group and answers it as the instant message does. The
        /// request names a group and nothing else, so the invitation can only be the caller's own.
        /// </summary>
        internal GroupInvitationCaps.Answer AnswerInvitationByCapability(Scene scene, UUID agentId, UUID groupId, bool accept)
        {
            ScenePresence presence = scene.GetScenePresence(agentId);
            if (presence == null || presence.IsChildAgent)
                return GroupInvitationCaps.Answer.Unavailable;   // the agent left, or is not in this region yet: the viewer asks again

            IClientAPI client = presence.ControllingClient;
            BeginAction();
            GroupInviteInfo inviteInfo = m_groupData.GetAgentInviteToGroup(GetClientGroupRequestID(client), agentId, groupId);
            if (inviteInfo == null)
                return AlertIfUnavailable(client) ? GroupInvitationCaps.Answer.Unavailable : GroupInvitationCaps.Answer.NoInvitation;

            return AnswerInvitation(client, inviteInfo, accept) == InvitationResult.Done ? GroupInvitationCaps.Answer.Done : GroupInvitationCaps.Answer.NoInvitation;
        }

        private void RegisterInvitationCaps(Scene scene, UUID agentId, Halcyon.Framework.Communications.Capabilities.Caps caps)
        {
            GroupInvitationCaps handler = new GroupInvitationCaps(agentId, m_capLimiter, 60, (agent, group, accept) => AnswerInvitationByCapability(scene, agent, group, accept));
            caps.RegisterHandler("AcceptGroupInvite", new Halcyon.Framework.Servers.HttpServer.RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), handler.Accept) { MaxRequestBytes = GroupInvitationCaps.MaxRequestBytes });
            caps.RegisterHandler("DeclineGroupInvite", new Halcyon.Framework.Servers.HttpServer.RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), handler.Decline) { MaxRequestBytes = GroupInvitationCaps.MaxRequestBytes });

            if (m_bansAvailable)
            {
                // GroupAPIv1: the group's ban list. The same URL takes a GET for the list and a POST for a change (llgroupmgr.cpp).
                GroupBanCaps bans = new GroupBanCaps(agentId, BanOperations(scene), m_banLimiter, 30);
                Halcyon.Framework.Servers.HttpServer.RestStreamHandler post = new Halcyon.Framework.Servers.HttpServer.RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), bans.HandlePost) { MaxRequestBytes = GroupBanCaps.MaxRequestBytes };
                caps.RegisterHandler("GroupAPIv1", post);
                caps.RegisterAdditionalVerb("GroupAPIv1", new Halcyon.Framework.Servers.HttpServer.RestStreamHandler("GET", post.Path, bans.HandleGet) { MaxRequestBytes = Halcyon.Framework.Servers.HttpServer.RestStreamHandler.BodylessRequestBytes });
            }
        }

        /// <summary>GP_GROUP_BAN_ACCESS (roles_constants.h: <c>0x1 &lt;&lt; 51</c>): the power the viewer's "Banned Residents" tab needs.</summary>
        internal const ulong BanPower = 1UL << 51;

        private bool m_bansAvailable;
        private bool m_bansChecked;
        private readonly Halcyon.Region.CoreModules.Avatar.DisplayNames.AgentRateLimiter m_banLimiter = new Halcyon.Region.CoreModules.Avatar.DisplayNames.AgentRateLimiter();

        private GroupBanCaps.Operations BanOperations(Scene scene)
        {
            return new GroupBanCaps.Operations
            {
                MayManage = (agent, group) => MayManageBans(scene, agent, group),
                List = group => m_groupData.GetGroupBans(group),
                Add = (group, target, by) => m_groupData.AddGroupBan(group, target, by, GroupBanCaps.MaxBansPerGroup),
                Remove = (group, target) => m_groupData.RemoveGroupBan(group, target),
                Owners = group => new HashSet<UUID>(m_groupData.GetGroupMembers(new GroupRequestID(), group, true).ConvertAll(m => m.AgentID)),
                AccountExists = id => scene.CommsManager.UserService.GetUserProfile(id) != null,
            };
        }

        /// <summary>
        /// Whether the agent may read and change the group's ban list: a member whose roles hold the ban power (the Owners role holds every power), or a god; and the group must exist. The one answer
        /// for "not a member", "no such group" and "no such power" is false.
        /// </summary>
        internal bool MayManageBans(Scene scene, UUID agentId, UUID groupId)
        {
            ScenePresence presence = scene.GetScenePresence(agentId);
            if (presence == null)
                return false;

            GroupRequestID request = GetClientGroupRequestID(presence.ControllingClient);
            BeginAction();
            if (m_groupData.GetGroupRecord(request, groupId, null) == null)
                return false;

            if (scene.Permissions.IsGod(agentId))
                return true;

            GroupMembershipData membership = m_groupData.GetAgentGroupMembership(request, agentId, groupId);
            return membership != null && (membership.GroupPowers & BanPower) != 0;
        }

        private readonly Halcyon.Region.CoreModules.Avatar.DisplayNames.AgentRateLimiter m_capLimiter = new Halcyon.Region.CoreModules.Avatar.DisplayNames.AgentRateLimiter();

        /// <summary>
        /// When the action that just failed did so because the group database could not be reached, tells the resident so and
        /// returns true (decision 4 of brief 38: an error, not silence).
        /// </summary>
        private bool AlertIfUnavailable(IClientAPI remoteClient)
        {
            if (!m_groupData.TakeConnectionFailure())
                return false;

            if (remoteClient != null)
                remoteClient.SendAgentAlertMessage(GroupsUnavailable, false);
            return true;
        }

        /// <summary>A member of the group, or a god (as the member list treats gods). A system call with no client is the module's own.</summary>
        private bool IsMemberOrGod(IClientAPI client, UUID groupID)
        {
            if (client == null)
                return true;

            Scene scene = client.Scene as Scene;
            if (scene != null && scene.Permissions.IsGod(client.AgentId))
                return true;

            return m_groupData.IsAgentInGroup(groupID, client.AgentId);
        }

        /// <summary>
        /// Whether the agent may read the group's notices: a god, or a member whose roles have the power the viewer calls "Receive Notices and View
        /// Notice History" (GP_NOTICES_RECEIVE, which the Everyone role has by default).
        /// </summary>
        private bool MayReadNotices(IClientAPI client, UUID groupID)
        {
            if (client == null)
                return true;

            Scene scene = client.Scene as Scene;
            if (scene != null && scene.Permissions.IsGod(client.AgentId))
                return true;

            GroupMembershipData membership = m_groupData.GetAgentGroupMembership(GetClientGroupRequestID(client), client.AgentId, groupID);
            return membership != null && (membership.GroupPowers & (ulong)GroupPowers.ReceiveNotices) != 0;
        }

        private GroupRequestID GetClientGroupRequestID(IClientAPI client)
        {
            if (client == null)
            {
                return new GroupRequestID();
            }

            GroupRequestID reqID = new GroupRequestID();
            reqID.AgentID = client.AgentId;
            reqID.SessionID = client.SessionId;
            reqID.UserServiceURL = m_sceneList[0].CommsManager.NetworkServersInfo.UserURL;
            return reqID;
        }

        /// <summary>
        /// Send 'remoteClient' the group membership 'data' for agent 'dataForAgentID'.
        /// </summary>
        private void SendGroupMembershipInfoViaCaps(IClientAPI remoteClient, UUID dataForAgentID, GroupMembershipData[] data)
        {
            if (m_debugEnabled) m_log.InfoFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            OSDArray AgentData = new OSDArray(1);
            OSDMap AgentDataMap = new OSDMap(1);
            AgentDataMap.Add("AgentID", OSD.FromUUID(dataForAgentID));
            AgentData.Add(AgentDataMap);


            OSDArray GroupData = new OSDArray(data.Length);
            OSDArray NewGroupData = new OSDArray(data.Length);

            foreach (GroupMembershipData membership in data)
            {
                OSDMap GroupDataMap = new OSDMap(6);
                OSDMap NewGroupDataMap = new OSDMap(1);

                GroupDataMap.Add("GroupID", OSD.FromUUID(membership.GroupID));
                GroupDataMap.Add("GroupPowers", OSD.FromULong(membership.GroupPowers));
                GroupDataMap.Add("AcceptNotices", OSD.FromBoolean(membership.AcceptNotices));
                GroupDataMap.Add("GroupInsigniaID", OSD.FromUUID(membership.GroupPicture));
                GroupDataMap.Add("Contribution", OSD.FromInteger(membership.Contribution));
                GroupDataMap.Add("GroupName", OSD.FromString(membership.GroupName));
                NewGroupDataMap.Add("ListInProfile", OSD.FromBoolean(membership.ListInProfile));

                GroupData.Add(GroupDataMap);
                NewGroupData.Add(NewGroupDataMap);
            }

            OSDMap llDataStruct = new OSDMap(3);
            llDataStruct.Add("AgentData", AgentData);
            llDataStruct.Add("GroupData", GroupData);
            llDataStruct.Add("NewGroupData", NewGroupData);

            IEventQueue queue = remoteClient.Scene.RequestModuleInterface<IEventQueue>();

            if (queue != null)
            {
                queue.Enqueue(EventQueueHelper.BuildEvent("AgentGroupDataUpdate", llDataStruct), remoteClient.AgentId);
            }
            
        }

        private void SendScenePresenceUpdate(UUID AgentID, string Title)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: Updating scene title for {0} with title: {1}", AgentID, Title);

            ScenePresence presence = null;
            lock (m_sceneList)
            {
                foreach (Scene scene in m_sceneList)
                {
                    presence = scene.GetScenePresence(AgentID);
                    if (presence != null)
                    {
                        if (presence.Grouptitle != Title)
                        {
                            presence.Grouptitle = Title;
                            presence.SceneView.SendFullUpdateToAllClients();
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Send updates to all clients who might be interested in groups data for dataForClientID
        /// </summary>
        private void UpdateAllClientsWithGroupInfo(UUID dataForClientID)
        {
            if (m_debugEnabled) m_log.InfoFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            // TODO: Probably isn't nessesary to update every client in every scene.  
            // Need to examine client updates and do only what's nessesary.
            lock (m_sceneList)
            {
                foreach (Scene scene in m_sceneList)
                {
                    scene.ForEachClient(delegate(IClientAPI client) { SendAgentGroupDataUpdate(client, dataForClientID); });
                    scene.ReconcileAvatarSounds();   // the clients' lists of groups are fresh: who hears whom on a parcel that allows a group's members only may have changed (ADR 0049 point 7)
                }
            }
        }

        /// <summary>
        /// Update remoteClient with group information about dataForAgentID
        /// </summary>
        private void SendAgentGroupDataUpdate(IClientAPI remoteClient, UUID dataForAgentID)
        {
            if (m_debugEnabled) m_log.InfoFormat("[GROUPS]: {0} called for {1}", System.Reflection.MethodBase.GetCurrentMethod().Name, remoteClient.Name);

            // TODO: All the client update functions need to be reexamined because most do too much and send too much stuff

            OnAgentDataUpdateRequest(remoteClient, dataForAgentID, UUID.Zero);


            // What used to be sent here was an empty AgentGroupDataUpdate over UDP, to clear the list a core stub groups module had put in the viewer.
            // The stub is gone, and the empty list was a hazard: it is not ordered against the real one below (event queue), so a viewer that handled it
            // last showed no groups for ever (found by the two-process viewer test, brief 38). What it also did, refresh the client's own cache of its
            // group powers, is asked for on its own.
            remoteClient.RefreshGroupMembership();

            GroupMembershipData[] membershipData = m_groupData.GetAgentGroupMemberships(GetClientGroupRequestID(remoteClient), dataForAgentID).ToArray();

            SendGroupMembershipInfoViaCaps(remoteClient, dataForAgentID, membershipData);
            remoteClient.SendAvatarGroupsReply(dataForAgentID, membershipData);
        }

        private void SendAgentDataUpdate(IClientAPI remoteClient, UUID dataForAgentID, UUID activeGroupID, string activeGroupName, ulong activeGroupPowers, string activeGroupTitle)
        {
            if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            // TODO: All the client update functions need to be reexamined because most do too much and send too much stuff
            UserProfileData userProfile = m_sceneList[0].CommsManager.UserService.GetUserProfile(dataForAgentID);
            string firstname, lastname;
            if (userProfile != null)
            {
                firstname = userProfile.FirstName;
                lastname = userProfile.SurName;
            }
            else
            {
                firstname = "Unknown";
                lastname = "Unknown";
            }

            remoteClient.SendAgentDataUpdate(dataForAgentID, activeGroupID, firstname,
                    lastname, activeGroupPowers, activeGroupName,
                    activeGroupTitle);
        }

        #endregion

        #region IM Backed Processes

        // returns true if the message was sent to a local active user.
        private bool OutgoingInstantMessage(GridInstantMessage msg, UUID msgTo)
        {
            if (m_debugEnabled) m_log.InfoFormat("[GROUPS]: {0} called", System.Reflection.MethodBase.GetCurrentMethod().Name);

            IClientAPI localClient = GetActiveClient(msgTo);
            if (localClient != null)
            {
                if (m_debugEnabled) m_log.InfoFormat("[GROUPS]: MsgTo ({0}) is local, delivering directly", localClient.Name);
                localClient.SendInstantMessage(msg);
            }
            else
            {
                if (m_debugEnabled) m_log.InfoFormat("[GROUPS]: MsgTo ({0}) is not local, delivering via TransferModule", msgTo);
                m_msgTransferModule.SendInstantMessage(msg, delegate(bool success) { if (m_debugEnabled) m_log.DebugFormat("[GROUPS]: Message Sent: {0}", success?"Succeeded":"Failed"); });
            }
            return (localClient != null);
        }

        /// <summary>
        /// A role or its members changed (and only then: the role calls say so; run through <c>m_pushes</c>, at most once a second for each group): every online member in this process is sent their group data again, so that the powers their viewer shows
        /// and keeps are the new ones without a relog (brief 38, decision 8b). A member in another process learns at their next group data update,
        /// which is login and crossing into a region: that bound is documented in docs/groups.md, and a push across processes is a later design.
        /// </summary>
        internal void PushGroupData(UUID groupID)
        {
            if (!m_groupsEnabled || m_groupData == null)
                return;

            BeginAction();
            foreach (GroupMembersData member in m_groupData.GetGroupMembers(new GroupRequestID(), groupID, false))
            {
                IClientAPI client = RootClientInThisProcess(member.AgentID);
                if (client == null)
                    continue;

                try
                {
                    SendAgentGroupDataUpdate(client, member.AgentID);
                }
                catch (Exception e)
                {
                    // One viewer that is going away must not stop the others being told; ids and the exception's type only.
                    m_log.WarnFormat("[GROUPS]: Could not send group {0}'s data to member {1}: {2}", groupID, member.AgentID, e.GetType().Name);
                }
            }

            // the members' lists of groups are fresh: who hears whom on a parcel that plays a group's members only may have changed (ADR 0049 point 7)
            lock (m_sceneList)
            {
                foreach (Scene scene in m_sceneList)
                    scene.ReconcileAvatarSounds();
            }
        }

        private IClientAPI RootClientInThisProcess(UUID agentId)
        {
            Func<UUID, IClientAPI> finder = RootClientOf;
            if (finder != null)
                return finder(agentId);

            lock (m_sceneList)
            {
                foreach (Scene scene in m_sceneList)
                {
                    ScenePresence presence = scene.GetScenePresence(agentId);
                    if (presence != null && !presence.IsChildAgent)
                        return presence.ControllingClient;
                }
            }

            return null;
        }

        #endregion
    }

}
