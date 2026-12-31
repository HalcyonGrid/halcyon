using Halcyon.Region.Framework.AvatarTransit;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>An avatar that crosses on foot rides on no prim: the transit of it must say so and not fail (the crossing's forwarding window is chosen by it, after the child update).</summary>
    [TestFixture]
    public class CrossingOnFootTransitTests
    {
        [Test]
        public void AnAvatarCrossingOnFootIsNotARideAndAskingSoDoesNotThrow()
        {
            InTransitAvatar onFoot = new InTransitAvatar(null, new TransitArguments { UserId = UUID.Random(), Type = TransitType.OutboundCrossing }, null);

            Assert.That(() => onFoot.IsRide, Throws.Nothing);
            Assert.That(onFoot.IsRide, Is.False);
        }
    }
}
