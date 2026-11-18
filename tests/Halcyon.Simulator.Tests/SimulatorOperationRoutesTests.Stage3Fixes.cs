using System;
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
    }
}
