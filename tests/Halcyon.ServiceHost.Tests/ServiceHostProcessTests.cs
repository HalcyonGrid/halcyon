using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Halcyon.IntegrationTests;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// The host in a real process (brief 37 stage 1 item 1b and 1c): the first service built on it, <c>Halcyon.OfflineMessages</c>, started
    /// as the images start it. SIGTERM turns readiness to 503 while a service route still answers for the drain, then the exit code is 0;
    /// the environment configures a process with no file; a problem is a fatal log line and exit code 1. Linux and macOS (the signal is
    /// kill(2), as in the inventory service's drain test).
    /// </summary>
    [TestFixture]
    public class ServiceHostProcessTests
    {
        private const string Token = "process-test-token-0123456789";
        private const string Connection = "Server=never-opened;Database=none;Password=process-test-db-password;";

        private string m_directory;
        private readonly List<ChildProcess> m_processes = new List<ChildProcess>();

        [SetUp]
        public void Setup()
        {
            if (OperatingSystem.IsWindows())
                Assert.Ignore("SIGTERM is sent with kill(2).");

            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-servicehost-process-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            // A mounted secret: the token in a file of its own, with the newline an editor adds.
            File.WriteAllText(Path.Combine(m_directory, "token"), Token + "\n");
        }

        [TearDown]
        public void TearDown()
        {
            foreach (ChildProcess process in m_processes)
                process.Dispose();
            if (m_directory != null && Directory.Exists(m_directory))
                Directory.Delete(m_directory, true);
        }

        private ChildProcess Start(string toml, IDictionary<string, string> environment = null, params string[] arguments)
        {
            string file = Path.Combine(m_directory, "offlinemessages.toml");
            File.WriteAllText(file, toml);

            string[] all = new string[arguments.Length + 1];
            all[0] = "-config=" + file;
            Array.Copy(arguments, 0, all, 1, arguments.Length);

            ChildProcess process = new ChildProcess("Halcyon.OfflineMessages", "Halcyon.OfflineMessages", m_directory, all, environment);
            m_processes.Add(process);
            return process;
        }

        private string Toml(int port, int drainSeconds = 0)
        {
            return "[OfflineMessages]\n" +
                "listen_address = \"127.0.0.1\"\n" +
                "port = " + port + "\n" +
                "token_file = \"" + Path.Combine(m_directory, "token") + "\"\n" +
                "core_connection_string = \"" + Connection + "\"\n" +
                "shutdown_drain_seconds = " + drainSeconds + "\n";
        }

        private static async Task<int?> Status(string url, bool withToken)
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (withToken)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
                try
                {
                    using (HttpResponseMessage response = await client.SendAsync(request))
                        return (int)response.StatusCode;
                }
                catch (HttpRequestException)
                {
                    return null;
                }
            }
        }

        [Test]
        public async Task AfterSigtermReadinessIs503AndAServiceRouteStillAnswersForTheDrainThenTheExitCodeIsZero()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = Start(Toml(port, drainSeconds: 4));
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            Stopwatch sinceSignal = Stopwatch.StartNew();
            process.Signal(ChildProcess.SigTerm);

            // Within the drain: a balancer's poll says "not ready", and a call that still arrives is still answered.
            int? ready = null;
            for (int attempt = 0; attempt < 20 && ready != 503; attempt++)
            {
                ready = await ChildProcess.TryGetStatus("http://127.0.0.1:" + port + "/health/ready");
                if (ready != 503)
                    await Task.Delay(100);
            }
            Assert.That(ready, Is.EqualTo(503), "readiness turns 503 as soon as the signal arrives\n" + process.OutputTail());
            Assert.That(await ChildProcess.TryGetStatus("http://127.0.0.1:" + port + "/health/live"), Is.EqualTo(200), "liveness stays up while it stops in an orderly way");
            Assert.That(await Status("http://127.0.0.1:" + port + "/offline/v1/status", true), Is.EqualTo(200), "a service route is still answered during the drain\n" + process.OutputTail());
            Assert.That(process.HasExited, Is.False, "it waits out the drain before it stops");

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(20)), Is.True, "it stops after the drain\n" + process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(0), process.OutputTail());
            Assert.That(sinceSignal.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(3.5)), "the drain was waited out");
            Assert.That(process.Output(), Does.Contain("SIGTERM received").And.Contain("Draining for 4 s"));
        }

        [Test]
        public async Task WithTheDefaultDrainOfZeroNothingIsAddedAndTheProcessStopsAtOnce()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = Start(Toml(port));
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            Stopwatch sinceSignal = Stopwatch.StartNew();
            process.Signal(ChildProcess.SigTerm);

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(15)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(0), process.OutputTail());
            Assert.That(sinceSignal.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
            Assert.That(process.Output(), Does.Not.Contain("Draining"));
        }

        [Test]
        public async Task AProcessWithNoFileIsConfiguredByTheEnvironmentAndTheCommandLineWinsAndNoValueIsLogged()
        {
            int environmentPort = ChildProcess.FreeTcpPort();
            int commandLinePort = ChildProcess.FreeTcpPort();
            Dictionary<string, string> environment = new Dictionary<string, string>
            {
                { "HALCYON__OFFLINEMESSAGES__TOKEN", Token },
                { "HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING", Connection },
                { "HALCYON__OFFLINEMESSAGES__PORT", environmentPort.ToString() },
                { "HALCYON__OFFLINEMESSAGES__LISTEN_ADDRESS", "127.0.0.1" },
            };

            // No file at all: -config names one that is not there.
            ChildProcess process = new ChildProcess("Halcyon.OfflineMessages", "Halcyon.OfflineMessages", m_directory,
                new[] { "-config=" + Path.Combine(m_directory, "not-there.toml"), "-port=" + commandLinePort }, environment);
            m_processes.Add(process);

            await process.WaitForReady(commandLinePort, TimeSpan.FromSeconds(60));
            Assert.That(await ChildProcess.TryGetStatus("http://127.0.0.1:" + environmentPort + "/health/ready"), Is.Null,
                "the command line's port is the one that is open, not the environment's");

            string output = process.Output();
            Assert.That(output, Does.Contain("not-there.toml").And.Contain("using the defaults and the environment"));
            Assert.That(output, Does.Contain("HALCYON__OFFLINEMESSAGES__TOKEN"), "the variable is named");
            Assert.That(output, Does.Not.Contain(Token), "its value never is");
            Assert.That(output, Does.Not.Contain("process-test-db-password"), "nor is the connection string");
        }

        // Start-up and stop failures (docs/service-host.md, "Exit codes"): each is logged without the exception's message and ends the
        // process with its documented code, never a runtime abort (134) and a stack trace.

        private const string FaultSecret = "the-secret-in-the-exception-message";

        private ChildProcess StartTestService(string fault, int port, params string[] arguments)
        {
            string[] all = new string[arguments.Length + 2];
            all[0] = "-config=" + Path.Combine(m_directory, "not-there.toml");
            all[1] = "-port=" + port;
            Array.Copy(arguments, 0, all, 2, arguments.Length);

            ChildProcess process = new ChildProcess("Halcyon.ServiceHost.TestService", "Halcyon.ServiceHost.TestService", m_directory, all,
                new Dictionary<string, string> { { "HALCYON_TESTSERVICE_FAULT", fault } });
            m_processes.Add(process);
            return process;
        }

        private static void AssertEndedCleanly(ChildProcess process, int expectedCode)
        {
            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(expectedCode), process.OutputTail());
            Assert.That(process.Output(), Does.Not.Contain(FaultSecret), "an exception's message is never written");
            Assert.That(process.Output(), Does.Not.Contain("Unhandled exception."), "no runtime crash dump");
        }

        [Test]
        public void AListenAddressThatCannotBeResolvedIsExitCodeTwoAndNotAnAbort()
        {
            ChildProcess process = Start(Toml(ChildProcess.FreeTcpPort()).Replace("127.0.0.1", "nohost.invalid"));

            AssertEndedCleanly(process, 2);
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("nohost.invalid"));
        }

        [TestCase("start-throws")]
        [TestCase("start-throws-io")]
        public void AHostedServiceThatThrowsWhenItStartsIsExitCodeThreeWhateverTheExceptionType(string fault)
        {
            ChildProcess process = StartTestService(fault, ChildProcess.FreeTcpPort());

            AssertEndedCleanly(process, 3);
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("failed to start"), "the exception's type is logged, so an operator can look it up");
            Assert.That(process.Output(), Does.Not.Contain("Could not listen"), "a hosted service's failure is not a listen failure");
        }

        [Test]
        public async Task AHostedServiceThatThrowsWhenItStopsIsExitCodeOne()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = StartTestService("stop-throws", port);
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            process.Signal(ChildProcess.SigTerm);

            AssertEndedCleanly(process, 1);
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("could not stop"));
        }

        [Test]
        public void AThreadThatIsNotServingARequestCrashingIsLoggedAndExitCodeFour()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = StartTestService("thread-crash", port);

            AssertEndedCleanly(process, 4);
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("InvalidOperationException"));
        }

        // The drain and the stop (docs/service-host.md, "Shutdown")

        [Test]
        public async Task ASecondSigtermDuringTheDrainIsIgnoredWithALogLineAndTheDrainRunsOnceToTheEnd()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = StartTestService("", port, "-shutdown_drain_seconds=8");
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            Stopwatch sinceFirst = Stopwatch.StartNew();
            process.Signal(ChildProcess.SigTerm);
            await process.WaitForOutput("Draining for 8 s", TimeSpan.FromSeconds(30));
            Assert.That(process.Output(), Does.Contain("Draining for 8 s"), process.OutputTail());

            process.Signal(ChildProcess.SigTerm);
            await process.WaitForOutput("already stopping", TimeSpan.FromSeconds(30));
            Assert.That(process.Output(), Does.Contain("already stopping").And.Contain("ignored"), process.OutputTail());

            // The second signal did not end the drain: the process is still there and still answering.
            Assert.That(process.HasExited, Is.False, "the second SIGTERM did not stop it\n" + process.OutputTail());
            Assert.That(await ChildProcess.TryGetStatus("http://127.0.0.1:" + port + "/health/live"), Is.EqualTo(200));

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(60)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(0), process.OutputTail());
            Assert.That(sinceFirst.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(7.5)), "the whole drain was waited out, from the first signal");

            string output = process.Output();
            Assert.That(System.Text.RegularExpressions.Regex.Matches(output, "Draining for").Count, Is.EqualTo(1), "the drain is not run twice");
            Assert.That(System.Text.RegularExpressions.Regex.Matches(output, "SIGTERM received, stopping").Count, Is.EqualTo(1), "nor is the stop started twice");
        }

        [Test]
        public async Task ARequestThatNeverEndsIsCutOffWhenTheStopTimeoutEndsAndTheStopIsStillClean()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = StartTestService("hung-request", port, "-shutdown_timeout_seconds=2");
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            using (System.Net.Http.HttpClient client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(2) })
            using (System.Net.Http.HttpRequestMessage request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, "http://127.0.0.1:" + port + "/test/hang"))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestSettings.GoodToken);
                Task<System.Net.Http.HttpResponseMessage> hung = client.SendAsync(request);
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

        [Test]
        public void ATokenWrittenInTheSettingsFileIsRefusedAtStartUpNamingTheKeyAndNeverTheValue()
        {
            ChildProcess process = Start(Toml(ChildProcess.FreeTcpPort()).Replace("token_file = ", "token = \"" + Token + "\"\n#token_file = "));

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(1), process.OutputTail());
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("sets token in [OfflineMessages]").And.Contain("HALCYON__OFFLINEMESSAGES__TOKEN").And.Contain("token_file"));
            Assert.That(process.Output(), Does.Not.Contain(Token));
        }

        [Test]
        public async Task ATokenInAMountedFileIsReadOnceWithItsNewlineStrippedAndTheServiceAnswersToIt()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = Start(Toml(port));
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            Assert.That(await Status("http://127.0.0.1:" + port + "/offline/v1/status", true), Is.EqualTo(200), process.OutputTail());
            Assert.That(process.Output(), Does.Not.Contain(Token));
        }

        [TestCase("PORT")]
        [TestCase("SHUTDOWN_DRAIN_SECONDS")]
        public void AMistypedNumberIsAFatalLineAndExitCodeOneNotAWarningWithADefault(string key)
        {
            ChildProcess process = Start(Toml(ChildProcess.FreeTcpPort()), new Dictionary<string, string> { { "HALCYON__OFFLINEMESSAGES__" + key, "abc" } });

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(1), process.OutputTail());
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("[OfflineMessages] " + key.ToLowerInvariant() + " is not a whole number"));
            Assert.That(process.Output(), Does.Not.Contain("using the default"));
        }

        [Test]
        public void EveryProblemIsAFatalLineAndTheExitCodeIsOne()
        {
            // No token and no connection string.
            ChildProcess process = Start("[OfflineMessages]\nlisten_address = \"127.0.0.1\"\nport = " + ChildProcess.FreeTcpPort() + "\n");

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(1));
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("[OfflineMessages] token is not set").And.Contain("[OfflineMessages] core_connection_string is not set"));
        }
    }
}
