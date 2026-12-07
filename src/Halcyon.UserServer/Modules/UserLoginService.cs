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
using System.Text.RegularExpressions;
using System.Net;
using log4net;
using XmlRpcCore;
using LibreMetaverse;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.AdminApi.Grid;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Communications.Capabilities;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;

namespace Halcyon.Grid.UserServer.Modules
{
    public delegate void UserLoggedInAtLocation(UUID agentID, UUID sessionID, UUID RegionID,
                                                ulong regionhandle, float positionX, float positionY, float positionZ,
                                                string firstname, string lastname);

    public class RegionLoginFailure
    {
        private const int FAIL_LIMIT = 10;
        private const int FAIL_EXPIRY = 5 * 60; // in seconds (5 minutes)

        private uint _lastFail;
        private int _failures;
        public int Count
        {
            get { return _failures; }
        }

        // Allocating one of these implies the first failure.
        public RegionLoginFailure()
        {
            _lastFail = 0;
            _failures = 0;
            AddFailure();
        }
        // Increment the failure count and update the timestamp.
        public void AddFailure()
        {
            _failures++;
            _lastFail = (uint)Environment.TickCount;
        }

        // Returns true if fail count exceeds threshold
        public bool IsFailed()
        {
            return (_failures >= FAIL_LIMIT);
        }
        // Returns true if more than N minutes has passed since the last failure.
        public bool IsExpired()
        {
            return (((uint)Environment.TickCount - _lastFail) > (FAIL_EXPIRY*1000));
        }
        // Returns true if the count is exceeded and not expired.
        public bool IsActive()
        {
            return IsFailed() && !IsExpired();
        }

    }

    /// <summary>
    /// Login service used in grid mode.
    /// </summary>     
    public class UserLoginService : LoginService
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public event UserLoggedInAtLocation OnUserLoggedInAtLocation;

        private UserLoggedInAtLocation handlerUserLoggedInAtLocation;

        public UserConfig m_config;
        private readonly IRegionProfileRouter m_regionProfileService;

        protected BaseHttpServer m_httpServer;

        private Dictionary<string, RegionLoginFailure> _LastRegionFailure = new Dictionary<string, RegionLoginFailure>();

        public UserLoginService(
            Halcyon.Framework.Communications.UserProfileManager userManager,
            LibraryRootFolder libraryRootFolder, string mapServerURI, string profileServerURI,
            UserConfig config, string welcomeMess, IRegionProfileRouter regionProfileService)
            : base(userManager, libraryRootFolder, welcomeMess, mapServerURI, profileServerURI)
        {
            m_config = config;
            m_defaultHomeX = m_config.DefaultX;
            m_defaultHomeY = m_config.DefaultY;
            m_regionProfileService = regionProfileService;
        }

        public void RegisterHandlers(BaseHttpServer httpServer)
        {
            m_currencySymbol = m_config.CurrencySymbol;

            m_httpServer = httpServer;

            m_httpServer.AddHTTPHandler("login", ProcessHTMLLogin); 
            
            m_httpServer.AddXmlRPCHandler("login_to_simulator", XmlRpcLoginMethod);

            // New Style
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("login_to_simulator"), XmlRpcLoginMethod));
            // check_auth_session is the region's question "is this the current session of this avatar?" when an avatar arrives (handoff brief 64 stage b, item 1): it needs the grid key in the
            // Authorization header, checked before the body is read, and is only here, not in the body-dispatched table above, which cannot see a header before the body is read.
            string gridKey = m_config.GridSendKey;
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("check_auth_session"), XmlRPCCheckAuthSession)
            {
                Authorize = headers => Util.CheckHttpAuthorization(gridKey, headers),
            });
        }

        /// <summary>The grid's login level and message of the day, in MySQL (<c>gridsettings</c>); null until <see cref="UseGridSettings"/>.</summary>
        private LoginSettings m_settings;

        /// <summary>
        /// Makes this login service read the grid's login level and message of the day from the <c>gridsettings</c> rows through a short cache, so every copy of the user server obeys the
        /// same ones (handoff brief 35 stage 4). <paramref name="configuredLevel"/> and the message this service was built with are what there is while no row exists. Writes nothing.
        /// </summary>
        public void UseGridSettings(MySQLGridSettings store, int configuredLevel, TimeSpan cacheFor)
        {
            m_settings = new LoginSettings(store, configuredLevel, base.GetMessage(), cacheFor);
        }

        /// <summary>
        /// The seam a typed admin route will use (brief 43): the one place the login level and the message of the day are written. Every writer goes through it: the console's
        /// <c>login level</c>, <c>login reset</c> and <c>login text</c> and the admin API's <c>PUT /v1/grid/login</c> (the XML-RPC method <c>set_login_params</c>, which a god-level avatar's password opened, was removed with it: ADR 0037, ADR 0036). An operator who edits the rows by hand
        /// is seen as well. Null before <see cref="UseGridSettings"/>.
        /// </summary>
        public LoginSettings Settings
        {
            get { return m_settings; }
        }

        protected override int MinLoginLevel
        {
            get { return m_settings != null ? m_settings.Level : base.MinLoginLevel; }
        }

        public override string GetMessage()
        {
            return m_settings != null ? m_settings.Message : base.GetMessage();
        }

        /// <summary>
        /// Sets the grid's login level, its message of the day or both (the ones that are not null). Returns null when they are stored (this copy obeys them at once, every other
        /// within the cache life), or why not, in words that quote nothing. The message is never logged.
        /// </summary>
        public string UpdateLoginSettings(int? level, string message)
        {
            if (m_settings == null)
                return "The login settings are not set up.";

            try
            {
                m_settings.Update(level, message);
            }
            catch (ArgumentOutOfRangeException)
            {
                return "A login level is a whole number from 0.";
            }
            catch (ArgumentException)
            {
                return "The message is not acceptable: at most " + LoginSettings.MaxMessageLength + " characters, with no control characters.";
            }
            catch (GridSettingsTableMissingException)
            {
                m_log.Error("[GRID]: The login settings were not stored: the gridsettings table does not exist. Run hc-database --upgrade --type core.");
                return "The grid's settings table does not exist; the database has not had core upgrade 13.";
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[GRID]: The login settings could not be stored ({0}).", e.GetType().Name);
                return "The login settings could not be stored.";
            }

            if (level != null)
                m_log.InfoFormat("[GRID]: Login level set to {0}", level.Value);
            if (message != null)
                m_log.Info("[GRID]: Login message set");
            return null;
        }

        // ---- the default region and login lists, shared by every copy (ADR 0037, brief 43 stage 2) ----

        private LocationList m_defaultRegions;
        private LocationList m_defaultLogins;

        /// <summary>
        /// Makes the default region list and the default login list the grid's shared ones (the rows <c>default_regions</c> and <c>default_logins</c> of <c>gridsettings</c>, read through a short cache), with the lists
        /// read from <c>defaultregions.txt</c> and <c>defaultlogins.txt</c> at start-up as what there is while no row exists. Writes nothing.
        /// </summary>
        public void UseSharedDefaultLocations(MySQLGridSettings store, TimeSpan cacheFor)
        {
            m_defaultRegions = new LocationList(store, GridSettingNames.DefaultRegions, base.DefaultRegionLocations, cacheFor);
            m_defaultLogins = new LocationList(store, GridSettingNames.DefaultLogins, base.DefaultLoginLocations, cacheFor);
        }

        protected override IReadOnlyList<string> DefaultRegionLocations
        {
            get { return m_defaultRegions != null ? m_defaultRegions.Current : base.DefaultRegionLocations; }
        }

        protected override IReadOnlyList<string> DefaultLoginLocations
        {
            get { return m_defaultLogins != null ? m_defaultLogins.Current : base.DefaultLoginLocations; }
        }

        /// <summary>The grid's list of default regions (a returning user's fallback), as every copy of the user server reads it.</summary>
        public LocationList DefaultRegions
        {
            get { return m_defaultRegions; }
        }

        /// <summary>The grid's list of default logins (a new account's first location), as every copy of the user server reads it.</summary>
        public LocationList DefaultLogins
        {
            get { return m_defaultLogins; }
        }

        /// <summary>
        /// The console's <c>default regions [file]</c> and <c>default logins [file]</c>: with no file, logs the list now in force; with a file of locations, **replaces the grid's shared list from it**, for every copy
        /// (the file is read here, on this machine, by whoever is at this console; the admin API takes the list in its body and no path). Returns why it was not changed, or null.
        /// </summary>
        public string SetDefaultLocationsFromFile(bool regions, string fileName)
        {
            LocationList list = regions ? m_defaultRegions : m_defaultLogins;
            string description = regions ? "Default region locations" : "Default login locations for new users";
            if (list == null)
                return "The shared default lists are not set up.";

            if (String.IsNullOrEmpty(fileName))
            {
                DumpRegionsList(new List<string>(list.Current), description);
                return null;
            }

            List<string> locations = LoadRegionsFromFile(fileName, description);
            if (locations.Count == 0)
                return "The file holds no locations, so the list was not changed.";
            foreach (string location in locations)
            {
                if (LocationList.Problem(location) != null)
                    return "A location in the file is not Region Name/x/y/z (or is too long), so the list was not changed.";
            }

            try
            {
                list.Set(locations);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[GRID]: The {0} could not be stored ({1}).", description, e.GetType().Name);
                return "The list could not be stored; the database has to have had core upgrade 13.";
            }

            m_log.InfoFormat("[GRID]: {0} replaced for every copy of the user server ({1} locations).", description, locations.Count);
            return null;
        }

        /// <summary>
        /// Logs an account off the grid (the console's <c>logoff-user</c> and the admin API's <c>POST /v1/users/{id}/logoff</c>): tells the region the account is in, through the grid, to log the agent off
        /// and marks the agent offline. An account that was not marked online is told anyway (the region may still hold it).
        /// </summary>
        public LogoffResult LogOffAccount(UserProfileData theUser, string message)
        {
            if (theUser == null)
                return LogoffResult.UserNotFound;
            if (theUser.CurrentAgent == null)
                return LogoffResult.NoAgentRecord;

            bool wasOnline = theUser.CurrentAgent.AgentOnline;
            LogOffUser(theUser, message);

            theUser.CurrentAgent.AgentOnline = false;
            if (wasOnline)
                theUser.CurrentAgent.LogoutTime = Util.UnixTimeSinceEpoch();
            CommitAgent(ref theUser);
            return LogoffResult.Done;
        }

        public override void LogOffUser(UserProfileData theUser, string message)
        {
            RegionProfileData SimInfo;
            try
            {
                SimInfo = m_regionProfileService.RequestSimProfileData(
                    theUser.CurrentAgent.Handle, m_config.GridServerURL,
                    m_config.GridSendKey, m_config.GridRecvKey);

                if (SimInfo == null)
                {
                    m_log.Error("[GRID]: Region user was in isn't currently logged in");
                    return;
                }
            }
            catch (Exception)
            {
                m_log.Error("[GRID]: Unable to look up region to log user off");
                return;
            }

            // Prepare notification
            Hashtable SimParams = new Hashtable();
            SimParams["agent_id"] = theUser.ID.ToString();
            SimParams["region_secret"] = theUser.CurrentAgent.SecureSessionID.ToString();
            SimParams["region_secret2"] = SimInfo.regionSecret;
            //m_log.Info(SimInfo.regionSecret);
            SimParams["regionhandle"] = theUser.CurrentAgent.Handle.ToString();
            SimParams["message"] = message;
            List<object> SendParams = new List<object>();
            SendParams.Add(SimParams);

            m_log.InfoFormat(
                "[ASSUMED CRASH]: Telling region {0} @ {1},{2} ({3}) that their agent is dead: {4}",
                SimInfo.regionName, SimInfo.regionLocX, SimInfo.regionLocY, SimInfo.httpServerURI,
                theUser.FirstName + " " + theUser.SurName);

            try
            {
                string methodName = "logoff_user";
                XmlRpcRequest GridReq = new XmlRpcRequest(methodName, SendParams);
                XmlRpcResponse GridResp = GridReq.Send(Util.XmlRpcRequestURI(SimInfo.httpServerURI, methodName), 6000);

                if (GridResp.IsFault)
                {
                    m_log.ErrorFormat(
                        "[LOGIN]: XMLRPC request for {0} failed, fault code: {1}, reason: {2}, This is likely an old region revision.",
                        SimInfo.httpServerURI, GridResp.FaultCode, GridResp.FaultString);
                }
            }
            catch (Exception)
            {
                m_log.Error("[LOGIN]: Error telling region to logout user!");
            }

            // Prepare notification
            SimParams = new Hashtable();
            SimParams["agent_id"] = theUser.ID.ToString();
            SimParams["region_secret"] = SimInfo.regionSecret;
            //m_log.Info(SimInfo.regionSecret);
            SimParams["regionhandle"] = theUser.CurrentAgent.Handle.ToString();
            SimParams["message"] = message;
            SendParams = new List<object>();
            SendParams.Add(SimParams);

            m_log.InfoFormat(
                "[ASSUMED CRASH]: Telling region {0} @ {1},{2} ({3}) that their agent is dead: {4}",
                SimInfo.regionName, SimInfo.regionLocX, SimInfo.regionLocY, SimInfo.httpServerURI,
                theUser.FirstName + " " + theUser.SurName);

            try
            {
                string methodName = "logoff_user";
                XmlRpcRequest GridReq = new XmlRpcRequest(methodName, SendParams);
                XmlRpcResponse GridResp = GridReq.Send(Util.XmlRpcRequestURI(SimInfo.httpServerURI, methodName), 6000);

                if (GridResp.IsFault)
                {
                    m_log.ErrorFormat(
                        "[LOGIN]: XMLRPC request for {0} failed, fault code: {1}, reason: {2}, This is likely an old region revision.",
                        SimInfo.httpServerURI, GridResp.FaultCode, GridResp.FaultString);
                }
            }
            catch (Exception)
            {
                m_log.Error("[LOGIN]: Error telling region to logout user!");
            }
            //base.LogOffUser(theUser);
        }

        protected override RegionInfo RequestClosestRegion(string region)
        {
            RegionProfileData profileData = m_regionProfileService.RequestSimProfileData(region,
                                                                                         m_config.GridServerURL, m_config.GridSendKey, m_config.GridRecvKey);

            if (profileData != null)
            {
                return profileData.ToRegionInfo();
            }
            else
            {
                return null;
            }
        }

        protected override RegionInfo GetRegionInfo(ulong homeRegionHandle)
        {
            RegionProfileData profileData = m_regionProfileService.RequestSimProfileData(homeRegionHandle,
                                                                                         m_config.GridServerURL, m_config.GridSendKey,
                                                                                         m_config.GridRecvKey);
            if (profileData != null)
            {
                return profileData.ToRegionInfo();
            }
            else
            {
                return null;
            }
        }

        protected override RegionInfo GetRegionInfo(UUID homeRegionId)
        {
            RegionProfileData profileData = m_regionProfileService.RequestSimProfileData(homeRegionId,
                                                                                         m_config.GridServerURL, m_config.GridSendKey,
                                                                                         m_config.GridRecvKey);
            if (profileData != null)
            {
                return profileData.ToRegionInfo();
            }
            else
            {
                return null;
            }
        }

        protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion)
        {
            return PrepareLoginToRegion(RegionProfileData.FromRegionInfo(regionInfo), user, response, clientVersion);
        }

        /// <summary>
        /// Prepare a login to the given region.  This involves both telling the region to expect a connection
        /// and appropriately customising the response to the user.
        /// </summary>
        /// <param name="regionInfo"></param>
        /// <param name="user"></param>
        /// <param name="response"></param>
        /// <returns>true if the region was successfully contacted, false otherwise</returns>
        private bool PrepareLoginToRegion(RegionProfileData regionInfo, UserProfileData user, LoginResponse response, string clientVersion)
        {
            string regionName = regionInfo.regionName;
            bool regionSuccess = false; // region communication result
            bool userSuccess = true;    // user login succeeded result, for now

            try
            {
                lock (_LastRegionFailure)
                {
                    if (_LastRegionFailure.ContainsKey(regionName))
                    {
                        // region failed previously
                        RegionLoginFailure failure = _LastRegionFailure[regionName];
                        if (failure.IsExpired())
                        {
                            // failure has expired, retry this region again
                            _LastRegionFailure.Remove(regionName);
//                            m_log.WarnFormat("[LOGIN]: Region '{0}' was previously down, retrying.", regionName);
                        }
                        else
                        {
                            if (failure.IsFailed())
                            {
//                                m_log.WarnFormat("[LOGIN]: Region '{0}' was recently down, skipping.", regionName);
                                return false;   // within 5 minutes, don't repeat attempt
                            }
//                            m_log.WarnFormat("[LOGIN]: Region '{0}' was recently down but under threshold, retrying.", regionName);
                        }
                    }
                }

                response.SimAddress = regionInfo.OutsideIpOrResolvedHostname;
                response.SimPort = regionInfo.serverPort;
                response.RegionX = regionInfo.regionLocX;
                response.RegionY = regionInfo.regionLocY;

                string capsPath = CapsUtil.GetRandomCapsObjectPath();

                // The viewer's address for the region: its public one when it registered one (ADR 0030), else http://host:port. The calls to the region below stay on httpServerURI.
                response.SeedCapability = CapsUtil.GetFullCapsSeedURL(regionInfo.ViewerHttpServerURI, capsPath);

                // Notify the target of an incoming user
                // The seed capability is not logged: it is a bearer secret.
                m_log.InfoFormat(
                    "[LOGIN]: Telling {0} @ {1},{2} to prepare for client connection",
                    regionInfo.regionName, response.RegionX, response.RegionY);

                // Update agent with target sim
                user.CurrentAgent.Region = regionInfo.UUID;
                user.CurrentAgent.Handle = regionInfo.regionHandle;

                // Prepare notification
                Hashtable loginParams = new Hashtable();
                loginParams["session_id"] = user.CurrentAgent.SessionID.ToString();
                loginParams["secure_session_id"] = user.CurrentAgent.SecureSessionID.ToString();
                loginParams["firstname"] = user.FirstName;
                loginParams["lastname"] = user.SurName;
                loginParams["agent_id"] = user.ID.ToString();
                loginParams["circuit_code"] = (Int32)Convert.ToUInt32(response.CircuitCode);
                loginParams["startpos_x"] = user.CurrentAgent.Position.X.ToString();
                loginParams["startpos_y"] = user.CurrentAgent.Position.Y.ToString();
                loginParams["startpos_z"] = user.CurrentAgent.Position.Z.ToString();
                loginParams["regionhandle"] = user.CurrentAgent.Handle.ToString();
                loginParams["caps_path"] = capsPath;
                loginParams["client_version"] = clientVersion;

                // Get appearance
                AvatarAppearance appearance = m_userManager.GetUserAppearance(user.ID);
                if (appearance != null)
                {
                    loginParams["appearance"] = appearance.ToHashTable();
                    m_log.DebugFormat("[LOGIN]: Found appearance version {0} for {1} {2}", appearance.Serial, user.FirstName, user.SurName);
                }
                else
                {
                    m_log.DebugFormat("[LOGIN]: Appearance not for {0} {1}. Creating default.", user.FirstName, user.SurName);
                    appearance = new AvatarAppearance(user.ID);
                }

                // Tell the client the COF version so it can use cached appearance if it matches.
                response.CofVersion = appearance.Serial.ToString();
                loginParams["cof_version"] = response.CofVersion;

                List<object> SendParams = new List<object>();
                SendParams.Add(loginParams);
                SendParams.Add(m_config.GridSendKey);

                // Send
                const string METHOD_NAME = "expect_user";
                XmlRpcRequest GridReq = new XmlRpcRequest(METHOD_NAME, SendParams);
                XmlRpcResponse GridResp = GridReq.SendWithGridKey(Util.XmlRpcRequestURI(regionInfo.httpServerURI, METHOD_NAME), 6000, m_config.GridSendKey);

                if (!GridResp.IsFault)
                {
                    // We've received a successful response from the region.
                    // From the perspective of communicating with the region, we were able to get a response.
                    // Do not mark the region down if it responds, even if it doesn't allow the user into the region.
                    regionSuccess = true;

                    if (GridResp.Value != null)
                    {
                        Hashtable resp = (Hashtable)GridResp.Value;
                        if (resp.ContainsKey("success"))
                        {
                            if ((string)resp["success"] == "FALSE")
                            {
                                // Tell the user their login failed.
                                userSuccess = false;
                            }
                        }
                        if (!userSuccess)
                        {
                            if (resp.ContainsKey("reason"))
                            {
                                response.ErrorMessage = resp["reason"].ToString();
                            }
                        }
                    }
                    
                    if (userSuccess)
                    {
                        handlerUserLoggedInAtLocation = OnUserLoggedInAtLocation;
                        if (handlerUserLoggedInAtLocation != null)
                        {
                            handlerUserLoggedInAtLocation(user.ID, user.CurrentAgent.SessionID,
                                                          user.CurrentAgent.Region,
                                                          user.CurrentAgent.Handle,
                                                          user.CurrentAgent.Position.X,
                                                          user.CurrentAgent.Position.Y,
                                                          user.CurrentAgent.Position.Z,
                                                          user.FirstName, user.SurName);
                        }
                    }
                    else
                    {
                        m_log.ErrorFormat("[LOGIN]: Region responded that it is not available to accept a login from {0} at this time.", user.Name);
                    }
                }
                else
                {
                    m_log.ErrorFormat("[LOGIN]: XmlRpc request to region failed with message {0}, code {1} ", GridResp.FaultString, GridResp.FaultCode);
                }
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[LOGIN]: Region not available for login, {0}", e);
            }

            lock (_LastRegionFailure)
            {
                if (_LastRegionFailure.ContainsKey(regionName))
                {
                    RegionLoginFailure failure = _LastRegionFailure[regionName];
                    if (regionSuccess)
                    {   // Success, so if we've been storing this as a failed region, remove that from the failed list.
                        m_log.WarnFormat("[LOGIN]: Region '{0}' recently down, is available again.", regionName);
                        _LastRegionFailure.Remove(regionName);
                    }
                    else
                    {
                        // Region not available, update cache with incremented count.
                        failure.AddFailure();
//                        m_log.WarnFormat("[LOGIN]: Region '{0}' is still down ({1}).", regionName, failure.Count);
                    }
                }
                else
                {
                    if (!regionSuccess)
                    {
                        // Region not available, cache that temporarily.
                        m_log.WarnFormat("[LOGIN]: Region '{0}' is down, marking.", regionName);
                        _LastRegionFailure[regionName] = new RegionLoginFailure();
                    }
                }
            }
            return regionSuccess && userSuccess;
        }
    }
}
