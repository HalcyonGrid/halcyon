using System;
using System.Linq;
using System.Reflection;
using System.Text;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llTeleportAgent</c> and <c>llTeleportAgentGlobalCoords</c> (brief 123 item B3, batch S1-6; SECURITY: where an avatar is moved). The teleport itself is the one a resident's own request makes, and a test
    /// scene has neither the event queue nor the grid it needs, so what a script asked the region for is written down (<c>Scene.ScriptTeleportOverride</c>) and read here. Each test is a row of the
    /// permission table in docs/lsl-coverage.md.
    /// </summary>
    [TestFixture]
    public class LslTeleportAgentTests : LslGivingFixture
    {
        private const int Teleport = ScriptBaseClass.PERMISSION_TELEPORT;
        private const string NotGranted = "llTeleportAgent: PERMISSION_TELEPORT was not granted by that avatar";

        private ulong HomeHandle { get { return World.RegionInfo.RegionHandle; } }

        /// <summary>An owner avatar in the region, an object of theirs, and a script in it that the avatar granted teleport to.</summary>
        private (UUID Avatar, SceneObjectPart Host, LSLSystemAPI Api) Granted(int mask = Teleport)
        {
            UUID me = Avatar(who: Owner);
            SceneObjectGroup thing = Thing();
            return (me, thing.RootPart, ScriptIn(thing.RootPart, me, mask));
        }

        private (object Value, int Delay) Go(LSLSystemAPI api, object agent, string landmark, Vector3 position, Vector3 lookAt)
        {
            Engine.SysReturns.Clear();
            Say.Debug.Clear();
            api.llTeleportAgent(agent.ToString(), landmark, position, lookAt);
            return Answer();
        }

        private (object Value, int Delay) GoGlobal(LSLSystemAPI api, object agent, Vector3 global, Vector3 region, Vector3 lookAt)
        {
            Engine.SysReturns.Clear();
            Say.Debug.Clear();
            api.llTeleportAgentGlobalCoords(agent.ToString(), global, region, lookAt);
            return Answer();
        }

        [Test]
        public void TheCallsCompileWithTheirSignatures()
        {
            Assert.That(Compiles("default { state_entry() { llTeleportAgent(llGetOwner(), \"\", <10.0, 10.0, 30.0>, <1.0, 0.0, 0.0>); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { llTeleportAgentGlobalCoords(llGetOwner(), <256000.0, 256000.0, 0.0>, <10.0, 10.0, 30.0>, <1.0, 0.0, 0.0>); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { integer r = llTeleportAgent(llGetOwner(), \"\", ZERO_VECTOR, ZERO_VECTOR); } }"), Is.False, "it returns nothing");
            Assert.That(Compiles("default { state_entry() { llTeleportAgent(llGetOwner(), \"\", ZERO_VECTOR); } }"), Is.False, "three arguments");
        }

        // ---------------------------------------------------------------- a teleport in this region

        [Test]
        public void TheOwnerWhoGrantedItIsTeleportedWithTheRoutingOfALocationRequest()
        {
            var (me, host, api) = Granted();

            var answer = Go(api, me, "", new Vector3(50f, 60f, 30f), new Vector3(50f, 90f, 30f));

            Assert.That(answer, Is.EqualTo(((object)null, 100)), "the wiki states no delay; Halcyon's is 0.1 seconds");
            Assert.That(Teleports, Has.Count.EqualTo(1));
            var t = Teleports[0];
            Assert.That(t.Agent, Is.EqualTo(me));
            Assert.That(t.Region, Is.EqualTo(HomeHandle));
            Assert.That(t.Position, Is.EqualTo(new Vector3(50f, 60f, 30f)));
            Assert.That(t.LookAt.X, Is.EqualTo(0f).Within(0.001f), "in this region look_at is a place to face: the direction is from where the avatar lands to it");
            Assert.That(t.LookAt.Y, Is.EqualTo(1f).Within(0.001f));
            Assert.That(t.Flags & TeleportFlags.ViaLocation, Is.EqualTo(TeleportFlags.ViaLocation), "so a parcel's landing point or telehub routes it, as for a resident's own request");
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void ALookAtThatIsTheLandingPlaceFacesEastAndItsLengthIsNeverUsed()
        {
            var (me, host, api) = Granted();

            Go(api, me, "", new Vector3(50f, 60f, 30f), new Vector3(50f, 60f, 30f));
            Go(api, me, "", new Vector3(50f, 60f, 30f), new Vector3(450f, 60f, 30f));

            Assert.That(Teleports[0].LookAt, Is.EqualTo(Vector3.UnitX));
            Assert.That(Teleports[1].LookAt.Length(), Is.EqualTo(1f).Within(0.001f));
        }

        [Test]
        public void ADestinationThatIsNotAPlaceInTheRegionOrNotANumberMovesNobody()
        {
            var (me, host, api) = Granted();
            Vector3[] bad =
            {
                new Vector3(-1f, 10f, 30f), new Vector3(256f, 10f, 30f), new Vector3(10f, 300f, 30f), new Vector3(10f, 10f, -1000f), new Vector3(10f, 10f, 100000f),
                new Vector3(float.NaN, 10f, 30f), new Vector3(10f, float.PositiveInfinity, 30f), new Vector3(10f, 10f, float.NegativeInfinity),
            };

            foreach (Vector3 place in bad)
                Assert.That(Go(api, me, "", place, Vector3.UnitX).Delay, Is.EqualTo(100), place.ToString());
            Go(api, me, "", new Vector3(10f, 10f, 30f), new Vector3(float.NaN, 0f, 0f));

            Assert.That(Teleports, Is.Empty);
        }

        // ---------------------------------------------------------------- the permission

        [Test]
        public void WithoutTheGrantTheErrorIsOnTheDebugChannelAndNobodyMoves()
        {
            UUID me = Avatar(who: Owner);
            UUID other = Avatar();
            SceneObjectGroup thing = Thing();
            LSLSystemAPI neverAsked = ScriptIn(thing.RootPart, UUID.Zero, 0);
            LSLSystemAPI otherPerm = ScriptIn(thing.RootPart, me, ScriptBaseClass.PERMISSION_TRIGGER_ANIMATION);
            LSLSystemAPI grantedByAnother = ScriptIn(thing.RootPart, other, Teleport);

            Assert.That(Go(neverAsked, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX).Delay, Is.EqualTo(100));
            Assert.That(Say.Debug, Is.EqualTo(new[] { NotGranted }), "never asked");
            Go(otherPerm, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);
            Assert.That(Say.Debug, Is.EqualTo(new[] { NotGranted }), "another permission");
            Go(grantedByAnother, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);
            Assert.That(Say.Debug, Is.EqualTo(new[] { NotGranted }), "granted by somebody else: the same line, so the line tells nothing");

            Assert.That(Teleports, Is.Empty);
        }

        [Test]
        public void ARuntimePermissionOfOneAvatarMovesOnlyThatAvatar()
        {
            UUID me = Avatar(who: Owner);
            UUID other = Avatar();
            SceneObjectGroup thing = Thing();
            LSLSystemAPI api = ScriptIn(thing.RootPart, other, Teleport);   // another avatar granted it

            Go(api, other, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);   // the granter, who is not the owner
            Go(api, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);      // the owner, who did not grant

            Assert.That(Teleports, Is.Empty, "the granter is not the owner, the owner did not grant");
        }

        [Test]
        public void ATemporaryAttachmentIsToldItCannot()
        {
            var (me, host, api) = Granted();
            host.ParentGroup.IsTempAttachment = true;

            Go(api, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);

            Assert.That(Say.Debug, Is.EqualTo(new[] { "Temporary attachments cannot request runtime permissions to teleport." }));
            Assert.That(Teleports, Is.Empty);
        }

        // ---------------------------------------------------------------- who may be moved

        [Test]
        public void OnlyTheOwnerOfTheObjectIsMovedAndANonOwnerWhoGrantedIsLeftSilently()
        {
            UUID stranger = Avatar();
            SceneObjectGroup thing = Thing();   // owned by Owner, who is not the stranger
            LSLSystemAPI api = ScriptIn(thing.RootPart, stranger, Teleport);

            var answer = Go(api, stranger, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);

            Assert.That(answer.Delay, Is.EqualTo(100));
            Assert.That(Teleports, Is.Empty, "the wiki: only the owner, without an experience");
            Assert.That(Say.Debug, Is.Empty, "and no word of why");
        }

        [Test]
        public void AnObjectAGroupOwnsMovesNobody()
        {
            UUID group = UUID.Random();
            UUID me = Avatar(who: group);   // an avatar cannot be the group, but its id is what the object's owner is
            SceneObjectGroup thing = Thing(owner: group);
            thing.RootPart.GroupID = group;
            LSLSystemAPI api = ScriptIn(thing.RootPart, me, Teleport);

            Go(api, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);

            Assert.That(Teleports, Is.Empty);
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void AnAvatarThatIsNotInTheRegionOrIsASeatedOneOrABotIsNotMoved()
        {
            SceneObjectGroup thing = Thing();
            LSLSystemAPI api;

            UUID away = Owner;                       // the owner is not in the region at all
            api = ScriptIn(thing.RootPart, away, Teleport);
            Go(api, away, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);
            Assert.That(Teleports, Is.Empty, "not here");

            UUID me = Avatar(who: Owner);
            api = ScriptIn(thing.RootPart, me, Teleport);
            ScenePresence presence = World.GetScenePresence(me);
            typeof(ScenePresence).GetField("m_requestedSitTargetUUID", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence, thing.RootPart.UUID);
            Go(api, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);
            Assert.That(Teleports, Is.Empty, "the wiki: a sitting avatar cannot be teleported");
            Assert.That(Say.Debug, Is.Empty);

            typeof(ScenePresence).GetField("m_requestedSitTargetUUID", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence, UUID.Zero);
            Go(api, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);
            Assert.That(Teleports, Has.Count.EqualTo(1), "standing, it is");
        }

        // ---------------------------------------------------------------- the throttle

        [Test]
        public void FourTeleportsAtOnceThenOneEvery1400msAndTheThrottleSaysSoOnce()
        {
            var (me, host, api) = Granted();

            for (int i = 0; i < 4; i++)
                Go(api, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);
            Assert.That(Teleports, Has.Count.EqualTo(4));
            Assert.That(Say.Debug, Is.Empty);

            Go(api, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);
            Assert.That(Say.Debug, Is.EqualTo(new[] { "llTeleportAgent: teleports are throttled, try again in a few seconds" }));
            Go(api, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);
            Assert.That(Say.Debug, Is.Empty, "and not again while it lasts");
            Assert.That(Teleports, Has.Count.EqualTo(4));

            Now += 11_000;
            Go(api, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);
            Assert.That(Teleports, Has.Count.EqualTo(5), "ten seconds on, it works again");
        }

        [Test]
        public void ACallRefusedForItsOwnReasonUsesNoTurn()
        {
            var (me, host, api) = Granted();

            for (int i = 0; i < 30; i++)
                Go(api, me, "", new Vector3(-5f, 60f, 30f), Vector3.UnitX);

            for (int i = 0; i < 4; i++)
                Go(api, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);
            Assert.That(Teleports, Has.Count.EqualTo(4));
        }

        // ---------------------------------------------------------------- global coordinates

        [Test]
        public void GlobalCoordinatesOfAnotherRegionTeleportThereWithTheLookAtAsADirection()
        {
            var (me, host, api) = Granted();
            ulong next = Util.UIntsToLong((uint)((HomeHandle >> 32) + 256), (uint)(HomeHandle & 0xffffffff));
            Vector3 corner = new Vector3((HomeHandle >> 32) + 256, HomeHandle & 0xffffffff, 0f);

            var answer = GoGlobal(api, me, corner, new Vector3(10f, 20f, 30f), new Vector3(0f, 5f, 0f));

            Assert.That(answer, Is.EqualTo(((object)null, 100)));
            Assert.That(Teleports, Has.Count.EqualTo(1));
            Assert.That(Teleports[0].Region, Is.EqualTo(next));
            Assert.That(Teleports[0].Position, Is.EqualTo(new Vector3(10f, 20f, 30f)));
            Assert.That(Teleports[0].LookAt.X, Is.EqualTo(0f).Within(0.001f));
            Assert.That(Teleports[0].LookAt.Y, Is.EqualTo(1f).Within(0.001f), "in another region look_at is a direction, made a unit direction");
        }

        [Test]
        public void GlobalCoordinatesOfThisRegionAreThisRegionWithTheLookAtAPlace()
        {
            var (me, host, api) = Granted();
            Vector3 corner = new Vector3(HomeHandle >> 32, HomeHandle & 0xffffffff, 0f);

            GoGlobal(api, me, corner, new Vector3(10f, 20f, 30f), new Vector3(10f, 120f, 30f));

            Assert.That(Teleports[0].Region, Is.EqualTo(HomeHandle));
            Assert.That(Teleports[0].LookAt.Y, Is.EqualTo(1f).Within(0.001f));
        }

        [Test]
        public void GlobalCoordinatesThatAreNotARegionsCornerMoveNobody()
        {
            var (me, host, api) = Granted();
            float x = HomeHandle >> 32, y = HomeHandle & 0xffffffff;
            Vector3[] bad = { new Vector3(x + 1f, y, 0f), new Vector3(x, y + 128f, 0f), new Vector3(-256f, y, 0f), new Vector3(x, -256f, 0f), new Vector3(float.NaN, y, 0f), new Vector3(1e12f, y, 0f), new Vector3(x, float.PositiveInfinity, 0f) };

            foreach (Vector3 global in bad)
                GoGlobal(api, me, global, new Vector3(10f, 20f, 30f), Vector3.UnitX);

            Assert.That(Teleports, Is.Empty);
        }

        [Test]
        public void TheGlobalFormNeedsTheSamePermissionAndOwnerAndSharesTheThrottle()
        {
            UUID me = Avatar(who: Owner);
            SceneObjectGroup thing = Thing();
            LSLSystemAPI ungranted = ScriptIn(thing.RootPart, UUID.Zero, 0);
            Vector3 corner = new Vector3(HomeHandle >> 32, HomeHandle & 0xffffffff, 0f);

            GoGlobal(ungranted, me, corner, new Vector3(10f, 20f, 30f), Vector3.UnitX);
            Assert.That(Say.Debug, Is.EqualTo(new[] { "llTeleportAgentGlobalCoords: PERMISSION_TELEPORT was not granted by that avatar" }));
            Assert.That(Teleports, Is.Empty);

            LSLSystemAPI granted = ScriptIn(thing.RootPart, me, Teleport);
            for (int i = 0; i < 2; i++)
                GoGlobal(granted, me, corner, new Vector3(10f, 20f, 30f), Vector3.UnitX);
            for (int i = 0; i < 2; i++)
                Go(granted, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);
            Go(granted, me, "", new Vector3(50f, 60f, 30f), Vector3.UnitX);
            Assert.That(Teleports, Has.Count.EqualTo(4), "four turns for the avatar, whichever call it was");
        }

        // ---------------------------------------------------------------- a landmark

        private UUID Landmark(SceneObjectGroup thing, string name, string text, UUID? owner = null, AssetType type = AssetType.Landmark)
        {
            TaskInventoryItem item = Add(thing, name, type: type, owner: owner);
            AssetBase asset = new AssetBase(item.AssetID, name, (sbyte)AssetType.Landmark, UUID.Zero.ToString()) { Data = Encoding.UTF8.GetBytes(text) };
            World.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
            return item.ItemID;
        }

        [Test]
        public void ALandmarkInThePrimTakesTheAvatarToItsRegionAndPlaceAndTheDestinationParcelRoutesIt()
        {
            var (me, host, api) = Granted();
            Landmark(host.ParentGroup, "here", "Landmark version 2\nregion_id " + World.RegionInfo.RegionID + "\nlocal_pos 70 80 25\nregion_handle " + HomeHandle + "\n");

            Go(api, me, "here", new Vector3(1f, 1f, 1f), new Vector3(70f, 180f, 25f));

            Assert.That(Say.Debug, Is.Empty, string.Join("; ", Say.Debug));
            Assert.That(Teleports, Has.Count.EqualTo(1));
            Assert.That(Teleports[0].Region, Is.EqualTo(HomeHandle));
            Assert.That(Teleports[0].Position, Is.EqualTo(new Vector3(70f, 80f, 25f)), "the landmark's place, and the position argument is not used");
            Assert.That(Teleports[0].Flags & TeleportFlags.ViaLandmark, Is.EqualTo(TeleportFlags.ViaLandmark));
            Assert.That(Teleports[0].LookAt.Y, Is.EqualTo(1f).Within(0.001f));
        }

        [Test]
        public void ALandmarkThatIsNotThereNotALandmarkNotTheAvatarsOrNotReadableIsOneErrorThatNamesNothing()
        {
            var (me, host, api) = Granted();
            Landmark(host.ParentGroup, "a notecard", "Landmark version 2\nregion_id " + World.RegionInfo.RegionID + "\nlocal_pos 70 80 25\n", type: AssetType.Notecard);
            Landmark(host.ParentGroup, "somebody's", "Landmark version 2\nregion_id " + World.RegionInfo.RegionID + "\nlocal_pos 70 80 25\n", owner: UUID.Random());
            Landmark(host.ParentGroup, "garbled", "this is not a landmark");
            Landmark(host.ParentGroup, "nowhere", "Landmark version 2\nregion_id " + UUID.Random() + "\nlocal_pos 70 80 25\n");
            const string line = "llTeleportAgent: the landmark is not a landmark in this object's inventory, or its region is not known";

            foreach (string name in new[] { "missing", "a notecard", "somebody's", "garbled", "nowhere" })
            {
                TeleportRateLimiter.Reset();
                Go(api, me, name, new Vector3(50f, 60f, 30f), Vector3.UnitX);
                Assert.That(Say.Debug, Is.EqualTo(new[] { line }), name);
            }
            Assert.That(Teleports, Is.Empty);
        }
    }
}
