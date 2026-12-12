using System.Linq;
using System.Reflection;
using Halcyon.Phlox.Types;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Scripting.Shared;
using Halcyon.Scripting.Shared.Api;
using Halcyon.Scripting.Shared.Api.Plugins;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llDamage</c>: every gate of a call, the throttle and its exemptions, and who a script's damage reaches (handoff brief 123 item B6 stage 3, ADR scripting/0010 point 8 and Amendments A1, A2 and A4). A call
    /// is posted to the region's damage module; the test runs one frame of the module and reads the avatar's health.
    /// </summary>
    [TestFixture]
    public class LslDamageGatesTests : ScriptPrivacyFixture
    {
        private DamageModule m_module;
        private long m_now = 5_000_000;
        private PrivacyWorld.Avatar m_target;
        private SceneObjectPart m_caller;

        [SetUp]
        public void SetUpDamage()
        {
            World.Permissions.OnBypassPermissions += () => false;   // the test scene bypasses every permission; a ban counts
            World.DamageClock = () => m_now;
            World.RegionInfo.RegionSettings.AllowDamage = true;
            World.ChangeCombatSettings(s => s.EntireRegionDamage = true);
            m_module = new DamageModule();
            m_module.Initialize(World, new Halcyon.Configuration.ConfigSource());

            m_target = Resident(Outside2, "Tara", "Target");
            m_caller = Object(Outside, Owner, "Gun");
        }

        [TearDown]
        public void TearDownDamage()
        {
            m_module.Close();
        }

        private LSLSystemAPI ApiOf(SceneObjectPart host)
        {
            return ApiFor(host);
        }

        /// <summary>One call of llDamage by the object's script, and one frame of the module.</summary>
        private void Damage(SceneObjectPart from, UUID key, float amount = 1f, int type = 5, bool frame = true)
        {
            ApiOf(from).llDamage(key.ToString(), amount, type);
            if (frame)
                m_module.Tick();
        }

        private void Many(SceneObjectPart from, UUID key, int calls, float amount = 1f)
        {
            LSLSystemAPI api = ApiOf(from);
            for (int i = 0; i < calls; i++)
                api.llDamage(key.ToString(), amount, 5);
            m_module.Tick();
        }

        private float Health(PrivacyWorld.Avatar avatar) { return avatar.Presence.Health; }

        private void ParcelDamage(float x, float y, bool on)
        {
            var parcel = World.LandChannel.GetLandObject(x, y);
            if (on)
                parcel.landData.Flags |= (uint)ParcelFlags.AllowDamage;
            else
                parcel.landData.Flags &= ~(uint)ParcelFlags.AllowDamage;
        }

        /// <summary>A strip of its own for the open point <see cref="Outside"/> (x 64 to 128), so that the damage switch of a test can differ from that of <see cref="Outside2"/>.</summary>
        private void SplitOutside()
        {
            World.ChangeCombatSettings(s => s.EntireRegionDamage = false);
            Land.MakeParcel(64, 0, 128, 256, seeAvs: true);
        }

        // ---- the call

        [Test]
        public void ACallDamagesAnAvatarOnTheNextFrameAndNotBefore()
        {
            Damage(m_caller, m_target.Id, 30f, frame: false);
            Assert.That(Health(m_target), Is.EqualTo(100f), "nothing changes on the script's thread");

            m_module.Tick();

            Assert.That(Health(m_target), Is.EqualTo(70f));
        }

        [Test]
        public void AKeyOfNobodyAndAnEmptyAndANullKeyDoNothingAndSayNothing()
        {
            ApiOf(m_caller).llDamage(UUID.Random().ToString(), 5f, 5);
            ApiOf(m_caller).llDamage("not a key", 5f, 5);
            ApiOf(m_caller).llDamage(UUID.Zero.ToString(), 5f, 5);
            m_module.Tick();

            Assert.That(Health(m_target), Is.EqualTo(100f));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void AnAvatarThatIsHiddenFromTheScriptIsAnsweredAsAKeyOfNobodyEvenWhenCalledOften()
        {
            PrivacyWorld.Avatar hidden = Resident(Inside, "Hida", "Hidden");

            Many(m_caller, hidden.Id, 40);

            Assert.That(Health(hidden), Is.EqualTo(100f), "a closed parcel's avatar is not there for an object outside it");
            Assert.That(Say.Debug, Is.Empty, "and not even the throttle tells that something is there");
        }

        [Test]
        public void AScriptOnTheClosedParcelDamagesAnAvatarOnIt()
        {
            PrivacyWorld.Avatar inside = Resident(Inside, "Ina", "Inside");
            SceneObjectPart gun = Object(new Vector3(40f, 100f, 30f), Owner, "Inner gun");

            Damage(gun, inside.Id, 10f);

            Assert.That(Health(inside), Is.EqualTo(90f));
        }

        [Test]
        public void AnObjectOfAnotherRegionOfTheProcessIsNotInTheSameRegion()
        {
            using (PrivacyWorld neighbour = new PrivacyWorld(1001, 1000))
            {
                PrivacyWorld.Avatar there = neighbour.AddAvatar(new Vector3(100f, 100f, 30f), "Nina Neighbour");

                ApiOf(m_caller).llDamage(there.Id.ToString(), 10f, 5);
                m_module.Tick();

                Assert.That(Health(there), Is.EqualTo(100f));
                Assert.That(neighbour.Scene.Damage, Is.Null, "the neighbour has no damage module here: nothing could have been posted to it");
            }
        }

        [Test]
        public void ACallHasNoEffectOnAChildAgent()
        {
            PrivacyWorld.Avatar child = Land.AddChildAgent("Cora Child");

            Many(m_caller, child.Id, 3, 10f);

            Assert.That(child.Presence.Health, Is.EqualTo(100f));
        }

        // ---- the damage switch at the caller and at the target

        [Test]
        public void AScriptOnLandWithoutDamageDoesNothingAndAnAvatarOnSuchLandTakesNothing()
        {
            SplitOutside();
            ParcelDamage(100f, 100f, false);
            ParcelDamage(150f, 60f, true);
            SceneObjectPart quiet = Object(new Vector3(100f, 100f, 30f), Owner, "Quiet gun");
            SceneObjectPart loud = Object(new Vector3(150f, 100f, 30f), Owner, "Loud gun");

            Damage(quiet, m_target.Id, 10f);
            Assert.That(Health(m_target), Is.EqualTo(100f), "the script's prim is where damage is off: it does none, though the avatar's land has it on");

            PrivacyWorld.Avatar safe = Resident(new Vector3(100f, 60f, 30f), "Sam", "Safe");
            Damage(loud, safe.Id, 10f);
            Assert.That(Health(safe), Is.EqualTo(100f), "the avatar stands where damage is off");

            Damage(loud, m_target.Id, 10f);
            Assert.That(Health(m_target), Is.EqualTo(90f), "damage on at both: it lands");
        }

        [Test]
        public void AnAttachmentsZoneIsItsWearersPosition()
        {
            SplitOutside();
            ParcelDamage(150f, 60f, true);   // the target's land has damage on
            ParcelDamage(100f, 100f, false);
            PrivacyWorld.Avatar wearer = Resident(new Vector3(100f, 100f, 30f), "Wanda", "Wearer");
            SceneObjectPart hat = Land.Wear(wearer).RootPart;

            Damage(hat, m_target.Id, 10f);
            Assert.That(Health(m_target), Is.EqualTo(100f), "the wearer is on land without damage");

            Land.MoveTo(wearer, new Vector3(150f, 60f, 30f));
            Damage(hat, m_target.Id, 10f);
            Assert.That(Health(m_target), Is.EqualTo(90f), "the wearer is where damage is on");
        }

        // ---- bans (Amendment A4)

        [Test]
        public void ABanStopsADamageBothWays()
        {
            var parcel = World.LandChannel.GetLandObject(Outside2.X, Outside2.Y);
            parcel.landData.SetAccessEntry(m_target.Id, AccessList.Ban, default);
            Damage(m_caller, m_target.Id, 10f);
            Assert.That(Health(m_target), Is.EqualTo(100f), "the target is banned from the parcel it stands on");

            parcel.landData.SetAccessEntry(m_target.Id, AccessList.Ban, default);
            PrivacyWorld.Avatar other = Resident(new Vector3(140f, 70f, 30f), "Otto", "Other");
            parcel.landData.SetAccessEntry(Owner, AccessList.Ban, default);
            Damage(m_caller, other.Id, 10f);
            Assert.That(Health(other), Is.EqualTo(100f), "the owner of the script's object is banned from the target's parcel");
        }

        // ---- the throttle

        [Test]
        public void TwentyCallsAtOnceGoThroughAndTheNextOnesAreDroppedWithOneLineOnTheDebugChannel()
        {
            Many(m_caller, m_target.Id, 30);

            Assert.That(Health(m_target), Is.EqualTo(80f), "the burst of 20");
            Assert.That(Say.Debug, Has.Count.EqualTo(1), "a line once a second at most");
            Assert.That(Say.Debug[0], Does.Contain("llDamage"));
        }

        [Test]
        public void TenMoreAreLetThroughForEachSecondThatPassesAndTheLineComesAgainAfterASecond()
        {
            Many(m_caller, m_target.Id, 25);
            Assert.That(Health(m_target), Is.EqualTo(80f));

            m_now += 1000;
            Many(m_caller, m_target.Id, 25);

            Assert.That(Health(m_target), Is.EqualTo(70f).Within(0.5f), "ten more in the second (and the second's regeneration)");
            Assert.That(Say.Debug, Has.Count.EqualTo(2), "one line for each second of overload");
        }

        [Test]
        public void TheThrottleCountsEachObjectAndEachRecipientApart()
        {
            PrivacyWorld.Avatar second = Resident(new Vector3(140f, 70f, 30f), "Sven", "Second");
            SceneObjectPart secondGun = Object(new Vector3(110f, 90f, 30f), Owner, "Second gun");

            Many(m_caller, m_target.Id, 30);
            Many(m_caller, second.Id, 20);
            Many(secondGun, m_target.Id, 20);

            Assert.That(Health(second), Is.EqualTo(80f), "another recipient has its own twenty");
            Assert.That(Health(m_target), Is.EqualTo(60f), "another object has its own twenty on the same recipient");
        }

        [Test]
        public void TheWearerTheSitterOnTheObjectNegativeDamageAndTheParcelOwnersObjectAreNotThrottled()
        {
            // the wearer
            PrivacyWorld.Avatar wearer = Resident(new Vector3(100f, 100f, 30f), "Wanda", "Wearer");
            SceneObjectPart hat = Land.Wear(wearer).RootPart;
            Many(hat, wearer.Id, 30);
            Assert.That(Health(wearer), Is.EqualTo(70f), "an object worn hurts its wearer without limit");

            // a sitter on the caller's object
            PrivacyWorld.Avatar rider = Resident(new Vector3(110f, 100f, 30f), "Rita", "Rider");
            SitOn(rider.Presence, m_caller);
            Many(m_caller, rider.Id, 30);
            Assert.That(Health(rider), Is.EqualTo(70f), "an object hurts what sits on it without limit");

            // a heal
            Many(m_caller, m_target.Id, 30, -1f);
            Assert.That(Health(m_target), Is.EqualTo(100f));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void AnObjectOfTheParcelsOwnerAndOneSetToTheParcelsGroupAreNotThrottled()
        {
            var parcel = World.LandChannel.GetLandObject(Outside2.X, Outside2.Y);
            UUID landlord = UUID.Random();
            UUID group = UUID.Random();
            parcel.landData.OwnerID = landlord;
            parcel.landData.GroupID = group;

            SceneObjectPart landlords = Object(Outside, landlord, "Landlord's gun");
            Many(landlords, m_target.Id, 30);
            Assert.That(Health(m_target), Is.EqualTo(70f), "the parcel owner's object");

            SceneObjectPart groups = Object(new Vector3(110f, 90f, 30f), Owner, "Group gun");
            groups.GroupID = group;
            Many(groups, m_target.Id, 30);
            Assert.That(Health(m_target), Is.EqualTo(40f), "an object set to the parcel's group");
            Assert.That(Say.Debug, Is.Empty);
        }

        // ---- seats (Amendments A1 and A2)

        [Test]
        public void ADamageAtASeatedAvatarReachesTheAvatar()
        {
            PrivacyWorld.Avatar rider = Resident(new Vector3(110f, 100f, 30f), "Rita", "Rider");
            SceneObjectPart seat = Object(new Vector3(110f, 100f, 30f), Owner, "Seat");
            SitOn(rider.Presence, seat);

            Damage(m_caller, rider.Id, 15f);

            Assert.That(Health(rider), Is.EqualTo(85f));
        }

        [Test]
        public void ADamageFromTheRidersOwnSeatReachesTheRider()
        {
            PrivacyWorld.Avatar rider = Resident(new Vector3(110f, 100f, 30f), "Rita", "Rider");
            SceneObjectPart seat = Object(new Vector3(110f, 100f, 30f), Owner, "Seat");
            SitOn(rider.Presence, seat);

            Damage(seat, rider.Id, 15f);

            Assert.That(Health(rider), Is.EqualTo(85f));
        }

        [Test]
        public void ASeatThatGivesNoDamageProtectsItsRider()
        {
            PrivacyWorld.Avatar rider = Resident(new Vector3(110f, 100f, 30f), "Rita", "Rider");
            SceneObjectPart seat = Object(new Vector3(110f, 100f, 30f), Owner, "Seat");
            seat.SetSitFlags(seat.SitFlags | 0x20);   // SIT_FLAG_NO_DAMAGE
            SitOn(rider.Presence, seat);

            Damage(m_caller, rider.Id, 15f);

            Assert.That(Health(rider), Is.EqualTo(100f));
        }

        // ---- an object as the target

        [Test]
        public void AnObjectWithoutAHandlerIsNotDamagedAndOneWithAHandlerGetsTheEvent()
        {
            SceneObjectPart plain = Object(new Vector3(120f, 100f, 30f), Owner, "Plain");
            SceneObjectPart shield = Object(new Vector3(125f, 100f, 30f), Owner, "Shield");
            shield.SetScriptEvents(UUID.Random(), (long)ScriptEvents.on_damage);
            Halcyon.Region.Tests.Damage.RecordingDamageScripts scripts = new Halcyon.Region.Tests.Damage.RecordingDamageScripts();
            World.RegisterModuleInterface<Halcyon.Region.Framework.Interfaces.IScriptModule>(scripts);

            Damage(m_caller, plain.UUID, 10f);
            Damage(m_caller, shield.UUID, 10f);
            m_now += Halcyon.Region.CoreModules.Avatar.Combat.DamageRules.SettleMilliseconds + 1;
            m_module.Tick();

            Assert.That(scripts.Posts.Where(p => p.LocalId == plain.LocalId), Is.Empty);
            Assert.That(scripts.Posts.Where(p => p.LocalId == shield.LocalId).Select(p => p.Post.EventName), Does.Contain("on_damage"));
        }

        [Test]
        public void ADamageAimedAtAnAttachmentsKeyDeliversNothingAndLooksLikeAKeyOfNobody()
        {
            PrivacyWorld.Avatar wearer = Resident(Outside, "Wanda", "Wearer");
            SceneObjectGroup armour = Land.Wear(wearer);
            armour.RootPart.SetScriptEvents(UUID.Random(), (long)(ScriptEvents.on_damage | ScriptEvents.final_damage));
            Halcyon.Region.Tests.Damage.RecordingDamageScripts scripts = new Halcyon.Region.Tests.Damage.RecordingDamageScripts();
            World.RegisterModuleInterface<Halcyon.Region.Framework.Interfaces.IScriptModule>(scripts);

            Damage(m_caller, armour.RootPart.UUID, 10f);
            m_now += Halcyon.Region.CoreModules.Avatar.Combat.DamageRules.SettleMilliseconds + 1;
            m_module.Tick();

            Assert.That(Health(wearer), Is.EqualTo(100f), "an attachment is not a damage target, and a hit on armour plating does not reach the wearer either");
            Assert.That(scripts.Posts, Is.Empty, "its on_damage was not asked: the call is as a key that is nobody's");
            Assert.That(Say.Debug, Is.Empty);
        }

        // ---- DAMAGEABLE

        private UUID[] Sensed(string call, SceneObjectPart host)
        {
            Engine.PostedScriptEvents.Clear();
            Run(host, "default { state_entry() { " + call + " } }");
            return SensorEvents().SelectMany(e => e.Keys).ToArray();
        }

        [Test]
        public void ADetectedAvatarWhereDamageIsOnIsDamageableAndWhereItIsOffIsNot()
        {
            SplitOutside();
            ParcelDamage(Outside2.X, Outside2.Y, true);
            ParcelDamage(Outside.X, Outside.Y, false);
            PrivacyWorld.Avatar safe = Resident(new Vector3(Outside.X, 60f, 30f), "Sam", "Safe");

            DetectParams hurtable = new DetectParams { Key = m_target.Id };
            hurtable.Populate(World);
            DetectParams unhurtable = new DetectParams { Key = safe.Id };
            unhurtable.Populate(World);

            Assert.That(hurtable.Type & 0x20, Is.EqualTo(0x20));
            Assert.That(unhurtable.Type & 0x20, Is.EqualTo(0));
            Assert.That(hurtable.Type & 0x01, Is.EqualTo(0x01), "still an agent");
        }

        [Test]
        public void ADetectedObjectIsDamageableOnlyWithAHandlerWhereDamageIsOn()
        {
            SceneObjectPart plain = Object(new Vector3(120f, 100f, 30f), Owner, "Plain");
            SceneObjectPart shield = Object(new Vector3(125f, 100f, 30f), Owner, "Shield");
            shield.SetScriptEvents(UUID.Random(), (long)ScriptEvents.final_damage);

            DetectParams plainParams = new DetectParams { Key = plain.UUID };
            plainParams.Populate(World);
            DetectParams shieldParams = new DetectParams { Key = shield.UUID };
            shieldParams.Populate(World);

            Assert.That(plainParams.Type & 0x20, Is.EqualTo(0));
            Assert.That(shieldParams.Type & 0x20, Is.EqualTo(0x20));

            World.RegionInfo.RegionSettings.AllowDamage = false;
            shieldParams.Populate(World);
            Assert.That(shieldParams.Type & 0x20, Is.EqualTo(0), "damage is off in the region");
        }

        [Test]
        public void ASensorWithTheDamageableBitNarrowsTheAgentsToThoseThatCanBeHurtAndTheBitAloneFindsNothing()
        {
            SplitOutside();
            ParcelDamage(Outside2.X, Outside2.Y, true);
            ParcelDamage(Outside.X, Outside.Y, false);
            PrivacyWorld.Avatar safe = Resident(new Vector3(Outside.X + 2f, 60f, 30f), "Sam", "Safe");
            SceneObjectPart sensor = Object(new Vector3(Outside.X, 128f, 30f), Owner, "Sensor");

            Assert.That(Sensed("llSensor(\"\", NULL_KEY, AGENT, 96.0, PI);", sensor), Is.EquivalentTo(new[] { m_target.Id, safe.Id }), "the setup: both are agents");
            Assert.That(Sensed("llSensor(\"\", NULL_KEY, AGENT | DAMAGEABLE, 96.0, PI);", sensor), Is.EqualTo(new[] { m_target.Id }), "narrowed");
            Assert.That(Sensed("llSensor(\"\", NULL_KEY, DAMAGEABLE, 96.0, PI);", sensor), Is.Empty, "alone it finds nothing");
        }
    }
}
