using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A region for the tests of the access copy (ADR 0050 points 3 and 4, handoff brief 63d-c stage C2): the real land channel on a flat ground at <see cref="PrivacyWorld.Ground"/> metres, a permissions setup that is
    /// not the "no module" one (every account a god, every check bypassed), a groups module that answers from a table, and the first parcel of the band's west edge, <see cref="Band"/>, over the cell (0, 25)
    /// where <see cref="X"/> and <see cref="Y"/> are. The owner's own answer (<see cref="OwnerAllows"/>) and the copy's (<see cref="CopyAnswer"/>) are asked of the same state.
    /// </summary>
    public sealed class AccessCopyWorld : IDisposable
    {
        /// <summary>A position in this region inside the band facing a neighbour to the west: the cell (0, 25).</summary>
        public const float X = 1.5f, Y = 100.5f;

        /// <summary>A height 19 m over the flat ground, below the 50 m of a parcel that keeps the avatar out.</summary>
        public const float Z = PrivacyWorld.Ground + 19f;

        public readonly PrivacyWorld World;
        public readonly IGroupsModule Groups = Substitute.For<IGroupsModule>();

        /// <summary>The parcel over (0, 96) to (8, 112) metres: the cells (0 to 1, 24 to 27).</summary>
        public readonly ILandObject Band;

        public bool Bypass;
        public readonly HashSet<UUID> Gods = new HashSet<UUID>();
        private readonly Dictionary<UUID, List<UUID>> m_memberships = new Dictionary<UUID, List<UUID>>();

        public AccessCopyWorld(uint x = 1000, uint y = 1000, IRegionDataStore store = null)
        {
            World = store == null ? new PrivacyWorld(x, y) : new PrivacyWorld(x, y, store);
            // what the permissions module answers: under a bypass every account is a god, as PermissionsModule.IsGod says
            Scene.Permissions.OnBypassPermissions += () => Bypass;
            Scene.Permissions.OnIsGod += (user, scene) => Bypass || Gods.Contains(user);
            Groups.GetAgentGroupList(Arg.Any<UUID>()).Returns(call => new List<UUID>(m_memberships.TryGetValue(call.Arg<UUID>(), out List<UUID> list) ? list : new List<UUID>()));
            Scene.RegisterModuleInterface<IGroupsModule>(Groups);
            Band = World.MakeParcel(0, 96, 8, 112);
        }

        public Scene Scene { get { return World.Scene; } }

        public EstateSettings Estate { get { return Scene.RegionInfo.EstateSettings; } }

        public ulong Handle { get { return Scene.RegionInfo.RegionHandle; } }

        public void Dispose()
        {
            World.Dispose();
        }

        // ---- the state a row arranges

        /// <summary>The avatar is a member of the group (set before anything asks: the scene caches a membership list).</summary>
        public void JoinGroup(UUID avatar, UUID group)
        {
            if (!m_memberships.TryGetValue(avatar, out List<UUID> list))
                m_memberships[avatar] = list = new List<UUID>();
            list.Add(group);
        }

        /// <summary>The account is known to the user server with this account class and partner.</summary>
        public void SetProfile(UUID account, string customType = "", UUID? partner = null)
        {
            ((TestCommunicationsManager)Scene.CommsManager).Profiles.Set(new UserProfileData { ID = account, CustomType = customType, Partner = partner ?? UUID.Zero });
        }

        /// <summary>The region is for Plus accounts only (its region file's product access, which nothing else sets).</summary>
        public void RestrictToPlusAccounts()
        {
            typeof(RegionInfo).GetField("m_productAccess", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(Scene.RegionInfo, ProductAccessUse.PlusOnly);
        }

        /// <summary>The region's blacklist, without the file the console's command writes.</summary>
        public void Blacklist(UUID user)
        {
            FieldInfo field = typeof(Scene).GetField("_BlacklistedUsers", BindingFlags.NonPublic | BindingFlags.Instance);
            ((List<UUID>)field.GetValue(Scene)).Add(user);
        }

        public void SetGodLevel(ScenePresence presence, float level)
        {
            typeof(ScenePresence).GetField("m_godlevel", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence, level);
        }

        /// <summary>The ground, in metres above the sea, at the vertices of the box (both corners inclusive).</summary>
        public void SetGround(int west, int south, int east, int north, double height)
        {
            for (int i = west; i <= east; i++)
                for (int j = south; j <= north; j++)
                    Scene.Heightmap[i, j] = height;
        }

        public ILandObject Parcel(int west, int south, int east, int north)
        {
            return World.MakeParcel(west, south, east, north);
        }

        // ---- the two answers

        /// <summary>The region's own answer: the region check, then the parcel check at the position, as a crossing's gate asks them.</summary>
        public bool OwnerAllows(UUID avatar, float x = X, float y = Y, float z = Z)
        {
            return Scene.AuthorizeUserInRegion(avatar, null, null, null, out string reason)
                && Scene.AuthorizeUserInParcel(avatar, null, null, Scene.LandChannel.GetLandObject(x, y), new Vector3(x, y, z), out reason);
        }

        /// <summary>The snapshot of this region for a neighbour to the west, and the answer the copy gives from it.</summary>
        public AccessDecision CopyAnswer(UUID avatar, float x = X, float y = Y, float z = Z)
        {
            AccessSnapshot snapshot = Scene.BuildAccessSnapshot(-1, 0);
            return AccessRules.Evaluate(snapshot, Scene.AccessAvatarFor(avatar), x, y, z, DateTime.UtcNow);
        }

        /// <summary>The global position of a position in this region.</summary>
        public Vector3d Global(float x, float y, float z)
        {
            return new Vector3d(Scene.RegionInfo.RegionLocX * (double)Constants.RegionSize + x, Scene.RegionInfo.RegionLocY * (double)Constants.RegionSize + y, z);
        }
    }
}
