using System;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>
    /// The pages' one small memory (ADR 0051 decision 17, brief 123 item C4 stage 2): a cookie the account service has just said is no session is remembered for one second, so that a flood of requests with one made-up
    /// cookie costs one question a second. It is a cost brake and not state a request depends on: an entry is gone within a second, the memory has a hard bound, and a full memory means a call, never a refusal.
    /// </summary>
    [TestFixture]
    public class UnknownSessionsTests
    {
        private static string Cookie(int n)
        {
            return n.ToString("D43");
        }

        [Test]
        public void ACookieRememberedAsUnknownIsKnownToBeUnknownForOneSecondAndNotLonger()
        {
            FakeTime time = new FakeTime();
            UnknownSessions memory = new UnknownSessions(time);

            Assert.That(memory.IsUnknown(Cookie(1)), Is.False, "nothing is remembered at first");
            memory.Remember(Cookie(1));

            Assert.That(memory.IsUnknown(Cookie(1)), Is.True);
            time.Advance(TimeSpan.FromMilliseconds(900));
            Assert.That(memory.IsUnknown(Cookie(1)), Is.True);
            time.Advance(TimeSpan.FromMilliseconds(200));
            Assert.That(memory.IsUnknown(Cookie(1)), Is.False, "after a second the cookie is asked about again");
        }

        [Test]
        public void AnotherCookieIsNotRemembered()
        {
            UnknownSessions memory = new UnknownSessions(new FakeTime());
            memory.Remember(Cookie(1));

            Assert.That(memory.IsUnknown(Cookie(2)), Is.False);
        }

        [Test]
        public void TheMemoryIsBoundedWhateverIsPutInIt()
        {
            FakeTime time = new FakeTime();
            UnknownSessions memory = new UnknownSessions(time, capacity: 100);

            for (int i = 0; i < 10_000; i++)
                memory.Remember(Cookie(i));

            Assert.That(memory.Count, Is.LessThanOrEqualTo(100));
            Assert.That(memory.IsUnknown(Cookie(0)), Is.True, "what was in stays in until its second is over");
            Assert.That(memory.IsUnknown(Cookie(9_999)), Is.False, "a full memory forgets nothing early and remembers nothing more: that cookie costs a call");
        }

        [Test]
        public void TimeMakesRoomAgain()
        {
            FakeTime time = new FakeTime();
            UnknownSessions memory = new UnknownSessions(time, capacity: 10);
            for (int i = 0; i < 10; i++)
                memory.Remember(Cookie(i));
            time.Advance(TimeSpan.FromMilliseconds(1100));

            memory.Remember(Cookie(500));

            Assert.That(memory.IsUnknown(Cookie(500)), Is.True);
            Assert.That(memory.Count, Is.LessThanOrEqualTo(10));
            Assert.That(memory.IsUnknown(Cookie(0)), Is.False);
        }

        [Test]
        public void TheMemoryHoldsNoCookieValueAsItWasGiven()
        {
            UnknownSessions memory = new UnknownSessions(new FakeTime());
            string cookie = "SECRETCOOKIEVALUESECRETCOOKIEVALUE12345";
            memory.Remember(cookie);

            Assert.That(memory.ToString(), Does.Not.Contain(cookie));
            Assert.That(String.Join(",", memory.KeysForTest()), Does.Not.Contain(cookie), "only a hash is kept");
        }
    }
}
