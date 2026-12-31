using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// ADR 0049 point 4, when visibility changes: an avatar that walks, flies or is carried across the edge of a closed parcel or the 50 m line, a teleport within the region, the land holder's toggle, a join and a
    /// subdivision, a terrain edit that moves the line. The viewers that may no longer see the avatar get one kill (not the permanent one) with its id and its attachments' ids, and its view forgets it; the viewers
    /// that may see it now get the whole avatar again (full update, appearance, animations, attachments), both ways. A closed parcel over the west 64 m of the region; "inside" stands on it, "outside" on the open
    /// rest. What each viewer was sent is read from <see cref="MockClientAPI.Wire"/>, in order.
    /// </summary>
    [TestFixture]
    public class ParcelPrivacyTransitionTests
    {
        private static readonly Vector3 InsideSpot = new Vector3(60f, 128f, 30f);
        private static readonly Vector3 OutsideSpot = new Vector3(70f, 128f, 30f);

        private PrivacyWorld m_world;

        [SetUp]
        public void SetUp()
        {
            m_world = new PrivacyWorld();
        }

        [TearDown]
        public void TearDown()
        {
            m_world.Dispose();
        }

        private void Close()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
        }

        /// <summary>What a viewer has been told once each of these avatars was introduced to the others that may see it, as a first meeting does; the recording is then cleared.</summary>
        private void Introduce(params PrivacyWorld.Avatar[] avatars)
        {
            foreach (PrivacyWorld.Avatar a in avatars)
                foreach (PrivacyWorld.Avatar b in avatars)
                    if (a != b)
                        a.Presence.SceneView.SendPresenceToUs(b.Presence);
            foreach (PrivacyWorld.Avatar a in avatars)
                Quiet(a);
        }

        private static void Quiet(PrivacyWorld.Avatar avatar)
        {
            MockClientAPI v = avatar.Viewer;
            lock (v.Wire) { v.Wire.Clear(); v.KillMessages.Clear(); }
            lock (v.AvatarDataSent) v.AvatarDataSent.Clear();
            lock (v.AvatarTersesSent) v.AvatarTersesSent.Clear();
            lock (v.AppearancesSent) v.AppearancesSent.Clear();
            lock (v.AnimationsSent) v.AnimationsSent.Clear();
            lock (v.PrimitivesSent) v.PrimitivesSent.Clear();
            lock (v.PrimitivesSentImmediately) v.PrimitivesSentImmediately.Clear();
            lock (v.PrimTersesSent) v.PrimTersesSent.Clear();
        }

        private static List<string> Kinds(PrivacyWorld.Avatar viewer, params uint[] ids)
        {
            return viewer.Viewer.WireOf(ids).Select(e => e.Kind).ToList();
        }

        private static bool WasSentAPrim(MockClientAPI viewer, SceneObjectPart part)
        {
            lock (viewer.PrimitivesSent)
                lock (viewer.PrimitivesSentImmediately)
                    lock (viewer.PrimTersesSent)
                        return viewer.PrimitivesSent.Contains(part) || viewer.PrimitivesSentImmediately.Contains(part) || viewer.PrimTersesSent.Contains(part);
        }

        private static int Kills(PrivacyWorld.Avatar viewer, uint localId)
        {
            return viewer.Viewer.WireOf(localId).Count(e => e.Kind == "Kill");
        }

        private static int AvatarDatas(PrivacyWorld.Avatar viewer, PrivacyWorld.Avatar of)
        {
            return viewer.Viewer.AvatarDataSentOf(of.Id);
        }

        private static List<UUID> AppearancesOf(PrivacyWorld.Avatar viewer)
        {
            lock (viewer.Viewer.AppearancesSent)
                return viewer.Viewer.AppearancesSent.ToList();
        }

        private static List<UUID> AnimatedAvatarsOf(PrivacyWorld.Avatar viewer)
        {
            lock (viewer.Viewer.AnimationsSent)
                return viewer.Viewer.AnimationsSent.Select(a => a.Avatar).ToList();
        }

        // ---- walking in: the last terse update outside, then the kill, and never a position inside

        [Test]
        public void WalkingIntoAClosedParcelIsTheLastTerseUpdateOutsideThenOneKillWithTheAttachmentsAndNeverAPositionInside()
        {
            Close();
            PrivacyWorld.Avatar walker = m_world.AddAvatar(new Vector3(90f, 128f, 30f), "Wanda Walker");
            PrivacyWorld.Avatar observer = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Olga Outside");
            SceneObjectGroup hat = m_world.Wear(walker, "Wanda's Hat");
            SceneObjectGroup scarf = m_world.Wear(walker, "Wanda's Scarf", 2);
            Introduce(walker, observer);

            m_world.MoveTo(walker, OutsideSpot);
            walker.Presence.SendTerseUpdateToAllClients();
            m_world.MoveTo(walker, InsideSpot);
            walker.Presence.SendTerseUpdateToAllClients();
            m_world.MoveTo(walker, InsideSpot + new Vector3(-3f, 0f, 0f));
            walker.Presence.SendTerseUpdateToAllClients();

            List<MockClientAPI.WireEvent> told = observer.Viewer.WireOf(walker.LocalId);
            Assert.That(told.Last().Kind, Is.EqualTo("Kill"), "the last update outside, then the kill, and nothing after it");
            Assert.That(told.Count(e => e.Kind == "Kill"), Is.EqualTo(1));
            Assert.That(told.Take(told.Count - 1).Select(e => e.Kind), Is.All.EqualTo("AvatarTerse"));
            Assert.That(told[0].Position.X, Is.GreaterThan(64f), "the update was of a position outside the parcel");
            Assert.That(observer.Viewer.AvatarTersesSent.All(t => t.Position.X > 64f), Is.True, "no position inside the parcel ever reaches a viewer outside");

            Assert.That(observer.Viewer.KillMessages, Has.Count.EqualTo(1), "one kill");
            (bool permanent, uint[] ids) = observer.Viewer.KillMessages[0];
            Assert.That(permanent, Is.False, "the non-permanent kill: a permanent one would refuse the avatar's updates for a while and keep it from being shown again");
            Assert.That(ids, Is.EquivalentTo(new[] { walker.LocalId, hat.RootPart.LocalId, scarf.RootPart.LocalId }), "the avatar's id and its attachments' prims");

            Assert.That(walker.Viewer.KillMessages, Has.Count.EqualTo(1), "and the reverse: the walker's viewer is told the observer is gone");
            Assert.That(walker.Viewer.KillMessages[0].LocalIds, Is.EquivalentTo(new[] { observer.LocalId }));
        }

        [Test]
        public void TheViewForgetsTheHiddenAvatarAndItsAttachmentsSoThatTheNextShowIsComplete()
        {
            Close();
            PrivacyWorld.Avatar walker = m_world.AddAvatar(OutsideSpot, "Wanda Walker");
            PrivacyWorld.Avatar observer = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Olga Outside");
            SceneObjectGroup hat = m_world.Wear(walker);
            Introduce(walker, observer);
            Assert.That(observer.Presence.SceneView.HasSentPart(hat.RootPart.LocalId), Is.True, "the first meeting sent the hat");
            SceneView view = (SceneView)observer.Presence.SceneView;
            List<UUID> inView = (List<UUID>)typeof(SceneView).GetField("m_presencesInView", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            Assert.That(inView, Does.Contain(walker.Id));

            m_world.MoveTo(walker, InsideSpot);

            Assert.That(inView, Does.Not.Contain(walker.Id), "the avatar leaves the view's set");
            Assert.That(observer.Presence.SceneView.HasSentPart(hat.RootPart.LocalId), Is.False, "its attachments' parts leave the table of what was sent");
        }

        [Test]
        public void UpdatesOfTheHiddenAvatarsAttachmentsQueuedInTheViewAreDropped()
        {
            Close();
            PrivacyWorld.Avatar walker = m_world.AddAvatar(OutsideSpot, "Wanda Walker");
            PrivacyWorld.Avatar observer = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Olga Outside");
            SceneObjectGroup hat = m_world.Wear(walker);
            Introduce(walker, observer);
            observer.Presence.SceneView.QueuePartForUpdate(hat.RootPart, PrimUpdateFlags.FullUpdate);
            SceneObjectGroup other = m_world.Wear(observer, "Olga's Hat");
            observer.Presence.SceneView.QueuePartForUpdate(other.RootPart, PrimUpdateFlags.FullUpdate);
            object queue = typeof(SceneView).GetField("m_partsUpdateQueue", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(observer.Presence.SceneView);
            PropertyInfo count = queue.GetType().GetProperty("Count");
            Assert.That((int)count.GetValue(queue), Is.EqualTo(2));

            m_world.MoveTo(walker, InsideSpot);

            Assert.That((int)count.GetValue(queue), Is.EqualTo(1), "the hat's update goes, the viewer's own stays");
        }

        [Test]
        public void ViewersOnTheSameSideOfTheEdgeAreNeverDisturbed()
        {
            Close();
            PrivacyWorld.Avatar walker = m_world.AddAvatar(InsideSpot, "Wanda Walker");
            PrivacyWorld.Avatar neighbour = m_world.AddAvatar(new Vector3(50f, 128f, 30f), "Nan Neighbour");
            PrivacyWorld.Avatar outside = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Olga Outside");
            PrivacyWorld.Avatar otherOutside = m_world.AddAvatar(new Vector3(110f, 128f, 30f), "Otto Outside");
            m_world.Wear(walker);
            Introduce(walker, neighbour);
            Introduce(outside, otherOutside);

            m_world.MoveTo(walker, new Vector3(40f, 100f, 30f));
            walker.Presence.SendTerseUpdateToAllClients();

            Assert.That(neighbour.Viewer.KillMessages, Is.Empty, "the same parcel: nothing is killed");
            Assert.That(Kinds(neighbour, walker.LocalId), Is.All.EqualTo("AvatarTerse"), "only terse updates, no second introduction and no kill");
            Assert.That(outside.Viewer.Wire, Is.Empty);
            Assert.That(otherOutside.Viewer.Wire, Is.Empty);
        }

        // ---- walking out: the whole avatar again, once, even straight after walking in

        [Test]
        public void WalkingOutShowsTheAvatarCompleteOnceEvenStraightAfterWalkingIn()
        {
            Close();
            PrivacyWorld.Avatar walker = m_world.AddAvatar(OutsideSpot, "Wanda Walker");
            PrivacyWorld.Avatar observer = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Olga Outside");
            SceneObjectGroup hat = m_world.Wear(walker);
            Introduce(walker, observer);

            m_world.MoveTo(walker, InsideSpot);
            Assert.That(Kills(observer, walker.LocalId), Is.EqualTo(1));
            Quiet(observer);
            Quiet(walker);
            m_world.MoveTo(walker, OutsideSpot);

            Assert.That(AvatarDatas(observer, walker), Is.EqualTo(1), "one full update, once");
            Assert.That(AppearancesOf(observer), Is.EqualTo(new[] { walker.Id }), "its appearance");
            Assert.That(AnimatedAvatarsOf(observer), Does.Contain(walker.Id), "its animations");
            Assert.That(WasSentAPrim(observer.Viewer, hat.RootPart), Is.True, "and its attachment");
            Assert.That(AvatarDatas(walker, observer), Is.EqualTo(1), "and the reverse: the walker's viewer is shown the observer");
            Assert.That(observer.Viewer.KillMessages.Concat(walker.Viewer.KillMessages).Any(k => k.Permanent), Is.False, "never a permanent kill");
        }

        [Test]
        public void AViewerThatMaySeeTheAvatarOnlyNowIsShownItWholeAtTheMomentItEnters()
        {
            Close();
            PrivacyWorld.Avatar walker = m_world.AddAvatar(OutsideSpot, "Wanda Walker");
            PrivacyWorld.Avatar neighbour = m_world.AddAvatar(new Vector3(50f, 128f, 30f), "Nan Neighbour");
            SceneObjectGroup hat = m_world.Wear(walker);
            Quiet(neighbour);
            Quiet(walker);

            m_world.MoveTo(walker, InsideSpot);

            Assert.That(AvatarDatas(neighbour, walker), Is.EqualTo(1), "the neighbour on the parcel sees the avatar that came in");
            Assert.That(AppearancesOf(neighbour), Does.Contain(walker.Id));
            Assert.That(WasSentAPrim(neighbour.Viewer, hat.RootPart), Is.True);
            Assert.That(AvatarDatas(walker, neighbour), Is.EqualTo(1), "and the reverse");
        }

        // ---- the options toggled by the land holder, at that moment

        [Test]
        public void TheLandHoldersToggleKillsAndShowsEveryPairAcrossTheEdgeAtOnceAndNoOtherPair()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: true);
            PrivacyWorld.Avatar inside = m_world.AddAvatar(InsideSpot, "Ina Inside");
            PrivacyWorld.Avatar neighbour = m_world.AddAvatar(new Vector3(50f, 128f, 30f), "Nan Neighbour");
            PrivacyWorld.Avatar outside = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Olga Outside");
            PrivacyWorld.Avatar otherOutside = m_world.AddAvatar(new Vector3(110f, 128f, 30f), "Otto Outside");
            SceneObjectGroup hat = m_world.Wear(inside);
            Introduce(inside, neighbour, outside, otherOutside);

            m_world.SetSeeAvs(60f, 128f, false);   // the owner closes the parcel: nothing else happens, no frame, no send

            Assert.That(Kills(outside, inside.LocalId), Is.EqualTo(1), "an outside viewer loses the avatars inside at once");
            Assert.That(Kills(outside, neighbour.LocalId), Is.EqualTo(1));
            Assert.That(Kills(otherOutside, inside.LocalId), Is.EqualTo(1));
            Assert.That(outside.Viewer.KillMessages.Any(k => k.LocalIds.Contains(hat.RootPart.LocalId)), Is.True, "with the attachments");
            Assert.That(Kills(inside, outside.LocalId), Is.EqualTo(1), "and an avatar inside loses the ones outside");
            Assert.That(Kills(inside, otherOutside.LocalId), Is.EqualTo(1));
            Assert.That(Kills(neighbour, outside.LocalId), Is.EqualTo(1));
            Assert.That(neighbour.Viewer.WireOf(inside.LocalId), Is.Empty, "the same parcel: nothing, no kill and no second show");
            Assert.That(Kills(outside, otherOutside.LocalId), Is.EqualTo(0), "two open avatars: nothing");
            Assert.That(otherOutside.Viewer.WireOf(outside.LocalId), Is.Empty);

            foreach (PrivacyWorld.Avatar a in new[] { inside, neighbour, outside, otherOutside })
                Quiet(a);
            m_world.SetSeeAvs(60f, 128f, true);

            Assert.That(AvatarDatas(outside, inside), Is.EqualTo(1), "the options opened again: each pair across the edge is shown, both ways");
            Assert.That(AvatarDatas(outside, neighbour), Is.EqualTo(1));
            Assert.That(AvatarDatas(inside, outside), Is.EqualTo(1));
            Assert.That(AvatarDatas(neighbour, otherOutside), Is.EqualTo(1));
            Assert.That(AppearancesOf(outside), Does.Contain(inside.Id));
            Assert.That(WasSentAPrim(outside.Viewer, hat.RootPart), Is.True);
            Assert.That(AvatarDatas(neighbour, inside), Is.EqualTo(0), "the pair that never changed is not shown again");
            Assert.That(AvatarDatas(otherOutside, outside), Is.EqualTo(0));
            Assert.That(outside.Viewer.KillMessages, Is.Empty);
        }

        [Test]
        public void ASubdivisionHidesTheAvatarsOfOneHalfFromTheOtherAndAJoinShowsThemAgain()
        {
            Close();
            PrivacyWorld.Avatar west = m_world.AddAvatar(new Vector3(10f, 128f, 30f), "Wes West");
            PrivacyWorld.Avatar east = m_world.AddAvatar(new Vector3(60f, 128f, 30f), "Eve East");
            PrivacyWorld.Avatar east2 = m_world.AddAvatar(new Vector3(50f, 128f, 30f), "Ed East");
            Introduce(west, east, east2);
            Halcyon.Region.CoreModules.World.Land.LandManagementModule land = m_world.Land;
            UUID owner = land.GetLandObject(10f, 128f).landData.OwnerID;

            typeof(Halcyon.Region.CoreModules.World.Land.LandManagementModule).GetMethod("subdivide", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(land, new object[] { 0, 0, 32, 256, owner });

            Assert.That(land.GetLandObject(10f, 128f), Is.Not.SameAs(land.GetLandObject(60f, 128f)), "the parcel was divided");
            Assert.That(Kills(west, east.LocalId), Is.EqualTo(1), "two halves of a closed parcel are two zones: the avatars of one half no longer see the other's");
            Assert.That(Kills(east, west.LocalId), Is.EqualTo(1));
            Assert.That(east2.Viewer.WireOf(east.LocalId), Is.Empty, "the same half: nothing");

            foreach (PrivacyWorld.Avatar a in new[] { west, east, east2 })
                Quiet(a);
            typeof(Halcyon.Region.CoreModules.World.Land.LandManagementModule).GetMethod("join", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(land, new object[] { 0, 0, 64, 256, owner });

            Assert.That(land.GetLandObject(10f, 128f), Is.SameAs(land.GetLandObject(60f, 128f)), "the halves were joined");
            Assert.That(AvatarDatas(west, east), Is.EqualTo(1), "one zone again: shown");
            Assert.That(AvatarDatas(east, west), Is.EqualTo(1));
            Assert.That(east2.Viewer.WireOf(east.LocalId), Is.Empty);
        }

        // ---- moves that are not a walk

        [Test]
        public void ATeleportIntoAClosedParcelIsAKillAndNoUpdateAtTheDestination()
        {
            Close();
            PrivacyWorld.Avatar traveller = m_world.AddAvatar(new Vector3(120f, 128f, 30f), "Tess Traveller");
            PrivacyWorld.Avatar observer = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Olga Outside");
            Introduce(traveller, observer);

            m_world.MoveTo(traveller, InsideSpot);   // the teleport sets the position, then the update that carries it is sent
            traveller.Presence.SendTerseUpdateToAllClients();

            Assert.That(Kinds(observer, traveller.LocalId), Is.EqualTo(new[] { "Kill" }), "the kill, and no update at the destination");
            Assert.That(observer.Viewer.AvatarDataSent, Is.Empty);
        }

        [Test]
        public void FlyingAboveTheLineShowsTheAvatarAndDroppingBelowItHidesAgain()
        {
            Close();
            PrivacyWorld.Avatar flier = m_world.AddAvatar(InsideSpot, "Fay Flier");
            PrivacyWorld.Avatar observer = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Olga Outside");
            Quiet(observer);

            m_world.MoveTo(flier, new Vector3(60f, 128f, PrivacyWorld.Line + 5f));
            Assert.That(AvatarDatas(observer, flier), Is.EqualTo(1), "above 50 m everyone is visible: shown at the line");
            Assert.That(AvatarDatas(flier, observer), Is.EqualTo(1));

            m_world.MoveTo(flier, new Vector3(60f, 128f, PrivacyWorld.Line - 5f));
            Assert.That(Kills(observer, flier.LocalId), Is.EqualTo(1), "below it: hidden");
            Assert.That(Kills(flier, observer.LocalId), Is.EqualTo(1));
        }

        [Test]
        public void ATerrainEditThatMovesTheLineHidesTheAvatarThatNowIsBelowIt()
        {
            Close();
            PrivacyWorld.Avatar flier = m_world.AddAvatar(new Vector3(60f, 128f, PrivacyWorld.Ground + 60f), "Fay Flier");
            PrivacyWorld.Avatar observer = m_world.AddAvatar(new Vector3(100f, 128f, PrivacyWorld.Ground + 60f), "Olga Outside");
            Introduce(flier, observer);

            double[,] raised = new double[256, 256];
            for (int i = 0; i < 256; i++)
                for (int j = 0; j < 256; j++)
                    raised[i, j] = PrivacyWorld.Ground + 30f;   // the line is now 30 m higher: 80 m, and the flier is 60 m above the old ground
            m_world.Scene.Heightmap = new TerrainChannel(raised);
            flier.Presence.RefreshPrivacy();   // the frame

            Assert.That(Kills(observer, flier.LocalId), Is.EqualTo(1));
        }

        [Test]
        public void ARiderWhoseVehicleCrossesTheLineIsKilledAndTheVehicleIsNot()
        {
            Close();
            SceneObjectPart seat = SceneUtil.RandomSOP("sled", 4242);
            seat.Shape.PCode = (byte)PCode.Prim;
            seat.GroupPosition = new Vector3(90f, 128f, 30f);
            SceneObjectGroup vehicle = new SceneObjectGroup(seat);
            m_world.Scene.AddNewSceneObject(vehicle, false);
            PrivacyWorld.Avatar rider = m_world.AddAvatar(new Vector3(90f, 128f, 30f), "Rex Rider");
            PrivacyWorld.Avatar observer = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Olga Outside");
            rider.Presence.SetAgentPositionInfo(false, new Vector3(0f, 0f, 0.5f), seat, seat.GetWorldPosition());
            Introduce(rider, observer);
            observer.Presence.SceneView.SendPartUpdate(seat, PrimUpdateFlags.FullUpdate);
            Quiet(observer);

            seat.GroupPosition = new Vector3(60f, 128f, 30f);   // the vehicle drives into the closed parcel
            rider.Presence.RefreshPrivacy();

            Assert.That(Kills(observer, rider.LocalId), Is.EqualTo(1), "the rider vanishes for the viewers outside");
            Assert.That(Kills(observer, seat.LocalId), Is.EqualTo(0), "the vehicle goes on, visible");
        }

        [Test]
        public void ARiderThatArrivesOnAClosedParcelIsNeverShownOutside()
        {
            Close();
            PrivacyWorld.Avatar observer = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Olga Outside");
            PrivacyWorld.Avatar rider = m_world.AddAvatar(InsideSpot, "Rex Rider");   // what a crossing makes: a root on the parcel, its zone looked at before anything is sent
            Quiet(observer);

            rider.Presence.SceneView.SendInitialFullUpdateToAllClients();
            rider.Presence.SendTerseUpdateToAllClients();
            rider.Presence.SendAnimPack();

            Assert.That(observer.Viewer.WireOf(rider.LocalId), Is.Empty);
            Assert.That(observer.Viewer.AvatarDataSent, Is.Empty);
            Assert.That(AnimatedAvatarsOf(observer), Does.Not.Contain(rider.Id));
        }

        // ---- the wire's order and the race

        [Test]
        public void ANeverPermanentKillMeansTheAvatarCanBeShownAgainAtOnceAfterEveryHide()
        {
            Close();
            PrivacyWorld.Avatar walker = m_world.AddAvatar(OutsideSpot, "Wanda Walker");
            PrivacyWorld.Avatar observer = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Olga Outside");
            Introduce(walker, observer);

            for (int i = 0; i < 5; i++)
            {
                m_world.MoveTo(walker, InsideSpot);
                m_world.MoveTo(walker, OutsideSpot);
            }

            Assert.That(Kills(observer, walker.LocalId), Is.EqualTo(5), string.Join(",", Kinds(observer, walker.LocalId)));
            Assert.That(AvatarDatas(observer, walker), Is.EqualTo(5), "each time it came out it was shown again");
            Assert.That(observer.Viewer.KillMessages.Any(k => k.Permanent), Is.False);
            Assert.That(Kinds(observer, walker.LocalId).Last(), Is.EqualTo("AvatarData"));
        }

        [Test]
        public void AnUpdateOfTheHiddenAvatarThatRacesTheKillNeverEndsUpAfterIt()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: true);
            PrivacyWorld.Avatar inside = m_world.AddAvatar(InsideSpot, "Ina Inside");
            PrivacyWorld.Avatar observer = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Olga Outside");
            Introduce(inside, observer);

            for (int round = 0; round < 60; round++)
            {
                bool close = round % 2 == 0;
                using CancellationTokenSource stop = new CancellationTokenSource();
                Task sender = Task.Run(() =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        inside.Presence.SendTerseUpdateToAllClients();
                        observer.Presence.SceneView.SendPresenceToUs(inside.Presence);   // the draw distance's introduction, which races the kill
                    }
                });
                Thread.Sleep(2);
                m_world.SetSeeAvs(60f, 128f, !close);
                Thread.Sleep(2);
                stop.Cancel();
                sender.Wait();

                List<MockClientAPI.WireEvent> told = observer.Viewer.WireOf(inside.LocalId);
                string last = told.Count == 0 ? null : told[told.Count - 1].Kind;
                if (close)
                    Assert.That(last, Is.EqualTo("Kill"), "round " + round + ": the parcel is closed, so nothing about the avatar may follow the kill");
                else
                    Assert.That(last, Is.Not.EqualTo("Kill"), "round " + round + ": the parcel is open, so the avatar was shown again");
            }
        }

        // ---- the draw distance and a show that follows a change of zone

        [TestCase(false, 0)]
        [TestCase(true, 1)]
        public void AnAvatarThatMayBeSeenAgainBeyondTheDrawDistanceIsShownOnlyWhenItIsABotAsBotsAreShownToEveryone(bool bot, int shown)
        {
            Close();
            PrivacyWorld.Avatar observer = m_world.AddAvatar(new Vector3(250f, 250f, 30f), "observer");
            PrivacyWorld.Avatar walker = m_world.AddAvatar(InsideSpot, "walker");
            walker.Presence.IsBot = bot;
            observer.Presence.SetCameraFrame(observer.Presence.AbsolutePosition, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);   // the camera is at the avatar (it is at the origin until the viewer says)
            ((SceneView)observer.Presence.SceneView).UseCulling = true;   // the draw distance (256 m, the whole region and more at its corners) decides what an ordinary avatar is shown
            Assert.That(AvatarDatas(observer, walker), Is.EqualTo(0), "setup: the walker is hidden on the closed parcel");

            m_world.MoveTo(walker, new Vector3(70f, 5f, 30f));   // open land, 304 m from the observer in the far corner: its zone is the observer's now

            Assert.That(AvatarDatas(observer, walker), Is.EqualTo(shown), bot
                ? "a bot is shown to every viewer that may see it, as it is when it arrives (it never triggers a culling pass, so the draw distance would never show it)"
                : "an ordinary avatar beyond the draw distance is left to the culling pass, as before");
        }
    }
}
