using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Runtime.CompilerServices;
using Halcyon.Data.Null;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// What a script's <c>llSetEnvironment</c> does to the stored environment (docs/environment.md "llSetEnvironment"): the overrides are a layer on the day cycle that a viewer reads and a script reads
    /// back, stored in the same row through the same path as a viewer's edit (and so surviving a restart), counted in the version, gone when a person edits or resets the environment, and never
    /// changing the day cycle the row holds.
    /// </summary>
    [TestFixture]
    public class EnvironmentStateScriptOverridesTests
    {
        private readonly UUID m_region = UUID.Random();
        private readonly UUID m_parcel = UUID.Random();
        private NullDataStore m_store;
        private EnvironmentState m_state;

        [SetUp]
        public void SetUp()
        {
            m_store = new NullDataStore();
            m_state = NewState(m_store);
        }

        private EnvironmentState NewState(NullDataStore store)
        {
            EnvironmentState state = new EnvironmentState(m_region, store, id => null);
            Assert.That(state.Load(), Is.True);
            return state;
        }

        private static ScriptEnvironmentChange Gamma(float value)
        {
            return ScriptEnvironmentRules.Parse(new object[] { EnvironmentRule.SKY_GAMMA, value }, s => null);
        }

        private static ScriptEnvironmentChange Blur(float value)
        {
            return ScriptEnvironmentRules.Parse(new object[] { EnvironmentRule.WATER_BLUR_MULTIPLIER, value }, s => null);
        }

        private static string Body(OSDMap environment)
        {
            return OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = environment });
        }

        private static OSDMap Day(string name = "A day")
        {
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            day["name"] = OSD.FromString(name);
            return day;
        }

        private static IEnumerable<OSDMap> SkyFrames(OSDMap env, int track = 1)
        {
            OSDMap day = (OSDMap)env["day_cycle"];
            foreach (OSD key in (OSDArray)((OSDArray)day["tracks"])[track])
                yield return (OSDMap)((OSDMap)day["frames"])[((OSDMap)key)["key_name"].AsString()];
        }

        /// <summary>A parcel that has an environment of its own, as a viewer gives it.</summary>
        private void GiveTheParcelADay()
        {
            Assert.That(m_state.Apply(UUID.Random(), m_parcel, 3, -1, Body(new OSDMap { ["day_cycle"] = Day("Parcel day") })).Ok, Is.True);
        }

        private static string LegacyFixture([CallerFilePath] string thisFile = "")
        {
            return File.ReadAllText(Path.Combine(Path.GetDirectoryName(thisFile), "..", "Fixtures", "windlight-region-row.llsd.xml"));
        }

        // ---- the region

        [Test]
        public void ARegionsOverrideIsSeenByAViewerInItsDayCycleAndRaisesTheVersion()
        {
            int version = m_state.RegionVersion;

            EnvironmentUpdate update = m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));

            Assert.That(update.Ok, Is.True);
            Assert.That(update.Changed, Is.True);
            Assert.That(m_state.RegionVersion, Is.EqualTo(version + 1), "a viewer that is told asks again and sees a new version");
            OSDMap env = m_state.Describe(UUID.Zero, -1);
            Assert.That(SkyFrames(env).Select(f => f["gamma"].AsReal()), Is.All.EqualTo(7));
            Assert.That(env["env_version"].AsInteger(), Is.EqualTo(version + 1));
            Assert.That(env["is_default"].AsBoolean(), Is.False, "the region no longer shows the default day");
            Assert.That(env.ContainsKey("day_asset"), Is.False, "the day is no longer the asset it was applied from");
        }

        [Test]
        public void TheHashOfTheDayChangesSoAViewerDoesNotKeepItsCopy()
        {
            int before = m_state.Describe(UUID.Zero, -1)["day_hash"].AsInteger();

            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));

            Assert.That(m_state.Describe(UUID.Zero, -1)["day_hash"].AsInteger(), Is.Not.EqualTo(before));
        }

        [Test]
        public void TheOverrideIsStoredInTheRegionsRowAndTheDayCycleItHoldsIsUnchanged()
        {
            Assert.That(m_state.Apply(UUID.Random(), UUID.Zero, -1, -1, Body(new OSDMap { ["day_cycle"] = Day("Mine") })).Ok, Is.True);
            string dayBefore = m_store.LoadRegionExtEnvironment(m_region).DayCycle;

            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));

            StoredEnvironment row = m_store.LoadRegionExtEnvironment(m_region);
            Assert.That(row.ScriptOverrides, Is.Not.Null.And.Not.Empty);
            Assert.That(row.DayCycle, Is.EqualTo(dayBefore), "what a person saved is not rewritten");
        }

        [Test]
        public void AnOverrideSurvivesARestart()
        {
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));
            m_state.ApplyScriptOverrides(UUID.Zero, -1, 2, Gamma(9f));

            EnvironmentState restarted = NewState(m_store);

            Assert.That(SkyFrames(restarted.Describe(UUID.Zero, -1)).Select(f => f["gamma"].AsReal()), Is.All.EqualTo(7));
            restarted.Resolve(UUID.Zero, out OSDMap day, out _, out _, out _);
            Assert.That(((OSDMap)((OSDMap)day["frames"]).Values.First(f => ((OSDMap)f)["type"].AsString() == "sky"))["gamma"].AsReal(), Is.EqualTo(7), "what a script reads is the layered day too");
            Assert.That(restarted.RegionVersion, Is.EqualTo(m_state.RegionVersion));
        }

        [Test]
        public void ASetThatLeavesTheOverridesAsTheyWereStoresNothingAndRaisesNoVersion()
        {
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));
            int version = m_state.RegionVersion;

            EnvironmentUpdate again = m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));

            Assert.That(again.Ok, Is.True);
            Assert.That(again.Changed, Is.False, "so a script that repeats itself tells nobody");
            Assert.That(m_state.RegionVersion, Is.EqualTo(version));
        }

        [Test]
        public void AnEmptyChangeChangesNothing()
        {
            int version = m_state.RegionVersion;

            EnvironmentUpdate update = m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, new ScriptEnvironmentChange());

            Assert.That(update.Ok, Is.True);
            Assert.That(update.Changed, Is.False);
            Assert.That(m_state.RegionVersion, Is.EqualTo(version));
        }

        [Test]
        public void ClearingRemovesTheOverridesTheDayIsAsItWasAndTheRowHoldsNone()
        {
            OSDMap before = m_state.Describe(UUID.Zero, -1);
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Blur(0.4f));
            int version = m_state.RegionVersion;

            EnvironmentUpdate cleared = m_state.ClearScriptOverrides(UUID.Zero, -1, -1);

            Assert.That(cleared.Ok && cleared.Changed, Is.True);
            Assert.That(m_state.RegionVersion, Is.EqualTo(version + 1));
            OSDMap after = m_state.Describe(UUID.Zero, -1);
            Assert.That(OSDParser.SerializeLLSDNotation(after["day_cycle"]), Is.EqualTo(OSDParser.SerializeLLSDNotation(before["day_cycle"])));
            Assert.That(m_store.LoadRegionExtEnvironment(m_region).ScriptOverrides, Is.Null);
            Assert.That(m_state.ClearScriptOverrides(UUID.Zero, -1, -1).Changed, Is.False, "clearing nothing changes nothing");
        }

        [Test]
        public void ClearingATrackKeepsTheOthers()
        {
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));
            m_state.ApplyScriptOverrides(UUID.Zero, -1, 1, Gamma(9f));

            m_state.ClearScriptOverrides(UUID.Zero, -1, 1);

            Assert.That(SkyFrames(m_state.Describe(UUID.Zero, -1)).Select(f => f["gamma"].AsReal()), Is.All.EqualTo(7));
        }

        [Test]
        public void ThePersonWhoSetsTheEnvironmentFromAViewerReplacesWhatScriptsDid()
        {
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));

            EnvironmentUpdate update = m_state.Apply(UUID.Random(), UUID.Zero, -1, -1, Body(new OSDMap { ["day_cycle"] = Day("A person's") }));

            Assert.That(update.Ok, Is.True);
            Assert.That(m_store.LoadRegionExtEnvironment(m_region).ScriptOverrides, Is.Null);
            Assert.That(SkyFrames(m_state.Describe(UUID.Zero, -1)).Select(f => f["gamma"].AsReal()), Is.All.Not.EqualTo(7));
        }

        [Test]
        public void AResetFromAViewerClearsTheOverridesToo()
        {
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));

            Assert.That(m_state.Reset(UUID.Zero, -1, -1).Ok, Is.True);

            Assert.That(m_store.LoadRegionExtEnvironment(m_region).ScriptOverrides, Is.Null);
            Assert.That(SkyFrames(m_state.Describe(UUID.Zero, -1)).Select(f => f["gamma"].AsReal()), Is.All.Not.EqualTo(7));
        }

        [Test]
        public void ALegacyViewersSaveReplacesTheOverridesToo()
        {
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));
            string legacy = LegacyFixture();

            Assert.That(m_state.ReplaceRegionFromWindlight(legacy, StoredEnvironment.SourceViewer), Is.True);

            Assert.That(m_store.LoadRegionExtEnvironment(m_region).ScriptOverrides, Is.Null);
        }

        [Test]
        public void TheEstatesParcelSwitchKeepsTheOverrides()
        {
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));

            Assert.That(m_state.SetAllowParcelOverride(false), Is.True);

            Assert.That(m_store.LoadRegionExtEnvironment(m_region).ScriptOverrides, Is.Not.Null);
            Assert.That(SkyFrames(m_state.Describe(UUID.Zero, -1)).Select(f => f["gamma"].AsReal()), Is.All.EqualTo(7));
        }

        [Test]
        public void AnArchiveIsWrittenFromTheDayACityHoldsNotTheScriptsLayer()
        {
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));

            OSDMap env = m_state.Describe(UUID.Zero, -1, withScriptOverrides: false);

            Assert.That(SkyFrames(env).Select(f => f["gamma"].AsReal()), Is.All.Not.EqualTo(7));
        }

        [Test]
        public void TheLegacyCapabilityIsAnsweredFromTheLayeredDay()
        {
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));

            Assert.That(m_state.RegionAsLegacy(), Is.Not.Null, "a region that has only overrides still has an extended day to reverse");
        }

        // ---- a parcel

        [Test]
        public void AParcelThatHasNoEnvironmentOfItsOwnHasNothingToOverrideAndNothingIsStored()
        {
            Assert.That(m_state.HasOwnEnvironment(m_parcel), Is.False);

            EnvironmentUpdate update = m_state.ApplyScriptOverrides(m_parcel, 3, -1, Gamma(7f));

            Assert.That(update.Ok, Is.False);
            Assert.That(m_state.ParcelVersion(m_parcel), Is.EqualTo(EnvironmentState.UnsetVersion));
        }

        [Test]
        public void ARegionAlwaysHasAnEnvironmentOfItsOwn()
        {
            Assert.That(m_state.HasOwnEnvironment(UUID.Zero), Is.True);
        }

        [Test]
        public void AParcelWithADayOfItsOwnTakesTheOverrideAndTheRegionDoesNot()
        {
            GiveTheParcelADay();
            int version = m_state.ParcelVersion(m_parcel);
            int regionVersion = m_state.RegionVersion;
            Assert.That(m_state.HasOwnEnvironment(m_parcel), Is.True);

            EnvironmentUpdate update = m_state.ApplyScriptOverrides(m_parcel, 3, -1, Gamma(7f));

            Assert.That(update.Ok && update.Changed, Is.True);
            Assert.That(m_state.ParcelVersion(m_parcel), Is.EqualTo(version + 1), "the agents on the parcel ask again");
            Assert.That(SkyFrames(m_state.Describe(m_parcel, 3)).Select(f => f["gamma"].AsReal()), Is.All.EqualTo(7));
            Assert.That(SkyFrames(m_state.Describe(UUID.Zero, -1)).Select(f => f["gamma"].AsReal()), Is.All.Not.EqualTo(7));
            Assert.That(m_state.RegionVersion, Is.EqualTo(regionVersion));
            m_state.Resolve(m_parcel, out OSDMap day, out _, out _, out _);
            Assert.That(((OSDMap)((OSDMap)day["frames"]).Values.First(f => ((OSDMap)f)["type"].AsString() == "sky"))["gamma"].AsReal(), Is.EqualTo(7));
        }

        [Test]
        public void AParcelsOverrideSurvivesARestartAndGoesWithTheParcel()
        {
            GiveTheParcelADay();
            m_state.ApplyScriptOverrides(m_parcel, 3, -1, Gamma(7f));

            EnvironmentState restarted = NewState(m_store);
            Assert.That(SkyFrames(restarted.Describe(m_parcel, 3)).Select(f => f["gamma"].AsReal()), Is.All.EqualTo(7));

            restarted.ParcelRemoved(m_parcel);
            Assert.That(m_store.LoadParcelExtEnvironments(m_region), Is.Empty);
        }

        [Test]
        public void AParcelsOverrideIsHiddenWhileTheRegionDoesNotAllowParcelEnvironments()
        {
            GiveTheParcelADay();
            m_state.ApplyScriptOverrides(m_parcel, 3, -1, Gamma(7f));

            m_state.SetAllowParcelOverride(false);

            Assert.That(m_state.ParcelVersion(m_parcel), Is.EqualTo(EnvironmentState.UnsetVersion));
            Assert.That(m_state.Describe(m_parcel, 3).ContainsKey("day_cycle"), Is.False, "as hidden as the parcel's own day");
        }

        [Test]
        public void APersonsResetOfAParcelClearsItsOverrides()
        {
            GiveTheParcelADay();
            m_state.ApplyScriptOverrides(m_parcel, 3, -1, Gamma(7f));

            Assert.That(m_state.Reset(m_parcel, 3, -1).Ok, Is.True);

            Assert.That(m_state.HasOwnEnvironment(m_parcel), Is.False);
            Assert.That(m_store.LoadParcelExtEnvironments(m_region).Single().ScriptOverrides, Is.Null);
        }

        // ---- slots, and what the store may do

        [TestCase(-1.0, -1)]
        [TestCase(-0.5, -1)]
        [TestCase(0.0, 1)]
        [TestCase(999.0, 1)]
        [TestCase(1000.0, 2)]
        [TestCase(1999.0, 2)]
        [TestCase(2000.0, 3)]
        [TestCase(3000.0, 4)]
        [TestCase(20000.0, 4)]
        public void TheAltitudePicksTheTrackByTheRegionsAltitudes(double z, int slot)
        {
            Assert.That(m_state.SlotAt(z), Is.EqualTo(slot));
        }

        [Test]
        public void TheSlotFollowsTheRegionsOwnAltitudes()
        {
            Assert.That(m_state.Apply(UUID.Random(), UUID.Zero, -1, -1, Body(new OSDMap { ["track_altitudes"] = new OSDArray { OSD.FromReal(100), OSD.FromReal(200), OSD.FromReal(300) } })).Ok, Is.True);

            Assert.That(m_state.SlotAt(150), Is.EqualTo(2));
            Assert.That(m_state.SlotAt(350), Is.EqualTo(4));
        }

        // ---- an archive load

        private static double GammaOf(EnvironmentState state, UUID scope)
        {
            return SkyFrames(state.Describe(scope, 3)).First()["gamma"].AsReal();
        }

        [Test]
        public void ALoadedDefaultEnvironmentClearsTheOverridesOfARegionOnTheDefaultDay()
        {
            // The region has no day cycle of its own, only what a script layered; the archive says is_default (a region that had no day of its own) and carries no numbers.
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));
            Assert.That(m_store.LoadRegionExtEnvironment(m_region).DayCycle, Is.Null);
            string archive = Body(new OSDMap { ["is_default"] = OSD.FromBoolean(true) });

            EnvironmentUpdate update = m_state.ApplyArchiveEntry(archive);

            Assert.That(update.Ok, Is.True);
            Assert.That(update.Changed, Is.True, "something was removed: the agents are told");
            Assert.That(SkyFrames(m_state.Describe(UUID.Zero, -1)).Select(f => f["gamma"].AsReal()), Is.All.Not.EqualTo(7));
            Assert.That(m_store.LoadRegionExtEnvironment(m_region).ScriptOverrides, Is.Null, "and the row no longer holds them");
        }

        [Test]
        public void ALoadedDefaultEnvironmentWithNumbersAlsoClearsThem()
        {
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));
            string archive = Body(new OSDMap { ["is_default"] = OSD.FromBoolean(true), ["day_length"] = OSD.FromInteger(21600) });

            Assert.That(m_state.ApplyArchiveEntry(archive).Ok, Is.True);

            Assert.That(m_store.LoadRegionExtEnvironment(m_region).ScriptOverrides, Is.Null);
            Assert.That(m_state.Describe(UUID.Zero, -1)["day_length"].AsInteger(), Is.EqualTo(21600));
        }

        [Test]
        public void ALoadedEnvironmentWithADayCycleOfItsOwnClearsThemToo()
        {
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));

            Assert.That(m_state.ApplyArchiveEntry(Body(new OSDMap { ["day_cycle"] = Day("Archived") })).Ok, Is.True);

            Assert.That(m_store.LoadRegionExtEnvironment(m_region).ScriptOverrides, Is.Null);
            Assert.That(SkyFrames(m_state.Describe(UUID.Zero, -1)).Select(f => f["gamma"].AsReal()), Is.All.Not.EqualTo(7));
        }

        [Test]
        public void ALoadedDefaultEnvironmentOfARegionWithNoOverridesChangesNothing()
        {
            int version = m_state.RegionVersion;

            EnvironmentUpdate update = m_state.ApplyArchiveEntry(Body(new OSDMap { ["is_default"] = OSD.FromBoolean(true) }));

            Assert.That(update.Ok, Is.True);
            Assert.That(update.Changed, Is.False);
            Assert.That(m_state.RegionVersion, Is.EqualTo(version));
        }

        [Test]
        public void ALoadLeavesAParcelsOverridesAlone()
        {
            // An archive holds the region's environment only; parcels are not in it.
            GiveTheParcelADay();
            m_state.ApplyScriptOverrides(m_parcel, 3, -1, Gamma(7f));

            Assert.That(m_state.ApplyArchiveEntry(Body(new OSDMap { ["is_default"] = OSD.FromBoolean(true) })).Ok, Is.True);

            Assert.That(m_store.LoadParcelExtEnvironments(m_region).Single(p => p.ParcelId == m_parcel).ScriptOverrides, Is.Not.Null);
            Assert.That(GammaOf(m_state, m_parcel), Is.EqualTo(7));
        }

        [Test]
        public void AStoreThatFailsLeavesTheEnvironmentAsItWasAndTheAnswerSaysNothingOfWhy()
        {
            IRegionDataStore store = Substitute.For<IRegionDataStore>();
            store.LoadParcelExtEnvironments(Arg.Any<UUID>()).Returns(new List<StoredEnvironment>());
            EnvironmentState state = new EnvironmentState(m_region, store, id => null);
            Assert.That(state.Load(), Is.True);
            store.When(s => s.StoreRegionExtEnvironment(Arg.Any<StoredEnvironment>())).Do(_ => throw new InvalidOperationException("the database went away"));
            int version = state.RegionVersion;

            EnvironmentUpdate update = state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));

            Assert.That(update.Ok, Is.False);
            Assert.That(update.Message, Does.Not.Contain("database"));
            Assert.That(state.RegionVersion, Is.EqualTo(version));
            Assert.That(SkyFrames(state.Describe(UUID.Zero, -1)).Select(f => f["gamma"].AsReal()), Is.All.Not.EqualTo(7));
        }

        [Test]
        public void ARowWhoseOverridesWereEditedByHandIsReadAsHavingNone()
        {
            m_state.ApplyScriptOverrides(UUID.Zero, -1, -1, Gamma(7f));
            StoredEnvironment row = m_store.LoadRegionExtEnvironment(m_region);
            row.ScriptOverrides = "this is not what a change writes";
            m_store.StoreRegionExtEnvironment(row);

            EnvironmentState restarted = NewState(m_store);

            Assert.That(SkyFrames(restarted.Describe(UUID.Zero, -1)).Select(f => f["gamma"].AsReal()), Is.All.Not.EqualTo(7));
        }

        [Test]
        public void EveryRuleAtEverySlotStaysFarInsideTheStoredSizeLimit()
        {
            object[] everything =
            {
                EnvironmentRule.SKY_AMBIENT, new Vector3(1, 1, 1),
                EnvironmentRule.SKY_CLOUDS, new Vector3(1, 1, 1), 1f, 1f, 1f, new Vector3(1, 1, 0), new Vector3(1, 1, 1), new Vector3(1, 1, 1),
                EnvironmentRule.SKY_CLOUD_TEXTURE, UUID.Random().ToString(),
                EnvironmentRule.SKY_MOON_TEXTURE, UUID.Random().ToString(),
                EnvironmentRule.SKY_SUN_TEXTURE, UUID.Random().ToString(),
                EnvironmentRule.SKY_DOME, 0.5f, 1500f, 3000f, EnvironmentRule.SKY_GLOW, 5f, 1f, EnvironmentRule.SKY_MOON, Quaternion.Identity, 2f, 0.5f,
                EnvironmentRule.SKY_SUN, Quaternion.Identity, 2f, new Vector3(1, 1, 1), EnvironmentRule.SKY_PLANET, 6000f, 6100f, 6500f, EnvironmentRule.SKY_REFRACTION, 0.5f, 100f, 0.5f,
                EnvironmentRule.SKY_BLUE, new Vector3(1, 1, 1), new Vector3(1, 1, 1), EnvironmentRule.SKY_HAZE, 1f, 1f, 1f, 1f, EnvironmentRule.SKY_GAMMA, 1f, EnvironmentRule.SKY_STAR_BRIGHTNESS, 1f,
                EnvironmentRule.WATER_FOG, new Vector3(1, 1, 1), 1f, 1f, EnvironmentRule.WATER_FRESNEL, 1f, 1f, EnvironmentRule.WATER_REFRACTION, 1f, 1f,
                EnvironmentRule.WATER_NORMAL_SCALE, new Vector3(1, 1, 1), EnvironmentRule.WATER_WAVE_DIRECTION, new Vector3(1, 1, 0), new Vector3(1, 1, 0),
            };
            ScriptEnvironmentChange change = ScriptEnvironmentRules.Parse(everything, s => UUID.Random());
            Assert.That(change.Status, Is.EqualTo(EnvironmentStatus.Ok));

            foreach (int slot in new[] { -1, 1, 2, 3, 4 })
                Assert.That(m_state.ApplyScriptOverrides(UUID.Zero, -1, slot, change).Ok, Is.True);

            StoredEnvironment row = m_store.LoadRegionExtEnvironment(m_region);
            Assert.That(row.ScriptOverrides.Length, Is.LessThan(20 * 1024), "a whole layer is a few kilobytes however it is built; the day cycle's own limit is 512 KiB");
        }
    }
}
