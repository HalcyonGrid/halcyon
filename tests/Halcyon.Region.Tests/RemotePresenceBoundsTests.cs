using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Review of brief 64b, item 3: the remote presences of a child agent update are the sender's list, and every region of it that is not a known neighbour is a question to the grid server (3 s
    /// when it does not answer) asked on the handler's thread. The list is deduplicated, cut, and the questions are limited in number and in time.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class RemotePresenceBoundsTests
    {
        private Scene _scene;
        private FakeGridServices _grid;
        private ScenePresence _presence;

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _grid = new FakeGridServices();
            ((TestCommunicationsManager)_scene.CommsManager).UseGridService(_grid);
            _presence = new ScenePresence(_scene, 256f, new MockClientAPI());
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private static RegionInfo Region(uint x, uint y)
        {
            return new RegionInfo { ExternalHostName = "grid-host", InternalEndPoint = new IPEndPoint(IPAddress.Loopback, 9001), HttpPort = 9000, RegionID = UUID.Random(), RegionLocX = x, RegionLocY = y };
        }

        private static List<RemotePresenceInfo> Presences(int count, uint firstX = 2000)
        {
            return Enumerable.Range(0, count).Select(i => new RemotePresenceInfo { CapsPath = "caps" + i, RegionInfo = Region(firstX + (uint)i, 1000) }).ToList();
        }

        [Test]
        public void AFloodOfInventedHandlesCostsAtMostTheQuestionBudgetAndKeepsNothing()
        {
            _presence.RemotePresences.SetInitialPresences(Presences(5000));

            Assert.That(_grid.Lookups, Is.LessThanOrEqualTo(AvatarRemotePresences.MaxGridLookups));
            Assert.That(_presence.RemotePresences.GetRemotePresenceList(), Is.Empty);
        }

        [Test]
        public void AnUpdateIsCutToTheMostRemotePresencesAndOnlyThoseAreConsidered()
        {
            Dictionary<ulong, RegionInfo> registered = Presences(500).ToDictionary(p => p.RegionInfo.RegionHandle, p => Region(p.RegionInfo.RegionLocX, p.RegionInfo.RegionLocY));
            _grid.Lookup = handle => registered.TryGetValue(handle, out RegionInfo info) ? info : null;   // the grid knows every handle it is asked about
            _presence.RemotePresences.GridLookupLimit = 1000;   // so that the cut, not the question budget, is what is measured

            _presence.RemotePresences.SetInitialPresences(Presences(500));

            Assert.That(_presence.RemotePresences.GetRemotePresenceList().Count, Is.EqualTo(AvatarRemotePresences.MaxRemotePresences));
            Assert.That(_grid.Lookups, Is.EqualTo(AvatarRemotePresences.MaxRemotePresences), "the rest of the list is never looked at");
        }

        [Test]
        public void TheSameRegionTwentyTimesIsOneQuestionAndOnePresence()
        {
            _grid.Lookup = handle => Region(2000, 1000);
            List<RemotePresenceInfo> same = Enumerable.Range(0, 20).Select(i => new RemotePresenceInfo { CapsPath = "caps" + i, RegionInfo = Region(2000, 1000) }).ToList();

            _presence.RemotePresences.SetInitialPresences(same);

            Assert.That(_grid.Lookups, Is.EqualTo(1));
            Assert.That(_presence.RemotePresences.GetRemotePresenceList().Count, Is.EqualTo(1));
        }

        [Test]
        public void AnHonestUpdateOfTheRegionsAroundIsKeptWhole()
        {
            Dictionary<ulong, RegionInfo> registered = Presences(10).ToDictionary(p => p.RegionInfo.RegionHandle, p => Region(p.RegionInfo.RegionLocX, p.RegionInfo.RegionLocY));
            _grid.Lookup = handle => registered.TryGetValue(handle, out RegionInfo info) ? info : null;

            _presence.RemotePresences.SetInitialPresences(Presences(10));

            Assert.That(_presence.RemotePresences.GetRemotePresenceList().Count, Is.EqualTo(10), "ten regions are within the question budget");
            Assert.That(_grid.Lookups, Is.EqualTo(10));
        }

        [Test]
        public void AGridThatAnswersSlowlyIsNotAskedPastTheTimeBudget()
        {
            _presence.RemotePresences.GridLookupBudget = TimeSpan.FromMilliseconds(100);
            _grid.Lookup = handle => { Thread.Sleep(60); return null; };

            _presence.RemotePresences.SetInitialPresences(Presences(30));

            Assert.That(_grid.Lookups, Is.LessThanOrEqualTo(4), "a grid that takes its time is asked a few times, not thirty");
        }
    }
}
