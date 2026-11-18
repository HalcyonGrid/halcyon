using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>The fixes of the review of brief 43 stages 2 and 3 (review 2), over HTTP against real scenes.</summary>
    public sealed partial class SimulatorOperationRoutesTests
    {
        // ---- F1: nuke and blacklist:purge are cancellable between objects ----

        [TestCase("nuke")]
        [TestCase("purge")]
        public async Task ANukeOrAPurgeCanBeCancelledBetweenObjectsAndKeepsWhatItAlreadyDeleted(string which)
        {
            using DataDirectory data = new DataDirectory();
            using Fixture f = new Fixture(1);
            string admin = await f.Token("moderation:write", "jobs:read");
            Scene scene = f.Created[0];
            UUID owner = UUID.Random();
            for (int i = 0; i < 3; i++)
                AddObject(scene, owner, "doomed " + i);

            // Hold the job inside its first deletion, cancel it, let it go on: the loop checks the token before the second object.
            using ManualResetEventSlim inFirst = new ManualResetEventSlim(false);
            using ManualResetEventSlim release = new ManualResetEventSlim(false);
            int removals = 0;
            scene.EventManager.OnObjectBeingRemovedFromScene += group =>
            {
                if (Interlocked.Increment(ref removals) == 1)
                {
                    inFirst.Set();
                    release.Wait(TimeSpan.FromSeconds(20));
                }
            };

            string region = RegionId(f, 0);
            (HttpStatusCode accepted, JsonElement job) = which == "nuke"
                ? await f.Call(HttpMethod.Post, "/v1/running-regions/" + region + "/nuke", admin, new { ownerId = owner.ToString(), confirm = owner.ToString() })
                : await f.Call(HttpMethod.Post, "/v1/running-regions/" + region + "/blacklist:purge", admin, new { kind = "owner", value = owner.ToString(), confirm = "purge", confirmMany = true });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(inFirst.Wait(TimeSpan.FromSeconds(20)), Is.True);

            (HttpStatusCode cancel, JsonElement cancelBody) = await f.Call(HttpMethod.Delete, "/v1/jobs/" + job.GetProperty("jobId").GetString(), admin);
            Assert.That(cancel, Is.Not.EqualTo(HttpStatusCode.Conflict), cancelBody.ToString());
            release.Set();
            await WaitForJob(f, admin, job, "cancelled");

            Assert.That(ObjectCount(scene, owner), Is.EqualTo(2), "the object already deleted stays deleted, the rest were left");
        }

        // ---- F3: a terrain operation is judged by its result, and the ones that flatten the terrain are a fill ----

        [Test]
        public async Task AMultiplyByZeroAndARescaleToOneHeightAreRefusedAndPointAtFillAndTheTerrainIsUntouched()
        {
            using ContentRig r = new ContentRig();
            Scene scene = r.F.Created[0];
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:fill"), r.Admin, new { value = 20.0, confirm = "fill" })).Status, Is.EqualTo(HttpStatusCode.OK));
            scene.Heightmap[3, 3] = 30.0;

            (HttpStatusCode zero, JsonElement zeroBody) = await r.F.Call(HttpMethod.Post, r.Base("terrain:multiply"), r.Admin, new { factor = 0 });
            (HttpStatusCode same, JsonElement sameBody) = await r.F.Call(HttpMethod.Post, r.Base("terrain:rescale"), r.Admin, new { min = 5, max = 5 });

            Assert.That((zero, same), Is.EqualTo((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest)));
            Assert.That(zeroBody.GetProperty("message").GetString(), Does.Contain("terrain:fill"));
            Assert.That(sameBody.GetProperty("message").GetString(), Does.Contain("terrain:fill"));
            Assert.That((scene.Heightmap[3, 3], scene.Heightmap[9, 9]), Is.EqualTo((30.0, 20.0)), "the terrain is untouched");
        }

        [TestCase("terrain:elevate", "{\"amount\":2000}", 9000.0)]
        [TestCase("terrain:lower", "{\"amount\":2000}", -9000.0)]
        [TestCase("terrain:multiply", "{\"factor\":1000}", 20.0)]
        [TestCase("terrain:multiply", "{\"factor\":-1000}", 20.0)]
        [TestCase("terrain:rescale", "{\"min\":0,\"max\":10001}", 20.0)]
        public async Task AnOperationWhoseResultLeavesTheRangeIsRefusedEvenWhenItsOperandIsInRange(string route, string json, double start)
        {
            using ContentRig r = new ContentRig();
            Scene scene = r.F.Created[0];
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:fill"), r.Admin, new { value = start, confirm = "fill" })).Status, Is.EqualTo(HttpStatusCode.OK));
            scene.Heightmap[3, 3] = start + 1;

            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, r.Base(route));
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", r.Admin);
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await r.F.Http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
            Assert.That((scene.Heightmap[3, 3], scene.Heightmap[9, 9]), Is.EqualTo((start + 1, start)), "nothing changed");
        }

        // ---- F4: a dry run is a write, and an archive over the limits is refused ----

        [Test]
        public async Task ADryRunOfALoadIsChargedAsAWriteAndStopsAtTheWriteLimit()
        {
            using ContentRig r = new ContentRig(writeLimit: 3);
            await MakeAnArchive(r, "plaza.oar");

            List<HttpStatusCode> statuses = new List<HttpStatusCode>();
            for (int i = 0; i < 4; i++)
                statuses.Add((await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "plaza.oar", confirm = "load", dryRun = true })).Status);

            Assert.That(statuses, Is.EqualTo(new[] { HttpStatusCode.OK, HttpStatusCode.OK, (HttpStatusCode)429, (HttpStatusCode)429 }), "the third dry run in a minute is over the write limit of 3 with the save before them (it read the whole archive each time)");
        }

        private static async Task MakeAnArchive(ContentRig r, string name)
        {
            AddCopyable(r.F.Created[0], UUID.Random(), "one");
            (_, JsonElement save) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = name, storeAssets = false });
            await WaitForJob(r.F, r.Admin, save);
        }

        [Test]
        public async Task AnArchiveOverTheSizeLimitIsRefusedBeforeAnyJobStartsByLoadScanAndTheDryRun()
        {
            // The archive of one object is a few kilobytes: a limit of 10 bytes refuses it.
            using ContentRig r = new ContentRig(limits: new Halcyon.Region.CoreModules.World.Archiver.ArchiveLimits(10, 10));
            await MakeArchiveWithDefaultLimits(r);

            foreach ((string route, object body) in new (string, object)[]
            {
                ("archives:load", new { file = "plaza.oar", confirm = "load" }),
                ("archives:load", new { file = "plaza.oar", confirm = "load", dryRun = true }),
                ("archives:scan", new { file = "plaza.oar" }),
            })
            {
                (HttpStatusCode status, JsonElement error) = await r.F.Call(HttpMethod.Post, r.Base(route), r.Admin, body);
                Assert.That((status, error.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.BadRequest, "invalid_request")), route);
                Assert.That(error.GetProperty("message").GetString(), Does.Contain("content_max_archive_mb"));
            }

            Assert.That((await r.F.Call(HttpMethod.Get, "/v1/jobs", r.Admin)).Body.GetProperty("jobs").EnumerateArray().Count(j => j.GetProperty("kind").GetString() != "content.archive.save"), Is.EqualTo(0), "no job was started");
        }

        private static async Task MakeArchiveWithDefaultLimits(ContentRig r)
        {
            // Written by hand into the folder (the save route's own limit is not under test).
            Scene scene = r.F.Created[0];
            AddCopyable(scene, UUID.Random(), "one");
            Halcyon.Region.Framework.Interfaces.IRegionArchiverModule archiver = scene.RequestModuleInterface<Halcyon.Region.Framework.Interfaces.IRegionArchiverModule>();
            await archiver.SaveArchiveAsync(r.PathOf("plaza.oar"), false, null, false, CancellationToken.None);
        }

        // ---- F5: only a genuine "exists" is 409; any other failure to write says what it is ----

        [Test]
        public async Task AFailureToWriteTheTerrainFileIsAnErrorThatSaysSoAndNotNoFormatOrFileExists()
        {
            using ContentRig r = new ContentRig();
            Directory.Delete(r.Dir, true);

            (HttpStatusCode status, JsonElement body) = await r.F.Call(HttpMethod.Post, r.Base("terrain:save"), r.Admin, new { file = "terrain.r32" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.InternalServerError));
            Assert.That(body.GetProperty("message").GetString(), Does.Contain("could not be written").And.Not.Contain("extension"));
            Directory.CreateDirectory(r.Dir);
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:save"), r.Admin, new { file = "terrain.xyz" })).Body.GetProperty("message").GetString(), Does.Contain("extension"), "an extension with no format still says so");
        }

        // ---- F6: what a content job produced (its result, with file names) is for callers who may read content ----

        [Test]
        public async Task TheResultOfAContentJobIsRedactedForACallerWithoutContentReadOnTheJobsAndTheEventsRoutes()
        {
            using ContentRig r = new ContentRig();
            await MakeAnArchive(r, "secret-plan.oar");
            (_, JsonElement save) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "second-secret.oar", storeAssets = false });
            JsonElement done = await WaitForJob(r.F, r.Admin, save);
            string jobId = save.GetProperty("jobId").GetString();
            Assert.That(done.GetProperty("result").GetProperty("file").GetString(), Is.EqualTo("second-secret.oar"), "a caller who may read content sees it");

            string looker = await r.F.Token("jobs:read", "diagnostics:read");
            string reader = await r.F.Token("jobs:read", "content:read");

            (_, JsonElement one) = await r.F.Call(HttpMethod.Get, "/v1/jobs/" + jobId, looker);
            Assert.That(one.GetProperty("state").GetString(), Is.EqualTo("succeeded"), "the job itself is visible");
            Assert.That(one.TryGetProperty("result", out JsonElement hidden) && hidden.ValueKind != JsonValueKind.Null, Is.False, one.ToString());
            (_, JsonElement list) = await r.F.Call(HttpMethod.Get, "/v1/jobs", looker);
            Assert.That(list.ToString(), Does.Not.Contain("secret-plan").And.Not.Contain("second-secret"));
            string events = await ReadEvents(r, looker, jobId);
            Assert.That(events, Does.Contain(jobId).And.Not.Contain("second-secret").And.Not.Contain("secret-plan"));

            (_, JsonElement allowed) = await r.F.Call(HttpMethod.Get, "/v1/jobs/" + jobId, reader);
            Assert.That(allowed.GetProperty("result").GetProperty("file").GetString(), Is.EqualTo("second-secret.oar"));
            Assert.That(await ReadEvents(r, reader, jobId), Does.Contain("second-secret"));
        }

        private static async Task<string> ReadEvents(ContentRig r, string token, string jobId)
        {
            string run = jobId.Substring(0, jobId.IndexOf('-'));
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "/v1/events");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("Last-Event-ID", run + "-0");
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using HttpResponseMessage response = await r.F.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            using StreamReader reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
            System.Text.StringBuilder text = new System.Text.StringBuilder();
            string line;
            while ((line = await reader.ReadLineAsync(timeout.Token)) != null)
            {
                text.AppendLine(line);
                if (line.StartsWith("data: ", StringComparison.Ordinal) && line.Contains(jobId) && line.Contains("\"succeeded\""))
                    break;
            }
            return text.ToString();
        }

        // ---- F9: a failed load says whether the region was changed ----

        [Test]
        public async Task AFailedLoadSaysInItsJobErrorWhetherTheRegionWasChanged()
        {
            using ContentRig r = new ContentRig();
            Scene scene = r.F.Created[0];
            AddCopyable(scene, UUID.Random(), "keep me");

            // Fails while reading: nothing of the region was touched.
            File.WriteAllText(r.PathOf("junk.oar"), "this is not an archive");
            (_, JsonElement junk) = await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "junk.oar", confirm = "load" });
            JsonElement unread = await WaitForJob(r.F, r.Admin, junk, "failed");
            Assert.That(unread.GetProperty("error").GetProperty("code").GetString(), Is.EqualTo("load_failed_region_unchanged"));
            Assert.That(unread.GetProperty("error").GetProperty("message").GetString(), Does.Contain("not changed"));
            Assert.That(scene.GetSceneObjectPart("keep me"), Is.Not.Null);

            // Fails after the point of no return: an archive whose terrain cannot be applied.
            using (Stream stream = new System.IO.Compression.GZipStream(new FileStream(r.PathOf("bad-terrain.oar"), FileMode.Create), System.IO.Compression.CompressionMode.Compress))
            {
                Halcyon.Framework.Serialization.TarArchiveWriter tar = new Halcyon.Framework.Serialization.TarArchiveWriter(stream);
                tar.WriteFile("terrains/bad.r32", new byte[10]);
                tar.Close();
            }
            (_, JsonElement bad) = await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "bad-terrain.oar", confirm = "load" });
            JsonElement changed = await WaitForJob(r.F, r.Admin, bad, "failed");
            Assert.That(changed.GetProperty("error").GetProperty("code").GetString(), Is.EqualTo("load_failed_region_may_be_changed"));
            Assert.That(changed.GetProperty("error").GetProperty("message").GetString(), Does.Contain("may be partly changed"));
        }
    }
}
