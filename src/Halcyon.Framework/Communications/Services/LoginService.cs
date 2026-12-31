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
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Net;
using log4net;
using XmlRpcCore;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using Halcyon.Security;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Data;

namespace Halcyon.Framework.Communications.Services
{
    public abstract class LoginService
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        protected string m_welcomeMessage = VersionInfo.DefaultWelcomeMessage;
        protected string m_MapServerURI = String.Empty;
        protected string m_ProfileServerURI = String.Empty;
        protected int m_minLoginLevel = 0;

        /// <summary>
        /// The minimum god level an account needs to log in now. This login service's own field; the user server's login service overrides it to read the grid's setting from
        /// MySQL, so that every copy of the user server obeys the same one.
        /// </summary>
        protected virtual int MinLoginLevel
        {
            get { return m_minLoginLevel; }
        }

        protected UserProfileManager m_userManager = null;

        /// <summary>How often <see cref="XmlRPCCheckAuthSession"/> flushes one avatar's cached profile on a mismatch.</summary>
        internal SessionFlushLimiter SessionFlushLimiter { get; set; } = new SessionFlushLimiter();

        /// <summary>
        /// Used during login to send the skeleton of the Library to the client.
        /// </summary>
        protected LibraryRootFolder m_libraryRootFolder;

        protected uint m_defaultHomeX;
        protected uint m_defaultHomeY;

        protected string m_currencySymbol = String.Empty;

        private const string BAD_VIEWERS_FILE = "badviewers.txt";
        private List<string> _badViewerStrings = new List<string>();

        // For new users' first-time logins
        /// <summary>The passwordHash of an account that cannot log in (checked by <see cref="PasswordVerifier"/>).</summary>
        protected const string NO_PASSWORD_MARKER = PasswordVerifier.NoPassMarker;

        private const string DEFAULT_LOGINS_FILE = "defaultlogins.txt";
        private List<string> _DefaultLoginsList = new List<string>();

        // For returning users' where the preferred region is down
        private const string DEFAULT_REGIONS_FILE = "defaultregions.txt";
        private List<string> _DefaultRegionsList = new List<string>();

        /// <summary>
        /// LoadStringListFromFile
        /// </summary>
        /// <param name="theList"></param>
        /// <param name="fn"></param>
        /// <param name="desc"></param>
        private void LoadStringListFromFile(List<string> theList, string fn, string desc)
        {
            if (File.Exists(fn))
            {
                using (System.IO.StreamReader file = new System.IO.StreamReader(fn))
                {
                    string line;
                    while ((line = file.ReadLine()) != null)
                    {
                        line = line.Trim();
                        if (!String.IsNullOrEmpty(line) && !line.StartsWith(";", StringComparison.Ordinal) && !line.StartsWith("//", StringComparison.Ordinal))
                        {
                            theList.Add(line);
                            m_log.InfoFormat("[LOGINSERVICE] Added {0} {1}", desc, line);
                        }
                    }
                }
            }

        }

        /// <summary>
        /// Constructor
        /// </summary>
        /// <param name="userManager"></param>
        /// <param name="libraryRootFolder"></param>
        /// <param name="welcomeMess"></param>
        public LoginService(UserProfileManager userManager, LibraryRootFolder libraryRootFolder,
                            string welcomeMess, string mapServerURI, string profileServerURI)
        {
            m_userManager = userManager;
            m_libraryRootFolder = libraryRootFolder;

            if (!String.IsNullOrEmpty(welcomeMess))
                m_welcomeMessage = welcomeMess;
            if (!String.IsNullOrEmpty(mapServerURI))
                m_MapServerURI = mapServerURI;
            if (!String.IsNullOrEmpty(profileServerURI))
                m_ProfileServerURI = profileServerURI;

            // For new users' first-time logins
            LoadDefaultLoginsFromFile(DEFAULT_LOGINS_FILE);
            // For returning users' where the preferred region is down
            LoadDefaultRegionsFromFile(DEFAULT_REGIONS_FILE);
            LoadStringListFromFile(_badViewerStrings, BAD_VIEWERS_FILE, "blacklisted viewer");
        }

        /// <summary>
        /// If the user is already logged in, try to notify the region that the user they've got is dead.
        /// </summary>
        /// <param name="theUser"></param>
        public virtual void LogOffUser(UserProfileData theUser, string message)
        {
        }

        /// <summary>
        /// A login finds the account marked online: the session it read is marked offline before the new one is made, by one conditional statement that matches that session and writes no other column. A login that
        /// has committed a newer session since the read, or a log-off that has ended this one, is not undone by a whole row written back, and then there is nothing to mark. A statement that could not be run
        /// is logged and the login goes on (it commits the new session next).
        /// </summary>
        internal void EndFormerSession(UserProfileData userProfile)
        {
            UserAgentData former = userProfile.CurrentAgent;
            try
            {
                if (!m_userManager.EndAgentSession(userProfile.ID, former.SessionID, Util.UnixTimeSinceEpoch()))
                    m_log.DebugFormat("[LOGIN END]: the former session of {0} was no longer the current one: nothing to mark offline", userProfile.ID);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[LOGIN END]: the former session of {0} could not be marked offline: {1}", userProfile.ID, e.GetType().Name);
            }
        }

        public void DumpRegionsList(List<string> theList, string desc)
        {
                m_log.Info(desc + ":");
                foreach (string location in theList)
                    m_log.Info("  " + location);
        }

        public List<string> LoadRegionsFromFile(string fileName, string desc)
        {
            List<string> newList = new List<string>();
            LoadStringListFromFile(newList, fileName, desc);
            if (newList.Count < 1)
                m_log.ErrorFormat("{0}: No locations found.", fileName);
            else
                m_log.InfoFormat("{0} updated with {1} locations.", desc, newList.Count);
            return newList;
        }
        /// <summary>Where a new account first logs in: the list read from the file at start-up here; the user server reads the grid's shared list (ADR 0037).</summary>
        protected virtual IReadOnlyList<string> DefaultLoginLocations
        {
            get { return _DefaultLoginsList; }
        }

        /// <summary>Where a returning user goes when the region they asked for is down: the list read from the file at start-up here; the user server reads the grid's shared list.</summary>
        protected virtual IReadOnlyList<string> DefaultRegionLocations
        {
            get { return _DefaultRegionsList; }
        }

        // For new users' first-time logins
        public void LoadDefaultLoginsFromFile(string fileName)
        {
            if (String.IsNullOrEmpty(fileName))
                DumpRegionsList(_DefaultLoginsList, "Default login locations for new users");
            else
                _DefaultLoginsList = LoadRegionsFromFile(fileName, "Default login locations for new users");
        }
        // For returning users' where the preferred region is down
        public void LoadDefaultRegionsFromFile(string fileName)
        {
            if (String.IsNullOrEmpty(fileName))
                DumpRegionsList(_DefaultRegionsList, "Default region locations");
            else
                _DefaultRegionsList = LoadRegionsFromFile(fileName, "Default region locations");
        }

        private const string BANS_FILE = "bans.txt";
        private List<string> bannedIPs = new List<string>();
        private DateTime bannedIPsLoadedAt = DateTime.MinValue;
        private void LoadBannedIPs()
        {
            if (File.Exists(BANS_FILE))
            {
                DateTime changedAt = File.GetLastWriteTime(BANS_FILE);
                lock (bannedIPs)    // don't reload it in parallel, block login if reloading
                {
                    if ( changedAt > bannedIPsLoadedAt)
                    {
                        bannedIPsLoadedAt = DateTime.Now;
                        bannedIPs.Clear();
                        bannedIPs.AddRange(AddressPrefixList.Read(File.ReadAllLines(BANS_FILE), BANS_FILE));
                    }
                }
            }
        }

        // Assumes IPstr is trimmed.
        private bool IsBannedIP(string IPstr)
        {
            LoadBannedIPs();    // refresh, if changed

            lock (bannedIPs)
            {
                return AddressPrefixList.Matches(bannedIPs, IPstr);
            }
        }


        private HashSet<string> _loginsProcessing = new HashSet<string>();

        /// <summary>
        /// Called when we receive the client's initial XMLRPC login_to_simulator request message
        /// </summary>
        /// <param name="request">The XMLRPC request</param>
        /// <returns>The response to send</returns>
        public virtual XmlRpcResponse XmlRpcLoginMethod(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            string loginUsername = null;

            // The login metrics (LoginMetrics): one attempt, one outcome from a fixed list, set where each answer is chosen. An
            // exception, or any path that does not name one, is an error.
            long metricsStart = LoginMetrics.Begin();
            string outcome = LoginMetrics.Error;

            try
            {
                LoginResponse logResponse = new LoginResponse();

                IPAddress IPaddr = remoteClient.Address;
                string IPstr = IPaddr.ToString();
                if (this.IsBannedIP(IPstr))
                {
                    m_log.WarnFormat("[LOGIN]: Denying login, IP {0} is BANNED.", IPstr);
                    outcome = LoginMetrics.IpBanned;
                    return logResponse.CreateIPBannedResponseLLSD();
                }

                XmlRpcResponse response = new XmlRpcResponse();
                Hashtable requestData = (Hashtable)request.Params[0];

                SniffLoginKey((Uri)request.Params[2], requestData);

                bool GoodXML = (requestData.Contains("first") && requestData.Contains("last") &&
                                (requestData.Contains("passwd") || requestData.Contains("web_login_key")));

                string firstname = null;
                string lastname = null;

                if (GoodXML)
                {
                    //make sure the user isn't already trying to log in

                    firstname = (string)requestData["first"];
                    lastname = (string)requestData["last"];

                    loginUsername = firstname + " " + lastname;

                    lock (_loginsProcessing)
                    {
                        if (_loginsProcessing.Contains(loginUsername))
                        {
                            outcome = LoginMetrics.AlreadyLoggedIn;
                            return logResponse.CreateAlreadyLoggedInResponse();
                        }
                        else
                        {
                            _loginsProcessing.Add(loginUsername);
                        }
                    }
                }

                string startLocationRequest = "last";

                UserProfileData userProfile;
                
                string clientChannel = "Unknown";
                string clientVersion = "Unknown";
                string clientPlatform = "Unknown";
                string clientPlatformVer = "Unknown";

                if (GoodXML)
                {
                    if (requestData.Contains("start"))
                    {
                        startLocationRequest = (string)requestData["start"];
                    }

                    m_log.InfoFormat(
                        "[LOGIN BEGIN]: XMLRPC Received login request message from user '{0}' '{1}'",
                        firstname, lastname);

                    if (requestData.Contains("channel"))
                    {
                        clientChannel = (string)requestData["channel"];
                    }
                    if (requestData.Contains("version"))
                    {
                        clientVersion = (string)requestData["version"];
                    }
                    if (requestData.Contains("platform"))
                    {
                        clientPlatform = (string)requestData["platform"];
                    }
                    if (requestData.Contains("platform_version"))
                    {
                        clientPlatformVer = (string)requestData["platform_version"];
                    }

                    if (this.IsViewerBlacklisted(clientVersion))
                    {
                        m_log.WarnFormat("[LOGIN]: Denying login, Client {0} is blacklisted", clientVersion);
                        outcome = LoginMetrics.ViewerBlocked;
                        return logResponse.CreateViewerNotAllowedResponse();
                    }

                    m_log.InfoFormat(
                        "[LOGIN]: XMLRPC Client is {0} {1} on {2} {3}, start location is {4}",
                            clientChannel, clientVersion, clientPlatform, clientPlatformVer, startLocationRequest);

                    // A slot while the login is counted and its password checked: past the bound a login is refused at once
                    // rather than holding this thread blocked on the hasher. Given back before any wait for a failure's delay.
                    // The slot is the address's too: the address the throttle counts, and no more than its share of the slots, so that a
                    // flood from one address makes only that address busy. The viewer is told the same thing either way.
                    LoginGate gate = Gate;
                    IDisposable slot = gate.TryEnter(IPaddr, out GateRefusal refusal);
                    if (slot == null)
                    {
                        if (refusal == GateRefusal.AddressShare)
                        {
                            if (gate.ShouldLogShareRefusal(out long skipped))
                                m_log.WarnFormat("[LOGIN]: Refusing a login from {0}: it already has {1} logins being checked, its share of the {2} the server checks at once ({3} more refused since the last of these lines).",
                                    IPstr, gate.PerAddress, gate.Capacity, skipped);
                            outcome = LoginMetrics.BusyAddress;
                        }
                        else
                        {
                            m_log.WarnFormat("[LOGIN]: Refusing a login from {0}: {1} logins are already being checked.", IPstr, gate.Capacity);
                            outcome = LoginMetrics.Busy;
                        }

                        return logResponse.CreateServerBusyResponse();
                    }

                    // Throttled before the password is looked at, so the answer says nothing about the account.
                    // The throttle counts by the account the name resolves to (the user table's idea of a name: accents and case do not
                    // matter), found once and used again by the authentication below. A name that resolves to none is counted by the key the
                    // user table's collation gives it (UnknownNameKey), so its spellings share a counter as an account's do.
                    LoginThrottle throttle = Throttle;
                    Lazy<UserProfileData> account = new Lazy<UserProfileData>(() => GetTheUser(firstname, lastname));
                    ThrottleDecision throttled;
                    bool authenticated;
                    PasswordOutcome passwordOutcome;
                    try
                    {
                        throttled = ThrottleAttempt(throttle, () => LoginSubject.For(account.Value?.ID.Guid, () => UnknownNameKey(firstname, lastname)), IPaddr);
                        if (!throttled.Allowed)
                        {
                            m_log.WarnFormat("[LOGIN]: Refusing a login from {0}: too many attempts for that name or from that address.", IPstr);
                            outcome = LoginMetrics.Throttled;
                            return logResponse.CreateTooManyAttemptsResponse(throttled.RetryAfter);
                        }

                        authenticated = TryAuthenticateXmlRpcLogin(request, firstname, lastname, account, out userProfile, out passwordOutcome);
                    }
                    catch (AccountLookupFailedException)
                    {
                        // The account could not be looked up: not a wrong name or password, so nothing is counted against the name or the address.
                        m_log.Warn("[LOGIN END]: XMLRPC The account of a login could not be looked up; the viewer is asked to try again.");
                        return logResponse.CreateAccountLookupUnavailableResponse();
                    }
                    finally
                    {
                        slot.Dispose();
                    }

                    if (!authenticated)
                    {
                        ThrottleFailed(throttle, throttled.Subject, IPaddr);
                        if (passwordOutcome == PasswordOutcome.LegacyDenied)
                        {
                            outcome = LoginMetrics.PasswordResetRequired;
                            return logResponse.CreatePasswordResetRequiredResponse();
                        }

                        outcome = LoginMetrics.BadCredentials;
                        return logResponse.CreateLoginFailedResponse();
                    }

                    ThrottleSucceeded(throttle, throttled.Subject, IPaddr);
                }
                else
                {
                    m_log.Info("[LOGIN END]: XMLRPC login_to_simulator login message did not contain all the required data");

                    outcome = LoginMetrics.BadRequest;
                    return logResponse.CreateGridErrorResponse();
                }

                if (userProfile.GodLevel < MinLoginLevel)
                {
                    outcome = LoginMetrics.Blocked;
                    return logResponse.CreateLoginBlockedResponse();
                }
                else
                {
                    // The order of the checks (ADR 0051 decision 13): the password and the login level (above), then the terms asked, then the second factor, and only after all of them is anything changed: the
                    // acceptance of the terms recorded, the former session ended, the agent made. A login that stops at the terms or at the second factor has changed nothing and ended no one's session.
                    XmlRpcResponse termsAnswer = CheckTheTerms(userProfile, requestData, logResponse, ref outcome, out bool recordTerms);
                    if (termsAnswer != null)
                        return termsAnswer;

                    XmlRpcResponse secondFactorAnswer = CheckTheSecondFactor(userProfile, requestData, IPaddr, logResponse, ref outcome, out bool rememberComputer);
                    if (secondFactorAnswer != null)
                        return secondFactorAnswer;

                    if (recordTerms)
                    {
                        XmlRpcResponse recordAnswer = RecordTheTerms(userProfile, logResponse, ref outcome);
                        if (recordAnswer != null)
                            return recordAnswer;
                    }

                    // If we already have a session...
                    if (userProfile.CurrentAgent != null && userProfile.CurrentAgent.AgentOnline)
                    {
                        // Force a refresh for this due to Commit below
                        UUID userID = userProfile.ID;
                        userProfile = m_userManager.GetUserProfile(userID,true);
                        // on an error, return the former error we returned before recovery was supported.
                        if (userProfile == null) 
                        {
                            outcome = LoginMetrics.AlreadyLoggedIn;
                            return logResponse.CreateAlreadyLoggedInResponse();
                        }

                        //TODO: The following statements can cause trouble:
                        //      If agentOnline could not turn from true back to false normally
                        //      because of some problem, for instance, the crashment of server or client,
                        //      the user cannot log in any longer.
                        EndFormerSession(userProfile);

                        // try to tell the region that their user is dead.
                        LogOffUser(userProfile, " XMLRPC You were logged off because you logged in from another location");

                        // Don't reject the login. We've already cleaned it up, above.
                        m_log.InfoFormat(
                            "[LOGIN END]: XMLRPC Reset user {0} {1} that we believe is already logged in",
                            firstname, lastname);
                        // return logResponse.CreateAlreadyLoggedInResponse();
                    }

                    // Otherwise...
                    // Create a new agent session

                    m_userManager.ResetAttachments(userProfile.ID);


                    CreateAgent(userProfile, request);

                    // We need to commit the agent right here, even though the userProfile info is not complete
                    // at this point. There is another commit further down.
                    // This is for the new sessionID to be stored so that the region can check it for session authentication. 
                    // CustomiseResponse->PrepareLoginToRegion
                    CommitAgent(ref userProfile);

                    try
                    {
                        UUID agentID = userProfile.ID;
                        InventoryData inventData = null;

                        try
                        {
                            inventData = GetInventorySkeleton(agentID);
                        }
                        catch (Exception e)
                        {
                            m_log.ErrorFormat(
                                "[LOGIN END]: Error retrieving inventory skeleton of agent {0} - {1}",
                                agentID, e);

                            outcome = LoginMetrics.InventoryFailed;
                            return logResponse.CreateLoginInventoryFailedResponse();
                        }

                        if (inventData != null)
                        {
                            ArrayList AgentInventoryArray = inventData.InventoryArray;

                            Hashtable InventoryRootHash = new Hashtable();
                            InventoryRootHash["folder_id"] = inventData.RootFolderID.ToString();
                            ArrayList InventoryRoot = new ArrayList();
                            InventoryRoot.Add(InventoryRootHash);
                            userProfile.RootInventoryFolderID = inventData.RootFolderID;

                            logResponse.InventoryRoot = InventoryRoot;
                            logResponse.InventorySkeleton = AgentInventoryArray;
                        }

                        // Inventory Library Section
                        Hashtable InventoryLibRootHash = new Hashtable();
                        InventoryLibRootHash["folder_id"] = "00000112-000f-0000-0000-000100bba000";
                        ArrayList InventoryLibRoot = new ArrayList();
                        InventoryLibRoot.Add(InventoryLibRootHash);

                        logResponse.InventoryLibRoot = InventoryLibRoot;
                        logResponse.InventoryLibraryOwner = GetLibraryOwner();
                        logResponse.InventoryLibrary = GetInventoryLibrary();

                        logResponse.CircuitCode = (int)Util.NewCircuitCode();
                        logResponse.Lastname = userProfile.SurName;
                        logResponse.Firstname = userProfile.FirstName;
                        logResponse.AgentID = agentID;
                        logResponse.SessionID = userProfile.CurrentAgent.SessionID;
                        logResponse.SecureSessionID = userProfile.CurrentAgent.SecureSessionID;
                        logResponse.Message = GetMessage();
                        logResponse.MapServerURI = m_MapServerURI;
                        logResponse.ProfileServerURI = m_ProfileServerURI;
                        logResponse.BuddList = ConvertFriendListItem(m_userManager.GetUserFriendList(agentID));
                        logResponse.StartLocation = startLocationRequest;
                        logResponse.CurrencySymbol = m_currencySymbol;

//                        m_log.WarnFormat("[LOGIN END]: >>> Login response for {0} SSID={1}", logResponse.AgentID, logResponse.SecureSessionID);

                        if (CustomiseResponse(logResponse, userProfile, startLocationRequest, clientVersion))
                        {
                            userProfile.LastLogin = userProfile.CurrentAgent.LoginTime;
                            CommitAgent(ref userProfile);
                            AddWebSignIn(logResponse, agentID, userProfile.CurrentAgent.SessionID);
                            // Remembered only now, when the whole login has succeeded: a login that failed after the code remembers no computer.
                            if (rememberComputer)
                                AddRememberedComputer(logResponse, agentID.Guid, requestData, clientChannel + " " + clientVersion);

                            // If we reach this point, then the login has successfully logged onto the grid
                            m_log.DebugFormat(
                                "[LOGIN END]: XMLRPC Authentication of user {0} {1} successful.  Sending response to client.",
                                firstname, lastname);

                            outcome = LoginMetrics.Success;
                            return logResponse.ToXmlRpcResponse();
                        }
                        else
                        {
                            m_log.ErrorFormat("[LOGIN END]: XMLRPC informing user {0} {1} that login failed due to an unavailable region", firstname, lastname);
                            outcome = LoginMetrics.RegionUnavailable;
                            return logResponse.CreateDeadRegionResponse();
                        }
                    }
                    catch (Exception e)
                    {
                        m_log.Error("[LOGIN END]: XMLRPC Login failed, " + e);
                        m_log.Error(e.StackTrace);
                    }
                }

                m_log.Info("[LOGIN END]: XMLRPC Login failed.  Sending back blank XMLRPC response");
                return response;
            }
            finally
            {
                if (loginUsername != null)
                {
                    lock (_loginsProcessing)
                    {
                        _loginsProcessing.Remove(loginUsername);
                    }
                }

                LoginMetrics.Record(outcome, metricsStart);
            }
        }

        /// <summary>
        /// The terms asked at login (<c>[Terms] require</c> holds <c>login</c>), or null for none: a login of an account that has not accepted the current version is answered <c>tos</c> unless the request says
        /// <c>agree_to_tos</c> is true, in which case the acceptance is recorded (<see cref="TermsRules.ViaLogin"/>) and the login goes on.
        /// </summary>
        /// <summary>The service that makes the sign-in token a login answer may carry (ADR 0051 decision 10); null leaves every answer as it was.</summary>
        public IWebSignInIssuer WebSignIn { get; set; }

        /// <summary>
        /// Asks the issuer for the answer's <c>openid_url</c> and <c>openid_token</c> once the login session is committed. Never throws: a service that fails, or has nothing to give, is a login without the two fields.
        /// </summary>
        public void AddWebSignIn(LoginResponse response, UUID account, UUID loginSession)
        {
            IWebSignInIssuer issuer = WebSignIn;
            if (issuer == null)
                return;
            try
            {
                WebSignIn signIn = issuer.Issue(account, loginSession);
                if (signIn == null || String.IsNullOrEmpty(signIn.Url) || String.IsNullOrEmpty(signIn.Token))
                    return;
                response.OpenIdUrl = signIn.Url;
                response.OpenIdToken = signIn.Token;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[LOGIN END]: The sign-in token for the pages could not be made ({0}); the login goes on without it.", e.GetType().Name);
            }
        }

        public AccountTerms Terms { get; set; }

        /// <summary>
        /// Asks the terms of an account whose password has passed and whose level lets it in. Null when the login goes on (the terms are not asked here, were accepted, or were accepted just now and recorded); otherwise the
        /// answer to send, with <paramref name="outcome"/> set: <c>tos</c> for an account that has not accepted and did not agree, a refusal for a store that cannot answer (never a login let through unasked).
        /// <paramref name="record"/> is true when the account agreed just now and the acceptance is still to be recorded (<see cref="RecordTheTerms"/>).
        /// </summary>
        private XmlRpcResponse CheckTheTerms(UserProfileData account, Hashtable requestData, LoginResponse logResponse, ref string outcome, out bool record)
        {
            record = false;
            AccountTerms terms = Terms;
            if (terms == null || !terms.AtLogin || terms.Version == null)
                return null;

            try
            {
                Guid user = account.ID.Guid;
                if (terms.HasAccepted(user))
                    return null;

                if (!AgreedToTerms(requestData))
                {
                    m_log.InfoFormat("[LOGIN END]: XMLRPC Account {0} has not accepted the current terms; asking.", user);
                    outcome = LoginMetrics.TermsRequired;
                    return logResponse.CreateTermsRequiredResponse(terms.LoginMessage());
                }

                // The client's word is the acceptance, as a ticked box is (ADR 0051 decision 8.6). It is recorded by RecordTheTerms, after the second factor and before the former session is ended: an acceptance that
                // came with a login that then stopped at the second factor is not recorded.
                record = true;
                return null;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The type only: a message may quote a statement.
                m_log.ErrorFormat("[LOGIN END]: XMLRPC The terms could not be checked or recorded ({0}); the login is refused.", e.GetType().Name);
                outcome = LoginMetrics.Error;
                return logResponse.CreateTermsUnavailableResponse();
            }
        }

        /// <summary>
        /// Records the acceptance <see cref="CheckTheTerms"/> found in the request, once the second factor has passed (ADR 0051 decision 13). Null when it is recorded; otherwise the refusal to send (the terms store did not
        /// answer: never a login let through unasked).
        /// </summary>
        private XmlRpcResponse RecordTheTerms(UserProfileData account, LoginResponse logResponse, ref string outcome)
        {
            try
            {
                Terms.Record(account.ID.Guid, TermsRules.ViaLogin);
                return null;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The type only: a message may quote a statement.
                m_log.ErrorFormat("[LOGIN END]: XMLRPC The terms could not be checked or recorded ({0}); the login is refused.", e.GetType().Name);
                outcome = LoginMetrics.Error;
                return logResponse.CreateTermsUnavailableResponse();
            }
        }

        /// <summary>The second factor, when the grid has it on (<c>[TwoFactor] enabled</c>); null leaves every login as it was, and every answer.</summary>
        public AccountTwoFactor TwoFactor { get; set; }

        /// <summary>A copy with the switch off watches for confirmed rows another copy made (M1 of the C5 review); null when <see cref="TwoFactor"/> is set.</summary>
        public TwoFactorSwitchWatch SwitchOffWatch { get; set; }

        /// <summary>
        /// The second factor of an account whose password has passed, whose level lets it in and whose terms are settled (ADR 0051 decision 13). Null when the login goes on: the grid has none, the account has none (a
        /// <c>token</c> or <c>mfa_hash</c> it sent is ignored, and no outcome is counted), a remembered computer's <c>mfa_hash</c> passed, or the <c>token</c> was a right code or recovery code
        /// (<paramref name="remember"/> then says whether to remember this computer: after a code, not after a recovery code and not after a remembered computer). Otherwise the answer to send, with
        /// <paramref name="outcome"/> set: the challenge for no code or a wrong one, <c>mfa_locked</c> for a refusal by the guess limits, <c>mfa_unavailable</c> for a key that cannot be opened or a store that cannot answer
        /// (never a login let through unasked). A viewer sends <c>token</c> and <c>mfa_hash</c> as empty strings when it was not asked: empty is absent.
        /// </summary>
        internal XmlRpcResponse CheckTheSecondFactor(UserProfileData account, Hashtable requestData, IPAddress address, LoginResponse logResponse, ref string outcome, out bool remember)
        {
            remember = false;
            AccountTwoFactor factor = TwoFactor;
            if (factor == null)
            {
                // This copy has the switch off. It never asks a code, so an account another copy has a second factor for must not get in with a password alone (M1 of the C5 review).
                if (SwitchOffRefuses(account.ID.Guid))
                {
                    outcome = LoginMetrics.Error;
                    return logResponse.CreateSecondFactorUnavailableResponse();
                }
                return null;
            }

            try
            {
                Guid user = account.ID.Guid;
                if (!factor.IsOn(user))
                    return null;

                string device = (requestData["mfa_hash"] as string)?.Trim();
                if (!String.IsNullOrEmpty(device))
                {
                    // A remembered computer's value, with the machine value it was bound to (L1 of the C5 review): a right pair passes; a value that does not fit is a wrong try, counted as a wrong code is.
                    CodeCheck computer = factor.VerifyComputer(user, device, requestData["mac"] as string, address);
                    if (computer.Outcome == CodeOutcome.Accepted)
                        return null;
                    if (computer.Outcome == CodeOutcome.AddressRefused)
                    {
                        m_log.WarnFormat("[LOGIN]: Refusing the second factor of account {0}: too many wrong tries.", user);
                        outcome = LoginMetrics.SecondFactorLocked;
                        return logResponse.CreateSecondFactorLockedResponse(computer.RetryAfter);
                    }
                    if (AccountTwoFactor.LooksLikeDeviceValue(device))
                        m_log.InfoFormat("[LOGIN END]: XMLRPC Account {0} sent a remembered computer value that does not fit (not one this account remembers, or for another machine); counted as a wrong code.", user);
                }

                string token = (requestData["token"] as string)?.Trim();
                if (String.IsNullOrEmpty(token))
                {
                    m_log.InfoFormat("[LOGIN END]: XMLRPC Account {0} has a second factor; asking for the code.", user);
                    outcome = LoginMetrics.SecondFactorRequired;
                    return logResponse.CreateSecondFactorRequiredResponse();
                }

                CodeCheck check = factor.Verify(user, token, address);
                switch (check.Outcome)
                {
                    case CodeOutcome.Accepted:
                        remember = true;
                        return null;
                    case CodeOutcome.AcceptedRecovery:
                        m_log.InfoFormat("[LOGIN END]: XMLRPC Account {0} logged in with a recovery code.", user);
                        return null;
                    case CodeOutcome.NotOn:
                        // Turned off between the two reads: nothing to ask.
                        return null;
                    case CodeOutcome.Wrong:
                        m_log.InfoFormat("[LOGIN END]: XMLRPC Account {0} sent a wrong second-factor code.", user);
                        outcome = LoginMetrics.SecondFactorFailed;
                        return logResponse.CreateSecondFactorRequiredResponse();
                    case CodeOutcome.Locked:
                    case CodeOutcome.AddressRefused:
                        m_log.WarnFormat("[LOGIN]: Refusing the second factor of account {0}: too many wrong codes.", user);
                        outcome = LoginMetrics.SecondFactorLocked;
                        return logResponse.CreateSecondFactorLockedResponse(check.RetryAfter);
                    default:
                        // Unreadable (the key that sealed the row is not one this server holds) or Unavailable: refused, and said as such.
                        m_log.ErrorFormat("[LOGIN END]: XMLRPC The second factor of account {0} could not be checked ({1}); the login is refused.", user, check.Outcome);
                        outcome = LoginMetrics.Error;
                        return logResponse.CreateSecondFactorUnavailableResponse();
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The type only: a message may quote a statement.
                m_log.ErrorFormat("[LOGIN END]: XMLRPC The second factor could not be checked ({0}); the login is refused.", e.GetType().Name);
                remember = false;
                outcome = LoginMetrics.Error;
                return logResponse.CreateSecondFactorUnavailableResponse();
            }
        }

        /// <summary>
        /// Remembers the computer of a login that passed with a right code, and puts its device value in the answer as <c>mfa_hash</c> (<paramref name="viewer"/> is the name to show the resident in the list of
        /// computers). The login has succeeded by now: this never throws, and a store that fails leaves the login without the value (the resident is asked again next time).
        /// </summary>
        public void AddRememberedComputer(LoginResponse response, Guid user, Hashtable requestData, string viewer)
        {
            AccountTwoFactor factor = TwoFactor;
            if (factor == null)
                return;

            try
            {
                response.MfaHash = factor.RememberComputer(user, requestData["mac"] as string, viewer);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[LOGIN END]: The computer could not be remembered ({0}); the login goes on without it.", e.GetType().Name);
            }
        }

        /// <summary>
        /// <c>agree_to_tos</c> as the request has it: a viewer sends a boolean, a lenient client may send a string (<c>true</c>, <c>1</c> or <c>yes</c>, in any case) or a number (non-zero); anything else, or no field, is
        /// false (forgiving input: the field is an agreement, and anything that does not clearly say yes is not one).
        /// </summary>
        internal static bool AgreedToTerms(Hashtable requestData)
        {
            switch (requestData["agree_to_tos"])
            {
                case bool flag:
                    return flag;
                case int number:
                    return number != 0;
                case long number:
                    return number != 0;
                case string text:
                    string word = text.Trim();
                    return String.Equals(word, "true", StringComparison.OrdinalIgnoreCase) || word == "1" || String.Equals(word, "yes", StringComparison.OrdinalIgnoreCase);
                default:
                    return false;
            }
        }

        private LoginThrottle m_throttle;
        private bool m_throttleSet;

        /// <summary>
        /// The longest one call to the throttle's counters is waited for: the login runs on its request thread, and a
        /// counter store that is reachable but not answering must not hold it for the client library's own timeout. Past it the
        /// call counts as failed and the login goes ahead unthrottled, as when the store is down.
        /// </summary>
        public TimeSpan ThrottleTimeout { get; set; } = TimeSpan.FromSeconds(2);
        private LoginGate m_gate;

        /// <summary>Bounds the logins being checked at once (<c>[Security] login_max_pending</c>): the process's (<see cref="LoginGate.Shared"/>) unless one was set here.</summary>
        public LoginGate Gate
        {
            get { return m_gate ?? LoginGate.Shared; }
            set { m_gate = value; }
        }

        /// <summary>
        /// The viewer login's throttle (<c>[Security] throttle_viewer_logins</c>): the process's (<see cref="LoginThrottle.Viewer"/>)
        /// unless one was set here; null for none.
        /// </summary>
        public LoginThrottle Throttle
        {
            get { return m_throttleSet ? m_throttle : LoginThrottle.Viewer; }
            set
            {
                m_throttle = value;
                m_throttleSet = true;
            }
        }

        /// <summary>
        /// The throttle of a website's password check (<see cref="LoginThrottle.PasswordCheck"/> of <see cref="Throttle"/>): the viewer login's counter store and limits under a purpose of its own, with the ceiling per account.
        /// Null when <see cref="Throttle"/> is, and the check is then off.
        /// </summary>
        public LoginThrottle PasswordCheckThrottle
        {
            get { return Throttle?.PasswordCheck; }
        }

        /// <summary>
        /// Counts a viewer login attempt. Fails open: viewer logins do not depend on the admin API's store (ADR 0019 point 5), so a
        /// store that cannot be reached lets the attempt through, with a warning that names no account.
        /// </summary>
        private ThrottleDecision ThrottleAttempt(LoginThrottle throttle, Func<LoginSubject> subject, IPAddress address)
        {
            return ThrottleAttempt(throttle, subject, address, null, out _);
        }

        /// <summary>
        /// As above; with <paramref name="failClosedFor"/> (the account page's password check) a counter that cannot be read refuses the attempt instead of letting it through, because a page reached with a stolen session
        /// is a place to guess a password, and a viewer login is not the same case. <paramref name="unreadable"/> says that is why it was refused. The line is said at most once a minute.
        /// </summary>
        private ThrottleDecision ThrottleAttempt(LoginThrottle throttle, Func<LoginSubject> subject, IPAddress address, string failClosedFor, out bool unreadable, LoginThrottle own = null)
        {
            unreadable = false;
            if (throttle == null)
                return ThrottleDecision.Allow;
            try
            {
                return BoundedWait.Run(own == null ? throttle.AttemptAsync(() => Task.FromResult(subject()), address) : AttemptBeside(throttle, own, subject, address), ThrottleTimeout);
            }
            catch (AccountLookupFailedException)
            {
                // The account the attempt is counted against could not be looked up: that is the caller's to answer, and nothing was counted.
                throw;
            }
            catch (Exception e)
            {
                if (failClosedFor == null)
                {
                    m_log.WarnFormat("[LOGIN]: The login throttle cannot count ({0}); the attempt goes ahead unthrottled.", e.GetType().Name);
                    return ThrottleDecision.Allow;
                }

                unreadable = true;
                long now = Environment.TickCount64;
                long last = System.Threading.Interlocked.Read(ref m_lastFailClosedLogMs);
                if (now - last >= 60000 || now < last)
                {
                    System.Threading.Interlocked.Exchange(ref m_lastFailClosedLogMs, now);
                    m_log.WarnFormat("[LOGIN]: The login throttle cannot count ({0}); every {1} is refused until it can.", e.GetType().Name, failClosedFor);
                }
                return new ThrottleDecision(false, TimeSpan.Zero);
            }
        }

        /// <summary>
        /// A website's password check counts a try: the viewer login's counters are only read (an address or a name and address over the viewer's limit refuses the try, as it would refuse a viewer login), never written, and the
        /// try is counted in the check's own (<paramref name="own"/>), which refuses over the same limits.
        /// </summary>
        private static async Task<ThrottleDecision> AttemptBeside(LoginThrottle viewer, LoginThrottle own, Func<LoginSubject> subject, IPAddress address)
        {
            ThrottleDecision read = await viewer.ReadAttemptAsync(() => Task.FromResult(subject()), address);
            if (!read.Allowed)
                return read;
            return await own.AttemptAsync(read.Subject, address);
        }

        private long m_lastFailClosedLogMs = Environment.TickCount64 - 120000;

        /// <summary>
        /// Counts a failed login, and holds the answer back as long as the throttle says (the name's failures from everywhere slow it; a correct password is never held). With <paramref name="holdBack"/> false the failure is
        /// counted all the same but the answer is not held: the sign-in on the grid pages needs that, because the slowing is by the name's account when the name is one and by its spelling when it is not, so a held answer
        /// would tell a visitor which spellings are accounts.
        /// </summary>
        private void ThrottleFailed(LoginThrottle throttle, LoginSubject subject, IPAddress address, bool holdBack = true)
        {
            if (throttle == null)
                return;
            try
            {
                TimeSpan slowing = BoundedWait.Run(throttle.FailedAsync(subject, address), ThrottleTimeout);
                if (holdBack && slowing > TimeSpan.Zero)
                    System.Threading.Thread.Sleep(slowing);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[LOGIN]: The login throttle cannot count a failure ({0}).", e.GetType().Name);
            }
        }

        private void ThrottleSucceeded(LoginThrottle throttle, LoginSubject subject, IPAddress address)
        {
            if (throttle == null)
                return;
            try
            {
                BoundedWait.Run(throttle.SucceededAsync(subject, address), ThrottleTimeout);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[LOGIN]: The login throttle cannot forget a name's attempts ({0}).", e.GetType().Name);
            }
        }

        private bool IsViewerBlacklisted(string clientVersion)
        {
            foreach (string badClient in _badViewerStrings)
            {
                if (clientVersion.Contains(badClient))
                {
                    return true;
                }
            }

            return false;
        }

        protected virtual bool TryAuthenticateXmlRpcLogin(
            XmlRpcRequest request, string firstname, string lastname, out UserProfileData userProfile, out PasswordOutcome outcome)
        {
            return TryAuthenticateXmlRpcLogin(request, firstname, lastname, new Lazy<UserProfileData>(() => GetTheUser(firstname, lastname)),
                out userProfile, out outcome);
        }

        /// <summary>As above, with the account looked up (or to be looked up, once) by the caller, who may already have needed it.</summary>
        protected bool TryAuthenticateXmlRpcLogin(
            XmlRpcRequest request, string firstname, string lastname, Lazy<UserProfileData> account, out UserProfileData userProfile, out PasswordOutcome outcome)
        {
            Hashtable requestData = (Hashtable)request.Params[0];

            bool GoodLogin = false;
            outcome = PasswordOutcome.Rejected;

            userProfile = account.Value;
            if (userProfile == null)
            {
                m_log.Info("[LOGIN END]: XMLRPC Could not find a profile for " + firstname + " " + lastname);
                SpendTheTimeOfACheck();
            }
            else
            {
                if (requestData.Contains("passwd"))
                {
                    string passwd = (string)requestData["passwd"];
                    GoodLogin = AuthenticateUser(userProfile, passwd, out outcome);
                }
                else
                {
                    SpendTheTimeOfACheck();   // a request with no password answers as slowly as one with a wrong one
                }
                if (!GoodLogin && (requestData.Contains("web_login_key")))
                {
                    try
                    {
                        UUID webloginkey = new UUID((string)requestData["web_login_key"]);
                        GoodLogin = AuthenticateUser(userProfile, webloginkey);
                    }
                    catch (AccountLookupFailedException)
                    {
                        throw;   // the key could not be read: that is no wrong key, and the login answers it
                    }
                    catch (Exception e)
                    {
                        // The type of the failure only: the key is a credential and a message may quote it.
                        m_log.InfoFormat(
                            "[LOGIN END]: XMLRPC  Bad web_login_key for user {0} {1}, exception {2}",
                            firstname, lastname, e.GetType().Name);
                    }
                }
            }

            return GoodLogin;
        }

        /// <summary>
        /// The address the page counts a visitor by: the one the HTTP server resolved for the request (<c>headers["remote_addr"]</c>, the client behind a trusted proxy), never a header the visitor
        /// sends. A request with none is counted under one address together, so that a missing address cannot be a way past the throttle.
        /// </summary>
        private static IPAddress PageClientAddress(Hashtable keysvals)
        {
            Hashtable headers = keysvals["headers"] as Hashtable;
            if (headers != null && headers["remote_addr"] is string text && IPEndPoint.TryParse(text, out IPEndPoint endpoint))
                return endpoint.Address;
            return IPAddress.None;
        }

        /// <summary>
        /// The web login page's password check (ADR 0051): the same gate and the same <see cref="Throttle"/> as the viewer's XML-RPC login, before any password is checked,
        /// counted by the account and the address. A try the throttle or the gate refuses is answered as a wrong password is, after the time of a check, so the answer says nothing about the account
        /// and a guess cannot be told right.
        /// </summary>
        private bool CheckWebLogin(string firstname, string lastname, string password, IPAddress address, out UserProfileData user)
        {
            Lazy<UserProfileData> account = new Lazy<UserProfileData>(() => GetTheUser(firstname, lastname));
            bool good = CheckPassword(account, firstname, lastname, password, address, "web login");
            user = account.IsValueCreated ? account.Value : null;
            return good;
        }

        /// <summary>
        /// The password asked again on the account page (ADR 0051 decision 11.3): the resident's password is checked as a login's is, through <see cref="Gate"/> and <see cref="Throttle"/>
        /// (the same counters, by the account and by <paramref name="address"/>), before any password is looked at, so the page is no new place to guess one. A try over a limit, or with the gate full, is refused whatever the
        /// password is, after the time of a check; true only for the right password within the limits. A right password forgets the failures, as a login does.
        /// </summary>
        public bool CheckAccountPassword(UserProfileData account, string password, IPAddress address)
        {
            if (account == null)
                throw new ArgumentNullException(nameof(account));
            return CheckPassword(new Lazy<UserProfileData>(() => account), account.FirstName, account.SurName, password, address ?? IPAddress.None, "password check", page: true);
        }

        /// <summary>
        /// The password of a sign-in on the grid pages (ADR 0051): checked as the viewer login's is, through <see cref="Gate"/> and <see cref="Throttle"/> (the same counters, by the account and by
        /// <paramref name="address"/>, so tries on the page and in the viewer add up), before any password is looked at. A try over a limit, a gate that is full, an unknown name and a wrong password are all <see cref="SignInPasswordResult.Refused"/>, after the time of a check;
        /// counters that cannot be read, and no throttle at all, refuse the try (a public form is a place to guess: the viewer's own login fails open, this does not); an account that could not be looked up is <see cref="SignInPasswordResult.LookupFailed"/>
        /// and counts nothing. A right password forgets the failures, as a login does. A wrong password is counted but its answer is <b>not held back</b> by the name's slowing (the viewer login's is), so every refusal takes the time of one check. <paramref name="account"/> is the account found, or null.
        /// </summary>
        public SignInPasswordResult CheckSignInPassword(string firstname, string lastname, string password, IPAddress address, out UserProfileData account, SignInCounters counters = SignInCounters.SharedWithViewer)
        {
            account = null;
            // A public password form with no throttle is unlimited by address and account, so with none (<c>[Security] throttle_viewer_logins = false</c>) every try is refused; the page is off then as well.
            LoginThrottle throttle = Throttle;
            if (throttle == null)
                return SignInPasswordResult.Refused;
            LoginThrottle own = counters == SignInCounters.OwnBesideViewer ? throttle.PasswordCheck : null;

            Lazy<UserProfileData> lookup = new Lazy<UserProfileData>(() => GetTheUser(firstname, lastname));
            try
            {
                bool good = CheckPassword(lookup, firstname, lastname, password ?? String.Empty, address ?? IPAddress.None, own == null ? "sign-in" : "website password check", failClosed: true, holdBack: false, own: own);
                account = lookup.IsValueCreated ? lookup.Value : null;
                return good && account != null ? SignInPasswordResult.Good : SignInPasswordResult.Refused;
            }
            catch (AccountLookupFailedException)
            {
                // Not a wrong name or password, so nothing was counted. The answer takes as long as any other refusal.
                m_log.Warn("[LOGIN END]: The account of a sign-in on the pages could not be looked up; the sign-in is refused.");
                SpendTheTimeOfACheck();
                return SignInPasswordResult.LookupFailed;
            }
        }

        /// <summary>
        /// The one function a sign-in on the grid pages and a website's password check (<c>POST /v1/users/credentials:check</c>, ADR 0052 point 4) both call, so that a fix to one is a fix to both. In this order: <see cref="CheckSignInPassword"/>
        /// (the gate, the viewer throttle with its counters by account and by address, the password), the account read again from storage through <paramref name="users"/> (the cache lives for minutes), <see cref="IsBlockedOrDeleted"/>,
        /// <see cref="LoginLevelAllows"/>, and <see cref="SecondFactorForSignIn"/>. Every reason to refuse is <see cref="SignInCheckOutcome.Refused"/> after the time of one password check, and a refusal that came before the account's row
        /// was read spends the read of a row (an account that is not there), so a refusal costs what the read of a right password's does. An account that could not be read is <see cref="SignInCheckOutcome.Unavailable"/>. It does not
        /// check a code, make a session or a token, count a login or write anything: what comes of the result is the caller's.
        /// </summary>
        /// <param name="users">The user layer the account is read from again; the page and the route pass the process's.</param>
        /// <param name="password">What the visitor typed. It is always a password: it is hashed into the form the viewer sends (<see cref="LoginSecret.Prefix"/> and its MD5) before it is compared, so the viewer's own hashed form typed into a form is a wrong password and a password that begins with <c>$1$</c> works.</param>
        /// <param name="counters">Whose counters the try counts in: the viewer login's, shared (the page), or the check's own beside them (<see cref="SignInCounters.OwnBesideViewer"/>, the route).</param>
        public SignInCheck CheckSignIn(UserProfileManager users, string firstname, string lastname, string password, IPAddress address, SignInCounters counters = SignInCounters.SharedWithViewer)
        {
            if (users == null)
                throw new ArgumentNullException(nameof(users));

            string secret = LoginSecret.Prefix + LoginSecret.Md5Hex(password ?? String.Empty);
            SignInPasswordResult result = CheckSignInPassword(firstname, lastname, secret, address, out UserProfileData account, counters);
            if (result != SignInPasswordResult.Good)
            {
                // The rows a right password makes the answer read (the account's, then the second factor's) cost a little time that a wrong one does not: one read of a row that is not there is spent here, so a timer
                // learns a little less. Only the account's row: it is the read every right password makes; the answer is the same whatever it finds.
                SpendTheReadOfARow(users);
                return new SignInCheck(result == SignInPasswordResult.LookupFailed ? SignInCheckOutcome.Unavailable : SignInCheckOutcome.Refused, account);
            }

            // The rest of what a viewer login refuses, after a right password. The account's row as the storage has it now.
            UserProfileData fresh;
            try
            {
                fresh = users.GetUserProfileFromStorage(account.ID);
            }
            catch (AccountLookupFailedException)
            {
                m_log.Warn("[LOGIN END]: The account of a sign-in could not be read after its password passed; the sign-in is refused.");
                return new SignInCheck(SignInCheckOutcome.Unavailable, account);
            }

            if (fresh == null || IsBlockedOrDeleted(fresh) || !LoginLevelAllows(fresh))
                return new SignInCheck(SignInCheckOutcome.Refused, fresh ?? account);

            switch (SecondFactorForSignIn(fresh))
            {
                case SignInSecondFactor.None:
                    return new SignInCheck(SignInCheckOutcome.Passed, fresh);
                case SignInSecondFactor.Required:
                    return new SignInCheck(SignInCheckOutcome.SecondFactorRequired, fresh);
                default:
                    return new SignInCheck(SignInCheckOutcome.Unavailable, fresh);
            }
        }

        /// <summary>Whether the account cannot log in: blocked by either of the website toolkit's markers, or soft-deleted. A sign-in is never let through for it.</summary>
        public static bool IsBlockedOrDeleted(UserProfileData account)
        {
            if (account == null)
                throw new ArgumentNullException(nameof(account));
            return PasswordVerifier.IsBlocked(account) || AccountRules.IsDeletedEmail(account.ID.Guid, account.Email);
        }

        /// <summary>The id of no account: a read for it finds nothing, and costs the storage the lookup a real one does.</summary>
        private static readonly UUID s_noAccount = new UUID("00000000-0000-0000-0000-000000000001");

        private static void SpendTheReadOfARow(UserProfileManager users)
        {
            try
            {
                users.GetUserProfileFromStorage(s_noAccount);
            }
            catch (AccountLookupFailedException)
            {
                // Nothing depends on it.
            }
        }

        /// <summary>Whether the grid's login level lets the account log in now (<see cref="MinLoginLevel"/>, the same rule the viewer login applies after the password).</summary>
        public bool LoginLevelAllows(UserProfileData account)
        {
            if (account == null)
                throw new ArgumentNullException(nameof(account));
            return account.GodLevel >= MinLoginLevel;
        }

        /// <summary>
        /// What a sign-in on the pages does about the second factor of an account whose password has passed: the same reading of the account's state as the viewer login's (<see cref="CheckTheSecondFactor"/>), including the copy
        /// with the switch off that refuses an account another copy gave a second factor. A state that cannot be read is <see cref="SignInSecondFactor.Unavailable"/>, never "none".
        /// </summary>
        public SignInSecondFactor SecondFactorForSignIn(UserProfileData account)
        {
            if (account == null)
                throw new ArgumentNullException(nameof(account));

            AccountTwoFactor factor = TwoFactor;
            if (factor == null)
                return SwitchOffRefuses(account.ID.Guid) ? SignInSecondFactor.Unavailable : SignInSecondFactor.None;

            try
            {
                return factor.IsOn(account.ID.Guid) ? SignInSecondFactor.Required : SignInSecondFactor.None;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[LOGIN END]: The second factor of account {0} could not be looked at for a sign-in on the pages ({1}); the sign-in is refused.", account.ID.Guid, e.GetType().Name);
                return SignInSecondFactor.Unavailable;
            }
        }

        private bool CheckPassword(Lazy<UserProfileData> account, string firstname, string lastname, string password, IPAddress address, string what, bool page = false, bool failClosed = false, bool holdBack = true, LoginThrottle own = null)
        {
            LoginGate gate = Gate;
            IDisposable slot = gate.TryEnter(address, out GateRefusal refusal);
            if (slot == null)
            {
                if (refusal == GateRefusal.AddressShare)
                {
                    if (gate.ShouldLogShareRefusal(out long skipped))
                        m_log.WarnFormat("[LOGIN]: Refusing a {4} from {0}: it already has {1} logins being checked, its share of the {2} the server checks at once ({3} more refused since the last of these lines).",
                            address, gate.PerAddress, gate.Capacity, skipped, what);
                }
                else
                {
                    m_log.WarnFormat("[LOGIN]: Refusing a {2} from {0}: {1} logins are already being checked.", address, gate.Capacity, what);
                }

                return false;
            }

            LoginThrottle throttle = Throttle;
            ThrottleDecision throttled;
            bool good;
            try
            {
                bool unreadable;
                throttled = ThrottleAttempt(throttle, () => LoginSubject.For(account.Value?.ID.Guid, () => UnknownNameKey(firstname, lastname)), address, page || failClosed ? what : null, out unreadable, own);
                if (!throttled.Allowed)
                {
                    if (!unreadable)
                        m_log.WarnFormat("[LOGIN]: Refusing a {1} from {0}: too many attempts for that name or from that address.", address, what);
                    SpendTheTimeOfACheck();
                    return false;
                }

                // The password check only: the account's wrong passwords through the check, from every address, in the hour. Over it the account is refused whatever the password is.
                if (own != null && CeilingReached(own, throttled.Subject, what))
                {
                    SpendTheTimeOfACheck();
                    return false;
                }

                // The account page only: the account's own page failures from every address. Counted by the account and nothing else, so no address can be rotated to get past it.
                if (page && throttle != null && PageCapReached(throttle, throttled.Subject, what))
                {
                    SpendTheTimeOfACheck();
                    return false;
                }

                UserProfileData user = account.Value;
                if (user != null)
                {
                    good = AuthenticateUser(user, password);
                }
                else
                {
                    SpendTheTimeOfACheck();
                    good = false;
                }
            }
            finally
            {
                slot.Dispose();
            }

            // A website's password check forgets and counts in its own counters; the viewer login's are never written by it, and a right password never lowers the ceiling.
            LoginThrottle counted = own ?? throttle;
            if (good)
            {
                ThrottleSucceeded(counted, throttled.Subject, address);
                if (page)
                    PageThrottle(throttle, () => throttle.PageSucceededAsync(throttled.Subject));
            }
            else
            {
                ThrottleFailed(counted, throttled.Subject, address, holdBack);
                if (page)
                    PageThrottle(throttle, () => throttle.PageFailedAsync(throttled.Subject));
                if (own != null)
                    PageThrottle(own, () => own.AccountFailedAsync(throttled.Subject));
            }
            return good;
        }

        /// <summary>Whether the account's page failures are at the cap. A counter that cannot be read counts as the cap (the page fails closed), with the one line of <see cref="ThrottleAttempt(LoginThrottle, Func{LoginSubject}, IPAddress, string, out bool)"/>.</summary>
        private bool PageCapReached(LoginThrottle throttle, LoginSubject subject, string what)
        {
            try
            {
                if (!BoundedWait.Run(throttle.PageFailuresAtCapAsync(subject), ThrottleTimeout))
                    return false;
                m_log.WarnFormat("[LOGIN]: Refusing a {0}: too many wrong passwords on the account page for that account.", what);
                return true;
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[LOGIN]: The login throttle cannot count ({0}); every {1} is refused until it can.", e.GetType().Name, what);
                return true;
            }
        }

        /// <summary>Whether the account's wrong passwords through the password check are at the ceiling. A counter that cannot be read counts as the ceiling (the check fails closed), with the one line of <see cref="ThrottleAttempt(LoginThrottle, Func{LoginSubject}, IPAddress, string, out bool, LoginThrottle)"/>.</summary>
        private bool CeilingReached(LoginThrottle own, LoginSubject subject, string what)
        {
            try
            {
                if (!BoundedWait.Run(own.AccountFailuresAtCeilingAsync(subject), ThrottleTimeout))
                    return false;
                m_log.WarnFormat("[LOGIN]: Refusing a {0}: too many wrong passwords for that account through the check.", what);
                return true;
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[LOGIN]: The login throttle cannot count ({0}); every {1} is refused until it can.", e.GetType().Name, what);
                return true;
            }
        }

        private void PageThrottle(LoginThrottle throttle, Func<Task> work)
        {
            try
            {
                BoundedWait.Run(work(), ThrottleTimeout);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[LOGIN]: The login throttle cannot count a wrong password ({0}).", e.GetType().Name);
            }
        }

        public Hashtable ProcessHTMLLogin(Hashtable keysvals)
        {
            // Matches all unspecified characters
            // Currently specified,; lowercase letters, upper case letters, numbers, underline
            //    period, space, parens, and dash.

            Regex wfcut = new Regex("[^a-zA-Z0-9_\\.\\$ \\(\\)\\-]");

            Hashtable returnactions = new Hashtable();
            int statuscode = 200;

            string firstname = String.Empty;
            string lastname = String.Empty;
            string location = String.Empty;
            string region = String.Empty;
            string grid = String.Empty;
            string channel = String.Empty;
            string version = String.Empty;
            string lang = String.Empty;
            string password = String.Empty;
            string errormessages = String.Empty;

            // the client requires the HTML form field be named 'username'
            // however, the data it sends when it loads the first time is 'firstname'
            // another one of those little nuances.

            if (keysvals.Contains("firstname"))
                firstname = wfcut.Replace((string)keysvals["firstname"], String.Empty, 99999);

            if (keysvals.Contains("username"))
                firstname = wfcut.Replace((string)keysvals["username"], String.Empty, 99999);

            if (keysvals.Contains("lastname"))
                lastname = wfcut.Replace((string)keysvals["lastname"], String.Empty, 99999);

            if (keysvals.Contains("location"))
                location = wfcut.Replace((string)keysvals["location"], String.Empty, 99999);

            if (keysvals.Contains("region"))
                region = wfcut.Replace((string)keysvals["region"], String.Empty, 99999);

            if (keysvals.Contains("grid"))
                grid = wfcut.Replace((string)keysvals["grid"], String.Empty, 99999);

            if (keysvals.Contains("channel"))
                channel = wfcut.Replace((string)keysvals["channel"], String.Empty, 99999);

            if (keysvals.Contains("version"))
                version = wfcut.Replace((string)keysvals["version"], String.Empty, 99999);

            if (keysvals.Contains("lang"))
                lang = wfcut.Replace((string)keysvals["lang"], String.Empty, 99999);

            if (keysvals.Contains("password"))
                password = wfcut.Replace((string)keysvals["password"], String.Empty, 99999);

            // load our login form.
            string loginform = GetLoginForm(firstname, lastname, location, region, grid, channel, version, lang, password, errormessages);

            if (keysvals.ContainsKey("show_login_form"))
            {
                UserProfileData user = null;
                bool goodweblogin = false;
                bool lookupFailed = false;
                try
                {
                    goodweblogin = CheckWebLogin(firstname, lastname, password, PageClientAddress(keysvals), out user);

                    // This page asks no code and its key is a login without the second half (the login refuses it for such an account), but it must not store one either, nor say "this password is right" (L3 of the C5
                    // review): a website toolkit that reads users.webLoginKey as proof of a login would take it for a password-only login. It answers as for a wrong password.
                    if (goodweblogin && user != null && SecondFactorIsOn(user))
                    {
                        goodweblogin = false;
                        m_log.Info("[WEB LOGIN]: A web login for an account with a second factor was refused: this page does not ask the code and stores no key for such an account.");
                    }
                }
                catch (AccountLookupFailedException)
                {
                    // Not "the name and password did not match": the account could not be looked up, and nothing was counted.
                    lookupFailed = true;
                    m_log.Warn("[WEB LOGIN]: The account of a login could not be looked up; the page asks to try again.");
                }

                if (lookupFailed)
                {
                    errormessages = "The grid could not check your account just now. Please try again in a moment.";

                    loginform = GetLoginForm(firstname, lastname, location, region, grid, channel, version, lang, password, errormessages);
                    returnactions["int_response_code"] = statuscode;
                    returnactions["str_response_string"] = loginform;
                }
                else if (goodweblogin)
                {
                    UUID webloginkey = UUID.Random();
                    StoreWebLoginKey(user.ID, webloginkey);
                    //statuscode = 301;

                    //                    string redirectURL = "about:blank?redirect-http-hack=" +
                    //                                         HttpUtility.UrlEncode("secondlife:///app/login?first_name=" + firstname + "&last_name=" +
                    //                                                               lastname +
                    //                                                               "&location=" + location + "&grid=Other&web_login_key=" + webloginkey.ToString());
                    //m_log.Info("[WEB]: R:" + redirectURL);
                    returnactions["int_response_code"] = statuscode;
                    //returnactions["str_redirect_location"] = redirectURL;
                    //returnactions["str_response_string"] = "<HTML><BODY>GoodLogin</BODY></HTML>";
                    returnactions["str_response_string"] = webloginkey.ToString();
                }
                else
                {
                    errormessages = "The Username and password supplied did not match our records. Check your caps lock and try again";

                    loginform = GetLoginForm(firstname, lastname, location, region, grid, channel, version, lang, password, errormessages);
                    returnactions["int_response_code"] = statuscode;
                    returnactions["str_response_string"] = loginform;
                }
            }
            else
            {
                returnactions["int_response_code"] = statuscode;
                returnactions["str_response_string"] = loginform;
            }
            return returnactions;
        }

        public string GetLoginForm(string firstname, string lastname, string location, string region,
                                   string grid, string channel, string version, string lang,
                                   string password, string errormessages)
        {
            // inject our values in the form at the markers

            string loginform = String.Empty;
            string file = Path.Combine(Util.configDir(), "http_loginform.html");
            if (!File.Exists(file))
            {
                loginform = GetDefaultLoginForm();
            }
            else
            {
                StreamReader sr = File.OpenText(file);
                loginform = sr.ReadToEnd();
                sr.Close();
            }

            loginform = loginform.Replace("[$firstname]", firstname);
            loginform = loginform.Replace("[$lastname]", lastname);
            loginform = loginform.Replace("[$location]", location);
            loginform = loginform.Replace("[$region]", region);
            loginform = loginform.Replace("[$grid]", grid);
            loginform = loginform.Replace("[$channel]", channel);
            loginform = loginform.Replace("[$version]", version);
            loginform = loginform.Replace("[$lang]", lang);
            loginform = loginform.Replace("[$password]", password);
            loginform = loginform.Replace("[$errors]", errormessages);

            return loginform;
        }

        public string GetDefaultLoginForm()
        {
            string responseString =
                "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Transitional//EN\" \"http://www.w3.org/TR/xhtml1/DTD/xhtml1-transitional.dtd\">";
            responseString += "<html xmlns=\"http://www.w3.org/1999/xhtml\">";
            responseString += "<head>";
            responseString += "<meta http-equiv=\"Content-Type\" content=\"text/html; charset=utf-8\" />";
            responseString += "<meta http-equiv=\"cache-control\" content=\"no-cache\">";
            responseString += "<meta http-equiv=\"Pragma\" content=\"no-cache\">";
            responseString += "<title>Halcyon Login</title>";
            responseString += "<body><br />";
            responseString += "<div id=\"login_box\">";

            responseString += "<form action=\"/go.cgi\" method=\"GET\" id=\"login-form\">";

            responseString += "<div id=\"message\">[$errors]</div>";
            responseString += "<fieldset id=\"firstname\">";
            responseString += "<legend>First Name:</legend>";
            responseString += "<input type=\"text\" id=\"firstname_input\" size=\"15\" maxlength=\"100\" name=\"username\" value=\"[$firstname]\" />";
            responseString += "</fieldset>";
            responseString += "<fieldset id=\"lastname\">";
            responseString += "<legend>Last Name:</legend>";
            responseString += "<input type=\"text\" size=\"15\" maxlength=\"100\" name=\"lastname\" value=\"[$lastname]\" />";
            responseString += "</fieldset>";
            responseString += "<fieldset id=\"password\">";
            responseString += "<legend>Password:</legend>";
            responseString += "<table cellspacing=\"0\" cellpadding=\"0\" border=\"0\">";
            responseString += "<tr>";
            responseString += "<td colspan=\"2\"><input type=\"password\" size=\"15\" maxlength=\"100\" name=\"password\" value=\"[$password]\" /></td>";
            responseString += "</tr>";
            responseString += "<tr>";
            responseString += "<td valign=\"middle\"><input type=\"checkbox\" name=\"remember_password\" id=\"remember_password\" [$remember_password] style=\"margin-left:0px;\"/></td>";
            responseString += "<td><label for=\"remember_password\">Remember password</label></td>";
            responseString += "</tr>";
            responseString += "</table>";
            responseString += "</fieldset>";
            responseString += "<input type=\"hidden\" name=\"show_login_form\" value=\"FALSE\" />";
            responseString += "<input type=\"hidden\" name=\"method\" value=\"login\" />";
            responseString += "<input type=\"hidden\" id=\"grid\" name=\"grid\" value=\"[$grid]\" />";
            responseString += "<input type=\"hidden\" id=\"region\" name=\"region\" value=\"[$region]\" />";
            responseString += "<input type=\"hidden\" id=\"location\" name=\"location\" value=\"[$location]\" />";
            responseString += "<input type=\"hidden\" id=\"channel\" name=\"channel\" value=\"[$channel]\" />";
            responseString += "<input type=\"hidden\" id=\"version\" name=\"version\" value=\"[$version]\" />";
            responseString += "<input type=\"hidden\" id=\"lang\" name=\"lang\" value=\"[$lang]\" />";
            responseString += "<div id=\"submitbtn\">";
            responseString += "<input class=\"input_over\" type=\"submit\" value=\"Connect\" />";
            responseString += "</div>";
            responseString += "<div id=\"connecting\" style=\"visibility:hidden\"> Connecting...</div>";

            responseString += "<div id=\"helplinks\"><!---";
            responseString += "<a href=\"#join now link\" target=\"_blank\"></a> | ";
            responseString += "<a href=\"#forgot password link\" target=\"_blank\"></a>";
            responseString += "---></div>";

            responseString += "<div id=\"channelinfo\"> [$channel] | [$version]=[$lang]</div>";
            responseString += "</form>";
            responseString += "<script language=\"JavaScript\">";
            responseString += "document.getElementById('firstname_input').focus();";
            responseString += "</script>";
            responseString += "</div>";
            responseString += "</div>";
            responseString += "</body>";
            responseString += "</html>";

            return responseString;
        }

        /// <summary>
        /// Saves a target agent to the database
        /// </summary>
        /// <param name="profile">The users profile</param>
        /// <returns>Successful?</returns>
        public bool CommitAgent(ref UserProfileData profile)
        {
            return m_userManager.CommitAgent(ref profile);
        }

        /// <summary>
        /// Checks a user against the password hash stored for them (ADR 0021): a stock viewer sends "$1$" and the MD5 of the password,
        /// a web form the password in plain text, and both are verified against Argon2id, or against the legacy hash for an account
        /// that has not logged in since the upgrade, which is then upgraded.
        /// </summary>
        /// <param name="profile">The users profile</param>
        /// <param name="password">The supplied password</param>
        /// <returns>Authenticated?</returns>
        public virtual bool AuthenticateUser(UserProfileData profile, string password)
        {
            return AuthenticateUser(profile, password, out _);
        }

        /// <summary>As <see cref="AuthenticateUser(UserProfileData, string)"/>, and says why a login failed so that the response can.</summary>
        public virtual bool AuthenticateUser(UserProfileData profile, string password, out PasswordOutcome outcome)
        {
            if (m_userManager != null)
                return m_userManager.AuthenticatePassword(profile, password, out outcome);

            // No user storage to upgrade into (a test double): the check alone.
            PasswordCheck check = PasswordVerifier.Default.Check(profile, password);
            outcome = check.Outcome;
            return check.Accepted;
        }

        /// <summary>A login for a name that does not exist takes as long as one that does.</summary>
        protected virtual void SpendTheTimeOfACheck()
        {
            if (m_userManager != null)
                m_userManager.AuthenticateUnknownAccount();
            else
                PasswordVerifier.Default.CheckUnknownAccount();
        }

        /// <summary>Stores the key the web login page made for an account. A seam for the tests; the user store's call and nothing else.</summary>
        protected virtual void StoreWebLoginKey(UUID account, UUID key)
        {
            m_userManager.StoreWebLoginKey(account, key);
        }

        /// <summary>
        /// True when this copy has the switch off and the account has a confirmed second factor (or its state cannot be read): the login is refused, never let in by the password alone. False when the switch is on (the
        /// check is <see cref="TwoFactor"/>'s), when there is no watch, and for an account with none. Says so in the log, naming the account's id and nothing else.
        /// </summary>
        private bool SwitchOffRefuses(Guid user)
        {
            TwoFactorSwitchWatch watch = SwitchOffWatch;
            if (TwoFactor != null || watch == null)
                return false;

            switch (watch.Check(user))
            {
                case SwitchOffVerdict.Clear:
                    return false;
                case SwitchOffVerdict.InUse:
                    m_log.ErrorFormat("[LOGIN END]: XMLRPC Account {0} has a second factor and this copy of the user server has [TwoFactor] enabled off; the login is refused (a password alone is not enough).", user);
                    return true;
                default:
                    m_log.ErrorFormat("[LOGIN END]: XMLRPC The second factor of account {0} could not be looked at on a copy with [TwoFactor] enabled off; the login is refused.", user);
                    return true;
            }
        }

        private bool SecondFactorIsOn(UserProfileData profile)
        {
            AccountTwoFactor factor = TwoFactor;
            if (factor == null)
                return SwitchOffRefuses(profile.ID.Guid);
            try
            {
                return factor.IsOn(profile.ID.Guid);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[LOGIN]: The second factor could not be looked at ({0}); a web login key is refused.", e.GetType().Name);
                return true;
            }
        }

        public virtual bool AuthenticateUser(UserProfileData profile, UUID webloginkey)
        {
            m_log.InfoFormat("[LOGIN]: Authenticating {0} {1} ({2})", profile.FirstName, profile.SurName, profile.ID);

            // An account the website blocked stays blocked whatever key it holds.
            if (PasswordVerifier.IsBlocked(profile))
                return false;

            // The key is a login without the password's second half: an account with a confirmed second factor is not let in by it (ADR 0051 decision 12). A store that cannot answer
            // refuses too, never "has none".
            if (SecondFactorIsOn(profile))
                return false;

            // The stored key, not the profile's: the profile is a cached copy, and a password change clears the key. The nil id is no key.
            UUID stored = m_userManager != null ? m_userManager.ReadWebLoginKey(profile.ID) : profile.WebLoginKey;
            if (stored == UUID.Zero)
                return false;

            return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(stored.GetBytes(), webloginkey.GetBytes());
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="profile"></param>
        /// <param name="request"></param>
        public void CreateAgent(UserProfileData profile, XmlRpcRequest request)
        {
            m_userManager.CreateAgent(profile, request);
        }

        public void CreateAgent(UserProfileData profile, OSD request)
        {
            m_userManager.CreateAgent(profile, request);
        }

        /// <summary>
        /// The key the throttle counts a name by when <see cref="GetTheUser"/> found no account for it: equal for exactly the spellings the user table reads as one name (<see cref="UserProfileManager.UnknownNameKey"/>:
        /// the database's weight string of the first and last name, or the in-process fold where it has none). Asked only for a name with no account. A service with no user manager folds in process.
        /// </summary>
        protected virtual string UnknownNameKey(string firstname, string lastname)
        {
            return m_userManager != null ? m_userManager.UnknownNameKey(firstname, lastname) : NameFold.Key(firstname, lastname);
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="firstname"></param>
        /// <param name="lastname"></param>
        /// <returns></returns>
        public virtual UserProfileData GetTheUser(string firstname, string lastname)
        {
            // Login service must always force a refresh here, since local/VM User server may have updated data on logout.
            // A lookup that could not be made throws AccountLookupFailedException: it is no unknown name, which is a wrong login.
            return m_userManager.ReadUserProfile(firstname, lastname, true);
        }

        /// <summary>
        ///
        /// </summary>
        /// <returns></returns>
        public virtual string GetMessage()
        {
            return m_welcomeMessage;
        }

        private static LoginResponse.BuddyList ConvertFriendListItem(List<FriendListItem> LFL)
        {
            LoginResponse.BuddyList buddylistreturn = new LoginResponse.BuddyList();
            foreach (FriendListItem fl in LFL)
            {
                LoginResponse.BuddyList.BuddyInfo buddyitem = new LoginResponse.BuddyList.BuddyInfo(fl.Friend);
                buddyitem.BuddyID = fl.Friend;
                buddyitem.BuddyRightsHave = (int)fl.FriendListOwnerPerms;
                buddyitem.BuddyRightsGiven = (int)fl.FriendPerms;
                buddylistreturn.AddNewBuddy(buddyitem);
            }
            return buddylistreturn;
        }

        /// <summary>
        /// Converts the inventory library skeleton into the form required by the rpc request.
        /// </summary>
        /// <returns></returns>
        protected virtual ArrayList GetInventoryLibrary()
        {
            Dictionary<UUID, InventoryFolderImpl> rootFolders
                = m_libraryRootFolder.RequestSelfAndDescendentFolders();
            ArrayList folderHashes = new ArrayList();

            foreach (InventoryFolderBase folder in rootFolders.Values)
            {
                Hashtable TempHash = new Hashtable();
                TempHash["name"] = folder.Name;
                TempHash["parent_id"] = folder.ParentID.ToString();
                TempHash["version"] = (Int32)folder.Version;
                TempHash["type_default"] = (Int32)folder.Type;
                TempHash["folder_id"] = folder.ID.ToString();
                folderHashes.Add(TempHash);
            }

            return folderHashes;
        }

        /// <summary>
        ///
        /// </summary>
        /// <returns></returns>
        protected virtual ArrayList GetLibraryOwner()
        {
            // Second Life's library owner (ADR inventory/0005): the viewers choose the library capability and their library cache by it.
            Hashtable TempHash = new Hashtable();
            TempHash["agent_id"] = LibraryRootFolder.OwnerId.ToString();
            ArrayList inventoryLibOwner = new ArrayList();
            inventoryLibOwner.Add(TempHash);
            return inventoryLibOwner;
        }

        public class InventoryData
        {
            public ArrayList InventoryArray = null;
            public UUID RootFolderID = UUID.Zero;

            public InventoryData(ArrayList invList, UUID rootID)
            {
                InventoryArray = invList;
                RootFolderID = rootID;
            }
        }

        protected void SniffLoginKey(Uri uri, Hashtable requestData)
        {
            string uri_str = uri.ToString();
            string[] parts = uri_str.Split(new char[] { '=' });
            if (parts.Length > 1)
            {
                string web_login_key = parts[1];
                requestData.Add("web_login_key", web_login_key);
                // The key is a credential that skips the password: never written to a log, right or wrong (L7 of the C5 review).
                m_log.Info("[LOGIN]: Login with a web_login_key in the URL");
            }
        }

        protected bool PrepareLoginToREURI(Regex reURI, LoginResponse response, UserProfileData theUser, string startLocationRequest, string StartLocationType, string desc, string clientVersion)
        {
            string region;
            RegionInfo regionInfo = null;
            Match uriMatch = reURI.Match(startLocationRequest);
            if (uriMatch == null)
            {
                m_log.InfoFormat("[LOGIN]: Got {0} {1}, but can't process it", desc, startLocationRequest);
                return false;
            }

            region = uriMatch.Groups["region"].ToString();
            regionInfo = RequestClosestRegion(region);
            if (regionInfo == null)
            {
                m_log.InfoFormat("[LOGIN]: Got {0} {1}, can't locate region {2}", desc, startLocationRequest, region);
                return false;
            }

            Vector3 newPos = new Vector3(float.Parse(uriMatch.Groups["x"].Value),
                                                        float.Parse(uriMatch.Groups["y"].Value), float.Parse(uriMatch.Groups["z"].Value));
            // m_log.WarnFormat("[LOGIN]: PrepareLoginToREURI for user {0} at {1} was {2}", theUser.ID, newPos, theUser.CurrentAgent.Position);

            theUser.CurrentAgent.Position = newPos;
            response.LookAt = "[r0,r1,r0]";
            // can be: last, home, safe, url
            response.StartLocation = StartLocationType;
            return PrepareLoginToRegion(regionInfo, theUser, response, clientVersion);
        }

        protected bool PrepareNextRegion(LoginResponse response, UserProfileData theUser, IEnumerable<string> theList, string startLocationRequest, string clientVersion)
        {
            Regex reURI = new Regex(@"^(?<region>[^&]+)/(?<x>\d+)/(?<y>\d+)/(?<z>\d+)$");
            if ((startLocationRequest != "home") && (startLocationRequest != "last"))
                startLocationRequest = "safe";

            foreach (string location in theList)
            {
                if (PrepareLoginToREURI(reURI, response, theUser, location, "safe", "default region", clientVersion))
                    return true;
            }
            return false;
        }

        // For new users' first-time logins
        protected bool PrepareNextDefaultLogin(LoginResponse response, UserProfileData theUser, string startLocationRequest, string clientVersion)
        {
            return PrepareNextRegion(response, theUser, DefaultLoginLocations, startLocationRequest, clientVersion);
        }

        // For returning users' where the preferred region is down
        protected bool PrepareNextDefaultRegion(LoginResponse response, UserProfileData theUser, string clientVersion)
        {
            return PrepareNextRegion(response, theUser, DefaultRegionLocations, "safe", clientVersion);
        }

        /// <summary>
        /// Customises the login response and fills in missing values.  This method also tells the login region to
        /// expect a client connection.
        /// </summary>
        /// <param name="response">The existing response</param>
        /// <param name="theUser">The user profile</param>
        /// <param name="startLocationRequest">The requested start location</param>
        /// <returns>true on success, false if the region was not successfully told to expect a user connection</returns>
        public bool CustomiseResponse(LoginResponse response, UserProfileData theUser, string startLocationRequest, string clientVersion)
        {
            // add active gestures to login-response
            AddActiveGestures(response, theUser);

            // HomeLocation
            RegionInfo homeInfo = null;

            // use the homeRegionID if it is stored already. If not, use the regionHandle as before
            UUID homeRegionId = theUser.HomeRegionID;
            ulong homeRegionHandle = theUser.HomeRegion;
            if (homeRegionId != UUID.Zero)
            {
                homeInfo = GetRegionInfo(homeRegionId);
            }
            else
            {
                homeInfo = GetRegionInfo(homeRegionHandle);
            }

            if (homeInfo != null)
            {
                response.Home =
                    string.Format(
                        "{{'region_handle':[r{0},r{1}], 'position':[r{2},r{3},r{4}], 'look_at':[r{5},r{6},r{7}]}}",
                        (homeInfo.RegionLocX * Constants.RegionSize),
                        (homeInfo.RegionLocY * Constants.RegionSize),
                        theUser.HomeLocation.X, theUser.HomeLocation.Y, theUser.HomeLocation.Z,
                        theUser.HomeLookAt.X, theUser.HomeLookAt.Y, theUser.HomeLookAt.Z);
            }
            else
            {
                m_log.InfoFormat("not found the region at {0} {1}", theUser.HomeRegionX, theUser.HomeRegionY);
                // Emergency mode: Home-region isn't available, so we can't request the region info.
                // Use the stored home regionHandle instead.
                // NOTE: If the home-region moves, this will be wrong until the users update their user-profile again
                ulong regionX = homeRegionHandle >> 32;
                ulong regionY = homeRegionHandle & 0xffffffff;
                response.Home =
                    string.Format(
                        "{{'region_handle':[r{0},r{1}], 'position':[r{2},r{3},r{4}], 'look_at':[r{5},r{6},r{7}]}}",
                        regionX, regionY,
                        theUser.HomeLocation.X, theUser.HomeLocation.Y, theUser.HomeLocation.Z,
                        theUser.HomeLookAt.X, theUser.HomeLookAt.Y, theUser.HomeLookAt.Z);

                m_log.InfoFormat("[LOGIN] Home region of user {0} {1} is not available; using computed region position {2} {3}",
                                 theUser.FirstName, theUser.SurName,
                                 regionX, regionY);
            }

            // StartLocation
            RegionInfo regionInfo = null;
            if (theUser.LastLogin == 0)
            {
                // New user first login
                if (PrepareNextDefaultLogin(response, theUser, startLocationRequest, clientVersion))
                    return true;
            }
            else
            {
                // Returning user login
                if (startLocationRequest == "home")
                {
                    regionInfo = homeInfo;
                    theUser.CurrentAgent.Position = theUser.HomeLocation;
                    response.LookAt = String.Format("[r{0},r{1},r{2}]", theUser.HomeLookAt.X.ToString(),
                                                    theUser.HomeLookAt.Y.ToString(), theUser.HomeLookAt.Z.ToString());
                }
                else if (startLocationRequest == "last")
                {
                    UUID lastRegion = theUser.CurrentAgent.Region;
                    regionInfo = GetRegionInfo(lastRegion);
                    response.LookAt = String.Format("[r{0},r{1},r{2}]", theUser.CurrentAgent.LookAt.X.ToString(),
                                                    theUser.CurrentAgent.LookAt.Y.ToString(), theUser.CurrentAgent.LookAt.Z.ToString());
                }
                else
                {
                    // Logging in to a specific URL... try to find the region
                    Regex reURI = new Regex(@"^uri:(?<region>[^&]+)&(?<x>\d+)&(?<y>\d+)&(?<z>\d+)$");
                    if (PrepareLoginToREURI(reURI, response, theUser, startLocationRequest, "url", "Custom Login URL", clientVersion))
                        return true;
                }

                // Logging in to home or last... try to find the region
                if ((regionInfo != null) && (PrepareLoginToRegion(regionInfo, theUser, response, clientVersion)))
                {
                    return true;
                }

                // StartLocation not available, send him to a nearby region instead
                // regionInfo = m_gridService.RequestClosestRegion(String.Empty);
                //m_log.InfoFormat("[LOGIN]: StartLocation not available sending to region {0}", regionInfo.regionName);

                // Normal login failed, try to find an alternative region, starting with Home.
                if (homeInfo != null)
                {
                    if ((regionInfo == null) || (regionInfo.RegionID != homeInfo.RegionID))
                    {
                        regionInfo = homeInfo;
                        theUser.CurrentAgent.Position = theUser.HomeLocation;
                        response.LookAt = String.Format("[r{0},r{1},r{2}]", theUser.HomeLookAt.X.ToString(),
                                                        theUser.HomeLookAt.Y.ToString(), theUser.HomeLookAt.Z.ToString());
                        m_log.InfoFormat("[LOGIN]: StartLocation not available, trying user's Home region {0}", regionInfo.RegionName);
                        if (PrepareLoginToRegion(regionInfo, theUser, response, clientVersion))
                            return true;
                    }
                }

                // No Home location available either, try to find a default region from the list
                if (PrepareNextDefaultRegion(response, theUser, clientVersion))
                    return true;
            }

            // No default regions available either.
            // Send him to global default region home location instead (e.g. 1000,1000)
            ulong defaultHandle = (((ulong)m_defaultHomeX * Constants.RegionSize) << 32) |
                                  ((ulong)m_defaultHomeY * Constants.RegionSize);

            if ((regionInfo != null) && (defaultHandle == regionInfo.RegionHandle))
            {
                m_log.ErrorFormat("[LOGIN]: Not trying the default region since this is the same as the selected region");
                return false;
            }

            m_log.Error("[LOGIN]: Sending user to default region " + defaultHandle + " instead");
            regionInfo = GetRegionInfo(defaultHandle);

            if (regionInfo == null)
            {
                m_log.ErrorFormat("[LOGIN]: No default region available. Aborting.");
                return false;
            }

            theUser.CurrentAgent.Position = new Vector3(128, 128, 0);
            response.StartLocation = "safe";

            return PrepareLoginToRegion(regionInfo, theUser, response, clientVersion);
        }

        protected abstract RegionInfo RequestClosestRegion(string region);
        protected abstract RegionInfo GetRegionInfo(ulong homeRegionHandle);
        protected abstract RegionInfo GetRegionInfo(UUID homeRegionId);
        protected abstract bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion);

        /// <summary>
        /// Add active gestures of the user to the login response.
        /// </summary>
        /// <param name="response">
        /// A <see cref="LoginResponse"/>
        /// </param>
        /// <param name="theUser">
        /// A <see cref="UserProfileData"/>
        /// </param>
        protected void AddActiveGestures(LoginResponse response, UserProfileData theUser)
        {
            InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
            IInventoryStorage inventory = inventorySelect.GetProvider();

            List<InventoryItemBase> gestures = null;
            try
            {
                gestures = inventory.GetActiveGestureItems(theUser.ID);
            }
            catch (Exception e)
            {
                m_log.Debug("[LOGIN]: Unable to retrieve active gestures from inventory server. Reason: " + e.Message);
            }
            //m_log.DebugFormat("[LOGIN]: AddActiveGestures, found {0}", gestures == null ? 0 : gestures.Count);
            ArrayList list = new ArrayList();
            if (gestures != null)
            {
                foreach (InventoryItemBase gesture in gestures)
                {
                    Hashtable item = new Hashtable();
                    item["item_id"] = gesture.ID.ToString();
                    item["asset_id"] = gesture.AssetID.ToString();
                    list.Add(item);
                }
            }
            response.ActiveGestures = list;
        }

        /// <summary>
        /// Get the initial login inventory skeleton (in other words, the folder structure) for the given user.
        /// </summary>
        /// <param name="userID"></param>
        /// <returns></returns>
        /// <exception cref='System.Exception'>This will be thrown if there is a problem with the inventory service</exception>
        protected InventoryData GetInventorySkeleton(UUID userID)
        {
            InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
            IInventoryStorage inventory = inventorySelect.GetProvider();

            // Before the skeleton is read for the response: add the system folders the account lacks (and, since the
            // account may have lost its root, repair it). Firestorm 6.6.16 and later cannot create them itself.
            InventoryAccountMaintenance.PrepareForLogin(inventory, userID);

            List<InventoryFolderBase> folders = inventory.GetInventorySkeleton(userID);

            if (folders == null || folders.Count == 0)
            {
                throw new Exception(
                    String.Format(
                        "A root inventory folder for user {0} could not be retrieved from the inventory service",
                        userID));
            }

            UUID rootID = UUID.Zero;
            ArrayList AgentInventoryArray = new ArrayList();
            Hashtable TempHash;
            foreach (InventoryFolderBase InvFolder in folders)
            {
                if (InvFolder.ParentID == UUID.Zero)
                {
                    rootID = InvFolder.ID;
                }
                TempHash = new Hashtable();
                TempHash["name"] = InvFolder.Name;
                TempHash["parent_id"] = InvFolder.ParentID.ToString();
                TempHash["version"] = (Int32)InvFolder.Version;
                TempHash["type_default"] = (Int32)InvFolder.Type;
                TempHash["folder_id"] = InvFolder.ID.ToString();
                AgentInventoryArray.Add(TempHash);
            }

            return new InventoryData(AgentInventoryArray, rootID);
        }

        public XmlRpcResponse XmlRPCCheckAuthSession(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            XmlRpcResponse response = new XmlRpcResponse();
            Hashtable requestData = (Hashtable)request.Params[0];

            string authed = "FALSE";
            if (requestData.Contains("avatar_uuid") && requestData.Contains("session_id"))
            {
                UUID guess_aid; // avatar ID
                UUID guess_sid; // session ID

                try
                {
                    UUID.TryParse((string)requestData["avatar_uuid"], out guess_aid);
                    if (guess_aid == UUID.Zero)
                    {
                        return Util.CreateUnknownUserErrorResponse();
                    }
                    UUID.TryParse((string)requestData["session_id"], out guess_sid);
                    if (guess_sid == UUID.Zero)
                    {
                        return Util.CreateUnknownUserErrorResponse();
                    }
                    if (m_userManager.VerifySession(guess_aid, guess_sid))
                    {
                        authed = "TRUE";
                        m_log.InfoFormat("[UserManager]: CheckAuthSession TRUE for user {0}", guess_aid);
                    }
                    else
                    {
                        // The session may have been made by another copy of the user server, so the cache is purged and the check made again: but once per avatar per few seconds, or a caller
                        // naming a real avatar with invented sessions makes a profile reload of every question.
                        if (!SessionFlushLimiter.TryFlush(guess_aid))
                        {
                            m_log.InfoFormat("[UserManager]: CheckAuthSession FALSE for user {0}", guess_aid);
                            return Util.CreateUnknownUserErrorResponse();
                        }

                        m_log.InfoFormat("[UserManager]: CheckAuthSession FALSE for user {0}, refreshing caches", guess_aid);
                        //purge the cache and retry
                        m_userManager.FlushCachedInfo(guess_aid);

                        if (m_userManager.VerifySession(guess_aid, guess_sid))
                        {
                            authed = "TRUE";
                            m_log.InfoFormat("[UserManager]: CheckAuthSession TRUE for user {0}", guess_aid);
                        }
                        else
                        {
                            m_log.InfoFormat("[UserManager]: CheckAuthSession FALSE");
                            return Util.CreateUnknownUserErrorResponse();
                        }
                    }
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[UserManager]: Unable to check auth session: {0}", e);
                    return Util.CreateUnknownUserErrorResponse();
                }
            }
            
            Hashtable responseData = new Hashtable();
            responseData["auth_session"] = authed;
            response.Value = responseData;
            return response;
        }

    }
}
