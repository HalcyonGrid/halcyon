using System;
using System.Collections.Generic;
using System.Net;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>Handoff brief 64 stage b, item 4: the grid's record of the registered regions, asked as seldom as is safe and never answered from a snapshot older than the question.</summary>
    [TestFixture]
    public class RegisteredRegionsTests
    {
        private long _now;
        private int _queries;
        private List<SimpleRegionInfo> _grid;
        private bool _gridDown;
        private RegisteredRegions _registered;

        private static RegionInfo Region(uint x, uint y)
        {
            return new RegionInfo { ExternalHostName = "grid-host", InternalEndPoint = new IPEndPoint(IPAddress.Loopback, 9001), HttpPort = 9000, RegionID = UUID.Random(), RegionLocX = x, RegionLocY = y };
        }

        [SetUp]
        public void SetUp()
        {
            _now = 5000;
            _queries = 0;
            _gridDown = false;
            _grid = new List<SimpleRegionInfo> { Region(1001, 1000) };
            _registered = new RegisteredRegions(() =>
            {
                _queries++;
                if (_gridDown)
                    throw new TimeoutException();
                return new List<SimpleRegionInfo>(_grid);
            }, () => _now);
        }

        private static ulong Handle(uint x, uint y)
        {
            return Util.RegionHandleFromLocation(x, y);
        }

        [Test]
        public void ARegionTheGridHasIsFoundWithTheGridsRecord()
        {
            SimpleRegionInfo found = _registered.Resolve(Handle(1001, 1000), _registered.Now());

            Assert.That(found, Is.Not.Null);
            Assert.That(found.ExternalHostName, Is.EqualTo("grid-host"));
        }

        [Test]
        public void ARegionTheGridDoesNotHaveIsNotFound()
        {
            Assert.That(_registered.Resolve(Handle(1002, 1000), _registered.Now()), Is.Null);
        }

        [Test]
        public void AMessageThatArrivesAfterTheSnapshotGetsANewQuery()
        {
            _registered.Resolve(Handle(1001, 1000), _registered.Now());
            _now += 10;
            _grid.Add(Region(999, 1000));   // registers after the first question

            long arrived = _registered.Now();
            _now += 1;
            SimpleRegionInfo found = _registered.Resolve(Handle(999, 1000), arrived);

            Assert.That(found, Is.Not.Null, "a message is never answered from a snapshot older than its arrival");
            Assert.That(_queries, Is.EqualTo(2));
        }

        [Test]
        public void AMessageThatArrivedBeforeAQueryBeganIsAnsweredFromIt()
        {
            long arrivedFirst = _registered.Now();
            long arrivedSecond = _registered.Now();
            _now += 5;

            _registered.Resolve(Handle(1001, 1000), arrivedFirst);   // the query begins after both arrived
            _registered.Resolve(Handle(1001, 1000), arrivedSecond);

            Assert.That(_queries, Is.EqualTo(1), "one question to the grid serves everybody who was already waiting");
        }

        [Test]
        public void AMessageInTheSameMillisecondAsTheSnapshotIsNotAnsweredFromIt()
        {
            _registered.Resolve(Handle(1001, 1000), _registered.Now());
            _grid.Add(Region(999, 1000));

            // same tick: the snapshot might predate the registration
            Assert.That(_registered.Resolve(Handle(999, 1000), _registered.Now()), Is.Not.Null);
        }

        [Test]
        public void AGridThatCannotBeAskedResolvesNothingEvenForARegionItHadBefore()
        {
            _registered.Resolve(Handle(1001, 1000), _registered.Now());
            _gridDown = true;
            _now += 10;

            Assert.That(_registered.Resolve(Handle(1001, 1000), _registered.Now()), Is.Null, "fail closed");
        }

        [Test]
        public void ManyWaitersOnAGridThatDoesNotAnswerCostOneQueryNotOneEach()
        {
            // review of brief 64b, item 6: after a failed query nothing was recorded, so every queued waiter asked (and waited) again
            using System.Threading.ManualResetEventSlim release = new System.Threading.ManualResetEventSlim();
            int queries = 0;
            RegisteredRegions registered = new RegisteredRegions(() =>
            {
                System.Threading.Interlocked.Increment(ref queries);
                release.Wait(5000);
                throw new TimeoutException("the grid server did not answer");
            }, () => _now);

            long arrived = registered.Now();
            System.Threading.Tasks.Task<SimpleRegionInfo>[] waiters = new System.Threading.Tasks.Task<SimpleRegionInfo>[8];
            for (int i = 0; i < waiters.Length; i++)
                waiters[i] = System.Threading.Tasks.Task.Run(() => registered.Resolve(Handle(1001, 1000), arrived));
            System.Threading.Thread.Sleep(200);   // all queued behind the first
            release.Set();

            Assert.That(System.Threading.Tasks.Task.WaitAll(waiters, 5000), Is.True);
            Assert.That(queries, Is.EqualTo(1), "one question, one failure, shared by every waiter");
            Assert.That(waiters, Has.All.Matches<System.Threading.Tasks.Task<SimpleRegionInfo>>(t => t.Result == null));
        }

        [Test]
        public void AfterAFailureTheGridIsNotAskedAgainForAMomentAndThenIs()
        {
            _gridDown = true;
            _registered.Resolve(Handle(1001, 1000), _registered.Now());
            Assert.That(_queries, Is.EqualTo(1));

            _now += 100;
            _registered.Resolve(Handle(1001, 1000), _registered.Now());
            Assert.That(_queries, Is.EqualTo(1), "a message right after a failure is not another query");

            _now += (long)RegisteredRegions.FailureBackoff.TotalMilliseconds;
            _gridDown = false;
            Assert.That(_registered.Resolve(Handle(1001, 1000), _registered.Now()), Is.Not.Null, "and the grid is asked again once the backoff has passed");
            Assert.That(_queries, Is.EqualTo(2));
        }
    }
}
