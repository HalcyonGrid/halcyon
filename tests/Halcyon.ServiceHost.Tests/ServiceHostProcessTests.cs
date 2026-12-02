using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Halcyon.IntegrationTests;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// The host's own tests in a real process (brief 37 stage 1 items 1b and 1c), on <c>Halcyon.ServiceHost.TestService</c>, a trivial service
    /// that can be told to fail in each way a service can (<c>HALCYON_TESTSERVICE_FAULT</c>). The cases every service shares (SIGTERM and the
    /// drain, a second SIGTERM, the environment and the command line, exit codes 1 and 2) are <see cref="ServiceProcessContractTests"/>, which
    /// the real services' own test projects derive from; <see cref="HostProcessContractTests"/> runs them on the test service. What is here
    /// needs a fault the real services do not have: a hosted service that throws, a thread that crashes, a request that never ends.
    /// </summary>
    [TestFixture]
    public class ServiceHostProcessTests
    {
        private const string FaultSecret = "the-secret-in-the-exception-message";

        private ServiceProcessHarness m_harness;

        [SetUp]
        public void StartAHarness()
        {
            if (OperatingSystem.IsWindows())
                Assert.Ignore("SIGTERM is sent with kill(2).");

            m_harness = new ServiceProcessHarness(HostProcessContractTests.TestServiceSpec);
        }

        [TearDown]
        public void EndTheHarness()
        {
            m_harness?.Dispose();
        }

        private ChildProcess Start(string fault, int port, params string[] arguments)
        {
            return m_harness.Start(port, new Dictionary<string, string> { { "HALCYON_TESTSERVICE_FAULT", fault } }, arguments);
        }

        private static void AssertEndedCleanly(ChildProcess process, int expectedCode)
        {
            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(expectedCode), process.OutputTail());
            Assert.That(process.Output(), Does.Not.Contain(FaultSecret), "an exception's message is never written");
            Assert.That(process.Output(), Does.Not.Contain("Unhandled exception."), "no runtime crash dump");
        }

        [TestCase("start-throws")]
        [TestCase("start-throws-io")]
        public void AHostedServiceThatThrowsWhenItStartsIsExitCodeThreeWhateverTheExceptionType(string fault)
        {
            ChildProcess process = Start(fault, ChildProcess.FreeTcpPort());

            AssertEndedCleanly(process, 3);
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("failed to start"), "the exception's type is logged, so an operator can look it up");
            Assert.That(process.Output(), Does.Not.Contain("Could not listen"), "a hosted service's failure is not a listen failure");
        }

        [Test]
        public async Task AHostedServiceThatThrowsWhenItStopsIsExitCodeOne()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = Start("stop-throws", port);
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            process.Signal(ChildProcess.SigTerm);

            AssertEndedCleanly(process, 1);
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("could not stop"));
        }

        [Test]
        public void AThreadThatIsNotServingARequestCrashingIsLoggedAndExitCodeFour()
        {
            ChildProcess process = Start("thread-crash", ChildProcess.FreeTcpPort());

            AssertEndedCleanly(process, 4);
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("InvalidOperationException"));
        }

        [Test]
        public void AnExceptionFromReadingTheSettingsIsExitCodeOneAndNotARuntimeAbortWithTheMessageInTheDump()
        {
            ChildProcess process = Start("read-throws", ChildProcess.FreeTcpPort());

            AssertEndedCleanly(process, 1);
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("FormatException"), process.OutputTail());
        }

        [Test]
        public async Task AServiceWithItsLog4NetConfigurationDoesNotWarn()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = Start("", port);
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));
            process.Signal(ChildProcess.SigTerm);

            AssertEndedCleanly(process, 0);
            Assert.That(process.Output(), Does.Not.Contain("no log4net configuration"));
        }

        [Test]
        public void ABackgroundServiceThatThrowsAfterStartUpIsLoggedByTypeAndTheProcessEndsWithExitCodeFour()
        {
            ChildProcess process = Start("background-throws", ChildProcess.FreeTcpPort());

            AssertEndedCleanly(process, 4);
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("BackgroundThatThrows").And.Contain("InvalidOperationException"), process.OutputTail());
        }

        [Test]
        public async Task ABackgroundServiceThatEndsByCancellationWhenTheServiceStopsIsNotACrash()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = Start("background-ok", port);
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));
            await Task.Delay(1500);
            Assert.That(process.HasExited, Is.False, "a background service that is only waiting is not a fault\n" + process.OutputTail());

            process.Signal(ChildProcess.SigTerm);

            AssertEndedCleanly(process, 0);
            Assert.That(process.Output(), Does.Not.Contain("FATAL"));
        }

        [Test]
        public async Task AHostedServiceThatImplementsTheLifecycleInterfaceGetsEveryHookInTheOrderTheHostCallsThem()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = Start("lifecycle", port);
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));
            process.Signal(ChildProcess.SigTerm);

            AssertEndedCleanly(process, 0);
            string output = process.Output();
            int last = -1;
            foreach (string hook in new[] { "StartingAsync", "StartAsync", "StartedAsync", "StoppingAsync", "StopAsync", "StoppedAsync" })
            {
                int at = output.IndexOf("LIFECYCLE " + hook, StringComparison.Ordinal);
                Assert.That(at, Is.GreaterThan(last), hook + " ran, after the one before it\n" + process.OutputTail());
                last = at;
            }
        }

        [TestCase("starting-throws", "StartingAsync")]
        [TestCase("started-throws", "StartedAsync")]
        public void AHookThatThrowsIsExitCodeThreeLikeStartAsyncAndItsMessageIsNeverLogged(string fault, string hook)
        {
            ChildProcess process = Start(fault, ChildProcess.FreeTcpPort());

            AssertEndedCleanly(process, 3);
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("failed to start").And.Contain("Lifecycle").And.Contain("InvalidOperationException"), process.OutputTail());
        }

        [Test]
        public async Task ARequestThatNeverEndsIsCutOffWhenTheStopTimeoutEndsAndTheStopIsStillClean()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = Start("hung-request", port, "-shutdown_timeout_seconds=2");
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) })
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + port + "/test/hang"))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestSettings.GoodToken);
                Task<HttpResponseMessage> hung = client.SendAsync(request);
                await Task.Delay(1000);
                Assert.That(hung.IsCompleted, Is.False, "the request is in flight");

                Stopwatch sinceSignal = Stopwatch.StartNew();
                process.Signal(ChildProcess.SigTerm);

                Assert.That(process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, "it does not wait for ever for a request that never ends\n" + process.OutputTail());
                Assert.That(process.ExitCode, Is.EqualTo(0), process.OutputTail());
                Assert.That(sinceSignal.Elapsed, Is.LessThan(TimeSpan.FromSeconds(20)));
                Assert.That(process.Output(), Does.Not.Contain(FaultSecret));
            }
        }

        [TestCase("start-hangs", 12)]
        [TestCase("start-hangs-token", 8)]
        public async Task SigtermWhileAHostedServiceIsStillStartingStopsTheStartWithoutADrainAndExitsZeroWithinABoundedTime(string fault, int maximumSeconds)
        {
            ChildProcess process = Start(fault, ChildProcess.FreeTcpPort(), "-shutdown_drain_seconds=60", "-shutdown_timeout_seconds=2");
            await process.WaitForOutput("START-HUNG", TimeSpan.FromSeconds(60));

            Stopwatch sinceSignal = Stopwatch.StartNew();
            process.Signal(ChildProcess.SigTerm);

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(maximumSeconds + 20)), Is.True, "a start that hangs does not hold the process until SIGKILL\n" + process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(0), process.OutputTail());
            Assert.That(sinceSignal.Elapsed.TotalSeconds, Is.LessThan(maximumSeconds), "bounded by shutdown_timeout_seconds, not by the 60 s drain\n" + process.OutputTail());
            Assert.That(process.Output(), Does.Contain("SIGTERM received").And.Contain("before it was listening"), process.OutputTail());
            Assert.That(process.Output(), Does.Not.Contain("Draining"), "nothing was listening, so there is nothing to drain");
            Assert.That(process.Output(), Does.Not.Contain("Listening on"));
            Assert.That(process.Output(), Does.Not.Contain("FATAL"));
        }

        [Test]
        public async Task AStoreStoppedAfterARequestThatNeverEndsIsNotHandedACancelledToken()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = Start("store-after-hung-request", port, "-shutdown_timeout_seconds=2");
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) })
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + port + "/test/hang"))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestSettings.GoodToken);
                Task<HttpResponseMessage> hung = client.SendAsync(request);
                await Task.Delay(1000);

                process.Signal(ChildProcess.SigTerm);

                AssertEndedCleanly(process, 0);
                // Kestrel waited its 2 s for the request and cut it off; the store still had a token of its own to flush with.
                Assert.That(process.Output(), Does.Contain("STOPTOKEN cancelled=False").And.Contain("STOPPED"), process.OutputTail());
            }
        }

        [Test]
        public async Task AStoreThatNeedsLongerThanTheRequestTimeoutToStopIsGivenItsOwnBudgetAndStopsCleanly()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = Start("store-slow-stop", port, "-shutdown_timeout_seconds=2");
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            process.Signal(ChildProcess.SigTerm);

            AssertEndedCleanly(process, 0);
            Assert.That(process.Output(), Does.Contain("STOPPED"), "the 4 s stop was not cut at the 2 s of shutdown_timeout_seconds\n" + process.OutputTail());
        }

        [TestCase("store-never-stops")]
        [TestCase("store-slow-stop")]
        public async Task AStopThatEndsByTheHostedServiceBudgetIsReportedAsATimeoutAndIsExitCodeOne(string fault)
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = Start(fault, port, "-hosted_service_stop_timeout_seconds=2");
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            Stopwatch sinceSignal = Stopwatch.StartNew();
            process.Signal(ChildProcess.SigTerm);

            AssertEndedCleanly(process, 1);
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("did not stop within 2 s"), process.OutputTail());
            Assert.That(process.Output(), Does.Not.Contain("TaskCanceledException"), "a timeout is said as a timeout, not as an exception type");
            Assert.That(sinceSignal.Elapsed, Is.LessThan(TimeSpan.FromSeconds(20)));
        }
    }

    /// <summary>
    /// A service that exempts routes from the token, as a real process (docs/service-host.md, "Routes that need no token"): the public pages and the hook answer with no
    /// token, everything near them is refused with the one 401, the start-up log lists the templates, and a declaration the host refuses is a start-up failure.
    /// </summary>
    [TestFixture]
    public class ExemptRoutesProcessTests
    {
        private ServiceProcessHarness m_harness;

        [SetUp]
        public void StartAHarness()
        {
            m_harness = new ServiceProcessHarness(HostProcessContractTests.TestServiceSpec);
        }

        [TearDown]
        public void EndTheHarness()
        {
            m_harness?.Dispose();
        }

        private ChildProcess Start(string fault, int port)
        {
            return m_harness.Start(port, new Dictionary<string, string> { { "HALCYON_TESTSERVICE_FAULT", fault } });
        }

        [Test]
        public async Task TheDeclaredRoutesAnswerWithNoTokenAndNothingNearThemDoesWhileTheLogListsThemAndNoSecret()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = Start("exempt", port);
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));
            string url = "http://127.0.0.1:" + port;

            await ExemptContract.Assert(url, TestSettings.GoodToken, TestService.Exemptions(), new[]
            {
                new ExemptProbe("GET", "/pages/about"),
                new ExemptProbe("HEAD", "/pages/about"),
                new ExemptProbe("GET", "/terms"),
                new ExemptProbe("HEAD", "/terms"),
                new ExemptProbe("POST", "/hook/" + TestService.HookSecret + "/save/", 200, "{}", "/hook/" + TestService.HookSecret + "x/save/"),
            });
            Assert.That(await m_harness.Get(url + "/test/ok"), Is.EqualTo(401), "the service's own route still needs the token");
            Assert.That(await m_harness.Get(url + "/test/ok", withToken: true), Is.EqualTo(200));

            string output = process.Output();
            Assert.That(output, Does.Contain("GET,HEAD /pages/* (public)").And.Contain("GET,HEAD /terms (public)").And.Contain("POST /hook/* (self-authenticated)"));
            Assert.That(output, Does.Not.Contain(TestSettings.GoodToken));
            Assert.That(output, Does.Not.Contain(TestService.HookSecret), "a request's path, and the secret in it, is never logged");
        }

        [Test]
        public async Task AServiceThatDeclaresNothingRefusesEveryPathButTheHealthPathsEvenWithTheExemptionsCodeInTheSameExecutable()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = Start(String.Empty, port);
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            await ExemptContract.Assert("http://127.0.0.1:" + port, TestSettings.GoodToken, Array.Empty<TokenExemptRoute>(), Array.Empty<ExemptProbe>());
            Assert.That(process.Output(), Does.Not.Contain("without the token"));
        }

        [TestCase("exempt-health", "GET /health/live")]
        [TestCase("exempt-admin", "POST /v1/*")]
        public void ADeclarationThatCollidesWithAReservedPathIsAFatalLineAndExitCodeThree(string fault, string template)
        {
            ChildProcess process = Start(fault, ChildProcess.FreeTcpPort());

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(3), process.OutputTail());
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain(template).And.Contain("reserved"));
            Assert.That(process.Output(), Does.Not.Contain(TestSettings.GoodToken));
        }
    }

    /// <summary>The process contract every service inherits, on the host's test service.</summary>
    public class HostProcessContractTests : ServiceProcessContractTests
    {
        public static readonly ServiceProcessSpec TestServiceSpec = new ServiceProcessSpec
        {
            Project = "Halcyon.ServiceHost.TestService",
            Section = TestSettings.SectionName,
            Token = TestSettings.GoodToken,
            ServiceRoute = "/test/ok",
        };

        protected override ServiceProcessSpec Spec { get { return TestServiceSpec; } }
    }

    /// <summary>The health, token, rotation and path contracts every service inherits, on the host's test service.</summary>
    public class HostHttpContractTests : ServiceContractTests<TestSettings>
    {
        protected override ServiceDefinition<TestSettings> Definition { get { return TestService.Definition(); } }

        protected override string ServiceRoute { get { return "/test/ok"; } }

        protected override TestSettings ValidSettings()
        {
            return new TestSettings();
        }
    }

    /// <summary>The start-up failure contract every service inherits, on the host's test service.</summary>
    public class HostStartupContractTests : ServiceStartupContractTests<TestSettings>
    {
        protected override ServiceDefinition<TestSettings> Definition { get { return TestService.Definition(); } }

        protected override string Token { get { return TestSettings.GoodToken; } }

        protected override Hashtable ValidEnvironment()
        {
            return new Hashtable { { "HALCYON__TESTSERVICE__TOKEN", TestSettings.GoodToken } };
        }
    }
}
