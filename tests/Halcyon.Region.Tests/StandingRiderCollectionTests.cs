using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Which standing riders go along with their ride (ADR 0050 point 6, items 1 to 3, and the lock of point 8; handoff brief 63d-c stage C5): every avatar that rides the link set, within the reach of the line, whom the copy of
    /// the region entered lets in over the edge cell it will come in at, who is no bot, can leave now, and has not been refused by that neighbour's gate lately. The place on the ride and the velocities are recorded before
    /// anything is suspended; the ride and its riders are suspended in one physics command; the avatar's own border check returns while the ride-along lasts. A real scene, two regions in one process, real characters, the
    /// physics stepped by the test. A rider that is left out is asserted with the same rider taken in the arrangement without the cause, so that a collection that takes nobody does not pass.
    /// </summary>
    [TestFixture]
    public class StandingRiderCollectionTests : RideAlongRig
    {
        [Test]
        public void ARiderOnTheRideWithinTheReachOfTheLineIsTakenWithItsPlaceAndVelocities()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            ScenePresence rider = StandOnTheDeck(east: 1f);

            List<StandingRider> taken = Collect();

            Assert.That(taken, Has.Count.EqualTo(1));
            StandingRider record = taken[0];
            Assert.That(record.Presence, Is.SameAs(rider));
            Assert.That(record.Group, Is.EqualTo(Deck.UUID), "the ride is the link set, by its root");
            Assert.That(record.Destination, Is.EqualTo(Neighbour.Handle));
            Vector3 expected = PlaceOn(Deck, rider.PhysicsActor.Position);
            Assert.That(record.Place.X, Is.EqualTo(expected.X).Within(0.01f), "where on the ride it stands, in the frame of the root");
            Assert.That(record.Place.Y, Is.EqualTo(expected.Y).Within(0.01f));
            Assert.That(record.Place.Z, Is.EqualTo(expected.Z).Within(0.01f));
            Assert.That(record.Position.X, Is.EqualTo(rider.PhysicsActor.Position.X).Within(0.01f), "and where, in this region");
        }

        [Test]
        public void ARiderMovingWithTheRideCarriesItsVelocitiesInTheRecord()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            ScenePresence rider = StandOnTheDeck(east: 1f);
            Drive(Deck, new Vector3(4f, 0f, 0f));
            Seconds(0.5f);   // 2 m on: the rider is carried towards the line

            List<StandingRider> taken = Collect();

            Assert.That(taken, Has.Count.EqualTo(1));
            Assert.That(taken[0].Velocity.X, Is.EqualTo(4f).Within(0.5f), "its whole velocity is the deck's");
            Assert.That(taken[0].FloorVelocity.X, Is.EqualTo(4f).Within(0.5f), "of which the floor's share is all");
            Assert.That(taken[0].OwnVelocity.X, Is.EqualTo(rider.PhysicsActor.CrossingOwnVelocity.X).Within(0.01f));
        }

        [Test]
        public void ARiderFartherFromTheLineThanTheReachIsNotTaken()
        {
            WithNeighbourToTheEast();
            MakeTheDeck(length: 24f);   // 241 to 265: the root at 253 is inside, the line at 256
            ScenePresence near = StandOnTheDeck(east: 1f);
            ScenePresence far = StandOnTheDeck(east: -9f, north: 1.5f);   // 244, 12 m behind the line

            List<StandingRider> taken = Collect();

            Assert.That(taken, Has.Count.EqualTo(1), "only the rider within 4 m of the line");
            Assert.That(taken[0].Presence, Is.SameAs(near));
            Assert.That(taken, Has.None.Matches<StandingRider>(r => r.Presence == far));
        }

        [Test]
        public void ARiderTheCopyOfTheRegionEnteredRefusesIsNotTakenAndTheOneItAllowsIs()
        {
            MockClientAPI banned = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            WithNeighbourToTheEast(east => east.Band.landData.SetAccessEntry(banned.AgentId, AccessList.Ban, default(DateTime)));   // the parcel at its west edge bans this avatar
            MakeTheDeck();
            ScenePresence allowed = StandOnTheDeck(east: 1f);
            ScenePresence refused = StandOnTheDeck(east: 0f, north: 1.5f, client: banned);

            List<StandingRider> taken = Collect();

            Assert.That(taken, Has.Count.EqualTo(1), "the banned rider is left out, the other goes");
            Assert.That(taken[0].Presence, Is.SameAs(allowed));
            Assert.That(refused.RideAlongInProgress, Is.Null);
        }

        [Test]
        public void WithNoCopyOfTheRegionEnteredNobodyRidesAlong()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            StandOnTheDeck(east: 1f);
            Assert.That(Collect(), Has.Count.EqualTo(1), "the setup: with the copy, the rider is taken");

            Scene.AccessCopies.Drop(Neighbour.Handle);

            Assert.That(Collect(), Is.Empty, "no copy is refused: each crosses by its own position, as in 10.0");
        }

        [Test]
        public void ABotIsNotTakenAndAnAvatarThatCannotLeaveYetIsNot()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            ScenePresence bot = StandOnTheDeck(east: 1f);
            ScenePresence early = StandOnTheDeck(east: 0f, north: 1.5f);
            Assert.That(Collect(), Has.Count.EqualTo(2), "the setup");

            bot.IsBot = true;
            early.AgentInRegion = AgentInRegionFlags.None;

            Assert.That(Collect(), Is.Empty, "a bot never crosses; one that has not been established here cannot leave");
        }

        [Test]
        public void ARiderInATransitOfItsOwnIsNotTaken()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            ScenePresence rider = StandOnTheDeck(east: 1f);
            Assert.That(Collect(), Has.Count.EqualTo(1), "the setup");

            ControlsTestKit.PutInTransit(Scene, rider.UUID);

            Assert.That(Collect(), Is.Empty, "an avatar has one transit at a time and the first wins (ADR 0050 point 8): the ride does not wait for it");
        }

        [Test]
        public void ARiderThatRidesNothingIsNotTaken()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            ScenePresence rider = StandOnTheDeck(east: 1f);
            Assert.That(Collect(), Has.Count.EqualTo(1), "the setup");

            rider.PhysicsActor.Flying = true;   // flying, an avatar rides nothing

            Assert.That(Collect(), Is.Empty);
        }

        [Test]
        public void ARiderOnAChildPrimOfTheLinkSetRidesTheLinkSet()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            ScenePresence rider = StandOnTheDeck(east: 1f);
            Assert.That(rider.RidingGroupId, Is.EqualTo(Deck.RootPart.UUID), "the ride is named by the link set's root, whichever prim holds the feet");

            List<StandingRider> taken = Collect();

            Assert.That(taken, Has.Count.EqualTo(1));
            Assert.That(taken[0].Group, Is.EqualTo(Deck.RootPart.UUID));
        }

        [Test]
        public void TheRidesTurnIsInThePlaceOfTheRecord()
        {
            WithNeighbourToTheEast();
            MakeTheDeck(rotation: Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(Math.PI / 2)));   // turned a quarter: its 8 m run north and south, 253 +- 3 east and west
            ScenePresence rider = StandOnTheDeck(east: 2f, north: 0f);

            List<StandingRider> taken = Collect();

            Assert.That(taken, Has.Count.EqualTo(1));
            Vector3 place = taken[0].Place;
            Assert.That(PointOn(Deck, place).X, Is.EqualTo(rider.PhysicsActor.Position.X).Within(0.02f), "the place, turned by the ride's pose now, is where the rider stands");
            Assert.That(Math.Abs(place.Y), Is.EqualTo(2f).Within(0.1f), "in the frame of the turned root the 2 m east is along its y");
        }

        // ---- the refusal memory

        [Test]
        public void AGateRefusalIsRememberedForTenSecondsAndThenForgotten()
        {
            long now = 5000;
            AccessCopies copies = new AccessCopies { Clock = () => now };
            RideAlongRefusals refusals = new RideAlongRefusals(copies);
            UUID avatar = UUID.Random();

            refusals.Remember(avatar, 777UL);

            Assert.That(refusals.IsRefused(avatar, 777UL), Is.True, "remembered at once");
            Assert.That(refusals.IsRefused(UUID.Random(), 777UL), Is.False, "of that avatar only");
            Assert.That(refusals.IsRefused(avatar, 778UL), Is.False, "and towards that neighbour only");
            now += AccessCopy.RefusalMemorySeconds * 1000L - 1;
            Assert.That(refusals.IsRefused(avatar, 777UL), Is.True, "still, just before the ten seconds are up");
            now += 1;
            Assert.That(refusals.IsRefused(avatar, 777UL), Is.False, "forgotten at ten seconds");
        }

        [Test]
        public void ARefusalIsForgottenWhenTheCopyOfThatNeighbourHasANewVersion()
        {
            WithNeighbourToTheEast();
            UUID avatar = UUID.Random();
            Scene.RideRefusals.Remember(avatar, Neighbour.Handle);
            Assert.That(Scene.RideRefusals.IsRefused(avatar, Neighbour.Handle), Is.True, "the setup");

            Scene.AccessCopies.Set(Neighbour.Handle, Neighbour.Scene.BuildAccessSnapshot(-1, 0, sequence: 2));   // the push that the held-back one was: a new version

            Assert.That(Scene.RideRefusals.IsRefused(avatar, Neighbour.Handle), Is.False, "the refusal was of the old copy");
        }

        [Test]
        public void ARiderTheGateRefusedLatelyIsNotTakenAndIsAgainWhenTheMemoryEnds()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            ScenePresence rider = StandOnTheDeck(east: 1f);
            long now = 9000;
            Scene.AccessCopies.Clock = () => now;
            HoldTheNeighboursCopy();
            Assert.That(Collect(), Has.Count.EqualTo(1), "the setup");

            Scene.RideRefusals.Remember(rider.UUID, Neighbour.Handle);
            Assert.That(Collect(), Is.Empty, "no ride-along towards that neighbour");

            now += AccessCopy.RefusalMemorySeconds * 1000L;
            HoldTheNeighboursCopy();   // the copy is confirmed again (a version check): the same version
            Assert.That(Collect(), Has.Count.EqualTo(1), "and goes again once the ten seconds are over");
        }

        // ---- the suspension, and the lock

        [Test]
        public void TheRideAndItsRidersAreSuspendedInOneCommand()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            ScenePresence rider = StandOnTheDeck(east: 1f);
            List<StandingRider> taken = Collect();
            Assert.That(taken, Has.Count.EqualTo(1), "the setup");
            long before = Physics.QueuedCommandCount;

            bool started = Deck.StartTransit(taken);
            long queued = Physics.QueuedCommandCount - before;
            Step(1);

            Assert.That(started, Is.True);
            Assert.That(queued, Is.EqualTo(1), "one command suspends the ride and its riders, so that no step runs with one suspended and the other not");
            Assert.That(rider.PhysicsActor.IsSuspended, Is.True);
            Assert.That(Deck.RidersAlong, Has.Count.EqualTo(1));
            Assert.That(rider.RideAlongInProgress, Is.SameAs(taken[0]), "the avatar holds the record: it is in the ride-along");
            Assert.That(taken[0].SuspendedAt, Is.Not.EqualTo(0), "and when its physics was told to stop is recorded");
        }

        [Test]
        public void AnObjectWithNoRidersIsSuspendedAsEver()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            long before = Physics.QueuedCommandCount;

            bool started = Deck.StartTransit(new List<StandingRider>());

            Assert.That(started, Is.True);
            Assert.That(Physics.QueuedCommandCount - before, Is.EqualTo(1));
            Assert.That(Deck.RidersAlong, Is.Empty);
        }

        [Test]
        public void ARideThatDoesNotCrossResumesItsRidersWithItInOneCommandAndEndsTheLock()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            ScenePresence rider = StandOnTheDeck(east: 1f);
            List<StandingRider> taken = Collect();
            Deck.StartTransit(taken);
            Step(1);
            Assert.That(rider.PhysicsActor.IsSuspended, Is.True, "the setup");
            long before = Physics.QueuedCommandCount;

            Deck.EndTransit(false);
            long queued = Physics.QueuedCommandCount - before;
            Step(1);

            Assert.That(queued, Is.EqualTo(1), "the ride and its riders are resumed in one command");
            Assert.That(rider.PhysicsActor.IsSuspended, Is.False);
            Assert.That(rider.RideAlongInProgress, Is.Null, "its own position rule applies again");
            Assert.That(Deck.RidersAlong, Is.Empty);
        }

        [Test]
        public void WhileTheRideAlongLastsTheAvatarsOwnBorderCheckReturns()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            ScenePresence rider = StandOnTheDeck(east: 1f);
            rider.PhysicsActor.Position = new Vector3(260.5f, Y, DeckTop + 1.25f);   // past the line, and 7 m east of the root: beyond the reach, where its own position would cross (as the tests of a rider outside show)
            Step(2);
            rider.BeginRideAlong(new StandingRider { Presence = rider, Character = rider.PhysicsActor, Group = Deck.UUID, Destination = Neighbour.Handle });

            rider.Update();

            Assert.That(rider.CrossingsStartedByPosition, Is.EqualTo(0), "a ride-along in progress makes the border check return, as any transit does");
        }

        [Test]
        public void TheMessageOfARiderNamesItsRideAndPlaceAsRecordedAfterTheRideHasLeftTheScene()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            ScenePresence rider = StandOnTheDeck(east: 1f);
            Drive(Deck, new Vector3(4f, 0f, 0f));
            Seconds(0.5f);
            List<StandingRider> taken = Collect();
            Assert.That(taken, Has.Count.EqualTo(1), "the setup");
            Deck.StartTransit(taken);
            Scene.DeleteSceneObject(Deck, true);   // the ride is out of the scene when the avatar's message is made

            AgentData message = new AgentData();
            rider.CopyToForRootAgent(message);

            Assert.That(message.StandingOnGroup, Is.EqualTo(Deck.UUID), "field 45");
            Assert.That(message.StandingOffset, Is.EqualTo(taken[0].Place), "field 46: the place of the record, not of a ride that is gone");
            Assert.That(message.FloorVelocity, Is.EqualTo(taken[0].FloorVelocity), "field 48");
            Assert.That(message.OwnVelocity, Is.EqualTo(taken[0].OwnVelocity), "field 47");
            Assert.That(message.Velocity, Is.EqualTo(taken[0].Velocity), "field 6: the whole velocity as recorded");
            Assert.That(message.SatOnGroup, Is.EqualTo(UUID.Zero), "it is not seated");
            Assert.That(message.SatOnPrim, Is.EqualTo(UUID.Zero));
        }
    }
}
