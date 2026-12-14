using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Damage
{
    /// <summary>
    /// Death (handoff brief 123 item B6 stage 2, ADR scripting/0010 point 10 and Amendment A9): health from above 0 to 0. <c>on_death</c> goes to the attachments, health is restored when the region says so,
    /// invulnerability starts, and the region's <c>death_action</c> runs: home with Second Life's alert text, the parcel's landing point, the telehub, or nothing. The old "fragged" alerts are gone.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class DeathTests
    {
        private const string DeathAlert = "You died and have been teleported to your home location";

        private DamageWorld m_world;
        private RecordingScripts m_engine;
        private readonly List<ScenePresence> m_sentHome = new List<ScenePresence>();
        private readonly List<(ScenePresence Who, Vector3 Where, Vector3 Looking)> m_sentToPlaces = new List<(ScenePresence, Vector3, Vector3)>();

        /// <summary>A script engine that records the events posted to prims.</summary>
        private sealed class RecordingScripts : IScriptModule
        {
            public readonly List<(uint LocalId, string Name, object[] Args)> Posted = new List<(uint, string, object[])>();

            public string ScriptEngineName { get { return "recording"; } }
            public string Name { get { return "RecordingScripts"; } }
            public Type ReplaceableInterface { get { return null; } }
            public string GetAssemblyName(UUID itemID) { throw new NotImplementedException(); }
            public string GetXMLState(UUID itemID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
            public ScriptRuntimeInformation GetScriptInformation(UUID itemId) { throw new NotImplementedException(); }
            public IDictionary<UUID, bool> GetScriptsRunning(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public IDictionary<UUID, bool> GetScriptsEnabled(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public bool PostScriptEvent(UUID itemID, string name, object[] args) { return true; }
            public bool PostForwardedScriptEvent(UUID itemID, byte[] serializedEvent) { return true; }
            public bool PostObjectEvent(uint localId, string name, object[] args) { lock (Posted) Posted.Add((localId, name, args)); return true; }
            public void DisableScriptTraces() { }
            public byte[] GetBinaryStateSnapshot(UUID uUID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
            public Dictionary<UUID, byte[]> GetBytecodeForAssets(IEnumerable<UUID> assetIds) { throw new NotImplementedException(); }
            public void ResumeAfterDerezStop(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public void Initialize(IConfigSource source) { }
            public void AddRegion(Scene scene) { }
            public void RegionLoaded(Scene scene) { }
            public void RemoveRegion(Scene scene) { }
            public void PostInitialize() { }
            public void Close() { }
        }

        [SetUp]
        public void SetUp()
        {
            m_world = new DamageWorld();
            m_engine = new RecordingScripts();
            m_world.Scene.RegisterModuleInterface<IScriptModule>(m_engine);
            m_sentHome.Clear();
            m_sentToPlaces.Clear();
            m_world.Module.SendHomeSeam = who => m_sentHome.Add(who);
            m_world.Module.SendToPlaceSeam = (who, where, looking) => m_sentToPlaces.Add((who, where, looking));
        }

        [TearDown]
        public void TearDown() { m_world.Dispose(); }

        private SceneObjectPart WearWithHandler(PrivacyWorld.Avatar wearer, ScriptEvents handles)
        {
            SceneObjectGroup hat = m_world.World.Wear(wearer);
            hat.RootPart.SetScriptEvents(UUID.Random(), (long)handles);
            return hat.RootPart;
        }

        private IEnumerable<uint> OnDeathPostedTo()
        {
            lock (m_engine.Posted)
                return m_engine.Posted.Where(p => p.Name == "on_death").Select(p => p.LocalId).ToList();
        }

        // ---- what a death does

        [Test]
        public void ADeathPostsOnDeathToEachAttachmentPartWithTheHandlerAndNoOtherPart()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart withHandler = WearWithHandler(avatar, ScriptEvents.on_death);
            SceneObjectPart other = WearWithHandler(avatar, ScriptEvents.touch_start);
            SceneObjectPart bystander = WearWithHandler(m_world.Avatar(50f, 50f), ScriptEvents.on_death);

            m_world.Hit(avatar, 100f);

            Assert.That(OnDeathPostedTo(), Is.EqualTo(new[] { withHandler.LocalId }), "the attachment of the avatar that died, with a handler: nothing else");
            Assert.That(m_engine.Posted.Where(p => p.Name == "on_death").All(p => p.Args.Length == 0), Is.True, "on_death takes no argument");
        }

        [Test]
        public void ADeathThatLeavesHealthAboveZeroPostsNothing()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            WearWithHandler(avatar, ScriptEvents.on_death);

            m_world.Hit(avatar, 99f);

            Assert.That(OnDeathPostedTo(), Is.Empty);
            Assert.That(m_sentHome, Is.Empty);
        }

        [Test]
        public void HealthIsRestoredWhenRestoreHealthIsOnAndTheViewerIsToldSo()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Hit(avatar, 100f);

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
            Assert.That(avatar.Viewer.HealthsSent.Last(), Is.EqualTo(100f));
        }

        [Test]
        public void HealthStaysAtZeroWhenRestoreHealthIsOff()
        {
            m_world.Settings(s => s.RestoreHealth = false);
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Hit(avatar, 100f);

            Assert.That(avatar.Presence.Health, Is.EqualTo(0f));
            Assert.That(avatar.Viewer.HealthsSent.Last(), Is.EqualTo(0f));
        }

        [Test]
        public void InvulnerabilityStartsWhenTheRegionSaysSoAndEndsByItself()
        {
            m_world.Settings(s => s.InvulnerabilityTime = 3.0);
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Hit(avatar, 100f);
            Assert.That(avatar.Presence.IsInvulnerable, Is.True);
            Assert.That(avatar.Presence.InvulnerableMillisecondsLeft, Is.EqualTo(3_000).Within(5));

            m_world.Hit(avatar, 50f);
            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "it receives nothing meanwhile");

            m_world.Advance(3_001);
            Assert.That(avatar.Presence.IsInvulnerable, Is.False);
            m_world.Advance(DamageRules.DeathActionGraceMilliseconds);   // and the avatar is no longer on its way anywhere
            m_world.Hit(avatar, 50f);
            Assert.That(avatar.Presence.Health, Is.EqualTo(50f));
        }

        [Test]
        public void NoInvulnerabilityWhenTheTimeIsZero()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Hit(avatar, 100f);

            Assert.That(avatar.Presence.IsInvulnerable, Is.False);
        }

        [Test]
        public void ASecondDamageAtZeroHealthIsNotASecondDeath()
        {
            m_world.Settings(s => s.RestoreHealth = false);
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            WearWithHandler(avatar, ScriptEvents.on_death);

            m_world.Hit(avatar, 100f);
            m_world.Hit(avatar, 30f);

            Assert.That(OnDeathPostedTo().Count(), Is.EqualTo(1));
            Assert.That(m_sentHome.Count, Is.EqualTo(1));
            Assert.That(avatar.Presence.Health, Is.EqualTo(0f));
        }

        [Test]
        public void TwoEventsInOneFrameThatTakeAnAvatarToZeroAreOneDeath()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            WearWithHandler(avatar, ScriptEvents.on_death);
            m_world.Module.Post(new DamageEvent { Target = avatar.Id, Amount = 60f, OriginalAmount = 60f });
            m_world.Module.Post(new DamageEvent { Target = avatar.Id, Amount = 60f, OriginalAmount = 60f });

            m_world.Tick();

            Assert.That(OnDeathPostedTo().Count(), Is.EqualTo(1));
            Assert.That(m_sentHome.Count, Is.EqualTo(1));
        }

        // ---- the four actions

        [Test]
        public void ActionZeroSendsTheExactAlertAndTheAvatarHome()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Hit(avatar, 100f);

            Assert.That(avatar.Viewer.Alerts, Is.EqualTo(new[] { DeathAlert }), "exactly the text the viewers count a death by");
            Assert.That(m_sentHome, Is.EqualTo(new[] { avatar.Presence }));
            Assert.That(m_sentToPlaces, Is.Empty);
        }

        [Test]
        public void ActionOneSendsTheAvatarToTheLandingPointOfItsParcel()
        {
            m_world.Settings(s => s.DeathAction = 1);
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            m_world.ParcelAt(128f, 128f).landData.LandingType = Halcyon.Region.Framework.Scenes.LandingType.LandingPoint;
            m_world.ParcelAt(128f, 128f).landData.UserLocation = new Vector3(40f, 50f, 25f);
            m_world.ParcelAt(128f, 128f).landData.UserLookAt = new Vector3(0f, 1f, 0f);

            m_world.Hit(avatar, 100f);

            Assert.That(m_sentToPlaces, Is.EqualTo(new[] { (avatar.Presence, new Vector3(40f, 50f, 25f), new Vector3(0f, 1f, 0f)) }));
            Assert.That(m_sentHome, Is.Empty);
        }

        [Test]
        public void ActionOneWithNoLandingPointFallsBackToHome()
        {
            m_world.Settings(s => s.DeathAction = 1);
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Hit(avatar, 100f);

            Assert.That(m_sentToPlaces, Is.Empty);
            Assert.That(m_sentHome, Is.EqualTo(new[] { avatar.Presence }));
            Assert.That(avatar.Viewer.Alerts, Is.EqualTo(new[] { DeathAlert }), "home is home, whichever action got there");
        }

        private sealed class TelehubStore : IEstateDataStore
        {
            public Telehub Telehub;
            public void Initialize(string connectstring) { }
            public EstateSettings LoadEstateSettings(UUID regionID, string regionName, UUID masterAvatarID, bool writable) { return null; }
            public EstateSettings LoadEstateSettings(UUID regionID) { return null; }
            public void StoreEstateSettings(EstateSettings es, uint listsToSave) { }
            public List<UUID> GetEstateRegions(uint estateID) { return new List<UUID>(); }
            public Telehub FindTelehub(UUID regionID) { return Telehub; }
            public void AddTelehub(Telehub telehub) { }
            public void RemoveTelehub(UUID regionID) { }
        }

        private TelehubStore WithTelehub(Telehub telehub)
        {
            TelehubStore store = new TelehubStore { Telehub = telehub };
            typeof(StorageManager).GetField("m_estateDataStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_world.Scene.StorageManager, store);
            return store;
        }

        [Test]
        public void ActionTwoSendsTheAvatarToTheTelehubAndToASpawnPointWhenThereIsOne()
        {
            m_world.Settings(s => s.DeathAction = 2);
            Telehub hub = new Telehub { TelehubLoc = new Vector3(60f, 70f, 25f) };
            WithTelehub(hub);
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Hit(avatar, 100f);
            Assert.That(m_sentToPlaces.Select(p => p.Where), Is.EqualTo(new[] { new Vector3(60f, 70f, 25f) }), "no spawn point: the telehub's own place");

            hub.SpawnPos.Add(new Vector3(3f, 0f, 1f));   // spawn points are offsets from the telehub
            m_world.Advance(DamageRules.DeathActionGraceMilliseconds + 1);   // the first death's action is over
            m_world.Hit(avatar, 100f);
            Assert.That(m_sentToPlaces.Last().Where, Is.EqualTo(new Vector3(63f, 70f, 26f)));
            Assert.That(m_sentHome, Is.Empty);
        }

        [Test]
        public void ActionTwoSendsTheAvatarToASpawnPointOfARotatedTelehubWhereTheSpawnPointIs()
        {
            m_world.Settings(s => s.DeathAction = 2);
            Quaternion quarterTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(System.Math.PI / 2));
            Telehub hub = new Telehub { TelehubLoc = new Vector3(60f, 70f, 25f), TelehubRot = quarterTurn };
            hub.SpawnPos.Add(new Vector3(3f, 0f, 1f));   // stored as an offset in the world frame, so the telehub's rotation does not move it
            WithTelehub(hub);
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Hit(avatar, 100f);

            Assert.That(Vector3.Distance(m_sentToPlaces.Single().Where, new Vector3(63f, 70f, 26f)), Is.LessThan(1e-4f));
        }

        [Test]
        public void ActionTwoWithNoTelehubFallsBackToHome()
        {
            m_world.Settings(s => s.DeathAction = 2);
            WithTelehub(null);
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Hit(avatar, 100f);

            Assert.That(m_sentToPlaces, Is.Empty);
            Assert.That(m_sentHome, Is.EqualTo(new[] { avatar.Presence }));
        }

        [Test]
        public void ActionThreeDoesNothingAndTheAvatarStaysWhereItWas()
        {
            m_world.Settings(s => s.DeathAction = 3);
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            WearWithHandler(avatar, ScriptEvents.on_death);
            Vector3 where = avatar.Presence.AbsolutePosition;

            m_world.Hit(avatar, 100f);

            Assert.That(m_sentHome, Is.Empty);
            Assert.That(m_sentToPlaces, Is.Empty);
            Assert.That(avatar.Viewer.Alerts, Is.Empty);
            Assert.That(avatar.Presence.AbsolutePosition, Is.EqualTo(where));
            Assert.That(OnDeathPostedTo().Count(), Is.EqualTo(1), "the scripts still hear of it: a scripted respawn");
            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
        }

        [Test]
        public void ABotUnderActionZeroIsRemovedFromTheRegionAsASendHomeDidBefore()
        {
            m_world.Module.SendHomeSeam = null;   // the scene's own teleport home
            IBotManager manager = Substitute.For<IBotManager>();
            m_world.Scene.RegisterModuleInterface<IBotManager>(manager);
            PrivacyWorld.Avatar bot = m_world.Avatar();
            bot.Presence.IsBot = true;

            m_world.Hit(bot, 100f);

            manager.Received(1).RemoveBot(bot.Id, UUID.Zero);
        }

        // ---- A9

        [Test]
        public void AnAvatarThatIsInvulnerableAfterADeathAndSitsDownIsNoLongerInvulnerable()
        {
            (ScenePresence presence, MockClientAPI client) = m_world.BodyAvatar();
            presence.StartInvulnerability(60_000);
            Assert.That(presence.IsInvulnerable, Is.True);

            m_world.Sit(presence, client, m_world.Seat());

            Assert.That(presence.IsInvulnerable, Is.False, "sitting ends the invulnerability after a death");
            Assert.That(presence.InvulnerableMillisecondsLeft, Is.EqualTo(0));
        }

        [Test]
        public void StandingUpOrWalkingEndsNothingButSittingDoes()
        {
            (ScenePresence presence, MockClientAPI client) = m_world.BodyAvatar();
            presence.StartInvulnerability(60_000);
            presence.StandUp(false, true);
            Assert.That(presence.IsInvulnerable, Is.True, "a stand-up of an avatar that was not seated changes nothing");
        }

        // ---- one death for a life (review of the damage build, finding L6)

        [Test]
        public void TwoLethalHitsAFrameApartGiveOneDeathAndOneTeleportHome()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            WearWithHandler(avatar, ScriptEvents.on_death);

            m_world.Hit(avatar, 100f);
            m_world.Advance(16);
            m_world.Hit(avatar, 100f);   // restore_health is on and invulnerability_time is 0: the avatar is at 100 again and the teleport has not begun
            m_world.Advance(16);
            m_world.Hit(avatar, 100f);

            Assert.That(OnDeathPostedTo().Count(), Is.EqualTo(1), "one death");
            Assert.That(m_sentHome, Has.Count.EqualTo(1), "one teleport home");
            Assert.That(avatar.Viewer.Alerts, Is.EqualTo(new[] { DeathAlert }), "one alert");
            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "and the hits took nothing from the avatar that was on its way");
        }

        [Test]
        public void AnAvatarThatIsStillThereAfterTheGraceCanDieAgain()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            WearWithHandler(avatar, ScriptEvents.on_death);
            m_world.Hit(avatar, 100f);

            m_world.Advance(DamageRules.DeathActionGraceMilliseconds + 1);
            m_world.Hit(avatar, 100f);

            Assert.That(OnDeathPostedTo().Count(), Is.EqualTo(2), "the teleport failed, the avatar is where it was: it is an ordinary life again");
            Assert.That(m_sentHome, Has.Count.EqualTo(2));
        }

        [Test]
        public void ActionThreeHasNoGraceForAScriptedRespawnIsTheScriptsToDo()
        {
            m_world.Settings(s => s.DeathAction = 3);
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            WearWithHandler(avatar, ScriptEvents.on_death);

            m_world.Hit(avatar, 100f);
            m_world.Advance(16);
            m_world.Hit(avatar, 100f);

            Assert.That(OnDeathPostedTo().Count(), Is.EqualTo(2), "nothing is sent anywhere: each time health reaches 0 is a death");
        }

        [Test]
        public void AnAvatarWhoseHealthStaysAtZeroDiesOnceUntilItHasBeenAboveZero()
        {
            m_world.Settings(s => { s.RestoreHealth = false; s.DeathAction = 3; });
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            WearWithHandler(avatar, ScriptEvents.on_death);

            m_world.Hit(avatar, 100f);
            m_world.Hit(avatar, 100f);
            m_world.Hit(avatar, 5f);
            Assert.That(OnDeathPostedTo().Count(), Is.EqualTo(1), "at 0 it has died: more damage is not another death");

            avatar.Presence.Health = 10f;   // a heal, a script's respawn
            m_world.Hit(avatar, 100f);
            Assert.That(OnDeathPostedTo().Count(), Is.EqualTo(2), "a new life");
        }

        // ---- the alerts of the old module are gone

        [Test]
        public void NoFraggedKilledBySuicideOrImpaledAlertIsSentToAnyone()
        {
            PrivacyWorld.Avatar victim = m_world.Avatar();
            PrivacyWorld.Avatar killer = m_world.Avatar(60f, 60f);
            SceneObjectGroup bullet = m_world.World.Wear(killer);
            m_world.Module.Post(new DamageEvent { Target = victim.Id, Amount = 100f, OriginalAmount = 100f, Source = DamageSource.Collision, SourcePart = bullet.RootPart.UUID, SourceOwner = killer.Id });
            m_world.Tick();
            m_world.Advance(DamageRules.DeathActionGraceMilliseconds + 1);   // an avatar that has died takes nothing until its death action is done, or this long
            m_world.Hit(victim, 100f, DamageSource.Impact);   // no one's: the old "You committed suicide!" / "You impaled yourself"
            m_world.Advance(DamageRules.DeathActionGraceMilliseconds + 1);
            m_world.Hit(victim, 100f, owner: victim.Id);

            Assert.That(killer.Viewer.Alerts, Is.Empty, "nobody is told 'You fragged ...'");
            Assert.That(victim.Viewer.Alerts, Is.EqualTo(new[] { DeathAlert, DeathAlert, DeathAlert }), "one line for each death and no other");
            foreach (string alert in victim.Viewer.Alerts.Concat(killer.Viewer.Alerts))
                Assert.That(alert, Does.Not.Contain("fragged").And.Not.Contain("killed by").And.Not.Contain("suicide").And.Not.Contain("impaled"));
        }

        [Test]
        public void TheOldCombatModuleAndItsEventAreGone()
        {
            Assembly region = typeof(Scene).Assembly;

            Assert.That(region.GetType("Halcyon.Region.CoreModules.Avatar.Combat.CombatModule.CombatModule"), Is.Null);
            Assert.That(typeof(EventManager).GetEvent("OnAvatarKilled"), Is.Null);
            Assert.That(typeof(ScenePresence).GetProperty("Invulnerable", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), Is.Null, "the cached flag goes: one function answers for a position");
        }
    }
}
