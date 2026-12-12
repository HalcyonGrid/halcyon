using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Data.Null;
using Halcyon.Framework;
using Halcyon.Framework.Serialization.External;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.CoreModules.World.Estate;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Damage
{
    /// <summary>
    /// Where damage is on (handoff brief 123 item B6 stage 2, ADR scripting/0010 point 2): Second Life's rule, the region entirely damage-enabled or the parcel with the flag, behind today's setting, which is the
    /// one thing that keeps a region without damage until its estate manager ticks "Allow Damage". The checkbox sets both; the viewer and <c>llGetRegionFlags</c> are told the new switch; a region with no row of
    /// <c>regioncombat</c> has it off.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class WhereDamageIsOnTests
    {
        private static readonly Vector3 Here = new Vector3(128f, 128f, PrivacyWorld.Ground + 1f);

        // ---- the rule: the old setting, the new switch, the parcel flag

        [TestCase(false, false, false)]
        [TestCase(false, false, true)]
        [TestCase(false, true, false)]
        [TestCase(false, true, true)]
        public void WhereTheOldSettingIsOffThereIsNoDamageInAnyOfTheFourCases(bool oldSetting, bool entireRegion, bool parcelFlag)
        {
            using DamageWorld world = new DamageWorld(entireRegion, oldSetting);
            world.ParcelDamage(Here.X, Here.Y, parcelFlag);

            Assert.That(DamageRules.IsOnAt(world.Scene, Here), Is.False);
        }

        [TestCase(true, false, false, false)]
        [TestCase(true, false, true, true)]
        [TestCase(true, true, false, true)]
        [TestCase(true, true, true, true)]
        public void WhereTheOldSettingIsOnTheNewSwitchOrTheParcelFlagTurnsDamageOn(bool oldSetting, bool entireRegion, bool parcelFlag, bool expected)
        {
            using DamageWorld world = new DamageWorld(entireRegion, oldSetting);
            world.ParcelDamage(Here.X, Here.Y, parcelFlag);

            Assert.That(DamageRules.IsOnAt(world.Scene, Here), Is.EqualTo(expected));
        }

        [Test]
        public void TheParcelAtThePointDecidesAndAParcelNextToItDoesNot()
        {
            using DamageWorld world = new DamageWorld(entireRegion: false);
            world.World.MakeParcel(0, 0, 128, 256);   // the west half, a parcel of its own
            world.ParcelDamage(10f, 100f, true);

            Assert.That(DamageRules.IsOnAt(world.Scene, new Vector3(10f, 100f, 30f)), Is.True, "on the damage parcel");
            Assert.That(DamageRules.IsOnAt(world.Scene, new Vector3(200f, 100f, 30f)), Is.False, "the rest of the region is the safe parcel");
        }

        [Test]
        public void AParcelFlagAppliesAtEveryHeight()
        {
            using DamageWorld world = new DamageWorld(entireRegion: false);
            world.ParcelDamage(Here.X, Here.Y, true);

            Assert.That(DamageRules.IsOnAt(world.Scene, new Vector3(Here.X, Here.Y, 5000f)), Is.True);
            Assert.That(DamageRules.IsOnAt(world.Scene, new Vector3(Here.X, Here.Y, -50f)), Is.True);
        }

        [Test]
        public void ARegionWithNoParcelAtAllIsDamageOnlyWhereTheWholeRegionIs()
        {
            Scene scene = SceneHelper.CreateFullScene(0, 1000, 1000);   // no parcels: the land channel finds none
            try
            {
                scene.RegionInfo.RegionSettings.AllowDamage = true;
                Assert.That(DamageRules.IsOnAt(scene, Here), Is.False);

                scene.ChangeCombatSettings(s => s.EntireRegionDamage = true);
                Assert.That(DamageRules.IsOnAt(scene, Here), Is.True);
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        // ---- the checkbox

        private sealed class NoEstateStore : IEstateDataStore
        {
            public void Initialize(string connectstring) { }
            public EstateSettings LoadEstateSettings(UUID regionID, string regionName, UUID masterAvatarID, bool writable) { return null; }
            public EstateSettings LoadEstateSettings(UUID regionID) { return null; }
            public void StoreEstateSettings(EstateSettings es, uint listsToSave) { }
            public List<UUID> GetEstateRegions(uint estateID) { return new List<UUID>(); }
            public Telehub FindTelehub(UUID regionID) { return null; }
            public void AddTelehub(Telehub telehub) { }
            public void RemoveTelehub(UUID regionID) { }
        }

        private sealed class Rig : IDisposable
        {
            public readonly Scene Scene;
            public readonly EstateManagementModule Estate = new EstateManagementModule();
            public readonly NullDataStore Store;

            public Rig(bool oldSetting, bool entireRegion)
            {
                Store = new NullDataStore();
                Scene = SceneHelper.CreateFullScene(0, 1000, 1000, UUID.Random(), "Damage flags", null, Store);
                typeof(StorageManager).GetField("m_estateDataStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(Scene.StorageManager, new NoEstateStore());
                Estate.Initialize(Scene, new global::Halcyon.Configuration.ConfigSource());
                Scene.RegionInfo.RegionSettings.AllowDamage = oldSetting;
                Scene.ChangeCombatSettings(s => s.EntireRegionDamage = entireRegion);
            }

            public void Tick(bool allowDamage)
            {
                Estate.SetRegionInfo(false, false, allowDamage, false, 40, 1f, 13, false, true, null);
            }

            public bool FlagIsSet { get { return (Estate.GetRegionFlags() & (uint)RegionFlags.AllowDamage) != 0; } }

            public void Dispose() { SceneHelper.TearDownScene(Scene); }
        }

        [Test]
        public void TickingAllowDamageSetsTheOldSettingAndTheNewSwitch()
        {
            using Rig rig = new Rig(oldSetting: false, entireRegion: false);

            rig.Tick(allowDamage: true);

            Assert.That(rig.Scene.RegionInfo.RegionSettings.AllowDamage, Is.True, "a region that was without damage is without it no more");
            Assert.That(rig.Scene.CombatSettings.EntireRegionDamage, Is.True);
        }

        [Test]
        public void UntickingAllowDamageClearsTheNewSwitchOnlyAndLeavesTheOldSetting()
        {
            using Rig rig = new Rig(oldSetting: true, entireRegion: true);

            rig.Tick(allowDamage: false);

            Assert.That(rig.Scene.CombatSettings.EntireRegionDamage, Is.False);
            Assert.That(rig.Scene.RegionInfo.RegionSettings.AllowDamage, Is.True, "the old setting is the region's, not the checkbox's: unticking does not make the region safe for good");
        }

        [Test]
        public void UntickingWhereTheOldSettingWasOffLeavesItOff()
        {
            using Rig rig = new Rig(oldSetting: false, entireRegion: false);

            rig.Tick(allowDamage: false);

            Assert.That(rig.Scene.RegionInfo.RegionSettings.AllowDamage, Is.False);
            Assert.That(rig.Scene.CombatSettings.EntireRegionDamage, Is.False);
        }

        [Test]
        public void TheSwitchIsStoredAsTheRegionsRowOfRegionCombat()
        {
            using Rig rig = new Rig(oldSetting: true, entireRegion: false);

            rig.Tick(allowDamage: true);

            RegionCombatSettings stored = rig.Store.LoadRegionCombat(rig.Scene.RegionInfo.RegionID);
            Assert.That(stored, Is.Not.Null, "stored when it changed, in the table of its own");
            Assert.That(stored.EntireRegionDamage, Is.True);
        }

        [Test]
        public void TheRegionFlagsTheViewerAndLlGetRegionFlagsAreToldFollowTheNewSwitchAndNotTheOldSetting()
        {
            using (Rig rig = new Rig(oldSetting: true, entireRegion: false))
                Assert.That(rig.FlagIsSet, Is.False, "the old setting is on in nearly every region: the flag no longer says the region is entirely damage-enabled");
            using (Rig rig = new Rig(oldSetting: true, entireRegion: true))
                Assert.That(rig.FlagIsSet, Is.True);
            using (Rig rig = new Rig(oldSetting: false, entireRegion: true))
                Assert.That(rig.FlagIsSet, Is.False, "the flag is told only where damage really is on");
        }

        [Test]
        public void TheCapabilityKeepsTheSwitchWhenItsBodyHasNoAllowDamage()
        {
            using Rig rig = new Rig(oldSetting: true, entireRegion: false);
            EstateCapsModule.EstateCaps caps = new EstateCapsModule.EstateCaps(rig.Scene, rig.Estate, UUID.Random(), new AgentRateLimiter(), new AgentRateLimiter());
            rig.Scene.Permissions.OnIssueEstateCommand += (user, scene, ownerCommand) => true;

            caps.RegionInfo(new OSDMap { ["agent_limit"] = OSD.FromInteger(30) });

            Assert.That(rig.Scene.CombatSettings.EntireRegionDamage, Is.False, "a field the viewer leaves out keeps the setting as it was");
        }

        [Test]
        public void TheCapabilityTickAllowDamageSetsBoth()
        {
            using Rig rig = new Rig(oldSetting: false, entireRegion: false);
            EstateCapsModule.EstateCaps caps = new EstateCapsModule.EstateCaps(rig.Scene, rig.Estate, UUID.Random(), new AgentRateLimiter(), new AgentRateLimiter());
            rig.Scene.Permissions.OnIssueEstateCommand += (user, scene, ownerCommand) => true;

            caps.RegionInfo(new OSDMap { ["allow_damage"] = OSD.FromBoolean(true) });

            Assert.That(rig.Scene.RegionInfo.RegionSettings.AllowDamage, Is.True);
            Assert.That(rig.Scene.CombatSettings.EntireRegionDamage, Is.True);
        }

        // ---- an Apply that does not change the box changes nothing (review of the damage build, finding L5)

        [Test]
        public void AnApplyThatLeavesTheBoxAsTheViewerShowedItKeepsTheSwitchAnOperatorPlannedOn()
        {
            // the route set the switch on while the old setting is off: the viewer shows the box unticked
            using Rig rig = new Rig(oldSetting: false, entireRegion: true);
            Assert.That(rig.FlagIsSet, Is.False, "shown unticked");

            rig.Tick(allowDamage: false);   // an estate manager changes "Block Fly" and presses Apply: the box is as it was shown

            Assert.That(rig.Scene.CombatSettings.EntireRegionDamage, Is.True, "nobody asked for the switch to change");
            Assert.That(rig.Scene.RegionInfo.RegionSettings.AllowDamage, Is.False);
        }

        [Test]
        public void AnApplyThatLeavesTheBoxAsShownKeepsTheOldSettingAnOperatorPlannedOffToo()
        {
            using Rig rig = new Rig(oldSetting: true, entireRegion: false);

            rig.Tick(allowDamage: false);

            Assert.That((rig.Scene.RegionInfo.RegionSettings.AllowDamage, rig.Scene.CombatSettings.EntireRegionDamage), Is.EqualTo((true, false)));
        }

        [Test]
        public void TickingTheBoxWhereTheViewerShowedItUntickedSetsBothEvenWhenTheSwitchWasAlreadyOn()
        {
            using Rig rig = new Rig(oldSetting: false, entireRegion: true);

            rig.Tick(allowDamage: true);

            Assert.That((rig.Scene.RegionInfo.RegionSettings.AllowDamage, rig.Scene.CombatSettings.EntireRegionDamage), Is.EqualTo((true, true)));
        }

        [Test]
        public void TheCapabilityWithoutAllowDamageKeepsAPlannedSwitchAndDoesNotTurnTheOldSettingOn()
        {
            using Rig rig = new Rig(oldSetting: false, entireRegion: true);
            EstateCapsModule.EstateCaps caps = new EstateCapsModule.EstateCaps(rig.Scene, rig.Estate, UUID.Random(), new AgentRateLimiter(), new AgentRateLimiter());
            rig.Scene.Permissions.OnIssueEstateCommand += (user, scene, ownerCommand) => true;

            caps.RegionInfo(new OSDMap { ["agent_limit"] = OSD.FromInteger(30) });

            Assert.That((rig.Scene.RegionInfo.RegionSettings.AllowDamage, rig.Scene.CombatSettings.EntireRegionDamage), Is.EqualTo((false, true)), "a field the viewer leaves out is the box as it was shown: unticked");
        }

        // ---- the row of regioncombat

        [Test]
        public void ARegionWithNoRowHasTheSwitchOffAndEveryDefault()
        {
            Scene scene = SceneHelper.CreateFullScene(0, 1003, 1000);
            RegionCombatSettings none = scene.CombatSettings;
            SceneHelper.TearDownScene(scene);

            Assert.That(none.EntireRegionDamage, Is.False);
            Assert.That((none.AllowDamageAdjust, none.RestrictCombatLog, none.RestoreHealth, none.InvulnerabilityTime, none.DamageThrottle, none.DeathAction, none.DamageLimit, none.ImpactDamage),
                Is.EqualTo((true, false, true, 0.0, 0.0, 0, 0.0, true)));
            Assert.That(none.HealthRegenRate, Is.EqualTo(1.0 / 6.0).Within(1e-12));
            Assert.That((none.DamageAdjustFloor, none.DamageAdjustCeiling, none.HealThrottle), Is.EqualTo(((double?)null, (double?)null, (double?)null)), "the three bounds are unset");
        }

        [Test]
        public void ARegionThatStartsReadsItsRowFromTheStore()
        {
            NullDataStore store = new NullDataStore();
            UUID id = UUID.Random();
            store.StoreRegionCombat(id, new RegionCombatSettings { EntireRegionDamage = true, DeathAction = 2, HealthRegenRate = 0.5, DamageAdjustFloor = -10 });

            Scene scene = SceneHelper.CreateFullScene(0, 1001, 1000, id, "Damage row", null, store);
            try
            {
                Assert.That(scene.CombatSettings.EntireRegionDamage, Is.True, "after a restart the region is as it was left");
                Assert.That((scene.CombatSettings.DeathAction, scene.CombatSettings.HealthRegenRate, scene.CombatSettings.DamageAdjustFloor), Is.EqualTo((2, 0.5, (double?)-10)));
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        [Test]
        public void AChangeIsStoredAndAFailedStoreChangesNothing()
        {
            RecordingDataStore store = new RecordingDataStore();
            Scene scene = SceneHelper.CreateFullScene(0, 1002, 1000, UUID.Random(), "Damage change", null, store);
            try
            {
                Assert.That(scene.ChangeCombatSettings(s => s.DeathAction = 3), Is.True);
                Assert.That(store.RegionCombatStores, Is.EqualTo(1));
                Assert.That(store.LoadRegionCombat(scene.RegionInfo.RegionID).DeathAction, Is.EqualTo(3));
                Assert.That(scene.CombatSettings.DeathAction, Is.EqualTo(3));

                store.RegionCombatFailing = true;
                Assert.That(scene.ChangeCombatSettings(s => s.DeathAction = 1), Is.False, "the store failed");
                Assert.That(scene.CombatSettings.DeathAction, Is.EqualTo(3), "memory is as it was: a change is visible only after it is stored");
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        // ---- an archive load

        [Test]
        public void AnArchiveLoadThatSetsAllowDamageChangesTheOldSettingOnly()
        {
            using DamageWorld world = new DamageWorld(entireRegion: false, oldSetting: false);
            RegionSettings loaded = new RegionSettings { AllowDamage = true };
            world.Scene.RegisterModuleInterface<IEstateModule>(NSubstitute.Substitute.For<IEstateModule>());
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(RegionSettingsSerializer.Serialize(loaded));
            using ArchiveReadRequest request = new ArchiveReadRequest(new global::Halcyon.Configuration.ConfigSource(), world.Scene, new MemoryStream(), true, Guid.Empty, false, false, 0);

            typeof(ArchiveReadRequest).GetMethod("LoadRegionSettings", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(request, new object[] { "settings/region.xml", bytes });

            Assert.That(world.Scene.RegionInfo.RegionSettings.AllowDamage, Is.True);
            Assert.That(world.Scene.CombatSettings.EntireRegionDamage, Is.False, "an archive's flag is the old setting: it turns on nothing a region's manager did not");
        }
    }
}
