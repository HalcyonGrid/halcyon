using System;
using System.Net;
using System.Net.Sockets;
using Halcyon.Framework;
using Halcyon.Framework.Console;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// <c>Scene.RestartNow</c> asks the process to restart (brief 43 stage 1 item 3, ADR 0037 decision 5): it no longer runs the console's <c>restart</c> command through
    /// <c>MainConsole.Instance.RunCommand</c>, and the process (the simulator) answers the request with the one <c>RestartProcess()</c> that the console's <c>restart</c> command
    /// calls too. An estate manager's in-world "restart region" ends in this call, so it ends the process and every region in it, as it always did (there is no per-region restart).
    /// </summary>
    [TestFixture]
    public sealed class SceneRestartTests
    {
        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        [Test]
        public void RestartNowAsksTheProcessToRestartAndRunsNoConsoleCommand()
        {
            ICommandConsole previous = MainConsole.Instance;
            CommandConsole console = new CommandConsole("Test");
            int consoleRestarts = 0;
            console.Commands.AddCommand("test", false, "restart", "restart", "A console restart", (module, args) => consoleRestarts++);
            MainConsole.Instance = console;
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                int requests = 0;
                scene.EventManager.OnRestartProcessRequested += () => requests++;

                scene.RestartNow();

                Assert.That(requests, Is.EqualTo(1), "the process was asked to restart, once");
                Assert.That(consoleRestarts, Is.EqualTo(0), "the console's restart command was not run: Scene no longer calls RunCommand");
            }
            finally
            {
                MainConsole.Instance = previous;
                scene.Close();
            }
        }

        [Test]
        public void AFailingSubscriberDoesNotStopTheRestartRequestReachingTheOthers()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                int reached = 0;
                scene.EventManager.OnRestartProcessRequested += () => throw new InvalidOperationException("a subscriber failed");
                scene.EventManager.OnRestartProcessRequested += () => reached++;

                scene.RestartNow();

                Assert.That(reached, Is.EqualTo(1));
            }
            finally
            {
                scene.Close();
            }
        }

        [Test]
        public void TheExitCodesTheSupervisorReadsAreFixed()
        {
            Assert.That(Halcyon.Framework.Servers.BaseHalcyonServer.RestartExitCode, Is.EqualTo(63), "an explicit restart request, not a crash");
            Assert.That(Halcyon.Framework.Servers.BaseHalcyonServer.ExplicitShutdownExitCode, Is.EqualTo(64), "an explicit shutdown, not a crash");
        }
    }
}
