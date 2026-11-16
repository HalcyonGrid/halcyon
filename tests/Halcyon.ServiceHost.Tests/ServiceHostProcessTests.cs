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

        private static string Toml(int port, int drainSeconds = 0)
        {
            return "[OfflineMessages]\n" +
                "listen_address = \"127.0.0.1\"\n" +
                "port = " + port + "\n" +
                "token = \"" + Token + "\"\n" +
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
