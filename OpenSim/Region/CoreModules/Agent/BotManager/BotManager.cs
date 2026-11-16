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
using OpenSim.Framework;
using LibreMetaverse;
using System.Net;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Interfaces;
using Halcyon.Configuration;
using System.Xml;
using OpenSim.Framework.Communications.Cache;
using OpenSim.Region.Framework;
using OpenSim.Data;
using System.Text.RegularExpressions;
using System.Threading;
using System.Reflection;
using log4net;

namespace OpenSim.Region.CoreModules.Agent.BotManager
{
    public class BotManager : IRegionModule, IBotManager
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        #region Declares

        private Scene m_scene;
        private Dictionary<UUID, IBot> m_bots = new Dictionary<UUID, IBot>();
        private int m_maxNumberOfBots = 40;
        private int m_maxLandImpactAllowedByOutfitAttachments = 5000;
        private int m_maxOutfitsPerOwner = 40;
        private int m_maxAttachmentsPerOutfit = 38;
        private readonly object m_outfitEditLock = new object();

        #endregion

        #region IRegionModule Members

        public void Initialize(Scene scene, IConfigSource source)
        {
            scene.RegisterModuleInterface<IBotManager>(this);
            m_scene = scene;

            IConfig conf = source.Configs["BotSettings"];
            if (conf != null)
            {
                m_maxNumberOfBots = conf.GetInt("MaximumNumberOfBots", m_maxNumberOfBots);
                m_maxLandImpactAllowedByOutfitAttachments = conf.GetInt("MaxLandImpactAllowedByBotOutfitAttachments", m_maxLandImpactAllowedByOutfitAttachments);
                m_maxOutfitsPerOwner = conf.GetInt("MaximumNumberOfBotOutfits", m_maxOutfitsPerOwner);
                m_maxAttachmentsPerOutfit = conf.GetInt("MaximumNumberOfBotOutfitAttachments", m_maxAttachmentsPerOutfit);
            }
        }

        public void PostInitialize()
        {
        }

        public void Close()
        {
        }

        public string Name
        {
            get { return "BotManager"; }
        }

        public bool IsSharedModule
        {
            get { return false; }
        }

        #endregion

        #region Bot Management

        public UUID CreateBot(string firstName, string lastName, Vector3 startPos, string outfitName, UUID itemID, UUID owner, out string reason)
        {
            try
            {
                // do simple limit/string tests first before profile lookups
                if ((firstName.Trim() == String.Empty) || (lastName.Trim() == String.Empty))
                {
                    reason = "Invalid name: Bots require both first and last name.";
                    return UUID.Zero;
                }
                if (lastName.ToLower().Contains("inworldz") || firstName.ToLower().Contains("inworldz"))
                {
                    reason = "Invalid name: This name has already been taken.";
                    return UUID.Zero;//You cannot put inworldz in the name
                }
                var regex = new Regex(@"\s");
                if (regex.IsMatch(firstName) || regex.IsMatch(lastName))
                {
                    reason = "Invalid name: The name cannot contain whitespace.";
                    return UUID.Zero;
                }

                lock (m_bots)
                {
                    if (m_bots.Count + 1 > m_maxNumberOfBots)
                    {
                        reason = "The maximum number of bots has been reached.";
                        return UUID.Zero;
                    }
                }

                UserProfileData userCheckData = m_scene.CommsManager.UserService.GetUserProfile(firstName, lastName);
                if (userCheckData != null)
                {
                    reason = "Invalid name: This name has already been taken.";
                    return UUID.Zero;//You cannot use the same name as another user.
                }
                if (!m_scene.Permissions.CanRezObject(0, owner, UUID.Zero, startPos, false))
                {
                    //Cannot create bot on a parcel that does not allow for rezzing an object
                    reason = "You do not have permissions to create a bot on this parcel.";
                    return UUID.Zero;
                }

                ILandObject parcel = m_scene.LandChannel.GetLandObject(startPos.X, startPos.Y);
                if (parcel == null)
                {
                    reason = "Land parcel could not be found at "+ ((int)startPos.X).ToString() + "," + ((int)startPos.Y).ToString();
                    return UUID.Zero;
                }

                ParcelPropertiesStatus status;
                if (parcel.DenyParcelAccess(owner, out status))
                {
                    reason = "You do not have permissions to create a bot on this parcel.";
                    return UUID.Zero;
                }

                AvatarAppearance appearance;
                UUID originalOwner = UUID.Zero;
                string ownerName = String.Empty;
                bool isSavedOutfit = !string.IsNullOrEmpty(outfitName);

                if (!isSavedOutfit)
                {
                    ScenePresence ownerSP = m_scene.GetScenePresence(owner);
                    if (ownerSP == null)
                    {
                        appearance = m_scene.CommsManager.AvatarService.GetUserAppearance(owner);
                        if (appearance == null)
                        {
                            reason = "No appearance could be found for the owner.";
                            return UUID.Zero;
                        }
                        ownerName = m_scene.CommsManager.UserService.Key2Name(owner,false);
                        if (String.IsNullOrEmpty(ownerName))
                        {
                            reason = "Owner could not be found.";
                            return UUID.Zero;
                        }
                    }
                    else
                    {
                        //Do checks here to see whether the appearance can be saved
                        if (!CheckAppearanceForAttachmentCount(ownerSP))
                        {
                            reason = "The outfit has too many attachments and cannot be used.";
                            return UUID.Zero;
                        }

                        appearance = new AvatarAppearance(ownerSP.Appearance);
                        ownerName = ownerSP.Name;
                    }
                }
                else
                {
                    appearance = m_scene.CommsManager.AvatarService.GetBotOutfit(owner, outfitName);
                    if (appearance == null)
                    {
                        reason = "No such outfit could be found.";
                        return UUID.Zero;
                    }
                    ownerName = m_scene.CommsManager.UserService.Key2Name(owner, false);
                    if (String.IsNullOrEmpty(ownerName))
                    {
                        reason = "Owner could not be found.";
                        return UUID.Zero;
                    }
                }

                BotClient client = new BotClient(firstName, lastName, m_scene, startPos, owner);

                // Replace all wearables and attachments item IDs with new ones so that they cannot be found in the
                // owner's avatar appearance in case the user is in the same region, wearing some of the same items.
                RemapWornItems(client.AgentID, appearance);

                if (!CheckAttachmentCount(client.AgentID, appearance, parcel, appearance.Owner, out reason))
                {
                    //Too many objects already on this parcel/region
                    return UUID.Zero;
                }

                originalOwner = appearance.Owner;
                appearance.Owner = client.AgentID;
                appearance.IsBotAppearance = true;
                string defaultAbout = "I am a 'bot' (a scripted avatar), owned by " + ownerName + ".";

                AgentCircuitData data = new AgentCircuitData()
                {
                    AgentID = client.AgentId,
                    Appearance = appearance,
                    BaseFolder = UUID.Zero,
                    child = false,
                    CircuitCode = client.CircuitCode,
                    ClientVersion = String.Empty,
                    FirstName = client.FirstName,
                    InventoryFolder = UUID.Zero,
                    LastName = client.LastName,
                    SecureSessionID = client.SecureSessionId,
                    SessionID = client.SessionId,
                    startpos = startPos
                };

                // Now that we're ready to add this bot, one last name check inside the lock.
                lock (m_bots)
                {
                    if (GetBot(firstName, lastName) != null)
                    {
                        reason = "Invalid name: A bot with this name already exists.";
                        return UUID.Zero;//You cannot use the same name as another bot.
                    }
                    m_bots.Add(client.AgentId, client);
                }

                m_scene.ConnectionManager.NewConnection(data, Region.Framework.Connection.EstablishedBy.Login);
                m_scene.AddNewClient(client, true);
                m_scene.ConnectionManager.TryAttachUdpCircuit(client);

                ScenePresence sp;
                if (m_scene.TryGetAvatar(client.AgentId, out sp))
                {
                    sp.IsBot = true;
                    sp.OwnerID = owner;

                    m_scene.CommsManager.UserService.AddTemporaryUserProfile(new UserProfileData()
                    {
                        AboutText = defaultAbout,
                        Created = Util.ToUnixTime(client.TimeCreated),
                        CustomType = "Bot",
                        Email = String.Empty,
                        FirstLifeAboutText = defaultAbout,
                        FirstLifeImage = UUID.Zero,
                        FirstName = client.FirstName,
                        GodLevel = 0,
                        ID = client.AgentID,
                        Image = UUID.Zero,
                        ProfileURL = String.Empty,
                        SurName = client.LastName,
                    });

                    sp.CompleteMovement();

                    StartAttachmentRez(sp, appearance.GetAttachments(), originalOwner, isSavedOutfit);

                    BotRegisterForPathUpdateEvents(client.AgentID, itemID, owner);

                    reason = null;
                    return client.AgentId;
                }
                reason = "Something went wrong.";
            }
            catch (Exception ex)
            {
                reason = "Something went wrong: " + ex.ToString();
            }
            return UUID.Zero;
        }

        public static void RemapWornItems(UUID botID, AvatarAppearance appearance)
        {
            // save before Clear calls
            List<AvatarWearable> wearables = appearance.GetWearables();
            List<AvatarAttachment> attachments = appearance.GetAttachments();
            appearance.ClearWearables();
            appearance.ClearAttachments();

            // Remap bot outfit with new item IDs
            foreach (AvatarWearable w in wearables)
            {
                AvatarWearable newWearable = new AvatarWearable(w);
                // store a reversible back-link to the original inventory item ID.
                newWearable.ItemID = w.ItemID ^ botID;
                appearance.SetWearable(newWearable);
            }

            List<AvatarAttachment> remapped = new List<AvatarAttachment>();
            foreach (AvatarAttachment a in attachments)
            {
                // An attachment of the owner's at point 0 has always been dropped here (SetAttachment refuses point 0); one
                // added from a prim may have it (the object's own default point), and keeps it.
                if (a.AttachPoint == 0 && a.Source == AvatarAttachment.SourceOwnerInventory)
                    continue;

                // store a reversible back-link to the original inventory item ID (or, for a prim's item, its id in the outfit).
                AvatarAttachment copy = new AvatarAttachment(a);
                copy.ItemID = a.ItemID ^ botID;
                remapped.Add(copy);
            }
            appearance.SetAttachments(remapped);
        }

        /// <summary>
        /// The item an attachment of a saved outfit is rezzed from: the owner's inventory item for an ordinary attachment
        /// (null when it is gone from the inventory, with no refusal), and for one added from a prim's inventory (which has
        /// no item in the owner's inventory) a transient item made from the stored asset, with every permission, so that
        /// it only has to be rezzable. Because that item has them all, nothing but this method stands between a stored row and a
        /// rez, and it does not trust who wrote the row: the object is read and must still be one, may be copied (its own
        /// effective permissions) and weigh less than <c>MaxLandImpactAllowedByBotOutfitAttachments</c>, the checks
        /// <see cref="AddOutfitItem"/> makes. When it is not, the answer is null and <paramref name="refusal"/> says why.
        /// </summary>
        public InventoryItemBase GetAttachmentItem(AvatarAttachment attachment, UUID origItemID, UUID owner, out string refusal)
        {
            return ResolveAttachment(attachment, origItemID, owner, out _, out refusal);
        }

        /// <summary>
        /// <see cref="GetAttachmentItem"/>, and for a prim attachment the object it read to check it (so a caller that
        /// needs its land impact does not read it twice).
        /// </summary>
        private InventoryItemBase ResolveAttachment(AvatarAttachment attachment, UUID origItemID, UUID owner, out SceneObjectGroup group, out string refusal)
        {
            group = null;
            refusal = null;

            if (attachment.Source == AvatarAttachment.SourcePrimAsset)
            {
                const uint full = (uint)(PermissionMask.All | PermissionMask.Export);
                var item = new InventoryItemBase(origItemID, owner)
                {
                    AssetID = attachment.AssetID,
                    AssetType = (int)AssetType.Object,
                    InvType = (int)InventoryType.Object,
                    Name = attachment.Name ?? String.Empty,
                    Description = String.Empty,
                    CreatorId = owner.ToString(),
                    BasePermissions = full,
                    CurrentPermissions = full,
                    NextPermissions = full,
                    EveryOnePermissions = 0,
                    GroupPermissions = 0,
                };

                group = LoadAttachmentObject(item);
                if (group == null)
                {
                    refusal = "'" + item.Name + "' does not hold an object that can be attached.";
                    return null;
                }

                if ((group.GetEffectivePermissions(true) & (uint)PermissionMask.Copy) != (uint)PermissionMask.Copy)
                {
                    refusal = "'" + item.Name + "' cannot be copied, so a bot cannot wear it.";
                    return null;
                }

                if (group.LandImpact >= m_maxLandImpactAllowedByOutfitAttachments)
                {
                    refusal = "'" + item.Name + "' has a land impact of " + group.LandImpact + ", more than a bot outfit's attachments may have.";
                    return null;
                }

                return item;
            }

            InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
            var provider = inventorySelect.GetProvider();
            return provider.GetItem(origItemID, UUID.Zero);
        }

        /// <summary>
        /// Whether a bot may wear what the appearance holds, here: no more attachments than
        /// <c>MaximumNumberOfBotOutfitAttachments</c> (default 38, what an avatar can wear), a total land impact below
        /// <c>MaxLandImpactAllowedByBotOutfitAttachments</c> (what botSetOutfit requires of an avatar's own), the parcel's and
        /// region's room for it, and, for an attachment rezzed from a stored asset, an object that may be copied. Whatever
        /// wrote the outfit, it is held to the limits <see cref="AddOutfitItem"/> holds an added item to.
        /// </summary>
        public bool CheckAttachmentCount(UUID botID, AvatarAppearance appearance, ILandObject parcel, UUID originalOwner, out string reason)
        {
            List<AvatarAttachment> attachments = appearance.GetAttachments();
            if (attachments.Count > m_maxAttachmentsPerOutfit)
            {
                reason = "The outfit has " + attachments.Count + " attachments, the most a bot may wear is " + m_maxAttachmentsPerOutfit + ".";
                return false;
            }

            int landImpact = 0;
            foreach (AvatarAttachment attachment in attachments)
            {
                // get original itemID
                UUID origItemID = attachment.ItemID ^ botID;
                if (origItemID == UUID.Zero)
                    continue;

                SceneObjectGroup grp;
                string refusal;
                InventoryItemBase item = ResolveAttachment(attachment, origItemID, originalOwner, out grp, out refusal);
                if (item == null)
                {
                    if (refusal != null)
                    {
                        // a stored prim attachment that does not pass what botOutfitAdd checks: it got here another way
                        reason = refusal;
                        return false;
                    }
                    continue;//the item is gone from the owner's inventory
                }

                if (grp == null)
                    grp = LoadAttachmentObject(item);
                if (grp != null)
                {
                    // (an attachment from the owner's inventory that may not be copied is left out here, and refused with a
                    // message to the owner when it is rezzed: the item's own permissions say no)
                    if ((grp.GetEffectivePermissions(true) & (uint)PermissionMask.Copy) != (uint)PermissionMask.Copy)
                        continue;//No copy objects cannot be attached
                    landImpact += grp.LandImpact;
                }
            }

            if (landImpact >= m_maxLandImpactAllowedByOutfitAttachments)
            {
                reason = "The attachments have a land impact of " + landImpact + " together, more than a bot outfit's attachments may have (" + m_maxLandImpactAllowedByOutfitAttachments + ").";
                return false;
            }

            if (!m_scene.CheckLandImpact(parcel, landImpact, out reason))
            {
                //Cannot create bot on a parcel that does not allow for rezzing an object
                reason = "Attachments exceed the land impact limit for this " + reason + ".";
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>The object an attachment's item holds, or null when it cannot be read as one (a missing or damaged asset).</summary>
        private SceneObjectGroup LoadAttachmentObject(InventoryItemBase item)
        {
            try
            {
                return m_scene.GetObjectFromItem(item);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Rezzes the attachments on a thread of its own, as the bot is made (the rez takes a while). Nothing may escape the
        /// thread: an exception on a raw thread ends the whole simulator, and this one now reads an asset for every
        /// attachment from a prim, so the asset store or the rez can throw.
        /// </summary>
        private void StartAttachmentRez(ScenePresence sp, List<AvatarAttachment> attachments, UUID originalOwner, bool isSavedOutfit)
        {
            new Thread(() => RunAttachmentRez(sp, attachments, originalOwner, isSavedOutfit)).Start();
        }

        /// <summary>The body of that thread: <see cref=InitialAttachmentRez/>, with whatever it throws logged and swallowed.</summary>
        protected void RunAttachmentRez(ScenePresence sp, List<AvatarAttachment> attachments, UUID originalOwner, bool isSavedOutfit)
        {
            try
            {
                InitialAttachmentRez(sp, attachments, originalOwner, isSavedOutfit);
            }
            catch (Exception e)
            {
                m_log.Error("[BOTS]: Attaching the outfit to bot " + sp.UUID + " failed: " + e);
            }
        }

        public void InitialAttachmentRez(ScenePresence sp, List<AvatarAttachment> attachments, UUID originalOwner, bool isSavedOutfit)
        {
            ScenePresence ownerSP = null;

            //retrieve all attachments
            sp.Appearance.ClearAttachments();

            foreach (AvatarAttachment attachment in attachments)
            {
                UUID origItemID = attachment.ItemID ^ sp.UUID;
                if (origItemID == UUID.Zero)
                    continue;

                // Are we already attached?
                if (sp.Appearance.GetAttachmentForItem(origItemID) == null)
                {
                    string refusal;
                    InventoryItemBase item = GetAttachmentItem(attachment, origItemID, originalOwner, out refusal);
                    if (item == null)
                    {
                        if (refusal != null)
                        {
                            // a stored row that botOutfitAdd would have refused (or an object that has since gone bad): not rezzed
                            m_log.WarnFormat("[BOTS]: Not attaching '{0}' to bot {1}: {2}", attachment.Name, sp.Name, refusal);
                            if (ownerSP == null)
                                ownerSP = m_scene.GetScenePresence(originalOwner);
                            if (ownerSP != null)
                                ownerSP.ControllingClient.SendAgentAlertMessage("Bot cannot wear '" + attachment.Name + "': " + refusal, true);
                        }
                        continue;//the item is gone from the owner's inventory
                    }

                    if ((item.CurrentPermissions & (uint)PermissionMask.Copy) != (uint)PermissionMask.Copy)
                    {
                        if (ownerSP == null)
                            ownerSP = m_scene.GetScenePresence(originalOwner);
                        if (ownerSP != null)
                            ownerSP.ControllingClient.SendAgentAlertMessage("Bot cannot wear no-copy attachment: '" + item.Name + "'.", true);
                        continue;//No copy objects cannot be attached
                    }

                    // sp.ControllingClient can go null on botRemoveBot from another script
                    IClientAPI remoteClient = sp.ControllingClient; // take a reference and use
                    if (remoteClient == null)
                        return;

                    RezAndAttach(sp, remoteClient, attachment, origItemID, item);
                }
            }
        }

        /// <summary>
        /// Rezzes one attachment on the bot, attaches it and records it in the bot's appearance. A seam for the tests, which
        /// have no avatar to attach to: they record the attachments that get this far.
        /// </summary>
        protected virtual void RezAndAttach(ScenePresence sp, IClientAPI remoteClient, AvatarAttachment attachment, UUID origItemID, InventoryItemBase item)
        {
            SceneObjectGroup grp = m_scene.RezObject(remoteClient, remoteClient.ActiveGroupId,
                origItemID, Vector3.Zero, Vector3.Zero, UUID.Zero, (byte)1, true,
                false, false, sp.UUID, true, (uint)attachment.AttachPoint, 0, null, item, false);

            if (grp != null)
            {
                grp.OwnerID = sp.UUID; //Force UUID to botID, this should probably update the parts too, but right now they are separate
                grp.SetOwnerId(grp.OwnerID);  // let's do this for safety and consistency. In case childpart.OwnerID is referenced, or rootpart.OwnerID
                bool tainted = false;
                if (attachment.AttachPoint != 0 && attachment.AttachPoint != grp.GetBestAttachmentPoint())
                    tainted = true;

                m_scene.SceneGraph.AttachObject(remoteClient, grp.LocalId, (uint)attachment.AttachPoint, true, false, AttachFlags.None);

                if (tainted)
                    grp.HasGroupChanged = true;

                // Fire after attach, so we don't get messy perms dialogs
                //
                grp.CreateScriptInstances(0, ScriptStartFlags.PostOnRez, m_scene.DefaultScriptEngine, (int)ScriptStateSource.PrimData, null);

                attachment.AttachPoint = grp.RootPart.AttachmentPoint;
                // An attachment of the owner's inventory records the rezzed object's id here (as it always has); one
                // rezzed from a prim's asset keeps the asset, which is all botOutfitSaveAs has to rez it again from.
                UUID assetId = attachment.Source == AvatarAttachment.SourcePrimAsset ? attachment.AssetID : grp.UUID;
                sp.Appearance.SetAttachment(new AvatarAttachment((int)attachment.AttachPoint, attachment.ItemID, assetId)
                {
                    Source = attachment.Source,
                    Name = attachment.Name,
                }, true);
                grp.DisableUpdates = false;
                grp.ScheduleGroupForFullUpdate(PrimUpdateFlags.ForcedFullUpdate);
            }
        }

        private IBot GetBot(UUID botID)
        {
            IBot bot;
            lock (m_bots)
            {
                if (!m_bots.TryGetValue(botID, out bot))
                    return null;
                return bot;
            }
        }

        public IBot GetBot(string first, string last)
        {
            string testName = String.Format("{0} {1}", first, last).ToLower();
            List<UUID> ownedBots = new List<UUID>();
            lock (m_bots)
            {
                foreach (IBot bot in m_bots.Values)
                {
                    if (bot.Name.ToLower() == testName)
                        return bot;
                }
            }
            return null;
        }

        private IBot GetBotWithPermission(UUID botID, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBot(botID)) == null || !CheckPermission(bot, attemptingUser))
                return null;
            return bot;
        }

        public bool RemoveBot(UUID botID, UUID attemptingUser)
        {
            lock (m_bots)
            {
                if (GetBotWithPermission(botID, attemptingUser) == null)
                    return false;
                m_bots.Remove(botID);
            }

            m_scene.IncomingCloseAgent(botID);
            m_scene.CommsManager.UserService.RemoveTemporaryUserProfile(botID);
            return true;
        }

        public UUID GetBotOwner(UUID botID)
        {
            IBot bot;
            if ((bot = GetBot(botID)) == null)
                return UUID.Zero;

            return bot.OwnerID;
        }

        public bool IsBot(UUID userID)
        {
            return GetBot(userID) != null;
        }

        public string GetBotName(UUID botID)
        {
            IBot bot;
            if ((bot = GetBot(botID)) == null)
                return String.Empty;

            return bot.Name;
        }

        public bool ChangeBotOwner(UUID botID, UUID newOwnerID, UUID attemptingUser)
        {
            //This method is now unsupported
            return false;
            /*IBot bot;
            if (!m_bots.TryGetValue(botID, out bot) || !CheckPermission(bot, attemptingUser))
                return false;

            bot.OwnerID = newOwnerID;
            return true;*/
        }

        public bool SetBotProfile(UUID botID, string aboutText, string email, UUID? imageUUID, string profileURL, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            UserProfileData profile = m_scene.CommsManager.UserService.GetUserProfile(botID);
            if (profile == null)
                return false;

            m_scene.CommsManager.UserService.AddTemporaryUserProfile(new UserProfileData() 
            { 
                AboutText = aboutText ?? profile.AboutText,
                Created = Util.ToUnixTime(bot.TimeCreated),
                CustomType = "Bot",
                Email = email ?? profile.Email,
                FirstLifeAboutText = profile.FirstLifeAboutText,
                FirstLifeImage = UUID.Zero,
                FirstName = bot.FirstName,
                GodLevel = 0,
                ID = botID,
                Image = imageUUID.HasValue ? imageUUID.Value : profile.Image,
                ProfileURL = profileURL ?? profile.ProfileURL,
                SurName = bot.LastName,
            });

            return true;
        }

        public List<UUID> GetAllBots()
        {
            lock (m_bots)
                return m_bots.Values.Select((b) => b.AgentID).ToList();
        }

        public List<UUID> GetAllOwnedBots(UUID attemptingUser)
        {
            List<UUID> ownedBots = new List<UUID>();
            lock (m_bots)
            {
                foreach (IBot bot in m_bots.Values)
                {
                    if (CheckPermission(bot, attemptingUser))
                        ownedBots.Add(bot.AgentID);
                }
            }
            return ownedBots;
        }

        #endregion

        #region Bot Outfit Management

        public bool SaveOutfitToDatabase(UUID userID, string outfitName, out string reason)
        {
            ScenePresence sp = m_scene.GetScenePresence(userID);
            if (sp == null)
            {
                reason = "The owner of this script must be in the sim to create an outfit.";
                return false;
            }

            //Do checks here to see whether the appearance can be saved
            if (!CheckAppearanceForAttachmentCount(sp))
            {
                reason = "The outfit has too many attachments and cannot be saved.";
                return false;
            }

            if (!CheckOutfitLimit(userID, outfitName, out reason))
                return false;

            // Save a copy that also says each attachment's name (what botOutfitRemove matches); saving sp.Appearance itself
            // would also change its owner, as it always has, which nothing needs.
            AvatarAppearance outfit = new AvatarAppearance(sp.Appearance);
            outfit.SetAttachments(outfit.GetAttachments().Select(a =>
            {
                AvatarAttachment named = new AvatarAttachment(a);
                SceneObjectGroup worn = sp.GetAttachmentByItemID(a.ItemID);
                if (worn != null)
                    named.Name = worn.Name ?? String.Empty;
                return named;
            }).ToList());

            return StoreOutfit(userID, outfitName, outfit, out reason);
        }

        /// <summary>
        /// Stores an outfit and says whether it was stored: a script is told BOT_SUCCESS only for what is in the store, not
        /// for a write the store refused (a name its columns cannot hold, a user server that could not be reached).
        /// </summary>
        private bool StoreOutfit(UUID ownerID, string outfitName, AvatarAppearance outfit, out string reason)
        {
            // The name columns are varchar(255) in a three-byte utf8 table. A name that does not fit is refused or, with the
            // loose sql_mode the schema dumps load under, cut, which stores a name nothing will ever match again (botOutfitRemove,
            // botCreateBot): so it is refused here, whatever the database is set to.
            foreach (string name in new[] { outfitName }.Concat(outfit.GetAttachments().Select(a => a.Name ?? String.Empty)))
            {
                if (!NameCanBeStored(name))
                {
                    reason = "The name '" + (name.Length > 40 ? name.Substring(0, 40) + "..." : name) + "' cannot be stored: at most 255 characters, none outside the basic multilingual plane (no emoji).";
                    return false;
                }
            }

            BotOutfitStoreResult result;
            try
            {
                // the limit goes with the write: the store counts and writes as one step, which no check made here can be
                result = m_scene.CommsManager.AvatarService.AddOrUpdateBotOutfit(ownerID, outfitName, outfit, m_maxOutfitsPerOwner);
            }
            catch (Exception e)
            {
                m_log.Warn("[BOTS]: Storing bot outfit '" + outfitName + "' failed: " + e.Message);
                result = BotOutfitStoreResult.Failed;
            }

            if (result == BotOutfitStoreResult.LimitReached)
            {
                reason = OutfitLimitReason(null);
                return false;
            }

            if (result != BotOutfitStoreResult.Stored)
            {
                reason = "The outfit '" + outfitName + "' could not be stored.";
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>
        /// Whether the user may save an outfit by this name: saving over one they have adds none; a new name is refused when
        /// they already have the most the setting <c>[BotSettings] MaximumNumberOfBotOutfits</c> allows (default 40), and so
        /// is any name when the outfits cannot be listed. This is the early answer, so that a script is refused before the
        /// work of a save is done; the limit itself is held by the store, in the write (<see cref="StoreOutfit"/>), where
        /// the count and the write are one step, so scripts that run together cannot overshoot it.
        /// </summary>
        public bool CheckOutfitLimit(UUID userID, string outfitName, out string reason)
        {
            reason = null;
            List<string> existing = m_scene.CommsManager.AvatarService.GetBotOutfitsByOwner(userID);
            if (existing == null)
            {
                // a limit that cannot be checked is not passed
                reason = "Your bot outfits could not be listed, so the limit on them could not be checked.";
                return false;
            }

            if (existing.Any(name => String.Equals(name, outfitName, StringComparison.OrdinalIgnoreCase)))
                return true;

            if (existing.Count >= m_maxOutfitsPerOwner)
            {
                reason = OutfitLimitReason(existing.Count);
                return false;
            }

            return true;
        }

        private string OutfitLimitReason(int? have)
        {
            return "You already have " + (have.HasValue ? have.Value + " bot outfits, the most allowed is " : "the most bot outfits allowed, ")
                + m_maxOutfitsPerOwner + ". Remove one first (botRemoveOutfit).";
        }

        /// <summary>Whether the name columns (varchar(255), three-byte utf8) hold the name as it is.</summary>
        private static bool NameCanBeStored(string name)
        {
            return name.Length <= 255 && !name.Any(Char.IsSurrogate);
        }

        /// <summary>The attachment points a bot can wear: 1 to 30 and 39 to the last (not the HUDs, 31 to 38), or 0 for the object's own.</summary>
        private static bool IsBotAttachPoint(int point)
        {
            return point == 0 || (point >= 1 && point <= 30) || (point >= 39 && point <= SceneObjectPart.MAX_ATTACHMENT);
        }

        public BotOutfitResult AddOutfitItem(UUID ownerID, string outfitName, UUID itemID, string itemName, UUID assetID, int attachPoint, out string reason)
        {
            if (String.IsNullOrEmpty(outfitName) || String.IsNullOrEmpty(itemName))
            {
                reason = "An outfit name and an item name are needed.";
                return BotOutfitResult.Error;
            }

            if (!IsBotAttachPoint(attachPoint))
            {
                reason = "The attachment point " + attachPoint + " cannot be worn by a bot.";
                return BotOutfitResult.Error;
            }

            AssetBase asset;
            try
            {
                asset = m_scene.CommsManager.AssetCache.GetAsset(assetID, AssetRequestInfo.InternalRequest());
            }
            catch (Exception)
            {
                asset = null;
            }
            if (asset == null)
            {
                reason = "The asset of '" + itemName + "' could not be read.";
                return BotOutfitResult.Error;
            }

            // What is added is checked before the outfit is read, so a refusal never touches it.
            AvatarAttachment attachment = null;
            AvatarWearable wearable = null;
            int newLandImpact = 0;
            if (asset.Type == (sbyte)AssetType.Object)
            {
                if (!CheckObjectForOutfit(asset, itemID, itemName, ownerID, out newLandImpact, out reason))
                    return BotOutfitResult.Error;
                attachment = new AvatarAttachment(attachPoint, itemID, assetID) { Source = AvatarAttachment.SourcePrimAsset, Name = itemName };
            }
            else if (asset.Type == (sbyte)AssetType.Clothing || asset.Type == (sbyte)AssetType.Bodypart)
            {
                int type;
                if (!TryReadWearableType(asset.Data, out type))
                {
                    reason = "'" + itemName + "' does not hold a wearable of a type this grid knows (it has no type, or one out of range).";
                    return BotOutfitResult.Error;
                }
                wearable = new AvatarWearable(type, itemID, assetID);
            }
            else
            {
                reason = "'" + itemName + "' is not clothing, a body part or an object.";
                return BotOutfitResult.Error;
            }

            lock (m_outfitEditLock)
            {
                AvatarAppearance outfit = m_scene.CommsManager.AvatarService.GetBotOutfit(ownerID, outfitName);
                if (outfit == null)
                {
                    reason = "No such outfit could be found.";
                    return BotOutfitResult.NotFound;
                }

                outfit.Owner = ownerID;
                if (attachment != null)
                {
                    List<AvatarAttachment> attachments = outfit.GetAttachments()
                        .Where(a => !String.Equals(a.Name, itemName, StringComparison.Ordinal))   // the same item again replaces it
                        .ToList();
                    if (!CheckOutfitTotals(ownerID, attachments, newLandImpact, itemName, out reason))
                        return BotOutfitResult.Error;
                    attachments.Add(attachment);
                    outfit.SetAttachments(attachments);
                }
                else
                {
                    outfit.SetWearable(wearable);
                }

                if (!StoreOutfit(ownerID, outfitName, outfit, out reason))
                    return BotOutfitResult.Error;
            }

            reason = null;
            return BotOutfitResult.Success;
        }

        /// <summary>
        /// An object that is to be attached to a bot from its asset has to be one: it must read as an object, may be copied
        /// (a bot would otherwise wear a new copy of a no-copy object every time it is made), and may not weigh more than
        /// the outfit limit (<c>MaxLandImpactAllowedByBotOutfitAttachments</c>). Nothing is kept of the object but its asset.
        /// </summary>
        private bool CheckObjectForOutfit(AssetBase asset, UUID itemID, string itemName, UUID ownerID, out int landImpact, out string reason)
        {
            landImpact = 0;
            var transient = new InventoryItemBase(itemID, ownerID) { AssetID = asset.FullID, Name = itemName, AssetType = (int)AssetType.Object, InvType = (int)InventoryType.Object };
            SceneObjectGroup group = LoadAttachmentObject(transient);

            if (group == null)
            {
                reason = "'" + itemName + "' does not hold an object that can be attached.";
                return false;
            }

            if ((group.GetEffectivePermissions(true) & (uint)PermissionMask.Copy) != (uint)PermissionMask.Copy)
            {
                reason = "'" + itemName + "' cannot be copied, so a bot cannot wear it.";
                return false;
            }

            if (group.LandImpact >= m_maxLandImpactAllowedByOutfitAttachments)
            {
                reason = "'" + itemName + "' has a land impact of " + group.LandImpact + ", more than a bot outfit's attachments may have.";
                return false;
            }

            landImpact = group.LandImpact;
            reason = null;
            return true;
        }

        /// <summary>
        /// What an outfit may hold in all, checked when an object is added to what it already has (the objects were checked
        /// one by one before): the number of attachments, and the land impact of the whole outfit, the sum of the objects
        /// already in it and the new one. Each object already stored is read to measure it (at most the setting's count of
        /// them); one that is gone or damaged weighs nothing, as it is not worn.
        /// </summary>
        private bool CheckOutfitTotals(UUID ownerID, List<AvatarAttachment> kept, int newLandImpact, string itemName, out string reason)
        {
            if (kept.Count + 1 > m_maxAttachmentsPerOutfit)
            {
                reason = "The outfit already has " + kept.Count + " attachments, the most a bot may wear is " + m_maxAttachmentsPerOutfit + ". Remove one first (botOutfitRemove).";
                return false;
            }

            int total = newLandImpact;
            try
            {
                foreach (AvatarAttachment existing in kept)
                {
                    SceneObjectGroup group;
                    InventoryItemBase item = ResolveAttachment(existing, existing.ItemID, ownerID, out group, out _);
                    if (item != null && group == null)
                        group = LoadAttachmentObject(item);
                    if (group != null)
                        total += group.LandImpact;
                }
            }
            catch (Exception e)
            {
                // an item that cannot be read cannot be counted, and a limit that cannot be checked is not passed
                reason = "The outfit's attachments could not be measured (" + e.Message + ").";
                return false;
            }

            if (total >= m_maxLandImpactAllowedByOutfitAttachments)
            {
                reason = "With '" + itemName + "' the outfit's attachments would have a land impact of " + total + " together, more than a bot outfit's attachments may have (" + m_maxLandImpactAllowedByOutfitAttachments + ").";
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>The wearable type a clothing or body part asset says it is (its "type" line), if it is one a bot outfit can hold.</summary>
        private static bool TryReadWearableType(byte[] data, out int type)
        {
            type = -1;
            if (data == null)
                return false;

            using (System.IO.StringReader reader = new System.IO.StringReader(Encoding.UTF8.GetString(data)))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (!line.StartsWith("type ", StringComparison.Ordinal))
                        continue;

                    return Int32.TryParse(line.Substring(5).Trim(), out type) && type >= 0 && type < AvatarWearable.MAX_WEARABLES;
                }
            }

            return false;
        }

        public BotOutfitResult RemoveOutfitItem(UUID ownerID, string outfitName, string itemName, out string reason)
        {
            if (String.IsNullOrEmpty(outfitName) || String.IsNullOrEmpty(itemName))
            {
                reason = "An outfit name and an item name are needed.";
                return BotOutfitResult.Error;
            }

            lock (m_outfitEditLock)
            {
                AvatarAppearance outfit = m_scene.CommsManager.AvatarService.GetBotOutfit(ownerID, outfitName);
                if (outfit == null)
                {
                    reason = "No such outfit could be found.";
                    return BotOutfitResult.NotFound;
                }

                List<AvatarAttachment> attachments = outfit.GetAttachments();
                List<AvatarAttachment> kept = attachments.Where(a => !String.Equals(a.Name, itemName, StringComparison.Ordinal)).ToList();
                if (kept.Count == attachments.Count)
                {
                    reason = "The outfit has no attachment named '" + itemName + "'.";
                    return BotOutfitResult.NotFound;
                }

                outfit.Owner = ownerID;
                outfit.SetAttachments(kept);
                if (!StoreOutfit(ownerID, outfitName, outfit, out reason))
                    return BotOutfitResult.Error;
            }

            reason = null;
            return BotOutfitResult.Success;
        }

        public BotOutfitResult SaveBotOutfitAs(UUID botID, string newOutfitName, UUID attemptingUser, out string reason)
        {
            if (String.IsNullOrEmpty(newOutfitName))
            {
                reason = "An outfit name is needed.";
                return BotOutfitResult.Error;
            }

            IBot bot;
            ScenePresence sp;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null || !m_scene.TryGetAvatar(bot.AgentID, out sp))
            {
                reason = "Could not find bot with the given UUID.";
                return BotOutfitResult.NotFound;
            }

            if (!CheckOutfitLimit(attemptingUser, newOutfitName, out reason))
                return BotOutfitResult.Error;

            AvatarAppearance outfit = OutfitFromLiveAppearance(sp.Appearance, bot.AgentID, attemptingUser);
            lock (m_outfitEditLock)
            {
                if (!StoreOutfit(attemptingUser, newOutfitName, outfit, out reason))
                    return BotOutfitResult.Error;
            }

            reason = null;
            return BotOutfitResult.Success;
        }

        /// <summary>
        /// What a live bot wears, as an outfit its owner can save: a copy of its appearance with each worn item's id turned
        /// back from the temporary one the bot wears it as (<see cref="RemapWornItems"/>) to the one an outfit stores, so
        /// the outfit applies to any bot, and with the owner as its owner. An attachment from a prim keeps the asset it is
        /// rezzed from, its source and its name. The live appearance is not changed.
        /// </summary>
        public static AvatarAppearance OutfitFromLiveAppearance(AvatarAppearance live, UUID botID, UUID ownerID)
        {
            AvatarAppearance outfit = new AvatarAppearance(live);

            foreach (AvatarWearable worn in live.GetWearables())
            {
                AvatarWearable stored = new AvatarWearable(worn);
                stored.ItemID = worn.ItemID ^ botID;
                outfit.SetWearable(stored);
            }

            outfit.SetAttachments(live.GetAttachments().Select(a =>
            {
                AvatarAttachment stored = new AvatarAttachment(a);
                stored.ItemID = a.ItemID ^ botID;
                return stored;
            }).ToList());

            outfit.Owner = ownerID;
            outfit.IsBotAppearance = false;
            return outfit;
        }

        /// <summary>
        /// Check whether the attachments of the given presence are too heavy
        /// to be allowed to be used in an outfit
        /// </summary>
        /// <param name="presence"></param>
        /// <returns></returns>
        private bool CheckAppearanceForAttachmentCount(ScenePresence presence)
        {
            int totalAttachmentLandImpact = 0;
            foreach(SceneObjectGroup grp in presence.GetAttachments())
            {
                totalAttachmentLandImpact += grp.LandImpact;
            }
            return totalAttachmentLandImpact < m_maxLandImpactAllowedByOutfitAttachments;
        }

        public void RemoveOutfitFromDatabase(UUID userID, string outfitName)
        {
            m_scene.CommsManager.AvatarService.RemoveBotOutfit(userID, outfitName);
        }

        public bool ChangeBotOutfit(UUID botID, string outfitName, UUID attemptingUser, out string reason)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
            {
                reason = "Could not find bot with the given UUID.";
                return false;
            }

            ScenePresence sp;
            if (m_scene.TryGetAvatar(bot.AgentID, out sp))
            {
                AvatarAppearance appearance;
                UUID originalOwner = UUID.Zero;
                if (string.IsNullOrEmpty(outfitName))
                {
                    ScenePresence ownerSP = m_scene.GetScenePresence(attemptingUser);
                    if (ownerSP == null)
                    {
                        reason = "No appearance could be found for the owner.";
                        return false;
                    }

                    //Do checks here to see whether the appearance can be saved
                    if (!CheckAppearanceForAttachmentCount(ownerSP))
                    {
                        reason = "The outfit has too many attachments and cannot be used.";
                        return false;
                    }

                    appearance = new AvatarAppearance(ownerSP.Appearance);
                }
                else
                {
                    appearance = m_scene.CommsManager.AvatarService.GetBotOutfit(attemptingUser, outfitName);
                    if (appearance == null)
                    {
                        reason = "No such outfit could be found.";
                        return false;
                    }
                }

                Vector3 pos = sp.AbsolutePosition;
                ILandObject parcel = m_scene.LandChannel.GetLandObject(pos.X, pos.Y);
                if (parcel == null)
                {
                    reason = "Land parcel could not be found at " + ((int)pos.X).ToString() + "," + ((int)pos.Y).ToString();
                    return false;
                }

                // Replace all wearables and attachments item IDs with new ones so that they cannot be found in the
                // owner's avatar appearance in case the user is in the same region, wearing some of the same items.
                RemapWornItems(bot.AgentID, appearance);     // allocate temp IDs for the new outfit.

                if (!CheckAttachmentCount(bot.AgentID, appearance, parcel, appearance.Owner, out reason))
                {
                    //Too many objects already on this parcel/region
                    return false;
                }
                reason = null;

                originalOwner = appearance.Owner;
                appearance.Owner = bot.AgentID;
                appearance.IsBotAppearance = true;

                sp.Appearance = appearance;
                if (appearance.AvatarHeight > 0)
                    sp.SetHeight(appearance.AvatarHeight);
                sp.SendInitialData();

                List<AvatarAttachment> attachments = sp.Appearance.GetAttachments();
                foreach (SceneObjectGroup group in sp.GetAttachments())
                {
                    sp.Appearance.DetachAttachment(group.GetFromItemID());
                    group.DetachToInventoryPrep();
                    m_scene.DeleteSceneObject(group, false);
                }

                StartAttachmentRez(sp, attachments, originalOwner, true);

                return true;
            }

            reason = "Could not find bot with the given UUID.";
            return false;
        }

        public List<string> GetBotOutfitsByOwner(UUID userID)
        {
            return m_scene.CommsManager.AvatarService.GetBotOutfitsByOwner(userID);
        }

        #endregion

        #region Bot Movement

        public BotMovementResult StartFollowingAvatar(UUID botID, UUID avatarID, Dictionary<int, object> options, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return BotMovementResult.BotNotFound;

            if (m_scene.GetScenePresence(avatarID) == null)
                return BotMovementResult.UserNotFound;

            bot.MovementController.StartFollowingAvatar(avatarID, options);
            return BotMovementResult.Success;
        }

        public BotMovementResult SetBotNavigationPoints(UUID botID, List<Vector3> positions, List<TravelMode> modes, Dictionary<int, object> options, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return BotMovementResult.BotNotFound;

            bot.MovementController.StartNavigationPath(positions, modes, options);
            return BotMovementResult.Success;
        }

        public BotMovementResult WanderWithin(UUID botID, Vector3 origin, Vector3 distances, Dictionary<int, object> options, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return BotMovementResult.BotNotFound;

            bot.MovementController.StartWandering(origin, distances, options);
            return BotMovementResult.Success;
        }

        public bool StopMovement(UUID botID, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            if (!bot.MovementController.MovementInProgress)
                return false;

            bot.MovementController.StopMovement();
            return true;
        }

        public bool PauseBotMovement(UUID botID, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            if (!bot.MovementController.MovementInProgress)
                return false;

            bot.MovementController.PauseMovement();
            return true;
        }

        public bool ResumeBotMovement(UUID botID, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            if (!bot.MovementController.MovementInProgress)
                return false;

            bot.MovementController.ResumeMovement();
            return true;
        }

        public bool SetBotSpeed(UUID botID, float speed, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            return bot.SetSpeed(speed);
        }

        public Vector3 GetBotPosition(UUID botID, UUID attemptingUser)
        {
            if (GetBot(botID) == null)
                return Vector3.Zero;

            ScenePresence sp = m_scene.GetScenePresence(botID);
            if (sp == null)
                return Vector3.Zero;
            return sp.AbsolutePosition;
        }

        public bool SetBotPosition(UUID botID, Vector3 position, UUID attemptingUser)
        {
            if (GetBotWithPermission(botID, attemptingUser) == null)
                return false;

            ScenePresence sp = m_scene.GetScenePresence(botID);
            if (sp == null)
                return false;

            sp.StandUp(false, true);
            sp.Teleport(position);
            return true;
        }

        public bool SetBotRotation(UUID botID, Quaternion rotation, UUID attemptingUser)
        {
            if (GetBotWithPermission(botID, attemptingUser) == null)
                return false;

            ScenePresence sp = m_scene.GetScenePresence(botID);
            if (sp == null)
                return false;

            if (sp.PhysicsActor != null)
            {
                EntityBase.PositionInfo posInfo = sp.GetPosInfo();
                posInfo.m_pos = posInfo.m_pos.WithZ(posInfo.m_pos.Z + 0.001f);
                sp.SetAgentPositionInfo(null, false, posInfo.m_pos, posInfo.m_parent, Vector3.Zero, sp.Velocity);
            }
            sp.Rotation = rotation;
            sp.SendTerseUpdateToAllClients();
            return true;
        }

        #endregion

        #region Tag/Remove bots

        private readonly Dictionary<string, List<UUID>> m_botTags = new Dictionary<string, List<UUID>>();

        public bool AddTagToBot(UUID botID, string tag, UUID attemptingUser)
        {
            if (GetBotWithPermission(botID, attemptingUser) == null)
                return false;

            if (!m_botTags.ContainsKey(tag))
                m_botTags.Add(tag, new List<UUID>());
            m_botTags[tag].Add(botID);
            return true;
        }

        public bool BotHasTag(UUID botID, string tag)
        {
            if (m_botTags.ContainsKey(tag))
                return m_botTags[tag].Contains(botID);
            return false;
        }

        public List<string> GetBotTags(UUID botID)
        {
            List<string> ret = new List<string>();
            foreach (KeyValuePair<string, List<UUID>> tag in m_botTags)
                if (tag.Value.Contains(botID))
                    ret.Add(tag.Key);
            return ret;
        }

        public List<UUID> GetBotsWithTag(string tag)
        {
            if (!m_botTags.ContainsKey(tag))
                return new List<UUID>();
            return new List<UUID>(m_botTags[tag]);
        }

        public bool RemoveBotsWithTag(string tag, UUID attemptingUser)
        {
            List<UUID> bots = GetBotsWithTag(tag);
            bool success = true;
            foreach (UUID botID in bots)
            {
                if (GetBotWithPermission(botID, attemptingUser) == null)
                {
                    success = false;
                    continue;
                }

                RemoveTagFromBot(botID, tag, attemptingUser);
                RemoveBot(botID, attemptingUser);
            }
            return success;
        }

        public bool RemoveTagFromBot(UUID botID, string tag, UUID attemptingUser)
        {
            if (GetBotWithPermission(botID, attemptingUser) == null)
                return false;

            if (m_botTags.ContainsKey(tag))
                m_botTags[tag].Remove(botID);
            return true;
        }

        public bool RemoveAllTagsFromBot(UUID botID, UUID attemptingUser)
        {
            if (GetBotWithPermission(botID, attemptingUser) == null)
                return false;

            List<string> tagsToRemove = new List<string>();
            foreach (KeyValuePair<string, List<UUID>> kvp in m_botTags)
            {
                if (kvp.Value.Contains(botID))
                    tagsToRemove.Add(kvp.Key);
            }

            foreach (string tag in tagsToRemove)
                m_botTags[tag].Remove(botID);

            return true;
        }

        #endregion

        #region Region Interaction Methods

        public bool SitBotOnObject(UUID botID, UUID objectID, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            return bot.SitOnObject(objectID);
        }

        public bool StandBotUp(UUID botID, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            return bot.StandUp();
        }

        public bool BotTouchObject(UUID botID, UUID objectID, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            return bot.TouchObject(objectID);
        }

        public bool GiveInventoryObject(UUID botID, SceneObjectPart part, string objName, UUID objId, byte assetType, UUID destId, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            bot.GiveInventoryObject(part, objName, objId, assetType, destId);
            return true;
        }

        #endregion

        #region Bot Animation

        public bool StartBotAnimation(UUID botID, UUID animID, string anim, UUID objectID, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            return bot.StartAnimation(animID, anim, objectID);
        }

        public bool StopBotAnimation(UUID botID, UUID animID, string animation, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            return bot.StopAnimation(animID, animation);
        }

        #endregion

        #region Event Registration Methods

        public bool BotRegisterForPathUpdateEvents(UUID botID, UUID itemID, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            lock (bot.RegisteredScriptsForPathUpdateEvents)
            {
                if (!bot.RegisteredScriptsForPathUpdateEvents.Contains(itemID))
                {
                    bot.RegisteredScriptsForPathUpdateEvents.Add(itemID);
                    return true;
                }
            }
            return false;
        }

        public bool BotDeregisterFromPathUpdateEvents(UUID botID, UUID itemID, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            lock (bot.RegisteredScriptsForPathUpdateEvents)
            {
                if (bot.RegisteredScriptsForPathUpdateEvents.Contains(itemID))
                {
                    bot.RegisteredScriptsForPathUpdateEvents.Remove(itemID);
                    return true;
                }
            }
            return false;
        }

        public bool BotRegisterForCollisionEvents(UUID botID, SceneObjectGroup group, UUID attemptingUser)
        {
            if (GetBotWithPermission(botID, attemptingUser) == null)
                return false;

            ScenePresence botSP = m_scene.GetScenePresence(botID);
            if (botSP == null || group == null)
                return false;

            botSP.RegisterGroupToCollisionUpdates(group);
            return true;
        }

        public bool BotDeregisterFromCollisionEvents(UUID botID, SceneObjectGroup group, UUID attemptingUser)
        {
            if (GetBotWithPermission(botID, attemptingUser) == null)
                return false;

            ScenePresence botSP = m_scene.GetScenePresence(botID);
            if (botSP == null || group == null)
                return false;

            botSP.DeregisterGroupFromCollisionUpdates(group);
            return true;
        }

        #endregion

        #region Chat Methods

        public bool BotChat(UUID botID, int channel, string message, ChatTypeEnum sourceType, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            bot.Say(channel, message, sourceType);
            return true;
        }

        public bool SendInstantMessageForBot(UUID botID, UUID userID, string message, UUID attemptingUser)
        {
            IBot bot;
            if ((bot = GetBotWithPermission(botID, attemptingUser)) == null)
                return false;

            bot.SendInstantMessage(userID, message);
            return true;
        }

        #endregion

        #region Permissions Check

        public bool CheckPermission(UUID botID, UUID attemptingUser)
        {
            if (GetBotWithPermission(botID, attemptingUser) == null)
                return false;
            return true;
        }

        private bool CheckPermission(IBot bot, UUID attemptingUser)
        {
            if (attemptingUser == UUID.Zero)
                return true; //Forced override

            if (bot != null)
            {
                if (bot.OwnerID == attemptingUser || bot.OwnerID == UUID.Zero)
                    return true;
            }
            return false;
        }

        #endregion
    }
}
