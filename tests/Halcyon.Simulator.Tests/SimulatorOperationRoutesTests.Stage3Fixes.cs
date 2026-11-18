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
    }
}
