using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>Brief 63d stage A: the debug line of the first thing a crossed object's script does in the region it entered is written once, and for an object that crossed only.</summary>
    [TestFixture]
    public sealed class CrossedFirstTests
    {
        private static SceneObjectGroup Group()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(1f, 1f, 1f);
            return new SceneObjectGroup(new SceneObjectPart(UUID.Random(), shape, new Vector3(10f, 10f, 30f), Quaternion.Identity, Vector3.Zero, false));
        }

        [Test]
        public void AnObjectThatDidNotCrossIsNeverFirst()
        {
            SceneObjectGroup group = Group();

            Assert.That(group.FromCrossing, Is.False);
            Assert.That(group.IsFirstSinceCrossing(SceneObjectGroup.CrossedFirstMoveToTarget), Is.False);
        }

        [Test]
        public void ACrossedObjectIsFirstOnceForEachThing()
        {
            SceneObjectGroup group = Group();
            group.TimeReceived = 1;

            Assert.That(group.IsFirstSinceCrossing(SceneObjectGroup.CrossedFirstMoveToTarget), Is.True);
            Assert.That(group.IsFirstSinceCrossing(SceneObjectGroup.CrossedFirstMoveToTarget), Is.False);
            Assert.That(group.IsFirstSinceCrossing(2), Is.True, "another thing has its own first");
            Assert.That(group.IsFirstSinceCrossing(2), Is.False);
        }
    }
}
