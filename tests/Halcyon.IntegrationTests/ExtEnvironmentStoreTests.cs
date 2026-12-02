using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The extended (EEP) environments of a region and its parcels survive a store and a load (handoff brief 16 item 2, region database upgrade 2):
    /// every field, the text a resident wrote (an emoji in the name and in a frame's name), the version, a row with no day cycle, and the other regions' rows
    /// left alone.
    /// </summary>
    [TestFixture]
    public class ExtEnvironmentStoreTests
    {
        private const string Grin = "\U0001F600";

        private MySQLDataStore m_store;

        [SetUp]
        public void SetUp()
        {
            m_store = new MySQLDataStore();
            m_store.Initialize(HalcyonDatabase.RegionConnectionString);
        }

        [TearDown]
        public void TearDown()
        {
            m_store.Dispose();
        }

        private static StoredEnvironment Sample(UUID region, UUID parcel)
        {
            return new StoredEnvironment
            {
                RegionId = region,
                ParcelId = parcel,
                Version = 7,
                DayCycle = "{'name':'Day " + Grin + "','tracks':[[{'key_keyframe':r0,'key_name':'water:" + Grin + "'}]]}",
                DayAssetId = UUID.Random(),
                DayName = "Golden hour " + Grin,
                DayLength = 28800,
                DayOffset = 3600,
                Altitudes = new[] { 500.5, 1500.25, 2500.125 },
                Flags = 5,
                AllowParcelOverride = false,
                Source = StoredEnvironment.SourceConvertedWindlight,
            };
        }

        [Test]
        public void ARegionsEnvironmentRoundTripsWithEveryField()
        {
            StoredEnvironment sent = Sample(UUID.Random(), UUID.Zero);
            Assert.That(m_store.LoadRegionExtEnvironment(sent.RegionId), Is.Null, "nothing stored yet");

            m_store.StoreRegionExtEnvironment(sent);
            StoredEnvironment back = m_store.LoadRegionExtEnvironment(sent.RegionId);

            Assert.That(back, Is.Not.Null);
            Assert.That(back.RegionId, Is.EqualTo(sent.RegionId));
            Assert.That(back.Version, Is.EqualTo(7));
            Assert.That(back.DayCycle, Is.EqualTo(sent.DayCycle), "the day cycle's text, emoji included");
            Assert.That(back.DayAssetId, Is.EqualTo(sent.DayAssetId));
            Assert.That(back.DayName, Is.EqualTo(sent.DayName));
            Assert.That(back.DayLength, Is.EqualTo(28800));
            Assert.That(back.DayOffset, Is.EqualTo(3600));
            Assert.That(back.Altitudes, Is.EqualTo(sent.Altitudes));
            Assert.That(back.Flags, Is.EqualTo(5u));
            Assert.That(back.AllowParcelOverride, Is.False);
            Assert.That(back.Source, Is.EqualTo(StoredEnvironment.SourceConvertedWindlight));
        }

        [Test]
        public void WhatScriptsSetRoundTripsInTheRegionsRowAndInAParcelsAndNullStaysNull()
        {
            // Region upgrade 3: the layer llSetEnvironment puts on the day cycle, stored beside it.
            const string Overrides = "{'sky':{'all':{'gamma':r7}},'water':{'blur_multiplier':r0.25}}";
            StoredEnvironment region = Sample(UUID.Random(), UUID.Zero);
            StoredEnvironment parcel = Sample(region.RegionId, UUID.Random());
            region.ScriptOverrides = Overrides;
            parcel.ScriptOverrides = Overrides;
            StoredEnvironment plain = Sample(UUID.Random(), UUID.Zero);

            m_store.StoreRegionExtEnvironment(region);
            m_store.StoreParcelExtEnvironment(parcel);
            m_store.StoreRegionExtEnvironment(plain);

            Assert.That(m_store.LoadRegionExtEnvironment(region.RegionId).ScriptOverrides, Is.EqualTo(Overrides));
            Assert.That(m_store.LoadParcelExtEnvironments(region.RegionId).Single().ScriptOverrides, Is.EqualTo(Overrides));
            Assert.That(m_store.LoadRegionExtEnvironment(plain.RegionId).ScriptOverrides, Is.Null, "a row nothing was set on has none");

            region.ScriptOverrides = null;   // a person's change, or an empty list, removes them
            m_store.StoreRegionExtEnvironment(region);
            Assert.That(m_store.LoadRegionExtEnvironment(region.RegionId).ScriptOverrides, Is.Null);
            Assert.That(m_store.LoadRegionExtEnvironment(region.RegionId).DayCycle, Is.EqualTo(region.DayCycle), "the day cycle is not what the layer is");
        }

        [Test]
        public void AStoreReplacesTheRowAndARowWithNoDayCycleIsKept()
        {
            StoredEnvironment e = Sample(UUID.Random(), UUID.Zero);
            m_store.StoreRegionExtEnvironment(e);

            e.Version = 8;
            e.DayCycle = null;
            e.DayAssetId = UUID.Zero;
            e.DayName = string.Empty;
            m_store.StoreRegionExtEnvironment(e);

            StoredEnvironment back = m_store.LoadRegionExtEnvironment(e.RegionId);
            Assert.That(back.Version, Is.EqualTo(8));
            Assert.That(back.DayCycle, Is.Null, "no day cycle of its own: the shipped default is in effect, and the row still carries the version");
            Assert.That(back.DayName, Is.EqualTo(string.Empty));
        }

        [Test]
        public void ParcelEnvironmentsAreKeptPerParcelPerRegionAndGoWithTheirParcel()
        {
            UUID region = UUID.Random();
            UUID otherRegion = UUID.Random();
            StoredEnvironment first = Sample(region, UUID.Random());
            StoredEnvironment second = Sample(region, UUID.Random());
            second.DayCycle = null;   // a parcel that was reset: the row stays, so the version never falls
            StoredEnvironment foreign = Sample(otherRegion, UUID.Random());

            m_store.StoreParcelExtEnvironment(first);
            m_store.StoreParcelExtEnvironment(second);
            m_store.StoreParcelExtEnvironment(foreign);

            var mine = m_store.LoadParcelExtEnvironments(region);
            Assert.That(mine.Select(p => p.ParcelId), Is.EquivalentTo(new[] { first.ParcelId, second.ParcelId }));
            StoredEnvironment back = mine.Single(p => p.ParcelId == first.ParcelId);
            Assert.That(back.RegionId, Is.EqualTo(region));
            Assert.That(back.DayCycle, Is.EqualTo(first.DayCycle));
            Assert.That(back.DayName, Is.EqualTo(first.DayName));
            Assert.That(back.Version, Is.EqualTo(7));
            Assert.That(mine.Single(p => p.ParcelId == second.ParcelId).DayCycle, Is.Null);

            m_store.RemoveParcelExtEnvironment(first.ParcelId);
            Assert.That(m_store.LoadParcelExtEnvironments(region).Select(p => p.ParcelId), Is.EqualTo(new[] { second.ParcelId }));
            Assert.That(m_store.LoadParcelExtEnvironments(otherRegion).Select(p => p.ParcelId), Is.EqualTo(new[] { foreign.ParcelId }), "another region's parcel is not touched");
        }
    }
}
