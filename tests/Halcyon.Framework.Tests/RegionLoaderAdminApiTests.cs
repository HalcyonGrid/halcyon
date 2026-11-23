using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using NUnit.Framework;
using Halcyon.Framework.RegionLoader.AdminApi;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// <c>region_info_source = "adminapi"</c> (handoff brief 11 stage 2) against a local HTTP server that answers as the admin API's
    /// <c>GET /v1/regions/by-port/{port}</c> does: one region per enabled definition, a disabled one skipped, a refusal that stops the start (not retried), an API that is away
    /// retried with a bounded back-off, and a token that is sent and never logged.
    /// </summary>
    [TestFixture]
    public class RegionLoaderAdminApiTests
    {
        private const string Token = "TOKEN-that-must-never-be-logged-0123456789abcdefghijklmnopqr";

        private static string Definition(string id = "11111111-2222-3333-4444-555555555555", string name = "Welcome Island", int x = 1000, int y = 1001, int httpPort = 9100,
            int internalPort = 9102, string host = "sim.example.org", bool enabled = true, string owner = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")
        {
            return "{\"id\":\"" + id + "\",\"name\":\"" + name + "\",\"locationX\":" + x + ",\"locationY\":" + y + ",\"internalAddress\":\"0.0.0.0\",\"internalPort\":" + internalPort
                + ",\"externalHost\":\"" + host + "\",\"httpPort\":" + httpPort + ",\"allowAlternatePorts\":false,\"ownerId\":\"" + owner + "\",\"nonphysicalPrimMax\":15000,\"physicalPrimMax\":10,"
                + "\"clampPrimSize\":true,\"objectCapacity\":0,\"product\":1,\"access\":0,\"outsideIp\":\"\",\"enabled\":" + (enabled ? "true" : "false")
                + ",\"created\":\"2026-11-17T10:00:00+00:00\",\"updated\":\"2026-11-17T10:00:00+00:00\"}";
        }

        private static string Answer(int port, params string[] definitions)
        {
            return "{\"port\":" + port + ",\"regions\":[" + String.Join(",", definitions) + "]}";
        }

        /// <summary>A throwaway HTTP server: what it answers is decided per request, and every request is kept.</summary>
        private sealed class Api : IDisposable
        {
            private readonly HttpListener _listener = new HttpListener();
            private readonly CancellationTokenSource _stop = new CancellationTokenSource();
            private readonly List<(string PathAndQuery, string Authorization, string Accept)> _requests = new List<(string, string, string)>();

            public string Url { get; }

            public Api(Func<int, (int Status, string Body)> answer, Func<int, Task> delay = null, string location = null)
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();

                Url = "http://127.0.0.1:" + port;
                _listener.Prefixes.Add(Url + "/");
                _listener.Start();

                Task.Run(async () =>
                {
                    while (!_stop.IsCancellationRequested)
                    {
                        HttpListenerContext context;
                        try { context = await _listener.GetContextAsync(); }
                        catch { return; }

                        int number;
                        lock (_requests)
                        {
                            _requests.Add((context.Request.Url.PathAndQuery, context.Request.Headers["Authorization"], context.Request.Headers["Accept"]));
                            number = _requests.Count;
                        }

                        // Each request on its own, so one that is held back does not hold the next.
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                if (delay != null)
                                    await delay(number);
                                (int status, string body) = answer(number);
                                context.Response.StatusCode = status;
                                if (location != null)
                                    context.Response.RedirectLocation = location;
                                context.Response.ContentType = "application/json";
                                byte[] bytes = Encoding.UTF8.GetBytes(body);
                                context.Response.ContentLength64 = bytes.Length;
                                await context.Response.OutputStream.WriteAsync(bytes);
                                context.Response.Close();
                            }
                            catch { }
                        });
                    }
                });
            }

            public int Count { get { lock (_requests) return _requests.Count; } }

            public (string PathAndQuery, string Authorization, string Accept) Request(int index) { lock (_requests) return _requests[index]; }

            public void Dispose()
            {
                _stop.Cancel();
                _listener.Close();
            }
        }

        private static RegionLoaderAdminApi LoaderFor(string url, string token = Token, int? port = 9100, string host = null, int? attempts = null, bool fast = true)
        {
            ConfigSource source = new ConfigSource();
            IConfig startup = source.AddConfig("Startup");
            startup.Set("region_info_source", "adminapi");
            if (url != null)
                startup.Set("adminapi_url", url);
            if (token != null)
                startup.Set("adminapi_token", token);
            if (host != null)
                startup.Set("adminapi_host", host);
            if (attempts != null)
                startup.Set("adminapi_attempts", attempts.Value);
            if (port != null)
                source.AddConfig("Network").Set("http_listener_port", port.Value);

            RegionLoaderAdminApi loader = new RegionLoaderAdminApi();
            if (fast)
            {
                loader.FirstDelay = TimeSpan.FromMilliseconds(1);
                loader.MaxDelay = TimeSpan.FromMilliseconds(4);
            }

            loader.SetIniConfigSource(source);
            return loader;
        }

        private sealed class LogWatch : IDisposable
        {
            private readonly MemoryAppender _appender = new MemoryAppender();
            private readonly Hierarchy _repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(RegionLoaderAdminApi).Assembly);
            private readonly Level _level;

            public LogWatch()
            {
                _level = _repository.Root.Level;
                _repository.Root.AddAppender(_appender);
                _repository.Root.Level = Level.All;
                _repository.Configured = true;
            }

            public string Text() => String.Join("\n", _appender.GetEvents().Select(e => e.RenderedMessage + " " + e.GetExceptionString()));

            public void Dispose()
            {
                _repository.Root.RemoveAppender(_appender);
                _repository.Root.Level = _level;
            }
        }

        [Test]
        public void ANewPrimLimitFieldIsTheCountAndWinsOverTheOldOne()
        {
            // Brief 65: the API gives the same count as primLimit and, for clients that know only the old name, nonphysicalPrimMax. A server that sends only the old one is read as before.
            string both = Definition().Replace("\"nonphysicalPrimMax\":15000,", "\"nonphysicalPrimMax\":15000,\"primLimit\":20000,");
            using (Api api = new Api(n => (200, Answer(9100, both))))
                Assert.That(LoaderFor(api.Url).LoadRegions()[0].PrimLimit, Is.EqualTo(20000));

            using (Api api = new Api(n => (200, Answer(9100, Definition()))))
                Assert.That(LoaderFor(api.Url).LoadRegions()[0].PrimLimit, Is.EqualTo(15000));
        }

        [Test]
        public void ADefinitionWithoutObjectCapacityLoadsAndOneWithItIsStillRead()
        {
            // objectCapacity limited nothing and is gone from the API (brief 65); a definition that still carries it (an older user server) loads all the same.
            string without = Definition().Replace("\"objectCapacity\":0,", String.Empty);
            Assert.That(without, Does.Not.Contain("objectCapacity"));
            using (Api api = new Api(n => (200, Answer(9100, without))))
                Assert.That(LoaderFor(api.Url).LoadRegions(), Has.Length.EqualTo(1));

            string with = Definition().Replace("\"objectCapacity\":0,", "\"objectCapacity\":100000,");
            using (Api api = new Api(n => (200, Answer(9100, with))))
                Assert.That(LoaderFor(api.Url).LoadRegions()[0].PrimLimit, Is.EqualTo(15000));
        }

        [Test]
        public void LoadsTheRegionTheDefinitionDescribesAskingByThePortWithTheTokenAndNothingElse()
        {
            using (Api api = new Api(n => (200, Answer(9100, Definition()))))
            {
                RegionInfo[] regions = LoaderFor(api.Url).LoadRegions();

                Assert.That(regions, Has.Length.EqualTo(1));
                RegionInfo region = regions[0];
                Assert.That(region.RegionID, Is.EqualTo(UUID.Parse("11111111-2222-3333-4444-555555555555")));
                Assert.That(region.RegionName, Is.EqualTo("Welcome Island"));
                Assert.That(region.RegionLocX, Is.EqualTo(1000u));
                Assert.That(region.RegionLocY, Is.EqualTo(1001u));
                Assert.That(region.InternalEndPoint.Port, Is.EqualTo(9102));
                Assert.That(region.InternalEndPoint.Address, Is.EqualTo(IPAddress.Any));
                Assert.That(region.ExternalHostName, Is.EqualTo("sim.example.org"));
                Assert.That(region.MasterAvatarAssignedUUID, Is.EqualTo(UUID.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")));
                Assert.That(region.MaxPhysPrimSize, Is.EqualTo(10));
                Assert.That(region.PrimLimitDefault, Is.EqualTo(15000));

                Assert.That(api.Count, Is.EqualTo(1));
                (string pathAndQuery, string authorization, string accept) = api.Request(0);
                Assert.That(pathAndQuery, Is.EqualTo("/v1/regions/by-port/9100"), "the process's http_listener_port, and no host unless one is configured");
                Assert.That(authorization, Is.EqualTo("Bearer " + Token));
                Assert.That(accept, Does.Contain("application/json"));
            }
        }

        [Test]
        public void TheHostIsAskedForWhenConfiguredAndATrailingSlashIsFine()
        {
            using (Api api = new Api(n => (200, Answer(9100, Definition(host: "region-a")))))
            {
                Assert.That(LoaderFor(api.Url + "/", host: "region-a").LoadRegions(), Has.Length.EqualTo(1));
                Assert.That(api.Request(0).PathAndQuery, Is.EqualTo("/v1/regions/by-port/9100?host=region-a"));
            }
        }

        [TestCase("/halcyon", "/halcyon/v1/regions/by-port/9100")]
        [TestCase("/halcyon/", "/halcyon/v1/regions/by-port/9100")]
        [TestCase("/proxy/to/api", "/proxy/to/api/v1/regions/by-port/9100")]
        [TestCase("/proxy/to/api/", "/proxy/to/api/v1/regions/by-port/9100")]
        [TestCase("", "/v1/regions/by-port/9100")]
        public void APathInTheAddressIsKeptSoAReverseProxysPrefixWorks(string prefix, string expected)
        {
            using (Api api = new Api(n => (200, Answer(9100, Definition()))))
            {
                Assert.That(LoaderFor(api.Url + prefix).LoadRegions(), Has.Length.EqualTo(1));
                Assert.That(api.Request(0).PathAndQuery, Is.EqualTo(expected));
            }
        }

        [Test]
        public void ARedirectIsNotFollowedAndTheTokenGoesNowhereElse()
        {
            using (Api target = new Api(n => (200, Answer(9100, Definition()))))
            using (Api redirector = new Api(n => (302, "{}"), location: target.Url + "/v1/regions/by-port/9100"))
            {
                Assert.That(LoaderFor(redirector.Url).LoadRegions(), Is.Null);
                Assert.That(redirector.Count, Is.EqualTo(1), "not retried: a redirect is an answer");
                Assert.That(target.Count, Is.Zero, "the redirect's target never saw the token");
            }
        }

        [Test]
        public void AnHttpAddressThatIsNotThisMachineWarnsOnceThatTheTokenCrossesTheNetworkInTheClear()
        {
            using (LogWatch log = new LogWatch())
            {
                LoaderFor("http://api.example.invalid:9701", attempts: 3).LoadRegions();

                string text = log.Text();
                Assert.That(text.Split(new[] { "crosses the network in the clear" }, StringSplitOptions.None).Length - 1, Is.EqualTo(1), "once, not at each attempt");
                Assert.That(text, Does.Contain("api.example.invalid").And.Not.Contain(Token));
            }

            using (LogWatch log = new LogWatch())
            using (Api api = new Api(n => (200, Answer(9100, Definition()))))
            {
                LoaderFor(api.Url).LoadRegions();
                Assert.That(log.Text(), Does.Not.Contain("in the clear"), "http to this machine is fine");
            }

            using (LogWatch log = new LogWatch())
            {
                LoaderFor("https://api.example.invalid:9701", attempts: 1).LoadRegions();
                Assert.That(log.Text(), Does.Not.Contain("in the clear"), "https is fine");
            }
        }

        [Test]
        public void WhenAHostIsAskedForEveryDefinitionMustBeThatHostAndOtherwiseTheLoadStops()
        {
            string answer = Answer(9100, Definition(host: "region-a"), Definition("22222222-2222-3333-4444-555555555555", "Other Isle", 1001, 1001, internalPort: 9103, host: "region-b"));
            using (Api api = new Api(n => (200, answer)))
            {
                Assert.That(LoaderFor(api.Url, host: "region-a").LoadRegions(), Is.Null, "a server that answers for another host as well is not trusted to have filtered");
            }

            using (Api api = new Api(n => (200, Answer(9100, Definition(host: "REGION-A")))))
            {
                Assert.That(LoaderFor(api.Url, host: "region-a").LoadRegions(), Has.Length.EqualTo(1), "host names are compared without case");
            }
        }

        [Test]
        public void AnEnabledDefinitionWithNoOwnerStopsTheLoadAndNoAccountIsAsked()
        {
            // The simulator would look for, or make, an account called Test User for it. A disabled one is skipped as always.
            using (LogWatch log = new LogWatch())
            using (Api api = new Api(n => (200, Answer(9100, Definition(owner: "00000000-0000-0000-0000-000000000000")))))
            {
                Assert.That(LoaderFor(api.Url).LoadRegions(), Is.Null);
                Assert.That(log.Text(), Does.Contain("has no owner").And.Contain("Test User").And.Contain("PUT /v1/regions/"));
            }

            using (Api api = new Api(n => (200, Answer(9100, Definition(owner: "00000000-0000-0000-0000-000000000000", enabled: false)))))
            {
                Assert.That(LoaderFor(api.Url).LoadRegions(), Is.Not.Null.And.Empty, "a switched-off definition is skipped whatever it holds");
            }
        }

        [TestCase("$HOME", Description = "a value the configuration reader replaces by an environment variable")]
        [TestCase("Bad\u200BName", Description = "a zero-width space")]
        [TestCase("Bad\u202EName", Description = "a bidirectional override")]
        [TestCase("Bad\uFFFFName", Description = "a non-character")]
        [TestCase("X", Description = "one character")]
        public void AnEnabledDefinitionWithANameTheApiWouldNotAcceptStopsTheLoadAndTheNameIsNotLogged(string name)
        {
            using (LogWatch log = new LogWatch())
            using (Api api = new Api(n => (200, Answer(9100, Definition(name: name)))))
            {
                Assert.That(LoaderFor(api.Url).LoadRegions(), Is.Null);
                Assert.That(log.Text(), Does.Contain("a name the API would not accept"));
                Assert.That(log.Text().Any(c => c == '\u200B' || c == '\u202E' || c == '\uFFFF'), Is.False, "compared by character: a culture-aware search ignores zero-width characters");
                Assert.That(log.Text().Contains("$HOME", StringComparison.Ordinal), Is.False);
            }
        }

        [Test]
        public void ADisabledDefinitionWithAnEscapeSequenceInItsNameIsNotLoggedRaw()
        {
            using (LogWatch log = new LogWatch())
            using (Api api = new Api(n => (200, Answer(9100, Definition(name: "Esc\\u001b[2JName", enabled: false)))))
            {
                Assert.That(LoaderFor(api.Url).LoadRegions(), Has.Length.EqualTo(0));
                Assert.That(log.Text().Any(c => c == '\u001b'), Is.False);
                Assert.That(log.Text(), Does.Contain("is disabled, so it is not started"));
            }
        }

        [TestCase("not-a-uuid", "11111111-2222-3333-4444-555555555555", Description = "an id that is not one")]
        [TestCase("11111111-2222-3333-4444-555555555555", "not-a-uuid", Description = "an owner that is not one")]
        public void AValueThatIsNotWhatItsFieldMustBeIsACleanRefusalNotAStackTrace(string id, string owner)
        {
            using (LogWatch log = new LogWatch())
            using (Api api = new Api(n => (200, Answer(9100, Definition(id: id, owner: owner)))))
            {
                Assert.That(LoaderFor(api.Url).LoadRegions(), Is.Null);
                Assert.That(log.Text(), Does.Contain("cannot read").And.Not.Contain("   at "));
            }
        }

        [Test]
        public void ANumberOutOfItsRangeIsACleanRefusal()
        {
            string tooBig = Answer(9100, Definition()).Replace("\"internalPort\":9102", "\"internalPort\":99999999999");
            using (Api api = new Api(n => (200, tooBig)))
            {
                Assert.That(LoaderFor(api.Url).LoadRegions(), Is.Null);
            }

            string badPort = Answer(9100, Definition()).Replace("\"internalPort\":9102", "\"internalPort\":70000");
            using (Api api = new Api(n => (200, badPort)))
            {
                Assert.That(LoaderFor(api.Url).LoadRegions(), Is.Null, "a port the API would not have written");
            }
        }

        [Test]
        public void TheDefaultPortIsTheDefaultHttpListenerPort()
        {
            using (Api api = new Api(n => (200, Answer(9000, Definition(httpPort: 9000)))))
            {
                Assert.That(LoaderFor(api.Url, port: null).LoadRegions(), Has.Length.EqualTo(1));
                Assert.That(api.Request(0).PathAndQuery, Is.EqualTo("/v1/regions/by-port/9000"));
            }
        }

        [Test]
        public void AListGivesOneRegionInfoForEachEnabledDefinition()
        {
            // Several regions per simulator are coming back: a second region of the process is another definition, not another setting.
            using (Api api = new Api(n => (200, Answer(9100, Definition(), Definition("22222222-2222-3333-4444-555555555555", "Second Isle", 1001, 1001, internalPort: 9103)))))
            {
                RegionInfo[] regions = LoaderFor(api.Url).LoadRegions();

                Assert.That(regions.Select(r => r.RegionName), Is.EqualTo(new[] { "Welcome Island", "Second Isle" }));
                Assert.That(regions.Select(r => r.InternalEndPoint.Port), Is.EqualTo(new[] { 9102, 9103 }));
            }
        }

        [Test]
        public void ADisabledDefinitionIsSkippedWithAnInfoLineAndTheOthersLoad()
        {
            using (LogWatch log = new LogWatch())
            using (Api api = new Api(n => (200, Answer(9100, Definition(), Definition("22222222-2222-3333-4444-555555555555", "Offline Isle", 1001, 1001, internalPort: 9103, enabled: false)))))
            {
                RegionInfo[] regions = LoaderFor(api.Url).LoadRegions();

                Assert.That(regions.Select(r => r.RegionName), Is.EqualTo(new[] { "Welcome Island" }));
                Assert.That(log.Text(), Does.Contain("Offline Isle").And.Contain("is disabled, so it is not started"));
            }
        }

        [Test]
        public void AProcessWhoseDefinitionsAreAllDisabledStartsWithNoRegionAndIsNotAnError()
        {
            using (Api api = new Api(n => (200, Answer(9100, Definition(enabled: false)))))
            {
                RegionInfo[] regions = LoaderFor(api.Url).LoadRegions();

                Assert.That(regions, Is.Not.Null, "null would halt the start; this is a region taken offline, which stays offline across a restart");
                Assert.That(regions, Is.Empty);
                Assert.That(api.Count, Is.EqualTo(1));
            }
        }

        [TestCase(401)]
        [TestCase(403)]
        [TestCase(404)]
        [TestCase(400)]
        [TestCase(409)]
        public void ARefusalStopsTheLoadAtOnceAndIsNotRetried(int status)
        {
            using (Api api = new Api(n => (status, "{\"error\":\"x\",\"message\":\"y\"}")))
            {
                Assert.That(LoaderFor(api.Url).LoadRegions(), Is.Null);
                Assert.That(api.Count, Is.EqualTo(1), "a wrong token or an unknown port will not get better by asking again");
            }
        }

        [Test]
        public void AnApiThatAnswersAnErrorForAWhileIsAskedAgainWithABoundedBackOff()
        {
            using (Api api = new Api(n => n < 3 ? (503, "{}") : (200, Answer(9100, Definition()))))
            {
                List<TimeSpan> waits = new List<TimeSpan>();
                RegionLoaderAdminApi loader = LoaderFor(api.Url, fast: false);
                loader.FirstDelay = TimeSpan.FromSeconds(1);
                loader.MaxDelay = TimeSpan.FromSeconds(3);
                loader.Sleep = waits.Add;

                Assert.That(loader.LoadRegions(), Has.Length.EqualTo(1));
                Assert.That(api.Count, Is.EqualTo(3));
                Assert.That(waits, Is.EqualTo(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) }));
            }
        }

        [Test]
        public void TheBackOffDoublesUpToItsCapAndTheAttemptsAreBounded()
        {
            using (Api api = new Api(n => (500, "{}")))
            {
                List<TimeSpan> waits = new List<TimeSpan>();
                RegionLoaderAdminApi loader = LoaderFor(api.Url, attempts: 5, fast: false);
                loader.FirstDelay = TimeSpan.FromSeconds(1);
                loader.MaxDelay = TimeSpan.FromSeconds(3);
                loader.Sleep = waits.Add;

                Assert.That(loader.LoadRegions(), Is.Null);
                Assert.That(api.Count, Is.EqualTo(5), "adminapi_attempts requests, no more");
                Assert.That(waits, Is.EqualTo(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3) }));
            }
        }

        [TestCase(0, 1)]
        [TestCase(-3, 1)]
        [TestCase(1000, 20)]
        public void TheNumberOfAttemptsIsKeptBetweenOneAndTwenty(int configured, int expected)
        {
            using (Api api = new Api(n => (500, "{}")))
            {
                Assert.That(LoaderFor(api.Url, attempts: configured).LoadRegions(), Is.Null);
                Assert.That(api.Count, Is.EqualTo(expected));
            }
        }

        [Test]
        public void AnApiThatIsNotRunningIsAskedAgainAndThenTheLoadFails()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            int sleeps = 0;
            RegionLoaderAdminApi loader = LoaderFor("http://127.0.0.1:" + closedPort, attempts: 3);
            loader.Sleep = _ => sleeps++;

            Assert.That(loader.LoadRegions(), Is.Null);
            Assert.That(sleeps, Is.EqualTo(2), "three attempts, a wait between each");
        }

        [Test]
        public void AnApiThatNeverAnswersIsTimedOutAndAskedAgain()
        {
            using (Api api = new Api(n => (200, Answer(9100, Definition())), delay: n => n == 1 ? Task.Delay(TimeSpan.FromSeconds(30)) : Task.CompletedTask))
            {
                RegionLoaderAdminApi loader = LoaderFor(api.Url);
                loader.Timeout = TimeSpan.FromMilliseconds(500);

                Assert.That(loader.LoadRegions(), Has.Length.EqualTo(1), "the second attempt was answered");
                Assert.That(api.Count, Is.EqualTo(2));
            }
        }

        [Test]
        public void DefinitionsOnTwoExternalHostsWithoutAHostSettingStopTheLoadAndWithOneTheApiIsAskedForIt()
        {
            string both = Answer(9100, Definition(host: "host-a"), Definition("22222222-2222-3333-4444-555555555555", "Other Isle", 1001, 1001, host: "host-b"));
            using (LogWatch log = new LogWatch())
            using (Api api = new Api(n => (200, both)))
            {
                Assert.That(LoaderFor(api.Url).LoadRegions(), Is.Null, "which region is this process's? the loader will not guess");
                Assert.That(log.Text(), Does.Contain("adminapi_host"));
            }
        }

        [Test]
        public void ADefinitionForAnotherPortStopsTheLoad()
        {
            using (Api api = new Api(n => (200, Answer(9100, Definition(httpPort: 9101)))))
            {
                Assert.That(LoaderFor(api.Url).LoadRegions(), Is.Null);
            }
        }

        [TestCase("{\"port\":9100,\"regions\":[]}", Description = "an empty list: nothing is defined for the port")]
        [TestCase("not json at all")]
        [TestCase("{\"port\":9100}")]
        [TestCase("{\"port\":9100,\"regions\":[{\"id\":\"11111111-2222-3333-4444-555555555555\"}]}", Description = "a definition missing its fields")]
        [TestCase("[]")]
        [TestCase("")]
        public void AnAnswerThatIsNoListOfDefinitionsStopsTheLoad(string body)
        {
            using (Api api = new Api(n => (200, body)))
            {
                Assert.That(LoaderFor(api.Url).LoadRegions(), Is.Null);
                Assert.That(api.Count, Is.EqualTo(1), "an answer this version cannot read is not retried");
            }
        }

        [TestCase(null, "x")]
        [TestCase("", "x")]
        [TestCase("   ", "x")]
        [TestCase("ftp://example.org", "x")]
        [TestCase("not a url", "x")]
        [TestCase("http://user:password@127.0.0.1:1", "x")]
        [TestCase("http://127.0.0.1:1", null)]
        [TestCase("http://127.0.0.1:1", "")]
        [TestCase("http://127.0.0.1:1", "   ")]
        public void AMissingOrUnusableSettingStopsTheLoadBeforeAnyRequest(string url, string token)
        {
            Assert.That(LoaderFor(url, token).LoadRegions(), Is.Null);
        }

        [Test]
        public void AnAnswerPastAMegabyteIsNotReadAndTheLoadStops()
        {
            string huge = Answer(9100, Definition(name: new string('x', 2 * 1024 * 1024)));
            using (Api api = new Api(n => (200, huge)))
            {
                Assert.That(LoaderFor(api.Url, attempts: 1).LoadRegions(), Is.Null);
            }
        }

        [Test]
        public void NoConfigurationSourceReturnsNoRegions()
        {
            Assert.That(new RegionLoaderAdminApi().LoadRegions(), Is.Null);
        }

        [Test]
        public void TheTokenIsNeverLoggedWhateverHappens()
        {
            using (LogWatch log = new LogWatch())
            {
                foreach (int status in new[] { 200, 401, 403, 404, 500 })
                {
                    using (Api api = new Api(n => (status, status == 200 ? Answer(9100, Definition(), Definition("22222222-2222-3333-4444-555555555555", "Off", 1001, 1001, enabled: false)) : "{}")))
                        LoaderFor(api.Url, attempts: 2).LoadRegions();
                }

                // Unreachable, and a URL that carries the token (a mistake the loader refuses).
                LoaderFor("http://127.0.0.1:1", attempts: 2).LoadRegions();
                LoaderFor("http://" + Token + "@127.0.0.1:1").LoadRegions();

                Assert.That(log.Text(), Does.Not.Contain(Token));
                Assert.That(log.Text(), Does.Not.Contain("Bearer"));
            }
        }
    }
}
