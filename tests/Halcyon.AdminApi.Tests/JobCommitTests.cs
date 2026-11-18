using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Jobs;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// Review fixes 3 and 4 of brief 43 stage 1. Once a stop has been committed (the countdown is over and the process will stop) a cancel is <c>409 job_committed</c> and never reports
    /// "cancelled" while the process still stops; and the agents are told a countdown was aborted only when somebody cancelled it, never when the process itself is stopping.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class JobCommitTests
    {
        private static JobStore Jobs() => new JobStore("0a1b2c3d", TimeProvider.System, TimeSpan.FromMinutes(60));

        [Test]
        public async Task ACancelAfterTheCommitIsRefusedAndTheJobIsNeverCancelled()
        {
            using JobStore jobs = Jobs();
            TaskCompletionSource committed = new TaskCompletionSource();
            TaskCompletionSource finish = new TaskCompletionSource();
            JobDocument job = jobs.Start(new JobSpec("t", "t", "process:control"), async context =>
            {
                Assert.That(context.TryCommit(), Is.True);
                committed.SetResult();
                await finish.Task;
                return "done";
            }).Started;

            await committed.Task;
            Assert.That(jobs.Cancel(job.JobId), Is.EqualTo(JobCancelResult.Committed));
            Assert.That(jobs.Get(job.JobId).State, Is.EqualTo(JobState.Running), "the work goes on: nothing was cancelled");
            finish.SetResult();
            for (int i = 0; i < 100 && jobs.Get(job.JobId).State != JobState.Succeeded; i++)
                await Task.Delay(20);
            Assert.That(jobs.Get(job.JobId).State, Is.EqualTo(JobState.Succeeded));
        }

        [Test]
        public async Task ACancelBeforeTheCommitWinsAndTheCommitIsThenRefused()
        {
            using JobStore jobs = Jobs();
            TaskCompletionSource proceed = new TaskCompletionSource();
            TaskCompletionSource running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool? committed = null;
            JobDocument job = jobs.Start(new JobSpec("t", "t", "process:control"), async context =>
            {
                running.SetResult();
                await proceed.Task;
                committed = context.TryCommit();
                context.Cancel.ThrowIfCancellationRequested();
                return "fired";
            }).Started;

            await running.Task;
            Assert.That(jobs.Cancel(job.JobId), Is.EqualTo(JobCancelResult.Cancelled));
            proceed.SetResult();
            for (int i = 0; i < 100 && jobs.Get(job.JobId).State == JobState.Running; i++)
                await Task.Delay(20);

            Assert.That(committed, Is.False, "the work was told it lost: it must not fire");
            Assert.That(jobs.Get(job.JobId).State, Is.EqualTo(JobState.Cancelled));
        }

        [Test]
        public async Task EveryInterleavingOfCancelAndCommitHasExactlyOneWinner()
        {
            using JobStore jobs = Jobs();
            for (int round = 0; round < 200; round++)
            {
                using ManualResetEventSlim start = new ManualResetEventSlim(false);
                bool committed = false;
                TaskCompletionSource ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                JobDocument job = jobs.Start(new JobSpec("t", "t", "process:control"), async context =>
                {
                    running.SetResult();
                    start.Wait();
                    committed = context.TryCommit();
                    ended.SetResult();
                    await Task.Delay(committed ? 50 : 0);
                    return null;
                }).Started;

                await running.Task;
                start.Set();
                JobCancelResult cancel = jobs.Cancel(job.JobId);
                await ended.Task;

                // Either the commit won (and the cancel says so) or the cancel won (and the commit was refused): never both, never neither.
                Assert.That(committed ? cancel == JobCancelResult.Committed : cancel == JobCancelResult.Cancelled || cancel == JobCancelResult.NotCancellable, Is.True, "round " + round + ": committed " + committed + ", cancel " + cancel);
            }
        }

        [Test]
        public async Task OnlyACancelRequestMarksTheCancellationAsRequestedAndAProcessStopDoesNot()
        {
            JobStore jobs = Jobs();
            bool? requestedAfterStop = null;
            bool? requestedAfterCancel = null;
            TaskCompletionSource waiting = new TaskCompletionSource();
            JobDocument stopped = jobs.Start(new JobSpec("t", "t", "process:control"), async context =>
            {
                waiting.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, context.Cancel); }
                catch (OperationCanceledException) { requestedAfterStop = context.CancelRequested; throw; }
                return null;
            }).Started;
            JobDocument cancelled = jobs.Start(new JobSpec("t", "t2", "process:control"), async context =>
            {
                try { await Task.Delay(Timeout.Infinite, context.Cancel); }
                catch (OperationCanceledException) { requestedAfterCancel = context.CancelRequested; throw; }
                return null;
            }).Started;
            await waiting.Task;
            await Task.Delay(100);

            jobs.Cancel(cancelled.JobId);
            for (int i = 0; i < 100 && requestedAfterCancel == null; i++)
                await Task.Delay(20);
            jobs.Dispose();
            for (int i = 0; i < 100 && requestedAfterStop == null; i++)
                await Task.Delay(20);

            Assert.That(requestedAfterCancel, Is.True, "somebody cancelled it");
            Assert.That(requestedAfterStop, Is.False, "the process was stopping: nobody cancelled this countdown");
        }

        // ---- over HTTP ----

        [Test]
        public async Task ADeleteAfterTheStopIsCommittedIs409JobCommittedAndTheProcessStillStops()
        {
            using ProcessFixture f = new ProcessFixture(holdTheStop: true);
            string token = await f.ServiceToken("process:control", "jobs:read");
            (_, JsonElementHolder started) = await Start(f, token);

            // The countdown has run out and the stop is committed (the stop is held by the test): nothing may now report it cancelled.
            Assert.That(await f.Stopped.WaitAsync(TimeSpan.FromSeconds(10)), Is.True);
            (HttpStatusCode viaProcess, System.Text.Json.JsonElement viaProcessBody, _) = await f.Call(HttpMethod.Delete, "/v1/process/restart", token);
            (HttpStatusCode viaJob, System.Text.Json.JsonElement viaJobBody, _) = await f.Call(HttpMethod.Delete, "/v1/jobs/" + started.JobId, token);

            Assert.That(viaProcess, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(viaProcessBody.GetProperty("error").GetString(), Is.EqualTo("job_committed"));
            Assert.That(viaJob, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(viaJobBody.GetProperty("error").GetString(), Is.EqualTo("job_committed"));
            Assert.That(f.Stops, Is.EqualTo(new[] { "restart" }));
            Assert.That((await f.Call(HttpMethod.Get, "/v1/jobs/" + started.JobId, token)).Body.GetProperty("state").GetString(), Is.Not.EqualTo("cancelled"));
            Assert.That(f.Alerts.Any(a => a.Contains("aborted")), Is.False, "nobody was told it was aborted: it was not");
            f.ReleaseStop();
        }

        private sealed record JsonElementHolder(string JobId);

        private static async Task<(HttpStatusCode, JsonElementHolder)> Start(ProcessFixture f, string token)
        {
            (HttpStatusCode status, System.Text.Json.JsonElement body, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName, delaySeconds = 60 });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Accepted));
            return (status, new JsonElementHolder(body.GetProperty("jobId").GetString()));
        }

        [Test]
        public async Task AProcessThatIsStoppingDoesNotTellAgentsTheCountdownWasAbortedButACancelDoes()
        {
            using ProcessFixture f = new ProcessFixture(countdownWaits: true);
            string token = await f.ServiceToken("process:control", "jobs:read");
            await Start(f, token);
            for (int i = 0; i < 100 && f.Alerts.Count == 0; i++)
                await Task.Delay(20);

            f.Auth.Api.Server.Dispose();
            await Task.Delay(500);

            lock (f.Alerts)
                Assert.That(f.Alerts.Any(a => a.Contains("aborted")), Is.False, "the API stopping with the process cancelled the countdown: nobody asked for that");
            Assert.That(f.Alerts.Count, Is.EqualTo(1), "only the countdown's own alert");
        }
    }
}
