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
using System.Reflection;
using System.Net;
using log4net;
using XmlRpcCore;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.Framework;
using System.Text.RegularExpressions;

namespace Halcyon.Grid.UserServer.Modules
{
    public delegate void logOffUser(UUID AgentID);

    public class UserManager
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public event logOffUser OnLogOffUser;
        private logOffUser handlerLogOffUser;

        private UserDataBaseService m_userDataBaseService;
        private BaseHttpServer m_httpServer;

        /// <summary>
        /// 
        /// </summary>
        /// <param name="userDataBaseService"></param>
        public UserManager(UserDataBaseService userDataBaseService)
        {
            m_userDataBaseService = userDataBaseService;
        }

        public void Initialize(IGridServiceCore core)
        {

        }

        public void PostInitialize()
        {

        }

        private string RESTGetUserProfile(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(httpRequest.RemoteIPEndPoint))
            {
                httpResponse.StatusCode = 403;
                return ("Access is denied for this IP Endpoint");
            }

            UUID id;
            UserProfileData userProfile;

            try
            {
                id = new UUID(param);
            }
            catch (Exception)
            {
                httpResponse.StatusCode = 500;
                return "Malformed Param [" + param + "]";
            }

            userProfile = m_userDataBaseService.LookUpUserProfile(id, false, out bool answered);

            if (userProfile == null && !answered)
            {
                // The database did not answer: that is not a missing account.
                httpResponse.StatusCode = 503;
                return "The user could not be looked up just now.";
            }

            if (userProfile == null)
            {
                httpResponse.StatusCode = 404;
                return "Not Found.";
            }

            return ProfileToXmlRPCResponse(userProfile).ToString();
        }

        public void RegisterHandlers(BaseHttpServer httpServer)
        {
            m_httpServer = httpServer;

            // Rest
            m_httpServer.AddStreamHandler(new RestStreamHandler("DELETE", "/usersessions/", RestDeleteUserSessionMethod)); 
            m_httpServer.AddStreamHandler(new RestStreamHandler("GET", "/users/", RESTGetUserProfile));
            //m_httpServer.AddStreamHandler(new RestStreamHandler("GET", "/users/", RESTGetUserInterests));

            // XmlRpc
            m_httpServer.AddXmlRPCHandler("get_user_by_name", XmlRPCGetUserMethodName);
            m_httpServer.AddXmlRPCHandler("get_user_by_uuid", XmlRPCGetUserMethodUUID);
            m_httpServer.AddXmlRPCHandler("get_avatar_picker_avatar", XmlRPCGetAvatarPickerAvatar);
            m_httpServer.AddXmlRPCHandler("update_user_current_region", XmlRPCAtRegion);
            m_httpServer.AddXmlRPCHandler("logout_of_simulator", XmlRPCLogOffUserMethodUUID);
            m_httpServer.AddXmlRPCHandler("get_agent_by_uuid", XmlRPCGetAgentMethodUUID);
            m_httpServer.AddXmlRPCHandler("update_user_profile", XmlRpcResponseXmlRPCUpdateUserProfile);
            //m_httpServer.AddXmlRPCHandler("update_user_interests", XmlRpcResponseXmlRPCUpdateUserInterests);
            m_httpServer.AddXmlRPCHandler("get_user_preferences", XmlRpcGetUserPreferences);
            m_httpServer.AddXmlRPCHandler("save_user_preferences", XmlRpcSaveUserPreferences);

            // New Style
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("get_user_by_name"), XmlRPCGetUserMethodName));
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("get_user_by_uuid"), XmlRPCGetUserMethodUUID));
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("get_avatar_picker_avatar"), XmlRPCGetAvatarPickerAvatar));
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("update_user_current_region"), XmlRPCAtRegion));
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("logout_of_simulator"), XmlRPCLogOffUserMethodUUID));
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("get_agent_by_uuid"), XmlRPCGetAgentMethodUUID));
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("update_user_profile"), XmlRpcResponseXmlRPCUpdateUserProfile));
            //m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("update_user_interests"), XmlRpcResponseXmlRPCUpdateUserInterests));
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("get_user_preferences"), XmlRpcGetUserPreferences));
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("save_user_preferences"), XmlRpcSaveUserPreferences));
        }

        /// <summary>
        /// Deletes an active agent session
        /// </summary>
        /// <param name="request">The request</param>
        /// <param name="path">The path (eg /bork/narf/test)</param>
        /// <param name="param">Parameters sent</param>
        /// <param name="httpRequest">HTTP request header object</param>
        /// <param name="httpResponse">HTTP response header object</param>
        /// <returns>Success "OK" else error</returns>
        public string RestDeleteUserSessionMethod(string request, string path, string param,
                                                  OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(httpRequest.RemoteIPEndPoint))
            {
                httpResponse.StatusCode = 403;
                return ("Access is denied for this IP Endpoint");
            }

            // TODO! Important!

            return "OK";
        }

        public XmlRpcResponse AvatarPickerListtoXmlRPCResponse(UUID queryID, List<AvatarPickerAvatar> returnUsers)
        {
            XmlRpcResponse response = new XmlRpcResponse();
            Hashtable responseData = new Hashtable();
            // Query Result Information
            responseData["queryid"] = queryID.ToString();
            responseData["avcount"] = returnUsers.Count.ToString();

            for (int i = 0; i < returnUsers.Count; i++)
            {
                responseData["avatarid" + i] = returnUsers[i].AvatarID.ToString();
                responseData["firstname" + i] = returnUsers[i].firstName;
                responseData["lastname" + i] = returnUsers[i].lastName;
            }
            response.Value = responseData;

            return response;
        }

        /// <summary>
        /// This removes characters that are invalid for xml encoding
        /// </summary>
        /// <param name="text">Text to be encoded.</param>
        /// <returns>Text with invalid xml characters removed.</returns>
        public string CleanInvalidXmlChars(string text)
        {
            // From xml spec valid chars:
            // #x9 | #xA | #xD | [#x20-#xD7FF] | [#xE000-#xFFFD] | [#x10000-#x10FFFF]    
            // any Unicode character, excluding the surrogate blocks, FFFE, and FFFF.
            // string re = @"[^\x09\x0A\x0D\x20-\xD7FF\xE000-\xFFFD\x10000-x10FFFF]";
            string re = @"[^a-zA-Z0-9\s\p{P}]";
            return Regex.Replace(text, re, String.Empty);
        }

        /// <summary>
        /// Converts a user profile to an XML element which can be returned
        /// </summary>
        /// <param name="profile">The user profile</param>
        /// <returns>A string containing an XML Document of the user profile</returns>
        public XmlRpcResponse ProfileToXmlRPCResponse(UserProfileData profile)
        {
            XmlRpcResponse response = new XmlRpcResponse();
            Hashtable responseData = new Hashtable();

            // Account information
            responseData["firstname"] = profile.FirstName;
            responseData["lastname"] = profile.SurName;
            responseData["uuid"] = profile.ID.ToString();
            // Server Information
            responseData["server_inventory"] = profile.UserInventoryURI;
            responseData["server_asset"] = profile.UserAssetURI;
            // Profile Information
            responseData["profile_about"] = CleanInvalidXmlChars(profile.AboutText);
            responseData["profile_firstlife_about"] = CleanInvalidXmlChars(profile.FirstLifeAboutText);
            responseData["profile_webloginkey"] = profile.WebLoginKey;
            responseData["profile_firstlife_image"] = profile.FirstLifeImage.ToString();
            responseData["profile_image"] = profile.Image.ToString();
            responseData["profile_created"] = profile.Created.ToString();
            responseData["profile_lastlogin"] = profile.LastLogin.ToString();
            // Home region information
            responseData["home_coordinates_x"] = profile.HomeLocation.X.ToString();
            responseData["home_coordinates_y"] = profile.HomeLocation.Y.ToString();
            responseData["home_coordinates_z"] = profile.HomeLocation.Z.ToString();

            responseData["home_region"] = profile.HomeRegion.ToString();
            responseData["home_region_id"] = profile.HomeRegionID.ToString();

            responseData["home_look_x"] = profile.HomeLookAt.X.ToString();
            responseData["home_look_y"] = profile.HomeLookAt.Y.ToString();
            responseData["home_look_z"] = profile.HomeLookAt.Z.ToString();

            responseData["user_flags"] = profile.UserFlags.ToString();
            responseData["god_level"] = profile.GodLevel.ToString();
            responseData["custom_type"] = profile.CustomType;
            responseData["partner"] = profile.Partner.ToString();
            responseData["profileURL"] = profile.ProfileURL;


            response.Value = responseData;

            return response;
        }

        #region XMLRPC User Methods
        
        public XmlRpcResponse XmlRpcSaveUserPreferences(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse());

            // XmlRpcResponse response = new XmlRpcResponse();
            Hashtable requestData = (Hashtable)request.Params[0];

            UUID userId = UUID.Zero;
            UUID.TryParse((string)requestData["userId"], out userId);
            if (userId == UUID.Zero)
            {
                return this.GenerateXmlRpcError("InvalidArgument", "UserId given is invalid");
            }
            
            bool imsViaEmail = ((string)requestData["recvIMsViaEmail"]) == "1" ? true : false ;
            bool inDirectory = ((string)requestData["listedInDirectory"]) == "1" ? true : false;

            m_userDataBaseService.SaveUserPreferences(new UserPreferencesData(userId, imsViaEmail, inDirectory));

            return this.GenerateSucessResponse();
        }

        private XmlRpcResponse GenerateXmlRpcError(string type, string desc)
        {
            Hashtable responseData = new Hashtable();
            responseData.Add("error_type", type);
            responseData.Add("error_desc", desc);

            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = responseData;

            return response;
        }

        private XmlRpcResponse GenerateSucessResponse()
        {
            Hashtable responseData = new Hashtable();
            responseData.Add("returnString", "OK");

            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = responseData;

            return response;
        }

        public XmlRpcResponse XmlRpcGetUserPreferences(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse());
            
            // XmlRpcResponse response = new XmlRpcResponse();
            Hashtable requestData = (Hashtable)request.Params[0];

            UUID userId = UUID.Zero;
            UUID.TryParse((string)requestData["userId"], out userId);

            if (userId == UUID.Zero)
            {
                return this.GenerateXmlRpcError("InvalidArgument", "UserId given is invalid");
            }

            UserPreferencesData prefs = m_userDataBaseService.RetrieveUserPreferences(userId);
            if (prefs == null)
            {
                return this.GenerateXmlRpcError("DatabaseError", "Database error retrieving user preferences");
            }

            //return the prefs
            Hashtable responseData = new Hashtable();
            responseData["userId"] = userId.ToString();
            responseData["recvIMsViaEmail"] = prefs.ReceiveIMsViaEmail ? "1" : "0";
            responseData["listedInDirectory"] = prefs.ListedInDirectory ? "1" : "0";

            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = responseData;

            return response;
        }

        public XmlRpcResponse XmlRPCGetAvatarPickerAvatar(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse());
            
            // XmlRpcResponse response = new XmlRpcResponse();
            Hashtable requestData = (Hashtable)request.Params[0];
            List<AvatarPickerAvatar> returnAvatar = new List<AvatarPickerAvatar>();
            UUID queryID = new UUID(UUID.Zero.ToString());

            if (requestData.Contains("avquery") && requestData.Contains("queryid"))
            {
                queryID = new UUID((string)requestData["queryid"]);
                returnAvatar = m_userDataBaseService.LookUpAgentPicker(queryID, (string)requestData["avquery"], out bool answered);
                if (!answered)
                    return LookupFailedResponse();   // a search that could not be made is not one that found no one
            }

            m_log.InfoFormat("[AVATARINFO]: Servicing Avatar Query: " + (string)requestData["avquery"]);
            return AvatarPickerListtoXmlRPCResponse(queryID, returnAvatar);
        }

        public XmlRpcResponse XmlRPCAtRegion(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse()); 
            
            XmlRpcResponse response = new XmlRpcResponse();
            Hashtable requestData = (Hashtable)request.Params[0];
            Hashtable responseData = new Hashtable();
            string returnstring = "FALSE";

            if (requestData.Contains("avatar_id") && requestData.Contains("region_handle") &&
                requestData.Contains("region_uuid"))
            {
                UUID regionUUID;
                UUID avatarUUID;
                ulong regionHandle;

                UUID.TryParse(Convert.ToString(requestData["avatar_id"]), out avatarUUID);

                // session_id is optional (nothing in 10.1 sends it yet, a caller that knows its session may): the session whose region it is, or none and then the one the row has now. A session_id that is no id
                // is no session either, and then nothing is written; nor is a region that is no id or a handle that is no number.
                UUID session = UUID.Zero;
                bool sessionOk = !requestData.Contains("session_id") || UUID.TryParse(Convert.ToString(requestData["session_id"]), out session);

                if (avatarUUID != UUID.Zero && sessionOk
                    && UUID.TryParse(Convert.ToString(requestData["region_uuid"]), out regionUUID) && regionUUID != UUID.Zero
                    && ulong.TryParse(Convert.ToString(requestData["region_handle"]), out regionHandle))
                {
                    // the region and its handle only, in one conditional statement; the online mark is the login's and agent_location's, never this call's
                    if (WriteLocation(avatarUUID, session, regionUUID, regionHandle, false, "[REGION UPDATE]"))
                        returnstring = "TRUE";
                }
            }
            responseData.Add("returnString", returnstring);
            response.Value = responseData;
            return response;
        }

        public XmlRpcResponse XmlRPCGetUserMethodName(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse());

            // XmlRpcResponse response = new XmlRpcResponse();
            Hashtable requestData = (Hashtable)request.Params[0];
            UserProfileData userProfile;
            if (requestData.Contains("avatar_name"))
            {
                string query = (string)requestData["avatar_name"];

                if (null == query)
                    return Util.CreateUnknownUserErrorResponse();

                // Regex objAlphaNumericPattern = new Regex("[^a-zA-Z0-9]");

                string[] querysplit = query.Split(' ');

                if (querysplit.Length == 2)
                {
                    userProfile = m_userDataBaseService.LookUpUserProfile(querysplit[0], querysplit[1], false, out bool answered);
                    if (userProfile == null && !answered)
                        return LookupFailedResponse();
                    if (userProfile == null)
                    {
                        return Util.CreateUnknownUserErrorResponse();
                    }
                }
                else
                {
                    return Util.CreateUnknownUserErrorResponse();
                }
            }
            else
            {
                return Util.CreateUnknownUserErrorResponse();
            }

            return ProfileToXmlRPCResponse(userProfile);
        }

        /// <summary>The answer to a lookup the database did not answer (<c>lookup_failed</c>): not <c>unknown_user</c>, which a caller takes for "there is no such account" and may act on or remember.</summary>
        private static XmlRpcResponse LookupFailedResponse()
        {
            XmlRpcResponse failed = new XmlRpcResponse();
            Hashtable failure = new Hashtable();
            failure["error_type"] = "lookup_failed";
            failure["error_desc"] = "The user could not be looked up just now";
            failed.Value = failure;
            return failed;
        }

        public XmlRpcResponse XmlRPCGetUserMethodUUID(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse());
            
            // XmlRpcResponse response = new XmlRpcResponse();
            Hashtable requestData = (Hashtable)request.Params[0];
            UserProfileData userProfile;
            //CFK: this clogs the UserServer log and is not necessary at this time.
            //CFK: m_log.Debug("METHOD BY UUID CALLED");
            if (requestData.Contains("avatar_uuid"))
            {
                try
                {
                    UUID guess = new UUID((string)requestData["avatar_uuid"]);

                    userProfile = m_userDataBaseService.LookUpUserProfile(guess, out bool answered);
                    if (userProfile == null && !answered)
                    {
                        // The store could not be read: that is not "no such account", and the caller must not take it for one (a region remembers an unknown owner for a minute)
                        return LookupFailedResponse();
                    }
                }
                catch (FormatException)
                {
                    return Util.CreateUnknownUserErrorResponse();
                }

                if (userProfile == null)
                {
                    return Util.CreateUnknownUserErrorResponse();
                }
            }
            else
            {
                return Util.CreateUnknownUserErrorResponse();
            }

            return ProfileToXmlRPCResponse(userProfile);
        }

        public XmlRpcResponse XmlRPCGetAgentMethodUUID(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse()); 
            
            XmlRpcResponse response = new XmlRpcResponse();
            Hashtable requestData = (Hashtable)request.Params[0];

            if (requestData.Contains("avatar_uuid"))
            {
                UUID guess;

                UUID.TryParse((string)requestData["avatar_uuid"], out guess);

                if (guess == UUID.Zero)
                {
                    return Util.CreateUnknownUserErrorResponse();
                }

                UserAgentData agentData = m_userDataBaseService.LookUpUserAgent(guess, false, out bool answered);

                if (agentData == null && !answered)
                    return LookupFailedResponse();

                if (agentData == null)
                {
                    return Util.CreateUnknownUserErrorResponse();
                }

                Hashtable responseData = new Hashtable();

                responseData["handle"] = agentData.Handle.ToString();
                responseData["session"] = agentData.SessionID.ToString();
                if (agentData.AgentOnline)
                    responseData["agent_online"] = "TRUE";
                else
                    responseData["agent_online"] = "FALSE";

                response.Value = responseData;
            }
            else
            {
                return Util.CreateUnknownUserErrorResponse();
            }

            return response;
        }

        /// <summary>The fields a region named as changed ("AboutText, Image"); a name this version does not know is ignored.</summary>
        internal static UserProfileFields ParseProfileFields(string changed)
        {
            UserProfileFields fields = UserProfileFields.None;
            foreach (string name in (changed ?? String.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                UserProfileFields one;
                if (Enum.TryParse(name.Trim(), false, out one) && one != UserProfileFields.All && Enum.IsDefined(typeof(UserProfileFields), one))
                    fields |= one;
            }
            return fields;
        }

        public XmlRpcResponse XmlRpcResponseXmlRPCUpdateUserProfile(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse()); 
            
            m_log.Debug("[UserManager]: Got request to update user profile.");
            XmlRpcResponse response = new XmlRpcResponse();
            Hashtable requestData = (Hashtable)request.Params[0];
            Hashtable responseData = new Hashtable();

            if (!requestData.Contains("avatar_uuid"))
            {
                return Util.CreateUnknownUserErrorResponse();
            }

            UUID UserUUID = new UUID((string)requestData["avatar_uuid"]);
            UserProfileData userProfile = m_userDataBaseService.LookUpUserProfile(UserUUID, false, out bool answered);
            if (null == userProfile && !answered)
                return LookupFailedResponse();
            if (null == userProfile)
            {
                return Util.CreateUnknownUserErrorResponse();
            }

            // A 10.0.1 region names the fields it changed ("changed"); its other values are from a copy that may be minutes old, so only the
            // named ones are applied and written. A request that names none (a 10.0.0 region) is applied and written whole, as it always was.
            UserProfileFields fields = requestData.Contains("changed") ? ParseProfileFields(requestData["changed"] as string) : UserProfileFields.All;
            bool all = fields == UserProfileFields.All;
            // don't know how yet.
            if (requestData.Contains("AllowPublish"))
            {
            }
            if ((fields & UserProfileFields.FirstLifeImage) != 0 && requestData.Contains("FLImageID"))
            {
                userProfile.FirstLifeImage = new UUID((string)requestData["FLImageID"]);
            }
            if ((fields & UserProfileFields.Image) != 0 && requestData.Contains("ImageID"))
            {
                userProfile.Image = new UUID((string)requestData["ImageID"]);
            }
            // dont' know how yet
            if (requestData.Contains("MaturePublish"))
            {
            }
            if ((fields & UserProfileFields.AboutText) != 0 && requestData.Contains("AboutText"))
            {
                userProfile.AboutText = (string)requestData["AboutText"];
            }
            if ((fields & UserProfileFields.FirstLifeAboutText) != 0 && requestData.Contains("FLAboutText"))
            {
                userProfile.FirstLifeAboutText = (string)requestData["FLAboutText"];
            }

            if ((fields & UserProfileFields.ProfileUrl) != 0 && requestData.Contains("profileURL"))
            {
                userProfile.ProfileURL = (string)requestData["profileURL"];
            }

            if ((fields & UserProfileFields.Home) != 0 && requestData.Contains("home_region"))
            {
                try
                {
                    userProfile.HomeRegion = Convert.ToUInt64((string)requestData["home_region"]);
                }
                catch (ArgumentException)
                {
                    m_log.Error("[PROFILE]:Failed to set home region, Invalid Argument");
                }
                catch (FormatException)
                {
                    m_log.Error("[PROFILE]:Failed to set home region, Invalid Format");
                }
                catch (OverflowException)
                {
                    m_log.Error("[PROFILE]:Failed to set home region, Value was too large");
                }
            }
            if ((fields & UserProfileFields.Home) != 0 && requestData.Contains("home_region_id"))
            {
                UUID regionID;
                UUID.TryParse((string)requestData["home_region_id"], out regionID);
                userProfile.HomeRegionID = regionID;
            }
            else if ((fields & UserProfileFields.HomeRegionId) != 0 && requestData.Contains("home_region_id") && requestData.Contains("home_region"))
            {
                // The repair of the ID alone: written (and applied to this copy) only while the stored handle is the region's.
                UUID regionID;
                UUID.TryParse((string)requestData["home_region_id"], out regionID);
                ulong handle;
                if (UInt64.TryParse((string)requestData["home_region"], out handle) && userProfile.HomeRegion == handle)
                    userProfile.HomeRegionID = regionID;
                else
                    fields &= ~UserProfileFields.HomeRegionId;   // a home set since the region read its copy: not the region's to repair
            }
            if ((fields & UserProfileFields.Home) != 0 && requestData.Contains("home_pos_x"))
            {
                try
                {
                    userProfile.HomeLocationX = (float)Convert.ToDouble((string)requestData["home_pos_x"]);
                }
                catch (InvalidCastException)
                {
                    m_log.Error("[PROFILE]:Failed to set home postion x");
                }
            }
            if ((fields & UserProfileFields.Home) != 0 && requestData.Contains("home_pos_y"))
            {
                try
                {
                    userProfile.HomeLocationY = (float)Convert.ToDouble((string)requestData["home_pos_y"]);
                }
                catch (InvalidCastException)
                {
                    m_log.Error("[PROFILE]:Failed to set home postion y");
                }
            }
            if ((fields & UserProfileFields.Home) != 0 && requestData.Contains("home_pos_z"))
            {
                try
                {
                    userProfile.HomeLocationZ = (float)Convert.ToDouble((string)requestData["home_pos_z"]);
                }
                catch (InvalidCastException)
                {
                    m_log.Error("[PROFILE]:Failed to set home postion z");
                }
            }
            if ((fields & UserProfileFields.Home) != 0 && requestData.Contains("home_look_x"))
            {
                try
                {
                    userProfile.HomeLookAtX = (float)Convert.ToDouble((string)requestData["home_look_x"]);
                }
                catch (InvalidCastException)
                {
                    m_log.Error("[PROFILE]:Failed to set home lookat x");
                }
            }
            if ((fields & UserProfileFields.Home) != 0 && requestData.Contains("home_look_y"))
            {
                try
                {
                    userProfile.HomeLookAtY = (float)Convert.ToDouble((string)requestData["home_look_y"]);
                }
                catch (InvalidCastException)
                {
                    m_log.Error("[PROFILE]:Failed to set home lookat y");
                }
            }
            if ((fields & UserProfileFields.Home) != 0 && requestData.Contains("home_look_z"))
            {
                try
                {
                    userProfile.HomeLookAtZ = (float)Convert.ToDouble((string)requestData["home_look_z"]);
                }
                catch (InvalidCastException)
                {
                    m_log.Error("[PROFILE]:Failed to set home lookat z");
                }
            }
            if (all && requestData.Contains("user_flags"))
            {
                try
                {
                    userProfile.UserFlags = Convert.ToInt32((string)requestData["user_flags"]);
                }
                catch (InvalidCastException)
                {
                    m_log.Error("[PROFILE]:Failed to set user flags");
                }
            }
            if (all && requestData.Contains("god_level"))
            {
                try
                {
                    userProfile.GodLevel = Convert.ToInt32((string)requestData["god_level"]);
                }
                catch (InvalidCastException)
                {
                    m_log.Error("[PROFILE]:Failed to set god level");
                }
            }
            if (all && requestData.Contains("custom_type"))
            {
                try
                {
                    userProfile.CustomType = (string)requestData["custom_type"];
                }
                catch (InvalidCastException)
                {
                    m_log.Error("[PROFILE]:Failed to set custom type");
                }
            }
            if (!all)
            {
                // The partner is not a column of the row and is not changed by a profile update.
            }
            else if (requestData.Contains("partner"))
            {
                try
                {
                    userProfile.Partner = new UUID((string)requestData["partner"]);
                }
                catch (InvalidCastException)
                {
                    m_log.Error("[PROFILE]:Failed to set partner");
                }
            }
            else
            {
                userProfile.Partner = UUID.Zero;
            }

            // call plugin!
            bool ret = m_userDataBaseService.UpdateUserProfile(userProfile, fields);
            responseData["returnString"] = ret.ToString();
            response.Value = responseData;
            return response;
        }

        public XmlRpcResponse XmlRPCLogOffUserMethodUUID(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse()); 
            
            XmlRpcResponse response = new XmlRpcResponse();
            Hashtable requestData = (Hashtable)request.Params[0];

            if (requestData.Contains("avatar_uuid"))
            {
                try
                {
                    UUID userUUID = new UUID((string)requestData["avatar_uuid"]);
                    UUID RegionID = new UUID((string)requestData["region_uuid"]);
                    ulong regionhandle = (ulong)Convert.ToInt64((string)requestData["region_handle"]);
                    Vector3 position = new Vector3(
                        (float)Convert.ToDouble((string)requestData["region_pos_x"]),
                        (float)Convert.ToDouble((string)requestData["region_pos_y"]),
                        (float)Convert.ToDouble((string)requestData["region_pos_z"]));
                    Vector3 lookat = new Vector3(
                        (float)Convert.ToDouble((string)requestData["lookat_x"]),
                        (float)Convert.ToDouble((string)requestData["lookat_y"]),
                        (float)Convert.ToDouble((string)requestData["lookat_z"]));

                    // session_id is optional (a 10.1 region sends it, a 10.0.x region does not): the session that ends is that one, or the one the log-off reads. A session_id that is no id is no session
                    // either, and then nothing is ended: taking it for "none" would end whatever session the row has now, which is what naming a session is there to prevent.
                    UUID session = UUID.Zero;
                    if (requestData.Contains("session_id") && !UUID.TryParse(Convert.ToString(requestData["session_id"]), out session))
                    {
                        m_log.Warn("[LOGOUT]: logout_of_simulator named a session that is not an id: nothing was ended");
                        return response;
                    }

                    // the messaging servers are told the agent left unless the log-off found the session was not the agent's current one (a newer login has replaced it: the agent is online)
                    UserProfileManager.LogoffOutcome outcome = m_userDataBaseService.LogOffSession(userUUID, session, RegionID, regionhandle, position, lookat);
                    if (outcome != UserProfileManager.LogoffOutcome.NotCurrent)
                    {
                        handlerLogOffUser = OnLogOffUser;
                        if (handlerLogOffUser != null)
                            handlerLogOffUser(userUUID);
                    }
                }
                catch (FormatException)
                {
                    m_log.Warn("[LOGOUT]: Error in Logout XMLRPC Params");
                    return response;
                }
            }
            else
            {
                return Util.CreateUnknownUserErrorResponse();
            }

            return response;
        }

        #endregion


        public void HandleAgentLocation(UUID agentID, UUID regionID, ulong regionHandle)
        {
            HandleAgentLocation(agentID, regionID, regionHandle, UUID.Zero);
        }

        /// <summary>
        /// The messaging servers' <c>agent_location</c>: the agent is online in this region. Of the agent's row it writes the region, its handle and the online mark, in one conditional statement that matches the
        /// session (<see cref="UserProfileManager.UpdateAgentLocation"/>), never the whole row. The session is the one the region named (<paramref name="session"/>, which a 10.1 region sends), or, with none (a 10.0.x region,
        /// <see cref="UUID.Zero"/>), the one the row has now: a login that commits a newer session after that read, or a call for a session that has been replaced, writes nothing.
        /// </summary>
        public void HandleAgentLocation(UUID agentID, UUID regionID, ulong regionHandle, UUID session)
        {
            WriteLocation(agentID, session, regionID, regionHandle, true, "[LOCATION]");
        }

        /// <summary>The one conditional write of both paths; true when the session was the agent's current one. A statement that could not be run is logged and nothing more.</summary>
        private bool WriteLocation(UUID agentID, UUID session, UUID regionID, ulong regionHandle, bool markOnline, string tag)
        {
            if (session == UUID.Zero)
            {
                // the region named none: the session of the row as it is read now, forced past any cache
                UserProfileData userProfile = m_userDataBaseService.GetUserProfile(agentID, true);
                if (userProfile == null || userProfile.CurrentAgent == null)
                    return false;
                session = userProfile.CurrentAgent.SessionID;
            }

            try
            {
                if (m_userDataBaseService.UpdateAgentLocation(agentID, session, regionID, regionHandle, markOnline))
                    return true;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("{0}: the location of {1} could not be written: {2}", tag, agentID, e.GetType().Name);
                return false;
            }

            m_log.DebugFormat("{0}: the session the location of {1} names is not the agent's current one: nothing written", tag, agentID);
            return false;
        }

        public void HandleAgentLeaving(UUID agentID, UUID regionID, ulong regionHandle)
        {
            // force a refresh due to Commit below
            UserProfileData userProfile = m_userDataBaseService.GetUserProfile(agentID, true);
            if (userProfile != null)
            {
                if (userProfile.CurrentAgent.Region == regionID)
                {
                    UserAgentData userAgent = userProfile.CurrentAgent;
                    if (userAgent != null && userAgent.AgentOnline)
                    {
                        // one conditional statement for the session just read, never the whole row: a login that committed since the read is not overwritten, and then nobody is told the agent left
                        int logoutTime = Util.UnixTimeSinceEpoch();
                        AgentLogoffPlace place = new AgentLogoffPlace { Region = regionID, Handle = regionHandle };   // an agent_leaving carries no position: the stored one stays
                        bool ended;
                        try
                        {
                            ended = m_userDataBaseService.EndAgentSession(agentID, userAgent.SessionID, logoutTime, place);
                        }
                        catch (Exception e) when (!(e is OutOfMemoryException))
                        {
                            m_log.ErrorFormat("[LOGOUT]: the session of {0} could not be marked offline: {1}", agentID, e.GetType().Name);
                            return;
                        }
                        if (!ended)
                        {
                            m_log.DebugFormat("[LOGOUT]: agent_leaving: the session read for {0} is not the agent's current one: nothing written", agentID);
                            return;
                        }

                        userProfile.LastLogin = logoutTime;
                        m_userDataBaseService.UpdateUserProfile(userProfile, UserProfileFields.LastLogin);

                        handlerLogOffUser = OnLogOffUser;
                        if (handlerLogOffUser != null)
                            handlerLogOffUser(agentID);
                    }
                }
            }
        }

        public void HandleRegionStartup(UUID regionID)
        {
            m_userDataBaseService.LogoutUsers(regionID);
        }

        public void HandleRegionShutdown(UUID regionID)
        {
            m_userDataBaseService.LogoutUsers(regionID);
        }
    }
}
