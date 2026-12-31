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
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using log4net;
using XmlRpcCore;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using Halcyon.Data;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Names;

namespace Halcyon.Framework.Communications
{
    /// <summary>
    /// Base class for user management (create, read, etc)
    /// </summary>
    public abstract class UserProfileManager : IUserService, IUserAdminService, IAvatarService, IMessagingService, IAuthentication
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>What this manager may remember of what it reads (said by whoever created it; see UserDataCaching).</summary>
        private readonly UserDataCaching m_caching;

        protected CommunicationsManager m_commsManager;

        /// <summary>
        /// Implements all costly operations such as XMLRPC calls or database lookups/writes.
        /// This is the interface to network/disk operations, a clear separation of responsibility.
        /// </summary>
        private UserProfileManagerData m_storage = new UserProfileManagerData();

        /// <summary>
        /// Maximum size for the profile and agent caches
        /// </summary>
        private const int MAX_CACHE_SIZE = 250;

        /// <summary>
        /// Number of seconds before an item in the cache is no longer considered viable
        /// </summary>
        private const int CACHE_ITEM_EXPIRY = 300;  // seconds, 5 minutes

        ///////////// Caches for UserAgentData //////////////

        /// <summary>
        /// LRU cache for UserAgentData
        /// </summary>
        private LRUCache<UUID, TimestampedItem<UserAgentData>> m_agentDataByUUID    //never filled when the manager is the user server's (UserDataCaching.CacheAgents)
            = new LRUCache<UUID, TimestampedItem<UserAgentData>>(MAX_CACHE_SIZE);

        ///////////// Caches for UserProfileData //////////////

        /// <summary>
        /// Controls access to UserProfileData structures
        /// </summary>
        protected internal object m_userDataLock = new object();

        /// <summary>
        /// LRU cache for UserProfileData
        /// </summary>
        private LRUCache<UUID, TimestampedItem<UserProfileData>> m_userDataByUUID
            = new LRUCache<UUID, TimestampedItem<UserProfileData>>(MAX_CACHE_SIZE);

        /// <summary>
        /// Special cache for profile data for local users in the region
        /// </summary>
        private Dictionary<UUID, UserProfileData> m_localUser
            = new Dictionary<UUID, UserProfileData>();

        /// <summary>
        /// Temporary profiles for local region-specific users (bots). No persistence of visibility elsewhere.
        /// </summary>
        private Dictionary<UUID, UserProfileData> m_tempDataByUUID = new Dictionary<UUID, UserProfileData>();

        /// <summary>
        /// User profiles indexed by name
        /// This MUST be kept in sync with all UserProfileData lists
        /// </summary>
        private readonly Dictionary<string, UUID> m_userByName
            = new Dictionary<string, UUID>();

        ///////////// Caches for CachedUserInfo //////////////

        /// <summary>
        /// Controls access to CachedUserInfo structures
        /// </summary>
        protected internal object m_userInfoLock = new object();

        /// <summary>
        /// LRU cache for profile data
        /// </summary>
        private LRUCache<UUID, TimestampedItem<CachedUserInfo>> m_userInfoByUUID
            = new LRUCache<UUID, TimestampedItem<CachedUserInfo>>(MAX_CACHE_SIZE);

        /// <summary>
        /// User profiles indexed by name
        /// This will be kept in sync with either mCachedUserInfo or mCachedProfileData
        /// </summary>
        private readonly Dictionary<string, CachedUserInfo> m_userInfoByName
            = new Dictionary<string, CachedUserInfo>();

        /// <summary>
        /// Constructor
        /// </summary>
        /// <param name="commsManager"></param>
        public UserProfileManager(CommunicationsManager commsManager)
            : this(commsManager, UserDataCaching.Region)
        {
        }

        /// <summary>
        /// Constructor
        /// </summary>
        /// <param name="commsManager"></param>
        /// <param name="caching">What may be remembered: <see cref="UserDataCaching.Region"/> for a region, the user
        /// server's own for the user server. Nothing here guesses it from the process.</param>
        public UserProfileManager(CommunicationsManager commsManager, UserDataCaching caching)
        {
            m_commsManager = commsManager;
            m_caching = caching ?? throw new ArgumentNullException(nameof(caching));
            m_userInfoByUUID.OnItemPurged += _cachedUserInfo_OnItemPurged;
        }

        /// <summary>
        /// Add a new user data plugin - plugins will be requested in the order they were added.
        /// </summary>
        /// <param name="plugin">The plugin that will provide user data</param>
        public void AddPlugin(IUserDataPlugin plugin)
        {
            m_storage.AddPlugin(plugin);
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
            m_storage.AddPlugin(connect);
        }

        #region GetUserProfileData

        private UserProfileData TryGetUserProfile(UUID uuid, bool ignoreTimeout)
        {
            lock (m_userDataLock)
            {
                if (m_localUser.ContainsKey(uuid))
                    return m_localUser[uuid];   // never updates on timer (!)

                if (m_tempDataByUUID.ContainsKey(uuid))
                    return m_tempDataByUUID[uuid];

                TimestampedItem<UserProfileData> item;
                if (m_caching.ProfileSeconds > 0 && m_userDataByUUID.TryGetValue(uuid, out item))
                {
                    if (ignoreTimeout || (item.ElapsedSeconds < m_caching.ProfileSeconds))
                        return item.Item;

                    // Else cache expired, or forcing a refresh.
                    // Leave it in here for now in case someone does a name lookup or something fairly static
                }
            }

            return null;    // not in cache
        }

        private string CombineNames(string fname, string lname)
        {
            return fname.Trim() + " " + lname.Trim();
        }
        private string DictName(string name)
        {
            return name.Trim().ToUpperInvariant();
        }

        private UUID TryGetUUIDByName(string name, bool removeIfFound)
        {
            string dictName = DictName(name);
            UUID uuid;
            lock (m_userDataLock)
            {
                // m_userByName includes both regular and local UserProfileData entries.
                if (!m_userByName.TryGetValue(dictName, out uuid))
                    return UUID.Zero;    // not known

                if (removeIfFound)
                    m_userByName.Remove(dictName);
                else if (m_caching.IsUserServer)
                {
                    // The name index has no clock of its own: it is only as good as the profile it points at. A name whose
                    // profile has aged out (or now carries another name) is not known, so the lookup reads storage.
                    TimestampedItem<UserProfileData> item;
                    if (!m_userDataByUUID.TryGetValue(uuid, out item)
                        || item.ElapsedSeconds >= m_caching.ProfileSeconds
                        || DictName(item.Item.Name) != dictName)
                    {
                        return UUID.Zero;
                    }
                }
            }

            return uuid;
        }

        private UUID TryGetUUIDByName(string fname, string lname, bool removeIfFound)
        {
            string name = CombineNames(fname, lname);
            return TryGetUUIDByName(name, removeIfFound);
        }

        /// <summary>
        /// The account a by-name lookup may be answered with from the name cache: only when the requested spelling is one the user table would match to that account for certain. A cached account of storage counts
        /// when the requested first and last name (composed by the caller, trailing spaces cut: the collation pads, so they never matter) are ordinally equal to the account's own. Any other spelling, a case variant, a
        /// leading space, the whole name in the first name alone, a character the invariant upper-casing joins and the collation does not, is no hit: storage decides, so a login's answer, and the account the throttle
        /// counts it by, does not depend on what the cache holds. A temporary profile (a bot, in no storage) and a local user (a region's own copy) keep the name index's answer as it was. Zero when not answered.
        /// </summary>
        private UUID TryGetUUIDByExactName(string firstName, string lastName)
        {
            UUID uuid = TryGetUUIDByName(firstName.Trim() + " " + lastName.Trim(), false);
            if (uuid == UUID.Zero)
                return UUID.Zero;

            lock (m_userDataLock)
            {
                if (m_tempDataByUUID.ContainsKey(uuid) || m_localUser.ContainsKey(uuid))
                    return uuid;

                TimestampedItem<UserProfileData> item;
                if (m_userDataByUUID.TryGetValue(uuid, out item)
                    && String.Equals(Halcyon.Security.NameFold.TrimPad(firstName), Halcyon.Security.NameFold.TrimPad(item.Item.FirstName), StringComparison.Ordinal)
                    && String.Equals(Halcyon.Security.NameFold.TrimPad(lastName), Halcyon.Security.NameFold.TrimPad(item.Item.SurName), StringComparison.Ordinal))
                {
                    return uuid;
                }
            }

            return UUID.Zero;
        }

        private void RemoveName(string name)
        {
            TryGetUUIDByName(name, true);
        }

        private void RemoveUserData(UUID uuid)
        {
            // never remove temp profiles this way
            lock (m_userDataLock)
            {
                UserProfileData profile;
                if (m_localUser.TryGetValue(uuid, out profile))
                {
                    m_localUser.Remove(uuid);
                    RemoveName(profile.Name);
                }
                TimestampedItem<UserProfileData> item;
                if (m_userDataByUUID.TryGetValue(uuid, out item))
                {
                    m_userDataByUUID.Remove(uuid);
                    RemoveName(item.Item.Name);
                }
            }
        }

        /// <summary>
        /// Drops what this process remembers of an account (its profile, the name that points at it and its user info), so that the next read comes from storage. Called after a change
        /// made behind the cache's back (the admin API's password change, block, unblock and delete); a no-op when nothing is kept. Never touches a local or temporary profile.
        /// </summary>
        public void ForgetProfile(UUID uuid)
        {
            lock (m_userDataLock)
            {
                TimestampedItem<UserProfileData> item;
                if (m_userDataByUUID.TryGetValue(uuid, out item))
                {
                    m_userDataByUUID.Remove(uuid);
                    RemoveName(item.Item.Name);
                }
            }

            FlushCachedInfo(uuid);
        }

        private void ReplaceUserData(UserProfileData profile)
        {
            if (m_caching.ProfileSeconds <= 0)
                return;     // nothing is kept: the next read goes to storage

            lock (m_userDataLock)
            {
                if (m_userDataByUUID.Contains(profile.ID))
                    m_userDataByUUID.Remove(profile.ID);
                RemoveName(profile.Name);
                m_userByName.Add(DictName(profile.Name), profile.ID);
                m_userDataByUUID.Add(profile.ID, new TimestampedItem<UserProfileData>(profile, m_caching.Clock));
            }
        }

        private Dictionary<UUID, object> m_fetchLocks = new Dictionary<UUID, object>();

        public virtual UserProfileData GetUserProfile(UUID uuid, bool forceRefresh)
        {
            if (uuid == UUID.Zero)
                return null;    // fast exit for no user specified

            UserProfileData profile;

            const int ATTEMPTS = 3;
            int attempts = 0;
            bool fetched = false;
            do
            {

                // Temp profiles do not exist in permanent storage, cannot force refresh.
                lock (m_userDataLock)
                {
                    if (m_tempDataByUUID.TryGetValue(uuid, out profile))
                        return profile;

                    if (!forceRefresh)
                    {
                        profile = TryGetUserProfile(uuid, false);
                        if (profile != null)
                        {
                            // Make sure we also have an AgentData for the profile.
                            profile.CurrentAgent = GetUserAgent(uuid, forceRefresh);
                            return profile;
                        }
                    }
                }

                // Else cache expired, or forcing a refresh of a normal cached profile.
                object myLock = new object();
                object uuidLock = null;
                // grab a tentative claim on fetching this uuid by locking the new object
                lock (myLock)
                {
                    // now see if we're the first ones in on this uuid
                    lock (m_fetchLocks)
                    {
                        // check if someone else is working on this uuid, use their lock object
                        if (!m_fetchLocks.TryGetValue(uuid, out uuidLock))
                        {
                            // nope, this is the first one in, myLock will be the lock object
                            m_fetchLocks[uuid] = myLock;
                            uuidLock = myLock;
                        }
                    }

                    // Now try to lock it. If original owner/fetcher, we already have it locked above on lock(fetchLock).
                    // If not the original owner, this will block until the original fetcher finishes.
                    lock (uuidLock)
                    {
                        if (uuidLock == myLock)
                        {
                            attempts = 0; // We're in, no more retries.
                            fetched = true;

                            profile = FetchUserProfile(uuid, forceRefresh);

                            // no longer outstanding
                            lock (m_fetchLocks)
                            {
                                m_fetchLocks.Remove(uuid);
                            }
                        }
                        else
                        {
                            if (attempts == 0) // first time in
                                attempts = ATTEMPTS;
                            else
                                attempts--;
                        }
                    }
                }
            } while (attempts > 0);

            if (!fetched)
            {
                // Every round of the retries ended with someone else reading the account, and none of those reads is ours: with
                // many readers of one account at once (several logins of it, each forcing a refresh) the budget can run out. That
                // is not "no such account", which is what returning nothing would say (a login would refuse a correct password),
                // so read it ourselves, as the first reader does, without waiting for anyone.
                profile = FetchUserProfile(uuid, forceRefresh);
            }

            return profile;
        }

        /// <summary>
        /// Reads an account from storage unless it is a temporary profile or is in the cache, and keeps what it read.
        /// Null when the account is not in storage. Called by the one reader that owns the fetch of an account, or by one that gave up waiting.
        /// </summary>
        private UserProfileData FetchUserProfile(UUID uuid, bool forceRefresh)
        {
            UserProfileData profile;

            // Temp profiles do not exist in permanent storage, cannot force refresh.
            if (!m_tempDataByUUID.TryGetValue(uuid, out profile))
            {
                // not a temp profile (bot)
                profile = TryGetUserProfile(uuid, false);
                if (profile == null)
                {
                    // still not found, get it from User service (or db if this is User).
                    profile = m_storage.GetUserProfileData(uuid);
                    if (profile != null)
                    {
                        // Refresh agent data (possibly forced refresh)
                        profile.CurrentAgent = GetUserAgent(uuid, forceRefresh);
                        ReplaceUserData(profile);
                    }
                    else
                    {
                        // not found in storage. If this is now known in temp profiles, return it,
                        // otherwise remove it from non-temp profile info.
                        if (!m_tempDataByUUID.TryGetValue(uuid, out profile))
                        {
                            RemoveUserData(uuid);
                        }
                    }
                }
                else
                {
                    // Refresh agent data (possibly forced refresh)
                    profile.CurrentAgent = GetUserAgent(uuid, forceRefresh);
                    ReplaceUserData(profile);
                }
            }

            return profile;
        }

        public UserProfileData GetUserProfile(UUID uuid)
        {
            return GetUserProfile(uuid, false);
        }

        public virtual UserProfileData LookUpUserProfile(UUID uuid, out bool answered)
        {
            return LookUpUserProfile(uuid, false, out answered);
        }

        public virtual UserProfileData LookUpUserProfile(UUID uuid, bool forceRefresh, out bool answered)
        {
            answered = true;
            if (uuid == UUID.Zero)
                return null;    // no user specified: there is no such account

            UserProfileData profile;
            lock (m_userDataLock)
            {
                if (m_tempDataByUUID.TryGetValue(uuid, out profile))
                    return profile;

                if (!forceRefresh)
                {
                    profile = TryGetUserProfile(uuid, false);
                    if (profile != null)
                    {
                        profile.CurrentAgent = GetUserAgent(uuid, false);
                        return profile;
                    }
                }
            }

            try
            {
                profile = m_storage.ReadUserProfileData(uuid);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The storage (or the user server) could not be asked, or did not answer: that is not "no such account". What the cache holds of the account is left as it is.
                m_log.WarnFormat("[USER PROFILES]: the lookup of account {0} was not answered ({1}: {2})", uuid, e.GetType().Name, e.Message);
                answered = false;
                return null;
            }

            return KeepWhatWasRead(profile, uuid, forceRefresh, out answered);
        }

        public virtual UserProfileData LookUpUserProfile(string firstName, string lastName, bool forceRefresh, out bool answered)
        {
            // A name is stored composed (NFC); a viewer or a client may send it decomposed. The database's collation treats the two as one, but the caches below are keyed by the text, so ask with the composed
            // spelling. Only that: a look-alike is never mapped to an account (the login lookup is by collation, never by skeleton).
            firstName = AccountRules.NormalizeName(firstName) ?? firstName;
            lastName = AccountRules.NormalizeName(lastName) ?? lastName;
            string name = firstName.Trim() + " " + lastName.Trim();
            answered = true;

            if (name == " ")
                return null;    // no user specified: there is no such account

            UUID uuid = TryGetUUIDByExactName(firstName, lastName);   // the cache answers only for the spelling the table would match for certain
            if (uuid != UUID.Zero)
                return LookUpUserProfile(uuid, forceRefresh, out answered);    // in case it has expired

            UserProfileData profile;
            try
            {
                profile = m_storage.ReadUserProfileData(firstName, lastName);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[USER PROFILES]: the lookup of an account by name was not answered ({0}: {1})", e.GetType().Name, e.Message);
                answered = false;
                return null;
            }

            if (profile == null)
                return null;    // storage says there is no such account (a name that is not cached is not removed from anything)

            return KeepWhatWasRead(profile, profile.ID, forceRefresh, out answered);
        }

        /// <summary>An account's row that was read from storage (null: storage has no such account), with its agent, kept in the cache. <paramref name="answered"/> is false when the agent could not be read: the profile is not complete.</summary>
        private UserProfileData KeepWhatWasRead(UserProfileData profile, UUID uuid, bool forceRefresh, out bool answered)
        {
            answered = true;
            if (profile != null)
            {
                UserAgentData agent = LookUpUserAgent(uuid, forceRefresh, out bool agentAnswered);
                if (!agentAnswered)
                {
                    answered = false;
                    return null;
                }

                lock (m_userDataLock)
                {
                    profile.CurrentAgent = agent;
                    ReplaceUserData(profile);
                }
                return profile;
            }

            // not found in storage: a temporary profile made meanwhile is the answer, and otherwise whatever was cached of it goes
            lock (m_userDataLock)
            {
                if (!m_tempDataByUUID.TryGetValue(uuid, out profile))
                    RemoveUserData(uuid);
            }

            return profile;
        }

        public UserProfileData GetUserProfile(string firstName, string lastName, bool forceRefresh)
        {
            // A name is stored composed (NFC); a viewer or a client may send it decomposed. The database's collation treats the two as one, but the caches below are keyed by the text, so ask with the composed
            // spelling. Only that: a look-alike is never mapped to an account (the login lookup is by collation, never by skeleton).
            firstName = AccountRules.NormalizeName(firstName) ?? firstName;
            lastName = AccountRules.NormalizeName(lastName) ?? lastName;
            string name = firstName.Trim() + " " + lastName.Trim();
            UUID uuid = UUID.Zero;

            if (name == " ")
                return null;    // fast exit for no user specified

            UserProfileData profile;

            uuid = TryGetUUIDByExactName(firstName, lastName);   // the cache answers only for the spelling the table would match for certain

            // Now if we know the UUID, just use the other function.
            if (uuid != UUID.Zero)
                return GetUserProfile(uuid, forceRefresh);  // in case it has expired

            // Not cached, UUID unknown, fetch from storage/XMLRPC by name.
            profile = m_storage.GetUserProfileData(firstName, lastName);
            lock (m_userDataLock)
            {
                // Now that it's locked again, ensure the lists have the correct data.
                if (profile != null)
                {
                    // We fetched a profile above, just use the function above.
                    profile.CurrentAgent = GetUserAgent(profile.ID);
                    ReplaceUserData(profile);
                }
            }

            return profile;
        }
        public UserProfileData GetUserProfile(string firstName, string lastName)
        {
            return GetUserProfile(firstName, lastName, false);
        }
        public UserProfileData GetUserProfile(string name)
        {
            string[] names = name.Split(' ');
            return GetUserProfile(names[0], names[1], false);
        }

        // Just call these if all you need is the name from cache.
        public UUID Name2Key(string firstName, string lastName)
        {
            UUID uuid = TryGetUUIDByName(firstName, lastName, false);
            if (uuid != UUID.Zero)
                return uuid;

            UserProfileData profile = GetUserProfile(firstName, lastName, false);   // also adds to cache
            if (profile != null)
                return profile.ID;

            return UUID.Zero;
        }
        public UUID Name2Key(string name)
        {
            string[] names = name.Split(' ');
            return Name2Key(names[0], names[1]);
        }

        public bool Key2Names(UUID uuid, bool onlyIfCached, out string firstName, out string lastName)
        {
            UserProfileData profile;
            lock (m_userDataLock)
            {
                if (m_tempDataByUUID.TryGetValue(uuid, out profile))
                {
                    firstName = profile.FirstName;
                    lastName = profile.SurName;
                    return true;
                }

                if (m_localUser.TryGetValue(uuid, out profile))
                {
                    firstName = profile.FirstName;
                    lastName = profile.SurName;
                    return true;
                }

                TimestampedItem<UserProfileData> item;
                if (m_userDataByUUID.TryGetValue(uuid, out item)
                    && (!m_caching.IsUserServer || item.ElapsedSeconds < m_caching.ProfileSeconds))
                {
                    firstName = item.Item.FirstName;
                    lastName = item.Item.SurName;
                    return true;
                }
            }

            firstName = String.Empty;
            lastName = String.Empty;

            if (onlyIfCached)
                return false;

            profile = GetUserProfile(uuid, false);   // also adds to cache
            if (profile != null)
            {
                firstName = profile.FirstName;
                lastName = profile.SurName;
                return true;
            }

            return false;
        }

        public string Key2Name(UUID uuid, bool onlyIfCached)
        {
            string firstName = String.Empty;
            string lastName = String.Empty;
            if (!Key2Names(uuid, onlyIfCached, out firstName, out lastName))
                return String.Empty;

            return firstName + " " + lastName;
        }

        public string GetLastName(UUID uuid, bool onlyIfCached)
        {
            string firstName = String.Empty;
            string lastName = String.Empty;
            if (!Key2Names(uuid, onlyIfCached, out firstName, out lastName))
                return String.Empty;

            return lastName;
        }

        public string GetFirstName(UUID uuid, bool onlyIfCached)
        {
            string firstName = String.Empty;
            string lastName = String.Empty;
            if (!Key2Names(uuid, onlyIfCached, out firstName, out lastName))
                return String.Empty;

            return firstName;
        }

        #endregion

        #region GetUserAgentData

        private void RemoveAgentData(UUID uuid)
        {
            if (m_caching.CacheAgents)
            {
                lock (m_agentDataByUUID)
                {
                    TimestampedItem<UserAgentData> item;
                    if (m_agentDataByUUID.TryGetValue(uuid, out item))
                    {
                        m_agentDataByUUID.Remove(uuid);
                    }
                }
            }
        }

        private void ReplaceAgentData(UserAgentData agent)
        {
            if (m_caching.CacheAgents)
            {
                lock (m_agentDataByUUID)
                {
                    TimestampedItem<UserAgentData> item;
                    if (m_agentDataByUUID.TryGetValue(agent.ProfileID, out item))
                    {
                        m_agentDataByUUID.Remove(agent.ProfileID);
                    }
                    m_agentDataByUUID.Add(agent.ProfileID, new TimestampedItem<UserAgentData>(agent, m_caching.Clock));
                }
            }
        }

        /// <summary>
        /// Loads a user agent by uuid (not called directly)
        /// </summary>
        /// <param name="uuid">The agent's UUID</param>
        /// <returns>Agent profiles</returns>
        public UserAgentData GetUserAgent(UUID uuid, bool forceRefresh)
        {
            if (m_caching.CacheAgents && (!forceRefresh))   // don't do this if the user server's or forced
            {
                lock (m_agentDataByUUID)
                {
                    TimestampedItem<UserAgentData> item;
                    if (m_agentDataByUUID.TryGetValue(uuid, out item))
                    {
                        if ((item.ElapsedSeconds < CACHE_ITEM_EXPIRY) && !forceRefresh)
                        {
                            UserAgentData agentData = item.Item;
                            // The profile may have been initialized when the user was not logged in, if the cache was warmed by EO or owners of prims in the region.
                            if (agentData.ProfileID != UUID.Zero)   // agentData is initialized?
                            {
                                // m_log.WarnFormat("[PROFILE]: AgentData cached: {0} at {1} {2}", agentData.ProfileID, Util.RegionHandleToLocationString(agentData.Handle), agentData.Position);
                                return agentData;
                            }
                        }

                        // Else cache expired, or forcing a refresh.
                        // m_log.WarnFormat("[PROFILE]: AgentData cache expired or forced: {0} at {1} {2}", item.Item.ProfileID, Util.RegionHandleToLocationString(item.Item.Handle), item.Item.Position);
                    }
                }
            }

            UserAgentData agent = m_storage.GetAgentData(uuid);
            if (agent != null)
            {
                // m_log.WarnFormat("[PROFILE]: Updating AgentData: {0} at {1} {2}", agent.ProfileID, Util.RegionHandleToLocationString(agent.Handle), agent.Position);
                ReplaceAgentData(agent);
            }
            else
            {
                // m_log.WarnFormat("[PROFILE]: Removing AgentData for {0}", uuid);
                RemoveAgentData(uuid);
            }

            return agent;
        }
        public UserAgentData GetUserAgent(UUID uuid)
        {
            return GetUserAgent(uuid, false);
        }

        public UserAgentData ReadUserAgent(UUID uuid, out bool answered)
        {
            answered = true;
            UserAgentData agent;
            try
            {
                agent = m_storage.ReadAgentData(uuid);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[USER PROFILES]: the lookup of the agent of account {0} was not answered ({1}: {2})", uuid, e.GetType().Name, e.Message);
                answered = false;
                return null;
            }

            if (agent != null)
                ReplaceAgentData(agent);
            else
                RemoveAgentData(uuid);

            return agent;
        }

        /// <summary>
        /// The agent's row as <see cref="GetUserAgent(UUID, bool)"/> reads it, and whether a null is an answer: <paramref name="answered"/> is false when the user server's database could not be read, which is not "the agent
        /// has no session row" (the nullable call says null to both, and removes what it had cached). Only the user server's own storage can tell them apart; a region's asks the user server for the row.
        /// </summary>
        public UserAgentData LookUpUserAgent(UUID uuid, bool forceRefresh, out bool answered)
        {
            answered = true;
            if (!m_caching.IsUserServer)
                return GetUserAgent(uuid, forceRefresh);

            if (m_caching.CacheAgents && !forceRefresh)
            {
                lock (m_agentDataByUUID)
                {
                    TimestampedItem<UserAgentData> item;
                    if (m_agentDataByUUID.TryGetValue(uuid, out item) && item.ElapsedSeconds < CACHE_ITEM_EXPIRY && item.Item.ProfileID != UUID.Zero)
                        return item.Item;
                }
            }

            UserAgentData agent;
            try
            {
                agent = m_storage.ReadAgentData(uuid);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[USER PROFILES]: the lookup of the agent of account {0} was not answered ({1}: {2})", uuid, e.GetType().Name, e.Message);
                answered = false;
                return null;
            }

            if (agent != null)
                ReplaceAgentData(agent);
            else
                RemoveAgentData(uuid);

            return agent;
        }

        /// <summary>The accounts a search finds, and whether an empty list is an answer: <paramref name="answered"/> is false when the search could not be made (<see cref="GenerateAgentPickerRequestResponse"/> says an empty list to both).</summary>
        public virtual List<AvatarPickerAvatar> LookUpAgentPicker(UUID queryID, string query, out bool answered)
        {
            answered = true;
            try
            {
                return m_storage.ReadAgentPickerResults(queryID, query);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[USER PROFILES]: an avatar search was not answered ({0}: {1})", e.GetType().Name, e.Message);
                answered = false;
                return new List<AvatarPickerAvatar>();
            }
        }

        /// <summary>
        /// The account by name, or null when there is no such account, and a lookup that could not be made thrown as <see cref="AccountLookupFailedException"/>: for a caller that must never take a failure for "no such
        /// account" (a name is free, a login's account is unknown) and has no use for the difference otherwise.
        /// </summary>
        public UserProfileData ReadUserProfile(string firstName, string lastName, bool forceRefresh)
        {
            UserProfileData profile = LookUpUserProfile(firstName, lastName, forceRefresh, out bool answered);
            if (profile == null && !answered)
                throw new AccountLookupFailedException();
            return profile;
        }

        /// <summary>
        /// The key a login throttle counts a name by when <see cref="ReadUserProfile(string, string, bool)"/> found no account: equal for exactly the spellings the user table reads as one name, so an unknown name's
        /// spellings share a counter as an account's do (the database's weight string of the name as the lookup sends it, or <see cref="Halcyon.Security.NameFold"/> when the store has none or the call fails). It never throws and
        /// never returns null: a login that could not get the database's key is counted by the fold, not left uncounted and not refused.
        /// </summary>
        public string UnknownNameKey(string firstName, string lastName)
        {
            // The spelling the lookup asks storage with.
            string first = AccountRules.NormalizeName(firstName) ?? firstName ?? String.Empty;
            string last = AccountRules.NormalizeName(lastName) ?? lastName ?? String.Empty;
            try
            {
                string key = m_storage.ReadNameKey(first, last);
                if (key != null)
                    return key;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[USER PROFILES]: the database's key for an unknown name could not be read ({0}); the name is counted by its in-process fold.", e.GetType().Name);
            }

            return Halcyon.Security.NameFold.Key(first, last);
        }

        /// <summary><see cref="ReadUserProfile(string, string, bool)"/> by id.</summary>
        public UserProfileData ReadUserProfile(UUID uuid, bool forceRefresh)
        {
            UserProfileData profile = LookUpUserProfile(uuid, forceRefresh, out bool answered);
            if (profile == null && !answered)
                throw new AccountLookupFailedException();
            return profile;
        }

        #endregion

        #region CachedUserInfo

        /// <summary>
        /// Upgrade a UserProfileData to a CachedUserInfo.
        /// </summary>
        /// <param name="userProfile"></param>
        /// <param name="friends">friends can be null when called from the User grid server itself.</param>
        /// <returns></returns>
        protected CachedUserInfo NewCachedUserInfo(UserProfileData userProfile, List<FriendListItem> friends)
        {
            return new CachedUserInfo(m_commsManager, userProfile, friends);
        }

        public void FlushCachedInfo(UUID uuid)
        {
            lock (m_userDataLock)
            {
                UserProfileData profile;
                if (m_localUser.TryGetValue(uuid, out profile))
                {
                    if (m_userInfoByName.ContainsKey(profile.Name))
                        m_userInfoByName.Remove(profile.Name);
                }
            }
            lock (m_userInfoLock)
            {
                TimestampedItem<CachedUserInfo> item;
                if (m_userInfoByUUID.TryGetValue(uuid, out item))
                {
                    if (m_userInfoByName.ContainsKey(item.Item.UserProfile.Name))
                        m_userInfoByName.Remove(item.Item.UserProfile.Name);
                    m_userInfoByUUID.Remove(uuid);
                }
            }
        }

        /// <summary>
        /// Populate caches with the given cached user profile
        /// </summary>
        /// <param name="userInfo"></param>
        protected void AddToUserInfoCache(CachedUserInfo userInfo)
        {
            lock (m_userInfoLock)
            {
                UUID uuid = userInfo.UserProfile.ID;
                // Add or update the regular profiles data.
                if (m_userInfoByUUID.Contains(uuid))
                    m_userInfoByUUID.Remove(uuid);
                m_userInfoByUUID.Add(uuid, new TimestampedItem<CachedUserInfo>(userInfo));
                m_userInfoByName[userInfo.UserProfile.Name] = userInfo;
            }
        }

        /// <summary>
        /// Populate caches with the given user profile (allocate userInfo).
        /// </summary>
        /// <param name="profile"></param>
        protected CachedUserInfo AddToUserInfoCache(UserProfileData profile)
        {
            CachedUserInfo userInfo = NewCachedUserInfo(profile, null);

            AddToUserInfoCache(userInfo);
            return userInfo;
        }

        // This is called when a call to ADD a profile to _cachedProfileData caused
        // an automatic purge (e.g. when at capacity limit). Use this to keep the
        // parallel data structures (in this case m_userProfilesByName) in sync.
        void _cachedUserInfo_OnItemPurged(TimestampedItem<CachedUserInfo> item)
        {
            // this is called when it's removed from _cachedProfileData, 
            // so we just need to clean up the parallel name dictionary.
            lock (m_userInfoLock)
            {
                // normal name cleanup of a regular cached profile that expired.
                if (m_userInfoByName.ContainsKey(item.Item.UserProfile.Name))
                    m_userInfoByName.Remove(item.Item.UserProfile.Name);
            }
        }

        /// <summary>
        /// Remove profile belong to the given uuid from the user profile caches.
        /// Does not remove from the user agent cache (_cachedAgentData).
        /// </summary>
        /// <param name="uuid"></param>
        /// <returns>true if there was a profile to remove, false otherwise</returns>
        protected bool RemoveFromUserInfoCache(UUID uuid)
        {
            lock (m_userInfoLock)
            {
                TimestampedItem<CachedUserInfo> timedItem = null;
                if (m_userInfoByUUID.TryGetValue(uuid, out timedItem))
                {
                    m_userInfoByUUID.Remove(uuid);
                    m_userInfoByName.Remove(timedItem.Item.UserProfile.Name);
                    return true;
                }
            }

            return false;
        }

        public virtual bool UpdateUserProfile(UserProfileData profile, UserProfileFields fields)
        {
            // No god-level read and no revocation here (ADR 0036): an admin API token's scopes are the account's granted scopes, so a
            // god-level change, which is an in-world power, changes nothing about a token and a profile update costs no extra query.
            ReplaceUserData(profile);
            if (fields == UserProfileFields.None)
                return true;
            return m_storage.UpdateUserProfileData(profile, fields);
        }

        public virtual CachedUserInfo GetUserInfo(UUID uuid)
        {
            if (uuid == UUID.Zero)
                return null;

            lock (m_userInfoLock)
            {
                TimestampedItem<CachedUserInfo> timedItem;
                if (m_userInfoByUUID.TryGetValue(uuid, out timedItem))
                {
                    if (timedItem.ElapsedSeconds < CACHE_ITEM_EXPIRY)
                        return timedItem.Item;
                }
            }

            // Need to update UserAgentData. Also check if UserProfile needs an update.
            UserProfileData profile = GetUserProfile(uuid, false);
            if (profile == null)
            {
                FlushCachedInfo(uuid);
                return null;
            }

            profile.CurrentAgent = GetUserAgent(uuid, true);
            return AddToUserInfoCache(profile);
        }

        #endregion

        #region TempUserProfiles

        /// <summary>
        /// Temporary profiles are used for bot users, they have no persistence.
        /// </summary>
        /// <param name="userProfile">the bot user profile</param>
        public virtual void AddTemporaryUserProfile(UserProfileData userProfile)
        {
            AddToUserInfoCache(userProfile);

            lock (m_userDataLock)
            {
                if (m_tempDataByUUID.ContainsKey(userProfile.ID))
                    m_tempDataByUUID.Remove(userProfile.ID);
                m_tempDataByUUID.Add(userProfile.ID, userProfile);

                string dictName = DictName(userProfile.Name);
                RemoveName(dictName);
                m_userByName.Add(dictName, userProfile.ID);
            }
        }

        public virtual void RemoveTemporaryUserProfile(UUID uuid)
        {
            RemoveFromUserInfoCache(uuid);

            lock (m_userDataLock)
            {
                if (m_tempDataByUUID.ContainsKey(uuid))
                {
                    string name = m_tempDataByUUID[uuid].Name;
                    RemoveName(name);
                    m_tempDataByUUID.Remove(uuid);
                }
            }
        }
        #endregion

        #region MiscInterfaces

        public void LogoutUsers(UUID regionID)
        {
            m_storage.LogoutUsers(regionID);
        }

        public void ResetAttachments(UUID uuid)
        {
            m_storage.ResetAttachments(uuid);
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
            return m_storage.GenerateAgentPickerRequestResponse(queryID, query);
        }
        
        /*
        public virtual bool UpdateUserInterests(UserInterestsData data)
        {
            return plugin.UpdateUserInterests(data);
        }
        */
        #endregion

        public virtual List<FriendListItem> GetUserFriendList(UUID ownerID)
        {
            return m_storage.GetUserFriendList(ownerID);
        }

        public virtual Dictionary<UUID, FriendRegionInfo> GetFriendRegionInfos (List<UUID> uuids)
        {
            return m_storage.GetFriendRegionInfos(uuids);
        }
        
        public void StoreWebLoginKey(UUID agentID, UUID webLoginKey)
        {
            m_storage.StoreWebLoginKey(agentID, webLoginKey);
        }

        /// <summary>
        /// The account's web login key as it is stored now (<see cref="UUID.Zero"/> for none or for no such account). Read from storage on every call, never from a cached profile: the cache lives for minutes
        /// and a forced refresh renews only the session, so a key cleared by a password change, or made a moment ago, would be read as it was.
        /// </summary>
        public UUID ReadWebLoginKey(UUID agentID)
        {
            UserProfileData current = ReadFromStorage(agentID);   // a read that could not be made throws: it is no "account without a key"
            return current == null ? UUID.Zero : current.WebLoginKey;
        }

        public virtual void AddNewUserFriend(UUID friendlistowner, UUID friend, uint perms)
        {
            m_storage.AddNewUserFriend(friendlistowner, friend, perms);

            CachedUserInfo userInfo = GetUserInfo(friend);
            if (userInfo != null) userInfo.AdjustPermissionsFromFriend(friendlistowner, perms);
        }

        public virtual void RemoveUserFriend(UUID friendlistowner, UUID friend)
        {
            m_storage.RemoveUserFriend(friendlistowner, friend);

            CachedUserInfo userInfo = GetUserInfo(friend);
            if (userInfo != null) userInfo.RemoveFromFriendsCache(friendlistowner);
        }

        public virtual void UpdateUserFriendPerms(UUID friendlistowner, UUID friend, uint perms)
        {
            if (friendlistowner == UUID.Zero) return;
            m_storage.UpdateUserFriendPerms(friendlistowner, friend, perms);

            CachedUserInfo userInfo = GetUserInfo(friend);
            if (userInfo != null) userInfo.AdjustPermissionsFromFriend(friendlistowner, perms);
        }

        /// <summary>
        /// Check if this user can access another's items.
        /// </summary>
        /// <param name="friendlistowner">This user (to check).</param>
        /// <param name="friendId">The ID of the other user (friend owner of the items).</param>
        /// <param name="permissionMask">Desired permission.</param>
        /// <param name="noFetch">If true, don't make any net/storage calls. Memory only.</param>
        /// <returns>true if permission is available</returns>
        public bool UserHasFriendPerms(UUID requestingFriend, UUID objectOwner, uint permissionMask, bool noFetch)
        {
            CachedUserInfo userInfo = null;

            if (noFetch)
            {
                // Can be called this way on crossings to prevent lookups.
                TimestampedItem<CachedUserInfo> item;
                lock (m_userInfoLock)
                {
                    // Ignore timeouts etc if this is a noFetch/fastCheck call.
                    if (!m_userInfoByUUID.TryGetValue(requestingFriend, out item))
                        return false;   // user will need to repeat the operation not in a crossing.
                }
                userInfo = item.Item;
            } else {
                userInfo = GetUserInfo(requestingFriend);
            }

            if (userInfo == null)
                return false;

            return userInfo.HasPermissionFromFriend(objectOwner, permissionMask);
        }

        /// <summary>
        /// Resets the currentAgent in the user profile
        /// </summary>
        /// <param name="agentID">The agent's ID</param>
        public virtual void ClearUserAgent(UUID agentID)
        {
            UserProfileData profile = GetUserProfile(agentID, false);
            if (profile == null)
                return;

            profile.CurrentAgent = null;
            UpdateUserProfile(profile, UserProfileFields.None);   // the cached copy; nothing of the account's row changed
        }

        #region CreateAgent

        /// <summary>
        /// Creates and initializes a new user agent - make sure to use CommitAgent when done to submit to the DB
        /// This method is only ever invoked by the User server (not regions).
        /// </summary>
        /// <param name="profile">The users profile</param>
        /// <param name="request">The users loginrequest</param>
        public void CreateAgent(UserProfileData profile, XmlRpcRequest request)
        {
            // m_log.DebugFormat("[USER CACHE]: Creating agent {0} {1}", profile.Name, profile.ID);
            
            UserAgentData agent = new UserAgentData();

            // User connection
            agent.AgentOnline = true;

            if (request.Params.Count > 1)
            {
                if (request.Params[1] != null)
                {
                    IPEndPoint RemoteIPEndPoint = (IPEndPoint)request.Params[1];
                    agent.AgentIP = RemoteIPEndPoint.Address.ToString();
                    agent.AgentPort = (uint)RemoteIPEndPoint.Port;
                }
            }

            // Generate sessions
            byte[] randDataS = new byte[16];
            byte[] randDataSS = new byte[16];
            RandomNumberGenerator.Fill(randDataS);
            RandomNumberGenerator.Fill(randDataSS);

            agent.SecureSessionID = new UUID(randDataSS, 0);
            agent.SessionID = new UUID(randDataS, 0);

            // Profile UUID
            agent.ProfileID = profile.ID;

            // Current location/position/alignment
            if (profile.CurrentAgent != null)
            {
                m_log.InfoFormat("[USER CACHE]: Creating agent {0} {1} at {2} {3} was {4} {5}", profile.Name, profile.ID, Util.RegionHandleToLocationString(profile.CurrentAgent.Handle), profile.CurrentAgent.Position, Util.RegionHandleToLocationString(agent.Handle), agent.Position);
                agent.Region = profile.CurrentAgent.Region;
                agent.Handle = profile.CurrentAgent.Handle;
                agent.Position = profile.CurrentAgent.Position;
                agent.LookAt = profile.CurrentAgent.LookAt;
            }
            else
            {
                m_log.InfoFormat("[USER CACHE]: Creating agent {0} {1} at HOME {2} {3} was {4} {5}", profile.Name, profile.ID, Util.RegionHandleToLocationString(profile.HomeRegion), profile.HomeLocation, Util.RegionHandleToLocationString(agent.Handle), agent.Position);
                agent.Region = profile.HomeRegionID;
                agent.Handle = profile.HomeRegion;
                agent.Position = profile.HomeLocation;
                agent.LookAt = profile.HomeLookAt;
            }

            // What time did the user login?
            agent.LoginTime = Util.UnixTimeSinceEpoch();
            agent.LogoutTime = 0;

            // if (m_caching.IsUserServer)
            //     m_log.WarnFormat("[USER CACHE]: Creating new agent data for {0} SSID={1} at {2} {3}", agent.ProfileID, agent.SecureSessionID, Util.RegionHandleToLocationString(agent.Handle), agent.Position); 

            profile.CurrentAgent = agent;
        }

        // This method is only ever invoked by the User server (not regions).
        public void CreateAgent(UserProfileData profile, OSD request)
        {
            //m_log.DebugFormat("[USER CACHE]: Creating agent {0} {1}", profile.Name, profile.ID);
            
            UserAgentData agent = new UserAgentData();

            // User connection
            agent.AgentOnline = true;

            //if (request.Params.Count > 1)
            //{
            //    IPEndPoint RemoteIPEndPoint = (IPEndPoint)request.Params[1];
            //    agent.AgentIP = RemoteIPEndPoint.Address.ToString();
            //    agent.AgentPort = (uint)RemoteIPEndPoint.Port;
            //}

            // Generate sessions
            byte[] randDataS = new byte[16];
            byte[] randDataSS = new byte[16];
            RandomNumberGenerator.Fill(randDataS);
            RandomNumberGenerator.Fill(randDataSS);

            agent.SecureSessionID = new UUID(randDataSS, 0);
            agent.SessionID = new UUID(randDataS, 0);

            // Profile UUID
            agent.ProfileID = profile.ID;

            // Current location/position/alignment
            if (profile.CurrentAgent != null)
            {
                agent.Region = profile.CurrentAgent.Region;
                agent.Handle = profile.CurrentAgent.Handle;
                agent.Position = profile.CurrentAgent.Position;
                agent.LookAt = profile.CurrentAgent.LookAt;
            }
            else
            {
                agent.Region = profile.HomeRegionID;
                agent.Handle = profile.HomeRegion;
                agent.Position = profile.HomeLocation;
                agent.LookAt = profile.HomeLookAt;
            }

            // What time did the user login?
            agent.LoginTime = Util.UnixTimeSinceEpoch();
            agent.LogoutTime = 0;

            profile.CurrentAgent = agent;
        }

        /// <summary>The agent's row as the database has it now, bypassing every cache. Null when there is no row; a read that fails throws (it is not "no row"). The user server's held-session calls use it.</summary>
        public virtual UserAgentData ReadAgentSession(UUID agent)
        {
            return m_storage.ReadAgentData(agent);
        }

        /// <summary>
        /// Marks <paramref name="session"/> offline and sets its logout time, only while it is still the agent's current session, without writing any other column. True when it matched. Throws when the database could not be written.
        /// The user server's <c>agent_session_ended</c> uses it.
        /// </summary>
        public virtual bool EndAgentSession(UUID agent, UUID session, int logoutTime)
        {
            return EndAgentSession(agent, session, logoutTime, null);
        }

        /// <summary>
        /// <see cref="EndAgentSession(UUID, UUID, int)"/> that also writes where the agent was (<paramref name="place"/>: the region and its handle, the position and the look-at), in the same one statement; a null place writes the
        /// offline mark and the logout time only. The agent's cached row is dropped afterwards, as what this copy remembered of the row is the old one now (the user server forces a read of the agent every time, but the cache is kept honest).
        /// </summary>
        public virtual bool EndAgentSession(UUID agent, UUID session, int logoutTime, AgentLogoffPlace place)
        {
            bool matched = m_storage.EndAgentSession(agent, session, logoutTime, place);

            RemoveAgentData(agent);
            // The login session that ended is the one a browser was signed in from (ADR 0051 decision 10.5): its browsers end with it. Only when the write matched, so a late call for an old session ends nothing.
            if (matched)
                Halcyon.Security.WebSessionEnding.LoginSession(agent, session);
            return matched;
        }

        /// <summary>
        /// Writes where the session's agent is (its region and the region's handle), and marks it online when <paramref name="markOnline"/>, in one conditional statement that matches the session
        /// (<see cref="IUserDataPlugin.UpdateAgentLocation"/>): a login that committed a newer session since the caller read the row, or a late call for an old session, is not touched, and then nothing is written.
        /// True when the session was the agent's current one. Throws when the database could not be written. The agent's cached row is dropped afterwards, as in <see cref="EndAgentSession(UUID, UUID, int, AgentLogoffPlace)"/>.
        /// </summary>
        public virtual bool UpdateAgentLocation(UUID agent, UUID session, UUID region, ulong regionHandle, bool markOnline)
        {
            bool matched = m_storage.UpdateAgentLocation(agent, session, region, regionHandle, markOnline);

            RemoveAgentData(agent);
            return matched;
        }

        /// <summary>What a log-off of a session came to.</summary>
        public enum LogoffOutcome
        {
            /// <summary>The session was the agent's current one and is marked offline.</summary>
            Ended,
            /// <summary>The agent has no row or no such account: nothing was written.</summary>
            NoAgent,
            /// <summary>The session is not the agent's current one (a newer login replaced it): nothing was written.</summary>
            NotCurrent,
            /// <summary>The database could not be written: logged, nothing is known to have changed.</summary>
            Failed,
        }

        /// <summary>
        /// Process a user log-off from a region, of <paramref name="session"/> (<see cref="UUID.Zero"/>: the region named none, a 10.0.x region, and the session of the row as it is read now ends).
        /// Of the agent's row the log-off writes the offline mark, the logout time and where the agent was, in one conditional statement that matches the session (<see cref="EndAgentSession(UUID, UUID, int, AgentLogoffPlace)"/>):
        /// a login that committed a new session since the read, or since the session ended, is not touched, and then nothing at all is written (not the account's last log-in time either). Never throws for a database that
        /// could not be written: it is logged and <see cref="LogoffOutcome.Failed"/>.
        /// </summary>
        public virtual LogoffOutcome LogOffSession(UUID uuid, UUID session, UUID regionid, ulong regionhandle, Vector3 position, Vector3 lookat)
        {
            Halcyon.Framework.Communications.Services.LoginMetrics.Logout();

            UserProfileData userProfile = GetUserProfile(uuid, true);
            if (userProfile == null)
            {
                // A null may be a read that could not be made: ask again where the difference shows, and do not call that "no such account" (the session is not known to be over, and nothing here says it is).
                userProfile = LookUpUserProfile(uuid, true, out bool answered);
                if (userProfile == null && !answered)
                {
                    m_log.Warn("[LOGOUT]: The account of a log-off could not be read; its session was not ended");
                    return LogoffOutcome.Failed;
                }
            }

            if (userProfile == null)
            {
                m_log.Warn("[LOGOUT]: Unknown User logged out");
                return LogoffOutcome.NoAgent;
            }

            UserAgentData userAgent = userProfile.CurrentAgent;
            if (userAgent == null)
            {
                // If currentagent is null, we can't reference it here or the UserServer crashes!
                m_log.Warn("[LOGOUT]: didn't save logout position: " + uuid.ToString());
                return LogoffOutcome.NoAgent;
            }

            // the session the region named, or the one just read: either way the statement below ends that session and no other
            UUID ending = session != UUID.Zero ? session : userAgent.SessionID;
            m_log.WarnFormat("[LOGOFF]: User {0} at {1} {2} was at {3} {4}", userAgent.ProfileID, Util.RegionHandleToLocationString(userAgent.Handle), userAgent.Position, regionhandle, position);

            int logoutTime = Util.UnixTimeSinceEpoch();
            AgentLogoffPlace place = new AgentLogoffPlace { Region = regionid, Handle = regionhandle, Position = position, LookAt = lookat };
            bool matched;
            try
            {
                matched = EndAgentSession(uuid, ending, logoutTime, place);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[LOGOFF]: the session of {0} could not be marked offline: {1}", uuid, e.GetType().Name);
                return LogoffOutcome.Failed;
            }

            if (!matched)
            {
                m_log.DebugFormat("[LOGOFF]: the session ended for {0} is not the agent's current one: nothing written", uuid);
                return LogoffOutcome.NotCurrent;
            }

            // of the account's row a log-off changes only the last log-in time
            userProfile.LastLogin = logoutTime;
            UpdateUserProfile(userProfile, UserProfileFields.LastLogin);
            return LogoffOutcome.Ended;
        }

        /// <summary>
        /// Process a user logoff from a region that names no session (a 10.0.x region): the session of the row as it is read now ends (<see cref="LogOffSession"/>).
        /// </summary>
        /// <param name="uuid"></param>
        /// <param name="regionid"></param>
        /// <param name="regionhandle"></param>
        /// <param name="position"></param>
        /// <param name="lookat"></param>
        public virtual void LogOffUser(UUID uuid, UUID regionid, ulong regionhandle, Vector3 position, Vector3 lookat)
        {
            LogOffSession(uuid, UUID.Zero, regionid, regionhandle, position, lookat);
        }

        /// <summary>
        /// Saves a target agent to the database
        /// This method is only ever invoked by the User server (not regions).
        /// </summary>
        /// <param name="profile">The users profile</param>
        /// <returns>Successful?</returns>
        public virtual bool CommitAgent(ref UserProfileData profile)
        {
            // if (m_caching.IsUserServer) m_log.WarnFormat("[USER CACHE]: CommitAgent: {0} SSID={1} at {2} {3}", profile.ID, profile.CurrentAgent.SecureSessionID, Util.RegionHandleToLocationString(profile.CurrentAgent.Handle), profile.CurrentAgent.Position);

            // TODO: how is this function different from setUserProfile?  -> Add AddUserAgent() here and commit both tables "users" and "agents"
            // TODO: what is the logic should be?
            bool ret = false;
            ret = AddUserAgent(profile.CurrentAgent);
            // Of the account's row, a log-in or log-off changes only the last log-in time.
            ret = ret & UpdateUserProfile(profile, UserProfileFields.LastLogin);
            return ret;
        }

        /// <summary>Process a user log-off from a region that says which session it is (<c>session_id</c> of <c>logout_of_simulator</c>); <see cref="UUID.Zero"/> is a region that does not.</summary>
        public virtual void LogOffUser(UUID uuid, UUID regionid, ulong regionhandle, Vector3 position, Vector3 lookat, UUID session)
        {
            LogOffSession(uuid, session, regionid, regionhandle, position, lookat);
        }

        public void LogOffUser(UUID uuid, UUID regionid, ulong regionhandle, float posx, float posy, float posz)
        {
            LogOffUser(uuid, regionid, regionhandle, new Vector3(posx, posy, posz), new Vector3());
        }

        #endregion

        private Halcyon.Security.PasswordVerifier m_passwords;

        /// <summary>How passwords are verified and stored here (ADR 0021): the process-wide configuration unless a test sets its own.</summary>
        public Halcyon.Security.PasswordVerifier Passwords
        {
            get { return m_passwords ?? Halcyon.Security.PasswordVerifier.Default; }
            set { m_passwords = value; }
        }

        /// <summary>
        /// Checks a password (plain text, or <c>$1$</c> and its md5) against an account and, when the check says the stored form should
        /// change (a first login with the legacy hash, or Argon2id parameters below the configured ones), stores the new form in one
        /// conditional statement. The password columns are read from storage on every call, not from <paramref name="profile"/> (which
        /// may come from the cache); if the row changed between that read and the write (a website reset the password, or another login
        /// upgraded it first) it is read again and checked again, so the answer always reflects what is stored now.
        /// Nothing logged here contains a password, a hash, a salt or a placeholder.
        /// </summary>
        public bool AuthenticatePassword(UserProfileData profile, string supplied, out Halcyon.Security.PasswordOutcome outcome)
        {
            Halcyon.Security.PasswordVerifier verifier = Passwords;
            UserProfileData previous = null;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                // The password columns are always read from storage, never taken from the profile the caller has: that one comes from a
                // cache that lives for minutes (GetUserProfile's forceRefresh does not bypass it), and a website's password reset or
                // block must take effect at the next login, not at the next expiry.
                // A read that fails throws (AccountLookupFailedException): it is no wrong password, and the login says so and counts nothing.
                UserProfileData current = ReadFromStorage(profile.ID);
                if (current == null)
                {
                    outcome = Halcyon.Security.PasswordOutcome.Rejected;
                    return false;
                }

                CopyPasswordColumns(current, profile);

                if (previous != null && SamePasswordColumns(previous, current))
                {
                    // The password was right and is still what is stored; only the improvement could not be saved, and the next login tries again.
                    m_log.WarnFormat("[LOGIN]: Could not store the improved password hash of {0} {1}; the login goes ahead.", profile.FirstName, profile.SurName);
                    outcome = Halcyon.Security.PasswordOutcome.Accepted;
                    return true;
                }

                Halcyon.Security.PasswordCheck check = verifier.Check(current, supplied);
                outcome = check.Outcome;

                if (outcome == Halcyon.Security.PasswordOutcome.LegacyDenied)
                {
                    m_log.WarnFormat("[LOGIN]: Refusing {0} {1}: the account has only a legacy password hash and legacy_password_hashes is 'deny'; its password must be reset.",
                        profile.FirstName, profile.SurName);
                }

                if (!check.Accepted)
                    return false;
                if (check.Action == Halcyon.Security.PasswordStorageAction.None)
                    return true;

                bool upgrade = check.Action == Halcyon.Security.PasswordStorageAction.UpgradeLegacy;
                bool stored = upgrade
                    ? m_storage.UpgradeLegacyPassword(current.ID, check.ExpectedLegacyHash, check.NewPhc, check.Placeholder)
                    : m_storage.ReplaceArgon2Hash(current.ID, check.ExpectedPhc, check.NewPhc);

                if (stored)
                {
                    if (upgrade)
                    {
                        profile.PasswordHash = check.Placeholder;
                        profile.PasswordMarker = check.Placeholder;
                        profile.PasswordScheme = 1;
                    }
                    profile.PasswordHash2 = check.NewPhc;

                    m_log.InfoFormat("[LOGIN]: Stored the {0} password hash of {1} {2}.",
                        upgrade ? "Argon2id" : "stronger Argon2id", profile.FirstName, profile.SurName);
                    return true;
                }

                // Nothing matched: the row changed since it was read (a website's reset, or another login's upgrade). Read it again.
                previous = current;
            }

            outcome = Halcyon.Security.PasswordOutcome.Rejected;
            return false;
        }

        private static void CopyPasswordColumns(UserProfileData from, UserProfileData to)
        {
            to.PasswordHash = from.PasswordHash;
            to.PasswordSalt = from.PasswordSalt;
            to.PasswordHash2 = from.PasswordHash2;
            to.PasswordScheme = from.PasswordScheme;
            to.PasswordMarker = from.PasswordMarker;
        }

        private static bool SamePasswordColumns(UserProfileData a, UserProfileData b)
        {
            return a.PasswordHash == b.PasswordHash && a.PasswordSalt == b.PasswordSalt && a.PasswordHash2 == b.PasswordHash2
                && a.PasswordScheme == b.PasswordScheme && a.PasswordMarker == b.PasswordMarker;
        }

        /// <summary>
        /// The account as storage has it now, past every cache (<see cref="GetUserProfile(UUID, bool)"/> answers from a cache that
        /// lives for minutes even when forced): for a decision that must see a change at once, such as the god level the admin
        /// API's login copies into a token. Null when there is no such account; a read that could not be made throws <see cref="AccountLookupFailedException"/>, never the null of a missing account.
        /// </summary>
        public virtual UserProfileData GetUserProfileFromStorage(UUID uuid)
        {
            return uuid == UUID.Zero ? null : ReadFromStorage(uuid);
        }

        /// <summary>The account's row from storage, a read that could not be made thrown as <see cref="AccountLookupFailedException"/> (logged once, with the type of the failure and never a statement's text).</summary>
        private UserProfileData ReadFromStorage(UUID uuid)
        {
            try
            {
                return m_storage.ReadUserProfileData(uuid);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[USER PROFILES]: the lookup of account {0} was not answered ({1}: {2})", uuid, e.GetType().Name, e.Message);
                throw new AccountLookupFailedException(e);
            }
        }

        /// <summary>A login for a name that does not exist: spends the time a real check would (ADR 0021 point 8).</summary>
        public void AuthenticateUnknownAccount()
        {
            Passwords.CheckUnknownAccount();
        }

        /// <summary>How many accounts are in each state of the password migration.</summary>
        public Halcyon.Security.PasswordStats GetPasswordStats()
        {
            return m_storage.GetPasswordStats();
        }

        /// <summary>
        /// Add a new user
        /// </summary>
        /// <param name="firstName">first name</param>
        /// <param name="lastName">last name</param>
        /// <param name="password">password</param>
        /// <param name="email">email</param>
        /// <param name="regX">location X</param>
        /// <param name="regY">location Y</param>
        /// <returns>The UUID of the created user profile.  On failure, returns UUID.Zero</returns>
        public virtual UUID AddUser(string firstName, string lastName, string password, string email, uint regX, uint regY)
        {
            return AddUser(firstName, lastName, password, email, regX, regY, UUID.Random());
        }

        /// <summary>
        /// Add a new user
        /// </summary>
        /// <param name="firstName">first name</param>
        /// <param name="lastName">last name</param>
        /// <param name="password">password</param>
        /// <param name="email">email</param>
        /// <param name="regX">location X</param>
        /// <param name="regY">location Y</param>
        /// <param name="uuid">UUID of avatar.</param>
        /// <returns>The UUID of the created user profile.  On failure, returns UUID.Zero</returns>
        public virtual UUID AddUser(string firstName, string lastName, string password, string email, uint regX, uint regY, UUID uuid)
        {
            return AddUser(firstName, lastName, password, email, regX, regY, uuid, out bool _);
        }

        /// <summary>
        /// Add a new user, and say whether its starting inventory was created.
        /// </summary>
        /// <param name="inventoryCreated">False when the account exists but its inventory could not be created.</param>
        /// <returns>The UUID of the created user profile (also when only its inventory could not be created).  On failure, returns UUID.Zero</returns>
        public UUID AddUser(string firstName, string lastName, string password, string email, uint regX, uint regY, UUID uuid, out bool inventoryCreated)
        {
            return AddUser(firstName, lastName, password, email, regX, regY, uuid, false, out inventoryCreated, out _);
        }

        /// <summary>
        /// The look-alike policy of the account names, set by the process that makes accounts (the user server). Null: no check and no skeleton recorded (a test, a tool). Every way of making
        /// an account arrives in <see cref="AddUser(string, string, string, string, uint, uint, UUID, bool, out bool, out NameVerdict)"/>, so the check is made there and the claim is the account's from the moment it is made.
        /// </summary>
        public NameGuard Names { get; set; }

        /// <summary>
        /// Adds a user: <paramref name="refusal"/> is why a name was refused when <see cref="UUID.Zero"/> comes back for a name the look-alike policy (<see cref="Names"/>) refused (a look-alike of an account's user name, or a
        /// reserved pattern unless <paramref name="allowReservedName"/>, which the caller may only pass when it holds the override). The skeleton is recorded in the same step as the check, so two look-alikes made at once cannot both
        /// be made; it is released again when the account could not be stored.
        /// </summary>
        public virtual UUID AddUser(string firstName, string lastName, string password, string email, uint regX, uint regY, UUID uuid, bool allowReservedName, out bool inventoryCreated, out NameVerdict refusal)
        {
            inventoryCreated = false;
            refusal = NameVerdict.Allowed;
            // A name that could not be looked up is never free: the lookup throws AccountLookupFailedException and nothing is made.
            UserProfileData userProf = ReadUserProfile(firstName, lastName, false);
            if (userProf != null)
            {
                m_log.Error("[USERSTORAGE]: Not creating user. User already exists ");
                return UUID.Zero;
            }

            NameGuard names = Names;
            bool claimed = false;
            if (names != null)
            {
                NameVerdict verdict;
                try
                {
                    verdict = names.Admit(NameSet.Account, AccountRules.CanonicalUserName(firstName, lastName), uuid.ToString(), allowReservedName);
                }
                catch (Exception e)
                {
                    // The name tables cannot be used (core upgrade 20 has not been run, or the database is away): no account is made rather than one the policy could not check, and the caller sees the failure
                    // every account that could not be stored gets. The hint is the group path's; the exception's type, never its message (it may quote a statement), and no name.
                    m_log.ErrorFormat("[USERSTORAGE]: The look-alike check of a new account name failed ({0}); the account was not created. Run hc-database --upgrade --type core (core upgrade 20), or set [NamePolicy] Confusables = off", e.GetType().Name);
                    return UUID.Zero;
                }

                if (names.Refuses(verdict))
                {
                    refusal = verdict;
                    return UUID.Zero;
                }

                claimed = names.Mode != ConfusablesMode.Off;
            }

            try
            {
                return CreateAccount(firstName, lastName, password, email, regX, regY, uuid, out inventoryCreated, names, claimed);
            }
            catch (Exception e) when (!(e is AccountLookupFailedException))
            {
                // The release may fail too (the database is away): that must not replace the exception that made it necessary.
                // Not for a row that could not be read back: it may exist, and then its claim is its own.
                if (claimed)
                    ReleaseClaim(names, uuid);
                throw;
            }
        }

        /// <summary>
        /// Forgets the skeleton keys a creation that did not finish had claimed. A failure to do it is logged (the type only) and never thrown: the key then reads as a look-alike of an account nobody has until an operator
        /// frees it (<c>halcyon-admin names orphans</c>, <c>names release</c>), which is better than losing the failure that made the release necessary.
        /// </summary>
        private void ReleaseClaim(NameGuard names, UUID uuid)
        {
            try
            {
                names.Release(NameSet.Account, uuid.ToString());
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[USERSTORAGE]: The look-alike key of the new account {0} could not be released ({1}); it stays and makes a look-alike of the name unavailable until halcyon-admin names orphans lists it and names release frees it", uuid, e.GetType().Name);
            }
        }

        private UUID CreateAccount(string firstName, string lastName, string password, string email, uint regX, uint regY, UUID uuid, out bool inventoryCreated, NameGuard names, bool claimed)
        {
            inventoryCreated = false;
            UserProfileData userProf;

            UserProfileData user = new UserProfileData();
            user.HomeLocation = new Vector3(128, 128, 100);
            user.ID = uuid;
            user.FirstName = firstName;
            user.SurName = lastName;
            // Argon2id from the start, with a placeholder in the old column and no salt (ADR 0021): nothing here writes the MD5 formula.
            Passwords.HashNewPassword(password, out string phc, out string placeholder);
            user.PasswordHash = placeholder;
            user.PasswordSalt = String.Empty;
            user.PasswordHash2 = phc;
            user.PasswordScheme = 1;
            user.PasswordMarker = placeholder;
            user.Created = Util.UnixTimeSinceEpoch();
            user.HomeLookAt = new Vector3(100, 100, 100);
            user.HomeRegionX = regX;
            user.HomeRegionY = regY;
            user.Email = email;

            m_storage.AddUser(user);

            // Whether the row was stored is read back. A read that could not be made says nothing of it: the row may exist, so its name stays claimed (halcyon-admin names orphans lists a claim
            // that turns out to have no account) and the caller is told the creation failed, never that nothing was stored.
            userProf = ReadUserProfile(uuid, false);
            if (userProf == null)
            {
                // The row was not stored: the name is not taken, so its skeleton is not either.
                if (claimed)
                    ReleaseClaim(names, uuid);
                return UUID.Zero;
            }
            else
            {
                // The account row exists: its id is the answer even when its inventory could not be made (a retry would be
                // refused, the name being taken). Its first login builds the inventory (InventoryAccountMaintenance.RepairRoot).
                inventoryCreated = CreateInventorySkel(userProf);
                return userProf.ID;
            }
        }

        private bool CreateInventorySkel(UserProfileData userProf)
        {
            InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
            IInventoryStorage storage = inventorySelect.GetProvider();

            // The root first, then what hangs off it: the one definition of the skeleton (InventorySkeleton).
            List<InventoryFolderBase> skeleton = InventorySkeleton.Create(userProf.ID);
            try
            {
                foreach (InventoryFolderBase folder in skeleton)
                {
                    storage.CreateFolder(folder);
                }
            }
            catch (InventoryStorageException)
            {
                // A skeleton that stops half-way is a half-applied inventory (the login's repair would not add the original
                // folders to it). One transaction removes the whole partial tree under the root, so the next login finds an
                // account with no folders and builds a complete skeleton.
                m_log.ErrorFormat("[USERSTORAGE]: The inventory of the new account {0} was not created: the account exists and its first login will build the inventory", userProf.ID);
                try
                {
                    storage.PurgeFolder(skeleton[0]);
                }
                catch (InventoryStorageException)
                {
                    m_log.ErrorFormat("[USERSTORAGE]: The part of the inventory of account {0} that was created could not be removed", userProf.ID);
                }
                return false;
            }

            // The account is dressed once, here, where every way of making an account arrives (the admin API, the console's create and ensure
            // user): a failure of the outfit is its own warning and leaves an undressed account, never an account without an inventory.
            // The first read is a pre-check that expects no appearance, so it asks quietly; a stored one is then read as ever.
            DefaultOutfit?.Apply(userProf.ID, storage, id => m_storage.HasUserAppearance(id) ? m_storage.GetUserAppearance(id) : null, m_storage.UpdateUserAppearance);
            return true;
        }

        /// <summary>
        /// The outfit a new account is dressed in (<c>[Library] default_outfit</c>); null dresses none. Set by the process
        /// that makes accounts (the user server) before it makes any; an existing account is never touched.
        /// </summary>
        public DefaultOutfit DefaultOutfit { get; set; }

        /// <summary>
        /// The second factor's tables, set by the user server while two-factor login is on (null otherwise, and the tables are not looked at): a password change forgets the account's remembered computers (L4 of the C5
        /// review), so that "I changed my password" also ends the standing passes a stolen computer holds.
        /// </summary>
        public Halcyon.Data.MySQL.AccountTwoFactorStore TwoFactorStore { get; set; }

        /// <summary>
        /// Reset a user password.
        /// </summary>
        /// <param name="firstName"></param>
        /// <param name="lastName"></param>
        /// <param name="newPassword"></param>
        /// <returns>true if the update was successful, false otherwise</returns>
        public virtual bool ResetUserPassword(string firstName, string lastName, string newPassword)
        {
            UserProfileData profile = GetUserProfile(firstName, lastName);

            if (null == profile)
            {
                m_log.ErrorFormat("[USER CACHE]: Could not find user {0} {1}", firstName, lastName);
                return false;
            }

            return ResetUserPassword(profile, newPassword);
        }

        /// <summary>
        /// Resets the password of the account with this id: the same one path as <see cref="ResetUserPassword(string, string, string)"/> (the web login key cleared with the password, the account's admin tokens and
        /// browser sessions ended), for the caller that has the account's id and not its name (the account page's password change, ADR 0051 decision 11). False when there is no such account or the store did not take it.
        /// </summary>
        public virtual bool ResetUserPassword(UUID account, string newPassword)
        {
            UserProfileData profile = GetUserProfile(account, false);

            if (null == profile)
            {
                m_log.ErrorFormat("[USER CACHE]: Could not find user {0}", account);
                return false;
            }

            return ResetUserPassword(profile, newPassword);
        }

        private bool ResetUserPassword(UserProfileData profile, string newPassword)
        {
            string firstName = profile.FirstName;
            string lastName = profile.SurName;
            Passwords.HashNewPassword(newPassword, out string phc, out string placeholder);

            // Unconditional, and all five columns at once: a password an operator sets replaces whatever is there, including a
            // website's. The salt is cleared because nothing reads it for an upgraded account but the blocked-account test.
            if (!m_storage.SetUserPassword(profile.ID, placeholder, String.Empty, phc, 1, placeholder))
            {
                m_log.ErrorFormat("[USER CACHE]: Could not store the new password of {0} {1}", firstName, lastName);
                return false;
            }

            profile.PasswordHash = placeholder;
            profile.PasswordSalt = String.Empty;
            profile.PasswordHash2 = phc;
            profile.PasswordScheme = 1;
            profile.PasswordMarker = placeholder;
            profile.WebLoginKey = UUID.Zero;   // the storage call cleared the stored key with the password; the copy in the cache agrees

            // Whoever held the old password may hold a token from it: a reset ends those too.
            Halcyon.Security.PrincipalInvalidation.User(profile.ID, "password reset");
            Halcyon.Security.WebSessionEnding.Account(profile.ID, "password reset");
            ForgetRememberedComputers(profile.ID);
            return true;
        }

        // A remembered computer is a pass given under the old password: after a change it asks the code again. The password is stored by now, so a store that fails does not undo the change; it is said in the log, by type.
        private void ForgetRememberedComputers(UUID account)
        {
            Halcyon.Data.MySQL.AccountTwoFactorStore store = TwoFactorStore;
            if (store == null)
                return;

            try
            {
                store.ForgetComputers(account.Guid);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[USER CACHE]: The remembered computers of {0} could not be forgotten after a password change ({1}): they stand until they lapse or the resident forgets them.", account, e.GetType().Name);
            }
        }

        public abstract UserProfileData SetupMasterUser(string firstName, string lastName);
        public abstract UserProfileData SetupMasterUser(string firstName, string lastName, string password);
        public abstract UserProfileData SetupMasterUser(UUID uuid);

        /// <summary>
        /// Add an agent using data plugins.
        /// </summary>
        /// <param name="agent">The agent data to be added</param>
        /// <returns>
        /// true if at least one plugin added the user agent.  false if no plugin successfully added the agent
        /// </returns>
        public virtual bool AddUserAgent(UserAgentData agent)
        {
            if (m_caching.CacheAgents)
            {
                lock (m_agentDataByUUID)
                {
                    UUID uuid = agent.ProfileID;

                    TimestampedItem<UserAgentData> timedItem = null;
                    if (m_agentDataByUUID.TryGetValue(uuid, out timedItem))
                        m_agentDataByUUID.Remove(uuid);

                    // Must also add the updated record to the cache, inside the lock, or risk
                    // a race condition with other threads refreshing the cache from the database 
                    // before plugin.AddNewUserAgent below has finished committing the change.
                    m_agentDataByUUID.Add(uuid, new TimestampedItem<UserAgentData>(agent, m_caching.Clock));
                }
            }

            return m_storage.AddNewUserAgent(agent);
        }

        /// <summary>
        /// Get avatar appearance information
        /// </summary>
        /// <param name="uuid"></param>
        /// <returns></returns>
        public virtual AvatarAppearance GetUserAppearance(UUID uuid)
        {
            return m_storage.GetUserAppearance(uuid);
        }

        /// <summary>
        /// Get bot outfit
        /// </summary>
        /// <param name="user"></param>
        /// <returns></returns>
        public virtual AvatarAppearance GetBotOutfit(UUID uuid, string outfitName)
        {
            return m_storage.GetBotOutfit(uuid, outfitName);
        }

        public virtual void UpdateUserAppearance(UUID uuid, AvatarAppearance appearance)
        {
            m_storage.UpdateUserAppearance(uuid, appearance);
        }

        public virtual BotOutfitStoreResult AddOrUpdateBotOutfit(UUID uuid, string outfitName, AvatarAppearance appearance, int maxOutfits)
        {
            return m_storage.AddOrUpdateBotOutfit(uuid, outfitName, appearance, maxOutfits);
        }

        public virtual void RemoveBotOutfit(UUID uuid, string outfitName)
        {
            m_storage.RemoveBotOutfit(uuid, outfitName);
        }

        public virtual List<string> GetBotOutfitsByOwner(UUID uuid)
        {
            return m_storage.GetBotOutfitsByOwner(uuid);
        }

        #region IAuthentication

        protected Dictionary<UUID, List<string>> m_userKeys = new Dictionary<UUID, List<string>>();

        /// <summary>
        /// This generates authorization keys in the form
        /// http://userserver/uuid
        /// after verifying that the caller is, indeed, authorized to request a key
        /// </summary>
        /// <param name="url">URL of the user server</param>
        /// <param name="userID">The user ID requesting the new key</param>
        /// <param name="authToken">The original authorization token for that user, obtained during login</param>
        /// <returns></returns>
        public string GetNewKey(string url, UUID userID, UUID authToken)
        {
            UserProfileData profile = GetUserProfile(userID);
            string newKey = String.Empty;
            if (!url.EndsWith("/", StringComparison.Ordinal))
                url = url + "/";

            if (profile != null)
            {
                // I'm overloading webloginkey for this, so that no changes are needed in the DB
                // The uses of webloginkey are fairly mutually exclusive
                
                if (profile.WebLoginKey.Equals(authToken))
                {
                    newKey = UUID.Random().ToString();
                    List<string> keys;
                    lock (m_userKeys)
                    {
                        if (m_userKeys.ContainsKey(userID))
                        {
                            keys = m_userKeys[userID];
                        }
                        else
                        {
                            keys = new List<string>();
                            m_userKeys.Add(userID, keys);
                        }
                        keys.Add(newKey);
                    }
                    m_log.InfoFormat("[USER AUTH]: Successfully generated new auth key for user {0}", userID);
                }
                else
                    m_log.Warn("[USER AUTH]: Unauthorized key generation request. Denying new key.");
                 
            }
            else
                m_log.Warn("[USER AUTH]: User not found.");

            return url + newKey;
        }

        /// <summary>
        /// This verifies the uuid portion of the key given out by GenerateKey
        /// </summary>
        /// <param name="userID"></param>
        /// <param name="key"></param>
        /// <returns></returns>
        public bool VerifyKey(UUID userID, string key)
        {
            lock (m_userKeys)
            {
                if (m_userKeys.ContainsKey(userID))
                {
                    List<string> keys = m_userKeys[userID];
                    if (keys.Contains(key))
                    {
                        // Keys are one-time only, so remove it
                        keys.Remove(key);
                        return true;
                    }
                    return false;
                }
                else
                    return false;
            }
        }
        
        /// <summary>
        /// Tells the user server that this region holds an avatar whose viewer is late (<c>agent_held</c>, ADR 0048 point 5). The user server of a grid keeps the list; the base class has none to tell
        /// (a test double, a stand-alone profile manager): no answer.
        /// </summary>
        public virtual HeldListing ReportHeld(UUID agent, UUID session, ulong regionHandle, TimeSpan timeLeft)
        {
            return HeldListing.NoAnswer;
        }

        /// <summary>Tells the user server that a held session ended in this region (<c>agent_session_ended</c>, ADR 0048 point 6). False when it was not told.</summary>
        public virtual bool ReportHeldSessionEnded(UUID agent, UUID session, ulong regionHandle, string message)
        {
            return false;
        }

        public virtual bool VerifySession(UUID userID, UUID sessionID)
        {
            UserProfileData userProfile = GetUserProfile(userID);

            if (userProfile != null && userProfile.CurrentAgent != null)
            {
                // Never the session ids: a session id is a credential (docs/security.md, "What is never logged").
                m_log.DebugFormat("[USER AUTH]: Verifying a session for {0}", userID);
                if (userProfile.CurrentAgent != null)
                {
                    if (userProfile.CurrentAgent.SessionID == sessionID)
                    {
                        return true;
                    }
                }
            }
            
            return false;
        }

        #endregion

        #region IUserService Members


        public void SaveUserPreferences(UserPreferencesData userPrefs)
        {
            m_storage.SaveUserPreferences(userPrefs);
        }

        public UserPreferencesData RetrieveUserPreferences(UUID uuid)
        {
            return m_storage.RetrieveUserPreferences(uuid);
        }

        #endregion

        #region IAvatarService - Cached baked textures

        public virtual List<CachedAgentArgs> GetCachedBakedTextures(List<CachedAgentArgs> request)
        {
            return m_storage.GetCachedBakedTextures(request);
        }

        public virtual void SetCachedBakedTextures(Dictionary<UUID, UUID> request)
        {
            m_storage.SetCachedBakedTextures(request);
        }

        #endregion

        #region - Level 2 user profile cache

        public CachedUserInfo GetUserDetails(string fname, string lname)
        {
            string name = fname.Trim() + " " + lname.Trim();

            lock (m_userInfoLock)
            {
                if (m_userInfoByName.ContainsKey(name))
                {
                    return m_userInfoByName[name];
                }
            }

            UserProfileData userProfile = GetUserProfile(fname, lname);
            if (userProfile != null)
            {
                return AddToUserInfoCache(userProfile);
            }
            else
            {
                return null;
            }
        }

        /// <summary>
        /// Get details of the given user.  This is the old CachedUserInfo interface.
        /// </summary>
        /// If the user isn't in cache then the user is requested from the profile service.  
        /// <param name="userID"></param>
        /// <returns>null if no user details are found</returns>
        public CachedUserInfo GetUserDetails(UUID uuid)
        {
            return GetUserInfo(uuid);
        }

        /// <summary>
        /// Preloads User data into the region cache. Modules may use this service to add non-standard clients
        /// </summary>
        /// <param name="userData"></param>
        public void PreloadUserCache(UserProfileData userData)
        {
            AddToUserInfoCache(userData);
        }

        /// <summary>
        /// A new user has moved into a region in this instance so retrieve their profile from the user service.
        /// </summary>
        /// 
        /// It isn't strictly necessary to make this call since user data can be lazily requested later on.  However, 
        /// it might be helpful in order to avoid an initial response delay later on
        /// 
        /// <param name="uuid"></param>
        public void CacheUser(UUID uuid)
        {
            if (uuid == UUID.Zero)
                return;

            //m_log.DebugFormat("[USER CACHE]: Adding user profile for {0}", userID);
            GetUserDetails(uuid);
        }

        /// <summary>
        /// Remove this user's profile cache.
        /// </summary>
        /// <param name="uuid"></param>
        /// <returns>true if the user was successfully removed, false otherwise</returns>
        public bool UncacheUser(UUID uuid)
        {
            return RemoveFromUserInfoCache(uuid);
        }

        // Add and remove of local user profiles is more a migration from one list to the other, if already available.
        public void MakeLocalUser(UUID uuid)
        {
            // Because profile changes can be made outside of the region the user is in (e.g. partnering), 
            // we'll provide a way for users to force a profile refetch to the current region.
            // We'll for an refresh of the user's profile when they enter or leave a region.

            UserProfileData profile = null;

            lock (m_userDataLock)
            {
                if (m_localUser.ContainsKey(uuid))
                    return; // nothing to do

                profile = TryGetUserProfile(uuid, true);

                // This is the same code as below but is included here so that it's inside one atomic run with the lock.
                if (profile != null)
                {
                    RemoveUserData(uuid);

                    m_localUser[uuid] = profile;
                    m_userByName[DictName(profile.Name)] = profile.ID;
                }
            }
            if (profile != null)
            {
                // we're all done here
                // m_log.DebugFormat("[USER CACHE]: Converted cache profile to local user for: {0} {1}", uuid, profile.Name);
                return;
            }

            // Wasn't already in the cache somewhere, fetch and add it.
            profile = GetUserProfile(uuid, false);

            // Now deal with the cached local profile storage.
            lock (m_userInfoLock)
            {
                if (profile == null)
                {
                    m_log.WarnFormat("[USER CACHE]: Could not fetch profile for: {0}", uuid);
                    return;
                }

                RemoveUserData(uuid);

                m_localUser[uuid] = profile;
                m_userByName[DictName(profile.Name)] = profile.ID;

            }

            // m_log.DebugFormat("[USER CACHE]: Added profile to local user cache for: {0} {1}", uuid, profile.Name);
        }

        public void UnmakeLocalUser(UUID uuid)
        {
            // Because profile changes can be made outside of the region the user is in (e.g. partnering), 
            // we'll provide a way for users to force a profile refetch to the current region.
            // We'll for an refresh of the user's profile when they enter or leave a region.

            UserProfileData profile = null;

            lock (m_userDataLock)
            {
                if (!m_localUser.ContainsKey(uuid))
                    return; // nothing to do

                profile = TryGetUserProfile(uuid, true);
                if (profile != null)
                {
                    RemoveUserData(uuid);
                    ReplaceUserData(profile);
                }
            }

            // if (profile != null) m_log.DebugFormat("[USER CACHE]: Converted cache profile from local user to normal user for: {0} {1}", uuid, profile.Name);
        }

        #endregion
    }
}
