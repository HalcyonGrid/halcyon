using System.Linq;

using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The avatar's baked texture slots (handoff brief 15, Bakes on Mesh). A viewer that finds the region announcing
    /// <c>BakesOnMeshEnabled</c> bakes eleven slots instead of six: the entries 8 to 11, 19 and 20 as ever, and left arm,
    /// left leg and aux 1 to 3 at 40 to 44 (<c>ETextureIndex</c> of the viewer's avatar appearance definitions). The
    /// appearance keeps its textures as one texture entry, which holds all 45 faces, so a row stored before this change
    /// loads as it did and its extra slots are simply not baked.
    /// </summary>
    [TestFixture]
    public class AvatarBakeSlotTests
    {
        private static readonly byte[] SixBakes = { 8, 9, 10, 11, 19, 20 };
        private static readonly byte[] ExtraBakes = { 40, 41, 42, 43, 44 };

        private static Primitive.TextureEntry AllElevenBaked(out UUID[] ids)
        {
            Primitive.TextureEntry texture = AvatarAppearance.GetDefaultTexture();
            ids = new UUID[AvatarAppearance.BAKE_INDICES.Length];
            for (int i = 0; i < ids.Length; i++)
            {
                ids[i] = UUID.Random();
                texture.CreateFace(AvatarAppearance.BAKE_INDICES[i]).TextureID = ids[i];
            }
            return texture;
        }

        [Test]
        public void TheBakedSlotsAreTheSixOldOnesAndTheFiveBakesOnMeshAdds()
        {
            Assert.That(AvatarAppearance.BAKE_INDICES, Is.EqualTo(SixBakes.Concat(ExtraBakes).ToArray()));
            Assert.That(AvatarAppearance.TEXTURE_COUNT, Is.EqualTo(45), "the viewer's TEX_NUM_INDICES");
            Assert.That(AvatarAppearance.BAKE_INDICES, Is.All.LessThan(AvatarAppearance.TEXTURE_COUNT));
        }

        [Test]
        public void ASlotIsABakeOnlyIfTheListNamesIt()
        {
            foreach (byte index in AvatarAppearance.BAKE_INDICES)
                Assert.That(AvatarAppearance.IsBakeIndex(index), Is.True, index.ToString());

            // Local textures (the body paint, the clothing, the alpha and tattoo layers) are never baked slots.
            foreach (int index in Enumerable.Range(0, 256).Except(AvatarAppearance.BAKE_INDICES.Select(i => (int)i)))
                Assert.That(AvatarAppearance.IsBakeIndex(index), Is.False, index.ToString());
        }

        [Test]
        public void ChangingOnlyAnExtraBakeCountsAsAChange()
        {
            UUID[] ids;
            AvatarAppearance appearance = new AvatarAppearance(UUID.Random());
            Assert.That(appearance.SetTextureEntries(AllElevenBaked(out ids)), Is.True, "the first set of all eleven");

            Primitive.TextureEntry again = new Primitive.TextureEntry(appearance.Texture.GetBytes(), 0, appearance.Texture.GetBytes().Length);
            Assert.That(appearance.SetTextureEntries(again), Is.False, "the same bakes again");

            Primitive.TextureEntry changed = new Primitive.TextureEntry(appearance.Texture.GetBytes(), 0, appearance.Texture.GetBytes().Length);
            changed.CreateFace(44).TextureID = UUID.Random();
            Assert.That(appearance.SetTextureEntries(changed), Is.True, "only aux 3 differs");
        }

        [Test]
        public void AllElevenBakesSurviveEveryFormTheAppearanceTravelsIn()
        {
            UUID[] ids;
            AvatarAppearance appearance = new AvatarAppearance(UUID.Random());
            appearance.SetTextureEntries(AllElevenBaked(out ids));

            AvatarAppearance[] copies =
            {
                new AvatarAppearance(appearance),                               // a crossing and a bot outfit
                new AvatarAppearance(appearance.ToHashTable()),                 // the region to the user server, and the stored row
                new AvatarAppearance(appearance.Pack()),                        // the packed form
            };

            foreach (AvatarAppearance copy in copies)
                for (int i = 0; i < ids.Length; i++)
                    Assert.That(copy.Texture.FaceTextures[AvatarAppearance.BAKE_INDICES[i]]?.TextureID, Is.EqualTo(ids[i]), "slot " + AvatarAppearance.BAKE_INDICES[i]);
        }

        [Test]
        public void AnAppearanceStoredWithOnlyTheSixOldBakesLoadsAsItDidAndTheExtraSlotsAreEmpty()
        {
            // What a row written before Bakes on Mesh holds: the default entry, the six bakes, nothing at 40 to 44.
            Primitive.TextureEntry old = AvatarAppearance.GetDefaultTexture();
            UUID[] six = SixBakes.Select(i => UUID.Random()).ToArray();
            for (int i = 0; i < SixBakes.Length; i++)
                old.CreateFace(SixBakes[i]).TextureID = six[i];
            AvatarAppearance stored = new AvatarAppearance(UUID.Random());
            stored.SetTextureEntries(old);

            AvatarAppearance loaded = new AvatarAppearance(stored.ToHashTable());

            for (int i = 0; i < SixBakes.Length; i++)
                Assert.That(loaded.Texture.FaceTextures[SixBakes[i]].TextureID, Is.EqualTo(six[i]));
            foreach (byte extra in ExtraBakes)
                Assert.That(loaded.Texture.FaceTextures[extra], Is.Null.Or.Property("TextureID").EqualTo(AppearanceManager.DEFAULT_AVATAR_TEXTURE),
                    "slot " + extra + " holds nothing, so the viewer shows what it bakes itself");
        }

        [Test]
        public void ThePackedFormOfAnOlderRegionWith21EntriesStillUnpacks()
        {
            // A region before this change wrote 21 textures; the new reader takes what is there and leaves the rest empty.
            AvatarAppearance appearance = new AvatarAppearance(UUID.Random());
            LibreMetaverse.StructuredData.OSDMap packed = appearance.Pack();
            LibreMetaverse.StructuredData.OSDArray textures = (LibreMetaverse.StructuredData.OSDArray)packed["textures"];
            while (textures.Count > 21)
                textures.RemoveAt(textures.Count - 1);

            AvatarAppearance unpacked = new AvatarAppearance(packed);

            Assert.That(unpacked.Texture.FaceTextures.Length, Is.EqualTo(45));
            Assert.That(unpacked.Owner, Is.EqualTo(appearance.Owner));
        }

        [Test]
        public void ABakesOnMeshViewersUniversalWearableIsAcceptedAndNotKept()
        {
            AvatarAppearance appearance = new AvatarAppearance(UUID.Random());
            UUID item = UUID.Random();

            appearance.SetWearables(new System.Collections.Generic.List<AvatarWearable>(appearance.GetWearables())
            {
                new AvatarWearable(AvatarWearable.UNIVERSAL, item, UUID.Random()),
            });

            Assert.That(appearance.GetWearableForItem(item), Is.Null, "the wearable the viewer puts on from its Current Outfit folder is not part of the stored appearance");
            Assert.That(appearance.GetWearables().Select(w => w.WearableType), Is.All.LessThan(AvatarWearable.MAX_WEARABLES));
            Assert.That(appearance.GetWearableOfType(AvatarWearable.BODY).ItemID, Is.Not.EqualTo(UUID.Zero), "and the rest of the outfit is untouched");
        }

        [Test]
        public void AllElevenBakesCrossToTheNextRegionInTheAgentDataMessage()
        {
            UUID[] ids;
            AvatarAppearance appearance = new AvatarAppearance(UUID.Random());
            appearance.SetTextureEntries(AllElevenBaked(out ids));
            AgentData sent = new AgentData { AgentID = appearance.Owner, Appearance = appearance };

            AgentData received = new AgentData();
            received.Unpack(sent.Pack());

            for (int i = 0; i < ids.Length; i++)
                Assert.That(received.Appearance.Texture.FaceTextures[AvatarAppearance.BAKE_INDICES[i]]?.TextureID, Is.EqualTo(ids[i]), "slot " + AvatarAppearance.BAKE_INDICES[i]);
        }
    }
}
