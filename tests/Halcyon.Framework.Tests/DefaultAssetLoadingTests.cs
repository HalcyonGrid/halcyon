using System;
using System.IO;
using System.Linq;
using Chattel;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The default asset sets listed by AssetSets.xml are stored once, and a set added to the list later is stored at the next start, with a marker recording which sets have been stored. Assets
    /// already held are never replaced; a set already stored is not read again (the tests delete its files to show it).
    /// </summary>
    [TestFixture]
    public class DefaultAssetLoadingTests
    {
        private string m_directory;
        private string m_assets;
        private string m_store;

        [SetUp]
        public void SetUp()
        {
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-defaultassets-" + Guid.NewGuid().ToString("N"));
            m_assets = Path.Combine(m_directory, "assets");
            m_store = Path.Combine(m_directory, "store");
            Directory.CreateDirectory(m_assets);
            Directory.CreateDirectory(m_store);
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(m_directory, true); } catch (IOException) { }
        }

        private string SetsFile => Path.Combine(m_assets, "AssetSets.xml");

        private string Marker => string.Equals(Util.dataDir(), ".", StringComparison.Ordinal)
            ? SetsFile + ".loaded"
            : Path.Combine(Util.dataDir(), "AssetSets.xml.loaded");

        private AssetStore NewStore()
        {
            return new AssetStore(new ChattelConfiguration(m_store));
        }

        /// <summary>Writes a set of one asset (folder, set file, data file) and returns the asset's id.</summary>
        private UUID WriteSet(string name, byte[] data)
        {
            UUID id = UUID.Random();
            string folder = Path.Combine(m_assets, name);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, name + ".xml"),
                "<Nini><Section Name=\"" + name + " asset\"><Key Name=\"assetID\" Value=\"" + id + "\"/><Key Name=\"name\" Value=\"" + name + "\"/>"
                + "<Key Name=\"assetType\" Value=\"0\"/><Key Name=\"fileName\" Value=\"data.bin\"/></Section></Nini>");
            File.WriteAllBytes(Path.Combine(folder, "data.bin"), data);
            return id;
        }

        private void ListSets(params string[] names)
        {
            File.WriteAllText(SetsFile, "<Nini>" + string.Concat(names.Select(n => "<Section Name=\"" + n + " set\"><Key Name=\"file\" Value=\"" + n + "/" + n + ".xml\"/></Section>")) + "</Nini>");
        }

        private void RemoveFiles(string name)
        {
            Directory.Delete(Path.Combine(m_assets, name), true);
        }

        private static bool Holds(AssetStore store, UUID id)
        {
            return store.GetAsset(id, AssetRequestInfo.InternalRequest()) != null;
        }

        [Test]
        public void TheFirstStartStoresEverySetAndWritesTheMarker()
        {
            UUID one = WriteSet("One", new byte[] { 1 });
            UUID two = WriteSet("Two", new byte[] { 2 });
            ListSets("One", "Two");
            AssetStore store = NewStore();

            store.LoadDefaultAssets(SetsFile);

            Assert.That(Holds(store, one), Is.True);
            Assert.That(Holds(store, two), Is.True);
            Assert.That(File.Exists(Marker), Is.True);
            Assert.That(File.ReadAllLines(Marker), Is.EquivalentTo(new[] { "One/One.xml", "Two/Two.xml" }), "the marker names the sets stored");
        }

        [Test]
        public void ASetAddedToTheListLaterIsStoredAndTheOnesAlreadyStoredAreNotReadAgain()
        {
            UUID one = WriteSet("One", new byte[] { 1 });
            ListSets("One");
            AssetStore store = NewStore();
            store.LoadDefaultAssets(SetsFile);
            RemoveFiles("One"); // reading it again would fail: its file is gone

            UUID two = WriteSet("Two", new byte[] { 2 });
            ListSets("One", "Two");
            Assert.DoesNotThrow(() => store.LoadDefaultAssets(SetsFile));

            Assert.That(Holds(store, one), Is.True, "the first set's asset is still held");
            Assert.That(Holds(store, two), Is.True, "the new set is stored");
            Assert.That(File.ReadAllLines(Marker), Is.EquivalentTo(new[] { "One/One.xml", "Two/Two.xml" }));
        }

        [Test]
        public void AStartWithNothingNewStoresNothingAndLeavesTheMarkerAlone()
        {
            WriteSet("One", new byte[] { 1 });
            WriteSet("Two", new byte[] { 2 });
            ListSets("One", "Two");
            AssetStore store = NewStore();
            store.LoadDefaultAssets(SetsFile);
            string before = File.ReadAllText(Marker);
            DateTime when = File.GetLastWriteTimeUtc(Marker);
            RemoveFiles("One");
            RemoveFiles("Two");

            Assert.DoesNotThrow(() => store.LoadDefaultAssets(SetsFile), "nothing is read, so the missing files do not matter");

            Assert.That(File.ReadAllText(Marker), Is.EqualTo(before));
            Assert.That(File.GetLastWriteTimeUtc(Marker), Is.EqualTo(when));
        }

        [Test]
        public void AnEmptyMarkerFromAnEarlierVersionStoresEverySetOnceWithoutReplacingWhatIsHeld()
        {
            UUID one = WriteSet("One", new byte[] { 1 });
            ListSets("One");
            AssetStore store = NewStore();
            store.LoadDefaultAssets(SetsFile);

            // What the marker was before it named the sets: an empty file.
            File.WriteAllText(Marker, string.Empty);
            File.WriteAllBytes(Path.Combine(m_assets, "One", "data.bin"), new byte[] { 9, 9, 9 });
            UUID two = WriteSet("Two", new byte[] { 2 });
            ListSets("One", "Two");

            store.LoadDefaultAssets(SetsFile);

            Assert.That(store.GetAsset(one, AssetRequestInfo.InternalRequest()).Data, Is.EqualTo(new byte[] { 1 }), "a held asset is kept, not replaced");
            Assert.That(Holds(store, two), Is.True, "the new set is stored");
            Assert.That(File.ReadAllLines(Marker), Is.EquivalentTo(new[] { "One/One.xml", "Two/Two.xml" }));
        }

        [Test]
        public void ASetThatCouldNotBeStoredIsNotRecordedSoTheNextStartTriesItAgain()
        {
            UUID good = WriteSet("Good", new byte[] { 1 });
            UUID bad = WriteSet("Bad", new byte[] { 2 });
            string badXml = Path.Combine(m_assets, "Bad", "Bad.xml");
            string fixedXml = File.ReadAllText(badXml);
            File.WriteAllText(badXml, fixedXml.Replace("fileName\" Value=\"data.bin\"", "fileName\" Value=\"\"")); // an asset with no file: no data, so it cannot be stored
            ListSets("Good", "Bad");
            AssetStore store = NewStore();

            store.LoadDefaultAssets(SetsFile);

            Assert.That(Holds(store, good), Is.True);
            Assert.That(File.ReadAllLines(Marker), Is.EqualTo(new[] { "Good/Good.xml" }), "only the set stored in full is recorded");

            File.WriteAllText(badXml, fixedXml);
            RemoveFiles("Good");
            store.LoadDefaultAssets(SetsFile);

            Assert.That(Holds(store, bad), Is.True, "stored at the next start");
            Assert.That(File.ReadAllLines(Marker), Is.EquivalentTo(new[] { "Good/Good.xml", "Bad/Bad.xml" }));
        }

        [Test]
        public void EveryAssetOfTheShippedSetsHasItsData()
        {
            // A set with a missing file would now be reported (and retried) at every start instead of being stored without data.
            string sets = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "bin", "assets", "AssetSets.xml"));
            if (!File.Exists(sets))
            {
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
                    Assert.Fail("bin/assets/AssetSets.xml not found from the test directory: " + sets);
                Assert.Ignore("bin/ not found from the test directory");
            }

            int count = 0;
            new Halcyon.Framework.AssetLoader.Filesystem.AssetLoaderFileSystem().ForEachDefaultXmlAssetSet(sets, set => true, (set, assets) =>
            {
                foreach (AssetBase asset in assets)
                {
                    count++;
                    Assert.That(asset.Data, Is.Not.Null, set + ": " + asset.FullID + " '" + asset.Name + "'");
                }
            });

            Assert.That(count, Is.GreaterThan(100));
        }
    }
}
