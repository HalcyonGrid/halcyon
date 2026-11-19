using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using log4net;
using LibreMetaverse;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Cache;

namespace Halcyon.Data
{
    /// <summary>
    /// The data a test grid comes with besides its accounts (handoff brief 59): two accounts that are friends with full rights, a group they both
    /// belong to, and a "Test Kit" folder in each account's inventory with one of each kind of thing a viewer test needs. Run by the user server's
    /// console command <c>ensure test-data</c> from a start-up command file, once the accounts are there, like <c>ensure user</c>: every part
    /// does nothing when it is already done, so a restart changes nothing, and nothing a resident owns is ever deleted or changed. Never run on a
    /// grid that is not a test grid: it makes accounts' inventories and groups that a real grid's residents did not ask for.
    /// </summary>
    public static class TestGridData
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The group the two test accounts belong to.</summary>
        public const string GroupName = "Halcyon Testers";

        /// <summary>The folder each account gets, in its inventory root.</summary>
        public const string KitFolderName = "Test Kit";

        /// <summary>The folder of 200 items, for a fetch of a big folder.</summary>
        public const string BigFolderName = "200 small items";

        public const int BigFolderItems = 200;

        /// <summary>The group's extra role, and the power it holds (inviting a person).</summary>
        public const string ExtraRoleName = "Tester";

        /// <summary>
        /// The sound the kit holds: one of the viewer's own interface sounds (UISndClick), which every asset set the grid loads carries
        /// (bin/assets/SoundsAssetSet). The library has no sound item to copy.
        /// </summary>
        public static readonly UUID SoundAsset = new UUID("4c8c3c77-de8d-bde2-b9b8-32635e0fd4a6");

        /// <summary>
        /// The ids of the two accounts <c>ensure test-data</c> serves: the start-up command file makes Test User and Test Friend at these ids
        /// (<c>deploy/compose/config/userserver-startup-commands.txt</c>), and the command refuses accounts that have other ids, so that a real
        /// resident who happens to be called "Test Friend" is never given a friendship, a group and a kit.
        /// </summary>
        public static readonly UUID TestUserId = new UUID("5d8a2c10-0000-4000-8000-000000ac0001");

        public static readonly UUID TestFriendId = new UUID("5d8a2c10-0000-4000-8000-000000ac0002");

        /// <summary>
        /// An id made from a name, so that a second run finds what the first made. Name-based and deterministic: the first 16 bytes of a SHA-1 of the scope and the key,
        /// with the version and variant bits set as a name-based UUID has them (it is not an RFC 4122 version 5 UUID, which hashes a namespace).
        /// </summary>
        public static UUID Id(UUID scope, string key)
        {
            byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(scope + "|halcyon-test-grid-data|" + key));
            hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
            hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
            return new UUID(hash, 0);
        }

        // ---- the whole of it ----

        /// <summary>What <see cref="Run"/> did.</summary>
        public sealed class RunResult
        {
            /// <summary>An account is missing: nothing was made (a start-up file may name accounts before they are made).</summary>
            public bool Missing;

            /// <summary>Why nothing was made though both accounts exist: they are not the test accounts. Null when they are.</summary>
            public string Refusal;

            /// <summary>The parts that threw, by name; the others were still run.</summary>
            public List<string> Failed = new List<string>();

            public bool Done { get { return !Missing && Refusal == null && Failed.Count == 0; } }
        }

        /// <summary>
        /// The command <c>ensure test-data</c>: the friendship, the group and the Test Kit of each account. Both accounts are looked up by name
        /// and must have the ids <paramref name="expectedAccount"/> and <paramref name="expectedFriend"/> (<see cref="TestUserId"/> and
        /// <see cref="TestFriendId"/> on a test grid): an account of another id is a resident's, and nothing is made for it. Each part runs
        /// on its own, so one that fails (logged by its exception type, a database message can carry a host and a user name) does not stop the others,
        /// and the next start finishes it.
        /// </summary>
        public static RunResult Run(UserProfileManager users, string coreConnectionString, IInventoryStorage storage, LibraryRootFolder library,
            string firstName, string lastName, string friendFirstName, string friendLastName, UUID expectedAccount, UUID expectedFriend)
        {
            RunResult result = new RunResult();
            UserProfileData account = users.GetUserProfile(firstName, lastName);
            UserProfileData friend = users.GetUserProfile(friendFirstName, friendLastName);
            if (account == null || friend == null)
            {
                m_log.WarnFormat("[TEST DATA]: {0} or {1} does not exist; no test data made", firstName + " " + lastName, friendFirstName + " " + friendLastName);
                result.Missing = true;
                return result;
            }

            if (account.ID != expectedAccount || friend.ID != expectedFriend)
            {
                // Which ids are wrong is said; a name and an id are no secret to the console's operator.
                result.Refusal = string.Format("{0} has the id {1} (the test account has {2}) and {3} has the id {4} (the test account has {5})",
                    firstName + " " + lastName, account.ID, expectedAccount, friendFirstName + " " + friendLastName, friend.ID, expectedFriend);
                m_log.ErrorFormat("[TEST DATA]: Refused, nothing made: {0}. These are not the test grid's accounts; a resident of a real grid must never be given a friendship, a group and a kit", result.Refusal);
                return result;
            }

            void Part(string name, Action action)
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    result.Failed.Add(name);
                    m_log.ErrorFormat("[TEST DATA]: {0} was not completed ({1}); the next start tries again", name, e.GetType().Name);
                }
            }

            Part("The friendship", () =>
            {
                if (EnsureFriends(users, account.ID, friend.ID))
                    m_log.InfoFormat("[TEST DATA]: {0} and {1} are friends", account.ID, friend.ID);
            });
            Part("The group", () =>
            {
                int rows = EnsureGroup(coreConnectionString, account.ID, friend.ID);
                if (rows > 0)
                    m_log.InfoFormat("[TEST DATA]: The group {0} is made ({1} rows)", GroupName, rows);
            });
            Part("The Test Kit of " + firstName + " " + lastName, () => EnsureKit(storage, library, account.ID));
            Part("The Test Kit of " + friendFirstName + " " + friendLastName, () => EnsureKit(storage, library, friend.ID));
            return result;
        }

        // ---- friends ----

        /// <summary>
        /// Makes the two accounts friends with every right either way (see them online, on the map, and edit their objects), unless they are
        /// friends already. Returns true when it made the friendship.
        /// </summary>
        public static bool EnsureFriends(UserProfileManager users, UUID a, UUID b)
        {
            if (users.GetUserFriendList(a).Any(f => f.Friend == b) && users.GetUserFriendList(b).Any(f => f.Friend == a))
                return false;

            // A half-made friendship (one direction) is left alone: the one call that writes both rows is the only way this makes one.
            if (users.GetUserFriendList(a).Any(f => f.Friend == b) || users.GetUserFriendList(b).Any(f => f.Friend == a))
            {
                m_log.WarnFormat("[TEST DATA]: {0} and {1} are friends in one direction only; left as it is", a, b);
                return false;
            }

            uint full = (uint)(FriendRights.CanSeeOnline | FriendRights.CanSeeOnMap | FriendRights.CanModifyObjects);
            users.AddNewUserFriend(a, b, full);

            // The user data layer logs and swallows a plugin's failure to write, so what it stored is read back before this says "made".
            if (!users.GetUserFriendList(a).Any(f => f.Friend == b) || !users.GetUserFriendList(b).Any(f => f.Friend == a))
                throw new InvalidOperationException("The friendship of " + a + " and " + b + " was not stored");
            return true;
        }

        // ---- the group ----

        /// <summary>The ids of the group and its roles: made from the founder, so a grid has one and a second run finds it.</summary>
        public static UUID GroupId(UUID founder) { return Id(founder, "group"); }

        public static UUID OwnerRoleId(UUID founder) { return Id(founder, "group-role-owners"); }

        public static UUID ExtraRoleId(UUID founder) { return Id(founder, "group-role-tester"); }

        /// <summary>
        /// The group, founded by <paramref name="founder"/> (in the Owners role) with <paramref name="member"/> in it holding the extra role.
        /// Rows are written as the group service writes them (<c>osgroup</c>, <c>osrole</c>, <c>osgroupmembership</c>,
        /// <c>osgrouprolemembership</c>), each only if it is not there. Returns the number of rows written (0 on a second run).
        /// </summary>
        public static int EnsureGroup(string coreConnectionString, UUID founder, UUID member)
        {
            UUID group = GroupId(founder);
            UUID owners = OwnerRoleId(founder);
            UUID extra = ExtraRoleId(founder);
            ulong everyone = (ulong)(GroupPowers.AllowSetHome | GroupPowers.JoinChat | GroupPowers.AllowVoiceChat | GroupPowers.ReceiveNotices);
            ulong ownerPowers = ulong.MaxValue;
            ulong extraPowers = (ulong)(GroupPowers.Invite | GroupPowers.SendNotices | GroupPowers.ReceiveNotices);

            int written = 0;
            using (ISimpleDB db = new ConnectionFactory("MySQL", coreConnectionString).GetConnection())
            {
                written += Insert(db, "INSERT IGNORE INTO osgroup (GroupID, Name, Charter, InsigniaID, FounderID, MembershipFee, OpenEnrollment, ShowInList, AllowPublish, MaturePublish, OwnerRoleID) " +
                    "VALUES (?group, ?name, ?charter, ?zero, ?founder, 0, '0', 1, 0, 0, ?owners)",
                    ("?group", group), ("?name", GroupName), ("?charter", "The test grid's group, for the viewer checks that need two accounts in one group."), ("?zero", UUID.Zero), ("?founder", founder), ("?owners", owners));

                written += Role(db, group, UUID.Zero, "Everyone", "Everyone in the group is in the everyone role.", "Member of " + GroupName, everyone);
                written += Role(db, group, owners, "Owners", "Owners of " + GroupName, "Owner of " + GroupName, ownerPowers);
                written += Role(db, group, extra, ExtraRoleName, "A role with one power beyond Everyone's, for the checks of roles and powers.", "Tester of " + GroupName, extraPowers);

                written += Membership(db, group, founder, owners);
                written += RoleMembership(db, group, UUID.Zero, founder);
                written += RoleMembership(db, group, owners, founder);

                written += Membership(db, group, member, extra);
                written += RoleMembership(db, group, UUID.Zero, member);
                written += RoleMembership(db, group, extra, member);
            }
            return written;
        }

        private static int Role(ISimpleDB db, UUID group, UUID role, string name, string description, string title, ulong powers)
        {
            return Insert(db, "INSERT IGNORE INTO osrole (GroupID, RoleID, Name, Description, Title, Powers) VALUES (?group, ?role, ?name, ?description, ?title, ?powers)",
                ("?group", group), ("?role", role), ("?name", name), ("?description", description), ("?title", title), ("?powers", powers));
        }

        private static int Membership(ISimpleDB db, UUID group, UUID agent, UUID selectedRole)
        {
            return Insert(db, "INSERT IGNORE INTO osgroupmembership (GroupID, AgentID, Contribution, ListInProfile, AcceptNotices, SelectedRoleID) VALUES (?group, ?agent, 0, 1, 1, ?role)",
                ("?group", group), ("?agent", agent), ("?role", selectedRole));
        }

        private static int RoleMembership(ISimpleDB db, UUID group, UUID role, UUID agent)
        {
            return Insert(db, "INSERT IGNORE INTO osgrouprolemembership (GroupID, RoleID, AgentID) VALUES (?group, ?role, ?agent)",
                ("?group", group), ("?role", role), ("?agent", agent));
        }

        private static int Insert(ISimpleDB db, string sql, params (string Name, object Value)[] values)
        {
            Dictionary<string, object> parms = new Dictionary<string, object>();
            foreach ((string name, object value) in values)
                parms[name] = value is UUID ? value.ToString() : value;

            // INSERT IGNORE is the idempotence: it writes the row when its key is free and no row when it is not; the count is the rows written.
            return db.QueryNoResults(sql, parms);
        }

        // ---- the Test Kit ----

        /// <summary>What <see cref="EnsureKit"/> did.</summary>
        public sealed class KitResult
        {
            public int FoldersMade;
            public int ItemsMade;
            public int ItemsAlreadyThere;
            /// <summary>The kinds the kit could not hold because the library has no asset for them; each is logged once.</summary>
            public List<string> Missing = new List<string>();
            public bool NoInventory;
        }

        private sealed class KitItem
        {
            public string Folder;   // a path below the kit folder; "" for the kit folder itself
            public string Name;
            public string Description;
            public AssetType AssetType;
            public InventoryType InvType;
            public UUID Asset;
            public uint Flags;
            public uint Permissions;
        }

        private static readonly uint Full = (uint)PermissionMask.All;
        private static readonly uint NoCopy = (uint)(PermissionMask.Modify | PermissionMask.Transfer | PermissionMask.Move);
        private static readonly uint NoModify = (uint)(PermissionMask.Copy | PermissionMask.Transfer | PermissionMask.Move);
        private static readonly uint NoTransfer = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Move);

        /// <summary>The folders of the kit below its own folder, outermost first.</summary>
        public static readonly string[] NestedFolders = { "Level 1", "Level 1/Level 2", "Level 1/Level 2/Level 3" };

        /// <summary>
        /// Puts the Test Kit folder, with its contents, in the account's inventory: every folder and item has an id made from the account and
        /// its name, and is made only if no folder or item has that id, wherever in the account it is. Nothing is ever changed or deleted, so a
        /// resident who renamed, moved or trashed a kit item finds the item as it left it (a purged one is made again). The assets are the library's and the
        /// asset sets' (the user server has no asset connection), so the kit holds what they hold: no landmark, no object and no notecard with
        /// an embedded item, which need an asset made by a region.
        /// </summary>
        public static KitResult EnsureKit(IInventoryStorage storage, LibraryRootFolder library, UUID owner)
        {
            KitResult result = new KitResult();
            List<InventoryFolderBase> folders = storage.GetAllFolders(owner);
            InventoryFolderBase root = folders.FirstOrDefault(f => f.ParentID == UUID.Zero && f.Type == InventorySkeleton.RootType);
            if (root == null)
            {
                m_log.WarnFormat("[TEST DATA]: Account {0} has no inventory root; no Test Kit made", owner);
                result.NoInventory = true;
                return result;
            }

            // The folders, by path.
            Dictionary<string, UUID> ids = new Dictionary<string, UUID> { [""] = Id(owner, KitFolderName) };
            List<(string Path, string Name, string Parent)> wanted = new List<(string, string, string)> { ("", KitFolderName, null) };
            foreach (string path in NestedFolders)
            {
                int slash = path.LastIndexOf('/');
                wanted.Add((path, slash < 0 ? path : path.Substring(slash + 1), slash < 0 ? "" : path.Substring(0, slash)));
            }
            wanted.Add((BigFolderName, BigFolderName, ""));

            HashSet<UUID> existingFolders = new HashSet<UUID>(folders.Select(f => f.ID));
            foreach ((string path, string name, string parent) in wanted)
            {
                UUID id = ids.ContainsKey(path) ? ids[path] : (ids[path] = Id(owner, KitFolderName + "/" + path));
                if (existingFolders.Contains(id))
                    continue;
                InventoryFolderBase folder = InventorySkeleton.NewFolder(owner, parent == null ? root.ID : ids[parent], name, (short)FolderType.None);
                folder.ID = id;
                try
                {
                    storage.CreateFolder(folder);
                    result.FoldersMade++;
                }
                catch (InventoryWriteFailedException) when (storage.GetAllFolders(owner).Any(f => f.ID == id))
                {
                    // Another user server started at the same moment and made it first (a duplicate key): it is there, which is all that is wanted.
                    m_log.InfoFormat("[TEST DATA]: Folder {0} of {1} was made by another process", name, owner);
                }
            }

            List<KitItem> items = KitItems(library, result);
            HashSet<UUID> existingItems = new HashSet<UUID>(storage.GetItemsInFolders(ids.Values.ToList()).Select(i => i.ID));
            int created = Util.UnixTimeSinceEpoch();
            foreach (KitItem item in items)
            {
                UUID id = Id(owner, KitFolderName + "/" + item.Folder + "/" + item.Name);
                // In the kit's folders, or anywhere in the store: an item the resident moved out of the kit (to the Trash, or elsewhere) and
                // maybe renamed there is theirs now, and is neither pulled back nor rewritten. The store's create replaces a row with the
                // same id, so an id that is there is never passed to it.
                if (existingItems.Contains(id) || storage.FindItem(id) != null)
                {
                    result.ItemsAlreadyThere++;
                    continue;
                }
                InventoryItemBase made = new InventoryItemBase
                {
                    ID = id,
                    Owner = owner,
                    CreatorId = owner.ToString(),
                    AssetID = item.Asset,
                    AssetType = (int)item.AssetType,
                    InvType = (int)item.InvType,
                    Name = item.Name,
                    Description = item.Description ?? item.Name,
                    Flags = item.Flags,
                    Folder = ids[item.Folder],
                    CreationDate = created,
                    BasePermissions = item.Permissions,
                    CurrentPermissions = item.Permissions,
                    NextPermissions = item.Permissions,
                    GroupPermissions = 0,
                    EveryOnePermissions = 0,
                };
                try
                {
                    storage.CreateItem(made);
                    result.ItemsMade++;
                }
                catch (InventoryWriteFailedException) when (storage.FindItem(id) != null)
                {
                    // Made by another process at the same moment.
                    result.ItemsAlreadyThere++;
                }
            }

            if (result.Missing.Count > 0)
                m_log.WarnFormat("[TEST DATA]: The library has no asset for: {0}; the Test Kit of {1} lacks them", string.Join(", ", result.Missing), owner);
            if (result.FoldersMade > 0 || result.ItemsMade > 0)
                m_log.InfoFormat("[TEST DATA]: Test Kit of {0}: {1} folders and {2} items made, {3} already there", owner, result.FoldersMade, result.ItemsMade, result.ItemsAlreadyThere);
            return result;
        }

        /// <summary>What the kit holds, from the library's items (their assets are in the asset sets every grid loads).</summary>
        private static List<KitItem> KitItems(LibraryRootFolder library, KitResult result)
        {
            List<InventoryItemBase> all = library.RequestSelfAndDescendentFolders().Values
                .SelectMany(f => f.Items).OrderBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.ID).ToList();
            InventoryFolderImpl outfit = library.FindFolderByPath("Initial Outfits/Default");

            InventoryItemBase First(Func<InventoryItemBase, bool> test) { return all.FirstOrDefault(test); }
            InventoryItemBase Wearable(int wearableType)
            {
                return outfit?.Items.FirstOrDefault(i => i.Flags == (uint)wearableType && i.InvType == (int)InventoryType.Wearable);
            }

            InventoryItemBase notecard = all.FirstOrDefault(i => i.Name == "Welcome" && i.AssetType == (int)AssetType.Notecard) ?? First(i => i.AssetType == (int)AssetType.Notecard);
            InventoryItemBase script = First(i => i.AssetType == (int)AssetType.LSLText);
            InventoryItemBase gesture = First(i => i.AssetType == (int)AssetType.Gesture);
            InventoryItemBase animation = First(i => i.AssetType == (int)AssetType.Animation);
            InventoryItemBase texture = First(i => i.AssetType == (int)AssetType.Texture);
            InventoryItemBase shirt = Wearable(AvatarWearable.SHIRT);
            InventoryItemBase shape = Wearable(AvatarWearable.BODY);

            List<KitItem> items = new List<KitItem>();
            void Add(string kind, InventoryItemBase source, string folder, string name, uint permissions, string description = null)
            {
                if (source == null)
                {
                    if (!result.Missing.Contains(kind))
                        result.Missing.Add(kind);
                    return;
                }
                items.Add(new KitItem
                {
                    Folder = folder, Name = name, Description = description, AssetType = (AssetType)source.AssetType, InvType = (InventoryType)source.InvType,
                    Asset = source.AssetID, Flags = source.Flags, Permissions = permissions,
                });
            }

            Add("notecard", notecard, "", "Test notecard", Full);
            Add("script", script, "", "Test script", Full);
            Add("gesture", gesture, "", "Test gesture", Full);
            Add("animation", animation, "", "Test animation", Full);
            Add("texture", texture, "", "Test texture", Full);
            items.Add(new KitItem { Folder = "", Name = "Test sound", AssetType = AssetType.Sound, InvType = InventoryType.Sound, Asset = SoundAsset, Permissions = Full });
            Add("clothing", shirt, "", "Test shirt", Full);
            Add("body part", shape, "", "Test shape", Full);
            Add("texture", texture, "", "No-copy texture", NoCopy, "The copy permission is off");
            Add("texture", texture, "", "No-modify texture", NoModify, "The modify permission is off");
            Add("texture", texture, "", "No-transfer texture", NoTransfer, "The transfer permission is off");

            foreach (string path in NestedFolders)
                Add("notecard", notecard, path, "Note in " + path.Substring(path.LastIndexOf('/') + 1), Full);

            for (int i = 1; i <= BigFolderItems; i++)
                Add("notecard", notecard, BigFolderName, "Small item " + i.ToString("000"), Full);

            return items;
        }
    }
}
