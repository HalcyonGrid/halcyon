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
using System.Reflection;
using log4net;
using LibreMetaverse;
using Halcyon.Data;

namespace Halcyon.Framework.Communications
{
    /// <summary>
    /// Base class for user management (create, read, etc)
    /// </summary>
    public class UserProfileManagerData
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <value>
        /// List of plugins to search for user data
        /// </value>
        private List<IUserDataPlugin> m_plugins = new List<IUserDataPlugin>();

        /// <summary>
        /// Constructor
        /// </summary>
        /// <param name="commsManager"></param>
        public UserProfileManagerData()
        {
        }

        /// <summary>
        /// Add a new user data plugin - plugins will be requested in the order they were added.
        /// </summary>
        /// <param name="plugin">The plugin that will provide user data</param>
        public void AddPlugin(IUserDataPlugin plugin)
        {
            m_plugins.Add(plugin);
        }

        /// <summary>
        /// Adds the MySQL user data plugin, as described by
        /// `connect', to `_plugins'.
        /// </summary>
        /// <param name="connect">
        /// The connection string for the storage backend.
        /// </param>
        public void AddPlugin(string connect)
        {
            Halcyon.Data.MySQL.MySQLUserData plugin = new Halcyon.Data.MySQL.MySQLUserData();
            plugin.Initialize(connect);
            m_plugins.Add(plugin);
        }

        #region UserProfile

        // Fetches a profile from the db via XMLRPC
        public UserProfileData GetUserProfileData(string fname, string lname)
        {
            // m_log.DebugFormat("[USERSTORAGE]: GetUserProfileData plugin request for {0} {1}", fname, lname);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                UserProfileData profile = plugin.GetUserByName(fname, lname);
                if (profile != null)
                    return profile;
            }

            return null;
        }
        public UserProfileData GetUserProfileData(UUID uuid)
        {
            // m_log.DebugFormat("[USERSTORAGE]: GetUserProfileData plugin request for {0}", uuid);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                UserProfileData profile = plugin.GetUserByUUID(uuid);
                if (profile != null)
                    return profile;
            }

            return null;
        }

        /// <summary>The account's row, a failed read thrown; null when no plugin has the account (<see cref="IUserDataPlugin.ReadUserByUUID"/>).</summary>
        public UserProfileData ReadUserProfileData(UUID uuid)
        {
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                UserProfileData profile = plugin.ReadUserByUUID(uuid);
                if (profile != null)
                    return profile;
            }

            return null;
        }

        /// <summary>The account's row by name, a failed read thrown; null when no plugin has the account (<see cref="IUserDataPlugin.ReadUserByName"/>).</summary>
        public UserProfileData ReadUserProfileData(string fname, string lname)
        {
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                UserProfileData profile = plugin.ReadUserByName(fname, lname);
                if (profile != null)
                    return profile;
            }

            return null;
        }

        /// <summary>The key a login throttle counts a name that is no account's by, from the first plugin that can compute one (<see cref="IUserDataPlugin.ReadNameKey"/>); null when none can. A call that failed throws.</summary>
        public string ReadNameKey(string fname, string lname)
        {
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                string key = plugin.ReadNameKey(fname, lname);
                if (key != null)
                    return key;
            }

            return null;
        }

        public virtual UserAgentData GetAgentData(UUID uuid)
        {
            // m_log.DebugFormat("[USERSTORAGE]: GetAgentData plugin request for {0}", uuid);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                UserAgentData agent = plugin.GetAgentByUUID(uuid);
                if (agent != null)
                {
                    // Whatever plugin returns an agent data structure, ensure the UUID is filled in.
                    agent.ProfileID = uuid;
                    return agent;
                }
            }

            return null;
        }

        /// <summary>The agent's row, a failed read thrown; null when there is no row (<see cref="IUserDataPlugin.ReadAgentByUUID"/>).</summary>
        public UserAgentData ReadAgentData(UUID uuid)
        {
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                UserAgentData agent = plugin.ReadAgentByUUID(uuid);
                if (agent != null)
                {
                    agent.ProfileID = uuid;
                    return agent;
                }
            }

            return null;
        }

        /// <summary>Marks the session offline where it is still the agent's current one (<see cref="IUserDataPlugin.EndAgentSession"/>).</summary>
        public bool EndAgentSession(UUID agent, UUID session, int logoutTime)
        {
            return EndAgentSession(agent, session, logoutTime, null);
        }

        /// <summary>Marks the session offline where it is still the agent's current one and writes where the agent was (<see cref="IUserDataPlugin.EndAgentSession(UUID, UUID, int, AgentLogoffPlace)"/>).</summary>
        public bool EndAgentSession(UUID agent, UUID session, int logoutTime, AgentLogoffPlace place)
        {
            bool matched = false;
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                if (plugin.EndAgentSession(agent, session, logoutTime, place))
                    matched = true;
            }

            return matched;
        }

        /// <summary>Writes where the session's agent is where the session is still the agent's current one (<see cref="IUserDataPlugin.UpdateAgentLocation"/>).</summary>
        public bool UpdateAgentLocation(UUID agent, UUID session, UUID region, ulong regionHandle, bool markOnline)
        {
            bool matched = false;
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                if (plugin.UpdateAgentLocation(agent, session, region, regionHandle, markOnline))
                    matched = true;
            }

            return matched;
        }

        public void LogoutUsers(UUID regionID)
        {
            m_log.DebugFormat("[PROFILE]: LogoutUsers plugin request for {0}", regionID);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                plugin.LogoutUsers(regionID);
            }
        }

        public void AddUser(UserProfileData profile)
        {
            // m_log.DebugFormat("[USERSTORAGE]: AddUser plugin request for {0} {1}", profile.ID, profile.Name);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    plugin.AddNewUserProfile(profile);
                }
                catch (Exception e)
                {
                    m_log.Error("[USERSTORAGE]: Unable to add user via " + plugin.GetType().Name + "(" + e.ToString() + ")");
                }
            }
        }

        public bool AddNewUserAgent(UserAgentData agent)
        {
            // m_log.DebugFormat("[USERSTORAGE]: AddNewUserAgent plugin request for {0}", agent.ProfileID);
            bool result = false;
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    plugin.AddNewUserAgent(agent);
                    result = true;
                }
                catch (Exception e)
                {
                    m_log.Error("[USERSTORAGE]: Unable to add agent via " + plugin.GetType().Name + "(" + e.ToString() + ")");
                }
            }
            return result;
        }

        public void ResetAttachments(UUID uuid)
        {
            // m_log.DebugFormat("[USERSTORAGE]: ResetAttachments plugin request for {0}", uuid);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                plugin.ResetAttachments(uuid);
            }
        }

        /*
        public virtual UserInterestsData GetUserInterests(UUID uuid)
        {
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                UserInterestsData interests = plugin.GetUserInterests(uuid);

                return interests;
            }
            return null;
        }
        */

        public virtual List<AvatarPickerAvatar> GenerateAgentPickerRequestResponse(UUID queryID, string query)
        {
            // m_log.DebugFormat("[USERSTORAGE]: GenerateAgentPickerRequestResponse plugin request: {0}", queryID);
            List<AvatarPickerAvatar> allPickerList = new List<AvatarPickerAvatar>();
            
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    List<AvatarPickerAvatar> pickerList = plugin.GeneratePickerResults(queryID, query);
                    if (pickerList != null)
                        allPickerList.AddRange(pickerList);
                }
                catch (Exception)
                {
                    m_log.Error(
                        "[USERSTORAGE]: Unable to generate AgentPickerData via  " + plugin.GetType().Name + "(" + query + ")");
                }
            }

            return allPickerList;
        }
        
        /// <summary>The accounts a search finds, a search that could not be made thrown (an empty list is a search that found nothing: <see cref="IUserDataPlugin.ReadPickerResults"/>).</summary>
        public List<AvatarPickerAvatar> ReadAgentPickerResults(UUID queryID, string query)
        {
            List<AvatarPickerAvatar> all = new List<AvatarPickerAvatar>();
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                List<AvatarPickerAvatar> found = plugin.ReadPickerResults(queryID, query);
                if (found != null)
                    all.AddRange(found);
            }

            return all;
        }

        /// <summary>Sets a password in the first plugin that can (the user database; the region-side plugin cannot).</summary>
        public virtual bool SetUserPassword(UUID user, string passwordHash, string passwordSalt, string passwordHash2, int passwordScheme, string passwordMarker)
        {
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                if (plugin.SetUserPassword(user, passwordHash, passwordSalt, passwordHash2, passwordScheme, passwordMarker))
                    return true;
            }
            return false;
        }

        public virtual bool UpgradeLegacyPassword(UUID user, string expectedLegacyHash, string passwordHash2, string placeholder)
        {
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                if (plugin.UpgradeLegacyPassword(user, expectedLegacyHash, passwordHash2, placeholder))
                    return true;
            }
            return false;
        }

        public virtual bool ReplaceArgon2Hash(UUID user, string expectedHash2, string newHash2)
        {
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                if (plugin.ReplaceArgon2Hash(user, expectedHash2, newHash2))
                    return true;
            }
            return false;
        }

        public virtual Halcyon.Security.PasswordStats GetPasswordStats()
        {
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                Halcyon.Security.PasswordStats stats = plugin.GetPasswordStats();
                if (stats != null)
                    return stats;
            }
            return null;
        }

        public virtual bool UpdateUserProfileData(UserProfileData profile, UserProfileFields fields)
        {
            // m_log.DebugFormat("[USERSTORAGE]: UpdateUserProfileData plugin request for {0} {1}", profile.ID, profile.Name);
            bool result = false;

            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    plugin.UpdateUserProfile(profile, fields);
                    result = true;
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat(
                        "[USERSTORAGE]: Unable to set user {0} {1} via {2}: {3}", 
                        profile.FirstName, profile.SurName, plugin.GetType().Name, e.ToString());
                }
            }
            
            return result;
        }

        /*
        public virtual bool UpdateUserInterests(UserInterestsData data)
        {
            bool result = false;

            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    plugin.UpdateUserInterests(data);
                    result = true;
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat(
                        "[USERSTORAGE]: Unable to set user {0} {1} via {2}: {3}",
                        data.ID, e.ToString());
                }
            }
            return result;
        }
        */
        #endregion

        #region Get UserAgentData

        /// <summary>
        /// Loads a user agent by uuid (not called directly)
        /// </summary>
        /// <param name="uuid">The agent's UUID</param>
        /// <returns>Agent profiles</returns>
        public UserAgentData GetUserAgentData(UUID uuid)
        {
            // m_log.DebugFormat("[USERSTORAGE]: GetUserAgentData plugin request for {0}", uuid);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    UserAgentData result = plugin.GetAgentByUUID(uuid);
                    if (result != null)
                        return result;
                }
                catch (Exception e)
                {
                    m_log.Error("[USERSTORAGE]: Unable to find user via " + plugin.GetType().Name + "(" + e.ToString() + ")");
                }
            }

            return null;
        }

        /// <summary>
        /// Loads a user agent by name (not called directly)
        /// </summary>
        /// <param name="name">The agent's name</param>
        /// <returns>A user agent</returns>
        public UserAgentData GetUserAgentData(string name)
        {
            // m_log.DebugFormat("[USERSTORAGE]: GetUserAgentData plugin request for {0}", name);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    UserAgentData result = plugin.GetAgentByName(name);
                    if (result != null)
                        return result;
                }
                catch (Exception e)
                {
                    m_log.Error("[USERSTORAGE]: Unable to find user via " + plugin.GetType().Name + "(" + e.ToString() + ")");
                }
            }

            return null;
        }

        /// <summary>
        /// Loads a user agent by name (not called directly)
        /// </summary>
        /// <param name="fname">The agent's firstname</param>
        /// <param name="lname">The agent's lastname</param>
        /// <returns>A user agent</returns>
        public UserAgentData GetUserAgentData(string fname, string lname)
        {
            // m_log.DebugFormat("[USERSTORAGE]: GetUserAgentData plugin request for {0} {1}", fname, lname);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    UserAgentData result = plugin.GetAgentByName(fname, lname);
                    if (result != null)
                        return result;
                }
                catch (Exception e)
                {
                    m_log.Error("[USERSTORAGE]: Unable to find user via " + plugin.GetType().Name + "(" + e.ToString() + ")");
                }
            }

            return null;
        }

        public virtual List<FriendListItem> GetUserFriendList(UUID ownerID)
        {
            // m_log.DebugFormat("[USERSTORAGE]: GetUserFriendList plugin request for {0}", ownerID);
            List<FriendListItem> allFriends = new List<FriendListItem>();
            
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    List<FriendListItem> friends = plugin.GetUserFriendList(ownerID);
                    if (friends != null)
                        allFriends.AddRange(friends);
                }
                catch (Exception e)
                {
                    m_log.Error("[USERSTORAGE]: Unable to GetUserFriendList via " + plugin.GetType().Name + "(" + e.ToString() + ")");
                }
            }

            return allFriends;
        }

        public virtual Dictionary<UUID, FriendRegionInfo> GetFriendRegionInfos (List<UUID> uuids)
        {
            // m_log.DebugFormat("[USERSTORAGE]: GetFriendRegionInfos plugin request");
            //Dictionary<UUID, FriendRegionInfo> allFriendRegions = new Dictionary<UUID, FriendRegionInfo>();

            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    Dictionary<UUID, FriendRegionInfo> friendRegions = plugin.GetFriendRegionInfos(uuids);
                    if (friendRegions != null)
                        return friendRegions;
                }
                catch (Exception e)
                {
                    m_log.Error("[USERSTORAGE]: Unable to GetFriendRegionInfos via " + plugin.GetType().Name + "(" + e.ToString() + ")");
                }
            }
            
            return new Dictionary<UUID, FriendRegionInfo>();
        }

        public void StoreWebLoginKey(UUID uuid, UUID webLoginKey)
        {
            // m_log.DebugFormat("[USERSTORAGE]: StoreWebLoginKey plugin request for {0}", uuid);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    plugin.StoreWebLoginKey(uuid, webLoginKey);
                }
                catch (Exception e)
                {
                    m_log.Error("[USERSTORAGE]: Unable to Store WebLoginKey via " + plugin.GetType().Name + "(" + e.ToString() + ")");
                }
            }
        }
        
        public virtual void AddNewUserFriend(UUID friendlistowner, UUID friend, uint perms)
        {
            // m_log.DebugFormat("[USERSTORAGE]: AddNewUserFriend plugin request for {0}", friendlistowner);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    plugin.AddNewUserFriend(friendlistowner, friend, perms);
                }
                catch (Exception e)
                {
                    m_log.Error("[USERSTORAGE]: Unable to AddNewUserFriend via " + plugin.GetType().Name + "(" + e.ToString() + ")");
                }
            }
        }

        public virtual void RemoveUserFriend(UUID friendlistowner, UUID friend)
        {
            // m_log.DebugFormat("[USERSTORAGE]: RemoveUserFriend plugin request for {0}", friendlistowner);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    plugin.RemoveUserFriend(friendlistowner, friend);
                }
                catch (Exception e)
                {
                    m_log.Error("[USERSTORAGE]: Unable to RemoveUserFriend via " + plugin.GetType().Name + "(" + e.ToString() + ")");
                }
            }
        }

        public virtual void UpdateUserFriendPerms(UUID friendlistowner, UUID friend, uint perms)
        {
            // m_log.DebugFormat("[USERSTORAGE]: UpdateUserFriendPerms plugin request for {0}", friendlistowner);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    plugin.UpdateUserFriendPerms(friendlistowner, friend, perms);
                }
                catch (Exception e)
                {
                    m_log.Error("[USERSTORAGE]: Unable to UpdateUserFriendPerms via " + plugin.GetType().Name + "(" + e.ToString() + ")");
                }
            }
        }

        #endregion

        /// <summary>
        /// Get avatar appearance information
        /// </summary>
        /// <param name="uuid"></param>
        /// <returns></returns>
        /// <summary>Whether a stored appearance exists, without the "no appearance" log line of <see cref="GetUserAppearance"/>.</summary>
        public virtual bool HasUserAppearance(UUID uuid)
        {
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    if (plugin.HasUserAppearance(uuid))
                        return true;
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[USERSTORAGE]: Unable to find user appearance {0} via {1} ({2})", uuid.ToString(), plugin.GetType().Name, e.ToString());
                }
            }

            return false;
        }

        public virtual AvatarAppearance GetUserAppearance(UUID uuid)
        {
            // m_log.DebugFormat("[USERSTORAGE]: GetUserAppearance plugin request for {0}", uuid);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    AvatarAppearance appearance = plugin.GetUserAppearance(uuid);
                    
                    if (appearance != null)
                        return appearance;
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[USERSTORAGE]: Unable to find user appearance {0} via {1} ({2})", uuid.ToString(), plugin.GetType().Name, e.ToString());
                }
            }
            
            return null;
        }

        /// <summary>
        /// Get bot outfit
        /// </summary>
        /// <param name="user"></param>
        /// <returns></returns>
        public virtual AvatarAppearance GetBotOutfit(UUID uuid, string outfitName)
        {
            // m_log.DebugFormat("[USERSTORAGE]: GetBotOutfit plugin request for {0}", uuid);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    AvatarAppearance appearance = plugin.GetBotOutfit(uuid, outfitName);
                    if (appearance != null)
                        return appearance;
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[USERSTORAGE]: Unable to find user appearance {0} via {1} ({2})", uuid.ToString(), plugin.GetType().Name, e.ToString());
                }
            }

            return null;
        }

        public virtual void UpdateUserAppearance(UUID uuid, AvatarAppearance appearance)
        {
            // m_log.DebugFormat("[USERSTORAGE]: UpdateUserAppearance plugin request for {0}", uuid);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    plugin.UpdateUserAppearance(uuid, appearance);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[USERSTORAGE]: Unable to update user appearance {0} via {1} ({2})", uuid.ToString(), plugin.GetType().Name, e.ToString());
                }
            }
        }

        public virtual BotOutfitStoreResult AddOrUpdateBotOutfit(UUID uuid, string outfitName, AvatarAppearance appearance, int maxOutfits)
        {
            // m_log.DebugFormat("[USERSTORAGE]: AddOrUpdateBotOutfit plugin request for {0}", uuid);
            // Stored only when there is a plugin to store it and every plugin did.
            BotOutfitStoreResult result = BotOutfitStoreResult.Failed;
            bool first = true;
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                BotOutfitStoreResult stored;
                try
                {
                    stored = plugin.AddOrUpdateBotOutfit(uuid, outfitName, appearance, maxOutfits);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[USERSTORAGE]: Unable to add bot outfit {0} via {1} ({2})", uuid.ToString(), plugin.GetType().Name, e.ToString());
                    stored = BotOutfitStoreResult.Failed;
                }

                result = first || result == BotOutfitStoreResult.Stored ? stored : result;
                first = false;
            }
            return result;
        }

        public virtual void RemoveBotOutfit(UUID uuid, string outfitName)
        {
            // m_log.DebugFormat("[USERSTORAGE]: RemoveBotOutfit plugin request for {0}", uuid);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    plugin.RemoveBotOutfit(uuid, outfitName);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[USERSTORAGE]: Unable to remove bot outfit {0} via {1} ({2})", uuid.ToString(), plugin.GetType().Name, e.ToString());
                }
            }
        }

        public virtual List<string> GetBotOutfitsByOwner(UUID uuid)
        {
            // m_log.DebugFormat("[USERSTORAGE]: GetBotOutfitsByOwner plugin request for {0}", uuid);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    var outfits = plugin.GetBotOutfitsByOwner(uuid);
                    if (outfits != null)
                        return outfits;
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[USERSTORAGE]: Unable to get bot outfits {0} via {1} ({2})", uuid.ToString(), plugin.GetType().Name, e.ToString());
                }
            }
            return null;
        }

        #region IUserService Members

        public void SaveUserPreferences(UserPreferencesData userPrefs)
        {
            // m_log.DebugFormat("[USERSTORAGE]: SaveUserPreferences plugin request for {0}", userPrefs.UserId);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    plugin.SaveUserPreferences(userPrefs);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[USERSTORAGE]: Unable to save user preferences {0} via {1} ({2})", userPrefs.UserId, plugin.GetType().Name, e.ToString());
                }
            }
        }

        public UserPreferencesData RetrieveUserPreferences(UUID uuid)
        {
            // m_log.DebugFormat("[USERSTORAGE]: RetrieveUserPreferences plugin request for {0}", uuid);
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    UserPreferencesData userPrefs = plugin.RetrieveUserPreferences(uuid);
                    if (userPrefs != null)
                        return userPrefs;
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[USERSTORAGE]: Unable to retrieve user preferences {0} via {1} ({2})", uuid, plugin.GetType().Name, e.ToString());
                }
            }

            return null;
        }

        #endregion

        #region IAvatarService - Cached baked textures

        public virtual List<CachedAgentArgs> GetCachedBakedTextures(List<CachedAgentArgs> request)
        {
            // m_log.DebugFormat("[USERSTORAGE]: GetCachedBakedTextures plugin request");
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    List<CachedAgentArgs> resp = plugin.GetCachedBakedTextures(request);
                    if (resp != null && resp.Count > 0)
                        return resp;
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[USERSTORAGE]: Unable to get baked textures via {0} ({1})", plugin.GetType().Name, e.ToString());
                }
            }
            return null;
        }

        public virtual void SetCachedBakedTextures(Dictionary<UUID, UUID> request)
        {
            // m_log.DebugFormat("[USERSTORAGE]: SetCachedBakedTextures plugin request");
            foreach (IUserDataPlugin plugin in m_plugins)
            {
                try
                {
                    plugin.SetCachedBakedTextures(request);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[USERSTORAGE]: Unable to set baked textures via {0} ({1})", plugin.GetType().Name, e.ToString());
                }
            }
        }

        #endregion

    }
}
