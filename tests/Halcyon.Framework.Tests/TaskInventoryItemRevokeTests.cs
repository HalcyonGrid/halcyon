using Halcyon.Framework;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The one way a single runtime permission is taken from a script's grant by the avatar's own act (<c>TaskInventoryItem.RevokePermissions</c>): the avatar's viewer revoking it. The bit of
    /// <c>HAL_PERMISSION_FORCE_SIT</c> (0x20000) is cleared like every other, and only by the avatar that granted it.
    /// </summary>
    [TestFixture]
    public class TaskInventoryItemRevokeTests
    {
        private const int ForceSit = 0x20000, TriggerAnimation = 0x10;

        [Test]
        public void ARevokeByTheGranterTakesTheBitAndKeepsTheOthers()
        {
            UUID avatar = UUID.Random();
            TaskInventoryItem item = new TaskInventoryItem { PermsGranter = avatar, PermsMask = ForceSit | TriggerAnimation };

            Assert.That(item.RevokePermissions(avatar, ForceSit), Is.True);

            Assert.That(item.PermsMask, Is.EqualTo(TriggerAnimation));
            Assert.That(item.PermsGranter, Is.EqualTo(avatar), "the grant of what is left stands");
        }

        [Test]
        public void TheGranterGoesWithTheLastBit()
        {
            UUID avatar = UUID.Random();
            TaskInventoryItem item = new TaskInventoryItem { PermsGranter = avatar, PermsMask = ForceSit };

            Assert.That(item.RevokePermissions(avatar, ForceSit), Is.True);

            Assert.That(item.PermsMask, Is.EqualTo(0));
            Assert.That(item.PermsGranter, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void AnotherAvatarsRevokeAndABitThatIsNotHeldChangeNothing()
        {
            UUID avatar = UUID.Random();
            TaskInventoryItem item = new TaskInventoryItem { PermsGranter = avatar, PermsMask = TriggerAnimation };

            Assert.That(item.RevokePermissions(UUID.Random(), TriggerAnimation), Is.False, "not the granter");
            Assert.That(item.RevokePermissions(avatar, ForceSit), Is.False, "not held");

            Assert.That(item.PermsMask, Is.EqualTo(TriggerAnimation));
            Assert.That(item.PermsGranter, Is.EqualTo(avatar));
        }
    }
}
