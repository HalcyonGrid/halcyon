using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Communications.OGS1;
using Halcyon.Region.CoreModules.Scripting.XMLRPC;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// An XML-RPC fault is read as a fault. XmlRpcCore keeps a fault's struct as a Dictionary, not a Hashtable, so the code that cast every answer to a Hashtable before it looked for faultCode threw
    /// InvalidCastException first: the grid server's error (map block, region search) was logged as a transport failure with the cast's text, and an external server's fault reached a script as "Unable to cast object".
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class FaultAnswerTests
    {
        private const string FaultText = "The grid server refused this";

        private HttpListener _listener;
        private string _url;
        private MemoryAppender _appender;
        private Hierarchy _repository;
        private Level _previousLevel;

        [SetUp]
        public void SetUp()
        {
            _url = "http://127.0.0.1:" + TestPortsFree() + "/";
            _listener = new HttpListener();
            _listener.Prefixes.Add(_url);
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (_listener.IsListening)
                    {
                        HttpListenerContext context = await _listener.GetContextAsync();
                        using (StreamReader reader = new StreamReader(context.Request.InputStream))
                            reader.ReadToEnd();
                        byte[] bytes = XmlRpcWire.SerializeToUtf8(new XmlRpcResponse(500, FaultText));
                        context.Response.ContentType = "text/xml";
                        context.Response.OutputStream.Write(bytes, 0, bytes.Length);
                        context.Response.Close();
                    }
                }
                catch (Exception)
                {
                    // closed
                }
            });

            _repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(OGS1GridServices).Assembly);
            _previousLevel = _repository.Root.Level;
            _appender = new MemoryAppender { Threshold = Level.All };
            _appender.ActivateOptions();
            _repository.Root.AddAppender(_appender);
            _repository.Root.Level = Level.All;
            _repository.Configured = true;
        }

        [TearDown]
        public void TearDown()
        {
            _repository.Root.RemoveAppender(_appender);
            _repository.Root.Level = _previousLevel;
            _listener.Close();
        }

        private static ushort TestPortsFree()
        {
            return Halcyon.Testing.TestPorts.Free();
        }

        private OGS1GridServices Services()
        {
            return new OGS1GridServices(new NetworkServersInfo { GridURL = _url, GridSendKey = "k", GridRecvKey = "k" }, new BaseHttpServer(9196, IPAddress.Loopback));
        }

        private string Log()
        {
            return string.Join("\n", _appender.GetEvents().Select(e => e.RenderedMessage + (e.ExceptionObject == null ? "" : " " + e.ExceptionObject.GetType().Name)));
        }

        [Test]
        public void AFaultToAMapBlockQueryIsLoggedAsTheGridServersErrorAndGivesNoBlocks()
        {
            List<MapBlockData> blocks = Services().RequestNeighbourMapBlocks(1000, 1000, 1001, 1001);

            Assert.That(blocks, Is.Empty);
            Assert.That(Log(), Does.Contain("Got an error while contacting GridServer: " + FaultText));
            Assert.That(Log(), Does.Not.Contain("InvalidCastException"));
        }

        [Test]
        public void AFaultToARegionSearchIsLoggedAsTheGridServersErrorAndGivesNothing()
        {
            List<RegionInfo> found = Services().RequestNamedRegions("Next", 3);

            Assert.That(found, Is.Null);
            Assert.That(Log(), Does.Contain("Got an error while contacting GridServer: " + FaultText));
            Assert.That(Log(), Does.Not.Contain("InvalidCastException"));
        }

        [Test]
        public void AFaultToTheNeighbourQueriesGivesNoNeighboursAndNoException()
        {
            // the map block query gives null on a fault (it gave an empty answer through the exception before): the callers that read its answer take that as none
            OGS1GridServices services = Services();

            Assert.That(services.RequestNeighbours(1000, 1000), Is.Empty);
            Assert.That(services.HasNeighbour(1000, 1000, 1001, 1000), Is.False);
            Assert.That(services.RequestNeighbors2Async(1000, 1000, 512).Result ?? new List<SimpleRegionInfo>(), Is.Empty);
        }

        [Test]
        public void AFaultFromAnExternalServerReachesTheScriptAsItsTextAndCode()
        {
            SendRemoteDataRequest request = new SendRemoteDataRequest(1, UUID.Random(), "llRemoteData", _url, 7, "hello");

            request.SendRequest();

            Assert.That(request.Sdata, Is.EqualTo(FaultText), "the fault's text, not the text of a failed cast");
            Assert.That(request.Idata, Is.EqualTo(500));
        }
    }
}
