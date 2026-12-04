using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Halcyon.Simulator.Tests.Metrics;
using LibreMetaverse;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NUnit.Framework;
using Halcyon.Framework.Communications.Capabilities;
using Halcyon.Framework.Servers.HttpServer;
using XmlRpcCore;

namespace Halcyon.Framework.Tests.Metrics
{
    /// <summary>
    /// The older HTTP server's request metric (ADR 0038, docs/metrics.md, brief 45 stage B): a request to a handler, to an XML-RPC method,
    /// to a capability whose path holds an ID, and to nothing, and what each is called. The route is a name, never the path.
    /// </summary>
    [TestFixture]
    public class HttpMetricsTests
    {
        private BaseHttpServer m_server;
        private HttpClient m_client;
        private string m_base;
        private MetricCollector<double> m_durations;

        private static uint FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            uint port = (uint)((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        [SetUp]
        public void StartServer()
        {
            uint port = FreePort();
            m_server = new BaseHttpServer(port, IPAddress.Loopback);
            m_base = "http://127.0.0.1:" + port;
            m_client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            m_durations = new MetricCollector<double>(null, HttpMetrics.MeterName, "http.server.request.duration");
        }

        [TearDown]
        public void StopServer()
        {
            m_durations.Dispose();
            m_client.Dispose();
            m_server.Stop();
        }

        private void Run()
        {
            m_server.Start();
        }

        private HttpResponseMessage Send(HttpMethod method, string path, HttpContent content = null)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, m_base + path) { Content = content })
                return m_client.SendAsync(request).GetAwaiter().GetResult();
        }

        private static string Tag(CollectedMeasurement<double> m, string key)
        {
            return m.Tags[key].ToString();
        }

        private CollectedMeasurement<double> Last()
        {
            return m_durations.GetMeasurementSnapshot().Last();
        }

        private static string Ok(string body, string path, string param, OSHttpRequest request, OSHttpResponse response)
        {
            return "<ok/>";
        }

        [Test]
        public void ARequestToANamedHandlerIsRecordedWithTheMethodTheStatusAndTheHandlersName()
        {
            m_server.AddStreamHandler(new RestStreamHandler("GET", "/named/", Ok, "NamedThing", "a handler with a name"));
            Run();

            using (HttpResponseMessage response = Send(HttpMethod.Get, "/named/some/deep/path?q=1"))
                Assert.That((int)response.StatusCode, Is.EqualTo(200));

            List<CollectedMeasurement<double>> all = m_durations.GetMeasurementSnapshot().ToList();
            Assert.That(all, Has.Count.EqualTo(1));
            Assert.That(Tag(all[0], "http.request.method"), Is.EqualTo("GET"));
            Assert.That(all[0].Tags["http.response.status_code"], Is.EqualTo(200));
            Assert.That(Tag(all[0], "http.route"), Is.EqualTo("NamedThing"));
            Assert.That(all[0].Value, Is.GreaterThanOrEqualTo(0).And.LessThan(5));
        }

        [Test]
        public void AHandlerWithNoNameIsItsTypesNameAndOneWhoseNameHoldsAnIdIsToo()
        {
            m_server.AddStreamHandler(new RestStreamHandler("GET", "/unnamed/", Ok));
            m_server.AddStreamHandler(new RestStreamHandler("GET", "/mistake/", Ok, "Thing" + UUID.Random(), "a name with an ID in it"));
            Run();

            Send(HttpMethod.Get, "/unnamed/x").Dispose();
            Assert.That(Tag(Last(), "http.route"), Is.EqualTo("RestStreamHandler"));

            Send(HttpMethod.Get, "/mistake/x").Dispose();
            Assert.That(Tag(Last(), "http.route"), Is.EqualTo("RestStreamHandler"));
        }

        [Test]
        public void ACapabilityIsCalledByItsNameWhateverIdItsPathCarries()
        {
            CapsHandlers caps = new CapsHandlers(m_server);
            List<string> paths = new List<string>();
            for (int i = 0; i < 3; i++)
            {
                string path = "/CAPS/" + UUID.Random() + "/";
                paths.Add(path);
                caps["GetThing" + (i == 0 ? "" : i.ToString())] = new CapsHandler("GetThing", new RestStreamHandler("GET", path, Ok), false);
            }
            Run();

            foreach (string path in paths)
                Send(HttpMethod.Get, path + "extra").Dispose();

            List<CollectedMeasurement<double>> all = m_durations.GetMeasurementSnapshot().ToList();
            Assert.That(all, Has.Count.EqualTo(3));
            Assert.That(all.Select(m => Tag(m, "http.route")), Is.EquivalentTo(new[] { "GetThing", "GetThing1", "GetThing2" }));
            foreach (CollectedMeasurement<double> m in all)
                foreach (KeyValuePair<string, object> tag in m.Tags)
                    Assert.That(tag.Value.ToString(), Does.Not.Contain("/").And.Not.Contain(paths[0].Split('/')[2]), tag.Key);
        }

        private static StringContent XmlRpc(string method)
        {
            return new StringContent("<?xml version=\"1.0\"?><methodCall><methodName>" + method + "</methodName><params></params></methodCall>", Encoding.UTF8, "text/xml");
        }

        [Test]
        public void AnXmlRpcRequestIsCalledByItsMethodWhenItIsRegisteredAndUnmatchedWhenItIsNot()
        {
            m_server.AddXmlRPCHandler("a_known_method", (request, remote) => new XmlRpcResponse());
            Run();

            Send(HttpMethod.Post, "/", XmlRpc("a_known_method")).Dispose();
            Assert.That(Tag(Last(), "http.route"), Is.EqualTo("a_known_method"));
            Assert.That(Tag(Last(), "http.request.method"), Is.EqualTo("POST"));

            // A client can send any method name: only a registered one becomes a label.
            Send(HttpMethod.Post, "/", XmlRpc("not_registered_" + UUID.Random())).Dispose();
            Assert.That(Tag(Last(), "http.route"), Is.EqualTo("_unmatched"));
        }

        [Test]
        public void ARequestNoHandlerTookIsUnmatchedWhateverItsPathAndAStrangeMethodIsOther()
        {
            Run();

            using (HttpResponseMessage response = Send(HttpMethod.Get, "/CAPS/" + UUID.Random() + "/nothing"))
                Assert.That((int)response.StatusCode, Is.EqualTo(404));
            Assert.That(Tag(Last(), "http.route"), Is.EqualTo("_unmatched"));
            Assert.That(Last().Tags["http.response.status_code"], Is.EqualTo(404));

            Send(new HttpMethod("BREW"), "/").Dispose();
            Assert.That(Tag(Last(), "http.request.method"), Is.EqualTo("_OTHER"));
            Assert.That(Tag(Last(), "http.route"), Is.EqualTo("_unmatched"));
        }

        [Test]
        public void AStatusAScriptChoosesCannotMakeASeriesPerStatus()
        {
            // llHTTPResponse lets a script answer with any status (UrlModule.HttpResponse sets it on the response): a label per status
            // would be up to 900 series per method. The standard codes keep their number, anything else is its class or "other".
            m_server.AddStreamHandler(new RestStreamHandler("GET", "/status/", (body, path, param, req, res) =>
            {
                res.StatusCode = int.Parse(param);
                return "<ok/>";
            }, "Scripted", "a handler that answers with the status it is asked for"));
            Run();

            // 200 to 999 over the wire (a 1xx makes the client wait for a final answer that never comes: those are in the next test).
            for (int status = 200; status <= 999; status++)
            {
                try
                {
                    Send(HttpMethod.Get, "/status/" + status).Dispose();
                }
                catch (HttpRequestException)
                {
                    // A status the client cannot take: the server still recorded it.
                }
            }

            List<object> statuses = m_durations.GetMeasurementSnapshot().Select(m => m.Tags["http.response.status_code"]).Distinct().ToList();
            Assert.That(statuses.Count, Is.LessThanOrEqualTo(HttpMetrics.StandardStatusCodes.Count + 6), string.Join(",", statuses));
            Assert.That(statuses, Does.Contain(404));
            Assert.That(statuses, Does.Contain("2xx").Or.Contain(200));
            Assert.That(statuses, Has.None.EqualTo(299));
        }

        [Test]
        public void ANonStandardStatusIsRecordedAsItsClassAndAnythingOutsideTheClassesAsOther()
        {
            Assert.That(HttpMetrics.StatusLabel(200), Is.EqualTo(200));
            Assert.That(HttpMetrics.StatusLabel(404), Is.EqualTo(404));
            Assert.That(HttpMetrics.StatusLabel(503), Is.EqualTo(503));
            Assert.That(HttpMetrics.StatusLabel(299), Is.EqualTo("2xx"));
            Assert.That(HttpMetrics.StatusLabel(451), Is.EqualTo(451));
            Assert.That(HttpMetrics.StatusLabel(477), Is.EqualTo("4xx"));
            Assert.That(HttpMetrics.StatusLabel(999), Is.EqualTo("other"));
            Assert.That(HttpMetrics.StatusLabel(0), Is.EqualTo("other"));
            Assert.That(HttpMetrics.StatusLabel(-7), Is.EqualTo("other"));
            Assert.That(HttpMetrics.StatusLabel(600), Is.EqualTo("other"));
            // Every status from 100 to 999, and beyond, is one of a bounded list.
            HashSet<string> labels = new HashSet<string>();
            for (int status = -10; status < 1200; status++)
                labels.Add(HttpMetrics.StatusLabel(status).ToString());
            Assert.That(labels.Count, Is.LessThanOrEqualTo(HttpMetrics.StandardStatusCodes.Count + 6), "the standard codes, five classes and other");
        }

        [Test]
        public void EveryAttributeKeyTheServerRecordsIsListedInTheCatalog()
        {
            m_server.AddStreamHandler(new RestStreamHandler("GET", "/named/", Ok, "NamedThing", "x"));
            Run();
            Send(HttpMethod.Get, "/named/").Dispose();
            Send(HttpMethod.Get, "/nothing").Dispose();

            List<string> keys = m_durations.GetMeasurementSnapshot().SelectMany(m => m.Tags.Keys).ToList();
            Assert.That(keys, Is.Not.Empty);
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument()), "http.server.request.duration", keys), Is.Empty);
        }

        [Test]
        public void AMethodThatIsNotStandardIsOtherAndTheStandardOnesKeepTheirNames()
        {
            Assert.That(HttpMetrics.NormalizeMethod("get"), Is.EqualTo("GET"));
            Assert.That(HttpMetrics.NormalizeMethod("PATCH"), Is.EqualTo("PATCH"));
            Assert.That(HttpMetrics.NormalizeMethod("x" + UUID.Random()), Is.EqualTo("_OTHER"));
            Assert.That(HttpMetrics.NormalizeMethod(null), Is.EqualTo("_OTHER"));
        }

        [Test]
        public void ARegisteredPatternIsNamedByItsFirstSegmentAndNeverAnIdOrALongWord()
        {
            Assert.That(HttpMetrics.RouteOfPattern("/MAP/MapItems/1099511628032"), Is.EqualTo("MAP"));
            Assert.That(HttpMetrics.RouteOfPattern("/agent/"), Is.EqualTo("agent"));
            Assert.That(HttpMetrics.RouteOfPattern("login"), Is.EqualTo("login"));
            Assert.That(HttpMetrics.RouteOfPattern("/"), Is.EqualTo("root"));
            Assert.That(HttpMetrics.RouteOfPattern("/" + UUID.Random() + "/x"), Is.EqualTo("root"));
            Assert.That(HttpMetrics.RouteOfPattern(null), Is.EqualTo("_unmatched"));
        }
    }
}
