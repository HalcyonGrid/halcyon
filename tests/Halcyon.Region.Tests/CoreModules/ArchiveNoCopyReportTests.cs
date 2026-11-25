using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests.OarCompat;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Brief 89 item 2: a load of an archive leaves out an object whose contents hold an item without the copy permission, unless the load is the one that reassigns owners (<c>load oar --allow-reassign</c>,
    /// the admin API's <c>allowReassign</c>), and it says so: the counts of what was loaded, what was left out for the copy permission and what already existed, apart, and how to load the left-out ones. The
    /// archives here are saved from objects the tests make.
    /// </summary>
    [TestFixture]
    public class ArchiveNoCopyReportTests
    {
        private const uint Copy = (uint)PermissionMask.Copy;
        private const uint Modify = (uint)PermissionMask.Modify;
        private const uint Transfer = (uint)PermissionMask.Transfer;

        private OarScene m_oar;
        private string m_dir;
        private readonly UUID m_owner = UUID.Random();

        [SetUp]
        public void SetUp()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-nocopy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_dir);
            m_oar = new OarScene(1000, 1000);
            // a load that reassigns owners looks each owner up: this one is an account of the grid
            ((Halcyon.Testing.TestCommunicationsManager)m_oar.Scene.CommsManager).Profiles.Set(m_owner, 0);
        }

        [TearDown]
        public void TearDown()
        {
            m_oar.Dispose();
            if (Directory.Exists(m_dir))
                Directory.Delete(m_dir, true);
        }

        private SceneObjectGroup AddObject(string name, bool holdsNoCopyItem)
        {
            SceneObjectPart part = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateSphere(), new Vector3(10 + Random.Shared.Next(200), 20, 30), Quaternion.Identity, Vector3.Zero, false) { Name = name };
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_oar.Scene.AddNewSceneObject(group, false);
            if (holdsNoCopyItem)
            {
                part.Inventory.AddInventoryItem(new TaskInventoryItem
                {
                    ItemID = UUID.Random(), Name = "a no-copy note", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
                    OwnerID = m_owner, CreatorID = m_owner,
                    BasePermissions = Modify | Transfer, CurrentPermissions = Modify | Transfer, EveryonePermissions = 0, NextPermissions = Modify | Transfer,
                }, false, false);
            }
            else
            {
                part.Inventory.AddInventoryItem(new TaskInventoryItem
                {
                    ItemID = UUID.Random(), Name = "a copyable note", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
                    OwnerID = m_owner, CreatorID = m_owner,
                    BasePermissions = Copy | Modify | Transfer, CurrentPermissions = Copy | Modify | Transfer, EveryonePermissions = 0, NextPermissions = Copy | Modify | Transfer,
                }, false, false);
            }
            Assert.That((group.GetEffectivePermissions(true) & Copy) != 0, Is.EqualTo(!holdsNoCopyItem), "the setup: the object can be copied exactly when no item blocks it");
            return group;
        }

        /// <summary>An archive of an ordinary object ("ordinary") and an object that holds an item without the copy permission ("no-copy one"); the region is then emptied, as a region that loads it fresh is.</summary>
        private string SavedArchiveThenEmptyRegion(out SceneObjectGroup noCopy)
        {
            AddObject("ordinary", false);
            noCopy = AddObject("no-copy one", true);
            string path = Path.Combine(m_dir, "region.oar");
            m_oar.Archiver.SaveArchiveAsync(path, false, null, false, CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(File.Exists(path), Is.True);
            m_oar.Scene.DeleteAllSceneObjects();
            Assert.That(m_oar.Groups(), Is.Empty, "the setup: the region is empty");
            return path;
        }

        private ArchiveLoadResult Load(string path, bool allowReassign = false)
        {
            return m_oar.Archiver.LoadArchive(path, allowReassign, false, null, CancellationToken.None, () => true, null, ArchiveLimits.Default);
        }

        [Test]
        public void ALoadWithoutTheOptionCountsTheThreeKindsApartAndLeavesTheNoCopyObjectOut()
        {
            string path = SavedArchiveThenEmptyRegion(out SceneObjectGroup noCopy);
            UUID idInArchive = noCopy.UUID;

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Debug))
            {
                ArchiveLoadResult result = Load(path);

                Assert.That((result.ObjectsInArchive, result.ObjectsLoaded, result.ObjectsSkippedNoCopy, result.ObjectsAlreadyExisted, result.Failed), Is.EqualTo((2, 1, 1, 0, false)));
                Assert.That(m_oar.Groups().Select(g => g.Name), Is.EqualTo(new[] { "ordinary" }), "the ordinary object is in, the no-copy one is out");

                string skipped = log.Messages.Single(m => m.Contains("without the copy permission") && !m.Contains(idInArchive.ToString()));
                Assert.That(skipped, Does.StartWith("[ARCHIVER]: Left out 1 scene objects because their contents hold an item without the copy permission."));
                Assert.That(skipped, Does.Contain("--allow-reassign").And.Contain("allowReassign").And.Contain("duplicate"), "it says how to load them, and the risk");
                Assert.That(log.Messages.Any(m => m.Contains("already existed")), Is.False, "nothing existed, so the line that says so is not written");
                Assert.That(log.Messages.Any(m => m.Contains("Restored 1 scene objects to the scene")), Is.True);
                Assert.That(log.Messages.Any(m => m.Contains("no-copy one") || m.Contains("ordinary")), Is.False, "no object's name is printed");

                Assert.That(log.Messages.Any(m => m.Contains(idInArchive.ToString())), Is.True, "the debug level names the left-out object by its id in the archive");
            }
        }

        [Test]
        public void TheIdsOfTheLeftOutObjectsAreNotInTheInfoOrWarningLines()
        {
            string path = SavedArchiveThenEmptyRegion(out SceneObjectGroup noCopy);
            UUID idInArchive = noCopy.UUID;

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Info))
            {
                Load(path);

                Assert.That(log.Messages.Any(m => m.Contains(idInArchive.ToString())), Is.False);
            }
        }

        [Test]
        public void TheOptionLoadsTheNoCopyObjectToo()
        {
            string path = SavedArchiveThenEmptyRegion(out _);

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Info))
            {
                ArchiveLoadResult result = Load(path, allowReassign: true);

                Assert.That((result.ObjectsInArchive, result.ObjectsLoaded, result.ObjectsSkippedNoCopy, result.ObjectsAlreadyExisted), Is.EqualTo((2, 2, 0, 0)));
                Assert.That(m_oar.Groups().Select(g => g.Name).OrderBy(n => n), Is.EqualTo(new[] { "no-copy one", "ordinary" }));
                Assert.That(log.Messages.Any(m => m.Contains("Left out")), Is.False, "nothing was left out");
            }
        }

        [Test]
        public void ANoCopyObjectThatIsStillInTheRegionStaysOnceAndIsCountedAsLeftOut()
        {
            AddObject("ordinary", false);
            AddObject("no-copy one", true);
            string path = Path.Combine(m_dir, "region.oar");
            m_oar.Archiver.SaveArchiveAsync(path, false, null, false, CancellationToken.None).GetAwaiter().GetResult();

            // The region still holds the no-copy object (a load keeps those); the archive's copy of it is not put in beside it.
            ArchiveLoadResult result = Load(path);

            Assert.That((result.ObjectsLoaded, result.ObjectsSkippedNoCopy, result.ObjectsAlreadyExisted), Is.EqualTo((1, 1, 0)));
            Assert.That(m_oar.Groups().Select(g => g.Name).OrderBy(n => n), Is.EqualTo(new[] { "no-copy one", "ordinary" }), "one of each");
        }

        [Test]
        public void ObjectsThatAlreadyExistedAreReportedWithTheLineThatNowTellsTheTruth()
        {
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Debug))
            {
                ArchiveReadRequest.ReportObjectCounts(5, 0, new List<UUID>(), 2);

                Assert.That(log.Messages, Has.Some.EqualTo("[ARCHIVER]: Restored 5 scene objects to the scene"));
                Assert.That(log.Messages, Has.Some.EqualTo("[ARCHIVER]: Ignored 2 scene objects that already existed in the scene"));
                Assert.That(log.Messages.Any(m => m.Contains("Left out")), Is.False);
            }
        }

        [Test]
        public void TheThreeCountsAreReportedApartWhenAllThreeHappen()
        {
            UUID one = UUID.Random();
            UUID two = UUID.Random();
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Debug))
            {
                ArchiveReadRequest.ReportObjectCounts(1, 2, new List<UUID> { one, two }, 1);

                Assert.That(log.Messages, Has.Some.EqualTo("[ARCHIVER]: Restored 1 scene objects to the scene"));
                Assert.That(log.Messages, Has.Some.StartsWith("[ARCHIVER]: Left out 2 scene objects because their contents hold an item without the copy permission."));
                Assert.That(log.Messages, Has.Some.EqualTo("[ARCHIVER]: Ignored 1 scene objects that already existed in the scene"));
                Assert.That(log.Messages, Has.Some.Contain(one.ToString()).And.Contain(two.ToString()), "the debug line has the ids");
            }
        }

        [Test]
        public void ALongListOfIdsIsCutAtTheDebugLine()
        {
            List<UUID> ids = Enumerable.Range(0, 500).Select(_ => UUID.Random()).ToList();
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Debug))
            {
                ArchiveReadRequest.ReportObjectCounts(0, ids.Count, ids, 0);

                string debug = log.Messages.Single(m => m.Contains(ids[0].ToString()));
                Assert.That(debug, Does.Contain("and 400 more"));
                Assert.That(debug, Does.Not.Contain(ids[499].ToString()));
            }
        }
    }
}
