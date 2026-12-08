using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The name of the state an <see cref="AnimationSet"/> reports (what llGetAnimation answers) follows the state animation: a name set for a state whose animation is another state's too (Taking Off plays Hovering Up's)
    /// is forgotten wherever the state animation changes (review of handoff brief 123 item B9b).
    /// </summary>
    [TestFixture]
    public class AnimationSetStateNameTests
    {
        private static UUID Builtin(string name)
        {
            return AnimationSet.Animations.AnimsUUID[name];
        }

        [SetUp]
        public void SetUp()
        {
            AnimationTable.Load();
        }

        private static AnimationSet TakingOff()
        {
            AnimationSet set = new AnimationSet();
            set.TrySetDefaultAnimation("HOVER_UP", 1, UUID.Zero);
            set.SetStateName("Taking Off");
            Assert.That(set.StateName, Is.EqualTo("Taking Off"), "the setup");
            return set;
        }

        [Test]
        public void ClearForgetsTheNamedStateWithTheStateAnimation()
        {
            AnimationSet set = TakingOff();

            set.Clear(false);

            Assert.That(set.StateAnimationID, Is.EqualTo(Builtin("STAND")));
            Assert.That(set.StateName, Is.EqualTo("Standing"), "Clear left the name of Taking Off over a Standing animation");
        }

        [Test]
        public void ClearOfASittingAvatarKeepsTheStateAndItsName()
        {
            AnimationSet set = TakingOff();

            set.Clear(true);

            Assert.That(set.StateAnimationID, Is.EqualTo(Builtin("HOVER_UP")), "a sitting avatar's state animation is not reset");
            Assert.That(set.StateName, Is.EqualTo("Taking Off"));
        }

        [Test]
        public void RemoveOfTheStateAnimationForgetsTheNamedState()
        {
            AnimationSet set = TakingOff();

            set.Remove(Builtin("HOVER_UP"));

            Assert.That(set.StateName, Is.EqualTo("Standing"));
        }

        [Test]
        public void RemoveOfAnotherAnimationKeepsTheNamedState()
        {
            AnimationSet set = TakingOff();
            set.Add(Builtin("DANCE1"), 2, UUID.Zero);

            set.Remove(Builtin("DANCE1"));

            Assert.That(set.StateName, Is.EqualTo("Taking Off"));
        }

        [Test]
        public void ANewStateAnimationForgetsTheNameOfTheOldOne()
        {
            AnimationSet set = TakingOff();

            set.TrySetDefaultAnimation("FLY", 3, UUID.Zero);

            Assert.That(set.StateName, Is.EqualTo("Flying"));
        }
    }
}
