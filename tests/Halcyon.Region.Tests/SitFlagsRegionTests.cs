using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What the region does for each sit flag (ADR scripting/0008 point 5): <c>SIT_FLAG_ALLOW_UNSIT</c> holds only an avatar that <c>llSitOnLink</c> seated, against its own viewer's request to leave;
    /// <c>SIT_FLAG_SCRIPTED_ONLY</c> keeps a viewer's sit and a bot's sit off a target; the other two flags are kept and read and do nothing yet. The scripted sit itself is <see cref="ScenePresence.SitByScript"/>.
    /// </summary>
    [TestFixture]
    public class SitFlagsRegionTests
    {
        private const int AllowUnsit = 0x2, ScriptedOnly = 0x4, NoCollide = 0x10, NoDamage = 0x20;
        private const string OnlyAScript = "Only a script can seat you on this object.";
        private const string SeatHolds = "This seat holds you until its object lets you go. You can still teleport.";

        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_presence;
        private int m_nextLocalId = 7000;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19170, 1000, 1000);
            m_client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            m_presence = NewAvatar(m_client);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private ScenePresence NewAvatar(MockClientAPI client)
        {
            ScenePresence presence = ControlsTestKit.Present(m_scene, client, child: false);
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            presence.AbsolutePosition = new Vector3(100f, 128f, 30f);
            presence.AddToPhysicalScene(false);
            return presence;
        }

        private SceneObjectPart Seat(string name, Vector3 at, bool target = true, int flags = AllowUnsit)
        {
            SceneObjectPart part = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), at, Quaternion.Identity, Vector3.Zero, false) { Name = name, LocalId = (uint)m_nextLocalId++ };
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_scene.AddNewSceneObject(group, false);
            if (target)
                part.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
            part.SetSitFlags(flags);
            return part;
        }

        /// <summary>A linkset: the root has the first sit target and the child the second; the flags are the first and the second prim's.</summary>
        private (SceneObjectPart root, SceneObjectPart child) TwoSeats(int rootFlags, int childFlags)
        {
            SceneObjectPart root = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, 25f), Quaternion.Identity, Vector3.Zero, false) { Name = "root", LocalId = (uint)m_nextLocalId++ };
            SceneObjectGroup group = new SceneObjectGroup(root);
            SceneObjectPart child = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, 25f), Quaternion.Identity, new Vector3(1f, 0f, 0f), false) { Name = "child", LocalId = (uint)m_nextLocalId++ };
            group.AddPart(child);
            m_scene.AddNewSceneObject(group, false);   // both prims are in the region's lookups
            root.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
            root.SetSitFlags(rootFlags);
            child.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
            child.SetSitFlags(childFlags);
            return (root, child);
        }

        private void ManualSit(ScenePresence presence, MockClientAPI client, SceneObjectPart part)
        {
            presence.HandleAgentRequestSit(client, client.AgentId, part.UUID, Vector3.Zero);
        }

        private void StandKey(ScenePresence presence = null, MockClientAPI client = null)
        {
            (presence ?? m_presence).HandleAgentUpdate(client ?? m_client, new AgentUpdateArgs
            {
                AgentID = (client ?? m_client).AgentId, BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity,
                ControlFlags = (uint)AgentManager.ControlFlags.AGENT_CONTROL_STAND_UP, Far = 64f, CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ,
            });
        }

        private static bool SeatedOn(ScenePresence presence, SceneObjectPart part)
        {
            return presence.GetSitTargetPart() == part && presence.GetPosInfo().Parent == part;
        }

        private static bool NotSeated(ScenePresence presence)
        {
            return presence.GetPosInfo().Parent == null;
        }

        // ---- SIT_FLAG_SCRIPTED_ONLY

        [Test]
        public void AManualSitOnAScriptedOnlyTargetIsRefusedWithTheAlertAndNothingHappensToTheAvatar()
        {
            SceneObjectPart seat = Seat("poseball", new Vector3(100f, 128f, 25f), flags: AllowUnsit | ScriptedOnly);

            ManualSit(m_presence, m_client, seat);

            Assert.That(NotSeated(m_presence), Is.True);
            Assert.That(m_client.Alerts, Is.EqualTo(new[] { OnlyAScript }));
            Assert.That(m_presence.PhysicsActor, Is.Not.Null, "the avatar was not touched: its body stays");
        }

        [Test]
        public void ARefusedManualSitLeavesAnAvatarSeatedElsewhereWhereItIs()
        {
            SceneObjectPart chair = Seat("chair", new Vector3(100f, 128f, 25f));
            SceneObjectPart poseball = Seat("poseball", new Vector3(110f, 128f, 25f), flags: ScriptedOnly | AllowUnsit);
            ManualSit(m_presence, m_client, chair);
            Assert.That(SeatedOn(m_presence, chair), Is.True, "the setup");

            ManualSit(m_presence, m_client, poseball);

            Assert.That(SeatedOn(m_presence, chair), Is.True, "still on the chair");
            Assert.That(m_client.Alerts, Is.EqualTo(new[] { OnlyAScript }));
        }

        [Test]
        public void AManualSitChoosesAmongTheTargetsWithoutTheFlagInTheUsualOrder()
        {
            var (root, child) = TwoSeats(AllowUnsit | ScriptedOnly, AllowUnsit);

            ManualSit(m_presence, m_client, root);

            Assert.That(SeatedOn(m_presence, child), Is.True, "the click was on the flagged root: the free target without the flag is used");
            Assert.That(m_client.Alerts, Is.Empty);
        }

        [Test]
        public void WhenTheOnlyFreeTargetsAreFlaggedAndOneUnflaggedIsTakenTheSitIsRefused()
        {
            var (root, child) = TwoSeats(AllowUnsit | ScriptedOnly, AllowUnsit);
            MockClientAPI otherClient = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            ScenePresence other = NewAvatar(otherClient);
            ManualSit(other, otherClient, child);
            Assert.That(SeatedOn(other, child), Is.True, "the setup");

            ManualSit(m_presence, m_client, root);

            Assert.That(NotSeated(m_presence), Is.True);
            Assert.That(m_client.Alerts, Is.EqualTo(new[] { OnlyAScript }), "a flagged target counts whether it is free or taken");
        }

        [Test]
        public void AnObjectWithTheFlagButNoSitTargetSitsAsToday()
        {
            SceneObjectPart seat = Seat("bench", new Vector3(100f, 128f, 25f), target: false, flags: AllowUnsit | ScriptedOnly);

            ManualSit(m_presence, m_client, seat);

            Assert.That(SeatedOn(m_presence, seat), Is.True, "sit flags only apply where a sit target is present");
            Assert.That(m_client.Alerts, Is.Empty);
        }

        [Test]
        public void AFlaggedTargetWithTheFlagClearedSitsAgain()
        {
            SceneObjectPart seat = Seat("poseball", new Vector3(100f, 128f, 25f), flags: AllowUnsit | ScriptedOnly);
            ManualSit(m_presence, m_client, seat);
            seat.SetSitFlags(AllowUnsit);

            ManualSit(m_presence, m_client, seat);

            Assert.That(SeatedOn(m_presence, seat), Is.True);
        }

        [Test]
        public void ABotsSitIsRefusedLikeAViewersSit()
        {
            SceneObjectPart seat = Seat("poseball", new Vector3(100f, 128f, 25f), flags: AllowUnsit | ScriptedOnly);
            MockClientAPI botClient = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            ScenePresence bot = NewAvatar(botClient);
            bot.IsBot = true;

            // the bot's sit goes through the viewer's request (BotClient.SitOnObject)
            bot.HandleAgentRequestSit(botClient, botClient.AgentId, seat.UUID, Vector3.Zero);

            Assert.That(NotSeated(bot), Is.True);
        }

        // ---- SIT_FLAG_NO_COLLIDE and SIT_FLAG_NO_DAMAGE: kept and read, no effect yet

        [Test]
        public void TheNoCollideAndNoDamageFlagsAreKeptAndChangeNothingAboutASit()
        {
            SceneObjectPart seat = Seat("seat", new Vector3(100f, 128f, 25f), flags: AllowUnsit | NoCollide | NoDamage);

            ManualSit(m_presence, m_client, seat);

            Assert.That(SeatedOn(m_presence, seat), Is.True);
            Assert.That(m_client.Alerts, Is.Empty);
            Assert.That(seat.SitFlags, Is.EqualTo(AllowUnsit | NoCollide | NoDamage));
            m_presence.StandUp(false, true);
            Assert.That(NotSeated(m_presence), Is.True, "no hold");
        }

        // ---- scripted sitting: the entry point

        [Test]
        public void AScriptedSitSeatsTheAvatarAsAViewersSitDoesAndMarksIt()
        {
            SceneObjectPart seat = Seat("poseball", new Vector3(100f, 128f, 25f), flags: AllowUnsit | ScriptedOnly);

            SceneObjectPart sat = m_presence.SitByScript(seat);

            Assert.That(sat, Is.SameAs(seat), "llSitOnLink may use a scripted-only target");
            Assert.That(SeatedOn(m_presence, seat), Is.True);
            Assert.That(m_presence.SeatedByScript, Is.True);
            Assert.That(m_presence.PhysicsActor, Is.Null, "a seated avatar has no body, as for a viewer's sit");
            Assert.That(seat.ParentGroup.IsSeatedAnywhere(m_presence.UUID), Is.True);
        }

        [Test]
        public void AManualSitIsNeverMarked()
        {
            SceneObjectPart seat = Seat("chair", new Vector3(100f, 128f, 25f));

            ManualSit(m_presence, m_client, seat);

            Assert.That(m_presence.SeatedByScript, Is.False);
        }

        [Test]
        public void AScriptedSitTriesTheNamedTargetThenTheOthersInLinkOrder()
        {
            var (root, child) = TwoSeats(AllowUnsit, AllowUnsit);
            MockClientAPI otherClient = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            ScenePresence other = NewAvatar(otherClient);

            Assert.That(other.SitByScript(child), Is.SameAs(child), "the named target if it is free");
            Assert.That(m_presence.SitByScript(child), Is.SameAs(root), "taken: the next free one in link order");
        }

        [Test]
        public void AScriptedSitWithNoFreeTargetSeatsNobody()
        {
            SceneObjectPart seat = Seat("single", new Vector3(100f, 128f, 25f));
            MockClientAPI otherClient = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            ScenePresence other = NewAvatar(otherClient);
            Assert.That(other.SitByScript(seat), Is.SameAs(seat));

            Assert.That(m_presence.SitByScript(seat), Is.Null);
            Assert.That(NotSeated(m_presence), Is.True);
            Assert.That(m_presence.PhysicsActor, Is.Not.Null);
        }

        [Test]
        public void AScriptedSitOnAPrimWithNoSitTargetSeatsNobody()
        {
            SceneObjectPart plain = Seat("plain", new Vector3(100f, 128f, 25f), target: false);

            Assert.That(m_presence.SitByScript(plain), Is.Null);
        }

        [Test]
        public void ATargetTheAvatarAlreadyOccupiesCountsAsFreeAndTheAvatarStaysAndIsMarked()
        {
            SceneObjectPart seat = Seat("chair", new Vector3(100f, 128f, 25f), flags: 0);   // an avatar that sat by itself on a seat that holds scripted sitters
            ManualSit(m_presence, m_client, seat);
            Assert.That(m_presence.SeatedByScript, Is.False, "the setup");
            int alertsBefore = m_client.Alerts.Count;

            Assert.That(m_presence.SitByScript(seat), Is.SameAs(seat));

            Assert.That(SeatedOn(m_presence, seat), Is.True);
            Assert.That(m_presence.SeatedByScript, Is.True, "marked from now on");
            Assert.That(m_client.Alerts.Count, Is.EqualTo(alertsBefore));
        }

        [Test]
        public void AScriptedSitStandsTheAvatarFromWhereverItIsFirst()
        {
            SceneObjectPart first = Seat("first", new Vector3(100f, 128f, 25f));
            SceneObjectPart second = Seat("second", new Vector3(110f, 128f, 25f));
            ManualSit(m_presence, m_client, first);

            Assert.That(m_presence.SitByScript(second), Is.SameAs(second));

            Assert.That(SeatedOn(m_presence, second), Is.True);
            Assert.That(first.ParentGroup.IsSeatedAnywhere(m_presence.UUID), Is.False, "it left the first seat");
        }

        [Test]
        public void AScriptedSitStandsTheAvatarFromTheGroundToo()
        {
            SceneObjectPart seat = Seat("poseball", new Vector3(100f, 128f, 25f));
            m_presence.HandleAgentUpdate(m_client, new AgentUpdateArgs
            {
                AgentID = m_client.AgentId, BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity, ControlFlags = (uint)AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND,
                Far = 64f, CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ,
            });

            Assert.That(m_presence.SitByScript(seat), Is.SameAs(seat));
            Assert.That(SeatedOn(m_presence, seat), Is.True);
        }

        // ---- SIT_FLAG_ALLOW_UNSIT

        [Test]
        public void AnAvatarSeatedByAScriptOnATargetThatDoesNotAllowStandingCannotStandByItsOwnRequest()
        {
            SceneObjectPart seat = Seat("trap", new Vector3(100f, 128f, 25f), flags: 0);   // allow-unsit off
            m_presence.SitByScript(seat);

            StandKey();

            Assert.That(SeatedOn(m_presence, seat), Is.True, "the stand-up control is a flag the region does not act on");
            Assert.That(m_client.Alerts, Is.EqualTo(new[] { SeatHolds }));
        }

        [Test]
        public void TheAlertIsSentAtMostOncePerSeating()
        {
            SceneObjectPart seat = Seat("trap", new Vector3(100f, 128f, 25f), flags: 0);
            SceneObjectPart other = Seat("other", new Vector3(110f, 128f, 25f));
            m_presence.SitByScript(seat);

            StandKey();
            StandKey();
            ManualSit(m_presence, m_client, other);

            Assert.That(m_client.Alerts, Is.EqualTo(new[] { SeatHolds }), "the stand and the sit request on another object are one seating's one alert");

            // another seating tells again
            Assert.That(m_presence.SitByScript(seat), Is.SameAs(seat));
            StandKey();
            Assert.That(m_client.Alerts, Is.EqualTo(new[] { SeatHolds }), "the same seat again: still the same seating");
            m_presence.StandUp(false, true);
            m_presence.SitByScript(seat);
            StandKey();
            Assert.That(m_client.Alerts, Is.EqualTo(new[] { SeatHolds, SeatHolds }), "a new seating");
        }

        [Test]
        public void ASitRequestOnAnotherObjectIsRefusedForAHeldAvatar()
        {
            SceneObjectPart seat = Seat("trap", new Vector3(100f, 128f, 25f), flags: 0);
            SceneObjectPart other = Seat("other", new Vector3(110f, 128f, 25f));
            m_presence.SitByScript(seat);

            ManualSit(m_presence, m_client, other);

            Assert.That(SeatedOn(m_presence, seat), Is.True);
            Assert.That(m_client.Alerts, Is.EqualTo(new[] { SeatHolds }));
        }

        [Test]
        public void ASitRequestOnAnotherTargetOfTheSameObjectIsRefusedToo()
        {
            var (root, child) = TwoSeats(0, AllowUnsit);
            m_presence.SitByScript(root);

            ManualSit(m_presence, m_client, child);

            Assert.That(SeatedOn(m_presence, root), Is.True);
        }

        [Test]
        public void TheStandAfterReleaseKeysIsRefusedButTheControlsAreStillReleased()
        {
            SceneObjectPart seat = Seat("trap", new Vector3(100f, 128f, 25f), flags: 0);
            m_presence.SitByScript(seat);
            int released = 0;
            m_presence.OnMustReleaseControls += (presence, part, item, silent) => released++;
            UUID itemId = UUID.Random();
            seat.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = itemId, Name = "s", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL }, false, false);
            m_presence.RegisterControlEventsToScript(0x10, 1, 0, seat.LocalId, itemId);

            m_presence.HandleForceReleaseControls(m_client, m_client.AgentId);

            Assert.That(SeatedOn(m_presence, seat), Is.True, "the avatar stays");
            Assert.That(released, Is.GreaterThan(0), "and the controls were still released");
            Assert.That(m_client.Alerts, Is.EqualTo(new[] { SeatHolds }));
        }

        [Test]
        public void TurningTheFlagOnFreesTheAvatarAtOnce()
        {
            SceneObjectPart seat = Seat("trap", new Vector3(100f, 128f, 25f), flags: 0);
            m_presence.SitByScript(seat);
            StandKey();
            Assert.That(SeatedOn(m_presence, seat), Is.True, "the setup");

            seat.SetSitFlags(AllowUnsit);
            StandKey();

            Assert.That(NotSeated(m_presence), Is.True, "the flag is read when the avatar tries");
        }

        [Test]
        public void NothingElseIsHeldBack()
        {
            SceneObjectPart seat = Seat("trap", new Vector3(100f, 128f, 25f), flags: 0);
            SceneObjectPart other = Seat("other", new Vector3(110f, 128f, 25f));

            // llUnSit, a teleport, a sign-off, the object being removed and every other stand the region makes are StandUp
            m_presence.SitByScript(seat);
            m_presence.StandUp(false, true);
            Assert.That(NotSeated(m_presence), Is.True, "StandUp (llUnSit, a teleport, an eject, an object taken)");
            Assert.That(m_presence.SeatedByScript, Is.False, "and the mark ends with the seat");

            // another llSitOnLink moves the avatar
            m_presence.SitByScript(seat);
            Assert.That(m_presence.SitByScript(other), Is.SameAs(other));
            Assert.That(SeatedOn(m_presence, other), Is.True);

            // the object's deletion stands the avatar
            m_presence.SitByScript(seat);
            m_scene.DeleteSceneObject(seat.ParentGroup, false, false, false);
            Assert.That(NotSeated(m_presence), Is.True);
        }

        [Test]
        public void AScriptedSitMayMoveAnAvatarThatAnotherSeatHolds()
        {
            SceneObjectPart trap = Seat("trap", new Vector3(100f, 128f, 25f), flags: 0);
            SceneObjectPart other = Seat("other", new Vector3(110f, 128f, 25f), flags: 0);
            m_presence.SitByScript(trap);

            Assert.That(m_presence.SitByScript(other), Is.SameAs(other), "the avatar granted this script the permission too");
            Assert.That(SeatedOn(m_presence, other), Is.True);
        }

        [Test]
        public void AnAvatarThatSatByItsOwnRequestIsNeverHeldWhateverTheFlagSays()
        {
            SceneObjectPart seat = Seat("chair", new Vector3(100f, 128f, 25f), flags: 0);   // allow-unsit off
            ManualSit(m_presence, m_client, seat);

            StandKey();

            Assert.That(NotSeated(m_presence), Is.True);
            Assert.That(m_client.Alerts, Is.Empty);
        }

        [Test]
        public void AScriptedSitOnATargetThatAllowsStandingIsNeverHeld()
        {
            SceneObjectPart seat = Seat("bench", new Vector3(100f, 128f, 25f), flags: AllowUnsit | ScriptedOnly);
            m_presence.SitByScript(seat);

            StandKey();

            Assert.That(NotSeated(m_presence), Is.True);
            Assert.That(m_client.Alerts, Is.Empty);
        }

        [Test]
        public void TheMarkEndsWithTheSeatSoAManualSitOnTheSameSeatAfterwardsIsFree()
        {
            SceneObjectPart seat = Seat("trap", new Vector3(100f, 128f, 25f), flags: 0);
            m_presence.SitByScript(seat);
            m_presence.StandUp(false, true);

            ManualSit(m_presence, m_client, seat);
            StandKey();

            Assert.That(NotSeated(m_presence), Is.True);
        }

        [Test]
        public void TheFlagIsReadFromTheSeatTheAvatarSitsOnNotFromTheRestOfTheObject()
        {
            var (root, child) = TwoSeats(0, AllowUnsit);   // the root holds, the child lets go
            m_presence.SitByScript(child);

            StandKey();

            Assert.That(NotSeated(m_presence), Is.True);
            Assert.That(root.SitFlags, Is.EqualTo(0));
        }
    }
}
