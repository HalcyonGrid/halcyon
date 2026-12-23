using System;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Grid.UserServer.Modules;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// The one question of the admin API's home route that the user server answers from elsewhere (ADR 0052 point 5): which region has this id. It is the grid server's, asked as the login asks for a home region (by id, with the
    /// grid server's address and keys of the user server's configuration), and nothing is cached or invented here: an id the grid server does not know is no region, and a grid server that does not answer is an exception.
    /// </summary>
    [TestFixture]
    public class HomeRegionLookupTests
    {
        private sealed class Grid : IRegionProfileRouter
        {
            public readonly System.Collections.Generic.List<(UUID Id, Uri Url, string Send, string Receive)> Asked = new System.Collections.Generic.List<(UUID, Uri, string, string)>();
            public RegionProfileData Answer;
            public bool Down;

            public RegionProfileData RequestSimProfileData(UUID regionId, Uri gridserverUrl, string gridserverSendkey, string gridserverRecvkey)
            {
                Asked.Add((regionId, gridserverUrl, gridserverSendkey, gridserverRecvkey));
                if (Down)
                    throw new System.Net.WebException("no answer");
                return Answer;
            }

            public RegionProfileData RequestSimProfileData(ulong regionHandle, Uri gridserverUrl, string gridserverSendkey, string gridserverRecvkey) { throw new NotSupportedException(); }

            public RegionProfileData RequestSimProfileData(string regionName, Uri gridserverUrl, string gridserverSendkey, string gridserverRecvkey) { throw new NotSupportedException(); }
        }

        private static UserLoginService Service(Grid grid)
        {
            return new UserLoginService(null, null, null, null, new UserConfig { GridSendKey = "send", GridRecvKey = "receive", GridServerURL = new Uri("http://127.0.0.1:1/") }, "welcome", grid);
        }

        [Test]
        public void ARegionIsAskedOfTheGridServerByItsIdWithTheConfiguredAddressAndKeys()
        {
            UUID id = UUID.Random();
            Grid grid = new Grid { Answer = new RegionProfileData { UUID = id, regionHandle = 1099511628032000UL, regionName = "Somewhere" } };

            RegionProfileData found = Service(grid).FindRegion(id);

            Assert.That(found.UUID, Is.EqualTo(id));
            Assert.That(found.regionHandle, Is.EqualTo(1099511628032000UL));
            Assert.That(grid.Asked, Is.EqualTo(new[] { (id, new Uri("http://127.0.0.1:1/"), "send", "receive") }));
        }

        [Test]
        public void ARegionTheGridServerDoesNotKnowIsNull()
        {
            Assert.That(Service(new Grid()).FindRegion(UUID.Random()), Is.Null);
        }

        [Test]
        public void AGridServerThatDoesNotAnswerIsAnExceptionNotAnUnknownRegion()
        {
            Assert.That(() => Service(new Grid { Down = true }).FindRegion(UUID.Random()), Throws.TypeOf<System.Net.WebException>());
        }
    }
}
