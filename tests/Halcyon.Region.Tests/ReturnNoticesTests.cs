using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>What a region tells owners of the objects it returned to them: the first at once, the following ones collected in one message that names each kind once.</summary>
    [TestFixture]
    public class ReturnNoticesTests
    {
        private static readonly Vector3 Place = new Vector3(1f, 2f, 3f);

        private TimeSpan m_now;
        private ReturnNotices m_notices;
        private UUID m_owner;

        [SetUp]
        public void SetUp()
        {
            m_now = TimeSpan.FromDays(3);
            m_notices = new ReturnNotices(() => m_now);
            m_owner = UUID.Random();
        }

        private void Return(string name, int times = 1, string reason = "parcel auto return")
        {
            for (int i = 0; i < times; i++) m_notices.Add(m_owner, name, Place, reason);
        }

        private string[] Told(bool all = false)
        {
            return m_notices.Take("Dale", all).Select(m => m.Value).ToArray();
        }

        [Test]
        public void OneObjectIsNamedWithItsPlaceAndIsToldAtOnce()
        {
            Return("Chair");

            Assert.That(Told(), Is.EqualTo(new[] { "Your object Chair was returned from <1, 2, 3> in region Dale due to parcel auto return" }));
            Assert.That(Told(true), Is.Empty, "once");
        }

        [Test]
        public void SeveralAreOneMessageThatNamesEachKindOnceWithItsNumber()
        {
            Return("Lamp");
            Return("Chair", 5);
            Return("Ball", 2);

            Assert.That(Told(), Is.EqualTo(new[] { "Your 8 objects were returned from region Dale\nDue to parcel auto return, the first from <1, 2, 3>: 5 x Chair, 2 x Ball, Lamp" }));
        }

        [Test]
        public void EachReasonHasItsOwnList()
        {
            Return("Chair", 2);
            Return("Chair", 1, "parcel owner return");

            Assert.That(Told().Single().Split('\n').Skip(1), Is.EqualTo(new[]
            {
                "Due to parcel auto return, the first from <1, 2, 3>: 2 x Chair", "Due to parcel owner return, the first from <1, 2, 3>: Chair"
            }));
        }

        [Test]
        public void EachOwnerIsToldOfTheirOwn()
        {
            UUID other = UUID.Random();
            Return("Chair");
            m_notices.Add(other, "Plate", Place, "parcel auto return");

            Dictionary<UUID, string> told = m_notices.Take("Dale", false).ToDictionary(m => m.Key, m => m.Value);

            Assert.That(told[m_owner], Does.Contain("Chair").And.Not.Contain("Plate"));
            Assert.That(told[other], Does.Contain("Plate").And.Not.Contain("Chair"));
        }

        /// <summary>One object a minute for ten hours: the waits are 5, 10, 20, 40 and then 60 minutes, and every object is told of.</summary>
        [Test]
        public void ReturnsThatGoOnAreCollectedForLongerAndLonger()
        {
            List<int> minutes = new List<int>();
            int objects = 0;
            for (int minute = 0; minute < 600; minute++)
            {
                Return("Ball");
                foreach (string message in Told())
                {
                    minutes.Add(minute);
                    objects += message.StartsWith("Your object ") ? 1 : Int32.Parse(message.Split(' ')[1]);
                }
                m_now += TimeSpan.FromMinutes(1);
            }

            Assert.That(minutes.Take(7), Is.EqualTo(new[] { 0, 5, 15, 35, 75, 135, 195 }));
            Assert.That(minutes, Has.Count.LessThan(20), "within one sender's share of an absent owner's mailbox");
            Assert.That(objects + m_notices.Waiting().Values.Sum(), Is.EqualTo(600));
        }

        [Test]
        public void AfterAQuietTimeTheNextIsToldAtOnceAgain()
        {
            Return("Ball");
            Told();
            m_now += ReturnNotices.FirstWait * 2;
            Assert.That(Told(), Is.Empty);

            Return("Ball");
            Assert.That(Told(), Has.Length.EqualTo(1));
            m_now += ReturnNotices.FirstWait;
            Return("Ball");
            Assert.That(Told(), Has.Length.EqualTo(1), "and the wait is the first again, not twice as long");
        }

        /// <summary>One object every seven minutes is still a stream, though each comes after the first wait is over.</summary>
        [Test]
        public void ASlowStreamIsCollectedToo()
        {
            int messages = 0;
            for (int minute = 0; minute < 600; minute++)
            {
                if (minute % 7 == 0) Return("Ball");
                messages += Told().Length;
                m_now += TimeSpan.FromMinutes(1);
            }

            Assert.That(messages, Is.LessThan(20));
        }

        [Test]
        public void WhatIsStillCollectedIsToldWhenTheRegionStops()
        {
            Return("Ball");
            Told();
            Return("Chair", 3);

            Assert.That(Told(), Is.Empty);
            Assert.That(Told(true).Single(), Does.Contain("3 x Chair"));
        }

        [Test]
        public void ALongListEndsWithHowManyMoreAndFitsAViewersMessage([Values("Chair", "\u6905\u5b50\U0001fa91")] string name, [Values(1, 3)] int reasons)
        {
            for (int reason = 0; reason < reasons; reason++)
                for (int i = 0; i < 300; i++)
                    Return(name + " number " + i.ToString("D3"), 1, "reason " + reason);

            string message = Told().Single();

            Assert.That(Encoding.UTF8.GetByteCount(message), Is.LessThanOrEqualTo(ReturnNotices.MaxMessageBytes));
            foreach (string line in message.Split('\n').Skip(1))
            {
                Assert.That(line, Does.Match(@" and \d+ more$"));
                Assert.That(line.Split(',').Length - 3 + Int32.Parse(line.Split(' ')[^2]), Is.EqualTo(300), "the objects named and the rest");
            }
        }
    }
}
