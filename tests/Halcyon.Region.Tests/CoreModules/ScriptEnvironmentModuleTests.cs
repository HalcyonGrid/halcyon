using System.Collections.Generic;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.CoreModules.World.Permissions;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>llSetEnvironment</c> on the region side (docs/environment.md "llSetEnvironment"), through the real permissions module and the real extended-environment module: the script's owner needs the rights
    /// the viewers ask a person for, a parcel needs an environment of its own, the altitude picks the track, an empty list takes the overrides off, the throttle and the broadcast gate cut a flood, and the
    /// change is stored so that it survives a restart.
    /// </summary>
    [TestFixture]
    public class ScriptEnvironmentModuleTests
    {
        private readonly UUID m_regionId = UUID.Random();
        private Scene m_scene;
        private TestCommunicationsManager.TestProfiles m_profiles;
        private ExtEnvironmentModule m_module;
        private ILandObject m_parcel;
        private LandData m_land;
        private IEstateModule m_estate;
        private IGroupsModule m_groups;
        private long m_now;

        private readonly UUID m_owner = UUID.Random();
        private readonly UUID m_stranger = UUID.Random();
        private readonly UUID m_manager = UUID.Random();
        private readonly UUID m_god = UUID.Random();
        private readonly UUID m_group = UUID.Random();
        private readonly UUID m_scriptA = UUID.Random();
        private readonly UUID m_scriptB = UUID.Random();

        private static readonly Vector3 Region = new Vector3(-1, -1, 0);
        private static readonly Vector3 OnParcel = new Vector3(128, 128, 0);

        [SetUp]
        public void SetUp()
        {
            m_now = 5_000_000;
            m_scene = SceneHelper.CreateFullScene(9272, 1000, 1000, m_regionId, "Script Environment Region");
            m_profiles = ((TestCommunicationsManager)m_scene.CommsManager).Profiles;

            ConfigSource startup = new ConfigSource();
            IConfig config = startup.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            config.Set("allow_grid_gods", true);
            new PermissionsModule().Initialize(m_scene, startup);

            m_profiles.Set(m_god, 200);
            m_profiles.Set(m_manager, 0);
            m_scene.RegionInfo.EstateSettings.AddEstateManager(m_manager);

            m_land = new LandData { GlobalID = UUID.Random(), OwnerID = m_owner, LocalID = 3 };
            m_parcel = Substitute.For<ILandObject>();
            m_parcel.landData.Returns(m_land);
            ILandChannel land = Substitute.For<ILandChannel>();
            land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns((ILandObject)null);
            land.GetLandObject(128f, 128f).Returns(m_parcel);
            land.GetLandObject(3).Returns(m_parcel);
            land.AllParcels().Returns(new List<ILandObject> { m_parcel });
            m_scene.LandChannel = land;

            m_estate = Substitute.For<IEstateModule>();
            m_scene.RegisterModuleInterface<IEstateModule>(m_estate);
            m_groups = Substitute.For<IGroupsModule>();
            m_scene.RegisterModuleInterface<IGroupsModule>(m_groups);

            StartModule();
        }

        private void StartModule()
        {
            m_module = new ExtEnvironmentModule { Clock = () => m_now };
            m_module.Initialize(new ConfigSource());
            m_module.AddRegion(m_scene);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private int Set(UUID owner, UUID script, Vector3 position, params object[] rules)
        {
            return m_module.SetEnvironment(owner, script, position, rules, s => null, out _);
        }

        private int SetWithReason(UUID owner, Vector3 position, out string reason, params object[] rules)
        {
            return m_module.SetEnvironment(owner, m_scriptA, position, rules, s => null, out reason);
        }

        private double Gamma(Vector3 position)
        {
            Assert.That(m_module.ReadEnvironment(position, new[] { EnvironmentRule.SKY_GAMMA }, 0, out List<object> values, out _), Is.EqualTo(EnvironmentReadStatus.Ok));
            return (float)values[0];
        }

        /// <summary>The parcel has an environment of its own, as a viewer gives it (through the capability's own code path).</summary>
        private void GiveTheParcelADay()
        {
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            string body = OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = new OSDMap { ["day_cycle"] = day } });
            ExtEnvironmentCaps caps = new ExtEnvironmentCaps(m_scene, StateOf(m_module), m_module, m_owner);
            Assert.That(caps.Set(new System.Collections.Specialized.NameValueCollection { ["parcelid"] = "3" }, body).Status, Is.EqualTo(200));
        }

        private static EnvironmentState StateOf(ExtEnvironmentModule module)
        {
            return (EnvironmentState)typeof(ExtEnvironmentModule).GetField("m_state", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(module);
        }

        // ---- the region

        [Test]
        public void AnEstateManagerChangesTheRegionsEnvironmentAndAScriptReadsItBack()
        {
            double before = Gamma(Region);

            Assert.That(Set(m_manager, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok));

            Assert.That(before, Is.Not.EqualTo(7));
            Assert.That(Gamma(Region), Is.EqualTo(7));
            Assert.That(Gamma(OnParcel), Is.EqualTo(7), "the parcel without a day of its own is the region's");
        }

        [Test]
        public void AScriptWhoseOwnerOwnsAParcelButIsNoEstateManagerMayNotChangeTheRegion()
        {
            double before = Gamma(Region);

            Assert.That(Set(m_owner, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions));
            Assert.That(Set(m_stranger, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions));

            Assert.That(Gamma(Region), Is.EqualTo(before));
        }

        [Test]
        public void SkyDomeReadsBackWhatWasSetAndTheFixedApproximationWhenNothingWas()
        {
            Assert.That(m_module.ReadEnvironment(Region, new[] { EnvironmentRule.SKY_DOME }, 0, out List<object> before, out _), Is.EqualTo(EnvironmentReadStatus.Ok));
            Assert.That(before.Take(2), Is.EqualTo(new object[] { 0.96f, 15000f }), "nothing set: the viewers' fixed dome");

            Assert.That(Set(m_manager, m_scriptA, Region, EnvironmentRule.SKY_DOME, 0.25f, 1500f, 5000f), Is.EqualTo(EnvironmentStatus.Ok));

            Assert.That(m_module.ReadEnvironment(Region, new[] { EnvironmentRule.SKY_DOME }, 0, out List<object> after, out _), Is.EqualTo(EnvironmentReadStatus.Ok));
            Assert.That(after, Is.EqualTo(new object[] { 0.25f, 1500f, 5000f }), "offset, radius and maximum altitude as set; the radius is inside the range llSetEnvironment takes (1000 to 2000)");
        }

        [Test]
        public void AnEmptyListAtZMinusOneTakesEveryOverrideOffTheRegion()
        {
            double before = Gamma(Region);
            Set(m_manager, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f);

            Assert.That(Set(m_manager, m_scriptA, Region), Is.EqualTo(EnvironmentStatus.Ok));

            Assert.That(Gamma(Region), Is.EqualTo(before));
        }

        [Test]
        public void AnEmptyListFromSomeoneWhoMayNotChangeTheRegionTakesNothingOff()
        {
            Set(m_manager, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f);

            Assert.That(Set(m_stranger, m_scriptB, Region), Is.EqualTo(EnvironmentStatus.NoPermissions));

            Assert.That(Gamma(Region), Is.EqualTo(7));
        }

        [Test]
        public void TheAltitudePicksTheTrackAndMinusOneIsAllOfThem()
        {
            double before = Gamma(Region);

            // The default day has sky on track 1 only, so a change at 5000 m (track 4) changes what a script reads at the ground: nothing.
            Assert.That(Set(m_manager, m_scriptA, new Vector3(-1, -1, 5000), EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Gamma(Region), Is.EqualTo(before));

            Assert.That(Set(m_manager, m_scriptA, new Vector3(-1, -1, 20), EnvironmentRule.SKY_GAMMA, 6f), Is.EqualTo(EnvironmentStatus.Ok), "an altitude on the ground-level track");
            Assert.That(Gamma(Region), Is.EqualTo(6));

            Assert.That(Set(m_manager, m_scriptA, new Vector3(-1, -1, -1), EnvironmentRule.SKY_GAMMA, 4f), Is.EqualTo(EnvironmentStatus.Ok), "all tracks");
            Assert.That(Gamma(Region), Is.EqualTo(6), "the track's own value beats the all-tracks one");
        }

        [Test]
        public void AnEmptyListAtAnAltitudeTakesOffOnlyThatTrack()
        {
            Set(m_manager, m_scriptA, new Vector3(-1, -1, 20), EnvironmentRule.SKY_GAMMA, 6f);
            Set(m_manager, m_scriptA, new Vector3(-1, -1, -1), EnvironmentRule.SKY_GAMMA, 4f);

            Assert.That(Set(m_manager, m_scriptA, new Vector3(-1, -1, 20)), Is.EqualTo(EnvironmentStatus.Ok));

            Assert.That(Gamma(Region), Is.EqualTo(4), "back to the all-tracks override");
        }

        // ---- a parcel

        [Test]
        public void AScriptOfParcelAsOwnerPassingParcelBsCoordinatesIsRefusedAndBsOwnerIsNot()
        {
            UUID ownerB = UUID.Random();
            LandData landB = new LandData { GlobalID = UUID.Random(), OwnerID = ownerB, LocalID = 4 };
            ILandObject parcelB = Substitute.For<ILandObject>();
            parcelB.landData.Returns(landB);
            m_scene.LandChannel.GetLandObject(200f, 200f).Returns(parcelB);
            Vector3 onB = new Vector3(200, 200, 0);
            GiveTheParcelADay();   // parcel A, owned by m_owner, has an environment of its own

            Assert.That(Set(m_owner, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok), "its own parcel");
            Assert.That(Set(m_owner, m_scriptA, onB, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions), "another resident's parcel, by position");
            Assert.That(Set(ownerB, m_scriptB, onB, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoEnvironment), "B's owner is permitted (B has no environment of its own yet)");
            Assert.That(Set(ownerB, m_scriptB, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions), "and A is not B's owner's");
        }

        [Test]
        public void AStrangersHugeHostileListIsRefusedForPermissionWithNothingParsedAndNothingConsumedFromAnyBucket()
        {
            // The order of the checks as a whole: where, who, throttle, rules, store, tell. A script that may not change the environment is refused at "who": its list is never looked at.
            List<object> hostile = new List<object>();
            for (int i = 0; i < 20_000; i++)
            {
                hostile.Add(EnvironmentRule.SKY_CLOUD_TEXTURE);
                hostile.Add("a-name-" + i);
            }
            int resolved = 0;
            string reason = null;
            int refused = 0;
            for (int i = 0; i < 300; i++)
            {
                int status = m_module.SetEnvironment(m_stranger, UUID.Random(), Region, hostile, name => { resolved++; return null; }, out reason);
                if (status == EnvironmentStatus.NoPermissions)
                    refused++;
            }

            Assert.That(refused, Is.EqualTo(300), "-9 every time, not -5 for the length of the list");
            Assert.That(resolved, Is.EqualTo(0), "nothing was parsed: no texture name was looked up");
            Assert.That(reason, Does.Not.Contain("rule"), "and the answer does not say the list was wrong");

            // Nothing was consumed from the region's bucket or the owner's: the owner who is allowed has its whole burst (20) and the region has its (40) left.
            int ok = 0;
            for (int i = 0; i < 25; i++)
            {
                if (Set(m_manager, UUID.Random(), Region, EnvironmentRule.SKY_GAMMA, 1f + i % 19) == EnvironmentStatus.Ok)
                    ok++;
            }
            Assert.That(ok, Is.EqualTo(20), "a manager's own burst, untouched by three hundred refused calls");

            // And the stranger's own buckets: promoted a moment later it has its full burst (a script's, 10, and the owner's, 20), not what its refused calls would have left.
            m_profiles.Set(m_stranger, 0);
            m_scene.RegionInfo.EstateSettings.AddEstateManager(m_stranger);
            UUID script = UUID.Random();
            int strangerOk = 0;
            for (int i = 0; i < 12; i++)
            {
                if (Set(m_stranger, script, Region, EnvironmentRule.SKY_GAMMA, 1f + i) == EnvironmentStatus.Ok)
                    strangerOk++;
            }
            Assert.That(strangerOk, Is.EqualTo(10), "the script burst of 10: the region has 20 of its 40 left, the owner all of its 20");
        }

        [Test]
        public void AListOverTheLimitIsAnInvalidRuleOnlyOnceTheOwnerMayChangeIt()
        {
            List<object> tooLong = new List<object>();
            for (int i = 0; i < 300; i++)
            {
                tooLong.Add(EnvironmentRule.SKY_GAMMA);
                tooLong.Add(1f);
            }

            Assert.That(m_module.SetEnvironment(m_manager, m_scriptA, Region, tooLong, s => null, out _), Is.EqualTo(EnvironmentStatus.InvalidRule), "more than 512 items, for an owner who may");
            Assert.That(m_module.SetEnvironment(m_stranger, m_scriptB, Region, tooLong, s => null, out _), Is.EqualTo(EnvironmentStatus.NoPermissions), "the same list from one who may not");
        }

        [Test]
        public void AParcelThatHasNoEnvironmentOfItsOwnIsNoEnvironment()
        {
            Assert.That(Set(m_owner, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoEnvironment));
        }

        [Test]
        public void APositionWithNoParcelIsNoEnvironment()
        {
            Assert.That(Set(m_owner, m_scriptA, new Vector3(5, 5, 20), EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoEnvironment));
        }

        [Test]
        public void TheParcelsOwnerChangesItsEnvironmentAndNotTheRegions()
        {
            GiveTheParcelADay();
            double regionBefore = Gamma(Region);

            Assert.That(Set(m_owner, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok));

            Assert.That(Gamma(OnParcel), Is.EqualTo(7));
            Assert.That(Gamma(Region), Is.EqualTo(regionBefore));
        }

        [Test]
        public void AStrangerAScriptOfAStrangerCannotChangeAParcelAndTheAnswerIsTheSameWhetherOrNotItHasAnEnvironment()
        {
            Assert.That(Set(m_stranger, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions), "a parcel with no environment of its own");
            GiveTheParcelADay();
            Assert.That(Set(m_stranger, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions));
            Assert.That(Gamma(OnParcel), Is.Not.EqualTo(7));
        }

        [Test]
        public void AScriptDeededToTheGroupThatOwnsTheParcelMayChangeIt()
        {
            GiveTheParcelADay();   // while its owner is a person: the group then takes the land
            m_land.GroupID = m_group;
            m_land.IsGroupOwned = true;
            m_land.OwnerID = m_group;

            Assert.That(Set(m_group, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok));
        }

        [Test]
        public void AMemberOfTheOwningGroupMayChangeItOnlyWithPowerFortySix()
        {
            GiveTheParcelADay();   // while its owner is a person: the group then takes the land
            m_land.GroupID = m_group;
            m_land.IsGroupOwned = true;
            m_land.OwnerID = m_group;
            UUID neighbour = UUID.Random(), withPower = UUID.Random();   // the permissions module caches a member's powers, so one agent for each case
            m_groups.GetMembershipData(neighbour).Returns(new[] { new GroupMembershipData { GroupID = m_group, GroupPowers = 1UL << 45 } });
            m_groups.GetMembershipData(withPower).Returns(new[] { new GroupMembershipData { GroupID = m_group, GroupPowers = ExtEnvironmentModule.LandEnvironmentPower } });

            Assert.That(Set(neighbour, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions));
            Assert.That(Set(withPower, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok));
        }

        [Test]
        public void AScriptThatWasRefusedForPermissionIsAnsweredAgainWithoutBeingAskedForASecond()
        {
            UUID promoted = UUID.Random();
            m_profiles.Set(promoted, 0);
            Assert.That(Set(promoted, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions));
            m_scene.RegionInfo.EstateSettings.AddEstateManager(promoted);

            Assert.That(Set(promoted, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions), "the refusal of a moment ago stands: not asked again");
            Assert.That(Set(promoted, m_scriptB, Region, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok), "another script is its own question");

            m_now += 999;
            Assert.That(Set(promoted, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions), "still inside the second");
            m_now += 1001;
            Assert.That(Set(promoted, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok), "a second after the last call the permission is asked again");
        }

        [Test]
        public void ARefusalForOneParcelDoesNotAnswerTheSameScriptsCallForAnother()
        {
            GiveTheParcelADay();
            Assert.That(Set(m_owner, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions), "the owner may not change the region");

            Assert.That(Set(m_owner, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok), "but may change the parcel, in the same second");
        }

        [Test]
        public void AStrangersScriptLoopingOnGroupLandMakesAtMostOneGroupsLookup()
        {
            GiveTheParcelADay();
            m_land.GroupID = m_group;
            m_land.IsGroupOwned = true;
            m_land.OwnerID = m_group;
            m_groups.ClearReceivedCalls();

            for (int i = 0; i < 500; i++)
            {
                Assert.That(Set(m_stranger, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions));
                m_now += 3;
            }
            // Many fresh scripts of the same stranger (a fresh item id each, so no per-script memory helps): the negative cache does.
            for (int i = 0; i < 500; i++)
                Assert.That(Set(m_stranger, UUID.Random(), OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions));

            Assert.That(m_groups.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IGroupsModule.GetMembershipData)), Is.LessThanOrEqualTo(2));
        }

        [Test]
        public void AnAbsentOwnerWhoIsAMemberWithThePowerChangesGroupLandAndOneWhoIsNotIsRefused()
        {
            GiveTheParcelADay();
            m_land.GroupID = m_group;
            m_land.IsGroupOwned = true;
            m_land.OwnerID = m_group;
            UUID member = UUID.Random();
            m_groups.GetMembershipData(member).Returns(new[] { new GroupMembershipData { GroupID = m_group, GroupPowers = ExtEnvironmentModule.LandEnvironmentPower } });

            Assert.That(m_scene.GetScenePresence(member), Is.Null);
            Assert.That(Set(member, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Set(m_stranger, m_scriptB, OnParcel, EnvironmentRule.SKY_GAMMA, 8f), Is.EqualTo(EnvironmentStatus.NoPermissions));
            Assert.That(Gamma(OnParcel), Is.EqualTo(7));
        }

        [Test]
        public void WithParcelEnvironmentsSwitchedOffOnlyAGodsScriptMayChangeAParcel()
        {
            GiveTheParcelADay();
            Assert.That(m_module.SetAllowParcelEnvironment(false), Is.True);

            Assert.That(Set(m_owner, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions));
            Assert.That(Set(m_manager, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions));
            Assert.That(Set(m_god, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok));
        }

        [Test]
        public void AnEstateManagerWhoIsNotTheParcelsOwnerNorHoldsPowerFortySixMayNotChangeTheParcel()
        {
            GiveTheParcelADay();

            Assert.That(Set(m_manager, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoPermissions));
            Assert.That(Gamma(OnParcel), Is.Not.EqualTo(7));
            Assert.That(Set(m_manager, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok), "the region's own is still theirs");
        }

        [Test]
        public void AnEstateManagerWhoHoldsPowerFortySixInTheOwningGroupMayChangeTheParcel()
        {
            GiveTheParcelADay();
            m_land.GroupID = m_group;
            m_land.IsGroupOwned = true;
            m_land.OwnerID = m_group;
            m_groups.GetMembershipData(m_manager).Returns(new[] { new GroupMembershipData { GroupID = m_group, GroupPowers = ExtEnvironmentModule.LandEnvironmentPower } });

            Assert.That(Set(m_manager, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok));
        }

        // ---- errors

        [Test]
        public void ABadRuleListIsAnErrorWithAFixedPhraseThatNeverEchoesTheRulesAndChangesNothing()
        {
            double before = Gamma(Region);

            int invalid = SetWithReason(m_manager, Region, out string invalidReason, EnvironmentRule.SKY_GAMMA, 7f, 999, 1f);
            int range = SetWithReason(m_manager, Region, out string rangeReason, EnvironmentRule.SKY_GAMMA, 99.5f);
            int texture = SetWithReason(m_manager, Region, out string textureReason, EnvironmentRule.SKY_CLOUD_TEXTURE, "SECRET-NAME-123");

            Assert.That(invalid, Is.EqualTo(EnvironmentStatus.InvalidRule));
            Assert.That(range, Is.EqualTo(EnvironmentStatus.ValidationFail));
            Assert.That(texture, Is.EqualTo(EnvironmentStatus.ValidationFail));
            foreach (string reason in new[] { invalidReason, rangeReason, textureReason })
            {
                Assert.That(reason, Is.Not.Null.And.Not.Empty);
                Assert.That(reason, Does.Not.Contain("SECRET").And.Not.Contain("99.5").And.Not.Contain("999"));
            }
            Assert.That(Gamma(Region), Is.EqualTo(before), "a list with one bad rule applies none of them");
        }

        [Test]
        public void ARefusalForPermissionHasAFixedPhraseToo()
        {
            int status = SetWithReason(m_stranger, Region, out string reason, EnvironmentRule.SKY_GAMMA, 7f);

            Assert.That(status, Is.EqualTo(EnvironmentStatus.NoPermissions));
            Assert.That(reason, Is.Not.Null.And.Not.Empty);
        }

        [Test]
        public void ARegionThatHasGoneAwayIsNoEnvironmentAndNotAFault()
        {
            m_module.RemoveRegion(m_scene);

            Assert.That(Set(m_manager, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.NoEnvironment));
        }

        // ---- persistence

        [Test]
        public void AScriptsChangeIsStoredWithTheRegionAndSurvivesARestart()
        {
            Assert.That(Set(m_manager, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok));

            StartModule();   // the region restarts: a new module reads what the database holds

            Assert.That(Gamma(Region), Is.EqualTo(7));
            Assert.That(m_scene.StorageManager.DataStore.LoadRegionExtEnvironment(m_regionId).ScriptOverrides, Is.Not.Null);
        }

        // ---- the throttle and the broadcast

        [Test]
        public void AScriptThatLoopsIsThrottledAndAnotherScriptIsNot()
        {
            int ok = 0, throttled = 0;
            for (int i = 0; i < 100; i++)
            {
                int status = Set(m_manager, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 1f + i % 19);
                if (status == EnvironmentStatus.Ok) ok++;
                else if (status == EnvironmentStatus.Throttle) throttled++;
            }

            Assert.That(ok, Is.EqualTo(10), "the burst of one script");
            Assert.That(throttled, Is.EqualTo(90));
            Assert.That(Set(m_manager, m_scriptB, Region, EnvironmentRule.SKY_GAMMA, 3f), Is.EqualTo(EnvironmentStatus.Ok));

            m_now += 5000;
            Assert.That(Set(m_manager, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 2f), Is.EqualTo(EnvironmentStatus.Ok), "and it may go on as time passes");
        }

        [Test]
        public void OneOwnersManyScriptsCannotTakeTheRegionsBucketFromAnotherOwner()
        {
            UUID secondManager = UUID.Random();
            m_profiles.Set(secondManager, 0);
            m_scene.RegionInfo.EstateSettings.AddEstateManager(secondManager);

            // Five scripts of one manager, each a fresh item id and under its own burst of ten, loop with no time passing.
            UUID[] scripts = Enumerable.Range(0, 5).Select(_ => UUID.Random()).ToArray();
            int taken = 0;
            for (int i = 0; i < 100; i++)
            {
                if (Set(m_manager, scripts[i % 5], Region, EnvironmentRule.SKY_GAMMA, 1f + (i % 19)) == EnvironmentStatus.Ok)
                    taken++;
            }

            Assert.That(taken, Is.EqualTo(20), "the owner's burst, not the region's 40");
            Assert.That(Set(secondManager, UUID.Random(), Region, EnvironmentRule.SKY_GAMMA, 3f), Is.EqualTo(EnvironmentStatus.Ok), "the estate's other manager is not starved");
            int second = 0;
            for (int i = 0; i < 100; i++)
            {
                if (Set(secondManager, UUID.Random(), Region, EnvironmentRule.SKY_GAMMA, 4f + (i % 15)) == EnvironmentStatus.Ok)
                    second++;
            }
            Assert.That(second, Is.GreaterThanOrEqualTo(10), "what is left of the region's 40 after the first owner's 20 is the second owner's");
        }

        [Test]
        public void AThousandCallsInASecondTellTheAgentsOnceAndTouchTheStoreForTheBurstOnly()
        {
            m_estate.ClearReceivedCalls();
            int ok = 0;
            for (int i = 0; i < 1000; i++)
            {
                if (Set(m_manager, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 1f + (i % 19)) == EnvironmentStatus.Ok)
                    ok++;
                m_now += 1;   // a thousand calls in one second
                m_module.FlushBroadcasts();
            }

            Assert.That(ok, Is.LessThanOrEqualTo(12), "ten of burst and the refill of a second");
            Assert.That(m_estate.ReceivedCalls().Count(c => c.GetMethodInfo().Name == "sendRegionInfoPacketToAll"), Is.LessThanOrEqualTo(2),
                "RegionInfo is sent at once for the first change and once for the rest of that second");
        }

        [Test]
        public void ManyScriptsTogetherAreHeldToTheRegionsBucketAndTheAgentsAreToldOncePerInterval()
        {
            m_estate.ClearReceivedCalls();
            // Fifty managers, so that no owner's own bucket (20) is what limits it: the region's is.
            UUID[] managers = Enumerable.Range(0, 50).Select(_ => UUID.Random()).ToArray();
            foreach (UUID manager in managers)
            {
                m_profiles.Set(manager, 0);
                m_scene.RegionInfo.EstateSettings.AddEstateManager(manager);
            }
            int ok = 0;
            for (int i = 0; i < 500; i++)
            {
                if (Set(managers[i % managers.Length], UUID.Random(), Region, EnvironmentRule.SKY_GAMMA, 1f + (i % 19)) == EnvironmentStatus.Ok)
                    ok++;
                m_module.FlushBroadcasts();
            }

            Assert.That(ok, Is.EqualTo(40), "the region's burst, whoever calls");
            Assert.That(m_estate.ReceivedCalls().Count(c => c.GetMethodInfo().Name == "sendRegionInfoPacketToAll"), Is.EqualTo(1), "a second has not passed");

            m_now += 1000;
            m_module.FlushBroadcasts();
            Assert.That(m_estate.ReceivedCalls().Count(c => c.GetMethodInfo().Name == "sendRegionInfoPacketToAll"), Is.EqualTo(2), "the rest is told when the interval is up");
            m_module.FlushBroadcasts();
            Assert.That(m_estate.ReceivedCalls().Count(c => c.GetMethodInfo().Name == "sendRegionInfoPacketToAll"), Is.EqualTo(2), "and only once");
        }

        [Test]
        public void ARepeatedIdenticalSetTellsNobodyAndCostsNoWrite()
        {
            Set(m_manager, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f);
            m_module.FlushBroadcasts();
            m_estate.ClearReceivedCalls();
            int version = StateOf(m_module).RegionVersion;

            m_now += 5000;
            m_module.FlushBroadcasts();
            Assert.That(Set(m_manager, m_scriptA, Region, EnvironmentRule.SKY_GAMMA, 7f), Is.EqualTo(EnvironmentStatus.Ok));
            m_now += 5000;
            m_module.FlushBroadcasts();

            Assert.That(StateOf(m_module).RegionVersion, Is.EqualTo(version));
            Assert.That(m_estate.ReceivedCalls(), Is.Empty);
        }

        [Test]
        public void AParcelsChangeSendsTheLandUpdateToTheAgentsOnTheParcelAndNotRegionInfo()
        {
            GiveTheParcelADay();
            m_estate.ClearReceivedCalls();
            m_parcel.ClearReceivedCalls();

            Set(m_owner, m_scriptA, OnParcel, EnvironmentRule.SKY_GAMMA, 7f);
            m_module.FlushBroadcasts();

            m_parcel.Received(1).sendLandUpdateToAvatarsOverParcel();
            Assert.That(m_estate.ReceivedCalls(), Is.Empty);
        }
    }
}
