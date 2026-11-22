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
    }
}
