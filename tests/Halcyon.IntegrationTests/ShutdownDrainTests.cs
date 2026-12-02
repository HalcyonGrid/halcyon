using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework.Communications.Clients;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The drain window of the grid servers (ADR 0032 point 6, ADR 0028, handoff brief 35 stage 5): on SIGTERM readiness turns 503 at once, and a process with
    /// <c>shutdown_drain_seconds</c> keeps answering for that long before it stops, so a balancer that polls every few seconds sends no request to a closed port. The inventory
    /// service has had this since brief 34 (<c>InventoryScaleTests</c>); this is the user, grid and messaging servers, which stood on <c>BaseHalcyonServer</c> and stopped at once.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class ShutdownDrainTests
    {
        private const int DrainSeconds = 3;

        private static Dictionary<string, string> Drain(string section)
        {
            return new Dictionary<string, string> { { "HALCYON__" + section + "__SHUTDOWN_DRAIN_SECONDS", DrainSeconds.ToString() } };
        }

        private static async Task<int?> Ready(int port)
        {
            return await ChildProcess.TryGetStatus("http://127.0.0.1:" + port + "/health/ready");
        }

        private static async Task<int?> Live(int port)
        {
            return await ChildProcess.TryGetStatus("http://127.0.0.1:" + port + "/health/live");
        }

        /// <summary>Signals the process, waits for readiness to say 503, and checks that it still answers for the drain and then exits with 0 after about that long.</summary>
        private static async Task StopAndWatch(string what, ChildProcess process, int port, Func<Task> anotherCall = null)
        {
            DateTime signalled = DateTime.UtcNow;
            process.Signal(ChildProcess.SigTerm);

            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            int? ready = null;
            while (DateTime.UtcNow < deadline)
            {
                ready = await Ready(port);
                if (ready == 503)
                    break;
                await Task.Delay(50);
            }
            Assert.That(ready, Is.EqualTo(503), what + ": readiness turns 503 at once, within the drain\n" + process.OutputTail());
            Assert.That(await Live(port), Is.EqualTo(200), what + ": the listener still answers while it drains");
            if (anotherCall != null)
                Assert.DoesNotThrow(() => anotherCall().GetAwaiter().GetResult(), what + ": an XML-RPC call is still answered");
            Assert.That(process.HasExited, Is.False, what + " has not stopped yet");

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, what + " never stopped\n" + process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(0), what);
            Assert.That(DateTime.UtcNow - signalled, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(DrainSeconds - 0.5)), what + " waited out the drain before it stopped");
        }

        [Test]
        public async Task TheMessagingGridAndUserServersKeepAnsweringForTheirDrainAndThenExitZero()
        {
            using TestGrid grid = await TestGrid.Start(
                userServerEnvironment: Drain("USERSERVER"), gridServerEnvironment: Drain("GRIDSERVER"), messagingServerEnvironment: Drain("MESSAGINGSERVER"));

            // In the order a rolling stop would: nothing a process still needs has gone.
            await StopAndWatch("the messaging server", grid.MessagingServer, grid.Endpoints.MessagingServerPort);
            await StopAndWatch("the grid server", grid.GridServer, grid.Endpoints.GridServerPort);
            await StopAndWatch("the user server", grid.UserServer, grid.Endpoints.UserServerPort,
                () => Task.Run(() => AuthClient.VerifySession(grid.LoginUri, UUID.Random(), UUID.Random(), GridEndpoints.Key, 10000)));
        }

        [Test]
        public async Task AnotherStopRequestDuringTheDrainIsLoggedAsAlreadyStoppingAndChangesNothing()
        {
            using TestGrid grid = await TestGrid.StartUserServerOnly(Drain("USERSERVER"));
            DateTime signalled = DateTime.UtcNow;

            grid.UserServer.Signal(ChildProcess.SigTerm);
            await Task.Delay(500);
            grid.UserServer.Signal(ChildProcess.SigTerm);
            grid.UserServer.Signal(ChildProcess.SigInt);
            await Task.Delay(500);

            Assert.That(grid.UserServer.HasExited, Is.False, "the drain goes on");
            Assert.That(System.Text.RegularExpressions.Regex.Matches(grid.UserServer.Output(), "Already stopping").Count, Is.EqualTo(2), "one line for each extra request\n" + grid.UserServer.OutputTail());
            Assert.That(grid.UserServer.WaitForExit(TimeSpan.FromSeconds(30)), Is.True);
            Assert.That(grid.UserServer.ExitCode, Is.EqualTo(0), "the first request decides the exit code");
            Assert.That(DateTime.UtcNow - signalled, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(DrainSeconds - 0.5)));
        }

        [Test]
        public async Task TheConsolesQuitDuringTheDrainIsLoggedAsAlreadyStoppingAndTheExitCodeStaysZero()
        {
            using TestGrid grid = await TestGrid.StartUserServerOnly(Drain("USERSERVER"), null, console: true);

            grid.UserServer.Signal(ChildProcess.SigTerm);
            await Task.Delay(500);
            grid.UserServer.WriteLine("quit");
            await Task.Delay(500);

            Assert.That(grid.UserServer.HasExited, Is.False, "quit does not cut the drain short");
            Assert.That(grid.UserServer.Output(), Does.Contain("Already stopping"), grid.UserServer.OutputTail());
            Assert.That(grid.UserServer.WaitForExit(TimeSpan.FromSeconds(30)), Is.True);
            Assert.That(grid.UserServer.ExitCode, Is.EqualTo(0), "not the 64 of an explicit quit: the signal came first");
        }

        [Test]
        public async Task WithTheDefaultOfZeroNothingChangesAndTheProcessStopsAtOnce()
        {
            using TestGrid grid = await TestGrid.StartUserServerOnly(null);
            DateTime signalled = DateTime.UtcNow;

            grid.UserServer.Signal(ChildProcess.SigTerm);

            Assert.That(grid.UserServer.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, grid.UserServer.OutputTail());
            Assert.That(grid.UserServer.ExitCode, Is.EqualTo(0));
            Assert.That(DateTime.UtcNow - signalled, Is.LessThan(TimeSpan.FromSeconds(DrainSeconds - 0.5)), "no drain: it did not wait");
        }

        [TestCase("-1")]
        [TestCase("3601")]
        [TestCase("soon")]
        public async Task ADrainThatIsNotFromZeroTo3600StopsTheStartAndNamesTheSetting(string value)
        {
            Exception failed = await Assert.CatchAsync(async () =>
            {
                using TestGrid grid = await TestGrid.StartUserServerOnly(new Dictionary<string, string> { { "HALCYON__USERSERVER__SHUTDOWN_DRAIN_SECONDS", value } });
            });

            Assert.That(failed.Message, Does.Contain("shutdown_drain_seconds"));
        }
    }
}
