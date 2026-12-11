using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// A move target that a script sets after its object's physics was suspended for a crossing (brief 123 item A5, stage C7). The suspend puts the target it holds into the region entered's frame (a target past the line
    /// wraps by the region's size), and the object's properties are serialized for the message a moment later: a script that runs in between (the ride platform's sets its target every 0.1 s) sets a target in the frame of
    /// the region left, which nothing wrapped, so the region entered pulled the object towards a place 256 m away at the speed the target's tau gives (873 m/s at tau 0.3, clamped by the engine to 500) and threw
    /// the platform and its rider (docs/crossings.md, "A rider whose viewer is late goes with its ride", the instrumented runs: the second step after the arrival, 5 crossings of 24).
    /// </summary>
    public partial class JoltPrimTests
    {
        private JoltPrim AHoldingDeck(float x)
        {
            JoltPrim deck = AddBox(new Vector3(x, 80f, Ground + 5f), new Vector3(2f, 2f, 0.4f), JoltScene.AddPrimShapeFlags.Physical, Material.WOOD);
            deck.Uuid = UUID.Random();
            deck.Buoyancy = 1.0f;
            deck.LockAngularMotion(new Vector3(1f, 1f, 1f));
            deck.SetMoveToTarget(new Vector3(x, 80f, Ground + 5f), 0.3f);
            Seconds(0.2f);
            return deck;
        }

        [TestCase(255f, 263f, 7f, "east")]
        [TestCase(1f, -3f, 253f, "west")]
        public void AMoveTargetSetAfterTheSuspendForACrossingIsInTheFrameOfTheRegionEntered(float from, float target, float wrapped, string way)
        {
            JoltPrim deck = AHoldingDeck(from);
            deck.SuspendPhysicsSync();

            deck.SetMoveToTarget(new Vector3(target, 80f, Ground + 5f), 0.3f);

            Assert.That(deck.JoltProperties.MoveTarget.X, Is.EqualTo(wrapped).Within(0.01f), "a target set after the suspend, going " + way + ", is wrapped as the one the suspend found is");
            Assert.That(deck.JoltProperties.MoveTarget.Y, Is.EqualTo(80f).Within(0.01f), "and only along the axis that crosses");
        }

        [Test]
        public void AMoveTargetSetBeforeTheSuspendIsWrappedByTheSuspendAsBefore()
        {
            JoltPrim deck = AHoldingDeck(255f);
            deck.SetMoveToTarget(new Vector3(263f, 80f, Ground + 5f), 0.3f);

            deck.SuspendPhysicsSync();

            Assert.That(deck.JoltProperties.MoveTarget.X, Is.EqualTo(7f).Within(0.01f));
        }

        [Test]
        public void AMoveTargetSetWhileThePhysicsRunsIsLeftAsTheScriptGaveIt()
        {
            JoltPrim deck = AHoldingDeck(255f);

            deck.SetMoveToTarget(new Vector3(263f, 80f, Ground + 5f), 0.3f);

            Assert.That(deck.JoltProperties.MoveTarget.X, Is.EqualTo(263f).Within(0.01f), "a target past the line is a script's own business while nothing crosses");
        }

        [Test]
        public void ATargetSetAfterTheResumeOfASuspendThatCrossedNothingIsLeftAsTheScriptGaveIt()
        {
            JoltPrim deck = AHoldingDeck(255f);
            deck.SuspendPhysicsSync();
            deck.SetMoveToTarget(new Vector3(263f, 80f, Ground + 5f), 0.3f);
            deck.ResumePhysicsSync(false);

            deck.SetMoveToTarget(new Vector3(263f, 80f, Ground + 5f), 0.3f);

            Assert.That(deck.JoltProperties.MoveTarget.X, Is.EqualTo(263f).Within(0.01f), "the crossing that did not happen: the next call is the script's again, untouched");
        }
    }
}
