using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Operations;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// Stage 2 of handoff brief 43 over HTTP against real scenes (ADR 0037): the sessions routes, the blacklist, <c>nuke</c> and <c>blacklist:purge</c> per region (the only routes that delete content,
    /// both with <c>confirm</c> and a dry run, and neither touches another region or anything but objects), and the region lifecycle (offline with its countdown, online with its four refusals, backup,
    /// logins) with fake delegates for what the simulator does underneath (the real close path is tested against the real process in <c>AdminApiRegionLifecycleTests</c>).
    /// </summary>
    public sealed partial class SimulatorOperationRoutesTests
    {
        private static void AddObject(Scene scene, UUID owner, string name, UUID? creator = null)
        {
            SceneObjectPart part = SceneUtil.RandomSOP(name, (uint)Random.Shared.Next(100, 100000));
            part.OwnerID = owner;
            if (creator.HasValue)
                part.CreatorID = creator.Value;
            scene.AddNewSceneObject(new SceneObjectGroup(part), false);
        }

        private static int ObjectCount(Scene scene, UUID? owner = null)
        {
            return scene.GetEntities().OfType<SceneObjectGroup>().Count(g => owner == null || g.OwnerID == owner.Value);
        }

        private static string RegionId(Fixture f, int index)
        {
            return f.Created[index].RegionInfo.RegionID.ToString();
        }

        private sealed class DataDirectory : IDisposable
        {
            private readonly string m_before = Environment.GetEnvironmentVariable("HALCYON_DATA_DIR");
            public readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halcyon-sim-tests-" + Guid.NewGuid().ToString("N"));

            public DataDirectory()
            {
                Directory.CreateDirectory(Path);
                Environment.SetEnvironmentVariable("HALCYON_DATA_DIR", Path);
            }

            public void Dispose()
            {
                Environment.SetEnvironmentVariable("HALCYON_DATA_DIR", m_before);
                try
                {
                    Directory.Delete(Path, true);
                }
                catch (IOException)
                {
                }
            }
        }

        private static async Task<JsonElement> WaitForJob(Fixture f, string token, JsonElement accepted, string state = "succeeded")
        {
            string id = accepted.GetProperty("jobId").GetString();
            for (int i = 0; i < 200; i++)
            {
                (_, JsonElement job) = await f.Call(HttpMethod.Get, "/v1/jobs/" + id, token);
                string now = job.GetProperty("state").GetString();
                if (now == "succeeded" || now == "failed" || now == "cancelled")
                {
                    Assert.That(now, Is.EqualTo(state), job.ToString());
                    return job;
                }
                await Task.Delay(25);
            }
            Assert.Fail("the job did not finish");
            return default;
        }

        // ---- sessions ----

        [Test]
        public async Task KickAndTeleportNameTheRegionAndTheAgentAndRefuseWhatIsNotText()
        {
            using Fixture f = new Fixture(1);
            string token = await f.Token("sessions:write");
            string region = RegionId(f, 0);
            string agent = Guid.NewGuid().ToString();

            (HttpStatusCode kick, JsonElement kickBody) = await f.Call(HttpMethod.Post, "/v1/running-regions/" + region + "/agents/" + agent + "/kick", token, new { message = "Behave" });
            Assert.That(kick, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(kickBody.GetProperty("error").GetString(), Is.EqualTo("agent_not_found"));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/running-regions/" + region + "/agents/not-a-uuid/kick", token)).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/running-regions/" + Guid.NewGuid() + "/agents/" + agent + "/kick", token)).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/running-regions/" + region + "/agents/" + agent + "/kick", token, new { message = "two\nlines" })).Status, Is.EqualTo(HttpStatusCode.BadRequest));

            string path = "/v1/running-regions/" + region + "/agents/" + agent + "/teleport";
            Assert.That((await f.Call(HttpMethod.Post, path, token, new { regionName = "Elsewhere", x = 128, y = 128, z = 25 })).Status, Is.EqualTo(HttpStatusCode.NotFound), "valid, and no such agent");
            foreach (object bad in new object[]
            {
                new { regionName = "", x = 1, y = 1, z = 1 },
                new { regionName = "Elsewhere", x = -1, y = 1, z = 1 },
                new { regionName = "Elsewhere", x = 256, y = 1, z = 1 },
                new { regionName = "Elsewhere", x = 1, y = 1, z = 4001 },
                new { regionName = new string('x', 65), x = 1, y = 1, z = 1 },
                new { regionName = "a\nquit", x = 1, y = 1, z = 1 },
            })
            {
                Assert.That((await f.Call(HttpMethod.Post, path, token, bad)).Status, Is.EqualTo(HttpStatusCode.BadRequest), bad.ToString());
            }
        }

        // ---- the blacklist ----

        [Test]
        public async Task AddingABlacklistEntryDeletesNothingAndTheEntryIsListedRemovedAndKeptInTheDataDirectory()
        {
            using DataDirectory data = new DataDirectory();
            using Fixture f = new Fixture(1);
            string admin = await f.Token("moderation:write", "diagnostics:read");
            UUID owner = UUID.Random();
            AddObject(f.Created[0], owner, "Griefer thing");
            string entry = owner.ToString();

            (HttpStatusCode added, JsonElement addedBody) = await f.Call(HttpMethod.Post, "/v1/process/blacklist", admin, new { kind = "owner", value = entry });
            Assert.That(added, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(addedBody.GetProperty("added").GetBoolean(), Is.True);
            Assert.That(addedBody.GetProperty("persisted").GetBoolean(), Is.True);
            Assert.That(ObjectCount(f.Created[0], owner), Is.EqualTo(1), "an entry deletes nothing: the console's add deleted every matching object");
            Assert.That(File.ReadAllText(Path.Combine(data.Path, "blacklist.txt")), Does.Contain("owner " + entry), "the file is under the data directory");
            Assert.That((await f.Call(HttpMethod.Post, "/v1/process/blacklist", admin, new { kind = "owner", value = entry })).Body.GetProperty("added").GetBoolean(), Is.False, "again: not new");

            (_, JsonElement list) = await f.Call(HttpMethod.Get, "/v1/process/blacklist", admin);
            Assert.That(list.GetProperty("entries").EnumerateArray().Select(e => (e.GetProperty("kind").GetString(), e.GetProperty("value").GetString())), Is.EqualTo(new[] { ("owner", entry) }));

            // A name entry is text: it is data, whatever it looks like, and what could break the file is refused.
            Assert.That((await f.Call(HttpMethod.Post, "/v1/process/blacklist", admin, new { kind = "name", value = "x quit \"shutdown\"" })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/process/blacklist", admin, new { kind = "name", value = "line\nbreak" })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/process/blacklist", admin, new { kind = "name", value = "Spam box" })).Status, Is.EqualTo(HttpStatusCode.OK));
            foreach (object bad in new object[] { new { kind = "x", value = entry }, new { kind = "owner", value = "Some Name" }, new { kind = "creator", value = Guid.Empty.ToString() }, new { kind = "user", value = "" } })
                Assert.That((await f.Call(HttpMethod.Post, "/v1/process/blacklist", admin, bad)).Status, Is.EqualTo(HttpStatusCode.BadRequest), bad.ToString());

            (HttpStatusCode removed, JsonElement removedBody) = await f.Call(HttpMethod.Delete, "/v1/process/blacklist?kind=owner&value=" + entry, admin);
            Assert.That(removed, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(removedBody.GetProperty("removed").GetBoolean(), Is.True);
            Assert.That((await f.Call(HttpMethod.Delete, "/v1/process/blacklist?kind=owner&value=" + entry, admin)).Body.GetProperty("removed").GetBoolean(), Is.False);
            Assert.That((await f.Call(HttpMethod.Delete, "/v1/process/blacklist?kind=owner", admin)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task ClearingTheBlacklistNeedsConfirmClearAndDoesNothingWithoutIt()
        {
            using DataDirectory data = new DataDirectory();
            using Fixture f = new Fixture(1);
            string admin = await f.Token("moderation:write", "diagnostics:read");
            await f.Call(HttpMethod.Post, "/v1/process/blacklist", admin, new { kind = "creator", value = Guid.NewGuid().ToString() });

            (HttpStatusCode missing, JsonElement missingBody) = await f.Call(HttpMethod.Post, "/v1/process/blacklist:clear", admin, new { });
            Assert.That(missing, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(missingBody.GetProperty("expected").GetString(), Is.EqualTo("clear"));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/process/blacklist:clear", admin, new { confirm = "CLEAR" })).Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await f.Call(HttpMethod.Get, "/v1/process/blacklist", admin)).Body.GetProperty("entries").GetArrayLength(), Is.EqualTo(1), "a refused clear did nothing");

            (HttpStatusCode cleared, JsonElement body) = await f.Call(HttpMethod.Post, "/v1/process/blacklist:clear", admin, new { confirm = "clear" });
            Assert.That(cleared, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("cleared").GetInt32(), Is.EqualTo(1));
            Assert.That((await f.Call(HttpMethod.Get, "/v1/process/blacklist", admin)).Body.GetProperty("entries").GetArrayLength(), Is.EqualTo(0));
        }

        // ---- the two routes that delete content ----

        [Test]
        public async Task NukeDeletesOneOwnersObjectsFromOneRegionOnlyOnConfirmationAndADryRunCountsAndDeletesNothing()
        {
            using Fixture f = new Fixture(2);
            string admin = await f.Token("moderation:write", "jobs:read");
            UUID villain = UUID.Random();
            UUID neighbour = UUID.Random();
            AddObject(f.Created[0], villain, "one");
            AddObject(f.Created[0], villain, "two");
            AddObject(f.Created[0], neighbour, "innocent");
            AddObject(f.Created[1], villain, "elsewhere");
            string path = "/v1/running-regions/" + RegionId(f, 0) + "/nuke";

            // The guards first: nothing is deleted by a missing, a wrong or a differently cased confirmation, nor by a bad owner.
            (HttpStatusCode missing, JsonElement missingBody) = await f.Call(HttpMethod.Post, path, admin, new { ownerId = villain.ToString() });
            Assert.That(missing, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(missingBody.GetProperty("expected").GetString(), Is.EqualTo(villain.ToString()));
            Assert.That((await f.Call(HttpMethod.Post, path, admin, new { ownerId = villain.ToString(), confirm = "all" })).Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await f.Call(HttpMethod.Post, path, admin, new { ownerId = villain.ToString().ToUpperInvariant(), confirm = villain.ToString().ToUpperInvariant() })).Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await f.Call(HttpMethod.Post, path, admin, new { ownerId = "ALL", confirm = "ALL" })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Post, path, admin, new { ownerId = Guid.Empty.ToString(), confirm = Guid.Empty.ToString() })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "the nil UUID is not 'everyone': all is");
            Assert.That((await f.Call(HttpMethod.Post, "/v1/running-regions/" + Guid.NewGuid() + "/nuke", admin, new { ownerId = villain.ToString(), confirm = villain.ToString() })).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(ObjectCount(f.Created[0]), Is.EqualTo(3));

            (HttpStatusCode dry, JsonElement count) = await f.Call(HttpMethod.Post, path, admin, new { ownerId = villain.ToString(), confirm = villain.ToString(), dryRun = true });
            Assert.That(dry, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((count.GetProperty("dryRun").GetBoolean(), count.GetProperty("objects").GetInt32()), Is.EqualTo((true, 2)));
            Assert.That(ObjectCount(f.Created[0]), Is.EqualTo(3), "a dry run deleted nothing");

            (HttpStatusCode accepted, JsonElement job) = await f.Call(HttpMethod.Post, path, admin, new { ownerId = villain.ToString(), confirm = villain.ToString() });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
            JsonElement done = await WaitForJob(f, admin, job);
            Assert.That(done.GetProperty("result").GetProperty("deleted").GetInt32(), Is.EqualTo(2));
            Assert.That(ObjectCount(f.Created[0], villain), Is.EqualTo(0));
            Assert.That(ObjectCount(f.Created[0], neighbour), Is.EqualTo(1), "another owner's object stays");
            Assert.That(ObjectCount(f.Created[1], villain), Is.EqualTo(1), "the other region is not touched: nuke is per region");
        }

        [Test]
        public async Task NukeAllDeletesEveryOwnersObjectsOfThatRegionOnly()
        {
            using Fixture f = new Fixture(2);
            string admin = await f.Token("moderation:write", "jobs:read");
            AddObject(f.Created[0], UUID.Random(), "a");
            AddObject(f.Created[0], UUID.Random(), "b");
            AddObject(f.Created[1], UUID.Random(), "c");

            (_, JsonElement job) = await f.Call(HttpMethod.Post, "/v1/running-regions/" + RegionId(f, 0) + "/nuke", admin, new { ownerId = "all", confirm = "all" });
            await WaitForJob(f, admin, job);

            Assert.That(ObjectCount(f.Created[0]), Is.EqualTo(0));
            Assert.That(ObjectCount(f.Created[1]), Is.EqualTo(1));
        }

        [Test]
        public async Task PurgingABlacklistEntryDeletesWhatItNamesFromOneRegionOnConfirmationAndNothingElse()
        {
            using DataDirectory data = new DataDirectory();
            using Fixture f = new Fixture(2);
            string admin = await f.Token("moderation:write", "jobs:read");
            UUID forger = UUID.Random();
            AddObject(f.Created[0], UUID.Random(), "made by the forger", forger);
            AddObject(f.Created[0], UUID.Random(), "made by somebody else");
            AddObject(f.Created[0], UUID.Random(), "Spam box 1");
            AddObject(f.Created[1], UUID.Random(), "elsewhere by the forger", forger);
            string path = "/v1/running-regions/" + RegionId(f, 0) + "/blacklist:purge";

            Assert.That((await f.Call(HttpMethod.Post, path, admin, new { kind = "creator", value = forger.ToString() })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "no confirm");
            Assert.That((await f.Call(HttpMethod.Post, path, admin, new { kind = "creator", value = forger.ToString(), confirm = "Purge" })).Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(ObjectCount(f.Created[0]), Is.EqualTo(3));

            (_, JsonElement dry) = await f.Call(HttpMethod.Post, path, admin, new { kind = "creator", value = forger.ToString(), confirm = "purge", dryRun = true });
            Assert.That(dry.GetProperty("objects").GetInt32(), Is.EqualTo(1));
            (_, JsonElement byName) = await f.Call(HttpMethod.Post, path, admin, new { kind = "name", value = "spam box", confirm = "purge", dryRun = true });
            Assert.That(byName.GetProperty("objects").GetInt32(), Is.EqualTo(1), "a name entry matches a prefix, case-insensitively");
            Assert.That(ObjectCount(f.Created[0]), Is.EqualTo(3), "dry runs delete nothing");

            (HttpStatusCode accepted, JsonElement job) = await f.Call(HttpMethod.Post, path, admin, new { kind = "creator", value = forger.ToString(), confirm = "purge" });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
            await WaitForJob(f, admin, job);
            Assert.That(ObjectCount(f.Created[0]), Is.EqualTo(2));
            Assert.That(ObjectCount(f.Created[1]), Is.EqualTo(1), "the other region keeps its object");
        }

        // ---- the lifecycle ----

        private static RegionLifecycle FakeLifecycle(Fixture f, List<string> log, Func<Guid, RegionLifecycle.Definition> definition = null, Func<RegionInfo, Scene> online = null,
            Func<TimeSpan, CancellationToken, Task> delay = null, Func<RegionInfo, bool> registeredElsewhere = null)
        {
            bool logins = true;
            return new RegionLifecycle
            {
                RegisteredElsewhere = registeredElsewhere,
                FindDefinition = definition ?? (id => new RegionLifecycle.Definition(DefinitionLookup.NotThisProcess, null)),
                Offline = scene =>
                {
                    lock (log) log.Add("offline " + scene.RegionInfo.RegionName);
                    f.Scenes.CloseScene(scene);
                },
                Online = online ?? (region => null),
                LoginsEnabled = () => logins,
                SetLogins = enabled => logins = enabled,
                Delay = delay ?? ((time, cancel) => Task.CompletedTask),
            };
        }

        [Test]
        public async Task TakingARegionOfflineNeedsItsNameAndKeepsTheOtherRegionAndDeletesNoObject()
        {
            List<string> log = new List<string>();
            using Fixture f = new Fixture(2, fx => FakeLifecycle(fx, log));
            string admin = await f.Token("regions:control", "jobs:read", "regions:read");
            string path = "/v1/running-regions/" + RegionId(f, 0);

            (HttpStatusCode missing, JsonElement missingBody) = await f.Call(HttpMethod.Delete, path, admin, new { });
            Assert.That(missing, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(missingBody.GetProperty("expected").GetString(), Is.EqualTo("Region A"));
            Assert.That((await f.Call(HttpMethod.Delete, path, admin, new { confirm = "Region B" })).Status, Is.EqualTo(HttpStatusCode.Conflict), "the other region's name is a mismatch");
            Assert.That((await f.Call(HttpMethod.Delete, path, admin, new { confirm = "region a" })).Status, Is.EqualTo(HttpStatusCode.Conflict), "case counts");
            Assert.That((await f.Call(HttpMethod.Delete, "/v1/running-regions/" + Guid.NewGuid(), admin, new { confirm = "Region A" })).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(log, Is.Empty, "a refused request took nothing offline");

            (_, JsonElement dry) = await f.Call(HttpMethod.Delete, path, admin, new { confirm = "Region A", dryRun = true });
            Assert.That((dry.GetProperty("dryRun").GetBoolean(), dry.GetProperty("agents").GetInt32(), dry.GetProperty("regionName").GetString()), Is.EqualTo((true, 0, "Region A")));
            Assert.That(log, Is.Empty, "a dry run did nothing");

            (HttpStatusCode accepted, JsonElement job) = await f.Call(HttpMethod.Delete, path, admin, new { confirm = "Region A" });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
            JsonElement done = await WaitForJob(f, admin, job);
            Assert.That(done.GetProperty("result").GetProperty("state").GetString(), Is.EqualTo("offline"));
            Assert.That(log, Is.EqualTo(new[] { "offline Region A" }));
            Assert.That(f.Scenes.Scenes.Select(s => s.RegionInfo.RegionName), Is.EqualTo(new[] { "Region B" }), "the other region stays up");
            Assert.That((await f.Call(HttpMethod.Get, "/v1/running-regions", admin)).Body.GetProperty("regions").GetArrayLength(), Is.EqualTo(1));
        }

        [Test]
        public async Task TheOfflineCountdownAlertsTheRegionCanBeCancelledAndABusyRegionIsRegionBusy()
        {
            List<string> log = new List<string>();
            TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using Fixture f = new Fixture(1, fx => FakeLifecycle(fx, log, delay: (time, cancel) => release.Task.WaitAsync(cancel)));
            string admin = await f.Token("regions:control", "jobs:read");
            string path = "/v1/running-regions/" + RegionId(f, 0);

            (HttpStatusCode counting, JsonElement job) = await f.Call(HttpMethod.Delete, path, admin, new { confirm = "Region A", delaySeconds = 120, message = "Maintenance" });
            Assert.That(counting, Is.EqualTo(HttpStatusCode.Accepted));
            for (int i = 0; i < 100 && f.Dialogs[0].General.Count == 0; i++)
                await Task.Delay(20);
            Assert.That(f.Dialogs[0].General[0], Is.EqualTo("In 2 minutes: Maintenance"), "the time first, then the operator's text");

            (HttpStatusCode busy, JsonElement busyBody) = await f.Call(HttpMethod.Delete, path, admin, new { confirm = "Region A" });
            Assert.That(busy, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(busyBody.GetProperty("error").GetString(), Is.EqualTo("region_busy"));
            Assert.That(busyBody.GetProperty("message").GetString(), Does.Contain(job.GetProperty("jobId").GetString()));
            Assert.That((await f.Call(HttpMethod.Post, path + "/backup", admin)).Status, Is.EqualTo(HttpStatusCode.Conflict), "a backup is a job of the region too: one at a time");

            // Cancelled while counting: the agents are told it was aborted and the region stays up.
            Assert.That((await f.Call(HttpMethod.Delete, "/v1/jobs/" + job.GetProperty("jobId").GetString(), admin)).Status, Is.EqualTo(HttpStatusCode.OK));
            await WaitForJob(f, admin, job, "cancelled");
            Assert.That(f.Dialogs[0].General.Last(), Is.EqualTo("Taking this region offline was aborted."));
            Assert.That(log, Is.Empty);
            Assert.That(f.Scenes.Scenes.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task ABackupIsAJobPerRegion()
        {
            using Fixture f = new Fixture(1);
            string admin = await f.Token("regions:control", "jobs:read");

            (HttpStatusCode accepted, JsonElement job) = await f.Call(HttpMethod.Post, "/v1/running-regions/" + RegionId(f, 0) + "/backup", admin);

            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
            JsonElement done = await WaitForJob(f, admin, job);
            Assert.That(done.GetProperty("result").GetProperty("persisted").GetBoolean(), Is.True);
            Assert.That((await f.Call(HttpMethod.Post, "/v1/running-regions/" + Guid.NewGuid() + "/backup", admin)).Status, Is.EqualTo(HttpStatusCode.NotFound));
        }

        [Test]
        public async Task BringingARegionOnlineAnswersItsFourRefusalsAndStartsTheOneItFinds()
        {
            List<string> log = new List<string>();
            Guid known = Guid.NewGuid();
            Guid disabled = Guid.NewGuid();
            Guid unreadable = Guid.NewGuid();
            Scene loaded = SceneHelper.CreateFullScene(FreePort(), 1500, 1500, new UUID(known), "Loaded Region");
            try
            {
                using Fixture f = new Fixture(1, fx => FakeLifecycle(fx, log, id =>
                    id == known ? new RegionLifecycle.Definition(DefinitionLookup.Found, loaded.RegionInfo)
                    : id == disabled ? new RegionLifecycle.Definition(DefinitionLookup.Disabled, null)
                    : id == unreadable ? new RegionLifecycle.Definition(DefinitionLookup.SourceUnavailable, null)
                    : new RegionLifecycle.Definition(DefinitionLookup.NotThisProcess, null), region => loaded));
                string admin = await f.Token("regions:control", "jobs:read");

                Assert.That((await f.Call(HttpMethod.Post, "/v1/running-regions", admin, new { regionId = "nonsense" })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That((await f.Call(HttpMethod.Post, "/v1/running-regions", admin, new { })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
                (HttpStatusCode running, JsonElement runningBody) = await f.Call(HttpMethod.Post, "/v1/running-regions", admin, new { regionId = RegionId(f, 0) });
                Assert.That((running, runningBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "region_running")));
                (HttpStatusCode full, JsonElement fullBody) = await f.Call(HttpMethod.Post, "/v1/running-regions", admin, new { regionId = known.ToString() });
                Assert.That((full, fullBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "too_many_regions")), "one region at a time: said before the definitions are read");

                f.Scenes.CloseScene(f.Created[0]);
                (HttpStatusCode missing, JsonElement missingBody) = await f.Call(HttpMethod.Post, "/v1/running-regions", admin, new { regionId = Guid.NewGuid().ToString() });
                Assert.That((missing, missingBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.NotFound, "region_not_found")));
                (HttpStatusCode off, JsonElement offBody) = await f.Call(HttpMethod.Post, "/v1/running-regions", admin, new { regionId = disabled.ToString() });
                Assert.That((off, offBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "region_disabled")));
                Assert.That((await f.Call(HttpMethod.Post, "/v1/running-regions", admin, new { regionId = unreadable.ToString() })).Status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));

                (HttpStatusCode accepted, JsonElement job) = await f.Call(HttpMethod.Post, "/v1/running-regions", admin, new { regionId = known.ToString() });
                Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
                JsonElement done = await WaitForJob(f, admin, job);
                Assert.That((done.GetProperty("result").GetProperty("state").GetString(), done.GetProperty("result").GetProperty("name").GetString()), Is.EqualTo(("online", "Loaded Region")));
            }
            finally
            {
                SceneHelper.TearDownScene(loaded);
            }
        }

        [Test]
        public async Task LoginsAreReadAndSwitchedAndEachNeedsItsOwnScope()
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");
            string reader = await f.Token("regions:read");

            Assert.That((await f.Call(HttpMethod.Get, "/v1/process/logins", reader)).Body.GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That((await f.Call(HttpMethod.Put, "/v1/process/logins", reader, new { enabled = false })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "regions:read does not switch logins");
            Assert.That((await f.Call(HttpMethod.Get, "/v1/process/logins", control)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "regions:control does not read them: regions:read does");
            Assert.That((await f.Call(HttpMethod.Put, "/v1/process/logins", control, new { enabled = false })).Body.GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That((await f.Call(HttpMethod.Get, "/v1/process/logins", reader)).Body.GetProperty("enabled").GetBoolean(), Is.False);
        }

        [Test]
        public async Task EveryDestructiveRouteOfTheSimulatorRefusesAMissingAndAWrongConfirmAndDoesNothing()
        {
            List<string> log = new List<string>();
            using DataDirectory data = new DataDirectory();
            string contentPath = Path.Combine(Path.GetTempPath(), "halcyon-content-" + Guid.NewGuid().ToString("N"));
            using Fixture f = new Fixture(1, fx => FakeLifecycle(fx, log), content: new Halcyon.AdminApi.Content.ContentFolder(contentPath));
            string admin = await f.Token(Halcyon.Security.AdminScopes.Grantable.ToArray());
            string region = RegionId(f, 0);
            UUID owner = UUID.Random();
            AddObject(f.Created[0], owner, "must survive");

            var destructive = f.Server.RouteEndpoints
                .Where(e => e.Metadata.GetMetadata<DestructiveRoute>() != null && !e.RoutePattern.RawText.StartsWith("/v1/process/shutdown") && !e.RoutePattern.RawText.StartsWith("/v1/process/restart"))
                .SelectMany(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().HttpMethods.Select(m => (Method: m, Pattern: e.RoutePattern.RawText)))
                .ToList();
            Assert.That(destructive.Select(d => d.Method + " " + d.Pattern), Is.EquivalentTo(new[]
            {
                "DELETE /v1/running-regions/{id}", "POST /v1/running-regions/{id}/nuke", "POST /v1/running-regions/{id}/blacklist:purge", "POST /v1/process/blacklist:clear",
                "POST /v1/running-regions/{id}/archives:load", "POST /v1/running-regions/{id}/terrain:load", "POST /v1/running-regions/{id}/terrain:fill", "POST /v1/running-regions/{id}/terrain:revert",
            }), "the destructive routes of stages 2 and 3: every one is found from its metadata, none is missed");

            foreach ((string method, string pattern) in destructive)
            {
                string url = pattern.Replace("{id}", region);
                HttpMethod http = new HttpMethod(method);
                object noConfirm = pattern.Contains("nuke") ? new { ownerId = owner.ToString() } : pattern.Contains("purge") ? new { kind = "owner", value = owner.ToString() }
                    : pattern.Contains("archives:load") || pattern.Contains("terrain:load") ? new { file = "x.oar" } : pattern.Contains("terrain:fill") ? new { value = 5.0 } : new { };
                object wrong = pattern.Contains("nuke") ? new { ownerId = owner.ToString(), confirm = "nonsense" } : pattern.Contains("purge") ? new { kind = "owner", value = owner.ToString(), confirm = "nonsense" }
                    : pattern.Contains("archives:load") || pattern.Contains("terrain:load") ? new { file = "x.oar", confirm = "nonsense" } : pattern.Contains("terrain:fill") ? new { value = 5.0, confirm = "nonsense" } : new { confirm = "nonsense" };

                Assert.That((await f.Call(http, url, admin, noConfirm)).Status, Is.EqualTo(HttpStatusCode.BadRequest), method + " " + pattern + ", no confirm");
                Assert.That((await f.Call(http, url, admin, wrong)).Status, Is.EqualTo(HttpStatusCode.Conflict), method + " " + pattern + ", a wrong confirm");
            }

            Assert.That(ObjectCount(f.Created[0], owner), Is.EqualTo(1), "no refused request deleted anything");
            Assert.That(Directory.GetFileSystemEntries(contentPath), Is.Empty, "and none created or loaded a file");
            Directory.Delete(contentPath, true);
            Assert.That(log, Is.Empty, "no refused request took a region offline");
            Assert.That(f.Scenes.Scenes.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task ARegionSelfTokenAndAnObserverCannotChangeAnythingThroughTheSimulatorsRoutes()
        {
            List<string> log = new List<string>();
            using DataDirectory data = new DataDirectory();
            using Fixture f = new Fixture(1, fx => FakeLifecycle(fx, log));
            string region = RegionId(f, 0);
            UUID owner = UUID.Random();
            AddObject(f.Created[0], owner, "must survive");

            Halcyon.AdminApi.Tokens.IssuedToken self = await f.Store.CreateAsync(new Halcyon.AdminApi.Tokens.NewPrincipal
            {
                Kind = Halcyon.AdminApi.Tokens.PrincipalKind.Region,
                UserId = Guid.NewGuid(),
                UserName = "region",
                Scopes = new[] { Halcyon.Security.AdminScopes.RegionSelf },
                RegionPort = 9000,
                RegionHost = "127.0.0.1",
                Label = "test",
                Origin = "test",
            });
            string observer = await f.Token(Halcyon.Security.AdminScopes.Observer.Where(s => s != Halcyon.Security.AdminScopes.AuthLogin).ToArray());

            // Every route of the simulator's groups, from the endpoint metadata (a new route cannot be left out): a region:self token gets 403 from all, an observer from every route whose scope
            // an observer does not hold; nothing is deleted, nobody is kicked, nothing goes offline.
            var routes = f.Server.RouteEndpoints
                .Where(e => e.Metadata.GetMetadata<Halcyon.AdminApi.Auth.AccessRule>()?.Scope != null)
                .SelectMany(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().HttpMethods.Select(m => (Method: m, Pattern: e.RoutePattern.RawText, Scope: e.Metadata.GetMetadata<Halcyon.AdminApi.Auth.AccessRule>().Scope)))
                .Where(r => r.Pattern.StartsWith("/v1/process") || r.Pattern.StartsWith("/v1/running-regions"))
                .ToList();
            Assert.That(routes.Count, Is.GreaterThanOrEqualTo(24), "the process and running-regions routes (the jobs and events are the library's, tested there)");
            int refusedToObserver = 0;
            foreach ((string method, string pattern, string scope) in routes)
            {
                string path = pattern.Replace("{id}", region).Replace("{agentId}", Guid.NewGuid().ToString());
                object body = method == "GET" ? null : new { };
                Assert.That((await f.Call(new HttpMethod(method), path, self.Token, body)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "region:self " + method + " " + pattern);
                if (!Halcyon.Security.AdminScopes.Observer.Contains(scope))
                {
                    Assert.That((await f.Call(new HttpMethod(method), path, observer, body)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "observer " + method + " " + pattern);
                    refusedToObserver++;
                }
            }
            Assert.That(refusedToObserver, Is.GreaterThanOrEqualTo(15), "most routes change something and an observer holds none of their scopes");

            Assert.That(ObjectCount(f.Created[0], owner), Is.EqualTo(1));
            Assert.That(log, Is.Empty);
            Assert.That(f.Scenes.Scenes.Count, Is.EqualTo(1));
            Assert.That((await f.Call(HttpMethod.Get, "/v1/process/logins", observer)).Body.GetProperty("enabled").GetBoolean(), Is.True, "an observer can look, and logins were not switched");
            Assert.That((await f.Call(HttpMethod.Get, "/v1/process/blacklist", observer)).Status, Is.EqualTo(HttpStatusCode.OK));
        }

        // ---- review fixes: the name entry ----

        [TestCase("\u200b")]
        [TestCase("\u00ad")]
        [TestCase("abc\u200b")]
        [TestCase("a\u0301bc")]
        [TestCase("ab")]
        [TestCase("  ab  ")]
        [TestCase("ab\u2028c")]
        [TestCase("\ue000abc")]
        public async Task AnIgnorableOrTooShortNameEntryIsRefusedByAddPurgeAndRemoveAndNothingIsDeleted(string value)
        {
            using DataDirectory data = new DataDirectory();
            using Fixture f = new Fixture(1);
            string admin = await f.Token("moderation:write", "jobs:read");
            AddObject(f.Created[0], UUID.Random(), "Anything at all");
            string region = RegionId(f, 0);

            Assert.That((await f.Call(HttpMethod.Post, "/v1/process/blacklist", admin, new { kind = "name", value })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/running-regions/" + region + "/blacklist:purge", admin, new { kind = "name", value, confirm = "purge", dryRun = true })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/running-regions/" + region + "/blacklist:purge", admin, new { kind = "name", value, confirm = "purge" })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(ObjectCount(f.Created[0]), Is.EqualTo(1));
        }

        [Test]
        public void ANameEntryThatIgnoresCharactersWouldMatchEverythingSoTheMatchersAreOrdinalAndAnEmptyEntryMatchesNothing()
        {
            using Fixture f = new Fixture(1);
            Scene scene = f.Created[0];
            scene.AddBlacklistedName("\u200b");
            scene.AddBlacklistedName("");
            Assert.That(scene.IsBlacklistedName("Any object"), Is.False, "an invariant-culture comparison ignores U+200B and matches every name");

            UUID owner = UUID.Random();
            AddObject(scene, owner, "Spam box");
            SceneObjectGroup group = scene.GetEntities().OfType<SceneObjectGroup>().Single();
            Assert.That(Scene.MatchesBlacklistEntry(group, BlacklistKind.Name, UUID.Zero, "\u200b"), Is.False);
            Assert.That(Scene.MatchesBlacklistEntry(group, BlacklistKind.Name, UUID.Zero, "SPAM"), Is.True, "case is still ignored");
        }

        [Test]
        public async Task APurgeThatWouldDeleteMoreThanHalfTheRegionNeedsConfirmManyAndADryRunShowsTheCount()
        {
            using DataDirectory data = new DataDirectory();
            using Fixture f = new Fixture(1);
            string admin = await f.Token("moderation:write", "jobs:read");
            for (int i = 0; i < 4; i++)
                AddObject(f.Created[0], UUID.Random(), "Spam " + i);
            AddObject(f.Created[0], UUID.Random(), "Keeper");
            string path = "/v1/running-regions/" + RegionId(f, 0) + "/blacklist:purge";

            (_, JsonElement dry) = await f.Call(HttpMethod.Post, path, admin, new { kind = "name", value = "Spam", confirm = "purge", dryRun = true });
            Assert.That((dry.GetProperty("objects").GetInt32(), dry.GetProperty("total").GetInt32()), Is.EqualTo((4, 5)), "the dry run says how many of how many");

            (HttpStatusCode refused, JsonElement body) = await f.Call(HttpMethod.Post, path, admin, new { kind = "name", value = "Spam", confirm = "purge" });
            Assert.That(refused, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body.GetProperty("message").GetString(), Does.Contain("confirmMany"));
            Assert.That(ObjectCount(f.Created[0]), Is.EqualTo(5), "nothing was deleted");

            (HttpStatusCode accepted, JsonElement job) = await f.Call(HttpMethod.Post, path, admin, new { kind = "name", value = "Spam", confirm = "purge", confirmMany = true });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
            await WaitForJob(f, admin, job);
            Assert.That(ObjectCount(f.Created[0]), Is.EqualTo(1));
        }

        [Test]
        public async Task ARemovalWhoseFileCannotBeWrittenSaysSoAndTheEntryIsGoneAllTheSame()
        {
            string value = UUID.Random().ToString();
            using DataDirectory data = new DataDirectory();
            using Fixture f = new Fixture(1);
            string admin = await f.Token("moderation:write", "diagnostics:read");
            {
                Assert.That((await f.Call(HttpMethod.Post, "/v1/process/blacklist", admin, new { kind = "owner", value })).Body.GetProperty("persisted").GetBoolean(), Is.True);

                // The data directory is now a plain file: nothing can be written under it.
                string notADirectory = Path.Combine(data.Path, "a-file");
                File.WriteAllText(notADirectory, "x");
                Environment.SetEnvironmentVariable("HALCYON_DATA_DIR", notADirectory);

                (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Delete, "/v1/process/blacklist?kind=owner&value=" + value, admin);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That((body.GetProperty("removed").GetBoolean(), body.GetProperty("persisted").GetBoolean()), Is.EqualTo((true, false)));
                Assert.That((await f.Call(HttpMethod.Get, "/v1/process/blacklist", admin)).Body.GetProperty("entries").GetArrayLength(), Is.EqualTo(0));
            }
        }

        [Test]
        public async Task TheBlacklistCanBeReadOnTheRezPathWhileTheRouteChangesIt()
        {
            using DataDirectory data = new DataDirectory();
            using Fixture f = new Fixture(1);
            Scene scene = f.Created[0];
            using CancellationTokenSource stop = new CancellationTokenSource();
            Exception failure = null;
            Task reader = Task.Run(() =>
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        scene.IsBlacklistedName("Some object name");
                        scene.IsBlacklistedOwner(UUID.Random());
                        scene.GetBlacklistEntries();
                    }
                }
                catch (Exception e)
                {
                    failure = e;
                }
            });

            for (int i = 0; i < 300 && failure == null; i++)
            {
                scene.AddBlacklistEntry(BlacklistKind.Name, UUID.Zero, "entry " + i);
                scene.AddBlacklistEntry(BlacklistKind.Owner, UUID.Random(), null);
                if (i % 3 == 0)
                    scene.BlacklistClear();
            }
            stop.Cancel();
            await reader;

            Assert.That(failure, Is.Null, "the lists are read and changed under one lock: " + failure);
        }

        // ---- review fixes: the persist before the close ----

        private static SceneObjectGroup AddChangedObject(Scene scene, string name)
        {
            SceneObjectPart part = SceneUtil.RandomSOP(name, (uint)Random.Shared.Next(100, 100000));
            part.OwnerID = UUID.Random();
            SceneObjectGroup group = new SceneObjectGroup(part);
            scene.AddNewSceneObject(group, true);
            return group;
        }

        [Test]
        public async Task TheEditsThatLiveOnlyInTheSceneAreFlushedBeforeTheRegionIsClosed()
        {
            List<string> log = new List<string>();
            RecordingDataStore store = new RecordingDataStore();
            using Fixture f = new Fixture(1, fx => FakeLifecycle(fx, log), store);
            string admin = await f.Token("regions:control", "jobs:read");
            SceneObjectGroup recent = AddChangedObject(f.Created[0], "Only in the scene");
            Assert.That(store.Stored, Is.Empty, "not written to the database yet");

            (HttpStatusCode accepted, JsonElement job) = await f.Call(HttpMethod.Delete, "/v1/running-regions/" + RegionId(f, 0), admin, new { confirm = "Region A" });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
            await WaitForJob(f, admin, job);

            Assert.That(store.Stored, Does.Contain(recent.UUID), "the edit was persisted before the scene closed");
            Assert.That(log, Is.EqualTo(new[] { "offline Region A" }));
        }

        [Test]
        public async Task AFailedBackupLeavesTheRegionUpAndItsObjectsMarkedChangedSoALaterBackupStoresThem()
        {
            List<string> log = new List<string>();
            RecordingDataStore store = new RecordingDataStore { Failing = true };
            using Fixture f = new Fixture(1, fx => FakeLifecycle(fx, log), store);
            string admin = await f.Token("regions:control", "jobs:read");
            SceneObjectGroup recent = AddChangedObject(f.Created[0], "Must not be lost");
            string path = "/v1/running-regions/" + RegionId(f, 0);

            (_, JsonElement offline) = await f.Call(HttpMethod.Delete, path, admin, new { confirm = "Region A" });
            JsonElement failed = await WaitForJob(f, admin, offline, "failed");
            Assert.That(failed.GetProperty("error").GetProperty("message").GetString(), Does.Contain("BackupFailedException"));
            Assert.That(log, Is.Empty, "the region was not closed over changes the database does not have");
            Assert.That(f.Scenes.Scenes.Count, Is.EqualTo(1));
            (_, JsonElement backup) = await f.Call(HttpMethod.Post, path + "/backup", admin);
            await WaitForJob(f, admin, backup, "failed");

            store.Failing = false;
            (_, JsonElement again) = await f.Call(HttpMethod.Post, path + "/backup", admin);
            await WaitForJob(f, admin, again);
            Assert.That(store.Stored, Does.Contain(recent.UUID), "unchanged by the failures: the object was still marked changed");
        }

        [Test]
        public async Task AnEditMadeAfterTheFirstPersistIsPersistedAgainAndAFailureOfThatSecondPersistLeavesTheRegionUp()
        {
            List<string> log = new List<string>();
            RecordingDataStore store = new RecordingDataStore();
            using Fixture f = new Fixture(1, fx => FakeLifecycle(fx, log), store);
            string admin = await f.Token("regions:control", "jobs:read");
            AddChangedObject(f.Created[0], "Before");
            SceneObjectGroup late = null;
            store.OnStore = call =>
            {
                if (call == 1)
                    late = AddChangedObject(f.Created[0], "In the gap");
            };
            string path = "/v1/running-regions/" + RegionId(f, 0);

            (_, JsonElement job) = await f.Call(HttpMethod.Delete, path, admin, new { confirm = "Region A" });
            await WaitForJob(f, admin, job);
            Assert.That(store.Stored, Does.Contain(late.UUID), "the edit made in the gap was not lost");
            Assert.That(log, Is.EqualTo(new[] { "offline Region A" }));
        }

        [Test]
        public async Task ASecondPersistThatFailsFailsTheOfflineAndTheRegionStaysUp()
        {
            List<string> log = new List<string>();
            RecordingDataStore store = new RecordingDataStore();
            using Fixture f = new Fixture(1, fx => FakeLifecycle(fx, log), store);
            string admin = await f.Token("regions:control", "jobs:read");
            AddChangedObject(f.Created[0], "Before");
            store.OnStore = call =>
            {
                if (call == 1)
                    AddChangedObject(f.Created[0], "In the gap");
                if (call == 2)
                    store.Failing = true;
            };

            (_, JsonElement job) = await f.Call(HttpMethod.Delete, "/v1/running-regions/" + RegionId(f, 0), admin, new { confirm = "Region A" });
            await WaitForJob(f, admin, job, "failed");

            Assert.That(log, Is.Empty);
            Assert.That(f.Scenes.Scenes.Count, Is.EqualTo(1), "the second persist failed, so the scene was not closed");
        }

        [Test]
        public async Task OnlineIsRefusedWhileTheGridHasTheRegionRegisteredToAnotherProcessAndAcceptedWhenItIsNot()
        {
            List<string> log = new List<string>();
            Guid known = Guid.NewGuid();
            bool elsewhere = true;
            Scene loaded = SceneHelper.CreateFullScene(FreePort(), 1501, 1500, new UUID(known), "Moved Region");
            try
            {
                using Fixture f = new Fixture(0, fx => FakeLifecycle(fx, log, id => new RegionLifecycle.Definition(DefinitionLookup.Found, loaded.RegionInfo), region => loaded,
                    registeredElsewhere: region => elsewhere));
                string admin = await f.Token("regions:control", "jobs:read");

                (HttpStatusCode refused, JsonElement body) = await f.Call(HttpMethod.Post, "/v1/running-regions", admin, new { regionId = known.ToString() });
                Assert.That((refused, body.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "region_registered_elsewhere")));
                Assert.That(body.GetProperty("message").GetString(), Does.Contain("offline there first"));
                Assert.That(f.Scenes.Scenes, Is.Empty, "nothing was loaded");

                elsewhere = false;
                (HttpStatusCode accepted, JsonElement job) = await f.Call(HttpMethod.Post, "/v1/running-regions", admin, new { regionId = known.ToString() });
                Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
                await WaitForJob(f, admin, job);
            }
            finally
            {
                SceneHelper.TearDownScene(loaded);
            }
        }
    }
}
