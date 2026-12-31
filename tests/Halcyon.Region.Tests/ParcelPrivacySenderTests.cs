using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.CoreModules.World.WorldMap;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The senders of ADR 0049 point 2: where the scene decides to tell a viewer about an avatar, a viewer outside a closed parcel is told nothing about an avatar inside it and the reverse, and the same
    /// parcel, and both open, are as before. One test for each row of the table of the record: the avatar object, its appearance and animations, its attachments (every way an attachment is sent), a viewer's
    /// own requests for one, the viewer effects, the minimap and people list, the world map's dots and the viewer's statistics. A camera inside the parcel reveals nothing. A closed parcel over the west 64 m of
    /// the region; "inside" stands on it, "outside" on the open rest, "neighbour" on the closed parcel beside "inside".
    /// </summary>
    [TestFixture]
    public class ParcelPrivacySenderTests
    {
        private PrivacyWorld m_world;
        private PrivacyWorld.Avatar m_inside, m_neighbour, m_outside, m_otherOutside;

        [SetUp]
        public void SetUp()
        {
            m_world = new PrivacyWorld();
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            m_inside = m_world.AddAvatar(new Vector3(60f, 128f, 30f), "Ina Inside");
            m_neighbour = m_world.AddAvatar(new Vector3(50f, 128f, 30f), "Nan Neighbour");
            m_outside = m_world.AddAvatar(new Vector3(68f, 128f, 30f), "Otto Outside");
            m_otherOutside = m_world.AddAvatar(new Vector3(90f, 128f, 30f), "Olga Outside");
        }

        [TearDown]
        public void TearDown()
        {
            m_world.Dispose();
        }

        private static object Call(object target, string method, params object[] args)
        {
            MethodInfo info = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.That(info, Is.Not.Null, method + " exists");
            return info.Invoke(target, args);
        }

        private static List<UUID> AvatarsDescribedTo(PrivacyWorld.Avatar viewer)
        {
            lock (viewer.Viewer.AvatarDataSent)
                return viewer.Viewer.AvatarDataSent.Select(a => a.Avatar).ToList();
        }

        private static List<UUID> TersesTo(PrivacyWorld.Avatar viewer)
        {
            lock (viewer.Viewer.AvatarTersesSent)
                return viewer.Viewer.AvatarTersesSent.Select(a => a.Avatar).ToList();
        }

        private static List<UUID> AppearancesTo(PrivacyWorld.Avatar viewer)
        {
            lock (viewer.Viewer.AppearancesSent)
                return viewer.Viewer.AppearancesSent.ToList();
        }

        private static List<UUID> AnimationsOfAvatarsTo(PrivacyWorld.Avatar viewer)
        {
            lock (viewer.Viewer.AnimationsSent)
                return viewer.Viewer.AnimationsSent.Select(a => a.Avatar).ToList();
        }

        // ---- the avatar object, appearance and animations: SceneView.SendPresenceToUs, SendFullUpdateToOtherClient, SendAvatarTerseUpdate

        [Test]
        public void AViewerOutsideIsNotTold_OfAnAvatarInside_AndTheReverse()
        {
            m_outside.Presence.SceneView.SendPresenceToUs(m_inside.Presence);
            m_inside.Presence.SceneView.SendPresenceToUs(m_outside.Presence);

            Assert.That(AvatarsDescribedTo(m_outside), Does.Not.Contain(m_inside.Id), "no avatar data");
            Assert.That(AppearancesTo(m_outside), Does.Not.Contain(m_inside.Id), "no appearance");
            Assert.That(AnimationsOfAvatarsTo(m_outside), Does.Not.Contain(m_inside.Id), "no animations");
            Assert.That(AvatarsDescribedTo(m_inside), Does.Not.Contain(m_outside.Id), "and the reverse: no avatar data");
            Assert.That(AppearancesTo(m_inside), Does.Not.Contain(m_outside.Id));
            Assert.That(AnimationsOfAvatarsTo(m_inside), Does.Not.Contain(m_outside.Id));
        }

        [Test]
        public void TheSameClosedParcelAndTwoOpenOnesAreShownAsToday()
        {
            m_neighbour.Presence.SceneView.SendPresenceToUs(m_inside.Presence);
            m_otherOutside.Presence.SceneView.SendPresenceToUs(m_outside.Presence);

            Assert.That(AvatarsDescribedTo(m_neighbour), Does.Contain(m_inside.Id));
            Assert.That(AppearancesTo(m_neighbour), Does.Contain(m_inside.Id));
            Assert.That(AnimationsOfAvatarsTo(m_neighbour), Does.Contain(m_inside.Id));
            Assert.That(AvatarsDescribedTo(m_otherOutside), Does.Contain(m_outside.Id));
        }

        [Test]
        public void ARefusedShowDoesNotAddTheAvatarToTheViewsSet()
        {
            m_outside.Presence.SceneView.SendPresenceToUs(m_inside.Presence);

            List<UUID> inView = (List<UUID>)typeof(SceneView).GetField("m_presencesInView", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(m_outside.Presence.SceneView);
            Assert.That(inView, Does.Not.Contain(m_inside.Id), "so that a later show, when the avatar may be seen, is complete");
        }

        [Test]
        public void AvatarTerseUpdatesGoOnlyToTheViewersThatMaySeeTheAvatar()
        {
            m_inside.Presence.SendTerseUpdateToAllClients();

            Assert.That(TersesTo(m_outside), Is.Empty);
            Assert.That(TersesTo(m_otherOutside), Is.Empty);
            Assert.That(TersesTo(m_neighbour), Has.Member(m_inside.Id), "the same parcel");
            Assert.That(TersesTo(m_inside), Has.Member(m_inside.Id), "an avatar is told of itself");
        }

        [Test]
        public void AnOpenAvatarsTerseUpdatesReachEveryViewerThatIsOpenAndNoOneOnTheClosedParcel()
        {
            m_outside.Presence.SendTerseUpdateToAllClients();

            Assert.That(TersesTo(m_otherOutside), Has.Member(m_outside.Id));
            Assert.That(TersesTo(m_inside), Does.Not.Contain(m_outside.Id));
            Assert.That(TersesTo(m_neighbour), Does.Not.Contain(m_outside.Id));
        }

        [Test]
        public void ATerseUpdateTheMovingAvatarsZoneIsLookedAtBeforeItIsSent()
        {
            // The avatar walks onto the closed parcel and its update is sent in the same step: the zone is read before the update leaves, so the viewer outside is not sent a position inside.
            m_world.MoveTo(m_outside, new Vector3(68f, 128f, 30f));
            m_otherOutside.Viewer.AvatarTersesSent.Clear();
            m_outside.Presence.AbsolutePosition = new Vector3(60f, 128f, 30f);   // no refresh: the frame has not run

            m_outside.Presence.SendTerseUpdateToAllClients();

            Assert.That(TersesTo(m_otherOutside), Is.Empty, "the first update with the new position is not sent to the viewer outside");
            Assert.That(TersesTo(m_neighbour), Has.Member(m_outside.Id));
        }

        [Test]
        public void ATerseUpdateTheMovingAvatarWalkedOffTheParcelWithoutAFrameIsSentToTheViewersOfTheOpenLandAtOnce()
        {
            m_inside.Presence.AbsolutePosition = new Vector3(70f, 128f, 30f);   // walked out, no frame yet

            m_inside.Presence.SendTerseUpdateToAllClients();

            Assert.That(TersesTo(m_outside), Has.Member(m_inside.Id));
            Assert.That(TersesTo(m_neighbour), Does.Not.Contain(m_inside.Id));
        }

        [Test]
        public void AFullUpdateToAllClientsGoesOnlyToTheViewersThatMaySeeTheAvatar()
        {
            m_inside.Presence.SceneView.SendFullUpdateToAllClients();

            Assert.That(AvatarsDescribedTo(m_outside), Is.Empty);
            Assert.That(AvatarsDescribedTo(m_neighbour), Has.Member(m_inside.Id));
        }

        [Test]
        public void AnArrivalIsShownOnlyToTheViewersItMaySeeAndSeesOnlyTheAvatarsItMaySee()
        {
            PrivacyWorld.Avatar arrival = m_world.AddAvatar(new Vector3(56f, 128f, 30f), "Ari Arrival");   // arrives on the closed parcel

            arrival.Presence.SceneView.SendInitialFullUpdateToAllClients();

            Assert.That(AvatarsDescribedTo(m_inside), Has.Member(arrival.Id));
            Assert.That(AvatarsDescribedTo(m_neighbour), Has.Member(arrival.Id));
            Assert.That(AvatarsDescribedTo(m_outside), Does.Not.Contain(arrival.Id));
            Assert.That(AvatarsDescribedTo(m_otherOutside), Does.Not.Contain(arrival.Id));
            Assert.That(AvatarsDescribedTo(arrival), Is.EquivalentTo(new[] { m_inside.Id, m_neighbour.Id }), "the arrival is told of the avatars of its parcel and of no others");
        }

        [Test]
        public void AnArrivalOnOpenLandIsNotToldOfTheClosedParcelsAvatars()
        {
            PrivacyWorld.Avatar arrival = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Ari Arrival");

            arrival.Presence.SceneView.SendInitialFullUpdateToAllClients();

            Assert.That(AvatarsDescribedTo(arrival), Is.EquivalentTo(new[] { m_outside.Id, m_otherOutside.Id }));
            Assert.That(AvatarsDescribedTo(m_inside), Is.Empty);
        }

        [Test]
        public void AnAvatarAboveTheLineIsShownToTheViewersOutsideAndSeesThemAsTheyAreOpenToEachOther()
        {
            PrivacyWorld.Avatar skybox = m_world.AddAvatar(new Vector3(60f, 128f, PrivacyWorld.Line + 20f), "Sky Box");

            skybox.Presence.SceneView.SendInitialFullUpdateToAllClients();

            Assert.That(AvatarsDescribedTo(m_outside), Has.Member(skybox.Id));
            Assert.That(AvatarsDescribedTo(skybox), Has.Member(m_outside.Id));
            Assert.That(AvatarsDescribedTo(skybox), Does.Not.Contain(m_inside.Id), "the closed parcel's own avatars below the line are not seen from above it");
        }

        [Test]
        public void ACameraInsideTheParcelRevealsNothingToAViewerOutside()
        {
            SceneView view = (SceneView)m_outside.Presence.SceneView;
            view.UseCulling = true;
            typeof(ScenePresence).GetField("m_DrawDistance", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_outside.Presence, 64f);
            m_world.MoveTo(m_outside, new Vector3(250f, 250f, 30f));   // far from the closed parcel: only the camera is near it
            typeof(ScenePresence).GetField("m_CameraCenter", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_outside.Presence, new Vector3(58f, 128f, 30f));

            Call(view, "CheckForDistantAvatarsToShow");

            Assert.That(AvatarsDescribedTo(m_outside), Does.Not.Contain(m_inside.Id), "the camera keeps its role in distance culling and gains none in privacy");
            Assert.That(AvatarsDescribedTo(m_inside), Does.Not.Contain(m_outside.Id));
        }

        [Test]
        public void ACameraOutsideStillRevealsAnAvatarOnOpenLandWithinItsDrawDistanceAsToday()
        {
            SceneView view = (SceneView)m_outside.Presence.SceneView;
            view.UseCulling = true;
            typeof(ScenePresence).GetField("m_DrawDistance", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_outside.Presence, 64f);
            m_world.MoveTo(m_outside, new Vector3(250f, 250f, 30f));
            typeof(ScenePresence).GetField("m_CameraCenter", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_outside.Presence, new Vector3(88f, 128f, 30f));

            Call(view, "CheckForDistantAvatarsToShow");

            Assert.That(AvatarsDescribedTo(m_outside), Has.Member(m_otherOutside.Id));
        }

        [Test]
        public void ADrawDistanceShowAndTheCullingShowOfAnAvatarOnTheClosedParcelAreRefusedToTheOutside()
        {
            SceneView view = (SceneView)m_outside.Presence.SceneView;
            view.UseCulling = true;
            typeof(ScenePresence).GetField("m_DrawDistance", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_outside.Presence, 256f);

            Call(view, "CheckForDistantAvatarsToShow");

            Assert.That(AvatarsDescribedTo(m_outside), Is.EquivalentTo(new[] { m_otherOutside.Id }), "everyone is within the draw distance, and only the open avatar is shown");
            Assert.That(AvatarsDescribedTo(m_otherOutside), Has.Member(m_outside.Id), "both ways");
            Assert.That(AvatarsDescribedTo(m_inside), Is.Empty);
        }

        [Test]
        public void AViewerWhoseAvatarIsInAnotherRegionSeesTheOpenAvatarsAndNotTheClosedParcelsOnes()
        {
            PrivacyWorld.Avatar child = m_world.AddChildAgent();

            child.Presence.SceneView.SendPresenceToUs(m_inside.Presence);
            child.Presence.SceneView.SendPresenceToUs(m_outside.Presence);

            Assert.That(AvatarsDescribedTo(child), Is.EquivalentTo(new[] { m_outside.Id }));
        }

        [Test]
        public void AViewerWhoseAvatarIsOnAClosedParcelOfAnotherRegionSeesNoAvatarHere()
        {
            PrivacyWorld.Avatar child = m_world.AddChildAgent();
            child.Presence.ReportPrivacy(new PrivacyRecord(UUID.Random(), UUID.Random(), true, true, UUID.Zero));

            child.Presence.SceneView.SendPresenceToUs(m_inside.Presence);
            child.Presence.SceneView.SendPresenceToUs(m_outside.Presence);

            Assert.That(AvatarsDescribedTo(child), Is.Empty);
        }

        // ---- the broadcasts: SendAnimPack, SendAppearanceToAllOtherAgents

        [Test]
        public void AnAnimationChangeReachesOnlyTheViewersThatMaySeeTheAvatar()
        {
            m_inside.Presence.SendAnimPack();

            Assert.That(AnimationsOfAvatarsTo(m_outside), Does.Not.Contain(m_inside.Id));
            Assert.That(AnimationsOfAvatarsTo(m_otherOutside), Does.Not.Contain(m_inside.Id));
            Assert.That(AnimationsOfAvatarsTo(m_neighbour), Has.Member(m_inside.Id));
            Assert.That(AnimationsOfAvatarsTo(m_inside), Has.Member(m_inside.Id), "its own");
        }

        [Test]
        public void AnOpenAvatarsAnimationsReachTheOpenViewersAndNotTheClosedParcel()
        {
            m_outside.Presence.SendAnimPack();

            Assert.That(AnimationsOfAvatarsTo(m_otherOutside), Has.Member(m_outside.Id));
            Assert.That(AnimationsOfAvatarsTo(m_inside), Does.Not.Contain(m_outside.Id));
        }

        [Test]
        public void AnAppearanceChangeReachesOnlyTheViewersThatMaySeeTheAvatar()
        {
            m_inside.Presence.SendAppearanceToAllOtherAgents();

            Assert.That(AppearancesTo(m_outside), Does.Not.Contain(m_inside.Id));
            Assert.That(AppearancesTo(m_otherOutside), Does.Not.Contain(m_inside.Id));
            Assert.That(AppearancesTo(m_neighbour), Has.Member(m_inside.Id));
        }

        [Test]
        public void AnAppearanceSentToOneOtherAgentIsRefusedWhenItMayNotSeeTheAvatar()
        {
            m_inside.Presence.SendAppearanceToOtherAgent(m_outside.Presence);
            m_outside.Presence.SendAppearanceToOtherAgent(m_otherOutside.Presence);

            Assert.That(AppearancesTo(m_outside), Is.Empty);
            Assert.That(AppearancesTo(m_otherOutside), Has.Member(m_outside.Id));
        }

        // ---- attachments: every way one is sent (SceneView, SceneObjectGroup, SceneObjectPart, the requests)

        private SceneObjectGroup InsideWearsAHat()
        {
            return m_world.Wear(m_inside, "Ina's Hat");
        }

        private static bool Sent(MockClientAPI viewer, SceneObjectPart part)
        {
            lock (viewer.PrimitivesSent)
                lock (viewer.PrimitivesSentImmediately)
                    lock (viewer.PrimTersesSent)
                        return viewer.PrimitivesSent.Contains(part) || viewer.PrimitivesSentImmediately.Contains(part) || viewer.PrimTersesSent.Contains(part);
        }

        [Test]
        public void AnAttachmentIsNotSentToAViewerThatMayNotSeeItsWearerAndNothingIsRecordedAsSent()
        {
            SceneObjectGroup hat = InsideWearsAHat();

            m_outside.Presence.SceneView.SendGroupUpdate(hat, PrimUpdateFlags.ForcedFullUpdate);
            m_outside.Presence.SceneView.SendPartUpdate(hat.RootPart, PrimUpdateFlags.FullUpdate);

            Assert.That(Sent(m_outside.Viewer, hat.RootPart), Is.False);
            Assert.That(m_outside.Presence.SceneView.HasSentPart(hat.RootPart.LocalId), Is.False, "so that it is sent complete when the wearer may be seen");
        }

        [Test]
        public void AnAttachmentIsSentToTheViewersThatMaySeeItsWearerAndToTheWearer()
        {
            SceneObjectGroup hat = InsideWearsAHat();

            m_neighbour.Presence.SceneView.SendGroupUpdate(hat, PrimUpdateFlags.ForcedFullUpdate);
            m_inside.Presence.SceneView.SendGroupUpdate(hat, PrimUpdateFlags.ForcedFullUpdate);

            Assert.That(Sent(m_neighbour.Viewer, hat.RootPart), Is.True);
            Assert.That(Sent(m_inside.Viewer, hat.RootPart), Is.True);
            Assert.That(m_neighbour.Presence.SceneView.HasSentPart(hat.RootPart.LocalId), Is.True);
        }

        [Test]
        public void TheAttachmentsOfAnAvatarShownToAViewerAreNotSentWhenTheAvatarIsRefused()
        {
            SceneObjectGroup hat = InsideWearsAHat();

            m_inside.Presence.SendFullUpdateForAttachments(m_outside.Presence);
            m_inside.Presence.SendFullUpdateForAttachments(m_neighbour.Presence);

            Assert.That(Sent(m_outside.Viewer, hat.RootPart), Is.False);
            Assert.That(Sent(m_neighbour.Viewer, hat.RootPart), Is.True);
        }

        [Test]
        public void TheGroupSendsThatBypassTheQueueAreFilteredPerObserver()
        {
            SceneObjectGroup hat = InsideWearsAHat();

            hat.SendGroupFullUpdate(PrimUpdateFlags.ForcedFullUpdate);
            hat.SendGroupTerseUpdate();
            hat.SendFullUpdateToAllClientsImmediate(false);

            foreach (PrivacyWorld.Avatar outsider in new[] { m_outside, m_otherOutside })
                Assert.That(Sent(outsider.Viewer, hat.RootPart), Is.False, "no full, terse or immediate update of the attachment");
            Assert.That(m_neighbour.Viewer.PrimitivesSent, Has.Member(hat.RootPart), "full");
            Assert.That(m_neighbour.Viewer.PrimTersesSent, Has.Member(hat.RootPart), "terse");
            Assert.That(m_neighbour.Viewer.PrimitivesSentImmediately, Has.Member(hat.RootPart), "immediate");
        }

        [Test]
        public void AnObjectThatIsNotWornIsNeverHiddenWhateverTheParcel()
        {
            SceneObjectPart box = SceneUtil.RandomSOP("Box", 777);
            box.Shape.PCode = (byte)PCode.Prim;
            box.GroupPosition = new Vector3(60f, 130f, 30f);
            SceneObjectGroup group = new SceneObjectGroup(box);
            m_world.Scene.AddNewSceneObject(group, false);

            group.SendGroupFullUpdate(PrimUpdateFlags.ForcedFullUpdate);

            Assert.That(m_outside.Viewer.PrimitivesSent, Has.Member(box), "objects are never hidden: the option is about avatars");
            Assert.That(m_inside.Viewer.PrimitivesSent, Has.Member(box));
        }

        [Test]
        public void AViewerAsksForAHiddenAvatarsAttachmentAndIsAnsweredAsForAnUnknownObject()
        {
            SceneObjectGroup hat = InsideWearsAHat();

            m_world.Scene.RequestPrim(hat.RootPart.LocalId, m_outside.Viewer);
            m_world.Scene.RequestPrim(hat.RootPart.LocalId, m_neighbour.Viewer);

            Assert.That(Sent(m_outside.Viewer, hat.RootPart), Is.False, "RequestPrim");
            Assert.That(Sent(m_neighbour.Viewer, hat.RootPart), Is.True);
        }

        [Test]
        public void ASelectionOrAFamilyRequestOfAHiddenAvatarsAttachmentIsAnsweredAsForAnUnknownObject()
        {
            SceneObjectGroup hat = InsideWearsAHat();

            m_world.Scene.SelectPrim(hat.RootPart.LocalId, m_outside.Viewer);
            hat.ServiceObjectPropertiesFamilyRequest(m_outside.Viewer, m_outside.Id, 0);
            m_world.Scene.SelectPrim(hat.RootPart.LocalId, m_neighbour.Viewer);
            hat.ServiceObjectPropertiesFamilyRequest(m_neighbour.Viewer, m_neighbour.Id, 0);

            Assert.That(m_outside.Viewer.ObjectPropertiesSent, Is.Empty);
            Assert.That(m_outside.Viewer.ObjectFamiliesSent, Is.Empty);
            Assert.That(m_neighbour.Viewer.ObjectPropertiesSent, Is.Not.Empty);
            Assert.That(m_neighbour.Viewer.ObjectFamiliesSent, Is.Not.Empty);
        }

        [Test]
        public void TheObjectAnimationAndOverrideQueuesDoNotSendToAViewerThatMayNoLongerSeeTheWearer()
        {
            SceneObjectGroup hat = InsideWearsAHat();
            // both were sent the hat while the wearer was in the open; then the wearer walked onto the closed parcel
            m_world.MoveTo(m_inside, new Vector3(100f, 128f, 30f));
            m_outside.Presence.SceneView.SendGroupUpdate(hat, PrimUpdateFlags.ForcedFullUpdate);
            m_otherOutside.Presence.SceneView.SendGroupUpdate(hat, PrimUpdateFlags.ForcedFullUpdate);
            m_world.MoveTo(m_inside, new Vector3(60f, 128f, 30f));
            m_neighbour.Presence.SceneView.SendGroupUpdate(hat, PrimUpdateFlags.ForcedFullUpdate);
            m_outside.Viewer.ObjectAnimationsSent.Clear();

            PerViewerSendQueue queue = (PerViewerSendQueue)typeof(ObjectAnimationService).GetField("m_queue", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(m_world.Scene.ObjectAnimations);
            queue.Mark(hat.RootPart);
            m_world.Scene.ObjectAnimations.Flush();

            Assert.That(m_outside.Viewer.ObjectAnimationsSent, Is.Empty, "it was sent the prim but may no longer see the wearer");
            Assert.That(m_neighbour.Viewer.ObjectAnimationsSent, Is.Not.Empty);
        }

        // ---- the viewer effects: Scene.HandleViewerEffect

        private void ViewerEffectFrom(PrivacyWorld.Avatar agent)
        {
            Call(m_world.Scene, "HandleViewerEffect", agent.Viewer, new List<ViewerEffectEventHandlerArg>
            {
                new ViewerEffectEventHandlerArg { AgentID = agent.Id, Color = new byte[4], Duration = 1f, ID = UUID.Random(), Type = (byte)EffectType.PointAt, TypeData = new byte[0] },
            });
        }

        [Test]
        public void AViewerEffectReachesOnlyTheViewersThatMaySeeTheAgent()
        {
            ViewerEffectFrom(m_inside);

            Assert.That(m_outside.Viewer.ViewerEffectsSent, Is.Empty);
            Assert.That(m_otherOutside.Viewer.ViewerEffectsSent, Is.Empty);
            Assert.That(m_neighbour.Viewer.ViewerEffectsSent, Is.Not.Empty);
        }

        [Test]
        public void AnOpenAgentsViewerEffectDoesNotReachTheClosedParcelButReachesTheOpenLand()
        {
            ViewerEffectFrom(m_outside);

            Assert.That(m_otherOutside.Viewer.ViewerEffectsSent, Is.Not.Empty);
            Assert.That(m_inside.Viewer.ViewerEffectsSent, Is.Empty);
            Assert.That(m_neighbour.Viewer.ViewerEffectsSent, Is.Empty);
        }

        // ---- the minimap and the people list: Scene.UpdateCoarseLocations

        private static List<UUID> CoarseUsers(PrivacyWorld.Avatar viewer)
        {
            lock (viewer.Viewer.CoarseLocationsSent)
                return viewer.Viewer.CoarseLocationsSent.Last().Users.ToList();
        }

        [Test]
        public void ThePeopleListAndMinimapOfAViewerLeaveOutTheAvatarsItMayNotSee()
        {
            Call(m_world.Scene, "UpdateCoarseLocations");

            Assert.That(CoarseUsers(m_outside), Is.EquivalentTo(new[] { m_outside.Id, m_otherOutside.Id }), "its own entry stays");
            Assert.That(CoarseUsers(m_otherOutside), Is.EquivalentTo(new[] { m_outside.Id, m_otherOutside.Id }));
            Assert.That(CoarseUsers(m_inside), Is.EquivalentTo(new[] { m_inside.Id, m_neighbour.Id }));
            Assert.That(CoarseUsers(m_neighbour), Is.EquivalentTo(new[] { m_inside.Id, m_neighbour.Id }));
        }

        [Test]
        public void TheCoarseLocationsKeepEachAvatarsPositionBesideItsId()
        {
            Call(m_world.Scene, "UpdateCoarseLocations");

            (UUID[] users, Vector3[] locations) = m_outside.Viewer.CoarseLocationsSent.Last();
            Assert.That(locations[Array.IndexOf(users, m_otherOutside.Id)].X, Is.EqualTo(90f).Within(0.1f));
        }

        [Test]
        public void WhenEveryAvatarIsOpenEveryViewerIsSentTheWholeList()
        {
            m_world.SetSeeAvs(30f, 128f, true);
            foreach (PrivacyWorld.Avatar avatar in new[] { m_inside, m_neighbour, m_outside, m_otherOutside })
                avatar.Presence.RefreshPrivacy();

            Call(m_world.Scene, "UpdateCoarseLocations");

            foreach (PrivacyWorld.Avatar avatar in new[] { m_inside, m_neighbour, m_outside, m_otherOutside })
                Assert.That(CoarseUsers(avatar), Is.EquivalentTo(new[] { m_inside.Id, m_neighbour.Id, m_outside.Id, m_otherOutside.Id }));
        }

        [Test]
        public void ANeighbouringRegionsViewerSeesOnlyTheOpenAvatarsOnItsMinimap()
        {
            PrivacyWorld.Avatar child = m_world.AddChildAgent();

            Call(m_world.Scene, "UpdateCoarseLocations");

            Assert.That(CoarseUsers(child), Is.EquivalentTo(new[] { m_outside.Id, m_otherOutside.Id }));
        }

        // ---- the world map's green dots

        private WorldMapModule MapOf()
        {
            WorldMapModule map = new WorldMapModule();
            map.AddRegion(m_world.Scene);
            FieldInfo roots = typeof(WorldMapModule).GetField("m_rootAgents", BindingFlags.Instance | BindingFlags.NonPublic);
            List<UUID> list = (List<UUID>)roots.GetValue(map);
            foreach (PrivacyWorld.Avatar avatar in new[] { m_inside, m_neighbour, m_outside, m_otherOutside })
                list.Add(avatar.Id);
            return map;
        }

        [Test]
        public void TheWorldMapShowsAViewerOnlyTheDotsOfTheAvatarsItMaySee()
        {
            WorldMapModule map = MapOf();

            map.HandleMapItemRequest(m_outside.Viewer, 0, 0, false, 6, 0);
            map.HandleMapItemRequest(m_inside.Viewer, 0, 0, false, 6, 0);

            mapItemReply[] outsideSees = m_outside.Viewer.MapItemsSent.Last();
            mapItemReply[] insideSees = m_inside.Viewer.MapItemsSent.Last();
            Assert.That(outsideSees.Select(d => (int)(d.x - RegionOrigin())).ToArray(), Is.EquivalentTo(new[] { 90 }), "the dot of the other open avatar, not its own and not the closed parcel's");
            Assert.That(insideSees.Select(d => (int)(d.x - RegionOrigin())).ToArray(), Is.EquivalentTo(new[] { 50 }), "the dot of the neighbour on the closed parcel");
        }

        private uint RegionOrigin()
        {
            Utils.LongToUInts(m_world.Scene.RegionInfo.RegionHandle, out uint x, out uint _);
            return x;
        }

        [Test]
        public void AViewerWhoseViewIsAloneInTheRegionIsAnsweredAsAnEmptyRegionIsEvenWhenHiddenAvatarsAreThere()
        {
            WorldMapModule map = MapOf();
            // a closed parcel of its own in the far corner: the lone viewer stands on it and sees only itself (the land change is applied at once, to every avatar's zone)
            m_world.MakeParcel(192, 192, 256, 256, seeAvs: false);
            PrivacyWorld.Avatar lone = m_world.AddAvatar(new Vector3(200f, 200f, 30f));
            ((List<UUID>)typeof(WorldMapModule).GetField("m_rootAgents", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(map)).Add(lone.Id);

            map.HandleMapItemRequest(lone.Viewer, 0, 0, false, 6, 0);

            mapItemReply[] reply = lone.Viewer.MapItemsSent.Last();
            Assert.That(reply.Length, Is.EqualTo(1), "the single placeholder dot an empty region is answered with, as if the others were not there");
            Assert.That(reply[0].Extra, Is.EqualTo(0));
        }

        [Test]
        public void ARequestFromAnotherRegionIsAnsweredWithTheDotsOfTheOpenAvatarsOnly()
        {
            WorldMapModule map = MapOf();

            LibreMetaverse.StructuredData.OSDMap answer = (LibreMetaverse.StructuredData.OSDMap)map.HandleRemoteMapItemRequest("/MAP/MapItems/0", new LibreMetaverse.StructuredData.OSDMap(), null);

            LibreMetaverse.StructuredData.OSDArray dots = (LibreMetaverse.StructuredData.OSDArray)answer["6"];
            Assert.That(dots.Count, Is.EqualTo(2), "the asker is outside every parcel here: the two avatars on open land");
        }

        // ---- the viewer's statistics bar

        private static SimStats StatsWithAgents(float agents)
        {
            SimStatsPacket.StatBlock[] blocks = new SimStatsPacket.StatBlock[21];
            for (int i = 0; i < blocks.Length; i++)
                blocks[i] = new SimStatsPacket.StatBlock { StatID = i == 4 ? SimStatsReporter.AgentsStatId : (uint)i, StatValue = i == 4 ? agents : 0f };
            return new SimStats(1000, 1000, 0, 0, new SimStatsPacket.RegionBlock(), blocks, UUID.Zero);
        }

        [Test]
        public void EachViewerIsSentTheNumberOfRootAvatarsItMaySee()
        {
            Call(m_world.Scene, "SendSimStatsPackets", StatsWithAgents(4f));

            Assert.That(m_outside.Viewer.SimStatsSent.Last().StatsBlock[4].StatValue, Is.EqualTo(2f), "itself and the other avatar on open land");
            Assert.That(m_inside.Viewer.SimStatsSent.Last().StatsBlock[4].StatValue, Is.EqualTo(2f), "itself and its neighbour");
            Assert.That(m_outside.Viewer.SimStatsSent.Last().StatsBlock[0].StatID, Is.EqualTo(0u), "the rest of the packet is shared");
        }

        [Test]
        public void WhenNoAvatarIsHiddenTheStatisticsAreSentAsTheyAre()
        {
            m_world.SetSeeAvs(30f, 128f, true);
            foreach (PrivacyWorld.Avatar avatar in new[] { m_inside, m_neighbour, m_outside, m_otherOutside })
                avatar.Presence.RefreshPrivacy();
            SimStats stats = StatsWithAgents(4f);

            Call(m_world.Scene, "SendSimStatsPackets", stats);

            Assert.That(m_outside.Viewer.SimStatsSent.Last(), Is.SameAs(stats));
            Assert.That(m_inside.Viewer.SimStatsSent.Last(), Is.SameAs(stats));
        }
    }
}
