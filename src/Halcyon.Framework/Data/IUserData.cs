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
using LibreMetaverse;
using Halcyon.Framework;

namespace Halcyon.Data
{
    /// <summary>
    /// An interface for connecting to user storage servers.
    /// </summary>
    public interface IUserDataPlugin
    {
        /// <summary>
        /// Returns a user profile from a database via their UUID
        /// </summary>
        /// <param name="user">The user's UUID</param>
        /// <returns>The user data profile.  Returns null if no user is found</returns>
        UserProfileData GetUserByUUID(UUID user);

        /// <summary>
        /// Returns a user profile via the user's UUID, and tells "there is no such account" from "the store could not be asked": null when the store (or the user server) says there is no such account, and an
        /// exception when the lookup could not be made or was not answered. <see cref="GetUserByUUID"/> says null to both. A plugin that cannot tell the two apart does not support this (the default), and no
        /// caller then takes a null for a no.
        /// </summary>
        UserProfileData ReadUserByUUID(UUID user)
        {
            throw new NotSupportedException(GetType().Name + " cannot tell a missing account from a lookup that failed");
        }

        /// <summary>
        /// Returns a user profile by the account's first and last name, telling "there is no such account" from "the store could not be asked" as <see cref="ReadUserByUUID"/> does: null when the store (or the user server)
        /// says there is no such account, an exception when the lookup could not be made or was not answered. <see cref="GetUserByName"/> says null to both.
        /// </summary>
        UserProfileData ReadUserByName(string fname, string lname)
        {
            throw new NotSupportedException(GetType().Name + " cannot tell a missing account from a lookup that failed");
        }

        /// <summary>
        /// The key a login throttle counts a name that is no account's by: equal for exactly the spellings of a first and last name that the user table compares as one (its collation's weight string of each name
        /// column), null when this plugin cannot compute one (the default), and an exception when it could and the call failed. The caller falls back to <c>NameFold</c> on either.
        /// </summary>
        string ReadNameKey(string fname, string lname)
        {
            return null;
        }

        /// <summary>
        /// <see cref="GeneratePickerResults"/>, but a search that could not be made throws: an empty list is only ever a search that found nothing. A plugin that cannot tell the two apart does not support this (the default).
        /// </summary>
        List<AvatarPickerAvatar> ReadPickerResults(UUID queryID, string query)
        {
            throw new NotSupportedException(GetType().Name + " cannot tell a search that found nothing from one that failed");
        }

        //UserInterestsData GetUserInterests(UUID user);
        /// <summary>
        /// Returns a users profile by searching their username parts
        /// </summary>
        /// <param name="fname">Account firstname</param>
        /// <param name="lname">Account lastname</param>
        /// <returns>The user data profile.  Null if no user is found</returns>
        UserProfileData GetUserByName(string fname, string lname);
        
        /// <summary>
        /// Get a user from a given uri.
        /// </summary>  
        /// <param name="uri"></param>
        /// <returns>The user data profile.  Null if no user is found.</returns>
        UserProfileData GetUserByUri(Uri uri);

        /// <summary>
        /// Returns a list of UUIDs firstnames and lastnames that match string query entered into the avatar picker.
        /// </summary>
        /// <param name="queryID">ID associated with the user's query. This must match what the client sent</param>
        /// <param name="query">The filtered contents of the search box when the user hit search.</param>
        /// <returns>A list of user details.  If there are no results than either an empty list or null</returns>
        List<AvatarPickerAvatar> GeneratePickerResults(UUID queryID, string query);

        /// <summary>
        /// Returns the current agent for a user searching by it's UUID
        /// </summary>
        /// <param name="user">The users UUID</param>
        /// <returns>The current agent session.  Null if no session was found</returns>
        UserAgentData GetAgentByUUID(UUID user);

        /// <summary>
        /// The same row as <see cref="GetAgentByUUID"/>, but a read that fails (the database cannot be reached, a query that throws) throws and is never taken for "no row": the user server's held-session calls must not
        /// answer that a session is over because a read failed.
        /// </summary>
        /// <returns>The agent's row; null only when the table has no row for the agent</returns>
        UserAgentData ReadAgentByUUID(UUID user);

        /// <summary>
        /// Marks one session offline and sets its logout time, in one statement that matches the session id as well as the agent: <c>UPDATE agents SET agentOnline = 0, logoutTime = ? WHERE UUID = ? AND sessionID = ?</c>.
        /// A login that has made a newer session in the meantime is not touched. Throws when the statement could not be run.
        /// </summary>
        /// <returns>True when a row matched (the session was the agent's current one); false when none did</returns>
        bool EndAgentSession(UUID user, UUID session, int logoutTime);

        /// <summary>
        /// <see cref="EndAgentSession(UUID, UUID, int)"/> that also writes where the agent was (<paramref name="place"/>: the region and its handle, the position and the look-at) and the login history's last region, in the
        /// same one statement, so a log-off from a region writes its columns and nothing else of the row. A null <paramref name="place"/> writes the offline mark and the logout time only.
        /// </summary>
        bool EndAgentSession(UUID user, UUID session, int logoutTime, AgentLogoffPlace place);

        /// <summary>
        /// Writes where a session's agent is (<c>currentRegion</c> and <c>currentHandle</c>, and <c>agentOnline = 1</c> when <paramref name="markOnline"/>) in one statement that matches the session id as well as the
        /// agent: <c>UPDATE agents SET ... WHERE UUID = ? AND sessionID = ?</c>. No other column is written, and a login that has made a newer session in the meantime is not touched. Throws when the statement could
        /// not be run.
        /// </summary>
        /// <returns>True when a row matched (the session was the agent's current one); false when none did</returns>
        bool UpdateAgentLocation(UUID user, UUID session, UUID region, ulong regionHandle, bool markOnline);

        /// <summary>
        /// Returns the current session agent for a user searching by username
        /// </summary>
        /// <param name="name">The users account name</param>
        /// <returns>The current agent session</returns>
        UserAgentData GetAgentByName(string name);

        /// <summary>
        /// Returns the current session agent for a user searching by username parts
        /// </summary>
        /// <param name="fname">The users first account name</param>
        /// <param name="lname">The users account surname</param>
        /// <returns>The current agent session</returns>
        UserAgentData GetAgentByName(string fname, string lname);

        /// <summary>
        /// Stores new web-login key for user during web page login
        /// </summary>
        /// <param name="webLoginKey"></param>
       
        void StoreWebLoginKey(UUID agentID, UUID webLoginKey);
        
        /// <summary>
        /// Adds a new User profile to the database
        /// </summary>
        /// <param name="user">UserProfile to add</param>
        void AddNewUserProfile(UserProfileData user);

        /// <summary>
        /// Writes the named columns of an existing account's row from <paramref name="user"/>, and no other: the rest of the copy may be older
        /// than what is stored (<see cref="UserProfileFields"/>).
        /// </summary>
        bool UpdateUserProfile(UserProfileData user, UserProfileFields fields);

        /// <summary>
        /// Sets an account's password: all five password columns in one statement, unconditionally (a new password from an operator
        /// or an account API). <see cref="UpdateUserProfile"/> never writes them.
        /// </summary>
        bool SetUserPassword(UUID user, string passwordHash, string passwordSalt, string passwordHash2, int passwordScheme, string passwordMarker);

        /// <summary>
        /// Stores Argon2id for an account that logged in with its legacy hash: one UPDATE that sets passwordHash2, passwordScheme,
        /// passwordMarker and passwordHash (to the same placeholder) <b>only while passwordHash is still the legacy hash that was
        /// verified</b>, so that a website's password reset in between is not overwritten.
        /// </summary>
        /// <returns>false when no row matched: the password changed under the caller, who should read the account again</returns>
        bool UpgradeLegacyPassword(UUID user, string expectedLegacyHash, string passwordHash2, string placeholder);

        /// <summary>Replaces an Argon2id hash with a stronger one, only while the stored one is still <paramref name="expectedHash2"/> and still current.</summary>
        bool ReplaceArgon2Hash(UUID user, string expectedHash2, string newHash2);

        /// <summary>Counts the accounts in each state of the password migration.</summary>
        Halcyon.Security.PasswordStats GetPasswordStats();

        //bool UpdateUserInterests(UserInterestsData user);

        /// <summary>
        /// Adds a new agent to the database
        /// </summary>
        /// <param name="agent">The agent to add</param>
        void AddNewUserAgent(UserAgentData agent);

        /// <summary>
        /// Adds a new friend to the database for XUser
        /// </summary>
        /// <param name="friendlistowner">The agent that who's friends list is being added to</param>
        /// <param name="friend">The agent that being added to the friends list of the friends list owner</param>
        /// <param name="perms">A uint bit vector for set perms that the friend being added has; 0 = none, 1=This friend can see when they sign on, 2 = map, 4 edit objects </param>
        void AddNewUserFriend(UUID friendlistowner, UUID friend, uint perms);

        /// <summary>
        /// Delete friend on friendlistowner's friendlist.
        /// </summary>
        /// <param name="friendlistowner">The agent that who's friends list is being updated</param>
        /// <param name="friend">The Ex-friend agent</param>
        void RemoveUserFriend(UUID friendlistowner, UUID friend);

        /// <summary>
        /// Update permissions for friend on friendlistowner's friendlist.
        /// </summary>
        /// <param name="friendlistowner">The agent that who's friends list is being updated</param>
        /// <param name="friend">The agent that is getting or loosing permissions</param>
        /// <param name="perms">A uint bit vector for set perms that the friend being added has; 0 = none, 1=This friend can see when they sign on, 2 = map, 4 edit objects </param>
        void UpdateUserFriendPerms(UUID friendlistowner, UUID friend, uint perms);

        /// <summary>
        /// Returns a list of FriendsListItems that describe the friends and permissions in the friend relationship for UUID friendslistowner
        /// </summary>
        /// <param name="friendlistowner">The agent that we're retreiving the friends Data.</param>
        /// <returns>The user's friends.  If there are no results than either an empty list or null</returns>
        List<FriendListItem> GetUserFriendList(UUID friendlistowner);

        /// <summary>
        /// Returns a list of <see cref="FriendRegionInfo/>s for the specified UUIDs.
        /// </summary>
        /// <param name="uuids">
        /// A <see cref="List"/> of <see cref="UUID/>s to fetch info for
        /// </param>
        /// <returns>
        /// A <see cref="Dictionary"/>, mapping the <see cref="UUID"/>s to <see cref="FriendRegionInfo"/>s.
        /// </returns>
        Dictionary<UUID, FriendRegionInfo> GetFriendRegionInfos(List<UUID> uuids);

        /// <summary>
        /// Attempts to move currency units between accounts (NOT RELIABLE / TRUSTWORTHY. DONT TRY RUN YOUR OWN CURRENCY EXCHANGE WITH REAL VALUES)
        /// </summary>
        /// <param name="from">The account to transfer from</param>
        /// <param name="to">The account to transfer to</param>
        /// <param name="amount">The amount to transfer</param>
        /// <returns>Successful?</returns>
        bool MoneyTransferRequest(UUID from, UUID to, uint amount);

        /// <summary>
        /// Attempts to move inventory between accounts, if inventory is copyable it will be copied into the target account.
        /// </summary>
        /// <param name="from">User to transfer from</param>
        /// <param name="to">User to transfer to</param>
        /// <param name="inventory">Specified inventory item</param>
        /// <returns>Successful?</returns>
        bool InventoryTransferRequest(UUID from, UUID to, UUID inventory);

        /// <summary>
        /// Initializes the plugin (artificial constructor)
        /// </summary>
        void Initialize(string connect);

        /// <summary>
        /// Gets the user appearance
        /// </summer>
        AvatarAppearance GetUserAppearance(UUID user);

        /// <summary>
        /// Whether the user has a stored appearance, asked where a missing one is an expected answer (a new account's pre-check) and not
        /// a log line; the default asks <see cref="GetUserAppearance"/>.
        /// </summary>
        bool HasUserAppearance(UUID user) => GetUserAppearance(user) != null;

        /// <summary>
        /// Gets the bot outfit
        /// </summer>
        AvatarAppearance GetBotOutfit(UUID user, string outfitName);

        void UpdateUserAppearance(UUID user, AvatarAppearance appearance);

        BotOutfitStoreResult AddOrUpdateBotOutfit(UUID userID, string outfitName, AvatarAppearance appearance, int maxOutfits);

        void RemoveBotOutfit(UUID userID, string outfitName);

        List<string> GetBotOutfitsByOwner(UUID userID);

        void SetCachedBakedTextures(Dictionary<UUID, UUID> bakedTextures);

        List<CachedAgentArgs> GetCachedBakedTextures(List<CachedAgentArgs> args);

        void ResetAttachments(UUID userID);

        void LogoutUsers(UUID regionID);

        void SaveUserPreferences(UserPreferencesData userPrefs);
        UserPreferencesData RetrieveUserPreferences(UUID userId);
    }
}
