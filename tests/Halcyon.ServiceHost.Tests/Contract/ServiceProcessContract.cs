using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Halcyon.IntegrationTests;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests.Contract
{
    /// <summary>What a service tells the process contract about itself.</summary>
    public sealed class ServiceProcessSpec
    {
        /// <summary>The project, which is its folder under <c>artifacts/bin</c> and its assembly: <c>Halcyon.OfflineMessages</c>.</summary>
        public string Project { get; init; }

        /// <summary>The service's configuration section: <c>OfflineMessages</c>. Its settings are the environment variables <c>HALCYON__OFFLINEMESSAGES__KEY</c>.</summary>
        public string Section { get; init; }

        /// <summary>A token that passes the host's checks (24 characters or more, no whitespace, not one character repeated).</summary>
        public string Token { get; init; }

        /// <summary>A route of the service that needs the token and answers <c>GET</c> with 200: <c>/offline/v1/status</c>.</summary>
        public string ServiceRoute { get; init; }

        /// <summary>The settings the service cannot default besides the token (a connection string), as environment variables, with values that start it.</summary>
        public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    }

    /// <summary>
    /// A service's real executable in a child process of its own, started the way a container starts it: the settings in environment
    /// variables, the token in a file (a mounted secret), no settings file, a port from <see cref="ChildProcess.FreeTcpPort"/>. The pattern
    /// of <see cref="ServiceProcessContractTests"/>, usable on its own for a service's own process tests: <c>Start(port)</c> and then
    /// <c>process.Signal(ChildProcess.SigTerm)</c>, <c>process.Output()</c>, <c>process.ExitCode</c>. Disposing it ends every process it started and
    /// removes its directory.
    /// </summary>
    public sealed class ServiceProcessHarness : IDisposable
    {
        private readonly List<ChildProcess> m_processes = new List<ChildProcess>();

        public ServiceProcessHarness(ServiceProcessSpec spec)
        {
            Spec = spec;
            Directory = Path.Combine(Path.GetTempPath(), "halcyon-service-process-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);

            // A mounted secret: the token in a file of its own, with the newline an editor or echo adds.
            TokenFile = Path.Combine(Directory, "token");
            File.WriteAllText(TokenFile, spec.Token + "\n");
        }

        public ServiceProcessSpec Spec { get; }

        /// <summary>A directory of the test's own: the process's working directory, its token file and any settings file.</summary>
        public string Directory { get; }

        public string TokenFile { get; }

        /// <summary>The environment variable that sets a key of the service's section.</summary>
        public string Variable(string key)
        {
            return "HALCYON__" + Spec.Section.ToUpperInvariant() + "__" + key.ToUpperInvariant();
        }

        /// <summary>The environment of a process that starts: the service's required settings, the token file, loopback and the port.</summary>
        public Dictionary<string, string> Environment(int port)
        {
            Dictionary<string, string> environment = new Dictionary<string, string>(Spec.Environment)
            {
                { Variable("token_file"), TokenFile },
                { Variable("listen_address"), "127.0.0.1" },
                { Variable("port"), port.ToString() },
            };
            return environment;
        }

        /// <summary>Starts the service. <paramref name="extra"/> adds to or replaces environment variables; <paramref name="arguments"/> follow <c>-config=</c> (a file that is not there: everything is in the environment).</summary>
        public ChildProcess Start(int port, IDictionary<string, string> extra = null, params string[] arguments)
        {
            Dictionary<string, string> environment = Environment(port);
            if (extra != null)
            {
                foreach (KeyValuePair<string, string> pair in extra)
                    environment[pair.Key] = pair.Value;
            }

            return StartWith(Path.Combine(Directory, "not-there.toml"), environment, arguments);
        }

        /// <summary>Starts the service with a settings file of this text and exactly this environment.</summary>
        public ChildProcess StartWithFile(string toml, IDictionary<string, string> environment, params string[] arguments)
        {
            string file = Path.Combine(Directory, Spec.Section.ToLowerInvariant() + ".toml");
            File.WriteAllText(file, toml);
            return StartWith(file, environment, arguments);
        }

        private ChildProcess StartWith(string config, IDictionary<string, string> environment, string[] arguments)
        {
            string[] all = new string[arguments.Length + 1];
            all[0] = "-config=" + config;
            Array.Copy(arguments, 0, all, 1, arguments.Length);

            ChildProcess process = new ChildProcess(Spec.Project, Spec.Project, Directory, all, environment);
            m_processes.Add(process);
            return process;
        }

        /// <summary>The status of a GET, with the service's token when asked, or null when nothing answered.</summary>
        public async Task<int?> Get(string url, bool withToken = false)
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (withToken)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Spec.Token);
                try
                {
                    using (HttpResponseMessage response = await client.SendAsync(request))
                        return (int)response.StatusCode;
                }
                catch (HttpRequestException)
                {
                    return null;
                }
                catch (TaskCanceledException)
                {
                    return null;
                }
            }
        }

        public void Dispose()
        {
            foreach (ChildProcess process in m_processes)
                process.Dispose();
            if (System.IO.Directory.Exists(Directory))
            {
                try
                {
                    System.IO.Directory.Delete(Directory, true);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    /// <summary>
    /// What every service built on the host does as a real process, checked on the service's own executable: derive from this in the service's
    /// test project, give it the <see cref="ServiceProcessSpec"/>, and the service inherits every test (a second service's tests are three
    /// lines). The project compiles in <c>Contract/*.cs</c> and <c>ChildProcess.cs</c> (docs/service-host.md, "Testing a service") and needs
    /// the service's project built first (a project reference does that). Linux and macOS: the signal is kill(2).
    /// <para>
    /// The drain tests do not rely on wall-clock timing to <i>pass</i>: they wait for the log line that says a drain began, check state, and
    /// assert the process was still there and that the time since the signal is <b>at least</b> the drain, which a loaded machine can only make
    /// larger. A slow machine can fail a check that a fast one passes (the process drained out before the check ran); it cannot pass a drain
    /// that did not happen. The drain is 10 seconds for that margin.
    /// </para>
    /// </summary>
    [TestFixture]
    public abstract class ServiceProcessContractTests
    {
        private const int DrainSeconds = 10;

        private ServiceProcessHarness m_harness;

        /// <summary>The service under test.</summary>
        protected abstract ServiceProcessSpec Spec { get; }

        [SetUp]
        public void StartAHarness()
        {
            if (OperatingSystem.IsWindows())
                Assert.Ignore("SIGTERM is sent with kill(2).");

            m_harness = new ServiceProcessHarness(Spec);
        }

        [TearDown]
        public void EndTheHarness()
        {
            m_harness?.Dispose();
        }

        private static string Url(int port, string path)
        {
            return "http://127.0.0.1:" + port + path;
        }

        private void AssertNoSecretInTheOutput(ChildProcess process)
        {
            Assert.That(process.Output(), Does.Not.Contain(Spec.Token), "the token is never written to the log");
            Assert.That(process.Output(), Does.Not.Contain("Unhandled exception."), "no runtime crash dump");
        }

        [Test]
        public async Task AfterSigtermReadinessIs503AndTheServiceRouteStillAnswersForTheDrainThenTheExitCodeIsZero()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = m_harness.Start(port, null, "-shutdown_drain_seconds=" + DrainSeconds);
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            Stopwatch sinceSignal = Stopwatch.StartNew();
            process.Signal(ChildProcess.SigTerm);

            // The log line says the drain began: the checks below are of a drain that is under way, not of a guess at the time.
            await process.WaitForOutput("Draining for " + DrainSeconds + " s", TimeSpan.FromSeconds(30));
            Assert.That(process.Output(), Does.Contain("SIGTERM received").And.Contain("Draining for " + DrainSeconds + " s"), process.OutputTail());

            int? ready = null;
            for (int attempt = 0; attempt < 20 && ready != 503; attempt++)
            {
                ready = await m_harness.Get(Url(port, "/health/ready"));
                if (ready != 503)
                    await Task.Delay(100);
            }
            Assert.That(ready, Is.EqualTo(503), "readiness turns 503 as soon as the signal arrives\n" + process.OutputTail());
            Assert.That(await m_harness.Get(Url(port, "/health/live")), Is.EqualTo(200), "liveness stays up while it stops in an orderly way");
            Assert.That(await m_harness.Get(Url(port, Spec.ServiceRoute), withToken: true), Is.EqualTo(200), "a service route is still answered during the drain\n" + process.OutputTail());
            Assert.That(process.HasExited, Is.False, "it waits out the drain before it stops");

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(60)), Is.True, "it stops after the drain\n" + process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(0), process.OutputTail());
            Assert.That(sinceSignal.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(DrainSeconds - 0.5)), "the drain was waited out");
            AssertNoSecretInTheOutput(process);
        }

        [Test]
        public async Task ASecondSigtermDuringTheDrainIsIgnoredWithALogLineAndTheDrainRunsOnceToTheEnd()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = m_harness.Start(port, null, "-shutdown_drain_seconds=" + DrainSeconds);
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            Stopwatch sinceFirst = Stopwatch.StartNew();
            process.Signal(ChildProcess.SigTerm);
            await process.WaitForOutput("Draining for", TimeSpan.FromSeconds(30));

            process.Signal(ChildProcess.SigTerm);
            await process.WaitForOutput("already stopping", TimeSpan.FromSeconds(30));
            Assert.That(process.Output(), Does.Contain("already stopping").And.Contain("ignored"), process.OutputTail());

            // The second signal did not end the drain: the process is still there and still answering.
            Assert.That(process.HasExited, Is.False, "the second SIGTERM did not stop it\n" + process.OutputTail());
            Assert.That(await m_harness.Get(Url(port, "/health/live")), Is.EqualTo(200));

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(60)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(0), process.OutputTail());
            Assert.That(sinceFirst.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(DrainSeconds - 0.5)), "the whole drain was waited out, counted from the first signal");

            string output = process.Output();
            Assert.That(Regex.Matches(output, "Draining for").Count, Is.EqualTo(1), "the drain is not run twice");
            Assert.That(Regex.Matches(output, "SIGTERM received, stopping").Count, Is.EqualTo(1), "nor is the stop started twice");
            AssertNoSecretInTheOutput(process);
        }

        [Test]
        public async Task WithTheDefaultDrainOfZeroNothingIsAddedAndTheProcessStopsAtOnce()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = m_harness.Start(port);
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            Stopwatch sinceSignal = Stopwatch.StartNew();
            process.Signal(ChildProcess.SigTerm);

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(0), process.OutputTail());
            Assert.That(process.Output(), Does.Not.Contain("Draining"));
            Assert.That(sinceSignal.Elapsed, Is.LessThan(TimeSpan.FromSeconds(15)));
            AssertNoSecretInTheOutput(process);
        }

        [Test]
        public async Task AProcessWithNoFileIsConfiguredByTheEnvironmentAndTheCommandLineWinsAndNoValueIsLogged()
        {
            int[] ports = ChildProcess.FreeTcpPorts(2);
            int environmentPort = ports[0];
            int commandLinePort = ports[1];

            ChildProcess process = m_harness.Start(environmentPort, null, "-port=" + commandLinePort);

            await process.WaitForReady(commandLinePort, TimeSpan.FromSeconds(60));
            Assert.That(await m_harness.Get(Url(environmentPort, "/health/ready")), Is.Null, "the command line's port is the one that is open, not the environment's");

            string output = process.Output();
            Assert.That(output, Does.Contain("not-there.toml").And.Contain("using the defaults and the environment"));
            Assert.That(output, Does.Contain(m_harness.Variable("token_file")), "the variable is named");
            Assert.That(output, Does.Not.Contain(Spec.Token), "its value never is");
            foreach (KeyValuePair<string, string> required in Spec.Environment)
                Assert.That(output, Does.Not.Contain(required.Value), required.Key + "'s value is not logged");
        }

        [Test]
        public void EveryProblemIsAFatalLineAndTheExitCodeIsOne()
        {
            // No token at all.
            Dictionary<string, string> environment = m_harness.Environment(ChildProcess.FreeTcpPort());
            environment.Remove(m_harness.Variable("token_file"));
            ChildProcess process = m_harness.StartWithFile("[" + Spec.Section + "]\n", environment);

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(1), process.OutputTail());
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("[" + Spec.Section + "] token is not set"));
        }

        [Test]
        public void AListenAddressThatCannotBeResolvedIsExitCodeTwoAndNotAnAbort()
        {
            ChildProcess process = m_harness.Start(ChildProcess.FreeTcpPort(), new Dictionary<string, string> { { m_harness.Variable("listen_address"), "nohost.invalid" } });

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(2), process.OutputTail());
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("nohost.invalid"));
            AssertNoSecretInTheOutput(process);
        }

        [TestCase("port")]
        [TestCase("shutdown_drain_seconds")]
        [TestCase("request_timeout_seconds")]
        [TestCase("max_concurrent_connections")]
        public void AMistypedNumberIsAFatalLineAndExitCodeOneNotAWarningWithADefault(string key)
        {
            ChildProcess process = m_harness.Start(ChildProcess.FreeTcpPort(), new Dictionary<string, string> { { m_harness.Variable(key), "abc" } });

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(1), process.OutputTail());
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("[" + Spec.Section + "] " + key + " is not a whole number"));
            Assert.That(process.Output(), Does.Not.Contain("is not an integer"), "no warning that says a default was used instead");
        }

        [Test]
        public void ATokenWrittenInTheSettingsFileIsRefusedAtStartUpNamingTheKeyAndNeverTheValue()
        {
            Dictionary<string, string> environment = m_harness.Environment(ChildProcess.FreeTcpPort());
            environment.Remove(m_harness.Variable("token_file"));
            ChildProcess process = m_harness.StartWithFile("[" + Spec.Section + "]\ntoken = \"" + Spec.Token + "\"\n", environment);

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(1), process.OutputTail());
            Assert.That(process.Output(), Does.Contain("FATAL").And.Contain("sets token in [" + Spec.Section + "]").And.Contain(m_harness.Variable("token")).And.Contain("token_file"));
            Assert.That(process.Output(), Does.Not.Contain(Spec.Token));
        }

        [Test]
        public async Task ATokenInAMountedFileIsReadOnceWithItsNewlineStrippedAndTheServiceAnswersToIt()
        {
            int port = ChildProcess.FreeTcpPort();
            ChildProcess process = m_harness.Start(port);
            await process.WaitForReady(port, TimeSpan.FromSeconds(60));

            Assert.That(await m_harness.Get(Url(port, Spec.ServiceRoute), withToken: true), Is.EqualTo(200), process.OutputTail());
            Assert.That(await m_harness.Get(Url(port, Spec.ServiceRoute), withToken: false), Is.EqualTo(401));
            AssertNoSecretInTheOutput(process);
        }
    }
}
