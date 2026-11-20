using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.StarterOutfit;
using LibreMetaverse;
using LibreMetaverse.Assets;
using NUnit.Framework;

namespace Halcyon.StarterOutfit.Tests
{
    /// <summary>
    /// The six wearables, parsed back with LibreMetaverse's wearable parser (<c>AssetWearable</c>: Halcyon has no wearable parser of its own, the region passes
    /// the assets through unread) and compared with the parameter file.
    /// </summary>
    [TestFixture]
    public class WearableTests
    {
        private static readonly AvatarModel Model = AvatarModel.Load();
        private static readonly OutfitSettings Settings = OutfitSettings.Load(Repo.ParameterFile, Model);
        private static readonly IReadOnlyList<OutfitFile> Files = OutfitBuilder.Wearables(Settings);

        private static readonly (string slot, string file, int type)[] Slots =
        {
            ("shape", "starter_shape.dat", 0),
            ("skin", "starter_skin.dat", 1),
            ("hair", "starter_hair.dat", 2),
            ("eyes", "starter_eyes.dat", 3),
            ("shirt", "starter_shirt.dat", 4),
            ("pants", "starter_pants.dat", 5),
        };

        private static OutfitFile File(string name)
        {
            return Files.Single(f => f.Path == OutfitBuilder.AssetSetFolder + "/" + name);
        }

        /// <summary>AssetWearable is abstract: a body part (shape, skin, hair, eyes) or a piece of clothing, by the asset type the asset set gives it.</summary>
        private static AssetWearable Make(string file, UUID id, byte[] data)
        {
            bool bodyPart = Slots.Single(s => s.file == file).type < 4;
            return bodyPart ? (AssetWearable)new AssetBodypart(id, data) : new AssetClothing(id, data);
        }

        private static AssetWearable Parse(string slot, string file)
        {
            AssetWearable wearable = Make(file, new UUID(StarterIds.Asset(Settings.Revision, slot)), File(file).Bytes);
            Assert.That(wearable.Decode(), Is.True, file + " parses");
            return wearable;
        }

        [Test]
        public void EveryWearableParsesAndHasItsTypeAndName()
        {
            foreach ((string slot, string file, int type) in Slots)
            {
                AssetWearable wearable = Parse(slot, file);
                Assert.That((int)wearable.WearableType, Is.EqualTo(type), file);
                Assert.That(wearable.Name, Is.EqualTo(Settings.Names[slot]), file);
            }
        }

        [Test]
        public void EveryParameterOfTheFileIsInTheWearableWithItsValue()
        {
            foreach ((string slot, string file, int type) in Slots)
            {
                AssetWearable wearable = Parse(slot, file);
                IReadOnlyDictionary<int, double> expected = Settings.Parameters[slot];

                Assert.That(wearable.Params.Count, Is.EqualTo(expected.Count), file + ": the same parameters");
                foreach (KeyValuePair<int, double> p in expected)
                    Assert.That(wearable.Params[p.Key], Is.EqualTo((float)p.Value).Within(1e-4), file + " parameter " + p.Key);
            }
        }

        [Test]
        public void ADecodedWearableEncodesAndDecodesToTheSameThing()
        {
            foreach ((string slot, string file, int type) in Slots)
            {
                AssetWearable first = Parse(slot, file);
                first.Encode();
                AssetWearable second = Make(file, first.AssetID, first.AssetData);
                Assert.That(second.Decode(), Is.True, file + " parses after a round trip");

                Assert.That(second.Name, Is.EqualTo(first.Name));
                Assert.That(second.WearableType, Is.EqualTo(first.WearableType));
                Assert.That(second.Params.Keys.OrderBy(k => k), Is.EqualTo(first.Params.Keys.OrderBy(k => k)));
                foreach (KeyValuePair<int, float> p in first.Params)
                    Assert.That(second.Params[p.Key], Is.EqualTo(p.Value).Within(0.006f), "LibreMetaverse writes two decimals; " + file + " parameter " + p.Key);
                Assert.That(second.Textures.OrderBy(p => p.Key), Is.EqualTo(first.Textures.OrderBy(p => p.Key)));
            }
        }

        [Test]
        public void TheTextureSlotsAreTheViewersOwnForEachWearable()
        {
            // 0 head body paint, 1 shirt, 2 trousers, 3 iris, 4 hair, 5 upper body paint, 6 lower body paint (the viewer's texture indices).
            string invisible = "3a367d1c-bef1-6d43-7595-e88c1e3aadb3";

            Dictionary<int, string> skin = Parse("skin", "starter_skin.dat").Textures.ToDictionary(t => (int)t.Key, t => t.Value.ToString());
            Assert.That(skin.Keys.OrderBy(k => k), Is.EqualTo(new[] { 0, 5, 6 }));
            Assert.That(skin.Values, Is.All.EqualTo(invisible), "no body paint: the viewer's invisible texture in all three slots");

            Dictionary<int, string> eyes = Parse("eyes", "starter_eyes.dat").Textures.ToDictionary(t => (int)t.Key, t => t.Value.ToString());
            Assert.That(eyes, Is.EqualTo(new Dictionary<int, string> { [3] = "6522e74d-1660-4e7f-b601-6f48c1659a77" }));

            Dictionary<int, string> hair = Parse("hair", "starter_hair.dat").Textures.ToDictionary(t => (int)t.Key, t => t.Value.ToString());
            Assert.That(hair, Is.EqualTo(new Dictionary<int, string> { [4] = "7ca39b4c-bd19-4699-aff7-f93fd03d3e7b" }));

            Dictionary<int, string> shirt = Parse("shirt", "starter_shirt.dat").Textures.ToDictionary(t => (int)t.Key, t => t.Value.ToString());
            Assert.That(shirt, Is.EqualTo(new Dictionary<int, string> { [1] = StarterIds.Asset(Settings.Revision, "shirt_texture") }));

            Dictionary<int, string> pants = Parse("pants", "starter_pants.dat").Textures.ToDictionary(t => (int)t.Key, t => t.Value.ToString());
            Assert.That(pants, Is.EqualTo(new Dictionary<int, string> { [2] = StarterIds.Asset(Settings.Revision, "pants_texture") }));

            Assert.That(Parse("shape", "starter_shape.dat").Textures, Is.Empty);
        }

        [Test]
        public void TheTextFollowsTheViewersLayout()
        {
            string text = Encoding.ASCII.GetString(File("starter_shirt.dat").Bytes);

            Assert.That(text, Does.StartWith("LLWearable version 22\nStarter Shirt\n\n\tpermissions 0\n\t{\n"));
            Assert.That(text, Does.Contain("\n\tsale_info\t0\n\t{\n\t\tsale_type\tnot\n\t\tsale_price\t10\n\t}\ntype 4\nparameters 10\n"));
            Assert.That(text, Does.Contain("\ntextures 1\n1 "));
            Assert.That(text, Does.EndWith("\n"));
            Assert.That(text, Does.Not.Contain("\r"), "line feeds only, as the viewer writes them");
            Assert.That(text, Does.Contain("\n800 0.9\n"), "values are written as plain invariant numbers");
        }

        [Test]
        public void TheWearablesAreOwnedByTheLibraryOwnerWithFullPermissions()
        {
            AssetWearable wearable = Parse("shirt", "starter_shirt.dat");

            Assert.That(wearable.Creator.ToString(), Is.EqualTo("ba2a564a-f0f1-4b82-9c61-b7520bfcd09f"), "the library's owner (ADR inventory/0005)");
            Assert.That(wearable.Owner.ToString(), Is.EqualTo("ba2a564a-f0f1-4b82-9c61-b7520bfcd09f"));
            Assert.That(wearable.ForSale.ToString(), Is.EqualTo("Not"));
        }
    }
}
