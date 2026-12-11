using Halcyon.Physics;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What the last update of an object that a crossing suspends carries as its velocity (ADR 0050 point 13, handoff brief 63d-c stage C6 item 1). The viewer moves the object on from that update by that velocity
    /// for the 100 ms or so until the region entered sends its own; a platform held by a script's move target was seen to send a velocity from the suspend that was not its own (0.8 m/s for a platform going at 2,
    /// sideways and upwards). A body held by a move target reports the pace it covered over the last tenth of a second, whatever the last step read; one held by none is reported as it always was. A real scene and
    /// physics, stepped by the test.
    /// </summary>
    [TestFixture]
    public class CrossingLastUpdateVelocityTests : RideRig
    {
        private SceneObjectGroup MakePlatform()
        {
            SceneObjectGroup deck = MakeDeck(new Vector3(100f, 100f, GroundAt(100, 100) + 3f), new Vector3(12f, 8f, 0.5f));
            Seconds(0.3f);
            Release(deck);
            deck.RootPart.PhysActor.Buoyancy = 1.0f;
            return deck;
        }

        /// <summary>The script of the harness's platform: a carrot two seconds' travel ahead, set ten times a second (every seventh step here, a tenth of a second).</summary>
        private float RunThePlatform(SceneObjectGroup deck, int steps, int offset = 0)
        {
            JoltPrim body = deck.RootPart.PhysActor;
            float z = body.Position.Z;
            float startX = 0f, startTime = 0f;
            for (int i = 0; i < steps; i++)
            {
                if ((i + offset) % 7 == 0)
                    body.SetMoveToTarget(new Vector3(body.Position.X + 4f, body.Position.Y, z), 2.0f);
                Step(1);
                if (i == steps - 36) { startX = body.Position.X; startTime = i; }
            }
            return (body.Position.X - startX) / ((steps - 1 - startTime) * JoltScene.TIMESTEP_IN_SECONDS);
        }

        private Vector3 LastUpdateVelocity(SceneObjectGroup deck)
        {
            deck.RootPart.GatherTerseUpdate(out Vector3 _, out Quaternion _, out Vector3 velocity, out Vector3 _, out Vector3 _);
            return velocity;
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        [TestCase(5)]
        [TestCase(6)]
        public void APlatformBumpedInTheStepItWasSuspendedInReportsThePaceItWasGoingAtNotTheBump(int phase)
        {
            SceneObjectGroup deck = MakePlatform();
            float cruise = RunThePlatform(deck, 70 + phase);
            Assert.That(cruise, Is.GreaterThan(1.5f), "the setup: the platform is on its way");

            // a contact in the step the crossing began (the border, a rider's foot): the body's velocity is knocked off its pace for that step
            deck.RootPart.PhysActor.SetVelocity(new Vector3(0.7f, -0.4f, 0.7f), false);
            Step(1);
            Assert.That(deck.StartTransit(), Is.True);
            Step(4);

            Vector3 reported = LastUpdateVelocity(deck);
            Assert.That(reported.X, Is.EqualTo(cruise).Within(0.12f), "along its way: the pace over the last tenth of a second (" + cruise + "), whatever the step read; it read 0.7");
            Assert.That(reported.Y, Is.EqualTo(0f).Within(0.12f), "not sideways");
            Assert.That(reported.Z, Is.EqualTo(0f).Within(0.12f), "not upwards");
        }

        [Test]
        public void ABodyThatHasNoMoveTargetIsReportedAsItsLastStepReadIt()
        {
            SceneObjectGroup deck = MakeDeck(new Vector3(100f, 100f, GroundAt(100, 100) + 3f), new Vector3(12f, 8f, 0.5f));
            Drive(deck, new Vector3(2f, 0f, 0f));
            Seconds(1f);
            Drive(deck, new Vector3(0.7f, -0.4f, 0.7f));
            Step(1);
            Vector3 lastRead = LastUpdateVelocity(deck);
            Assert.That(lastRead.X, Is.GreaterThan(0.3f).And.LessThan(1.2f), "the setup: the step read the bump, not the 2 m/s it was going at");
            Assert.That(deck.StartTransit(), Is.True);
            Step(4);

            Assert.That(LastUpdateVelocity(deck), Is.EqualTo(lastRead), "what the last step read, as it always was: nothing holds it by a target, so there is no pace to prefer");
        }

        [Test]
        public void ATargetThatWasJustSetIsNoPaceYet()
        {
            SceneObjectGroup deck = MakePlatform();
            deck.RootPart.PhysActor.SetMoveToTarget(new Vector3(104f, 100f, deck.RootPart.PhysActor.Position.Z), 2.0f);
            Step(3);
            deck.RootPart.PhysActor.SetVelocity(new Vector3(0.7f, -0.4f, 0.7f), false);
            Step(1);
            Assert.That(deck.StartTransit(), Is.True);
            Step(3);

            Assert.That(LastUpdateVelocity(deck).X, Is.EqualTo(0.7f).Within(0.1f), "fewer steps than a tenth of a second held: the last step's reading, as before");
        }
    }
}
