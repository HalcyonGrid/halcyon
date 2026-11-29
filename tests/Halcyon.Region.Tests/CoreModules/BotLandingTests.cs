using Halcyon.Region.CoreModules.Agent.BotManager;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// A bot has no viewer to land it (brief 79d review, ADR physics/0008 item 8): the character no longer ends flight on a touch, so a bot that stops on the ground stops flying.
    /// </summary>
    [TestFixture]
    public class BotLandingTests
    {
        [TestCase(true, false, true)]
        [TestCase(true, true, false)]
        [TestCase(false, true, false)]
        [TestCase(false, false, false)]
        public void ABotThatStopsOnTheGroundStopsFlying(bool wasFlying, bool touchingGround, bool keepsFlying)
        {
            Assert.That(MovementAction.KeepsFlyingWhenStopped(wasFlying, touchingGround), Is.EqualTo(keepsFlying));
        }
    }
}
