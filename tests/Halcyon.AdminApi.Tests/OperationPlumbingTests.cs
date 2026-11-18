using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Events;
using Halcyon.AdminApi.Jobs;
using Halcyon.AdminApi.Operations;
using Halcyon.AdminApi.Tokens;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>The plumbing every typed operation stands on (brief 43 stage 1 item 1): jobs, events, confirmation, the countdown, the audit line, idempotency and the settings.</summary>
    [TestFixture]
    public sealed class OperationPlumbingTests
    {
        private const string Run = "0a1b2c3d";

        private static JobStore Jobs(ManualClock clock = null, int retentionMinutes = 60, int maxKept = JobStore.MaxKept)
        {
            return new JobStore(Run, clock ?? new ManualClock(DateTimeOffset.UnixEpoch), TimeSpan.FromMinutes(retentionMinutes), maxKept);
        }

        private static async Task<JobDocument> Finished(JobStore jobs, string id)
        {
            for (int i = 0; i < 500; i++)
            {
                JobDocument job = jobs.Get(id);
                if (job != null && JobState.IsFinished(job.State))
                    return job;
                await Task.Delay(10);
            }
            throw new TimeoutException("job " + id + " did not finish");
        }

        // ---- jobs ----

        [Test]
        public async Task AJobRunsAndRecordsItsResultUnderAnIdThatCarriesTheRunTag()
        {
            using JobStore jobs = Jobs();

            JobStartResult started = jobs.Start(new JobSpec("test.job", "target-1", Scopes.ProcessControl), context =>
            {
                context.Progress(1, 2, "half");
                return Task.FromResult<object>(new { answer = 42 });
            });

            Assert.That(started.Started.JobId, Is.EqualTo(Run + "-1"));
            Assert.That(started.Started.State, Is.EqualTo(JobState.Queued));
            JobDocument done = await Finished(jobs, started.Started.JobId);
            Assert.That(done.State, Is.EqualTo(JobState.Succeeded));
            Assert.That(done.Kind, Is.EqualTo("test.job"));
            Assert.That(done.Target, Is.EqualTo("target-1"));
            Assert.That(done.StartedAt, Is.Not.Null);
            Assert.That(done.FinishedAt, Is.Not.Null);
            Assert.That(done.Progress, Is.EqualTo(new JobProgress(1, 2, "half")));
            Assert.That(done.Result, Is.Not.Null);
        }

        [Test]
        public async Task AFailedJobSaysWhatKindOfFailureAndNeverQuotesTheMessage()
        {
            using JobStore jobs = Jobs();
            using LogCapture log = new LogCapture();

            JobDocument failed = await Finished(jobs, jobs.Start(new JobSpec("test.job", "t", Scopes.ProcessControl),
                _ => throw new InvalidOperationException("the secret path /etc/halcyon/hunter2")).Started.JobId);

            Assert.That(failed.State, Is.EqualTo(JobState.Failed));
            Assert.That(failed.Error.Code, Is.EqualTo("failed"));
            Assert.That(failed.Error.Message, Does.Contain("InvalidOperationException").And.Not.Contain("hunter2"));
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain("hunter2").Or.Contain("InvalidOperationException"));
            Assert.That(String.Join("\n", log.Lines.Where(l => l.Contains("Job " + Run))), Does.Not.Contain("hunter2"), "the log holds the type and the stack, not the message");
        }

        [Test]
        public async Task ACancelledJobEndsCancelledAndAFinishedOneCannotBeCancelled()
        {
            using JobStore jobs = Jobs();
            JobDocument counting = jobs.Start(new JobSpec("test.job", "t", Scopes.ProcessControl), async context =>
            {
                await Task.Delay(Timeout.Infinite, context.Cancel);
                return null;
            }).Started;

            Assert.That(jobs.Cancel(counting.JobId), Is.EqualTo(JobCancelResult.Cancelled));
            Assert.That((await Finished(jobs, counting.JobId)).State, Is.EqualTo(JobState.Cancelled));
            Assert.That(jobs.Cancel(counting.JobId), Is.EqualTo(JobCancelResult.NotCancellable));
            Assert.That(jobs.Cancel(Run + "-99"), Is.EqualTo(JobCancelResult.NotFound));

            JobDocument heavy = jobs.Start(new JobSpec("test.job", "t", Scopes.ProcessControl, Cancellable: false), _ => Task.Delay(300).ContinueWith(_ => (object)null)).Started;
            Assert.That(jobs.Cancel(heavy.JobId), Is.EqualTo(JobCancelResult.NotCancellable), "work that cannot stop part way says so");
        }

        [Test]
        public async Task OneUnfinishedJobPerExclusiveKey()
        {
            using JobStore jobs = Jobs();
            TaskCompletionSource release = new TaskCompletionSource();
            JobDocument first = jobs.Start(new JobSpec("test.heavy", "region-1", Scopes.ProcessControl, "region:1"), async _ => { await release.Task; return null; }).Started;

            JobStartResult second = jobs.Start(new JobSpec("test.heavy", "region-1", Scopes.ProcessControl, "region:1"), _ => Task.FromResult<object>(null));
            JobStartResult other = jobs.Start(new JobSpec("test.heavy", "region-2", Scopes.ProcessControl, "region:2"), _ => Task.FromResult<object>(null));

            Assert.That(second.Started, Is.Null);
            Assert.That(second.BusyJobId, Is.EqualTo(first.JobId));
            Assert.That(other.Started, Is.Not.Null, "another region is not held up");

            release.SetResult();
            await Finished(jobs, first.JobId);
            Assert.That(jobs.Start(new JobSpec("test.heavy", "region-1", Scopes.ProcessControl, "region:1"), _ => Task.FromResult<object>(null)).Started, Is.Not.Null);
        }

        [Test]
        public async Task FinishedJobsAreKeptForTheRetentionAndNoMoreThanTheCap()
        {
            ManualClock clock = new ManualClock(DateTimeOffset.UnixEpoch);
            using JobStore jobs = Jobs(clock, 60, maxKept: 3);

            string first = jobs.Start(new JobSpec("t", "t", Scopes.ProcessControl), _ => Task.FromResult<object>(1)).Started.JobId;
            await Finished(jobs, first);
            clock.Advance(TimeSpan.FromMinutes(59));
            Assert.That(jobs.Get(first), Is.Not.Null);
            clock.Advance(TimeSpan.FromMinutes(2));
            Assert.That(jobs.Get(first), Is.Null, "dropped after job_retention_minutes");

            for (int i = 0; i < 5; i++)
                await Finished(jobs, jobs.Start(new JobSpec("t", "t", Scopes.ProcessControl), _ => Task.FromResult<object>(1)).Started.JobId);
            Assert.That(jobs.List().Count, Is.EqualTo(3), "at most the cap, the oldest finished dropped");
            Assert.That(jobs.List()[0].JobId, Is.EqualTo(Run + "-6"), "newest first");
        }

        [Test]
        public void AnIdFromAnotherRunIsToldApartFromOneThatNeverWas()
        {
            using JobStore jobs = Jobs();
            Assert.That(jobs.IsFromAnotherRun("ffffffff-3"), Is.True);
            Assert.That(jobs.IsFromAnotherRun(Run + "-3"), Is.False);
            Assert.That(jobs.IsFromAnotherRun("not-an-id"), Is.False);
            Assert.That(jobs.Get("ffffffff-3"), Is.Null);
        }

        [Test]
        public async Task EveryStateChangeIsPublishedOnTheEventFeedInOrder()
        {
            using JobStore jobs = Jobs();
            using EventStream<JobEvent> stream = jobs.Events.Open(null);

            JobDocument job = jobs.Start(new JobSpec("t", "t", Scopes.ProcessControl), context => { context.Progress(1, 3, "one"); return Task.FromResult<object>(1); }).Started;
            await Finished(jobs, job.JobId);

            List<JobEvent> seen = new List<JobEvent>();
            while (stream.Reader.TryRead(out JobEvent e))
                seen.Add(e);
            Assert.That(seen.Select(e => e.Job.State).Distinct().ToArray(), Is.EqualTo(new[] { JobState.Queued, JobState.Running, JobState.Succeeded }));
            Assert.That(seen.Select(e => e.Number), Is.Ordered.And.Unique);
            Assert.That(jobs.Events.EventId(seen[0]), Is.EqualTo(Run + "-" + seen[0].Number));
            Assert.That(jobs.Events.Open(Run + "-1").MissedAtStart, Is.EqualTo(0));
            Assert.That(jobs.Events.Open("ffffffff-1").MissedAtStart, Is.Null, "an id of another run: what was missed is unknown");
        }

        // ---- confirmation ----

        [Test]
        public async Task ConfirmationIsExactAndNeverPrompts()
        {
            Assert.That(Confirmation.Require("halcyon-9000", "halcyon-9000"), Is.Null);
            Assert.That(await Status(Confirmation.Require(null, "halcyon-9000")), Is.EqualTo(400));
            Assert.That(await Status(Confirmation.Require("", "halcyon-9000")), Is.EqualTo(400));
            foreach (string wrong in new[] { "Halcyon-9000", "halcyon-9000 ", " halcyon-9000", "halcyon-9001", "ALL" })
                Assert.That(await Status(Confirmation.Require(wrong, "halcyon-9000")), Is.EqualTo(409), wrong);
            Assert.That(await Status(Confirmation.Require("ALL", "all")), Is.EqualTo(409), "all is not ALL");
        }

        private static Task<int> Status(IResult result)
        {
            return Task.FromResult(((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)result).StatusCode ?? 200);
        }

        // ---- countdown ----

        [TestCase(0, new int[0])]
        [TestCase(10, new[] { 10 })]
        [TestCase(20, new[] { 20, 15 })]
        [TestCase(60, new[] { 60, 30, 15 })]
        [TestCase(120, new[] { 120, 60, 30, 15 })]
        [TestCase(300, new[] { 300, 240, 180, 120, 60, 30, 15 })]
        public void TheCountdownAnnouncesTheWholeTimeEachMinuteAndThen30And15(int seconds, int[] expected)
        {
            Assert.That(Countdown.Marks(seconds), Is.EqualTo(expected));
        }

        [Test]
        public async Task TheCountdownWaitsTheWholeTimeOnAFakeClockAndAnnouncesEachMark()
        {
            List<string> events = new List<string>();
            double waited = 0;
            await Countdown.RunAsync(150,
                (time, _) => { waited += time.TotalSeconds; events.Add("wait " + time.TotalSeconds); return Task.CompletedTask; },
                left => { events.Add("say " + left); return Task.CompletedTask; },
                CancellationToken.None);

            Assert.That(waited, Is.EqualTo(150));
            Assert.That(events, Is.EqualTo(new[] { "say 150", "wait 30", "say 120", "wait 60", "say 60", "wait 30", "say 30", "wait 15", "say 15", "wait 15" }));
        }

        [Test]
        public void ACancelledCountdownStopsAtOnce()
        {
            using CancellationTokenSource cancel = new CancellationTokenSource();
            Assert.ThrowsAsync<OperationCanceledException>(() => Countdown.RunAsync(120,
                (time, token) => Task.CompletedTask,
                left => { cancel.Cancel(); return Task.CompletedTask; },
                cancel.Token));
        }

        // ---- the audit line ----

        [Test]
        public void TheAuditLineNamesTheAdministratorByIdAndCarriesNoFreeText()
        {
            using LogCapture log = new LogCapture();
            PrincipalDocument principal = new PrincipalDocument { TokenId = "abcd1234abcd1234", Kind = PrincipalKind.Service, UserId = Guid.Parse("11111111-2222-3333-4444-555555555555"), UserName = "Grid Owner" };

            AdminAudit.Write(principal, "process.restart", "halcyon-9000", AuditOutcome.Ok, Run + "-1");
            AdminAudit.Write(principal, "x\nuser 00000000 forged", "evil target\nnewline", AuditOutcome.Refused, "job\nid");
            AdminAudit.Write(principal, "archive.load", "region-1", AuditOutcome.Ok, null, "my-region.oar");
            AdminAudit.Write(principal, "archive.load", "region-1", AuditOutcome.Ok, null, "../x\nforged");

            string[] lines = log.Lines.Where(l => l.StartsWith("[ADMIN-API] user")).ToArray();
            Assert.That(lines[0], Is.EqualTo("[ADMIN-API] user 11111111-2222-3333-4444-555555555555 token abcd1234abcd1234 kind service op process.restart target halcyon-9000 outcome ok job " + Run + "-1"));
            Assert.That(lines[1], Is.EqualTo("[ADMIN-API] user 11111111-2222-3333-4444-555555555555 token abcd1234abcd1234 kind service op (invalid) target (invalid) outcome refused job (invalid)"));
            Assert.That(lines[2], Does.EndWith(" job - file my-region.oar"));
            Assert.That(lines[3], Does.EndWith(" job - file (invalid)"));
            Assert.That(String.Join("\n", lines), Does.Not.Contain("Grid Owner").And.Not.Contain("forged"));
        }

        // ---- idempotency (memory implementation; the RESP one has its own contract test) ----

        [Test]
        public async Task TheMemoryIdempotencyStoreReservesRecordsAndFrees()
        {
            ManualClock clock = new ManualClock(DateTimeOffset.UnixEpoch);
            using MemoryIdempotencyStore store = new MemoryIdempotencyStore(clock);

            Assert.That(await store.TryReserveAsync("k1", "h1"), Is.Null, "the first request owns the key");
            IdempotencyRecord pending = await store.TryReserveAsync("k1", "h1");
            Assert.That(pending.Done, Is.False, "a second request meets it still being served");

            await store.CompleteAsync("k1", "h1", 202, "{\"jobId\":\"x\"}", "/v1/jobs/x");
            IdempotencyRecord done = await store.TryReserveAsync("k1", "h1");
            Assert.That(done, Is.EqualTo(new IdempotencyRecord("h1", true, 202, "{\"jobId\":\"x\"}", "/v1/jobs/x")));

            clock.Advance(TimeSpan.FromHours(23));
            Assert.That((await store.TryReserveAsync("k1", "h1")).Done, Is.True);
            clock.Advance(TimeSpan.FromHours(2));
            Assert.That(await store.TryReserveAsync("k1", "h1"), Is.Null, "kept 24 hours");

            await store.ReleaseAsync("k1");
            Assert.That(await store.TryReserveAsync("k1", "h2"), Is.Null, "a released key can be used again");
        }

        [Test]
        public async Task APendingReservationLapsesSoACrashedRequestDoesNotHoldTheKeyForever()
        {
            ManualClock clock = new ManualClock(DateTimeOffset.UnixEpoch);
            using MemoryIdempotencyStore store = new MemoryIdempotencyStore(clock);
            await store.TryReserveAsync("k", "h");
            clock.Advance(IIdempotencyStore.PendingLifetime + TimeSpan.FromSeconds(1));
            Assert.That(await store.TryReserveAsync("k", "h"), Is.Null);
        }

        // ---- settings ----

        [Test]
        public void TheNewSettingsHaveTheirDefaultsAndRefuseNonsense()
        {
            AdminApiSettings settings = new AdminApiSettings();
            Assert.That(settings.ConsolePassthrough, Is.True, "as built: the passthrough stays until the typed routes cover the console");
            Assert.That(settings.JobRetentionMinutes, Is.EqualTo(60));
            Assert.That((settings.RateLimitReadPerMinute, settings.RateLimitWritePerMinute, settings.RateLimitDestructivePerMinute, settings.RateLimitAnnouncePerMinute),
                Is.EqualTo((300, 60, 6, 10)));
            Assert.That(settings.Problems().Where(p => p.Contains("rate_limit") || p.Contains("job_retention")), Is.Empty);

            settings.RateLimitDestructivePerMinute = -1;
            settings.RateLimitAnnouncePerMinute = AdminApiSettings.MaxRateLimitPerMinute + 1;
            settings.JobRetentionMinutes = 0;
            string[] problems = settings.Problems().ToArray();
            Assert.That(problems.Count(p => p.Contains("rate_limit_")), Is.EqualTo(2));
            Assert.That(problems.Any(p => p.Contains("job_retention_minutes")), Is.True);

            settings.RateLimitDestructivePerMinute = 0;
            Assert.That(settings.Problems().Any(p => p.Contains("rate_limit_destructive")), Is.False, "0 turns a class off");
        }

        [Test]
        public void TheSettingsAreReadFromTheConfiguration()
        {
            Halcyon.Configuration.TomlConfigSource source = Halcyon.Configuration.TomlConfigSource.Parse(
                "[AdminApi]\nconsole_passthrough = false\njob_retention_minutes = 5\nrate_limit_read_per_minute = 7\nrate_limit_write_per_minute = 8\nrate_limit_destructive_per_minute = 9\nrate_limit_announce_per_minute = 10\n", "test.toml");
            AdminApiSettings settings = AdminApiSettings.FromConfig(source, new System.Collections.Hashtable());
            Assert.That((settings.ConsolePassthrough, settings.JobRetentionMinutes, settings.RateLimitReadPerMinute, settings.RateLimitWritePerMinute, settings.RateLimitDestructivePerMinute, settings.RateLimitAnnouncePerMinute),
                Is.EqualTo((false, 5, 7, 8, 9, 10)));
        }

        [Test]
        public void TheContentDirectoryDefaultsUnderTheDataDirectoryAndIsReadFromTheConfiguration()
        {
            Assert.That(new AdminApiSettings().ResolvedContentDirectory(), Is.EqualTo(System.IO.Path.GetFullPath(System.IO.Path.Combine(Halcyon.Framework.Util.dataDir(), "admin-content"))));

            string absolute = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "somewhere-else");
            Halcyon.Configuration.TomlConfigSource source = Halcyon.Configuration.TomlConfigSource.Parse("[AdminApi]\ncontent_directory = '" + absolute + "'\n", "test.toml");
            Assert.That(AdminApiSettings.FromConfig(source, new System.Collections.Hashtable()).ResolvedContentDirectory(), Is.EqualTo(absolute));

            Halcyon.Configuration.TomlConfigSource relative = Halcyon.Configuration.TomlConfigSource.Parse("[AdminApi]\ncontent_directory = \"archives\"\n", "test.toml");
            Assert.That(AdminApiSettings.FromConfig(relative, new System.Collections.Hashtable()).ResolvedContentDirectory(),
                Is.EqualTo(System.IO.Path.GetFullPath(System.IO.Path.Combine(Halcyon.Framework.Util.dataDir(), "archives"))), "a relative path is under the data directory (rule 11)");
        }

        [Test]
        public void TheContentSizeLimitsHaveDefaultsAreReadFromTheConfigurationAndAreChecked()
        {
            AdminApiSettings defaults = new AdminApiSettings();
            Assert.That((defaults.ContentMaxArchiveMegabytes, defaults.ContentMaxEntryMegabytes), Is.EqualTo((2048, 256)));

            Halcyon.Configuration.TomlConfigSource source = Halcyon.Configuration.TomlConfigSource.Parse("[AdminApi]\ncontent_max_archive_mb = 100\ncontent_max_entry_mb = 10\n", "test.toml");
            AdminApiSettings read = AdminApiSettings.FromConfig(source, new System.Collections.Hashtable());
            Assert.That((read.ContentMaxArchiveMegabytes, read.ContentMaxEntryMegabytes), Is.EqualTo((100, 10)));
            Assert.That(read.Problems().Any(p => p.Contains("content_max")), Is.False);

            read.ContentMaxEntryMegabytes = 101;
            Assert.That(read.Problems().Any(p => p.Contains("content_max_entry_mb")), Is.True, "an entry cannot be larger than the archive");
            read.ContentMaxEntryMegabytes = 10;
            read.ContentMaxArchiveMegabytes = 0;
            Assert.That(read.Problems().Any(p => p.Contains("content_max_archive_mb")), Is.True);
        }

        [Test]
        public void TheNewScopesAreGrantableAndTheTemplatesGetThem()
        {
            string[] added = { "announce:write", "process:control", "diagnostics:read", "jobs:read", "regions:control", "sessions:write", "moderation:write", "grid:write", "content:read", "content:write", "estates:read", "estates:write", "diagnostics:write" };
            foreach (string scope in added)
            {
                Assert.That(Halcyon.Security.AdminScopes.IsKnown(scope), Is.True, scope);
                Assert.That(Halcyon.Security.AdminScopes.Grantable, Does.Contain(scope), scope);
                Assert.That(Halcyon.Security.AdminScopes.Administrator, Does.Contain(scope), "administrator is every grantable scope as it is applied");
            }

            Assert.That(Halcyon.Security.AdminScopes.Observer, Does.Contain("diagnostics:read").And.Contain("jobs:read"));
            Assert.That(Halcyon.Security.AdminScopes.Observer, Does.Not.Contain("announce:write").And.Not.Contain("process:control").And.Not.Contain("console:read"));
            Assert.That(Halcyon.Security.AdminScopes.Observer, Does.Contain("content:read").And.Contain("estates:read"), "the owner's decision of 2026-11-18: an observer may look at content and estates");
            Assert.That(Halcyon.Security.AdminScopes.Observer, Does.Not.Contain("content:write").And.Not.Contain("estates:write").And.Not.Contain("diagnostics:write"), "and change nothing (the log level is a write)");
        }
    }
}
