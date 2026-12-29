using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Servers.HttpServer;

namespace Halcyon.Testing
{
    /// <summary>
    /// A communications manager with a user service that knows nobody, so code that looks up
    /// user names (the region archiver's user list, for one) runs without a user server, and an avatar service that keeps
    /// bot outfits in memory.
    /// </summary>
    public class TestCommunicationsManager : CommunicationsManager
    {
        public TestCommunicationsManager(NetworkServersInfo serversInfo, IHttpServer httpServer, AssetStore assetCache,
            LibraryRootFolder libraryRootFolder)
            : base(serversInfo, httpServer, assetCache, libraryRootFolder)
        {
            m_userService = new EmptyUserProfileManager(this);
            m_avatarService = Outfits;
        }

        /// <summary>Gives the communications manager this grid service (it has none by default: a scene asks the grid about no region).</summary>
        public void UseGridService(IGridServices grid) { m_gridService = grid; }

        /// <summary>Gives the communications manager this user service in place of the one that knows <see cref="Profiles"/>.</summary>
        public void UseUserService(IUserService users) { m_userService = users; }

        /// <summary>The avatar service: bot outfits kept in memory.</summary>
        public MemoryAvatarService Outfits { get; } = new MemoryAvatarService();

        /// <summary>
        /// The profiles this user service knows: what <c>GetUserProfile(id)</c> answers (the region's cache) and what a
        /// forced refresh answers (the user server), kept apart so a test can change one without the other, and the number
        /// of forced refreshes made.
        /// </summary>
        public TestProfiles Profiles => ((EmptyUserProfileManager)m_userService).Profiles;

        /// <summary>The number of <c>GetUserProfile</c> calls made so far (what a route that names many owners costs).</summary>
        public int ProfileCalls => ((EmptyUserProfileManager)m_userService).Calls;

        public class TestProfiles
        {
            private readonly System.Collections.Generic.Dictionary<UUID, UserProfileData> cached = new();
            private readonly System.Collections.Generic.Dictionary<UUID, UserProfileData> stored = new();

            /// <summary>Calls of <c>GetUserProfile(id, true)</c>, which read past the cache.</summary>
            public int Refreshes { get; private set; }

            /// <summary>The user service cannot be asked: a lookup finds nothing, as the real one's does when its call to the user server fails (it logs the failure and answers null), whatever the accounts are.</summary>
            public bool LookupsFail { get; set; }

            /// <summary>The user service cannot be asked and says so: a lookup throws.</summary>
            public bool LookupsThrow { get; set; }

            /// <summary>The account is known to the user server and to the region's cache with this god level.</summary>
            public void Set(UUID id, int godLevel)
            {
                stored[id] = new UserProfileData { ID = id, GodLevel = godLevel };
                cached[id] = new UserProfileData { ID = id, GodLevel = godLevel };
            }

            /// <summary>The account is known with this whole profile (a name, an email, a password hash: what a test that checks nothing of it leaks needs to seed).</summary>
            public void Set(UserProfileData profile)
            {
                stored[profile.ID] = profile;
                cached[profile.ID] = profile;
            }

            private readonly System.Collections.Generic.Dictionary<UUID, System.Collections.Generic.List<FriendListItem>> friendLists = new();

            /// <summary>
            /// <paramref name="objectOwner"/> has given <paramref name="friend"/> these rights (<c>FriendRights</c> bits, 4 is "edit my objects"): what the region's permissions module reads
            /// when it asks whether a friend may edit an object. The friend's cached user info is the one that has them.
            /// </summary>
            public void SetFriendRights(UUID friend, UUID objectOwner, uint rights)
            {
                if (!friendLists.TryGetValue(friend, out var list))
                    friendLists[friend] = list = new System.Collections.Generic.List<FriendListItem>();
                list.Add(new FriendListItem { FriendListOwner = friend, Friend = objectOwner, FriendListOwnerPerms = rights });
            }

            internal CachedUserInfo InfoFor(CommunicationsManager comms, UUID id)
            {
                return friendLists.TryGetValue(id, out var list) ? new CachedUserInfo(comms, new UserProfileData { ID = id }, list) : null;
            }

            /// <summary>The user server now has a different level; the region's cache does not know yet.</summary>
            public void ChangeInStorageOnly(UUID id, int godLevel)
            {
                stored[id] = new UserProfileData { ID = id, GodLevel = godLevel };
            }

            internal bool Knows(UUID id) { return cached.ContainsKey(id) || stored.ContainsKey(id); }

            internal UserProfileData Get(UUID id, bool refresh)
            {
                if (refresh)
                {
                    Refreshes++;
                    if (stored.TryGetValue(id, out var fresh))
                        cached[id] = new UserProfileData { ID = id, GodLevel = fresh.GodLevel };
                    else
                        cached.Remove(id);
                }
                return cached.TryGetValue(id, out var profile) ? profile : null;
            }
        }

        private class EmptyUserProfileManager : UserProfileManager
        {
            private readonly CommunicationsManager comms;

            public EmptyUserProfileManager(CommunicationsManager commsManager) : base(commsManager) { comms = commsManager; }

            public override CachedUserInfo GetUserInfo(UUID uuid)
            {
                // an account that was given friends (SetFriendRights) has its friend list here; the rest are the manager's own answer
                return Profiles.InfoFor(comms, uuid) ?? base.GetUserInfo(uuid);
            }

            public TestProfiles Profiles { get; } = new TestProfiles();

            /// <summary>Every call of <c>GetUserProfile</c>, cached or not, known or not: what a route that looks names up costs.</summary>
            public int Calls;

            public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh)
            {
                System.Threading.Interlocked.Increment(ref Calls);
                if (Profiles.LookupsThrow)
                    throw new System.IO.IOException("the user service could not be asked");
                if (Profiles.LookupsFail)
                    return null;
                // everything else (the temporary profiles of bots, unknown accounts) is the manager's own answer
                return Profiles.Knows(uuid) ? Profiles.Get(uuid, forceRefresh) : base.GetUserProfile(uuid, forceRefresh);
            }

            public override UserProfileData LookUpUserProfile(UUID uuid, out bool answered)
            {
                System.Threading.Interlocked.Increment(ref Calls);
                if (Profiles.LookupsThrow)
                    throw new System.IO.IOException("the user service could not be asked");
                if (Profiles.LookupsFail)
                {
                    answered = false;
                    return null;
                }

                if (Profiles.Knows(uuid))
                {
                    answered = true;
                    return Profiles.Get(uuid, false);
                }

                return base.LookUpUserProfile(uuid, out answered);   // nothing is stored: a definite "no such account" (a temporary profile is still found)
            }

            public override UserProfileData LookUpUserProfile(string firstName, string lastName, bool forceRefresh, out bool answered)
            {
                System.Threading.Interlocked.Increment(ref Calls);
                if (Profiles.LookupsThrow)
                    throw new System.IO.IOException("the user service could not be asked");
                if (Profiles.LookupsFail)
                {
                    answered = false;
                    return null;
                }

                return base.LookUpUserProfile(firstName, lastName, forceRefresh, out answered);
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { return null; }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { return null; }
            public override UserProfileData SetupMasterUser(UUID uuid) { return null; }
        }
    }
}
