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
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Serialization;
using log4net;
using XmlRpcCore;
using ProtoBuf;
using LibreMetaverse;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Clients;
using Halcyon.Framework.Communications.Messages;

namespace Halcyon.Region.Communications.OGS1
{
    public class OGS1UserDataPlugin : IUserDataPlugin
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        protected CommunicationsManager m_commsManager;

        //private UserDataBase m_userDb;

        public OGS1UserDataPlugin(CommunicationsManager commsManager, ConfigSettings settings)
        {
            m_log.DebugFormat("[OGS1 USER SERVICES]: {0} initialized", nameof(OGS1UserDataPlugin));
            m_commsManager = commsManager;

            //we short circuit some OGS calls to the user server due to numerous problems with user
            //profile data causing issues with data transfer via XML 

            //TODO: This sucks, all of this should be stripped out to remove the reliance on the 
            //user server. There is no reason to have yet another point of failure between the sim
            //and the database
            //m_userDb = 
        }

        public void Initialize(string connect) {}
        
        // Arguably the presence of these means that IUserDataPlugin could be fissioned
        public UserAgentData GetUserAgent(string name) { return null; }
        public UserAgentData GetAgentByName(string name) { return null; }
        public UserAgentData GetAgentByName(string fname, string lname) { return null; }
        public void StoreWebLoginKey(UUID agentID, UUID webLoginKey) {}
        public void AddNewUserProfile(UserProfileData user) {}
        public void AddNewUserAgent(UserAgentData agent) {}
        public bool EndAgentSession(UUID user, UUID session, int logoutTime) { throw new NotSupportedException("a region does not write the user server's agents table"); }
        public bool EndAgentSession(UUID user, UUID session, int logoutTime, AgentLogoffPlace place) { throw new NotSupportedException("a region does not write the user server's agents table"); }
        public bool UpdateAgentLocation(UUID user, UUID session, UUID region, ulong regionHandle, bool markOnline) { throw new NotSupportedException("a region does not write the user server's agents table"); }
        public bool MoneyTransferRequest(UUID from, UUID to, uint amount) { return false; }
        public bool InventoryTransferRequest(UUID from, UUID to, UUID inventory) { return false; }
        public void ResetAttachments(UUID userID) {}
        public void LogoutUsers(UUID regionID) {}
        
        public UserProfileData GetUserByUri(Uri uri)
        {
            WebRequest request = WebRequest.Create(uri);

            WebResponse webResponse = request.GetResponse();

            XmlSerializer deserializer = new XmlSerializer(typeof(XmlRpcResponse));
            XmlRpcResponse xmlRpcResponse = (XmlRpcResponse)deserializer.Deserialize(webResponse.GetResponseStream());

            Hashtable respData = (Hashtable)xmlRpcResponse.Value;

            return ConvertXMLRPCDataToUserProfile(respData);
        }

        public virtual UserAgentData GetAgentByUUID(UUID userId)
        {
            try
            {
                return ReadAgentFrom(AskForAgentByUuid(userId), strict: false);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat(
                    "[OGS1 USER SERVICES]: Error when trying to fetch agent data by uuid from remote user server: {0}",
                    e);
            }

            return null;
        }

        /// <summary>
        /// An agent's row from the user server, with "no session row" told from a lookup that failed: null only when the user server answers <c>unknown_user</c>; the call failing or any other answer than
        /// a row is thrown.
        /// </summary>
        public virtual UserAgentData ReadAgentByUUID(UUID userId)
        {
            return ReadAgentFrom(AskForAgentByUuid(userId), strict: true);
        }

        protected virtual Hashtable AskForAgentByUuid(UUID userId)
        {
            Hashtable param = new Hashtable();
            param["avatar_uuid"] = userId.ToString();
            List<object> parameters = new List<object>();
            parameters.Add(param);

            XmlRpcRequest req = new XmlRpcRequest("get_agent_by_uuid", parameters);
            XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(GetUserServerURL(userId), "get_agent_by_uuid"), 6000);

            return (Hashtable)resp.Value;
        }

        private static UserAgentData ReadAgentFrom(Hashtable respData, bool strict)
        {
            if (respData == null)
                throw new InvalidOperationException("the user server gave no answer to get_agent_by_uuid");
            if (respData.Contains("error_type"))
            {
                string kind = Convert.ToString(respData["error_type"]);
                if (strict && kind != "unknown_user")
                    throw new InvalidOperationException("the user server answered get_agent_by_uuid with " + kind + ": " + respData["error_desc"]);
                return null;
            }

            UUID sessionid = UUID.Zero;

            UserAgentData userAgent = new UserAgentData();
            userAgent.Handle = Convert.ToUInt64((string)respData["handle"]);
            UUID.TryParse((string)respData["sessionid"], out sessionid);
            userAgent.SessionID = sessionid;
            userAgent.AgentOnline = (string)respData["agent_online"] == "TRUE";

            return userAgent;
        }

        public virtual UserProfileData GetUserByName(string firstName, string lastName)
        {
            return GetUserProfile(firstName + " " + lastName);
        }

        public virtual List<AvatarPickerAvatar> GeneratePickerResults(UUID queryID, string query)
        {
            List<AvatarPickerAvatar> pickerlist = new List<AvatarPickerAvatar>();

            // What the user service's search keeps (ASCII letters and digits and the space between the names): a text with none of them finds nothing, and is not worth the call.
            string cleaned = PickerNameText.Clean(query);
            if (PickerNameText.Characters(cleaned) == 0)
                return pickerlist;

            try
            {
                Hashtable param = new Hashtable();
                param["queryid"] = (string)queryID.ToString();
                param["avquery"] = cleaned;
                List<object> parameters = new List<object>();
                parameters.Add(param);

                string methodName = "get_avatar_picker_avatar";
                XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
                XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(m_commsManager.NetworkServersInfo.UserURL, methodName), 3000);

                Hashtable respData = (Hashtable)resp.Value;
                pickerlist = ConvertXMLRPCDataToAvatarPickerList(queryID, respData);
            }
            catch (WebException e)
            {
                m_log.Warn("[OGS1 USER SERVICES]: Error when trying to fetch Avatar Picker Response: " +
                           e.Message);
                // Return Empty picker list (no results)
            }
            return pickerlist;
        }

        /// <summary>
        /// Get a user profile from the user server
        /// </summary>
        /// <param name="avatarID"></param>
        /// <returns>null if the request fails</returns>
        protected virtual UserProfileData GetUserProfile(string name)
        {
            try
            {
                Hashtable param = new Hashtable();
                param["avatar_name"] = name;
                List<object> parameters = new List<object>();
                parameters.Add(param);

                string methodName = "get_user_by_name";
                XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
                XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(m_commsManager.NetworkServersInfo.UserURL, methodName), 45000);

                Hashtable respData = (Hashtable)resp.Value;

                return ConvertXMLRPCDataToUserProfile(respData);
            }
            catch (WebException e)
            {
                m_log.ErrorFormat(
                    "[OGS1 USER SERVICES]: Error when trying to fetch profile data by name from remote user server: {0}",
                    e);
            }

            return null;
        }

        /// <summary>
        /// Get a user profile from the user server
        /// </summary>
        /// <param name="avatarID"></param>
        /// <returns>null if the request fails</returns>
        public virtual UserProfileData GetUserByUUID(UUID avatarID)
        {
            try
            {
                Hashtable param = new Hashtable();
                param["avatar_uuid"] = avatarID.ToString();
                List<object> parameters = new List<object>();
                parameters.Add(param);

                string methodName = "get_user_by_uuid";
                XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
                XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(m_commsManager.NetworkServersInfo.UserURL, methodName), 45000);

                Hashtable respData = (Hashtable)resp.Value;

                return ConvertXMLRPCDataToUserProfile(respData);
            }
            catch (Exception e)
            {
                System.Diagnostics.StackTrace trace = new System.Diagnostics.StackTrace();

                m_log.ErrorFormat(
                    "[OGS1 USER SERVICES]: Error when trying to fetch profile data by uuid from remote user server: {0} {1}",
                    e.Message, trace);
            }

            return null;
        }

        /// <summary>
        /// A user profile from the user server by id, with a "no such account" told from a lookup that failed (<see cref="IUserDataPlugin.ReadUserByUUID"/>): null only when the user server answers
        /// <c>unknown_user</c>; the call failing (the server not reached, a timeout, a fault) or any other answer than a profile is thrown, and the caller does not take it for a missing account.
        /// </summary>
        public virtual UserProfileData ReadUserByUUID(UUID avatarID)
        {
            return ReadProfileFrom(AskForUserByUuid(avatarID), "get_user_by_uuid");
        }

        /// <summary>
        /// A user profile from the user server by name, told as <see cref="ReadUserByUUID"/> tells it: null only when the user server answers <c>unknown_user</c>; the call failing or any other answer than a profile is thrown.
        /// </summary>
        public virtual UserProfileData ReadUserByName(string firstName, string lastName)
        {
            return ReadProfileFrom(AskForUserByName(firstName + " " + lastName), "get_user_by_name");
        }

        private UserProfileData ReadProfileFrom(Hashtable respData, string method)
        {
            if (respData == null)
                throw new InvalidOperationException("the user server gave no answer to " + method);
            if (respData.Contains("error_type"))
            {
                string kind = Convert.ToString(respData["error_type"]);
                if (kind == "unknown_user")
                    return null;
                throw new InvalidOperationException("the user server answered " + method + " with " + kind + ": " + respData["error_desc"]);
            }

            return ConvertXMLRPCDataToUserProfile(respData);
        }

        /// <summary>The user server's answer to <c>get_user_by_name</c>; a call that fails throws. A test supplies its own.</summary>
        protected virtual Hashtable AskForUserByName(string name)
        {
            Hashtable param = new Hashtable();
            param["avatar_name"] = name;
            List<object> parameters = new List<object>();
            parameters.Add(param);

            string methodName = "get_user_by_name";
            XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
            XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(m_commsManager.NetworkServersInfo.UserURL, methodName), 45000);
            if (resp.IsFault)
                throw new InvalidOperationException("the user server answered get_user_by_name with a fault: " + resp.FaultString);

            return resp.Value as Hashtable;
        }

        /// <summary>The user server's answer to <c>get_user_by_uuid</c>; a call that fails throws. A test supplies its own.</summary>
        protected virtual Hashtable AskForUserByUuid(UUID avatarID)
        {
            Hashtable param = new Hashtable();
            param["avatar_uuid"] = avatarID.ToString();
            List<object> parameters = new List<object>();
            parameters.Add(param);

            string methodName = "get_user_by_uuid";
            XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
            XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(m_commsManager.NetworkServersInfo.UserURL, methodName), 45000);
            if (resp.IsFault)
                throw new InvalidOperationException("the user server answered get_user_by_uuid with a fault: " + resp.FaultString);

            return resp.Value as Hashtable;
        }

        // Passwords are stored and checked on the user server (ADR 0021); a region asks it for nothing of the kind.
        public bool SetUserPassword(UUID user, string passwordHash, string passwordSalt, string passwordHash2, int passwordScheme, string passwordMarker)
        {
            return false;
        }

        public bool UpgradeLegacyPassword(UUID user, string expectedLegacyHash, string passwordHash2, string placeholder)
        {
            return false;
        }

        public bool ReplaceArgon2Hash(UUID user, string expectedHash2, string newHash2)
        {
            return false;
        }

        public Halcyon.Security.PasswordStats GetPasswordStats()
        {
            return null;
        }

        public virtual bool UpdateUserProfile(UserProfileData userProfile, UserProfileFields fields)
        {
            m_log.Debug("[OGS1 USER SERVICES]: Asking UserServer to update profile.");
            
            Hashtable param = new Hashtable();
            param["avatar_uuid"] = userProfile.ID.ToString();
            //param["AllowPublish"] = userProfile.ToString();
            param["FLImageID"] = userProfile.FirstLifeImage.ToString();
            param["ImageID"] = userProfile.Image.ToString();
            //param["MaturePublish"] = MaturePublish.ToString();
            param["AboutText"] = userProfile.AboutText;
            param["FLAboutText"] = userProfile.FirstLifeAboutText;
            param["webLoginKey"] = userProfile.WebLoginKey.ToString();

            param["home_region"] = userProfile.HomeRegion.ToString();
            param["home_region_id"] = userProfile.HomeRegionID.ToString();

            param["home_pos_x"] = userProfile.HomeLocationX.ToString();
            param["home_pos_y"] = userProfile.HomeLocationY.ToString();
            param["home_pos_z"] = userProfile.HomeLocationZ.ToString();
            param["home_look_x"] = userProfile.HomeLookAtX.ToString();
            param["home_look_y"] = userProfile.HomeLookAtY.ToString();
            param["home_look_z"] = userProfile.HomeLookAtZ.ToString();
            param["user_flags"] = userProfile.UserFlags.ToString();
            param["god_level"] = userProfile.GodLevel.ToString();
            param["custom_type"] = userProfile.CustomType.ToString();
            param["partner"] = userProfile.Partner.ToString();
            param["profileURL"] = userProfile.ProfileURL;
            // Every value is still sent, as a 10.0.0 user server applies them all; a 10.0.1 one applies and writes only the fields named here
            // (this copy may be minutes old). A 10.0.0 user server ignores the key.
            if (fields != UserProfileFields.All)
                param["changed"] = fields.ToString();

            List<object> parameters = new List<object>();
            parameters.Add(param);

            string methodName = "update_user_profile";
            XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
            XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(GetUserServerURL(userProfile.ID), methodName), 3000);

            Hashtable respData = (Hashtable)resp.Value;
            if (respData != null)
            {
                if (respData.Contains("returnString"))
                {
                    if (((string)respData["returnString"]).ToUpperInvariant() != "TRUE")
                    {
                        m_log.Warn("[GRID]: Unable to update user profile, User Server Reported an issue");
                        return false;
                    }
                }
                else
                {
                    m_log.Warn("[GRID]: Unable to update user profile, UserServer didn't understand me!");
                    return false;
                }
            }
            else
            {
                m_log.Warn("[GRID]: Unable to update user profile, UserServer didn't understand me!");
                return false;
            }

            return true;
        }

        /// <summary>
        /// Adds a new friend to the database for XUser
        /// </summary>
        /// <param name="friendlistowner">The agent that who's friends list is being added to</param>
        /// <param name="friend">The agent that being added to the friends list of the friends list owner</param>
        /// <param name="perms">A uint bit vector for set perms that the friend being added has; 0 = none, 1=This friend can see when they sign on, 2 = map, 4 edit objects </param>
        public virtual void AddNewUserFriend(UUID friendlistowner, UUID friend, uint perms)
        {
            try
            {
                Hashtable param = new Hashtable();
                param["ownerID"] = friendlistowner.Guid.ToString();
                param["friendID"] = friend.Guid.ToString();
                param["friendPerms"] = perms.ToString();
                List<object> parameters = new List<object>();
                parameters.Add(param);

                string methodName = "add_new_user_friend";
                XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
                XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(m_commsManager.NetworkServersInfo.UserURL, methodName), 3000);

                Hashtable respData = (Hashtable)resp.Value;
                if (respData != null)
                {
                    if (respData.Contains("returnString"))
                    {
                        if ((string)respData["returnString"] == "TRUE")
                        {

                        }
                        else
                        {
                            m_log.Warn("[GRID]: Unable to add new friend, User Server Reported an issue");
                        }
                    }
                    else
                    {
                        m_log.Warn("[GRID]: Unable to add new friend, UserServer didn't understand me!");
                    }
                }
                else
                {
                    m_log.Warn("[GRID]: Unable to add new friend, UserServer didn't understand me!");

                }
            }
            catch (WebException e)
            {
                m_log.Warn("[GRID]: Error when trying to AddNewUserFriend: " +
                           e.Message);

            }
        }

        /// <summary>
        /// Delete friend on friendlistowner's friendlist.
        /// </summary>
        /// <param name="friendlistowner">The agent that who's friends list is being updated</param>
        /// <param name="friend">The Ex-friend agent</param>
        public virtual void RemoveUserFriend(UUID friendlistowner, UUID friend)
        {
            try
            {
                Hashtable param = new Hashtable();
                param["ownerID"] = friendlistowner.Guid.ToString();
                param["friendID"] = friend.Guid.ToString();

                List<object> parameters = new List<object>();
                parameters.Add(param);

                string methodName = "remove_user_friend";
                XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
                XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(m_commsManager.NetworkServersInfo.UserURL,methodName), 3000);

                Hashtable respData = (Hashtable)resp.Value;
                if (respData != null)
                {
                    if (respData.Contains("returnString"))
                    {
                        if ((string)respData["returnString"] == "TRUE")
                        {

                        }
                        else
                        {
                            m_log.Warn("[GRID]: Unable to remove friend, User Server Reported an issue");
                        }
                    }
                    else
                    {
                        m_log.Warn("[GRID]: Unable to remove friend, UserServer didn't understand me!");
                    }
                }
                else
                {
                    m_log.Warn("[GRID]: Unable to remove friend, UserServer didn't understand me!");

                }
            }
            catch (WebException e)
            {
                m_log.Warn("[GRID]: Error when trying to RemoveUserFriend: " +
                           e.Message);

            }
        }

        /// <summary>
        /// Update permissions for friend on friendlistowner's friendlist.
        /// </summary>
        /// <param name="friendlistowner">The agent that who's friends list is being updated</param>
        /// <param name="friend">The agent that is getting or loosing permissions</param>
        /// <param name="perms">A uint bit vector for set perms that the friend being added has; 0 = none, 1=This friend can see when they sign on, 2 = map, 4 edit objects </param>
        public virtual void UpdateUserFriendPerms(UUID friendlistowner, UUID friend, uint perms)
        {
            try
            {
                Hashtable param = new Hashtable();
                param["ownerID"] = friendlistowner.Guid.ToString();
                param["friendID"] = friend.Guid.ToString();
                param["friendPerms"] = perms.ToString();
                List<object> parameters = new List<object>();
                parameters.Add(param);

                string methodName = "update_user_friend_perms";
                XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
                XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(m_commsManager.NetworkServersInfo.UserURL, methodName), 3000);

                Hashtable respData = (Hashtable)resp.Value;
                if (respData != null)
                {
                    if (respData.Contains("returnString"))
                    {
                        if ((string)respData["returnString"] == "TRUE")
                        {

                        }
                        else
                        {
                            m_log.Warn("[GRID]: Unable to update_user_friend_perms, User Server Reported an issue");
                        }
                    }
                    else
                    {
                        m_log.Warn("[GRID]: Unable to update_user_friend_perms, UserServer didn't understand me!");
                    }
                }
                else
                {
                    m_log.Warn("[GRID]: Unable to update_user_friend_perms, UserServer didn't understand me!");

                }
            }
            catch (WebException e)
            {
                m_log.Warn("[GRID]: Error when trying to update_user_friend_perms: " +
                           e.Message);
            }
        }

        /// <summary>
        /// Returns a list of FriendsListItems that describe the friends and permissions in the friend relationship for UUID friendslistowner
        /// </summary>
        /// <param name="friendlistowner">The agent that we're retreiving the friends Data.</param>
        private List<FriendListItem> GetUserFriendListOld(UUID friendlistowner)
        {
            m_log.Warn("[FRIEND]: Calling OGS1/GetUserFriendListOld for " + friendlistowner.ToString());
            List<FriendListItem> buddylist = new List<FriendListItem>();

            try
            {
                Hashtable param = new Hashtable();
                param["ownerID"] = friendlistowner.Guid.ToString();

                List<object> parameters = new List<object>();
                parameters.Add(param);

                string methodName = "get_user_friend_list";
                XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
                XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(m_commsManager.NetworkServersInfo.UserURL, methodName), 8000);

                Hashtable respData = (Hashtable)resp.Value;

                if (respData != null && respData.Contains("avcount"))
                {
                    buddylist = ConvertXMLRPCDataToFriendListItemList(respData);
                }

            }
            catch (WebException e)
            {
                m_log.Warn("[OGS1 USER SERVICES]: Error when trying to fetch Avatar's friends list: " +
                           e.Message);
                // Return Empty list (no friends)
            }
            return buddylist;
        }

        /// <summary>
        /// The response that will be returned from a command
        /// </summary>
        public enum GetUserFriendListResult
        {
            OK = 0,
            ERROR = 1,
            UNAUTHORIZED = 2,
            INVALID = 3,
            // NOTIMPLEMENTED means no such URL/operation (older servers return this when new commands are added)
            NOTIMPLEMENTED = 4
        }

        /// <summary>
        /// Returns a list of FriendsListItems that describe the friends and permissions in the friend
        /// relationship for UUID friendslistowner.
        /// </summary>
        /// <param name="friendlistowner">The agent that we're retreiving the friends Data for.</param>
        private GetUserFriendListResult GetUserFriendList2(UUID friendlistowner, out List<FriendListItem> results)
        {
            Util.SlowTimeReporter slowCheck = new Util.SlowTimeReporter("[FRIEND]: GetUserFriendList2 for "+friendlistowner.ToString()+" took");
            try
            {
                List<FriendListItem> EMPTY_RESULTS = new List<FriendListItem>();
                string uri = m_commsManager.NetworkServersInfo.UserURL + "/get_user_friend_list2/";
                HttpWebRequest friendListRequest = (HttpWebRequest)WebRequest.Create(uri);
                friendListRequest.Method = "POST";
                friendListRequest.ContentType = "application/octet-stream";
                friendListRequest.Timeout = FriendsListRequest.TIMEOUT;

                // Default results are empty
                results = EMPTY_RESULTS;

//                m_log.WarnFormat("[FRIEND]: Msg/GetUserFriendList2({0}) using URI '{1}'", friendlistowner, uri);
                FriendsListRequest request = FriendsListRequest.FromUUID(friendlistowner);
                try
                {
                    // send the Post
                    Stream os = friendListRequest.GetRequestStream();
                    ProtoBuf.Serializer.Serialize(os, request);

                    os.Flush();
                    os.Close();

//                    m_log.InfoFormat("[FRIEND]: Posted GetUserFriendList2 request remotely {0}", uri);
                }
                catch (Exception e)
                {
                    m_log.WarnFormat("[FRIEND]: GetUserFriendList2 call failed {0}", e);
                    return GetUserFriendListResult.ERROR;
                }

                // Let's wait for the response
                try
                {
                    HttpWebResponse webResponse = (HttpWebResponse)friendListRequest.GetResponse();
                    if (webResponse == null)
                    {
                        m_log.Error("[FRIEND]: Null reply on GetUserFriendList2 put");
                        return GetUserFriendListResult.ERROR;
                    }
                    //this will happen during the initial rollout and tells us we need to fall back to the old method
                    if (webResponse.StatusCode == HttpStatusCode.NotFound)
                    {
                        m_log.WarnFormat("[FRIEND]: NotFound on reply of GetUserFriendList2");
                        return GetUserFriendListResult.NOTIMPLEMENTED;
                    }
                    if (webResponse.StatusCode != HttpStatusCode.OK)
                    {
                        m_log.ErrorFormat("[FRIEND]: Error on reply of GetUserFriendList2 {0}", friendlistowner);
                        return GetUserFriendListResult.ERROR;
                    }

                    // Request/response succeeded.
                    results = FriendsListResponse.DeserializeFromStream(webResponse.GetResponseStream());
                    // m_log.InfoFormat("[FRIEND]: Returning {0} friends for {1}", results.Count, friendlistowner);
                    return GetUserFriendListResult.OK;
                }
                catch (WebException ex)
                {
                    HttpWebResponse webResponse = ex.Response as HttpWebResponse;
                    if (webResponse != null)
                    {
                        //this will happen during the initial rollout and tells us we need to fall back to the 
                        //old method
                        if (webResponse.StatusCode == HttpStatusCode.NotFound)
                        {
                            m_log.InfoFormat("[FRIEND]: NotFound exception on reply of GetUserFriendList2");
                            return GetUserFriendListResult.NOTIMPLEMENTED;
                        }
                    }
                    m_log.ErrorFormat("[FRIEND]: exception on reply of GetUserFriendList2 for {0}", request.FriendListOwner);
                }
                return GetUserFriendListResult.ERROR;
            }
            finally
            {
                slowCheck.Complete();
            }
        }

        public List<FriendListItem> GetUserFriendList(UUID friendlistowner)
        {
            List<FriendListItem> results;
            GetUserFriendListResult rc = GetUserFriendList2(friendlistowner, out results);
            if (rc == GetUserFriendListResult.NOTIMPLEMENTED)
                results = GetUserFriendListOld(friendlistowner);
            return results;
        }

        public virtual Dictionary<UUID, FriendRegionInfo> GetFriendRegionInfos(List<UUID> uuids)
        {
            Dictionary<UUID, FriendRegionInfo> result = new Dictionary<UUID, FriendRegionInfo>();

            // ask MessageServer about the current on-/offline status and regions the friends are in
            List<object> parameters = new List<object>();
            Hashtable map = new Hashtable();

            ArrayList list = new ArrayList();
            foreach (UUID uuid in uuids)
            {
                list.Add(uuid.ToString());
                list.Add(uuid.ToString());
            }
            map["uuids"] = list;

            map["recv_key"] = m_commsManager.NetworkServersInfo.UserRecvKey;
            map["send_key"] = m_commsManager.NetworkServersInfo.UserSendKey;

            parameters.Add(map);

            try
            {
                string methodName = "get_presence_info_bulk";
                XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
                XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(m_commsManager.NetworkServersInfo.MessagingURL, methodName), 8000);

                Hashtable respData = resp != null ? (Hashtable)resp.Value : null;

                if (respData == null || respData.ContainsKey("faultMessage"))
                {
                    m_log.WarnFormat("[OGS1 USER SERVICES]: Contacting MessagingServer about user-regions resulted in error: {0}",
                                     respData == null ? "<unknown error>" : respData["faultMessage"]);
                }
                else if (!respData.ContainsKey("count"))
                {
                    m_log.WarnFormat("[OGS1 USER SERVICES]: Wrong format in response for MessagingServer request get_presence_info_bulk: missing 'count' field");
                }
                else
                {
                    int count = (int)respData["count"];
                    m_log.DebugFormat("[OGS1 USER SERVICES]: Request returned {0} results.", count);
                    for (int i = 0; i < count; ++i)
                    {
                        if (respData.ContainsKey("uuid_" + i) && respData.ContainsKey("isOnline_" + i) && respData.ContainsKey("regionHandle_" + i))
                        {
                            UUID uuid;
                            if (UUID.TryParse((string)respData["uuid_" + i], out uuid))
                            {
                                FriendRegionInfo info = new FriendRegionInfo();
                                info.isOnline = (bool)respData["isOnline_" + i];
                                if (info.isOnline)
                                {
                                    // TODO remove this after the next protocol update (say, r7800?)
                                    info.regionHandle = Convert.ToUInt64(respData["regionHandle_" + i]);

                                    // accept missing id
                                    if (respData.ContainsKey("regionID_" + i))
                                        UUID.TryParse((string)respData["regionID_" + i], out info.regionID);
                                }

                                result.Add(uuid, info);
                            }
                        }
                        else
                        {
                            m_log.WarnFormat("[OGS1 USER SERVICES]: Response to get_presence_info_bulk contained an error in entry {0}", i);
                        }
                    }
                }
            }
            catch (WebException e)
            {
                m_log.ErrorFormat("[OGS1 USER SERVICES]: Network problems when trying to fetch friend infos: {0}", e.Message);
            }

            m_log.DebugFormat("[OGS1 USER SERVICES]: Returning {0} entries", result.Count);

            return result;
        }

        public virtual AvatarAppearance GetUserAppearance(UUID user)
        {
            AvatarAppearance appearance = null;

            try
            {
                Hashtable param = new Hashtable();
                param["owner"] = user.ToString();

                List<object> parameters = new List<object>();
                parameters.Add(param);

                string methodName = "get_avatar_appearance";
                XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
                XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(GetUserServerURL(user), methodName), 8000);

                Hashtable respData = (Hashtable)resp.Value;
                appearance = ConvertXMLRPCDataToAvatarAppearance(respData);
            }
            catch (WebException e)
            {
                m_log.ErrorFormat("[OGS1 USER SERVICES]: Network problems when trying to fetch appearance for avatar {0}, {1}", user, e.Message);
            }

            return appearance;
        }

        public virtual AvatarAppearance GetBotOutfit(UUID user, string outfitName)
        {
            AvatarAppearance appearance = null;

            try
            {
                Hashtable param = new Hashtable();
                param["owner"] = user.ToString();
                param["outfitName"] = outfitName;

                List<object> parameters = new List<object>();
                parameters.Add(param);

                string methodName = "get_bot_outfit";
                XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
                XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(GetUserServerURL(user), methodName), 8000);

                Hashtable respData = (Hashtable)resp.Value;
                appearance = ConvertXMLRPCDataToAvatarAppearance(respData);
            }
            catch (WebException e)
            {
                m_log.ErrorFormat("[OGS1 USER SERVICES]: Network problems when trying to fetch appearance for avatar {0}, {1}", user, e.Message);
            }

            return appearance;
        }

        public virtual void UpdateUserAppearance(UUID user, AvatarAppearance appearance)
        {
            try
            {
                Hashtable param = appearance.ToHashTable();
                param["owner"] = user.ToString();

                List<object> parameters = new List<object>();
                parameters.Add(param);
                XmlRpcRequest req = new XmlRpcRequest("update_avatar_appearance", parameters);
                XmlRpcResponse resp = req.Send(GetUserServerURL(user), 8000);
                Hashtable respData = (Hashtable)resp.Value;

                if (respData != null)
                {
                    if (respData.Contains("returnString"))
                    {
                        if ((string)respData["returnString"] == "TRUE")
                        {

                        }
                        else
                        {
                            m_log.Warn("[GRID]: Unable to update_user_appearance, User Server Reported an issue");
                        }
                    }
                    else
                    {
                        m_log.Warn("[GRID]: Unable to update_user_appearance, UserServer didn't understand me!");
                    }
                }
                else
                {
                    m_log.Warn("[GRID]: Unable to update_user_appearance, UserServer didn't understand me!");
                }
            }
            catch (WebException e)
            {
                m_log.Warn("[OGS1 USER SERVICES]: Error when trying to update Avatar's appearance: " +
                           e.Message);
                // Return Empty list (no friends)
            }
        }

        public virtual BotOutfitStoreResult AddOrUpdateBotOutfit(UUID userID, string outfitName, AvatarAppearance appearance, int maxOutfits)
        {
            try
            {
                Hashtable param = appearance.ToHashTable();
                param["owner"] = userID.ToString();
                param["outfitName"] = outfitName;
                param["maxOutfits"] = maxOutfits.ToString();

                List<object> parameters = new List<object>();
                parameters.Add(param);
                XmlRpcRequest req = new XmlRpcRequest("add_bot_outfit", parameters);
                XmlRpcResponse resp = req.Send(GetUserServerURL(userID), 8000);
                Hashtable respData = (Hashtable)resp.Value;

                if (respData != null)
                {
                    if (respData.Contains("returnString"))
                    {
                        if ((string)respData["returnString"] == "TRUE")
                        {
                            return BotOutfitStoreResult.Stored;
                        }
                        else if (respData.Contains("error_type") && (string)respData["error_type"] == "outfit_limit")
                        {
                            return BotOutfitStoreResult.LimitReached;
                        }
                        else
                        {
                            m_log.Warn("[GRID]: Unable to add_bot_outfit, User Server Reported an issue");
                        }
                    }
                    else
                    {
                        m_log.Warn("[GRID]: Unable to add_bot_outfit, UserServer didn't understand me!");
                    }
                }
                else
                {
                    m_log.Warn("[GRID]: Unable to add_bot_outfit, UserServer didn't understand me!");
                }
            }
            catch (WebException e)
            {
                m_log.Warn("[OGS1 USER SERVICES]: Error when trying to add bot outfit: " +
                           e.Message);
            }

            return BotOutfitStoreResult.Failed;
        }

        public virtual void RemoveBotOutfit(UUID userID, string outfitName)
        {
            try
            {
                Hashtable param = new Hashtable();
                param["userID"] = userID.ToString();
                param["outfitName"] = outfitName;

                List<object> parameters = new List<object>();
                parameters.Add(param);
                XmlRpcRequest req = new XmlRpcRequest("remove_bot_outfit", parameters);
                XmlRpcResponse resp = req.Send(GetUserServerURL(userID), 8000);
                Hashtable respData = (Hashtable)resp.Value;

                if (respData != null)
                {
                    if (respData.Contains("returnString"))
                    {
                        if ((string)respData["returnString"] == "TRUE")
                        {

                        }
                        else
                        {
                            m_log.Warn("[GRID]: Unable to remove_bot_outfit, User Server Reported an issue");
                        }
                    }
                    else
                    {
                        m_log.Warn("[GRID]: Unable to remove_bot_outfit, UserServer didn't understand me!");
                    }
                }
                else
                {
                    m_log.Warn("[GRID]: Unable to remove_bot_outfit, UserServer didn't understand me!");
                }
            }
            catch (WebException e)
            {
                m_log.Warn("[OGS1 USER SERVICES]: Error when trying to remove bot outfit: " +
                           e.Message);
                // Return Empty list (no friends)
            }
        }

        public virtual List<string> GetBotOutfitsByOwner(UUID userID)
        {
            // null when the user server could not say: an empty list is "this owner has none", which is something else
            List<string> response = null;
            try
            {
                Hashtable param = new Hashtable();
                param.Add("userID", userID.ToString());

                List<object> parameters = new List<object>();
                parameters.Add(param);

                string methodName = "get_bot_outfits_by_owner";
                XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
                XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(GetUserServerURL(UUID.Zero), methodName), 8000);

                Hashtable respData = (Hashtable)resp.Value;

                if (respData != null)
                {
                    if (respData.Contains("returnString"))
                    {
                        if ((string)respData["returnString"] == "TRUE")
                        {
                            response = new List<string>();
                            foreach (object key in respData.Keys)
                                if (key.ToString() != "returnString")
                                    response.Add(respData[key].ToString());
                        }
                        else
                        {
                            m_log.Warn("[GRID]: Unable to get_bot_outfits_by_owner, User Server Reported an issue");
                        }
                    }
                    else
                    {
                        m_log.Warn("[GRID]: Unable to get_bot_outfits_by_owner, UserServer didn't understand me!");
                    }
                }
                else
                {
                    m_log.Warn("[GRID]: Unable to get_bot_outfits_by_owner, UserServer didn't understand me!");
                }
            }
            catch (WebException e)
            {
                m_log.ErrorFormat("[OGS1 USER SERVICES]: Network problems when trying to fetch bot outfits, {0}", e.Message);
            }

            return response;
        }

        public virtual void SetCachedBakedTextures(Dictionary<UUID, UUID> bakedTextures)
        {
            try
            {
                Hashtable param = new Hashtable();

                foreach (KeyValuePair<UUID, UUID> bakedTexture in bakedTextures)
                {
                    param[bakedTexture.Key.ToString()] = bakedTexture.Value.ToString();
                }

                List<object> parameters = new List<object>();
                parameters.Add(param);
                XmlRpcRequest req = new XmlRpcRequest("set_cached_baked_textures", parameters);
                XmlRpcResponse resp = req.Send(GetUserServerURL(UUID.Zero), 8000);
                Hashtable respData = (Hashtable)resp.Value;

                if (respData != null)
                {
                    if (respData.Contains("returnString"))
                    {
                        if ((string)respData["returnString"] != "TRUE")
                        {
                            m_log.Warn("[GRID]: Unable to set_cached_baked_textures, User Server Reported an issue");
                        }
                    }
                    else
                    {
                        m_log.Warn("[GRID]: Unable to set_cached_baked_textures, UserServer didn't understand me!");
                    }
                }
                else
                {
                    m_log.Warn("[GRID]: Unable to set_cached_baked_textures, UserServer didn't understand me!");
                }
            }
            catch (WebException e)
            {
                m_log.Warn("[OGS1 USER SERVICES]: Error when trying to set_cached_baked_textures: " +
                           e.Message);
                // Return Empty list (no friends)
            }
        }

        public virtual List<CachedAgentArgs> GetCachedBakedTextures(List<CachedAgentArgs> request)
        {
            List<CachedAgentArgs> response = new List<CachedAgentArgs>();
            try
            {
                Hashtable param = new Hashtable();

                foreach (CachedAgentArgs args in request)
                    param.Add(args.TextureIndex.ToString(), args.ID.ToString());

                List<object> parameters = new List<object>();
                parameters.Add(param);

                string methodName = "get_cached_baked_textures";
                XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
                XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(GetUserServerURL(UUID.Zero), methodName), 8000);

                Hashtable respData = (Hashtable)resp.Value;

                if (respData != null)
                {
                    if (respData.Contains("returnString"))
                    {
                        if ((string)respData["returnString"] == "TRUE")
                        {
                            foreach (object key in respData.Keys)
                                if(key.ToString() != "returnString")
                                    response.Add(new CachedAgentArgs() { TextureIndex = byte.Parse(key.ToString()), ID = UUID.Parse(respData[key].ToString()) });
                        }
                        else
                        {
                            m_log.Warn("[GRID]: Unable to set_cached_baked_textures, User Server Reported an issue");
                        }
                    }
                    else
                    {
                        m_log.Warn("[GRID]: Unable to set_cached_baked_textures, UserServer didn't understand me!");
                    }
                }
                else
                {
                    m_log.Warn("[GRID]: Unable to set_cached_baked_textures, UserServer didn't understand me!");
                }
            }
            catch (WebException e)
            {
                m_log.ErrorFormat("[OGS1 USER SERVICES]: Network problems when trying to fetch cached baked textures, {0}", e.Message);
            }

            return response;
        }

        protected virtual string GetUserServerURL(UUID userID)
        {
            return m_commsManager.NetworkServersInfo.UserURL;
        }

        protected UserProfileData ConvertXMLRPCDataToUserProfile(Hashtable data)
        {
            if (data.Contains("error_type"))
            {
                if ((string)data["error_type"] != "unknown_user")
                    m_log.Warn("[GRID]: " +
                           "Error sent by user server when trying to get user profile: (" +
                           data["error_type"] +
                           "): " + data["error_desc"]);
                return null;
            }

            UserProfileData userData = new UserProfileData();
            userData.FirstName = (string)data["firstname"];
            userData.SurName = (string)data["lastname"];
            userData.ID = new UUID((string)data["uuid"]);
            userData.Created = Convert.ToInt32(data["profile_created"]);
            userData.UserInventoryURI = (string)data["server_inventory"];
            userData.UserAssetURI = (string)data["server_asset"];
            userData.FirstLifeAboutText = (string)data["profile_firstlife_about"];
            userData.FirstLifeImage = new UUID((string)data["profile_firstlife_image"]);
            userData.AboutText = (string)data["profile_about"];
            userData.Image = new UUID((string)data["profile_image"]);
            userData.LastLogin = Convert.ToInt32((string)data["profile_lastlogin"]);
            userData.HomeRegion = Convert.ToUInt64((string)data["home_region"]);
            if (data.Contains("home_region_id"))
                userData.HomeRegionID = new UUID((string)data["home_region_id"]);
            else
                userData.HomeRegionID = UUID.Zero;
            userData.HomeLocation =
                new Vector3((float)Convert.ToDouble((string)data["home_coordinates_x"]),
                              (float)Convert.ToDouble((string)data["home_coordinates_y"]),
                              (float)Convert.ToDouble((string)data["home_coordinates_z"]));
            userData.HomeLookAt =
                new Vector3((float)Convert.ToDouble((string)data["home_look_x"]),
                              (float)Convert.ToDouble((string)data["home_look_y"]),
                              (float)Convert.ToDouble((string)data["home_look_z"]));
            if (data.Contains("user_flags"))
                userData.UserFlags = Convert.ToInt32((string)data["user_flags"]);
            if (data.Contains("god_level"))
                userData.GodLevel = Convert.ToInt32((string)data["god_level"]);

            if (data.Contains("custom_type"))
                userData.CustomType = (string)data["custom_type"];
            else
                userData.CustomType = String.Empty;
            if (userData.CustomType == null)
                userData.CustomType = String.Empty;

            if (data.Contains("partner"))
                userData.Partner = new UUID((string)data["partner"]);
            else
                userData.Partner = UUID.Zero;

            if (data.Contains("profileURL"))
                userData.ProfileURL = (string)data["profileURL"];
            else userData.ProfileURL = String.Empty;
            if (userData.ProfileURL == null)
                userData.ProfileURL = String.Empty;

            return userData;
        }            

        protected AvatarAppearance ConvertXMLRPCDataToAvatarAppearance(Hashtable data)
        {
            if (data != null)
            {
                if (data.Contains("error_type"))
                {
                    if ((string)data["error_type"] != "unknown_user")
                        m_log.Warn("[GRID]: " +
                               "Error sent by user server when trying to get user appearance: (" +
                               data["error_type"] +
                               "): " + data["error_desc"]);
                    return null;
                }
                else
                {
                    return new AvatarAppearance(data);
                }
            }
            else
            {
                m_log.Error("[GRID]: The avatar appearance is null, something bad happenend");
                return null;
            }
        }

        protected List<AvatarPickerAvatar> ConvertXMLRPCDataToAvatarPickerList(UUID queryID, Hashtable data)
        {
            List<AvatarPickerAvatar> pickerlist = new List<AvatarPickerAvatar>();
            int pickercount = Convert.ToInt32((string)data["avcount"]);
            UUID respqueryID = new UUID((string)data["queryid"]);
            if (queryID == respqueryID)
            {
                for (int i = 0; i < pickercount; i++)
                {
                    AvatarPickerAvatar apicker = new AvatarPickerAvatar();
                    UUID avatarID = new UUID((string)data["avatarid" + i.ToString()]);
                    string firstname = (string)data["firstname" + i.ToString()];
                    string lastname = (string)data["lastname" + i.ToString()];
                    apicker.AvatarID = avatarID;
                    apicker.firstName = firstname;
                    apicker.lastName = lastname;
                    pickerlist.Add(apicker);
                }
            }
            else
            {
                m_log.Warn("[OGS1 USER SERVICES]: Got invalid queryID from userServer");
            }
            return pickerlist;
        }

        protected List<FriendListItem> ConvertXMLRPCDataToFriendListItemList(Hashtable data)
        {
            List<FriendListItem> buddylist = new List<FriendListItem>();
            int buddycount = Convert.ToInt32((string)data["avcount"]);


            for (int i = 0; i < buddycount; i++)
            {
                FriendListItem buddylistitem = new FriendListItem();

                buddylistitem.FriendListOwner = new UUID((string)data["ownerID" + i.ToString()]);
                buddylistitem.Friend = new UUID((string)data["friendID" + i.ToString()]);
                buddylistitem.FriendListOwnerPerms = (uint)Convert.ToInt32((string)data["ownerPerms" + i.ToString()]);
                buddylistitem.FriendPerms = (uint)Convert.ToInt32((string)data["friendPerms" + i.ToString()]);

                buddylist.Add(buddylistitem);
            }

            return buddylist;
        }

#region IUserDataPlugin Members


        public void SaveUserPreferences(UserPreferencesData userPrefs)
        {
            Hashtable param = new Hashtable();
            param["userId"] = userPrefs.UserId.ToString();
            param["recvIMsViaEmail"] = userPrefs.ReceiveIMsViaEmail ? "1" : "0";
            param["listedInDirectory"] = userPrefs.ListedInDirectory ? "1" : "0";

            List<object> parameters = new List<object>();
            parameters.Add(param);

            string methodName = "save_user_preferences";
            XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
            XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(m_commsManager.NetworkServersInfo.UserURL, methodName), 3000);

            Hashtable respData = (Hashtable)resp.Value;

            if (respData == null || !respData.Contains("returnString") || ((string) respData["returnString"] != "OK"))
            {
                m_log.Warn("[OGS1 USER SERVICES]: Got invalid response to preference save from user server");
            }
        }

        public UserPreferencesData RetrieveUserPreferences(UUID userId)
        {
            Hashtable param = new Hashtable();
            param["userId"] = userId.ToString();

            List<object> parameters = new List<object>();
            parameters.Add(param);

            string methodName = "get_user_preferences";
            XmlRpcRequest req = new XmlRpcRequest(methodName, parameters);
            XmlRpcResponse resp = req.Send(Util.XmlRpcRequestURI(m_commsManager.NetworkServersInfo.UserURL, methodName), 8000);
            Hashtable respData = (Hashtable)resp.Value;

            if (respData.Contains("error_type"))
            {
                if ((string)respData["error_type"] != "unknown_user")
                    m_log.Warn("[GRID]: " +
                           "Error sent by user server when trying to get user preferences: (" +
                           respData["error_type"] +
                           "): " + respData["error_desc"]);
                return null;
            }
            else
            {
                UserPreferencesData prefs = new UserPreferencesData(userId,
                    ((string)respData["recvIMsViaEmail"]) == "1" ? true : false,
                    ((string)respData["listedInDirectory"]) == "1" ? true : false);

                return prefs;
            }

        }

#endregion
    }
}
