using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.InventoryServer.Tests;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using Halcyon.Phlox.Types;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The world of the giving and teleport tests (brief 123 item B3): avatars with a real inventory (an in-memory store behind the real region code), objects with inventory, the two throttles on a clock the test
    /// moves, and the teleports a script asks the region for, written down instead of made.
    /// </summary>
    public abstract class LslGivingFixture : LslGapFixture
    {
        protected const uint All = (uint)PermissionMask.All;
        protected const uint NoCopy = All & ~(uint)PermissionMask.Copy;
        protected const uint NoTransfer = All & ~(uint)PermissionMask.Transfer;
        private static readonly MemoryInventoryStorage s_store = new MemoryInventoryStorage();
        protected MemoryInventoryStorage Store;
        protected long Now;
        protected readonly List<(UUID Agent, ulong Region, Vector3 Position, Vector3 LookAt, TeleportFlags Flags)> Teleports = new List<(UUID, ulong, Vector3, Vector3, TeleportFlags)>();
        private uint m_nextLocalId = 94000;
        private int m_nextY = 100;

        [SetUp]
        public void GivingSetUp()
        {
            // The registry keeps the first inventory provider it is given for the life of the process, so one store serves every test: each test makes its own accounts (random ids), so none sees another's.
            Store = s_store;
            Store.FailWrites = false;
            Store.FailWritesAfter(-1);
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(s_store));
            Assert.That(ProviderRegistry.Instance.Get<InventoryProviders>().GetProvider(), Is.SameAs(s_store), "another test registered an inventory provider first");
            Now = 5_000_000;
            GiftRateLimiter.Clock = () => Now;
            TeleportRateLimiter.Clock = () => Now;
            GiftRateLimiter.Reset();
            TeleportRateLimiter.Reset();
            Teleports.Clear();
            World.ScriptTeleportOverride = (avatar, handle, position, lookAt, flags) => Teleports.Add((avatar.UUID, handle, position, lookAt, flags));
        }

        [TearDown]
        public void GivingTearDown()
        {
            Store.FailWrites = false;
            GiftRateLimiter.Clock = null;
            TeleportRateLimiter.Clock = null;
            GiftRateLimiter.Reset();
            TeleportRateLimiter.Reset();
        }

        /// <summary>An avatar in the region with an inventory of the usual folders.</summary>
        protected UUID Avatar(bool child = false, bool bot = false, UUID? who = null)
        {
            UUID id = who ?? UUID.Random();
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(id))
                Store.Seed(folder);
            Account(id, "Gift", "Taker" + id.ToString().Substring(0, 8));
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = id, LocalId = m_nextLocalId++, IsChildAgent = child, IsBot = bot, Firstname = "Gift", Lastname = "Taker" };
            typeof(ScenePresence).GetField("m_sceneView", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(presence, new SceneView(presence, false));
            presence.RegisterToEvents();
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            World.SceneContents.AddScenePresence(presence);
            return id;
        }

        /// <summary>An avatar that has an inventory and is not in the region (an account the region has not seen log in).</summary>
        protected UUID AvatarElsewhere()
        {
            UUID id = UUID.Random();
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(id))
                Store.Seed(folder);
            Account(id, "Far", "Away" + id.ToString().Substring(0, 8));
            return id;
        }

        /// <summary>The account as the region's user service has it: its profile and its inventory cache.</summary>
        private void Account(UUID id, string first, string last)
        {
            UserProfileManager users = (UserProfileManager)World.CommsManager.UserService;
            UserProfileData profile = new UserProfileData { ID = id, FirstName = first, SurName = last };
            users.AddTemporaryUserProfile(profile);
            users.PreloadUserCache(profile);
        }

        protected SceneObjectGroup Thing(UUID? owner = null, string name = "giver", uint objectPerms = All, uint nextOwner = All)
        {
            UUID who = owner ?? Owner;
            m_nextY += 4;
            SceneObjectPart root = new SceneObjectPart(who, PrimitiveBaseShape.CreateBox(), new Vector3(100f, m_nextY, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = name, OwnerID = who, CreatorID = who };
            root.Shape.PCode = (byte)PCode.Prim;
            root.BaseMask = root.OwnerMask = objectPerms | (uint)PermissionMask.Move;
            root.NextOwnerMask = nextOwner;
            SceneObjectGroup group = new SceneObjectGroup(root);
            World.AddNewSceneObject(group, false);
            return group;
        }

        protected TaskInventoryItem Add(SceneObjectGroup holder, string name, uint current = All, uint next = All, AssetType type = AssetType.Notecard, UUID? owner = null, SceneObjectPart part = null)
        {
            SceneObjectPart into = part ?? holder.RootPart;
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = UUID.Random(), Name = name, OwnerID = owner ?? into.OwnerID, CreatorID = UUID.Random(), ParentID = into.UUID, ParentPartID = into.UUID,
                Type = (int)type, InvType = type == AssetType.Landmark ? (int)InventoryType.Landmark : (int)InventoryType.Notecard,
                BasePermissions = current, CurrentPermissions = current, NextPermissions = next, EveryonePermissions = 0,
            };
            into.Inventory.AddInventoryItem(item, false, false);
            return item;
        }

        /// <summary>An API bound to a script that is in the prim's inventory with the permission state given (who granted, and what).</summary>
        protected LSLSystemAPI ScriptIn(SceneObjectPart host, UUID granter, int mask)
        {
            UUID item = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), OwnerID = host.OwnerID,
                PermsGranter = granter, PermsMask = mask, BasePermissions = All, CurrentPermissions = All, NextPermissions = All,
            }, false, false);
            return ApiFor(host, 0, item);
        }

        protected static LSLList Items(params object[] names) { return new LSLList(names); }

        protected static LSLList Options(params object[] options) { return new LSLList(options); }

        /// <summary>What the last call handed back to its script, and the delay it asked for.</summary>
        protected (object Value, int Delay) Answer()
        {
            Assert.That(Engine.SysReturns, Has.Count.EqualTo(1), "the script is let go exactly once, whatever happened");
            var last = Engine.SysReturns[0];
            Engine.SysReturns.Clear();
            return (last.Value, last.Delay);
        }

        /// <summary>The folders of the avatar's inventory by name, with their parents.</summary>
        protected List<InventoryFolderBase> FoldersNamed(UUID avatar, string name)
        {
            return Store.GetInventorySkeleton(avatar).Where(f => f.Name == name).ToList();
        }

        protected InventoryFolderBase RootOf(UUID avatar)
        {
            return Store.GetInventorySkeleton(avatar).Single(f => f.ParentID == UUID.Zero);
        }

        protected InventoryFolderBase SystemFolder(UUID avatar, FolderType type)
        {
            return Store.GetInventorySkeleton(avatar).Single(f => f.Type == (short)type);
        }

        protected List<InventoryItemBase> AllItems(UUID avatar)
        {
            List<InventoryItemBase> items = new List<InventoryItemBase>();
            foreach (InventoryFolderBase folder in Store.GetInventorySkeleton(avatar))
                items.AddRange(Store.ItemsIn(folder.ID));
            return items;
        }
    }
}
