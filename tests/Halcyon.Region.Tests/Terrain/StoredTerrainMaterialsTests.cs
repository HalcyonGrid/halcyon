using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework.Materials;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Terrain
{
    /// <summary>
    /// The stored form of a region's terrain overrides and the null store (handoff brief 61 stage T1, ADR 0043 point 1): the blob is a list of the same override record ADR 0042 stores for a
    /// face, read through <see cref="GltfOverride.Normalise"/>, a slot of 4 or more dropped, a corrupt blob read as none.
    /// </summary>
    [TestFixture]
    public class StoredTerrainMaterialsTests
    {
        private static GltfOverride Slot(uint face, float roughness)
        {
            return new GltfOverride { Face = face, Roughness = roughness, BaseColorTransform = new GltfTextureTransform { Scale = new[] { 2f, 3f }, Rotation = 0.5f } };
        }

        [Test]
        public void FourOverridesRoundTrip()
        {
            List<GltfOverride> sent = new List<GltfOverride> { Slot(0, 0.1f), Slot(1, 0.2f), Slot(2, 0.3f), Slot(3, 0.4f) };

            List<GltfOverride> back = StoredTerrainMaterials.DecodeOverrides(StoredTerrainMaterials.EncodeOverrides(sent), out Exception corrupt);

            Assert.That(corrupt, Is.Null);
            Assert.That(back, Is.EqualTo(sent));
        }

        [Test]
        public void NoOverridesIsNoBlob()
        {
            Assert.That(StoredTerrainMaterials.EncodeOverrides(new List<GltfOverride>()), Is.Null);
            Assert.That(StoredTerrainMaterials.DecodeOverrides(null, out Exception corrupt), Is.Empty);
            Assert.That(corrupt, Is.Null);
        }

        [Test]
        public void ASlotOfFourOrMoreIsDropped()
        {
            List<GltfOverride> sent = new List<GltfOverride> { Slot(0, 0.1f), Slot(4, 0.2f), Slot(5, 0.25f), Slot(44, 0.3f), Slot(100, 0.4f) };

            List<GltfOverride> back = StoredTerrainMaterials.DecodeOverrides(StoredTerrainMaterials.EncodeOverrides(sent), out _);

            Assert.That(back.Select(o => o.Face), Is.EqualTo(new uint[] { 0 }));
        }

        [Test]
        public void ARecordThatFailsNormaliseOrIsEmptyOrRepeatsASlotIsDropped()
        {
            List<GltfOverride> sent = new List<GltfOverride>
            {
                new GltfOverride { Face = 0, Metallic = float.NaN },
                new GltfOverride { Face = 1 },
                Slot(2, 0.2f),
                Slot(2, 0.9f),
            };

            List<GltfOverride> back = StoredTerrainMaterials.DecodeOverrides(StoredTerrainMaterials.EncodeOverrides(sent), out _);

            Assert.That(back, Has.Count.EqualTo(1));
            Assert.That(back[0].Roughness, Is.EqualTo(0.2f), "the first record for a slot stays");
        }

        [Test]
        public void ANumberOutOfRangeIsClampedWhenRead()
        {
            List<GltfOverride> sent = new List<GltfOverride> { new GltfOverride { Face = 0, Metallic = 9f, AlphaMode = 7 } };

            List<GltfOverride> back = StoredTerrainMaterials.DecodeOverrides(StoredTerrainMaterials.EncodeOverrides(sent), out _);

            Assert.That(back[0].Metallic, Is.EqualTo(1f));
            Assert.That(back[0].AlphaMode, Is.EqualTo(2));
        }

        [Test]
        public void ACorruptBlobReadsAsNoneAndReportsTheFailure()
        {
            // Field 1, length-delimited, a length the rest cannot satisfy.
            byte[] garbage = { 0x0A, 0xFF, 0x7F, 0x01, 0x02 };

            List<GltfOverride> back = StoredTerrainMaterials.DecodeOverrides(garbage, out Exception corrupt);

            Assert.That(back, Is.Empty);
            Assert.That(corrupt, Is.Not.Null);
        }

        [Test]
        public void AHandBuiltBlobInTheStoredFormatIsRead()
        {
            // Field 1 of the container (0x0A, a length) holds one override: face (field 1) 2, roughness (field 9, a float) 0.5. Written by hand so a change of the field numbers fails here.
            byte[] blob = { 0x0A, 0x07, 0x08, 0x02, 0x4D, 0x00, 0x00, 0x00, 0x3F };

            List<GltfOverride> back = StoredTerrainMaterials.DecodeOverrides(blob, out Exception corrupt);

            Assert.That(corrupt, Is.Null);
            Assert.That(back, Has.Count.EqualTo(1));
            Assert.That(back[0].Face, Is.EqualTo(2u));
            Assert.That(back[0].Roughness, Is.EqualTo(0.5f));
        }

        [Test]
        public void ASetIsAllFourNonNullIds()
        {
            UUID a = UUID.Random();
            Assert.That(new StoredTerrainMaterials().HasMaterials, Is.False);
            Assert.That(new StoredTerrainMaterials { Materials = new[] { a, a, a, a } }.HasMaterials, Is.True);
            Assert.That(new StoredTerrainMaterials { Materials = new[] { a, a, a, UUID.Zero } }.HasMaterials, Is.False);
            Assert.That(new StoredTerrainMaterials { Materials = new[] { a, a, a } }.HasMaterials, Is.False);
        }

        [Test]
        public void TheNullStoreKeepsWhatWasStoredAsACopyAndClearsIt()
        {
            Halcyon.Data.Null.NullDataStore store = new Halcyon.Data.Null.NullDataStore();
            UUID region = UUID.Random();
            Assert.That(store.LoadTerrainMaterials(region), Is.Null);

            UUID a = UUID.Random();
            StoredTerrainMaterials sent = new StoredTerrainMaterials { Materials = new[] { a, a, a, a }, Overrides = { Slot(1, 0.5f) } };
            store.StoreTerrainMaterials(region, sent);
            sent.Overrides.Clear();

            StoredTerrainMaterials back = store.LoadTerrainMaterials(region);
            Assert.That(back.Materials, Is.EqualTo(new[] { a, a, a, a }));
            Assert.That(back.Overrides, Has.Count.EqualTo(1), "the store holds a copy");

            store.ClearTerrainMaterials(region);
            Assert.That(store.LoadTerrainMaterials(region), Is.Null);
        }
    }
}
