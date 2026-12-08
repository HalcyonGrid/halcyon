using Halcyon.Region.Framework.Scenes;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>The words of the rider query's answer (ADR 0048 point 4) and what a region reads of another's.</summary>
    [TestFixture]
    public class RiderAnswerTests
    {
        [Test]
        public void TheFourAnswersAreOneShortLineEachAndReadBackAsTheyWereWritten()
        {
            Assert.That(RiderAnswer.HeldHere.ToBody(), Is.EqualTo("held"));
            Assert.That(RiderAnswer.NotHere.ToBody(), Is.EqualTo("none"));
            Assert.That(RiderAnswer.NoAnswer.ToBody(), Is.EqualTo("unknown"));
            RiderAnswer passed = RiderAnswer.PassedTo(1099511627776255744UL, "ab-CD_01");
            Assert.That(passed.ToBody(), Is.EqualTo("passed 1099511627776255744 ab-CD_01"));

            Assert.That(RiderAnswer.Read(200, "held").Where, Is.EqualTo(RiderWhere.Held));
            Assert.That(RiderAnswer.Read(200, "none").Where, Is.EqualTo(RiderWhere.None));
            RiderAnswer read = RiderAnswer.Read(200, passed.ToBody());
            Assert.That(read.Where, Is.EqualTo(RiderWhere.Passed));
            Assert.That(read.Handle, Is.EqualTo(passed.Handle));
            Assert.That(read.Path, Is.EqualTo("ab-CD_01"));
        }

        [TestCase(0, null)]
        [TestCase(400, "Invalid Request")]
        [TestCase(404, "held")]
        [TestCase(401, "Untrusted")]
        [TestCase(200, "True")]
        [TestCase(200, "")]
        [TestCase(200, "unknown")]
        [TestCase(200, "held extra")]
        [TestCase(200, "passed 0 abc")]
        [TestCase(200, "passed 12 ")]
        [TestCase(200, "passed -4 abc")]
        [TestCase(200, "passed 12 a/../b")]
        [TestCase(200, "passed 12 a b")]
        [TestCase(200, "passed 12 <script>")]
        public void AnythingThatIsNotOneOfTheFourLinesWithAStatusOf200IsNoAnswer(int status, string body)
        {
            Assert.That(RiderAnswer.Read(status, body).Where, Is.EqualTo(RiderWhere.Unknown));
        }

        [Test]
        public void ACapabilityPathLongerThanAPathIsNoAnswerSoNothingOddReachesAViewer()
        {
            Assert.That(RiderAnswer.Read(200, "passed 12 " + new string('a', 129)).Where, Is.EqualTo(RiderWhere.Unknown));
            Assert.That(RiderAnswer.Read(200, "passed 12 " + new string('a', 128)).Where, Is.EqualTo(RiderWhere.Passed));
        }

        [Test]
        public void TheThirtySecondEndTellsTheViewerOnlyWhenTheRegionLeftSaysTheRiderIsNotThere()
        {
            const ulong ThisRegion = 77;

            Assert.That(HeldRules.ParkedViewerAtTheTimeOut(RiderAnswer.NotHere, ThisRegion), Is.EqualTo(ParkedViewerAtTheEnd.Kick), "none: not there");
            Assert.That(HeldRules.ParkedViewerAtTheTimeOut(RiderAnswer.PassedTo(ThisRegion, "p"), ThisRegion), Is.EqualTo(ParkedViewerAtTheEnd.Kick), "it went on to this very region and nowhere else: not there");
            Assert.That(HeldRules.ParkedViewerAtTheTimeOut(RiderAnswer.PassedTo(78, "p"), ThisRegion), Is.EqualTo(ParkedViewerAtTheEnd.CloseSilently), "it is somewhere else: not certain");
            Assert.That(HeldRules.ParkedViewerAtTheTimeOut(RiderAnswer.HeldHere, ThisRegion), Is.EqualTo(ParkedViewerAtTheEnd.CloseSilently), "the region left holds it");
            Assert.That(HeldRules.ParkedViewerAtTheTimeOut(RiderAnswer.NoAnswer, ThisRegion), Is.EqualTo(ParkedViewerAtTheEnd.CloseSilently), "no answer stays silent");
        }
    }
}
