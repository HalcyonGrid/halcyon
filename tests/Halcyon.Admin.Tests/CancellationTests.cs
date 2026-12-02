using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>Ctrl-C (review item 4): it aborts a prompt, exits 130 and sends nothing; during a request it aborts the request and says the server may have carried it out.</summary>
    [TestFixture]
    public sealed class CancellationTests
    {
        private static readonly string Token = new string('a', 64);
        private static readonly string Id = "123e4567-e89b-12d3-a456-426614174000";

        private static Dictionary<string, string> Shell() => new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["HALCYON_ADMIN_TOKEN"] = Token };

        /// <summary>A reader whose read never comes back by itself, like a terminal nobody is typing at.</summary>
        private sealed class SilentReader : TextReader
        {
            public override string ReadLine()
            {
                Thread.Sleep(Timeout.Infinite);
                return null;
            }

            public override ValueTask<string> ReadLineAsync(CancellationToken cancel)
            {
                return new ValueTask<string>(Task.Delay(Timeout.Infinite, cancel).ContinueWith(_ => (string)null, TaskContinuationOptions.NotOnCanceled));
            }
        }

        [Test]
        public async Task CancellingAPasswordPromptExitsWith130AndSendsNothing()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");
            CliResult result = await Cli.Run(Shell(), new[] { "user", "create", "--first", "Jane", "--last", "Doe" }, handler: handler, terminal: true,
                cancellableSecrets: (prompt, cancel) => throw new OperationCanceledException(cancel));

            Assert.That(result.Exit, Is.EqualTo(130));
            Assert.That(handler.Sent, Is.Empty);
            Assert.That(result.Error, Does.Contain("nothing was sent").And.Not.Contain("   at "));
        }

        [Test]
        public async Task CancellingATokenPromptExitsWith130()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");
            CliResult result = await Cli.Run(new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701" }, new[] { "logout" }, handler: handler, terminal: true,
                cancellableSecrets: (prompt, cancel) => throw new OperationCanceledException(cancel));

            Assert.That(result.Exit, Is.EqualTo(130));
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task CancellingTheConfirmationOfADestructiveCommandExitsWith130AndSendsNothing()
        {
            using CancellationTokenSource cancel = new CancellationTokenSource();
            RecordingHandler handler = new RecordingHandler(200, "{}");
            Task<CliResult> running = Cli.Run(Shell(), new[] { "user", "delete", Id }, handler: handler, terminal: true, reader: new SilentReader(), cancel: cancel.Token);

            await Task.Delay(100);
            Assert.That(running.IsCompleted, Is.False, "it is waiting for an answer");
            cancel.Cancel();

            CliResult result = await running.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.That(result.Exit, Is.EqualTo(130));
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task CancellingWhileTheRequestIsInFlightAbortsItAndSaysTheServerMayHaveActed()
        {
            using CancellationTokenSource cancel = new CancellationTokenSource();
            TaskCompletionSource started = new TaskCompletionSource();
            HangingHandler handler = new HangingHandler(started);
            Task<CliResult> running = Cli.Run(Shell(), new[] { "user", "block", Id }, handler: handler, cancel: cancel.Token);

            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancel.Cancel();

            CliResult result = await running.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("may have").And.Not.Contain("   at "));
        }

        private sealed class HangingHandler : HttpMessageHandler
        {
            private readonly TaskCompletionSource m_started;

            public HangingHandler(TaskCompletionSource started)
            {
                m_started = started;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                m_started.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancel);
                return null;
            }
        }
    }
}
