using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Halcyon.StarterOutfit;
using NUnit.Framework;

namespace Halcyon.StarterOutfit.Tests
{
    /// <summary>The asset set listing and the library items the generator writes: what the rules of the dressing code (<c>DefaultOutfit</c>) require, and the two files agreeing with each other.</summary>
    [TestFixture]
    public class LibraryTests
    {
        private static readonly AvatarModel Model = AvatarModel.Load();
        private static readonly OutfitSettings Settings = OutfitSettings.Load(Repo.ParameterFile, Model);
        private static readonly IReadOnlyList<OutfitFile> Everything = OutfitBuilder.Build(Settings);

        private const string DefaultFolder = "49a10001-b9bf-11dc-95ff-0800200c9a66";

        /// <summary>The sections of a Nini-style XML file as name -> key/value pairs.</summary>
        private static List<Dictionary<string, string>> Sections(OutfitFile file)
        {
            XDocument doc = XDocument.Parse(System.Text.Encoding.UTF8.GetString(file.Bytes));
            return doc.Root.Elements("Section").Select(s =>
            {
                Dictionary<string, string> keys = s.Elements("Key").ToDictionary(k => (string)k.Attribute("Name"), k => (string)k.Attribute("Value"));
                keys["#section"] = (string)s.Attribute("Name");
                return keys;
            }).ToList();
        }

        private static List<Dictionary<string, string>> Assets => Sections(Everything.Single(f => f.Path == OutfitBuilder.AssetSetFile));

        private static List<Dictionary<string, string>> Items => Sections(Everything.Single(f => f.Path == OutfitBuilder.LibraryItemsFile));

        [Test]
        public void TheAssetSetListsTheSixWearablesAndTheTwoTexturesWithTheirIdsAndFiles()
        {
            List<Dictionary<string, string>> assets = Assets;

            Assert.That(assets.Count, Is.EqualTo(8));
            Assert.That(assets.Select(a => a["assetID"]).Distinct().Count(), Is.EqualTo(8), "every asset id is different");

            Dictionary<string, Dictionary<string, string>> byFile = assets.ToDictionary(a => a["fileName"]);
            Assert.That(byFile["starter_shape.dat"]["assetID"], Is.EqualTo(StarterIds.Asset(Settings.Revision, "shape")));
            Assert.That(byFile["starter_shape.dat"]["assetType"], Is.EqualTo("13"));
            Assert.That(byFile["starter_skin.dat"]["assetType"], Is.EqualTo("13"));
            Assert.That(byFile["starter_hair.dat"]["assetType"], Is.EqualTo("13"));
            Assert.That(byFile["starter_eyes.dat"]["assetType"], Is.EqualTo("13"));
            Assert.That(byFile["starter_shirt.dat"]["assetType"], Is.EqualTo("5"), "clothing");
            Assert.That(byFile["starter_pants.dat"]["assetType"], Is.EqualTo("5"), "clothing");
            Assert.That(byFile["starter_shirt.jp2"]["assetID"], Is.EqualTo(StarterIds.Asset(Settings.Revision, "shirt_texture")));
            Assert.That(byFile["starter_shirt.jp2"]["assetType"], Is.EqualTo("0"), "texture");
            Assert.That(byFile["starter_pants.jp2"]["assetType"], Is.EqualTo("0"), "texture");
            Assert.That(assets.All(a => a["name"].Length > 0), Is.True);
        }

        [Test]
        public void EveryFileTheAssetSetNamesIsInTheOutput()
        {
            foreach (Dictionary<string, string> asset in Assets)
                Assert.That(Everything.Any(f => f.Path == OutfitBuilder.AssetSetFolder + "/" + asset["fileName"]), Is.True, asset["fileName"]);
        }

        [Test]
        public void TheLibraryHasOneItemPerWearableWithTheWearableTypeInItsFlags()
        {
            List<Dictionary<string, string>> items = Items;

            Assert.That(items.Select(i => i["flags"]), Is.EqualTo(new[] { "0", "1", "2", "3", "4", "5" }), "shape, skin, hair, eyes, shirt, pants: one of each type");
            Assert.That(items.Select(i => i["name"]), Is.EqualTo(new[] { "Starter Shape", "Starter Skin", "Starter Hair", "Starter Eyes", "Starter Shirt", "Starter Trousers" }));
            Assert.That(items.Select(i => i["assetType"]), Is.EqualTo(new[] { "13", "13", "13", "13", "5", "5" }));
            Assert.That(items.All(i => i["inventoryType"] == "18"), Is.True, "wearables");
            Assert.That(items.All(i => i["folderID"] == DefaultFolder), Is.True, "in the Default outfit folder");
        }

        [Test]
        public void EveryItemNamesAnAssetThatTheAssetSetHolds()
        {
            HashSet<string> assetIds = Assets.Select(a => a["assetID"]).ToHashSet();

            foreach (Dictionary<string, string> item in Items)
            {
                Assert.That(assetIds, Does.Contain(item["assetID"]), item["name"] + " names an asset of the set");
                Guid id = Guid.Parse(item["assetID"]);
                Assert.That(id, Is.Not.EqualTo(Guid.Empty), "a non-zero asset id");
            }
        }

        [Test]
        public void TheItemIdsAreNewUniqueAndTheOnesTheGeneratorMakes()
        {
            List<Dictionary<string, string>> items = Items;

            Assert.That(items.Select(i => i["inventoryID"]).Distinct().Count(), Is.EqualTo(items.Count));
            Assert.That(items.Select(i => i["inventoryID"]), Is.EqualTo(new[] { "shape", "skin", "hair", "eyes", "shirt", "pants" }.Select(StarterIds.Item)));

            // None of the older starter wearables' ids (the placeholder of stage 1 and the other asset sets) is reused.
            string[] old = { "5c86b033-b9cc-11dc-95ff-0800200c9a66", "5c86b030-b9cc-11dc-95ff-0800200c9a66", "d342e6c1-b9d2-11dc-95ff-0800200c9a66", "66c41e39-38f9-f75a-024e-585989bfab73" };
            foreach (string id in old)
                Assert.That(items.Select(i => i["inventoryID"]).Concat(Assets.Select(a => a["assetID"])), Does.Not.Contain(id));
        }

        /// <summary>The rules <c>DefaultOutfit.Apply</c> refuses an outfit for (it logs a warning and leaves the account undressed).</summary>
        [Test]
        public void TheOutfitObeysTheDressingCodesRules()
        {
            List<Dictionary<string, string>> items = Items;
            int[] flags = items.Select(i => int.Parse(i["flags"])).ToArray();

            Assert.That(items.Count, Is.LessThanOrEqualTo(32), "at most 32 items");
            Assert.That(flags.Distinct().Count(), Is.EqualTo(flags.Length), "one item per wearable type");
            Assert.That(flags, Is.SupersetOf(new[] { 0, 1, 2, 3 }), "shape, skin, hair and eyes are present");
            Assert.That(flags.All(f => f < 16), Is.True, "flags below 16");
            Assert.That(items.All(i => i["assetType"] == "13" || i["assetType"] == "5"), Is.True);
        }

        [Test]
        public void TheCheckedInFilesAreWhatARegenerationWrites()
        {
            foreach (OutfitFile file in Everything)
            {
                string path = Path.Combine(Repo.Bin, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Assert.That(File.Exists(path), Is.True, file.Path + " is checked in (run: mise run starter-outfit:build)");
                Assert.That(OutfitCompare.Difference(file, File.ReadAllBytes(path)), Is.Null, file.Path + " differs from a regeneration (run: mise run starter-outfit:build, and commit the result)");
            }
        }

        [Test]
        public void AssetSetsXmlListsTheSet()
        {
            XDocument sets = XDocument.Load(Path.Combine(Repo.Bin, "assets", "AssetSets.xml"));
            string[] files = sets.Root.Elements("Section").SelectMany(s => s.Elements("Key")).Where(k => (string)k.Attribute("Name") == "file").Select(k => (string)k.Attribute("Value")).ToArray();

            Assert.That(files, Does.Contain("StarterOutfitAssetSet/StarterOutfitAssetSet.xml"));
        }

        [Test]
        public void ARegenerationInMemoryIsByteIdentical()
        {
            IReadOnlyList<OutfitFile> again = OutfitBuilder.Build(Settings);

            Assert.That(again.Select(f => f.Path), Is.EqualTo(Everything.Select(f => f.Path)));
            for (int i = 0; i < again.Count; i++)
                Assert.That(again[i].Bytes, Is.EqualTo(Everything[i].Bytes), again[i].Path);
        }
    }
}
