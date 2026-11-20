using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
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
    /// The rules for changing a region's or a parcel's extended environment (handoff brief 16 item 3): what a read answers a viewer, what a set accepts and refuses, the version that
    /// rises, the settings assets a set may name, a reset, what survives a restart, and the one-time conversion of a legacy Windlight row.
    /// </summary>
    [TestFixture]
    public class EnvironmentStateTests
    {
        private readonly UUID m_region = UUID.Random();
        private NullDataStore m_store;
        private Dictionary<UUID, AssetBase> m_assets;
        private EnvironmentState m_state;

        private static string Fixture([CallerFilePath] string thisFile = "")
        {
            return File.ReadAllText(Path.Combine(Path.GetDirectoryName(thisFile), "..", "Fixtures", "windlight-region-row.llsd.xml"));
        }

        [SetUp]
        public void SetUp()
        {
            m_store = new NullDataStore();
            m_assets = new Dictionary<UUID, AssetBase>();
            m_asked.Clear();
            m_agentMayUse.Clear();
            m_state = NewState();
            Assert.That(m_state.Load(), Is.True);
        }

        private readonly UUID m_agent = UUID.Random();
        private readonly List<(UUID Agent, UUID Asset)> m_asked = new List<(UUID, UUID)>();
        private readonly HashSet<UUID> m_agentMayUse = new HashSet<UUID>();

        private EnvironmentState NewState()
        {
            return new EnvironmentState(m_region, m_store, id => m_assets.TryGetValue(id, out AssetBase a) ? a : null,
                (agent, asset) => { m_asked.Add((agent, asset)); return agent == m_agent && m_agentMayUse.Contains(asset); });
        }

        private UUID AddAsset(byte[] data, sbyte type = (sbyte)AssetType.Settings)
        {
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Type = type, Data = data, Name = "settings" };
            m_assets[asset.FullID] = asset;
            return asset.FullID;
        }

        private static string Body(OSDMap environment)
        {
            return OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = environment });
        }

        private static OSDMap Day(string name = "My day")
        {
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            day["name"] = OSD.FromString(name);
            return day;
        }

        [Test]
        public void ARegionWithNothingSetAnswersTheDefaultDayInline()
        {
            OSDMap env = m_state.Describe(UUID.Zero, -1);

            Assert.That(env["region_id"].AsUUID(), Is.EqualTo(m_region));
            Assert.That(env["parcel_id"].AsInteger(), Is.EqualTo(-1));
            Assert.That(env["is_default"].AsBoolean(), Is.True);
            Assert.That(env["env_version"].AsInteger(), Is.EqualTo(1));
            Assert.That(env["day_length"].AsInteger(), Is.EqualTo(14400));
            Assert.That(env["day_offset"].AsInteger(), Is.EqualTo(57600));
            Assert.That(((OSDArray)env["track_altitudes"]).Select(a => a.AsReal()), Is.EqualTo(new[] { 1000.0, 2000.0, 3000.0 }));
            Assert.That(env["day_cycle"], Is.InstanceOf<OSDMap>(), "a viewer in the OpenSim build does nothing with a region that has no day cycle: it is always sent");
            Assert.That(((OSDMap)env["day_cycle"])["type"].AsString(), Is.EqualTo("daycycle"));
            Assert.That(env["day_asset"].AsUUID(), Is.EqualTo(DefaultEnvironments.DayCycleAssetId));
            Assert.That(SettingsAsset.CheckParsed(env["day_cycle"]).Ok, Is.True, "and it is a day cycle the viewer will accept");
        }

        [Test]
        public void AParcelWithNothingSetHasNoDayCycleAndTheUnsetVersion()
        {
            UUID parcel = UUID.Random();
            OSDMap env = m_state.Describe(parcel, 7);

            Assert.That(env["parcel_id"].AsInteger(), Is.EqualTo(7));
            Assert.That(env["is_default"].AsBoolean(), Is.True);
            Assert.That(env["env_version"].AsInteger(), Is.EqualTo(-1), "the viewers' UNSET_PARCEL_ENVIRONMENT_VERSION");
            Assert.That(env.ContainsKey("day_cycle"), Is.False, "so the region's environment applies");
            Assert.That(env.ContainsKey("track_altitudes"), Is.False, "altitudes are the region's");
            Assert.That(m_state.ParcelVersion(parcel), Is.EqualTo(-1));
        }

        [Test]
        public void WithParcelEnvironmentsSwitchedOffAParcelsOwnEnvironmentIsHiddenNotDeletedAndSwitchingBackOnShowsItAgain()
        {
            UUID parcel = UUID.Random();
            m_state.ApplyTrusted(parcel, 3, -1, Body(new OSDMap { ["day_cycle"] = Day("Parcel day") }));

            Assert.That(m_state.SetAllowParcelOverride(false), Is.True);
            OSDMap hidden = m_state.Describe(parcel, 3);
            Assert.That(hidden.ContainsKey("day_cycle"), Is.False, "a parcel's day cycle is not shown where the region does not allow parcel environments");
            Assert.That(hidden["is_default"].AsBoolean(), Is.True);
            Assert.That(hidden["env_version"].AsInteger(), Is.EqualTo(-1), "and the viewers are told it has none");
            Assert.That(m_state.ParcelVersion(parcel), Is.EqualTo(-1));
            Assert.That(m_store.LoadParcelExtEnvironments(m_region).Single().DayCycle, Is.Not.Null, "the row is still there");

            Assert.That(m_state.SetAllowParcelOverride(true), Is.True);
            Assert.That(((OSDMap)m_state.Describe(parcel, 3)["day_cycle"])["name"].AsString(), Is.EqualTo("Parcel day"));
            Assert.That(m_state.ParcelVersion(parcel), Is.EqualTo(2));
        }

        [Test]
        public void TheSwitchForParcelEnvironmentsIsStoredWithTheRegionsRowChangesNoVersionAndSurvivesARestartAndAReset()
        {
            Assert.That(m_state.AllowParcelOverride, Is.True, "on until an estate manager says otherwise");
            int version = m_state.RegionVersion;

            Assert.That(m_state.SetAllowParcelOverride(false), Is.True);

            Assert.That(m_state.AllowParcelOverride, Is.False);
            Assert.That(m_state.RegionVersion, Is.EqualTo(version), "the day did not change");
            Assert.That(m_state.Describe(UUID.Zero, -1)["is_default"].AsBoolean(), Is.True, "and the region keeps the default day");
            Assert.That(m_store.LoadRegionExtEnvironment(m_region).AllowParcelOverride, Is.False);

            EnvironmentState restarted = NewState();
            Assert.That(restarted.Load(), Is.True);
            Assert.That(restarted.AllowParcelOverride, Is.False);

            m_state.Reset(UUID.Zero, -1, -1);
            Assert.That(m_state.AllowParcelOverride, Is.False, "an estate setting, not part of a viewer's environment");
        }

        [Test]
        public void AGodsSetOfAParcelWhileParcelEnvironmentsAreOffAnswersWhatItStored()
        {
            UUID parcel = UUID.Random();
            m_state.SetAllowParcelOverride(false);

            EnvironmentUpdate update = m_state.ApplyTrusted(parcel, 3, -1, Body(new OSDMap { ["day_cycle"] = Day("God's day") }));

            Assert.That(update.Ok, Is.True);
            Assert.That(((OSDMap)update.Environment["day_cycle"])["name"].AsString(), Is.EqualTo("God's day"));
            Assert.That(m_state.Describe(parcel, 3).ContainsKey("day_cycle"), Is.False, "but a read still hides it");
        }

        [Test]
        public void ASetOfADayCycleStoresItRaisesTheVersionAndAnswersWhatARegionReadsBack()
        {
            OSDMap env = new OSDMap { ["day_cycle"] = Day(), ["day_length"] = OSD.FromInteger(28800), ["day_offset"] = OSD.FromInteger(7200), ["flags"] = OSD.FromInteger(0) };
            EnvironmentUpdate update = m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(env));

            Assert.That(update.Ok, Is.True, update.Message);
            Assert.That(update.Environment["env_version"].AsInteger(), Is.EqualTo(2));
            Assert.That(update.Environment["is_default"].AsBoolean(), Is.False);
            Assert.That(update.Environment["day_length"].AsInteger(), Is.EqualTo(28800));
            Assert.That(update.Environment["day_offset"].AsInteger(), Is.EqualTo(7200));
            Assert.That(update.Environment["day_names"].AsString(), Is.EqualTo("My day"));

            StoredEnvironment stored = m_store.LoadRegionExtEnvironment(m_region);
            Assert.That(stored.Version, Is.EqualTo(2));
            Assert.That(stored.DayCycle, Does.StartWith("{'type':'daycycle'"));
            Assert.That(stored.Source, Is.EqualTo(StoredEnvironment.SourceViewer));

            Assert.That(m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_length"] = OSD.FromInteger(14400) })).Environment["env_version"].AsInteger(), Is.EqualTo(3),
                "a change that only touches a number is a change too");
            Assert.That(m_state.Describe(UUID.Zero, -1)["day_names"].AsString(), Is.EqualTo("My day"), "and leaves the day cycle as it was");
        }

        [Test]
        public void ASetOfAParcelKeepsItAwayFromTheRegionsAndItsVersionIsItsOwn()
        {
            UUID parcel = UUID.Random();
            EnvironmentUpdate update = m_state.ApplyTrusted(parcel, 3, -1, Body(new OSDMap { ["day_cycle"] = Day("Parcel day") }));

            Assert.That(update.Ok, Is.True, update.Message);
            Assert.That(update.Environment["parcel_id"].AsInteger(), Is.EqualTo(3));
            Assert.That(update.Environment["is_default"].AsBoolean(), Is.False);
            Assert.That(update.Environment["env_version"].AsInteger(), Is.EqualTo(2));
            Assert.That(m_state.ParcelVersion(parcel), Is.EqualTo(2));
            Assert.That(m_state.Describe(UUID.Zero, -1)["is_default"].AsBoolean(), Is.True, "the region is as it was");
            Assert.That(m_store.LoadParcelExtEnvironments(m_region).Single().ParcelId, Is.EqualTo(parcel));
        }

        [Test]
        public void ARefusedSetChangesNothingAndStoresNothing()
        {
            m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_cycle"] = Day() }));
            int version = m_state.RegionVersion;

            foreach (var (body, why) in new[]
            {
                ("not llsd", "garbage"),
                (Body(new OSDMap { ["day_length"] = OSD.FromInteger(100) }), "a day shorter than four hours"),
                (Body(new OSDMap { ["day_length"] = OSD.FromInteger(700000) }), "a day longer than seven"),
                (Body(new OSDMap { ["day_offset"] = OSD.FromInteger(90000) }), "an offset beyond a day"),
                (Body(new OSDMap { ["track_altitudes"] = new OSDArray { OSD.FromReal(3000), OSD.FromReal(2000), OSD.FromReal(1000) } }), "altitudes that fall"),
                (Body(new OSDMap { ["track_altitudes"] = new OSDArray { OSD.FromReal(1000), OSD.FromReal(2000) } }), "two altitudes"),
                (Body(new OSDMap { ["day_cycle"] = new OSDMap { ["type"] = OSD.FromString("daycycle") } }), "a day cycle with nothing in it"),
                (Body(new OSDMap { ["day_cycle"] = DefaultEnvironments.ClearDaySky() }), "a sky where a day cycle was asked for"),
                (OSDParser.SerializeLLSDXmlString(new OSDMap { ["something"] = OSD.FromInteger(1) }), "no environment in the request"),
                (Body(new OSDMap { ["day_asset"] = OSD.FromUUID(UUID.Random()) }), "an asset that does not exist"),
            })
            {
                EnvironmentUpdate update = m_state.ApplyTrusted(UUID.Zero, -1, -1, body);
                Assert.That(update.Status, Is.EqualTo((int)HttpStatusCode.BadRequest), why);
                Assert.That(update.Message, Is.Not.Empty, why);
            }

            Assert.That(m_state.RegionVersion, Is.EqualTo(version), "no refusal bumped the version");
            Assert.That(m_store.LoadRegionExtEnvironment(m_region).Version, Is.EqualTo(version));
            Assert.That(m_state.ApplyTrusted(UUID.Zero, -1, 9, Body(new OSDMap())).Status, Is.EqualTo((int)HttpStatusCode.BadRequest), "a track that does not exist");
        }

        [Test]
        public void ADayLengthOfZeroOrAnOffsetOfZeroMeansLeaveItAsTheViewerSendsThemOnlyWhenAboveZero()
        {
            m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_length"] = OSD.FromInteger(30000), ["day_offset"] = OSD.FromInteger(100) }));
            EnvironmentUpdate update = m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_length"] = OSD.FromInteger(0), ["day_offset"] = OSD.FromInteger(-1) }));
            Assert.That(update.Ok, Is.True, update.Message);
            Assert.That(update.Environment["day_length"].AsInteger(), Is.EqualTo(30000));
            Assert.That(update.Environment["day_offset"].AsInteger(), Is.EqualTo(100));
        }

        [Test]
        public void AnAssetThatIsADayCycleReplacesTheDayAndRemembersItsId()
        {
            UUID asset = AddAsset(SettingsAsset.ToAssetBytes(Day("From inventory")));
            EnvironmentUpdate update = m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(asset), ["day_name"] = OSD.FromString("The item's name") }));

            Assert.That(update.Ok, Is.True, update.Message);
            Assert.That(update.Environment["day_asset"].AsUUID(), Is.EqualTo(asset));
            Assert.That(update.Environment["day_names"].AsString(), Is.EqualTo("The item's name"));
            Assert.That(((OSDMap)update.Environment["day_cycle"])["name"].AsString(), Is.EqualTo("From inventory"));
        }

        [Test]
        public void AnAssetThatIsNotSettingsOrNotValidIsRefusedWhateverItIsCalled()
        {
            UUID texture = AddAsset(SettingsAsset.ToAssetBytes(Day()), (sbyte)AssetType.Texture);
            Assert.That(m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(texture) })).Status, Is.EqualTo(400), "a texture");

            UUID garbage = AddAsset(Encoding.UTF8.GetBytes("this is not llsd"));
            Assert.That(m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(garbage) })).Status, Is.EqualTo(400), "garbage stored as settings");

            UUID bomb = AddAsset(Encoding.UTF8.GetBytes(new string('[', 5000) + new string(']', 5000)));
            Assert.That(m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(bomb) })).Message, Does.Contain("nest"), "a nesting bomb stored as settings");
        }

        [Test]
        public void ASkyAssetWithNoTrackIsTheWholeSkyAndTheWaterStays()
        {
            UUID sky = AddAsset(DefaultEnvironments.AssetBytesOf(SettingsKind.Sky));
            EnvironmentUpdate update = m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(sky) }));

            Assert.That(update.Ok, Is.True, update.Message);
            OSDMap day = (OSDMap)update.Environment["day_cycle"];
            OSDArray tracks = (OSDArray)day["tracks"];
            Assert.That(((OSDArray)tracks[0]).Count, Is.EqualTo(1), "the water is still there");
            Assert.That(((OSDArray)tracks[1]).Count, Is.EqualTo(1));
            Assert.That(((OSDArray)tracks[2]).Count + ((OSDArray)tracks[3]).Count + ((OSDArray)tracks[4]).Count, Is.EqualTo(0));
            Assert.That(((OSDMap)day["frames"]).Count, Is.EqualTo(2), "one sky and one water: the four skies of the default are gone");
            Assert.That(update.Environment.ContainsKey("day_asset"), Is.False, "the environment is not that one asset: it is a day built around it");
        }

        [Test]
        public void ASkyAssetWithATrackIsThatTrackAndAWaterOnlyTheWaterTrack()
        {
            UUID sky = AddAsset(DefaultEnvironments.AssetBytesOf(SettingsKind.Sky));
            UUID water = AddAsset(DefaultEnvironments.AssetBytesOf(SettingsKind.Water));

            EnvironmentUpdate high = m_state.ApplyTrusted(UUID.Zero, -1, 3, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(sky) }));
            Assert.That(high.Ok, Is.True, high.Message);
            OSDArray tracks = (OSDArray)((OSDMap)high.Environment["day_cycle"])["tracks"];
            Assert.That(((OSDArray)tracks[3]).Count, Is.EqualTo(1));
            Assert.That(((OSDArray)tracks[1]).Count, Is.EqualTo(4), "the other tracks are as they were");

            Assert.That(m_state.ApplyTrusted(UUID.Zero, -1, 0, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(sky) })).Message, Does.Contain("water track"));
            Assert.That(m_state.ApplyTrusted(UUID.Zero, -1, 2, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(water) })).Message, Does.Contain("sky track"));
            Assert.That(m_state.ApplyTrusted(UUID.Zero, -1, 0, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(water) })).Ok, Is.True);
            Assert.That(m_state.ApplyTrusted(UUID.Zero, -1, 2, Body(new OSDMap { ["day_cycle"] = Day() })).Status, Is.EqualTo(400), "an inline day cycle is not one track");
        }

        [Test]
        public void AParcelWithNoDayCycleOfItsOwnStartsFromTheRegionsDayNotTheDefaultOne()
        {
            // The region has its own water and its own sky tracks.
            OSDMap water = DefaultEnvironments.CalmWater();
            water["water_fog_color"] = new OSDArray { OSD.FromReal(0.1), OSD.FromReal(0.2), OSD.FromReal(0.3) };
            water["name"] = OSD.FromString("Region water");
            UUID regionWater = AddAsset(SettingsAsset.ToAssetBytes(water));
            Assert.That(m_state.ApplyTrusted(UUID.Zero, -1, 0, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(regionWater) })).Ok, Is.True);
            Assert.That(m_state.ApplyTrusted(UUID.Zero, -1, 3, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(AddAsset(DefaultEnvironments.AssetBytesOf(SettingsKind.Sky))) })).Ok, Is.True);

            // A parcel owner sets only a sky track.
            UUID parcel = UUID.Random();
            UUID sky = AddAsset(DefaultEnvironments.AssetBytesOf(SettingsKind.Sky));
            EnvironmentUpdate update = m_state.ApplyTrusted(parcel, 4, 2, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(sky) }));

            Assert.That(update.Ok, Is.True, update.Message);
            OSDMap day = (OSDMap)update.Environment["day_cycle"];
            OSDArray tracks = (OSDArray)day["tracks"];
            OSDMap frames = (OSDMap)day["frames"];
            string waterKey = ((OSDMap)((OSDArray)tracks[0])[0])["key_name"].AsString();
            Assert.That(((OSDArray)((OSDMap)frames[waterKey])["water_fog_color"])[2].AsReal(), Is.EqualTo(0.3).Within(1e-9), "the region's water, not the default's");
            Assert.That(((OSDArray)tracks[1]).Count, Is.EqualTo(4), "and the region's ground-level sky track");
            Assert.That(((OSDArray)tracks[3]).Count, Is.EqualTo(1), "and its track 3");
            Assert.That(((OSDArray)tracks[2]).Count, Is.EqualTo(1), "while the one the owner set is theirs");
        }

        private static OSDMap PaddedSky(int padKeys)
        {
            OSDMap sky = DefaultEnvironments.ClearDaySky();
            for (int i = 0; i < padKeys; i++)
                sky["pad_" + i] = OSD.FromString(new string('p', 200));   // a key the viewers do not know, kept because it is a small scalar
            return sky;
        }

        /// <summary>A day with 56 padded sky frames on <paramref name="track"/> and the default water on track 0 (and, where it is not track 1, a plain sky there too).</summary>
        private static OSDMap BigDay(int track, int padKeys)
        {
            OSDMap frames = new OSDMap { ["w"] = DefaultEnvironments.CalmWater(), ["ground"] = DefaultEnvironments.ClearDaySky() };
            OSDArray tracks = new OSDArray();
            for (int i = 0; i < SettingsAsset.MaxTracks; i++)
                tracks.Add(new OSDArray());
            ((OSDArray)tracks[0]).Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString("w") });
            if (track != 1)
                ((OSDArray)tracks[1]).Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString("ground") });
            for (int i = 0; i < SettingsAsset.MaxKeyframesPerTrack; i++)
            {
                frames["big_" + track + "_" + i] = PaddedSky(padKeys);
                ((OSDArray)tracks[track]).Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(i / 56.0), ["key_name"] = OSD.FromString("big_" + track + "_" + i) });
            }
            return new OSDMap { ["type"] = OSD.FromString("daycycle"), ["name"] = OSD.FromString("Big"), ["tracks"] = tracks, ["frames"] = frames };
        }

        [Test]
        public void AnAssetThatMakesTheCombinedDayCycleTooBigIsRefusedBeforeAnythingIsStored()
        {
            // The region already has a big day (the track 2 frames); the asset is another big one and each is within the limit alone: together they are not.
            OSDMap current = BigDay(2, 20);
            SettingsCheck currentCheck = SettingsAsset.CheckParsed(current);
            Assert.That(currentCheck.Ok, Is.True, currentCheck.Error);
            m_store.StoreRegionExtEnvironment(new StoredEnvironment { RegionId = m_region, Version = 5, DayCycle = SettingsAsset.ToStoredText(currentCheck.Settings), Source = StoredEnvironment.SourceViewer });
            m_state = NewState();
            Assert.That(m_state.Load(), Is.True);
            Assert.That(m_state.Describe(UUID.Zero, -1)["is_default"].AsBoolean(), Is.False, "the big day is the region's");

            byte[] assetBytes = SettingsAsset.ToAssetBytes(BigDay(1, 25));
            Assert.That(assetBytes.Length, Is.LessThan(SettingsAsset.MaxBytes), "the asset alone is within the limit");
            Assert.That(SettingsAsset.Check(assetBytes).Ok, Is.True);
            UUID asset = AddAsset(assetBytes);

            EnvironmentUpdate update = m_state.ApplyTrusted(UUID.Zero, -1, 1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(asset) }));

            Assert.That(update.Status, Is.EqualTo(400));
            Assert.That(update.Message, Does.Contain("larger than"));
            Assert.That(m_state.RegionVersion, Is.EqualTo(5), "nothing changed");
            Assert.That(m_store.LoadRegionExtEnvironment(m_region).Version, Is.EqualTo(5), "and nothing was stored: the row is not left with a day cycle the next start would not read");
            Assert.That(m_store.LoadRegionExtEnvironment(m_region).DayCycle, Is.EqualTo(SettingsAsset.ToStoredText(currentCheck.Settings)));
        }

        [Test]
        public void ADayCycleAssetWithATrackTakesOnlyThatTrackOfIt()
        {
            m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_cycle"] = Day("Mine") }));
            OSDMap theirs = Day("Theirs");
            OSDMap oneSky = new OSDMap { ["type"] = OSD.FromString("daycycle"), ["name"] = OSD.FromString("Theirs") };
            oneSky["frames"] = new OSDMap { ["s"] = DefaultEnvironments.ClearDaySky(), ["w"] = DefaultEnvironments.CalmWater() };
            oneSky["tracks"] = new OSDArray
            {
                new OSDArray { new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString("w") } },
                new OSDArray { new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString("s") } },
                new OSDArray { new OSDMap { ["key_keyframe"] = OSD.FromReal(0.5), ["key_name"] = OSD.FromString("s") } },
                new OSDArray(), new OSDArray(),
            };
            UUID asset = AddAsset(SettingsAsset.ToAssetBytes(oneSky));

            EnvironmentUpdate update = m_state.ApplyTrusted(UUID.Zero, -1, 2, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(asset) }));
            Assert.That(update.Ok, Is.True, update.Message);
            OSDArray tracks = (OSDArray)((OSDMap)update.Environment["day_cycle"])["tracks"];
            Assert.That(((OSDMap)((OSDArray)tracks[2])[0])["key_keyframe"].AsReal(), Is.EqualTo(0.5), "track 2 is theirs");
            Assert.That(((OSDArray)tracks[1]).Count, Is.EqualTo(4), "track 1 is still mine");

            Assert.That(m_state.ApplyTrusted(UUID.Zero, -1, 4, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(asset) })).Message, Does.Contain("nothing on that track"));
            Assert.That(theirs["name"].AsString(), Is.EqualTo("Theirs"));
        }

        [Test]
        public void AResetGoesBackToTheDefaultAndTheVersionStillRises()
        {
            m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_cycle"] = Day(), ["day_length"] = OSD.FromInteger(30000) }));
            EnvironmentUpdate reset = m_state.Reset(UUID.Zero, -1, -1);

            Assert.That(reset.Ok, Is.True);
            Assert.That(reset.Environment["is_default"].AsBoolean(), Is.True);
            Assert.That(reset.Environment["day_length"].AsInteger(), Is.EqualTo(14400));
            Assert.That(reset.Environment["env_version"].AsInteger(), Is.EqualTo(3), "the version never falls");
            Assert.That(((OSDMap)reset.Environment["day_cycle"])["name"].AsString(), Is.EqualTo("Halcyon Day"));
            Assert.That(m_state.Reset(UUID.Zero, -1, 2).Status, Is.EqualTo(400), "a track cannot be reset on its own");
        }

        [Test]
        public void AParcelResetGoesBackToTheRegionButKeepsItsRowSoTheVersionRises()
        {
            UUID parcel = UUID.Random();
            m_state.ApplyTrusted(parcel, 3, -1, Body(new OSDMap { ["day_cycle"] = Day() }));
            EnvironmentUpdate reset = m_state.Reset(parcel, 3, -1);

            Assert.That(reset.Environment.ContainsKey("day_cycle"), Is.False);
            Assert.That(reset.Environment["is_default"].AsBoolean(), Is.True);
            Assert.That(reset.Environment["env_version"].AsInteger(), Is.EqualTo(3));
            Assert.That(m_state.ParcelVersion(parcel), Is.EqualTo(3), "a viewer on the parcel sees the version change and asks again");
        }

        [Test]
        public void WhatWasSetSurvivesARestartAndAParcelThatIsRemovedTakesItsRowWithIt()
        {
            UUID parcel = UUID.Random();
            m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_cycle"] = Day("Kept"), ["track_altitudes"] = new OSDArray { OSD.FromReal(100), OSD.FromReal(200), OSD.FromReal(300) } }));
            m_state.ApplyTrusted(parcel, 2, -1, Body(new OSDMap { ["day_cycle"] = Day("Parcel") }));

            EnvironmentState again = NewState();
            Assert.That(again.Load(), Is.True);
            Assert.That(again.Describe(UUID.Zero, -1)["day_names"].AsString(), Is.EqualTo("Kept"));
            Assert.That(((OSDArray)again.Describe(UUID.Zero, -1)["track_altitudes"]).Select(a => a.AsReal()), Is.EqualTo(new[] { 100.0, 200.0, 300.0 }));
            Assert.That(again.ParcelVersion(parcel), Is.EqualTo(2));

            again.ParcelRemoved(parcel);
            Assert.That(again.ParcelVersion(parcel), Is.EqualTo(-1));
            Assert.That(m_store.LoadParcelExtEnvironments(m_region), Is.Empty);
        }

        [Test]
        public void ARowThatNoLongerPassesTheChecksIsReadAsHavingNoDayCycle()
        {
            // Edited by hand in the database: a viewer must never be sent it.
            m_store.StoreRegionExtEnvironment(new StoredEnvironment { RegionId = m_region, Version = 5, DayCycle = "{'type':'daycycle','tracks':[]}" });
            EnvironmentState again = NewState();
            Assert.That(again.Load(), Is.True);

            OSDMap env = again.Describe(UUID.Zero, -1);
            Assert.That(env["is_default"].AsBoolean(), Is.True);
            Assert.That(((OSDMap)env["day_cycle"])["name"].AsString(), Is.EqualTo("Halcyon Day"));
            Assert.That(env["env_version"].AsInteger(), Is.EqualTo(5));
        }

        [Test]
        public void ALegacyRowIsConvertedOnceAtStartAndNeverAgain()
        {
            m_store.StoreRegionEnvironmentString(m_region, Fixture());

            EnvironmentState first = NewState();
            first.Load();
            first.ConvertLegacyOnce();
            StoredEnvironment converted = m_store.LoadRegionExtEnvironment(m_region);
            Assert.That(converted, Is.Not.Null);
            Assert.That(converted.Source, Is.EqualTo(StoredEnvironment.SourceConvertedWindlight));
            Assert.That(first.Describe(UUID.Zero, -1)["is_default"].AsBoolean(), Is.False);
            Assert.That(((OSDMap)((OSDMap)first.Describe(UUID.Zero, -1)["day_cycle"])["frames"]).Count, Is.EqualTo(4));

            // The viewer changes it; the next start does not convert the legacy row over that.
            first.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_cycle"] = Day("Chosen later") }));
            EnvironmentState second = NewState();
            second.Load();
            second.ConvertLegacyOnce();
            Assert.That(second.Describe(UUID.Zero, -1)["day_names"].AsString(), Is.EqualTo("Chosen later"));
        }

        [Test]
        public void AnAgentMayNotNameASettingsAssetItHasNoItemFor()
        {
            UUID stranger = AddAsset(SettingsAsset.ToAssetBytes(Day("Someone else's")));
            UUID missing = UUID.Random();

            EnvironmentUpdate refused = m_state.Apply(m_agent, UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(stranger) }));
            EnvironmentUpdate absent = m_state.Apply(m_agent, UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(missing) }));

            Assert.That(refused.Status, Is.EqualTo(400));
            Assert.That(refused.Message, Is.EqualTo(absent.Message), "an asset the agent may not use answers as one that does not exist: no oracle for ids");
            Assert.That(m_state.RegionVersion, Is.EqualTo(1), "nothing changed");
            Assert.That(m_asked, Does.Contain((m_agent, stranger)));
        }

        [Test]
        public void AnAgentMayNameAnAssetAnItemOfItsOwnNames()
        {
            UUID mine = AddAsset(SettingsAsset.ToAssetBytes(Day("Mine from inventory")));
            m_agentMayUse.Add(mine);

            EnvironmentUpdate update = m_state.Apply(m_agent, UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(mine) }));

            Assert.That(update.Ok, Is.True, update.Message);
            Assert.That(((OSDMap)update.Environment["day_cycle"])["name"].AsString(), Is.EqualTo("Mine from inventory"));
        }

        [Test]
        public void ADefaultAssetAndTheAssetTheEnvironmentAlreadyHoldsNeedNoItem()
        {
            m_assets[DefaultEnvironments.SkyAssetId] = new AssetBase { FullID = DefaultEnvironments.SkyAssetId, Type = (sbyte)AssetType.Settings, Data = DefaultEnvironments.AssetBytesOf(SettingsKind.Sky) };
            Assert.That(m_state.Apply(m_agent, UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(DefaultEnvironments.SkyAssetId) })).Ok, Is.True, "a library asset");

            UUID held = AddAsset(SettingsAsset.ToAssetBytes(Day("Held by the region")));
            Assert.That(m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(held) })).Ok, Is.True);
            m_asked.Clear();

            Assert.That(m_state.Apply(m_agent, UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(held) })).Ok, Is.True, "the region's own day asset");
            UUID parcel = UUID.Random();
            Assert.That(m_state.Apply(m_agent, parcel, 3, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(held) })).Ok, Is.True, "a parcel may take the region's day asset (anyone can read it)");
            Assert.That(m_asked, Is.Empty, "neither needed an inventory look-up");
        }

        [Test]
        public void ANoDayAssetRequestAndAnInlineDayCycleNeverAskAboutAnAsset()
        {
            Assert.That(m_state.Apply(m_agent, UUID.Zero, -1, -1, Body(new OSDMap { ["day_cycle"] = Day("Inline") })).Ok, Is.True);
            Assert.That(m_state.Apply(m_agent, UUID.Zero, -1, -1, Body(new OSDMap { ["day_length"] = OSD.FromInteger(20000) })).Ok, Is.True);
            Assert.That(m_asked, Is.Empty);
        }

        [Test]
        public void AStateWithNoWayToAskRefusesEveryAssetThatIsNotADefault()
        {
            UUID asset = AddAsset(SettingsAsset.ToAssetBytes(Day("Any")));
            EnvironmentState closed = new EnvironmentState(m_region, m_store, id => m_assets.TryGetValue(id, out AssetBase a) ? a : null);
            closed.Load();

            Assert.That(closed.Apply(m_agent, UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(asset) })).Status, Is.EqualTo(400), "fail closed");
            Assert.That(closed.Apply(UUID.Zero, UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(asset) })).Status, Is.EqualTo(400), "and an agent id of zero is no agent");
        }

        [Test]
        public void ARequestsOwnFlagsAreOnlyStoredForTheViewersDisplayAndNeverMakeAnAssetUsable()
        {
            UUID stranger = AddAsset(SettingsAsset.ToAssetBytes(Day("Not mine")));
            EnvironmentUpdate update = m_state.Apply(m_agent, UUID.Zero, -1, -1, Body(new OSDMap { ["day_asset"] = OSD.FromUUID(stranger), ["flags"] = OSD.FromInteger(0) }));
            Assert.That(update.Status, Is.EqualTo(400), "claiming to be a free, transferable item changes nothing");
        }

        [Test]
        public void TheSwitchAloneDoesNotStopALegacyRowFromBeingConvertedAtTheNextStart()
        {
            // A read error at start left no row, the estate manager then toggled the switch (which makes a row with no day of its own), and the next start must still convert the Windlight row.
            m_store.StoreRegionEnvironmentString(m_region, Fixture());
            Assert.That(m_state.SetAllowParcelOverride(false), Is.True);
            Assert.That(m_store.LoadRegionExtEnvironment(m_region).DayCycle, Is.Null);

            EnvironmentState next = NewState();
            Assert.That(next.Load(), Is.True);
            next.ConvertLegacyOnce();

            Assert.That(next.Describe(UUID.Zero, -1)["is_default"].AsBoolean(), Is.False, "converted");
            Assert.That(next.AllowParcelOverride, Is.False, "and the switch kept");
        }

        [Test]
        public void ARegionThatWasResetOrHadOnlyItsLengthSetIsNotConvertedOverTheResetAtTheNextStart()
        {
            m_store.StoreRegionEnvironmentString(m_region, Fixture());
            Assert.That(m_state.Reset(UUID.Zero, -1, -1).Ok, Is.True);

            EnvironmentState next = NewState();
            next.Load();
            next.ConvertLegacyOnce();

            Assert.That(next.Describe(UUID.Zero, -1)["is_default"].AsBoolean(), Is.True, "a manager's reset is a decision, not a missing row");
            Assert.That(m_store.LoadRegionExtEnvironment(m_region).DayCycle, Is.Null);
        }

        [Test]
        public void ARegionWithNoLegacyRowOrWithTheEmptyAnswerGetsNoConvertedRow()
        {
            EnvironmentState state = NewState();
            state.Load();
            state.ConvertLegacyOnce();
            Assert.That(m_store.LoadRegionExtEnvironment(m_region), Is.Null);

            m_store.StoreRegionEnvironmentString(m_region, Halcyon.Framework.Communications.Capabilities.EnvironmentSettings.EmptySettings(UUID.Zero, m_region));
            state.ConvertLegacyOnce();
            Assert.That(m_store.LoadRegionExtEnvironment(m_region), Is.Null, "what the legacy capability answers when nothing was saved is not settings");

            m_store.StoreRegionEnvironmentString(m_region, "garbage");
            state.ConvertLegacyOnce();
            Assert.That(m_store.LoadRegionExtEnvironment(m_region), Is.Null, "and a row that cannot be converted leaves the default");
        }

        [Test]
        public void ALegacyViewerThatSavesWhileTheRegionIsEepIsSeenByEepViewers()
        {
            Assert.That(m_state.ReplaceRegionFromWindlight(Fixture(), StoredEnvironment.SourceViewer), Is.True);
            Assert.That(m_state.Describe(UUID.Zero, -1)["env_version"].AsInteger(), Is.EqualTo(2));
            Assert.That(m_state.ReplaceRegionFromWindlight("garbage", StoredEnvironment.SourceViewer), Is.False);
            Assert.That(m_state.Describe(UUID.Zero, -1)["env_version"].AsInteger(), Is.EqualTo(2), "a save that cannot be converted changes nothing");
        }

        [Test]
        public void AStoreThatFailsFailsTheSetAndLeavesTheOldEnvironmentInForce()
        {
            m_state.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_cycle"] = Day("Before") }));
            // A database that has not had region upgrade 2: nothing can be read from the new tables, and a write throws.
            IRegionDataStore broken = NSubstitute.Substitute.For<IRegionDataStore>();
            broken.LoadParcelExtEnvironments(Arg.Any<UUID>()).Returns(new List<StoredEnvironment>());
            broken.When(b => b.StoreRegionExtEnvironment(Arg.Any<StoredEnvironment>())).Do(_ => throw new InvalidOperationException("Table 'region_environment' doesn't exist"));
            EnvironmentState failing = new EnvironmentState(m_region, broken, id => null);
            Assert.That(failing.Load(), Is.True);

            EnvironmentUpdate update = failing.ApplyTrusted(UUID.Zero, -1, -1, Body(new OSDMap { ["day_cycle"] = Day("After") }));
            Assert.That(update.Status, Is.EqualTo((int)HttpStatusCode.InternalServerError));
            Assert.That(update.Message, Does.Not.Contain("Exception"));
            Assert.That(failing.Describe(UUID.Zero, -1)["day_names"].AsString(), Is.EqualTo("Halcyon Day"), "nothing was made visible that was not stored");
        }
    }
}
