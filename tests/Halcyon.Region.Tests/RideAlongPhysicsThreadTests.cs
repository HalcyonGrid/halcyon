using System;
using System.Collections.Generic;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A ride's crossing begins on the physics thread (the sync of the ride's body), and the standing riders are recorded there (ADR 0050 point 6 item 1): that must never wait on a service. What the copy's evaluation needs of
    /// an avatar (its account class, its groups) is read on the scene thread ahead of time (the presence's WarmAccessFacts); on the physics thread a fact that is not known answers "not taken" and no service is called.
    /// </summary>
    [TestFixture]
    public class RideAlongPhysicsThreadTests : RideAlongRig
    {
        private TestCommunicationsManager Comms { get { return (TestCommunicationsManager)Scene.CommsManager; } }

        /// <summary>The riders the deck takes along, collected as the crossing's start collects them: in a command of the physics thread.</summary>
        private List<StandingRider> CollectOnThePhysicsThread()
        {
            List<StandingRider> found = null;
            Exception failure = null;
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                Physics.QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                {
                    try { found = Collect(); }
                    catch (Exception e) { failure = e; }
                    done.Set();
                }));
                Assert.That(done.Wait(30000), Is.True, "the command did not run");
            }
            Assert.That(failure, Is.Null);
            return found;
        }

        private ScenePresence PlusRiderOnARegionForPlusOnly()
        {
            WithNeighbourToTheEast(east => east.RestrictToPlusAccounts());
            MakeTheDeck();
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            Holder.SetProfile(client.AgentId, "plus");
            return StandOnTheDeck(1f, client: client);
        }

        [Test]
        public void TheCrossingsStartAsksNoServiceAndAnAvatarWhoseFactsAreNotKnownIsNotTaken()
        {
            ScenePresence rider = PlusRiderOnARegionForPlusOnly();
            int before = Comms.ProfileCalls;

            List<StandingRider> riders = CollectOnThePhysicsThread();

            Assert.That(Comms.ProfileCalls, Is.EqualTo(before), "no user service call on the physics thread");
            Assert.That(riders, Is.Empty, "a fact that is not known answers: not taken (the rider crosses on its own, and the gate decides)");
        }

        [Test]
        public void TheFactsAreReadOnTheSceneThreadAndThenTheRiderIsTakenWithNoServiceCallOnThePhysicsThread()
        {
            ScenePresence rider = PlusRiderOnARegionForPlusOnly();
            int beforeTheHeartbeat = Comms.ProfileCalls;

            rider.Update();   // the scene's heartbeat, the thread the facts are read on

            Assert.That(Comms.ProfileCalls, Is.GreaterThan(beforeTheHeartbeat), "the setup: the heartbeat read the account class");
            int before = Comms.ProfileCalls;

            List<StandingRider> riders = CollectOnThePhysicsThread();

            Assert.That(Comms.ProfileCalls, Is.EqualTo(before), "none on the physics thread");
            Assert.That(riders, Has.Count.EqualTo(1), "the account class is Plus and the neighbour is for Plus accounts: taken");
        }

        [Test]
        public void TheFactsAreReadAgainWhenTheirTimeIsUp()
        {
            ScenePresence rider = PlusRiderOnARegionForPlusOnly();
            rider.Update();
            int first = Comms.ProfileCalls;

            rider.Update();
            Assert.That(Comms.ProfileCalls, Is.EqualTo(first), "read once, not on every heartbeat");

            AdvanceRideClock(60000);   // a minute: far beyond how long a fact is kept
            Holder.SetProfile(rider.UUID, "");   // its account is no longer Plus
            rider.Update();

            Assert.That(Comms.ProfileCalls, Is.GreaterThan(first), "read again");
            Assert.That(CollectOnThePhysicsThread(), Is.Empty, "and what it says now decides");
        }
    }
}
