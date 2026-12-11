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
using log4net;
using XmlRpcCore;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>
    /// A temp class to handle login response.
    /// Should make use of UserProfileManager where possible.
    /// </summary>
    public class LoginResponse
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private Hashtable loginFlagsHash;
        private Hashtable globalTexturesHash;
        private Hashtable loginError;
        private Hashtable uiConfigHash;

        private ArrayList loginFlags;
        private ArrayList globalTextures;
        private ArrayList eventCategories;
        private ArrayList uiConfig;
        private ArrayList classifiedCategories;
        private ArrayList inventoryRoot;
        private ArrayList initialOutfit;
        private ArrayList agentInventory;
        private ArrayList inventoryLibraryOwner;
        private ArrayList inventoryLibRoot;
        private ArrayList inventoryLibrary;
        private ArrayList activeGestures;

        private UserInfo userProfile;

        private UUID agentID;
        private UUID sessionID;
        private UUID secureSessionID;

        // Login Flags
        private string dst;
        private string stipendSinceLogin;
        private string gendered;
        private string everLoggedIn;
        private string login;
        private uint simPort;
        private uint simHttpPort;
        private string simAddress;
        private string agentAccess;
        private Int32 circuitCode;
        private uint regionX;
        private uint regionY;
        private string cof_version;

        // Login
        private string firstname;
        private string lastname;

        // Global Textures
        private string sunTexture;
        private string cloudTexture;
        private string moonTexture;

        // Error Flags
        private string errorReason;
        private string errorMessage;

        // Response
        private XmlRpcResponse xmlRpcResponse;
        // private XmlRpcResponse defaultXmlRpcResponse;

        private string welcomeMessage;
        private string startLocation;
        private string allowFirstLife;
        private string home;
        private string seedCapability;
        private string lookAt;
        private string mapServerURI;
        private string profileServerURI;

        private BuddyList m_buddyList = null;

        public LoginResponse()
        {
            loginFlags = new ArrayList();
            globalTextures = new ArrayList();
            eventCategories = new ArrayList();
            uiConfig = new ArrayList();
            classifiedCategories = new ArrayList();

            loginError = new Hashtable();
            uiConfigHash = new Hashtable();

            // defaultXmlRpcResponse = new XmlRpcResponse();
            userProfile = new UserInfo();
            inventoryRoot = new ArrayList();
            initialOutfit = new ArrayList();
            agentInventory = new ArrayList();
            inventoryLibrary = new ArrayList();
            inventoryLibraryOwner = new ArrayList();
            activeGestures = new ArrayList();

            xmlRpcResponse = new XmlRpcResponse();
            // defaultXmlRpcResponse = new XmlRpcResponse();

            SetDefaultValues();
        }

        private void SetDefaultValues()
        {
            DST = TimeZone.CurrentTimeZone.IsDaylightSavingTime(DateTime.Now) ? "Y" : "N";
            StipendSinceLogin = "N";
            Gendered = "Y";
            EverLoggedIn = "Y";
            login = "false";
            firstname = "Test";
            lastname = "User";
            agentAccess = "A";
            startLocation = "last";
            allowFirstLife = "Y";

            SunTexture = "cce0f112-878f-4586-a2e2-a8f104bba271";
            CloudTexture = "dc4b9f0b-d008-45c6-96a4-01dd947ac621";
            MoonTexture = "ec4b9f0b-d008-45c6-96a4-01dd947ac621";

            ErrorMessage = "The requested region is not available and no alternative login region could be found. (Grid down?)";
            ErrorReason = "key";
            welcomeMessage = VersionInfo.DefaultWelcomeMessage;
            seedCapability = String.Empty;
            home = "{'region_handle':[r" + (1000*Constants.RegionSize).ToString() + ",r" + (1000*Constants.RegionSize).ToString() + "], 'position':[r" +
                   userProfile.homepos.X.ToString() + ",r" + userProfile.homepos.Y.ToString() + ",r" +
                   userProfile.homepos.Z.ToString() + "], 'look_at':[r" + userProfile.homelookat.X.ToString() + ",r" +
                   userProfile.homelookat.Y.ToString() + ",r" + userProfile.homelookat.Z.ToString() + "]}";
            lookAt = "[r0.99949799999999999756,r0.03166859999999999814,r0]";
            RegionX = (uint) 255232;
            RegionY = (uint) 254976;
            CofVersion = AvatarAppearance.VERSION_INITIAL.ToString();

            // Classifieds;
            AddClassifiedCategory((Int32) 1, "Shopping");
            AddClassifiedCategory((Int32) 2, "Land Rental");
            AddClassifiedCategory((Int32) 3, "Property Rental");
            AddClassifiedCategory((Int32) 4, "Special Attraction");
            AddClassifiedCategory((Int32) 5, "New Products");
            AddClassifiedCategory((Int32) 6, "Employment");
            AddClassifiedCategory((Int32) 7, "Wanted");
            AddClassifiedCategory((Int32) 8, "Service");
            AddClassifiedCategory((Int32) 9, "Personal");

            SessionID = UUID.Random();
            SecureSessionID = UUID.Random();
            AgentID = UUID.Random();

            Hashtable InitialOutfitHash = new Hashtable();
            InitialOutfitHash["folder_name"] = "Nightclub Female";
            InitialOutfitHash["gender"] = "female";
            initialOutfit.Add(InitialOutfitHash);
        }

        #region Login Failure Methods

        public XmlRpcResponse GenerateFailureResponse(string reason, string message, string login)
        {
            // Overwrite any default values;
            xmlRpcResponse = new XmlRpcResponse();

            // Ensure Login Failed message/reason;
            ErrorMessage = message;
            ErrorReason = reason;

            loginError["reason"] = ErrorReason;
            loginError["message"] = ErrorMessage;
            loginError["login"] = login;
            loginError.Remove("message_id");
            xmlRpcResponse.Value = loginError;
            return (xmlRpcResponse);
        }

        /// <summary>
        /// The password was right but the account has not accepted the terms (ADR 0051 decisions 8.5 and 13): the viewer's terms dialog opens with <paramref name="message"/> and, on Agree, logs in again with
        /// <c>agree_to_tos</c> true. The message is the terms page's address (<see cref="AccountTerms.LoginMessage"/>).
        /// </summary>
        public XmlRpcResponse CreateTermsRequiredResponse(string message)
        {
            return GenerateFailureResponse("tos", message, "false");
        }

        /// <summary>The terms could not be checked or recorded (the database did not answer): the login is refused, never let through unasked.</summary>
        public XmlRpcResponse CreateTermsUnavailableResponse()
        {
            return GenerateFailureResponse("key", "The grid could not check the terms of use just now. Please try again in a moment.", "false");
        }

        /// <summary>
        /// The password was right and the account has a second factor, and no right code or remembered computer came with it (ADR 0051 decisions 12 and 13): the viewer opens its second-factor dialog (<c>message_id</c>
        /// <c>LoginFailedAuthenticationMFARequired</c>) and logs in again with the code in <c>token</c>. The plain <c>message</c> is for a viewer that does not know the id.
        /// </summary>
        public XmlRpcResponse CreateSecondFactorRequiredResponse()
        {
            XmlRpcResponse response = GenerateFailureResponse("mfa_challenge", "Enter the code from your authenticator app, or one of your recovery codes.", "false");
            loginError["message_id"] = "LoginFailedAuthenticationMFARequired";
            return response;
        }

        /// <summary>Too many wrong codes for this account or from this address: the second factor is refused for <paramref name="retryAfter"/> (a remembered computer still logs in).</summary>
        public XmlRpcResponse CreateSecondFactorLockedResponse(TimeSpan retryAfter)
        {
            int minutes = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalMinutes));
            return GenerateFailureResponse("mfa_locked", "Too many wrong codes. Please wait " + minutes + (minutes == 1 ? " minute" : " minutes") + " and try again.", "false");
        }

        /// <summary>The second factor could not be checked (the stored key cannot be opened, or the database did not answer): the login is refused, never let through unasked.</summary>
        public XmlRpcResponse CreateSecondFactorUnavailableResponse()
        {
            return GenerateFailureResponse("mfa_unavailable", "The grid could not check your second factor just now. Please contact the grid's operator if this goes on.", "false");
        }

        /// <summary>The account could not be looked up (the database did not answer): the viewer is asked to try again, and it is not said that the name or the password is wrong.</summary>
        public XmlRpcResponse CreateAccountLookupUnavailableResponse()
        {
            return GenerateFailureResponse("key", "The grid could not look up your account just now. Please try again in a moment.", "false");
        }

        public XmlRpcResponse CreateLoginFailedResponse()
        {
            return
                (GenerateFailureResponse("key",
                                         "Could not authenticate your avatar. Please check your username and password, and check the grid if problems persist.",
                                         "false"));
        }

        /// <summary>The password was right, but the account has only a legacy hash and the grid refuses those (legacy_password_hashes = deny).</summary>
        public XmlRpcResponse CreatePasswordResetRequiredResponse()
        {
            return
                (GenerateFailureResponse("key",
                                         "Your password must be reset by the grid's operator before you can log in. Please contact the grid owner.",
                                         "false"));
        }

        /// <summary>Too many attempts for this name or from this address (the viewer login's throttle); said before any password is checked.</summary>
        public XmlRpcResponse CreateTooManyAttemptsResponse(TimeSpan retryAfter)
        {
            int minutes = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalMinutes));
            return
                (GenerateFailureResponse("key",
                                         "Too many login attempts. Please wait " + minutes + (minutes == 1 ? " minute" : " minutes") + " and try again.",
                                         "false"));
        }

        /// <summary>Too many logins are being checked at once (review F10); said before anything about the account is looked at.</summary>
        public XmlRpcResponse CreateServerBusyResponse()
        {
            return
                (GenerateFailureResponse("key",
                                         "The login server is busy. Please try again in a moment.",
                                         "false"));
        }

        public XmlRpcResponse CreateViewerNotAllowedResponse()
        {
            return
                (GenerateFailureResponse("key",
                                         "The viewer you are using is not allowed to connect to the grid. Please use a different viewer.",
                                         "false"));
        }

        public XmlRpcResponse CreateIPBannedResponseLLSD()
        {
            // We'll obfuscate the reason for failure, however make it different so that we know when it is reported to Support.
            return GenerateFailureResponse(
                        "key",
                        "You are not permitted to log in at this time.",
                        "false");
        }

        /// <summary>
        /// Response to indicate that login failed because the agent's inventory was not available.
        /// </summary>
        /// <returns></returns>
        public XmlRpcResponse CreateLoginInventoryFailedResponse()
        {
            return GenerateFailureResponse(
                "key",
                "Unable to retrieve your inventory. (New user? Have you selected a starter avatar?)",
                "false");
        }

        public XmlRpcResponse CreateAlreadyLoggedInResponse()
        {
            return
                (GenerateFailureResponse("presence",
                                         "You appear to be already logged in. " +
                                         "If this is not the case please wait for your session to timeout. " +
                                         "If this takes longer than a few minutes please contact the grid owner. " +
                                         "Please wait 5 minutes if you are going to connect to a region nearby to the region you were at previously.",
                                         "false"));
        }

        public XmlRpcResponse CreateLoginBlockedResponse()
        {
            return
                (GenerateFailureResponse("presence",
                "Logins are currently restricted. Please try again later",
                                         "false"));
        }

        public XmlRpcResponse CreateDeadRegionResponse()
        {
            return GenerateFailureResponse("key", this.ErrorMessage, "false");
        }

        public XmlRpcResponse CreateGridErrorResponse()
        {
            return
                (GenerateFailureResponse("key",
                                         "Error connecting to grid. Could not percieve credentials from login XML.",
                                         "false"));
        }

        #endregion

        public virtual XmlRpcResponse ToXmlRpcResponse()
        {
            try
            {
                Hashtable responseData = new Hashtable();

                loginFlagsHash = new Hashtable();
                loginFlagsHash["daylight_savings"] = DST;
                loginFlagsHash["stipend_since_login"] = StipendSinceLogin;
                loginFlagsHash["gendered"] = Gendered;
                loginFlagsHash["ever_logged_in"] = EverLoggedIn;
                loginFlags.Add(loginFlagsHash);

                responseData["first_name"] = Firstname;
                responseData["last_name"] = Lastname;
                responseData["agent_access"] = agentAccess;
                responseData["agent_access_max"] = agentAccess;
                responseData["agent_region_access"] = agentAccess;

                globalTexturesHash = new Hashtable();
                globalTexturesHash["sun_texture_id"] = SunTexture;
                globalTexturesHash["cloud_texture_id"] = CloudTexture;
                globalTexturesHash["moon_texture_id"] = MoonTexture;
                globalTextures.Add(globalTexturesHash);
                // this.eventCategories.Add(this.eventCategoriesHash);

                AddToUIConfig("allow_first_life", allowFirstLife);
                uiConfig.Add(uiConfigHash);

                responseData["sim_port"] = (Int32) SimPort;
                responseData["sim_ip"] = SimAddress;
                responseData["http_port"] = (Int32)SimHttpPort;

                responseData["agent_id"] = AgentID.ToString();
                responseData["session_id"] = SessionID.ToString();
                responseData["secure_session_id"] = SecureSessionID.ToString();
                responseData["circuit_code"] = CircuitCode;
                responseData["seconds_since_epoch"] = (Int32) (DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
                responseData["login-flags"] = loginFlags;
                responseData["global-textures"] = globalTextures;
                responseData["seed_capability"] = seedCapability;

//                m_log.WarnFormat("[LOGIN]: >>> ToXmlRpcResponse UUID={0} SSID={1}", AgentID, SecureSessionID);

                responseData["event_categories"] = eventCategories;
                responseData["event_notifications"] = new ArrayList(); // todo
                responseData["classified_categories"] = classifiedCategories;
                responseData["ui-config"] = uiConfig;

                if (agentInventory != null)
                {
                    responseData["inventory-skeleton"] = agentInventory;
                    responseData["inventory-root"] = inventoryRoot;
                }
                responseData["inventory-skel-lib"] = inventoryLibrary;
                responseData["inventory-lib-root"] = inventoryLibRoot;
                responseData["gestures"] = activeGestures;
                responseData["inventory-lib-owner"] = inventoryLibraryOwner;
                responseData["initial-outfit"] = initialOutfit;
                responseData["start_location"] = startLocation;
                responseData["seed_capability"] = seedCapability;
                responseData["home"] = home;
                responseData["look_at"] = lookAt;
                responseData["message"] = welcomeMessage;
                responseData["region_x"] = (Int32)(RegionX * Constants.RegionSize);
                responseData["region_y"] = (Int32)(RegionY * Constants.RegionSize);
                responseData["cof_version"] = CofVersion;

                responseData["map-server-url"] = MapServerURI;
                if (!String.IsNullOrWhiteSpace(ProfileServerURI)) { // Just in case it's not set, let's let the viewers do as they will.
                    responseData["profile-server-url"] = ProfileServerURI;
                    responseData["web_profile_url"] = ProfileServerURI; // Support Aurora-sim-style web profile urls.
                }
                if (!String.IsNullOrEmpty(OpenIdUrl) && !String.IsNullOrEmpty(OpenIdToken))
                {
                    responseData["openid_url"] = OpenIdUrl;
                    responseData["openid_token"] = OpenIdToken;
                }
                if (!String.IsNullOrEmpty(MfaHash))
                    responseData["mfa_hash"] = MfaHash;
                responseData["max-agent-groups"] = Constants.MaxGroups.ToString();

                if (m_buddyList != null)
                {
                    responseData["buddy-list"] = m_buddyList.ToArray();
                }

                if (CurrencySymbol.Length > 0)
                {
                    responseData["currency"] = CurrencySymbol;
                }

                responseData["login"] = "true";
                xmlRpcResponse.Value = responseData;

                return (xmlRpcResponse);
            }
            catch (Exception e)
            {
                m_log.Warn("[CLIENT]: LoginResponse: Error creating XML-RPC Response: " + e.Message);

                return (GenerateFailureResponse("Internal Error", "Error generating Login Response", "false"));
            }
        }

        public void AddToUIConfig(string itemName, string item)
        {
            uiConfigHash[itemName] = item;
        }

        public void AddClassifiedCategory(Int32 ID, string categoryName)
        {
            Hashtable hash = new Hashtable();
            hash["category_name"] = categoryName;
            hash["category_id"] = ID;
            classifiedCategories.Add(hash);
            // this.classifiedCategoriesHash.Clear();
        }

        #region Properties

        public string Login
        {
            get { return login; }
            set { login = value; }
        }

        public string DST
        {
            get { return dst; }
            set { dst = value; }
        }

        public string StipendSinceLogin
        {
            get { return stipendSinceLogin; }
            set { stipendSinceLogin = value; }
        }

        public string Gendered
        {
            get { return gendered; }
            set { gendered = value; }
        }

        public string EverLoggedIn
        {
            get { return everLoggedIn; }
            set { everLoggedIn = value; }
        }

        public uint SimPort
        {
            get { return simPort; }
            set { simPort = value; }
        }

        public uint SimHttpPort
        {
            get { return simHttpPort; }
            set { simHttpPort = value; }
        }

        public string SimAddress
        {
            get { return simAddress; }
            set { simAddress = value; }
        }

        public UUID AgentID
        {
            get { return agentID; }
            set { agentID = value; }
        }

        public UUID SessionID
        {
            get { return sessionID; }
            set { sessionID = value; }
        }

        public UUID SecureSessionID
        {
            get { return secureSessionID; }
            set { secureSessionID = value; }
        }

        public Int32 CircuitCode
        {
            get { return circuitCode; }
            set { circuitCode = value; }
        }

        public uint RegionX
        {
            get { return regionX; }
            set { regionX = value; }
        }

        public uint RegionY
        {
            get { return regionY; }
            set { regionY = value; }
        }

        public String CofVersion
        {
            get { return cof_version; }
            set { cof_version = value; }
        }

        public string SunTexture
        {
            get { return sunTexture; }
            set { sunTexture = value; }
        }

        public string CloudTexture
        {
            get { return cloudTexture; }
            set { cloudTexture = value; }
        }

        public string MoonTexture
        {
            get { return moonTexture; }
            set { moonTexture = value; }
        }

        public string Firstname
        {
            get { return firstname; }
            set { firstname = value; }
        }

        public string Lastname
        {
            get { return lastname; }
            set { lastname = value; }
        }

        public string AgentAccess
        {
            get { return agentAccess; }
            set { agentAccess = value; }
        }

        public string StartLocation
        {
            get { return startLocation; }
            set { startLocation = value; }
        }

        public string LookAt
        {
            get { return lookAt; }
            set { lookAt = value; }
        }

        public string SeedCapability
        {
            get { return seedCapability; }
            set { seedCapability = value; }
        }

        public string ErrorReason
        {
            get { return errorReason; }
            set { errorReason = value; }
        }

        public string ErrorMessage
        {
            get { return errorMessage; }
            set { errorMessage = value; }
        }

        public ArrayList InventoryRoot
        {
            get { return inventoryRoot; }
            set { inventoryRoot = value; }
        }

        public ArrayList InventorySkeleton
        {
            get { return agentInventory; }
            set { agentInventory = value; }
        }

        public ArrayList InventoryLibrary
        {
            get { return inventoryLibrary; }
            set { inventoryLibrary = value; }
        }

        public ArrayList InventoryLibraryOwner
        {
            get { return inventoryLibraryOwner; }
            set { inventoryLibraryOwner = value; }
        }

        public ArrayList InventoryLibRoot
        {
            get { return inventoryLibRoot; }
            set { inventoryLibRoot = value; }
        }

        public ArrayList ActiveGestures
        {
            get { return activeGestures; }
            set { activeGestures = value; }
        }
                
        public string Home
        {
            get { return home; }
            set { home = value; }
        }

        public string Message
        {
            get { return welcomeMessage; }
            set { welcomeMessage = value; }
        }

        public BuddyList BuddList
        {
            get { return m_buddyList; }
            set { m_buddyList = value; }
        }

        public string MapServerURI
        {
            get { return mapServerURI; }
            set { mapServerURI = value; }
        }

        public string ProfileServerURI
        {
            get { return profileServerURI; }
            set { profileServerURI = value; }
        }

        public string CurrencySymbol
        {
            get;
            set;
        }

        /// <summary>Where the grid's pages take a signed-in browser (<c>openid_url</c>), with <see cref="OpenIdToken"/>; both or neither are in the answer (ADR 0051 decision 10).</summary>
        public string OpenIdUrl { get; set; }

        /// <summary>The one-use sign-in token (<c>openid_token</c>, <c>token=</c> and 43 characters).</summary>
        public string OpenIdToken { get; set; }

        /// <summary>The device value of a computer just remembered after a right code (<c>mfa_hash</c>, 64 hexadecimal characters): the viewer keeps it and sends it back so that this computer is not asked for a code (ADR 0051 decision 12). Never logged.</summary>
        public string MfaHash { get; set; }

        #endregion

        public class UserInfo
        {
            public string firstname;
            public string lastname;
            public ulong homeregionhandle;
            public Vector3 homepos;
            public Vector3 homelookat;
        }

        public class BuddyList
        {
            public List<BuddyInfo> Buddies = new List<BuddyInfo>();

            public void AddNewBuddy(BuddyInfo buddy)
            {
                if (!Buddies.Contains(buddy))
                {
                    Buddies.Add(buddy);
                }
            }

            public ArrayList ToArray()
            {
                ArrayList buddyArray = new ArrayList();
                foreach (BuddyInfo buddy in Buddies)
                {
                    buddyArray.Add(buddy.ToHashTable());
                }
                return buddyArray;
            }

            public class BuddyInfo
            {
                public int BuddyRightsHave = 1;
                public int BuddyRightsGiven = 1;
                public UUID BuddyID;

                public BuddyInfo(string buddyID)
                {
                    BuddyID = new UUID(buddyID);
                }

                public BuddyInfo(UUID buddyID)
                {
                    BuddyID = buddyID;
                }

                public Hashtable ToHashTable()
                {
                    Hashtable hTable = new Hashtable();
                    hTable["buddy_rights_has"] = BuddyRightsHave;
                    hTable["buddy_rights_given"] = BuddyRightsGiven;
                    hTable["buddy_id"] = BuddyID.ToString();
                    return hTable;
                }
            }
        }
    }
}
