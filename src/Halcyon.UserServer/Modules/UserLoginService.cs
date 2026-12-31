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
            m_log.Warn("[LOGIN]: The web login page (/login) and the web login key are deprecated in 10.1 and are removed in 11.0; no current viewer uses them. Until then the page is throttled like a viewer login, and the key is cleared by every password change. See the upgrade guide.");
            
            m_httpServer.AddXmlRPCHandler("login_to_simulator", XmlRpcLoginMethod);

            // New Style
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("login_to_simulator"), XmlRpcLoginMethod));
            // check_auth_session is the region's question "is this the current session of this avatar?" when an avatar arrives: it needs the grid key in the
            // Authorization header, checked before the body is read, and is only here, not in the body-dispatched table above, which cannot see a header before the body is read.
            string gridKey = m_config.GridSendKey;
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("check_auth_session"), XmlRPCCheckAuthSession)
            {
                Authorize = headers => Util.CheckHttpAuthorization(gridKey, headers),
            });

            // ADR 0048 points 5 and 6: a region says it holds an avatar whose viewer is late, and that a held session ended. Each is a new method, so a region of 10.0.x never calls it and a user server of 10.0.x
            // has no handler (a fault or a 404 is "no answer" to a region). The grid key is checked from the headers before the body is read, and the body is bounded.
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("agent_held"), XmlRPCAgentHeld)
            {
                Authorize = headers => Util.CheckHttpAuthorization(gridKey, headers),
                MaxRequestBytes = HeldAgentRules.RequestBytes,
            });
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("agent_session_ended"), XmlRPCAgentSessionEnded)
            {
                Authorize = headers => Util.CheckHttpAuthorization(gridKey, headers),
                MaxRequestBytes = HeldAgentRules.RequestBytes,
            });
        }

        /// <summary>The grid's login level and message of the day, in MySQL (<c>gridsettings</c>); null until <see cref="UseGridSettings"/>.</summary>
        private LoginSettings m_settings;

        /// <summary>
        /// Makes this login service read the grid's login level and message of the day from the <c>gridsettings</c> rows through a short cache, so every copy of the user server obeys the
        /// same ones. <paramref name="configuredLevel"/> and the message this service was built with are what there is while no row exists. Writes nothing.
        /// </summary>
        public void UseGridSettings(MySQLGridSettings store, int configuredLevel, TimeSpan cacheFor)
        {
            m_settings = new LoginSettings(store, configuredLevel, base.GetMessage(), cacheFor);
        }

        /// <summary>
        /// The seam a typed admin route will use: the one place the login level and the message of the day are written. Every writer goes through it: the console's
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

        // ---- the default region and login lists, shared by every copy (ADR 0037) ----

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
            UUID session = theUser.CurrentAgent.SessionID;
            LogOffUser(theUser, message);

            // The session the region was told about is the one marked offline, by one conditional statement: a login that has made a new session since the account was read keeps it. An account that was not marked online
            // has nothing to mark (and its logout time is the time it was last logged out).
            if (wasOnline)
            {
                try
                {
                    if (!m_userManager.EndAgentSession(theUser.ID, session, Util.UnixTimeSinceEpoch()))
                        m_log.DebugFormat("[LOGOFF]: the session of {0} was no longer the current one: nothing marked offline", theUser.ID);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    m_log.ErrorFormat("[LOGOFF]: the session of {0} could not be marked offline: {1}", theUser.ID, e.GetType().Name);
                }
            }
            return LogoffResult.Done;
        }

        public override void LogOffUser(UserProfileData theUser, string message)
        {
            // ADR 0048 point 6: every region listed for the session as well, not only the one the agent was last seen in. The listed regions are told first (in the background, so this call still does not wait for them):
            // the new login's viewer can reach a holder as soon as this returns, and a holder that has not dropped the old session's avatar yet refuses the circuit. The region the agent was last seen in can take two
            // time-outs when it is down, so it comes after. It is not told a third time: the drop skips it (a region the grid cannot find is not found by the drop either).
            if (theUser != null && theUser.CurrentAgent != null)
                DropHeldRegions(theUser, message, theUser.CurrentAgent.Handle);

            LogOffUserInItsRegion(theUser, message);
        }

        /// <summary>The two <c>logoff_user</c> sends to the region the agent was last seen in. False when that region could not be found (nothing was sent).</summary>
        private bool LogOffUserInItsRegion(UserProfileData theUser, string message)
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
                    return false;
                }
            }
            catch (Exception)
            {
                m_log.Error("[GRID]: Unable to look up region to log user off");
                return false;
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

            SendLogOffUser(SimInfo, SendParams);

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

            SendLogOffUser(SimInfo, SendParams);
            //base.LogOffUser(theUser);
            return true;
        }

        /// <summary>Sends one <c>logoff_user</c> to a region (a test replaces it). A failure is logged and goes no further: the region may be down, which is why the user is being logged off.</summary>
        protected virtual void SendLogOffUser(RegionProfileData region, List<object> sendParams)
        {
            try
            {
                string methodName = "logoff_user";
                XmlRpcRequest GridReq = new XmlRpcRequest(methodName, sendParams);
                XmlRpcResponse GridResp = GridReq.Send(Util.XmlRpcRequestURI(region.httpServerURI, methodName), 6000);

                if (GridResp.IsFault)
                {
                    m_log.ErrorFormat(
                        "[LOGIN]: XMLRPC request for {0} failed, fault code: {1}, reason: {2}, This is likely an old region revision.",
                        region.httpServerURI, GridResp.FaultCode, GridResp.FaultString);
                }
            }
            catch (Exception)
            {
                m_log.Error("[LOGIN]: Error telling region to logout user!");
            }
        }

        // ---- the list of held sessions (ADR 0048 points 5 and 6) ----

        /// <summary>The list of the regions that hold something of an agent's session its viewer is not attached to as a root; null when none is kept (a test, or a process that has not set it up).</summary>
        public IHeldAgentStore HeldAgents { get; set; }

        /// <summary>A held session ended and the agent is marked offline: the messaging servers are told, as for a logout.</summary>
        public event Action<UUID> OnHeldSessionEnded;

        private readonly object m_dropsLock = new object();
        private readonly List<System.Threading.Tasks.Task> m_drops = new List<System.Threading.Tasks.Task>();

        /// <summary>The members of a held-session call, or null with <paramref name="fault"/> set when they are not there or not what they must be.</summary>
        private static Hashtable HeldMembers(XmlRpcRequest request, out UUID agent, out UUID session, out ulong handle, out XmlRpcResponse fault)
        {
            agent = UUID.Zero;
            session = UUID.Zero;
            handle = 0;
            Hashtable data = request != null && request.Params != null && request.Params.Count > 0 ? request.Params[0] as Hashtable : null;
            if (data == null
                || !UUID.TryParse(data["agent_id"] as string, out agent) || agent == UUID.Zero
                || !UUID.TryParse(data["session_id"] as string, out session) || session == UUID.Zero
                || !ulong.TryParse(data["region_handle"] as string, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out handle))
            {
                fault = XmlRpcFault.Create(-32602, "invalid params");
                return null;
            }
            fault = null;
            return data;
        }

        /// <summary>What a held-session call found out about the session it was told of.</summary>
        private enum SessionState
        {
            /// <summary>The row was read and holds this session.</summary>
            Current,

            /// <summary>The row was read and holds another session, or the session is marked offline where that is not wanted, or there is no row: the session is over.</summary>
            Stale,

            /// <summary>The row could not be read. This says nothing about the session: it is a fault, never <c>stale</c>, which a region acts on by ending a live rider's hold.</summary>
            Unreadable,
        }

        /// <summary>
        /// Reads the agent's row as the database has it now (another copy of the user server may have made a new session) and says whether <paramref name="session"/> is its current one. <c>Stale</c> only when the row was read
        /// and is another session's (or there is no row at all); a read that failed is <c>Unreadable</c>. With <paramref name="mustBeOnline"/> a session the account is marked offline for is <c>Stale</c> too (a login marks the old
        /// session offline before it reads the list of held regions, so an <c>agent_held</c> that comes after it holds something nothing would ever drop).
        /// </summary>
        private SessionState CheckSession(UUID agent, UUID session, bool mustBeOnline, out UserAgentData row)
        {
            row = null;
            try
            {
                row = m_userManager.ReadAgentSession(agent);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[HELD]: the session of {0} could not be read: {1}", agent, e.GetType().Name);
                return SessionState.Unreadable;
            }

            if (row == null || row.SessionID != session || (mustBeOnline && !row.AgentOnline))
                return SessionState.Stale;
            return SessionState.Current;
        }

        /// <summary>The account as <see cref="DropHeldRegions"/> needs it: its id and name (as far as they are known without asking the database again) and the session row that was read.</summary>
        private UserProfileData ProfileOfSession(UUID agent, UserAgentData row)
        {
            UserProfileData known = null;
            try
            {
                known = m_userManager.GetUserProfile(agent, false);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.DebugFormat("[HELD]: the name of {0} is not known: {1}", agent, e.GetType().Name);
            }
            return new UserProfileData { ID = agent, FirstName = known?.FirstName ?? string.Empty, SurName = known?.SurName ?? string.Empty, CurrentAgent = row };
        }

        private static XmlRpcResponse HeldAnswer(string result)
        {
            return new XmlRpcResponse { Value = new Hashtable { ["result"] = result } };
        }

        /// <summary>
        /// <c>agent_held</c>: a region says it holds an avatar whose viewer is late. The grid key is checked before the body is read. Answers <c>ok</c> (the region is listed for the time it said it has left, plus 30 s)
        /// or <c>stale</c> (that session is not the agent's current one, or the account is marked offline: the region drops what it holds). When the agent's row cannot be read the answer is a fault, which the region reads as no
        /// answer and carries on: only a row that was read and is another session's says <c>stale</c>.
        /// </summary>
        public XmlRpcResponse XmlRPCAgentHeld(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            IHeldAgentStore held = HeldAgents;
            if (held == null)
                return XmlRpcFault.Create(-32601, "no list of held sessions is kept");

            Hashtable data = HeldMembers(request, out UUID agent, out UUID session, out ulong handle, out XmlRpcResponse fault);
            if (data == null)
                return fault;

            // a missing or unreadable time left is none; more than the hold can last is what it can last
            long leftMs = 0;
            long.TryParse(data["time_left_ms"] as string, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out leftMs);
            TimeSpan left = TimeSpan.FromMilliseconds(Math.Min(leftMs, (long)HeldAgentRules.MaxTimeLeft.TotalMilliseconds));

            switch (CheckSession(agent, session, true, out _))
            {
                case SessionState.Unreadable:
                    return XmlRpcFault.Create(-32500, "the session could not be read");
                case SessionState.Stale:
                    return HeldAnswer("stale");
            }

            try
            {
                held.Add(agent, session, handle, left + HeldAgentRules.ExtraLife);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[HELD]: the list of held sessions could not be written: {0}", e.GetType().Name);
                return XmlRpcFault.Create(-32500, "the list is not available");
            }
            return HeldAnswer("ok");
        }

        /// <summary>
        /// <c>agent_session_ended</c>: a region ended a held session. When it is the agent's current session, the agent is marked offline by one conditional statement (never a whole row written back, so a new login's
        /// session survives), then every other listed region is told <c>logoff_user</c> and the messaging servers are told; otherwise <c>stale</c> and nothing is done. A row or a statement that fails is a fault, never <c>stale</c>.
        /// </summary>
        public XmlRpcResponse XmlRPCAgentSessionEnded(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            if (HeldAgents == null)
                return XmlRpcFault.Create(-32601, "no list of held sessions is kept");

            Hashtable data = HeldMembers(request, out UUID agent, out UUID session, out ulong handle, out XmlRpcResponse fault);
            if (data == null)
                return fault;

            switch (CheckSession(agent, session, false, out UserAgentData row))
            {
                case SessionState.Unreadable:
                    return XmlRpcFault.Create(-32500, "the session could not be read");
                case SessionState.Stale:
                    return HeldAnswer("stale");
            }

            string message = data["message"] as string ?? string.Empty;
            if (message.Length > HeldAgentRules.MaxMessageCharacters)
            {
                int length = HeldAgentRules.MaxMessageCharacters;
                if (char.IsHighSurrogate(message[length - 1]))
                    length--;
                message = message.Substring(0, length);
            }

            // marked offline first, then the others told: the session is over whether or not every region answers. The one statement matches the session id: a login that made a new session since the row was read
            // is not touched, and then this session was not the current one after all, so nobody is told anything
            bool matched;
            try
            {
                matched = m_userManager.EndAgentSession(agent, session, Util.UnixTimeSinceEpoch());
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[HELD]: the session of {0} could not be marked offline: {1}", agent, e.GetType().Name);
                return XmlRpcFault.Create(-32500, "the session could not be ended");
            }
            if (!matched)
                return HeldAnswer("stale");

            DropHeldRegions(ProfileOfSession(agent, row), message, handle);
            try
            {
                OnHeldSessionEnded?.Invoke(agent);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[HELD]: telling the messaging servers about the end of a held session failed: {0}", e.GetType().Name);
            }
            m_log.InfoFormat("[HELD]: the held session of {0} ended in region {1}", agent, handle);
            return HeldAnswer("ok");
        }

        /// <summary>
        /// Tells every region listed for the account's current session, but the one with <paramref name="exceptHandle"/> (it is told already, or it is the caller), <c>logoff_user</c> with the session's secure session id,
        /// and takes the session's entries off the list. The list is read before this returns; the calls to the regions are made in the background and the task ends when they have.
        /// </summary>
        internal System.Threading.Tasks.Task DropHeldRegions(UserProfileData theUser, string message, ulong exceptHandle)
        {
            IHeldAgentStore held = HeldAgents;
            if (held == null || theUser == null || theUser.CurrentAgent == null)
                return System.Threading.Tasks.Task.CompletedTask;

            UUID agent = theUser.ID;
            UUID session = theUser.CurrentAgent.SessionID;
            string secure = theUser.CurrentAgent.SecureSessionID.ToString();
            string name = theUser.FirstName + " " + theUser.SurName;
            List<ulong> targets = new List<ulong>();
            try
            {
                foreach (HeldRegion region in held.List(agent))
                {
                    // an entry of another session is that session's: a newer login's list is not dropped by an older session's end
                    if (region.Session == session && region.Handle != exceptHandle && !targets.Contains(region.Handle))
                        targets.Add(region.Handle);
                }
                held.Remove(agent, session);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[HELD]: the list of held sessions of {0} could not be read: {1}", agent, e.GetType().Name);
                return System.Threading.Tasks.Task.CompletedTask;
            }
            if (targets.Count == 0)
                return System.Threading.Tasks.Task.CompletedTask;

            // off the caller's path: a region that is down costs its own time-out, and a drop is matched by the session's secure id, so one that comes late can only end that session
            System.Threading.Tasks.Task drop = System.Threading.Tasks.Task.Run(() =>
            {
                System.Threading.Tasks.Parallel.ForEach(targets, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 8 }, handle => DropInRegion(agent, secure, name, handle, message));
            });
            lock (m_dropsLock)
            {
                m_drops.RemoveAll(t => t.IsCompleted);
                m_drops.Add(drop);
            }
            return drop;
        }

        private void DropInRegion(UUID agent, string secure, string name, ulong handle, string message)
        {
            try
            {
                RegionProfileData region = m_regionProfileService.RequestSimProfileData(handle, m_config.GridServerURL, m_config.GridSendKey, m_config.GridRecvKey);
                if (region == null)
                {
                    m_log.InfoFormat("[HELD]: region {0} is not known to the grid: nothing to drop there", handle);
                    return;
                }

                Hashtable simParams = new Hashtable
                {
                    ["agent_id"] = agent.ToString(),
                    ["region_secret"] = secure,
                    ["region_secret2"] = region.regionSecret,
                    ["regionhandle"] = handle.ToString(),
                    ["message"] = message,
                };
                m_log.InfoFormat("[HELD]: telling region {0} ({1}) that the session of {2} is over", region.regionName, handle, name);
                SendLogOffUser(region, new List<object> { simParams });
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[HELD]: could not tell region {0} that a session is over: {1}", handle, e.GetType().Name);
            }
        }

        /// <summary>The drops to listed regions that are under way end (tests, and an orderly stop).</summary>
        internal System.Threading.Tasks.Task WhenHeldDropsAreDone()
        {
            System.Threading.Tasks.Task[] pending;
            lock (m_dropsLock)
                pending = m_drops.ToArray();
            return System.Threading.Tasks.Task.WhenAll(pending);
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

        /// <summary>
        /// The region with this id, asked of the grid server as the login asks for a home region (by id, with the user server's grid server address and keys): null when the grid server knows no such region. The grid server not answering is an
        /// exception, not an unknown region. For the admin API's home route (ADR 0052 point 5).
        /// </summary>
        public RegionProfileData FindRegion(UUID regionId)
        {
            return m_regionProfileService.RequestSimProfileData(regionId, m_config.GridServerURL, m_config.GridSendKey, m_config.GridRecvKey);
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
