using LibreMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Communications;
using OpenSim.Framework.Communications.Cache;
using OpenSim.Framework.Servers.HttpServer;

namespace InWorldz.Testing
{
    /// <summary>
    /// A communications manager with a user service that knows nobody, so code that looks up
    /// user names (the region archiver's user list, for one) runs without a user server.
    /// </summary>
    public class TestCommunicationsManager : CommunicationsManager
    {
        public TestCommunicationsManager(NetworkServersInfo serversInfo, IHttpServer httpServer, AssetStore assetCache,
            LibraryRootFolder libraryRootFolder)
            : base(serversInfo, httpServer, assetCache, libraryRootFolder)
        {
            m_userService = new EmptyUserProfileManager(this);
        }

        private class EmptyUserProfileManager : UserProfileManager
        {
            public EmptyUserProfileManager(CommunicationsManager commsManager) : base(commsManager) { }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { return null; }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { return null; }
            public override UserProfileData SetupMasterUser(UUID uuid) { return null; }
        }
    }
}
