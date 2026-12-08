/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LibreMetaverse;
using TransactionInfoBlock = LibreMetaverse.Packets.MoneyBalanceReplyPacket.TransactionInfoBlock;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using System.Net;
using System.Xml;
using Halcyon.Region.Framework.Interfaces;
using log4net;
using System.Reflection;
using LibreMetaverse.StructuredData;

namespace Halcyon.Region.CoreModules.Agent.BotManager
{
    /// <summary>The client of a bot's avatar: the region's own silent client (<see cref="SilentClient"/>) with what a bot does of its own (moving, speaking, sitting, giving).</summary>
    public class BotClient : SilentClient, IBot
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        #region Declares

        private bool m_frozenUser = false;

        #endregion

        #region Constructor
        public BotClient(string firstName, string lastName, Scene scene, Vector3 startPos, UUID ownerID)
            : base(UUID.Random(), UUID.Random(), UUID.Zero, Util.NewCircuitCode(), firstName, lastName, scene, startPos)
        {
            OwnerID = ownerID;
            MovementController = new BotMovementController(this);
            RegisteredScriptsForPathUpdateEvents = new List<UUID>();
            TimeCreated = DateTime.Now;
        }
        #endregion

        #region IBot Properties

        public UUID OwnerID { get; private set; }

        public LibreMetaverse.UUID AgentID { get { return m_UUID; } }

        public BotMovementController MovementController { get; private set; }

        public List<UUID> RegisteredScriptsForPathUpdateEvents { get; private set; }

        public DateTime TimeCreated { get; private set; }

        public bool Frozen { get { return m_frozenUser; } }

        #endregion

        #region IBot Methods

        #region Bot Property Methods

        public override void Close()
        {
            if (!m_closing)
            {
                m_closing = true;
                MovementController.StopMovement();
                m_scene.RemoveClient(AgentID);

                // Fire the callback for this connection closing
                RaiseConnectionClosed();
            }
        }

        #endregion

        #region Region Interaction Methods

        public bool SitOnObject(UUID objectID)
        {
            if (m_frozenUser)
                return false;

            ScenePresence sp = m_scene.GetScenePresence(m_UUID);
            if (sp == null)
                return false;
            SceneObjectPart child = m_scene.GetSceneObjectPart(objectID);
            if (child == null)
                return false;

            sp.HandleAgentRequestSit(sp.ControllingClient, AgentID, objectID, Vector3.Zero);
            return true;
        }

        public bool StandUp()
        {
            if (m_frozenUser)
                return false;

            ScenePresence sp = m_scene.GetScenePresence(m_UUID);
            if (sp == null)
                return false;

            sp.StandUp(false, true);
            return true;
        }

        public bool TouchObject(UUID objectID)
        {
            if (m_frozenUser)
                return false;

            ScenePresence sp = m_scene.GetScenePresence(AgentID);
            if (sp == null)
                return false;

            SceneObjectPart part = m_scene.GetSceneObjectPart(objectID);
            if (part == null)
                return false;

            m_scene.ProcessObjectGrab(part.LocalId, Vector3.Zero, this, null);
            m_scene.ProcessObjectDeGrab(part.LocalId, this, null);
            return true;
        }

        #endregion

        #region Bot Animation Methods

        public bool StartAnimation(UUID animID, string anim, UUID objectID)
        {
            if (m_frozenUser)
                return false;

            ScenePresence sp = m_scene.GetScenePresence(AgentID);
            if (sp == null)
                return false;

            if (animID == UUID.Zero)
                sp.AddAnimation(anim, objectID);
            else
                sp.AddAnimation(animID, objectID);
            return true;
        }

        public bool StopAnimation(UUID animID, string anim)
        {
            if (m_frozenUser)
                return false;

            ScenePresence sp = m_scene.GetScenePresence(AgentID);
            if (sp == null)
                return false;

            if (animID == UUID.Zero)
                sp.RemoveAnimation(anim);
            else
                sp.RemoveAnimation(animID);
            return true;
        }

        #endregion

        #region Bot Movement Methods

        public bool SetSpeed(float speed)
        {
            if (m_frozenUser)
                return false;

            ScenePresence sp = m_scene.GetScenePresence(AgentID);
            if (sp == null)
                return false;

            sp.SpeedModifier = speed;
            return true;
        }

        #endregion

        #region Chat Methods

        public void Say(int channel, string message, ChatTypeEnum sourceType)
        {
            if (m_frozenUser)
                return;

            if (channel == 0 && sourceType != ChatTypeEnum.StartTyping && sourceType != ChatTypeEnum.StopTyping)
            {
                message = message.Trim();
                if (string.IsNullOrEmpty(message))
                {
                    return;
                }
            }

            if (sourceType == ChatTypeEnum.StartTyping)
            {
                StartAnimation(UUID.Zero, "TYPE", UUID.Zero);
            }
            else if (sourceType == ChatTypeEnum.StopTyping)
            {
                StopAnimation(UUID.Zero, "TYPE");
            }

            OSChatMessage chatFromClient = new OSChatMessage();
            chatFromClient.Channel = channel;
            chatFromClient.From = Name;
            chatFromClient.Message = message;
            chatFromClient.Position = StartPos;
            chatFromClient.Scene = m_scene;
            chatFromClient.SenderUUID = AgentId;
            chatFromClient.Type = sourceType;

            // Force avatar position to be server-known avatar position. (Former contents of FixPositionOfChatMessage.)
            ScenePresence avatar;
            if (m_scene.TryGetAvatar(m_UUID, out avatar))
                chatFromClient.Position = avatar.AbsolutePosition;

            RaiseChatFromClient(chatFromClient);
        }

        public void SendInstantMessage(UUID agentId, string message)
        {
            if (m_frozenUser)
                return;

            // We may be able to use ClientView.SendInstantMessage here, but we need a client instance.
            // InstantMessageModule.OnInstantMessage searches through a list of scenes for a client matching the toAgent,
            // but I don't think we have a list of scenes available from here.
            // (We also don't want to duplicate the code in OnInstantMessage if we can avoid it.)

            // user is a UUID

            // client.SendInstantMessage(m_host.UUID, fromSession, message, user, imSessionID, m_host.Name, AgentManager.InstantMessageDialog.MessageFromAgent, (uint)Util.UnixTimeSinceEpoch());
            UUID friendTransactionID = UUID.Random();

            //m_pendingFriendRequests.Add(friendTransactionID, fromAgentID);

            GridInstantMessage msg = new GridInstantMessage();
            msg.fromAgentID = new Guid(AgentID.ToString());
            msg.toAgentID = agentId.Guid;
            msg.imSessionID = new Guid(friendTransactionID.ToString()); // This is the item we're mucking with here
            msg.timestamp = (uint)Util.UnixTimeSinceEpoch();// timestamp;
            msg.fromAgentName = Name;
            // Cap the message length at 1024.
            if (message != null && message.Length > 1024)
                msg.message = TextLimits.TruncateUtf16(message, 1024);
            else
                msg.message = message;
            msg.dialog = (byte)InstantMessageDialog.MessageFromAgent;
            msg.fromGroup = false;// fromGroup;
            msg.offline = (byte)0; //offline;
            msg.ParentEstateID = 0; //ParentEstateID;
            ScenePresence sp = m_scene.GetScenePresence(AgentID);
            msg.Position = sp.AbsolutePosition;
            msg.RegionID = m_scene.RegionInfo.RegionID.Guid;//RegionID.Guid;
            // binaryBucket is the SL URL without the prefix, e.g. "Region/x/y/z"
            string url = Util.LocationShortCode(m_scene.RegionInfo.RegionName, msg.Position, "/");
            byte[] bucket = Utils.StringToBytes(url);
            msg.binaryBucket = new byte[bucket.Length];// binaryBucket;
            bucket.CopyTo(msg.binaryBucket, 0);

            IMessageTransferModule transferModule = m_scene.RequestModuleInterface<IMessageTransferModule>();
            if (transferModule != null)
            {
                transferModule.SendInstantMessage(msg, delegate(bool success) { });
            }
        }

        #endregion

        #region Give Inventory

        public void GiveInventoryObject(SceneObjectPart part, string objName, UUID objId, byte assetType, UUID destId)
        {
            if (m_frozenUser)
                return;

            // check if destination is an avatar
            if (!String.IsNullOrEmpty(m_scene.CommsManager.UserService.Key2Name(destId, false)))
            {
                if (m_scene.GetScenePresence(destId) == null || m_scene.GetScenePresence(destId).IsChildAgent)
                    return;//Only allow giving items to users in the sim

                // destination is an avatar
                InventoryItemBase agentItem =
                        m_scene.MoveTaskInventoryItem(destId, UUID.Zero, part, objId);

                if (agentItem == null)
                    return;

                byte dialog = (byte)InstantMessageDialog.InventoryOffered;
                byte[] bucket = new byte[17];
                bucket[0] = assetType;
                agentItem.ID.ToBytes(bucket, 1);
                ScenePresence sp = m_scene.GetScenePresence(AgentID);
                string URL = Util.LocationURL(m_scene.RegionInfo.RegionName, sp.AbsolutePosition);

                GridInstantMessage msg = new GridInstantMessage(m_scene,
                        AgentID, Name, destId,
                        dialog, false, "'" + objName + "'  ( " + URL + " )",
                        agentItem.ID, true, sp.AbsolutePosition,
                        bucket);

                IMessageTransferModule transferModule = m_scene.RequestModuleInterface<IMessageTransferModule>();
                if (transferModule != null)
                {
                    transferModule.SendInstantMessage(msg, delegate(bool success) { });
                }
            }
        }

        #endregion

        #endregion

        #region What a bot's client does that the silent client does not

        protected override string ClientVersion
        {
            get { return "Bot"; }
        }

        public override void FreezeMe(uint flags, LibreMetaverse.UUID whoKey, string whoName)
        {
            bool freeze = ((flags & 1) == 0);
            if (freeze != m_frozenUser)
            {
                m_frozenUser = freeze;
                if (m_frozenUser)
                {
                    SendAgentAlertMessage(whoName + " has frozen you in place. You will be unable to move or interact until you log off and start a new session, or until " + whoName + " unfreezes you.", true);
                    m_log.WarnFormat("{0} has frozen {1} [{2}].", this.Name, whoName, whoKey);
                }
                else
                {
                    SendAgentAlertMessage(whoName + " has unfrozen you. You are free to move and interact again.", true);
                    m_log.WarnFormat("{0} has unfrozen {1} [{2}].", this.Name, whoName, whoKey);
                }
            }
        }

        #endregion
    }
}
