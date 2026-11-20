using System;
using System.Collections;
using System.IO;
using System.Linq;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Communications.Services;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The library's owner is Second Life's library owner, <c>ba2a564a-f0f1-4b82-9c61-b7520bfcd09f</c> (ADR inventory/0005): the viewers choose the
    /// library capability, the "from the library" rights and the library's cache file by that id. The old id is kept only to recognise what was stored.
    /// </summary>
    [TestFixture]
    [NonParallelizable] // LoginService reads files from the working directory
    public class LibraryOwnerTests
    {
        private static readonly UUID SecondLifes = new UUID("ba2a564a-f0f1-4b82-9c61-b7520bfcd09f");
        private static readonly UUID Old = new UUID("11111111-1111-0000-0000-000100bba000");

        private static string Bin()
        {
            string bin = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "bin"));
            if (!File.Exists(Path.Combine(bin, "inventory", "Libraries.xml")))
            {
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
                    Assert.Fail("bin/ not found from the test directory (" + bin + ")");
                Assert.Ignore("bin/ not found from the test directory");
            }
            return bin;
        }

        private sealed class BareLoginService : LoginService
        {
            public BareLoginService() : base(null, null, null, null, null) { }
            public ArrayList LibraryOwnerAnswer() { return GetLibraryOwner(); }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
        }

        [Test]
        public void TheLibraryOwnerIsSecondLifesAndTheOldIdIsOnlyTheLegacyOne()
        {
            Assert.That(LibraryRootFolder.OwnerId, Is.EqualTo(SecondLifes));
            Assert.That(LibraryRootFolder.LegacyOwnerId, Is.EqualTo(Old));
            Assert.That(LibraryRootFolder.IsLibraryOwner(SecondLifes), Is.True);
            Assert.That(LibraryRootFolder.IsLibraryOwner(Old), Is.True, "what was stored under the old id is still the library's");
            Assert.That(LibraryRootFolder.IsLibraryOwner(UUID.Random()), Is.False);
            Assert.That(LibraryRootFolder.IsLibraryOwner(UUID.Zero), Is.False);
        }

        [Test]
        public void EveryShippedLibraryFolderAndItemIsOwnedByTheNewOwnerAndEveryItemIsCreatedByIt()
        {
            LibraryRootFolder library = new LibraryRootFolder(Path.Combine(Bin(), "inventory", "Libraries.xml"), "Library");

            Assert.That(library.Owner, Is.EqualTo(SecondLifes));
            Assert.That(library.RequestSelfAndDescendentFolders().Values.Select(f => f.Owner), Has.All.EqualTo(SecondLifes));
            InventoryItemBase[] items = library.RequestSelfAndDescendentFolders().Values.SelectMany(f => f.Items).ToArray();
            Assert.That(items, Is.Not.Empty);
            Assert.That(items.Select(i => i.Owner), Has.All.EqualTo(SecondLifes));
            Assert.That(items.Select(i => i.CreatorId), Has.All.EqualTo(SecondLifes.ToString()));
        }

        [Test]
        public void TheLoginResponseNamesTheNewOwnerAsTheLibrarysOwner()
        {
            Hashtable owner = (Hashtable)new BareLoginService().LibraryOwnerAnswer()[0];

            Assert.That(owner["agent_id"], Is.EqualTo(SecondLifes.ToString()));
        }

        [Test]
        public void ACopyOutOfTheLibraryHoldsNoRightTheLibraryItemDoesNotHave()
        {
            // A library file that lists a next-owner mask beyond the item's base: the copy is limited by the base.
            InventoryItemBase item = new InventoryItemBase
            {
                BasePermissions = (uint)(PermissionMask.Copy | PermissionMask.Transfer),
                CurrentPermissions = (uint)PermissionMask.All,
                NextPermissions = (uint)(PermissionMask.All | PermissionMask.Export),
                EveryOnePermissions = (uint)PermissionMask.All,
                GroupPermissions = (uint)PermissionMask.All,
            };

            LibraryCopyMasks copy = LibraryRootFolder.CopyMasksOf(item);

            uint limit = (uint)(PermissionMask.Copy | PermissionMask.Transfer);
            Assert.That(copy.Base, Is.EqualTo(limit));
            Assert.That(copy.Current, Is.EqualTo(limit));
            Assert.That(copy.Next, Is.EqualTo(limit));
            Assert.That(copy.Everyone & ~limit, Is.EqualTo(0u));
            Assert.That(copy.Group & ~limit, Is.EqualTo(0u));
        }

        [Test]
        public void AFullRightsLibraryItemCopiesWithFullRights()
        {
            uint full = (uint)(PermissionMask.All | PermissionMask.Export);
            InventoryItemBase item = new InventoryItemBase
            {
                BasePermissions = full, CurrentPermissions = full, NextPermissions = full, EveryOnePermissions = full, GroupPermissions = 0,
            };

            LibraryCopyMasks copy = LibraryRootFolder.CopyMasksOf(item);

            Assert.That(new[] { copy.Base, copy.Current, copy.Next, copy.Everyone }, Has.All.EqualTo(full));
            Assert.That(copy.Group, Is.EqualTo(0u));
        }
    }
}
