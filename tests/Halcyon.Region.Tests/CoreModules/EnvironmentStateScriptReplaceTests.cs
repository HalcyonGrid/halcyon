using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.Null;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// What a script's <c>llReplaceEnvironment</c> does to the stored environment (docs/environment.md "llReplaceEnvironment", brief 123 item B4): the same row, written through the same path, as a viewer's
    /// <c>PUT</c> of the same asset (so a region of the previous minor that loads it reads it as its own), with what <c>llSetEnvironment</c> layered on the environment kept, a length and an offset that
    /// can be left alone or set (an offset of 0 is a real one), and a removal that is a viewer's reset or one emptied sky track.
    /// </summary>
    [TestFixture]
    public class EnvironmentStateScriptReplaceTests
    {
        private readonly UUID m_region = UUID.Random();
        private readonly UUID m_parcel = UUID.Random();
        private readonly UUID m_owner = UUID.Random();
        private NullDataStore m_store;
        private EnvironmentState m_state;
        private readonly Dictionary<UUID, AssetBase> m_assets = new Dictionary<UUID, AssetBase>();
        private readonly HashSet<UUID> m_ownersItems = new HashSet<UUID>();

        [SetUp]
        public void SetUp()
        {
            m_assets.Clear();
            m_ownersItems.Clear();
            m_store = new NullDataStore();
            m_state = NewState(m_store);
        }

        private EnvironmentState NewState(NullDataStore store)
        {
            EnvironmentState state = new EnvironmentState(m_region, store, id => m_assets.TryGetValue(id, out AssetBase a) ? a : null, (agent, id) => agent == m_owner && m_ownersItems.Contains(id));
            Assert.That(state.Load(), Is.True);
            return state;
        }

        private UUID Asset(OSDMap settings, bool ownersItem = true)
        {
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Type = (sbyte)AssetType.Settings, Data = SettingsAsset.ToAssetBytes(settings) };
            m_assets[asset.FullID] = asset;
            if (ownersItem)
                m_ownersItems.Add(asset.FullID);
            return asset.FullID;
        }

        private static OSDMap SkyWithGamma(double gamma)
        {
            OSDMap sky = DefaultEnvironments.ClearDaySky();
            sky["gamma"] = OSD.FromReal(gamma);
            return sky;
        }

        private static OSDMap Day(string name)
        {
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            day["name"] = OSD.FromString(name);
            return day;
        }

        private static IEnumerable<double> Gammas(OSDMap env, int track = 1)
        {
            OSDMap day = (OSDMap)env["day_cycle"];
            foreach (OSD key in (OSDArray)((OSDArray)day["tracks"])[track])
                yield return ((OSDMap)((OSDMap)day["frames"])[((OSDMap)key)["key_name"].AsString()])["gamma"].AsReal();
        }

        private static string Body(OSDMap environment)
        {
            return OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = environment });
        }

        private static ScriptEnvironmentChange Gamma(float value)
        {
            return ScriptEnvironmentRules.Parse(new object[] { EnvironmentRule.SKY_GAMMA, value }, s => null);
        }

        // ---- replacing

        [Test]
        public void ASkyIsPutOnEveryTrackAndStoredAsAViewersPutStoresIt()
        {
            UUID sky = Asset(SkyWithGamma(3));

            EnvironmentUpdate update = m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, sky, -1, -1);

            Assert.That(update.Ok, Is.True, update.Message);
            Assert.That(update.Changed, Is.True);
            Assert.That(Gammas(m_state.Describe(UUID.Zero, -1)), Is.All.EqualTo(3));
            StoredEnvironment row = m_store.LoadRegionExtEnvironment(m_region);
            Assert.That(row.Source, Is.EqualTo(StoredEnvironment.SourceViewer), "a row a region of the previous minor reads as its own");
            Assert.That(row.DayCycle, Is.Not.Null);
        }

        [Test]
        public void TheRowIsTheOneAViewersPutOfTheSameAssetWrites()
        {
            UUID sky = Asset(SkyWithGamma(3));
            NullDataStore viewerStore = new NullDataStore();
            EnvironmentState viewer = NewState(viewerStore);

            Assert.That(viewer.Apply(m_owner, UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(sky) })).Ok, Is.True);
            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, sky, -1, -1).Ok, Is.True);

            StoredEnvironment byViewer = viewerStore.LoadRegionExtEnvironment(m_region);
            StoredEnvironment byScript = m_store.LoadRegionExtEnvironment(m_region);
            Assert.That(byScript.DayCycle, Is.EqualTo(byViewer.DayCycle));
            Assert.That(byScript.DayAssetId, Is.EqualTo(byViewer.DayAssetId));
            Assert.That(byScript.DayName, Is.EqualTo(byViewer.DayName));
            Assert.That(byScript.DayLength, Is.EqualTo(byViewer.DayLength));
            Assert.That(byScript.DayOffset, Is.EqualTo(byViewer.DayOffset));
            Assert.That(byScript.Version, Is.EqualTo(byViewer.Version));
            Assert.That(byScript.Source, Is.EqualTo(byViewer.Source));
            Assert.That(byScript.Flags, Is.EqualTo(byViewer.Flags));
            Assert.That(byScript.Altitudes, Is.EqualTo(byViewer.Altitudes));
        }

        [Test]
        public void AnAssetTheOwnerHasNoItemForIsNotFoundUnlessTheCallerAuthorisedIt()
        {
            UUID sky = Asset(SkyWithGamma(3), ownersItem: false);
            int version = m_state.RegionVersion;

            EnvironmentUpdate refused = m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, sky, -1, -1);

            Assert.That(refused.Ok, Is.False);
            Assert.That(refused.AssetMissing, Is.True, "the answer is the one a missing asset gets: it does not say the id exists");
            Assert.That(m_state.RegionVersion, Is.EqualTo(version));
            Assert.That(m_state.ReplaceFromScript(m_owner, true, UUID.Zero, -1, -1, sky, -1, -1).Ok, Is.True, "an item of the script's own prim is the owner's right to it");
        }

        [Test]
        public void AnAssetThatIsNotThereOrIsNotSettingsIsNotFound()
        {
            AssetBase texture = new AssetBase { FullID = UUID.Random(), Type = (sbyte)AssetType.Texture, Data = new byte[] { 1, 2, 3 } };
            m_assets[texture.FullID] = texture;
            m_ownersItems.Add(texture.FullID);

            Assert.That(m_state.ReplaceFromScript(m_owner, true, UUID.Zero, -1, -1, UUID.Random(), -1, -1).AssetMissing, Is.True);
            Assert.That(m_state.ReplaceFromScript(m_owner, true, UUID.Zero, -1, -1, texture.FullID, -1, -1).AssetMissing, Is.True);
            Assert.That(m_state.ReplaceFromScript(m_owner, true, UUID.Zero, -1, -1, UUID.Zero, -1, -1).AssetMissing, Is.True);
        }

        [Test]
        public void TheShippedDefaultsAndTheAssetTheRegionAlreadyHoldsMayBeNamedByAnyone()
        {
            m_assets[DefaultEnvironments.DayCycleAssetId] = new AssetBase { FullID = DefaultEnvironments.DayCycleAssetId, Type = (sbyte)AssetType.Settings, Data = DefaultEnvironments.AssetBytesOf(SettingsKind.DayCycle) };

            EnvironmentUpdate update = m_state.ReplaceFromScript(UUID.Random(), false, UUID.Zero, -1, -1, DefaultEnvironments.DayCycleAssetId, -1, -1);

            Assert.That(update.AssetMissing, Is.False, "a default is the library's");
            Assert.That(update.Ok, Is.True, update.Message);
        }

        [Test]
        public void WhatScriptsLayeredOnTheEnvironmentSurvivesTheReplacement()
        {
            Assert.That(m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f)).Ok, Is.True);
            UUID sky = Asset(SkyWithGamma(3));

            EnvironmentUpdate update = m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, sky, -1, -1);

            Assert.That(update.Ok, Is.True);
            Assert.That(Gammas(m_state.Describe(UUID.Zero, -1)), Is.All.EqualTo(7), "the layer is on the new day");
            Assert.That(m_store.LoadRegionExtEnvironment(m_region).ScriptOverrides, Is.Not.Null.And.Not.Empty);
            Assert.That(Gammas(m_state.Describe(UUID.Zero, -1, withScriptOverrides: false)), Is.All.EqualTo(3), "and the day under it is the asset's");
        }

        [Test]
        public void ASkyOnTheWaterTrackAndAWaterOnASkyTrackAreRefusedAndChangeNothing()
        {
            UUID sky = Asset(SkyWithGamma(3));
            UUID water = Asset(DefaultEnvironments.CalmWater());
            int version = m_state.RegionVersion;

            EnvironmentUpdate skyOnWater = m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, 0, sky, -1, -1);
            EnvironmentUpdate waterOnSky = m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, 2, water, -1, -1);

            Assert.That(skyOnWater.Ok, Is.False);
            Assert.That(skyOnWater.AssetMissing, Is.False, "the asset is there: it is the combination that is wrong");
            Assert.That(waterOnSky.Ok, Is.False);
            Assert.That(m_state.RegionVersion, Is.EqualTo(version));
        }

        [Test]
        public void AWaterGoesOnTheWaterTrackAndASkyOnOneSkyTrackLeavesTheOthers()
        {
            UUID sky = Asset(SkyWithGamma(3));
            UUID water = Asset(DefaultEnvironments.CalmWater());
            UUID day = Asset(Day("A day"));
            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, day, -1, -1).Ok, Is.True);

            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, 0, water, -1, -1).Ok, Is.True);
            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, 2, sky, -1, -1).Ok, Is.True);

            OSDMap env = m_state.Describe(UUID.Zero, -1);
            Assert.That(Gammas(env, 2), Is.All.EqualTo(3), "track 2 is the asset's sky");
            Assert.That(Gammas(env, 1), Is.Not.Empty.And.None.EqualTo(3), "the ground track is the day's own");
        }

        // ---- the length and the offset

        [Test]
        public void ALengthAndAnOffsetAreSetAndMinusOneLeavesThemAsTheyAre()
        {
            UUID sky = Asset(SkyWithGamma(3));

            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, sky, 21600, 3600).Ok, Is.True);
            OSDMap env = m_state.Describe(UUID.Zero, -1);
            Assert.That(env["day_length"].AsInteger(), Is.EqualTo(21600));
            Assert.That(env["day_offset"].AsInteger(), Is.EqualTo(3600));

            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, sky, -1, -1).Ok, Is.True);
            env = m_state.Describe(UUID.Zero, -1);
            Assert.That(env["day_length"].AsInteger(), Is.EqualTo(21600));
            Assert.That(env["day_offset"].AsInteger(), Is.EqualTo(3600));
        }

        [Test]
        public void AnOffsetOfZeroIsUtcAndNotAnOffsetLeftAlone()
        {
            UUID sky = Asset(SkyWithGamma(3));

            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, sky, -1, 0).Ok, Is.True);

            Assert.That(m_state.Describe(UUID.Zero, -1)["day_offset"].AsInteger(), Is.EqualTo(0));
        }

        [TestCase(86400, 0)]
        [TestCase(90000, 3600)]
        [TestCase(43200, 43200)]
        [TestCase(-5, 57600)]
        public void AnOffsetIsTakenAsATimeOfDayAndAnyNegativeOneLeavesItAlone(int given, int stored)
        {
            UUID sky = Asset(SkyWithGamma(3));

            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, sky, -1, given).Ok, Is.True);

            Assert.That(m_state.Describe(UUID.Zero, -1)["day_offset"].AsInteger(), Is.EqualTo(stored));
        }

        [TestCase(0)]
        [TestCase(100)]
        [TestCase(-2)]
        [TestCase(604801)]
        public void ALengthOutsideTheRangeTheRegionKeepsIsRefusedAndChangesNothing(int length)
        {
            UUID sky = Asset(SkyWithGamma(3));
            int version = m_state.RegionVersion;

            EnvironmentUpdate update = m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, sky, length, -1);

            Assert.That(update.Ok, Is.False);
            Assert.That(update.AssetMissing, Is.False);
            Assert.That(m_state.RegionVersion, Is.EqualTo(version));
            Assert.That(Gammas(m_state.Describe(UUID.Zero, -1)), Is.All.EqualTo(1), "the sky was not put on either: the whole call or none of it");
        }

        [Test]
        public void ATrackThatDoesNotExistIsRefused()
        {
            UUID sky = Asset(SkyWithGamma(3));

            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, 5, sky, -1, -1).Ok, Is.False);
            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -2, sky, -1, -1).Ok, Is.False);
        }

        // ---- a call that changes nothing

        [Test]
        public void AReplacementThatLeavesTheRowAsItWasStoresNothingAndRaisesNoVersion()
        {
            UUID sky = Asset(SkyWithGamma(3));
            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, sky, 21600, 3600).Ok, Is.True);
            int version = m_state.RegionVersion;

            EnvironmentUpdate again = m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, sky, 21600, 3600);

            Assert.That(again.Ok, Is.True);
            Assert.That(again.Changed, Is.False, "a script that repeats itself costs a comparison, and nobody is told");
            Assert.That(m_state.RegionVersion, Is.EqualTo(version));
        }

        // ---- a parcel

        [Test]
        public void AParcelWithNoEnvironmentOfItsOwnIsGivenOneByTheReplacementAndKeepsTheRegionsOtherTracks()
        {
            UUID sky = Asset(SkyWithGamma(3));

            EnvironmentUpdate update = m_state.ReplaceFromScript(m_owner, false, m_parcel, 3, 1, sky, -1, -1);

            Assert.That(update.Ok, Is.True, update.Message);
            Assert.That(m_state.HasOwnEnvironment(m_parcel), Is.True);
            Assert.That(m_state.ParcelVersion(m_parcel), Is.GreaterThan(0));
            Assert.That(Gammas(m_state.Describe(m_parcel, 3), 1), Is.All.EqualTo(3));
            Assert.That(m_store.LoadParcelExtEnvironments(m_region).Single().ParcelId, Is.EqualTo(m_parcel));
        }

        // ---- removing

        [Test]
        public void RemovingAllTracksOfAParcelPutsItBackToTheRegionsEnvironment()
        {
            UUID sky = Asset(SkyWithGamma(3));
            Assert.That(m_state.ReplaceFromScript(m_owner, false, m_parcel, 3, -1, sky, -1, -1).Ok, Is.True);

            EnvironmentUpdate update = m_state.RemoveFromScript(m_parcel, 3, -1);

            Assert.That(update.Ok, Is.True);
            Assert.That(update.Changed, Is.True);
            Assert.That(m_state.HasOwnEnvironment(m_parcel), Is.False);
            Assert.That(m_state.Describe(m_parcel, 3)["is_default"].AsBoolean(), Is.True);
        }

        [Test]
        public void RemovingAParcelsEnvironmentThatHasNoneChangesNothing()
        {
            int version = m_state.ParcelVersion(m_parcel);

            EnvironmentUpdate update = m_state.RemoveFromScript(m_parcel, 3, -1);

            Assert.That(update.Ok, Is.True);
            Assert.That(update.Changed, Is.False);
            Assert.That(m_state.ParcelVersion(m_parcel), Is.EqualTo(version));
            Assert.That(m_store.LoadParcelExtEnvironments(m_region), Is.Empty, "no row is made to remove nothing");
        }

        [Test]
        public void RemovingAllTracksOfTheRegionIsAViewersResetToTheDefaultDay()
        {
            UUID sky = Asset(SkyWithGamma(3));
            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, sky, 21600, 3600).Ok, Is.True);

            EnvironmentUpdate update = m_state.RemoveFromScript(UUID.Zero, -1, -1);

            Assert.That(update.Ok, Is.True);
            OSDMap env = m_state.Describe(UUID.Zero, -1);
            Assert.That(env["is_default"].AsBoolean(), Is.True);
            Assert.That(env["day_length"].AsInteger(), Is.EqualTo(14400));
            Assert.That(env["day_offset"].AsInteger(), Is.EqualTo(57600));
        }

        [Test]
        public void ASkyTrackAboveTheGroundIsEmptiedAndTheOthersStay()
        {
            UUID day = Asset(Day("A day"));
            UUID sky = Asset(SkyWithGamma(3));
            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, day, -1, -1).Ok, Is.True);
            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, 2, sky, -1, -1).Ok, Is.True);
            Assert.That(Gammas(m_state.Describe(UUID.Zero, -1), 2), Is.Not.Empty);

            EnvironmentUpdate update = m_state.RemoveFromScript(UUID.Zero, -1, 2);

            Assert.That(update.Ok, Is.True);
            Assert.That(update.Changed, Is.True);
            OSDMap env = m_state.Describe(UUID.Zero, -1);
            Assert.That(Gammas(env, 2), Is.Empty);
            Assert.That(Gammas(env, 1), Is.Not.Empty, "the ground track stays");
        }

        [Test]
        public void EmptyingATrackThatIsAlreadyEmptyChangesNothing()
        {
            int version = m_state.RegionVersion;

            EnvironmentUpdate update = m_state.RemoveFromScript(UUID.Zero, -1, 3);

            Assert.That(update.Ok, Is.True);
            Assert.That(update.Changed, Is.False);
            Assert.That(m_state.RegionVersion, Is.EqualTo(version));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(5)]
        [TestCase(-2)]
        public void TheWaterTheGroundTrackAndAnImpossibleTrackCannotBeRemovedHere(int track)
        {
            Assert.That(m_state.RemoveFromScript(UUID.Zero, -1, track).Ok, Is.False);
        }

        // ---- the mix of releases

        [Test]
        public void ARowAReplacementWroteLoadsAgainWithEverythingItHeld()
        {
            UUID sky = Asset(SkyWithGamma(3));
            Assert.That(m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f)).Ok, Is.True);
            Assert.That(m_state.ReplaceFromScript(m_owner, false, UUID.Zero, -1, -1, sky, 21600, 3600).Ok, Is.True);

            EnvironmentState restarted = NewState(m_store);

            Assert.That(Gammas(restarted.Describe(UUID.Zero, -1)), Is.All.EqualTo(7));
            Assert.That(restarted.Describe(UUID.Zero, -1)["day_length"].AsInteger(), Is.EqualTo(21600));
            Assert.That(restarted.RegionVersion, Is.EqualTo(m_state.RegionVersion));
        }

        [Test]
        public void TheStoredRowHasNoMemberTheTablesDoNotAlreadyHave()
        {
            // The row a replacement writes is a StoredEnvironment, the one type a viewer's change writes: a member added to it would be a column added to a table (ADR 0047).
            string[] members = typeof(StoredEnvironment).GetFields().Where(f => !f.IsLiteral).Select(f => f.Name).OrderBy(n => n).ToArray();
            Assert.That(members, Is.EqualTo(new[] { "AllowParcelOverride", "Altitudes", "DayAssetId", "DayCycle", "DayLength", "DayName", "DayOffset", "Flags", "ParcelId", "RegionId", "ScriptOverrides", "Source", "Version" }));
        }
    }
}
