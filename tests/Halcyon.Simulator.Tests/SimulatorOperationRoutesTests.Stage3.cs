using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Content;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.CoreModules.World.Serializer;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// Forwards every call to the real serializer module and runs a hook before an object is serialised for a save: a test holds a save open between its objects, to cancel it or to see the region busy.
    /// (Public, as <see cref="DispatchProxy"/> needs.)
    /// </summary>
    public class SerializerGate : DispatchProxy
    {
        public IRegionSerializerModule Target;
        public Action BeforeSaveGroup;

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            if (targetMethod.Name == nameof(IRegionSerializerModule.SaveGroupToOriginalXml))
                BeforeSaveGroup?.Invoke();
            try
            {
                return targetMethod.Invoke(Target, args);
            }
            catch (TargetInvocationException e)
            {
                ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
    }

    /// <summary>
    /// Stage 3 of handoff brief 43 over HTTP against real scenes with the real archiver, terrain and serializer modules (ADR 0037 decision 8): the content folder, the archives routes as jobs, the file-name
    /// rules, a save that leaves nothing under its name when it is cancelled, and the terrain routes.
    /// </summary>
    public sealed partial class SimulatorOperationRoutesTests
    {
        private sealed class QuietEstate : IEstateModule
        {
            public string Name { get { return "Quiet estate module"; } }
            public bool IsSharedModule { get { return false; } }
            public void Initialize(Scene scene, IConfigSource source) { }
            public void PostInitialize() { }
            public void Close() { }
            public uint GetRegionFlags() { return 0; }
            public bool IsManager(UUID avatarID) { return false; }
            public void sendRegionHandshakeToAll() { }
            public void sendRegionInfoPacketToAll() { }
            public EstateResult EstateBanUser(UUID user, bool isBanned) { return EstateResult.Success; }
            public EstateResult EstateAllowUser(UUID user, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateAllowGroup(UUID group, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateQueryBannedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedGroup(UUID group) { return EstateResult.Success; }
        }

        /// <summary>A region process's content routes over a real folder: scenes with the archiver, terrain and serializer modules, an administrator token and the folder's path (the tests look at the disk).</summary>
        private sealed class ContentRig : IDisposable
        {
            public readonly string Dir = Path.Combine(Path.GetTempPath(), "halcyon-content-rig-" + Guid.NewGuid().ToString("N"));
            public readonly Fixture F;
            public readonly string Admin;
            public readonly string Region;
            public readonly SerializerGate Gate;

            public ContentRig(int regions = 1, int writeLimit = 0, Halcyon.Region.CoreModules.World.Archiver.ArchiveLimits limits = null)
            {
                F = new Fixture(regions, content: new ContentFolder(Dir), writeLimit: writeLimit, limits: limits);
                ConfigSource config = new ConfigSource();
                config.AddConfig("Startup");
                foreach (Scene scene in F.Created)
                {
                    TerrainModule terrain = new TerrainModule();
                    terrain.Initialize(config);
                    terrain.AddRegion(scene);
                    SerializerModule serializer = new SerializerModule();
                    serializer.Initialize(scene, config);
                    scene.UnregisterModuleInterface<IRegionSerializerModule>(serializer);
                    IRegionSerializerModule proxy = DispatchProxy.Create<IRegionSerializerModule, SerializerGate>();
                    SerializerGate gate = (SerializerGate)(object)proxy;
                    gate.Target = serializer;
                    scene.RegisterModuleInterface<IRegionSerializerModule>(proxy);
                    Gate ??= gate;
                    new ArchiverModule().Initialize(scene, config);
                    scene.RegisterModuleInterface<IEstateModule>(new QuietEstate());
                }

                Region = F.Created[0].RegionInfo.RegionID.ToString();
                Admin = F.Token("content:read", "content:write", "jobs:read").GetAwaiter().GetResult();
            }

            public string PathOf(string name)
            {
                return Path.Combine(Dir, name);
            }

            public string[] Files()
            {
                return Directory.EnumerateFileSystemEntries(Dir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            }

            public string Base(string suffix)
            {
                return "/v1/running-regions/" + Region + "/" + suffix;
            }

            public void Dispose()
            {
                F.Dispose();
                try
                {
                    Directory.Delete(Dir, true);
                }
                catch (IOException)
                {
                }
            }
        }

        // An archive load keeps no-copy objects out of its replacement (the region's and the archive's alike), so the objects of these tests are copyable, as a viewer's rezzed object is.
        private static void AddCopyable(Scene scene, UUID owner, string name, UUID? creator = null)
        {
            SceneObjectPart part = new SceneObjectPart(owner, PrimitiveBaseShape.CreateSphere(), new Vector3(10 + Random.Shared.Next(200), 20, 30), Quaternion.Identity, Vector3.Zero, false) { Name = name };
            if (creator.HasValue)
                part.CreatorID = creator.Value;
            scene.AddNewSceneObject(new SceneObjectGroup(part), false);
        }

        private static string Sha(string path)
        {
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        }

        // ---- the listing ----

        [Test]
        public async Task TheContentFolderIsListedByFileNameAndNeverByPathAndNeedsContentRead()
        {
            using ContentRig r = new ContentRig();
            File.WriteAllText(r.PathOf("b.oar"), "12345");
            File.WriteAllText(r.PathOf("a.r32"), "1");
            File.WriteAllText(r.PathOf(".partial-1-x.oar"), "leftover");
            Directory.CreateDirectory(r.PathOf("a-directory"));

            (HttpStatusCode status, JsonElement body) = await r.F.Call(HttpMethod.Get, "/v1/process/content", r.Admin);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("files").EnumerateArray().Select(f => (f.GetProperty("name").GetString(), f.GetProperty("size").GetInt64())), Is.EqualTo(new[] { ("a.r32", 1L), ("b.oar", 5L) }));
            Assert.That(body.GetProperty("truncated").GetBoolean(), Is.False);
            Assert.That(body.ToString(), Does.Not.Contain(Path.GetFileName(r.Dir)), "no path of the folder in the answer");

            string writeOnly = await r.F.Token("content:write");
            Assert.That((await r.F.Call(HttpMethod.Get, "/v1/process/content", writeOnly)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "content:write does not list: content:read does");
        }

        // ---- the archives: save, load, and the names ----

        [Test]
        public async Task AnArchiveIsSavedAsAJobLoadedBackAsAJobAndSavedAgainUnderASecondNameWithTheSameObjects()
        {
            using ContentRig r = new ContentRig();
            Scene scene = r.F.Created[0];
            UUID owner = UUID.Random();
            AddCopyable(scene, owner, "alpha");
            AddCopyable(scene, owner, "beta");
            AddCopyable(scene, owner, "gamma");

            (HttpStatusCode accepted, JsonElement job) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "first.oar", storeAssets = false });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(job.GetProperty("kind").GetString(), Is.EqualTo("content.archive.save"));
            JsonElement saved = await WaitForJob(r.F, r.Admin, job);
            Assert.That(saved.GetProperty("result").GetProperty("file").GetString(), Is.EqualTo("first.oar"), "a job names the file, never the folder's path");
            Assert.That(saved.GetProperty("result").GetProperty("objects").GetInt32(), Is.EqualTo(3));
            Assert.That(saved.ToString(), Does.Not.Contain(Path.GetFileName(r.Dir)));
            Assert.That(r.Files(), Is.EqualTo(new[] { "first.oar" }), "the archive is in the folder and no temporary file is left");

            (_, JsonElement listing) = await r.F.Call(HttpMethod.Get, "/v1/process/content", r.Admin);
            Assert.That(listing.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("name").GetString()), Is.EqualTo(new[] { "first.oar" }));

            // A save to the first name without overwrite is 409 file_exists and leaves the file as it was.
            string before = Sha(r.PathOf("first.oar"));
            AddCopyable(scene, owner, "delta");
            (HttpStatusCode exists, JsonElement existsBody) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "first.oar", storeAssets = false });
            Assert.That((exists, existsBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "file_exists")));
            Assert.That(Sha(r.PathOf("first.oar")), Is.EqualTo(before), "the file is as it was");
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "first.oar", storeAssets = false, overwrite = false })).Status, Is.EqualTo(HttpStatusCode.Conflict));

            // The region now has four objects; loading the first archive replaces them with the three it holds.
            Assert.That(ObjectCount(scene), Is.EqualTo(4));
            (HttpStatusCode noConfirm, JsonElement noConfirmBody) = await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "first.oar" });
            Assert.That((noConfirm, noConfirmBody.GetProperty("error").GetString(), noConfirmBody.GetProperty("expected").GetString()), Is.EqualTo((HttpStatusCode.BadRequest, "confirmation_required", "load")));
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "first.oar", confirm = "Load" })).Status, Is.EqualTo(HttpStatusCode.Conflict), "case counts");
            Assert.That(ObjectCount(scene), Is.EqualTo(4), "a refused request loaded nothing");

            (HttpStatusCode loading, JsonElement loadJob) = await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "first.oar", confirm = "load" });
            Assert.That(loading, Is.EqualTo(HttpStatusCode.Accepted));
            JsonElement loaded = await WaitForJob(r.F, r.Admin, loadJob);
            Assert.That((loaded.GetProperty("result").GetProperty("objectsInArchive").GetInt32(), loaded.GetProperty("result").GetProperty("objectsLoaded").GetInt32()), Is.EqualTo((3, 3)));
            Assert.That(ObjectCount(scene), Is.EqualTo(3));
            Assert.That(scene.GetSceneObjectPart("delta"), Is.Null, "what the archive did not hold is gone");

            // Saved again under a second name: the same objects.
            (_, JsonElement secondJob) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "second.oar", storeAssets = false });
            JsonElement second = await WaitForJob(r.F, r.Admin, secondJob);
            Assert.That(second.GetProperty("result").GetProperty("objects").GetInt32(), Is.EqualTo(3));
            Assert.That(r.Files(), Is.EqualTo(new[] { "first.oar", "second.oar" }));

            // overwrite true replaces the first, whole.
            (HttpStatusCode over, JsonElement overJob) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "first.oar", storeAssets = false, overwrite = true });
            Assert.That(over, Is.EqualTo(HttpStatusCode.Accepted));
            await WaitForJob(r.F, r.Admin, overJob);
            Assert.That(r.Files(), Is.EqualTo(new[] { "first.oar", "second.oar" }));
        }

        [Test]
        public async Task ALoadDryRunCountsWhatTheArchiveHoldsAndWhatItWouldReplaceAndChangesNothing()
        {
            using ContentRig r = new ContentRig();
            Scene scene = r.F.Created[0];
            UUID owner = UUID.Random();
            AddCopyable(scene, owner, "one");
            AddCopyable(scene, owner, "two");
            (_, JsonElement saveJob) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "region.oar", storeAssets = false });
            await WaitForJob(r.F, r.Admin, saveJob);
            AddCopyable(scene, owner, "three");

            (HttpStatusCode status, JsonElement dry) = await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "region.oar", confirm = "load", dryRun = true });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((dry.GetProperty("dryRun").GetBoolean(), dry.GetProperty("archiveObjects").GetInt32(), dry.GetProperty("regionObjects").GetInt32(), dry.GetProperty("replacesTerrain").GetBoolean(), dry.GetProperty("replacesSettings").GetBoolean()),
                Is.EqualTo((true, 2, 3, true, true)));
            Assert.That(ObjectCount(scene), Is.EqualTo(3), "a dry run changed nothing");
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "region.oar", dryRun = true })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "a dry run needs the confirmation too");
            File.WriteAllText(r.PathOf("junk.oar"), "this is not an archive");
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "junk.oar", confirm = "load", dryRun = true })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "not an archive");
        }

        [Test]
        public async Task AnEmptyListOfAllowedIdsOrCreatorsIsRefusedAndNothingIsLoadedOrWritten()
        {
            using ContentRig r = new ContentRig();
            AddCopyable(r.F.Created[0], UUID.Random(), "keep me");
            File.WriteAllText(r.PathOf("some.oar"), "x");

            // A filtered load that allows nobody would delete every object and load none: not the same as leaving the filter out.
            (HttpStatusCode load, JsonElement loadBody) = await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "some.oar", confirm = "load", allowedIds = new string[0] });
            Assert.That((load, loadBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.BadRequest, "invalid_request")));
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "new.oar", storeAssets = true, allowedCreators = new string[0] })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "some.oar", confirm = "load", allowedIds = new[] { "not-a-uuid" } })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(r.Files(), Is.EqualTo(new[] { "some.oar" }));
            Assert.That(r.F.Created[0].GetSceneObjectPart("keep me"), Is.Not.Null);
        }

        [Test]
        public async Task AnArchiveThatCannotBeReadFailsTheLoadJobAndLeavesTheRegionAsItWas()
        {
            using ContentRig r = new ContentRig();
            Scene scene = r.F.Created[0];
            AddCopyable(scene, UUID.Random(), "keep me");
            File.WriteAllText(r.PathOf("junk.oar"), "this is not an archive");

            (HttpStatusCode accepted, JsonElement job) = await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = "junk.oar", confirm = "load" });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
            JsonElement failed = await WaitForJob(r.F, r.Admin, job, "failed");

            Assert.That(failed.GetProperty("error").GetProperty("code").GetString(), Is.EqualTo("load_failed_region_unchanged"), "a code and a fixed sentence, never the exception's text");
            Assert.That(scene.GetSceneObjectPart("keep me"), Is.Not.Null);
        }

        private static IEnumerable<TestCaseData> BadNames()
        {
            yield return new TestCaseData("../escape.oar");
            yield return new TestCaseData("..\\escape.oar");
            yield return new TestCaseData("sub/dir.oar");
            yield return new TestCaseData("sub\\dir.oar");
            yield return new TestCaseData("/etc/passwd");
            yield return new TestCaseData("C:\\x.oar");
            yield return new TestCaseData("C:x.oar");
            yield return new TestCaseData("line\nbreak.oar");
            yield return new TestCaseData("nul\0byte.oar");
            yield return new TestCaseData(".hidden.oar");
            yield return new TestCaseData("trailing.dot.");
            yield return new TestCaseData("a b.oar");
            yield return new TestCaseData("NUL");
            yield return new TestCaseData("com1.oar");
            yield return new TestCaseData("%2e%2e%2fescape");
            yield return new TestCaseData(new string('x', 256));
            yield return new TestCaseData("");
            yield return new TestCaseData(null);
        }

        [TestCaseSource(nameof(BadNames))]
        public async Task ABadFileNameIsRefusedByEveryContentRouteBeforeTheFolderIsTouched(string name)
        {
            using ContentRig r = new ContentRig();
            File.WriteAllText(r.PathOf("good.oar"), "12345");
            string[] before = r.Files();

            (string path, object body)[] calls =
            {
                (r.Base("archives:load"), new { file = name, confirm = "load" }),
                (r.Base("archives:load"), new { file = name, confirm = "load", dryRun = true }),
                (r.Base("archives:save"), new { file = name, storeAssets = false, overwrite = true }),
                (r.Base("archives:scan"), new { file = name }),
                (r.Base("terrain:load"), new { file = name, confirm = "load" }),
                (r.Base("terrain:save"), new { file = name, overwrite = true }),
            };

            foreach ((string path, object body) in calls)
            {
                (HttpStatusCode status, JsonElement error) = await r.F.Call(HttpMethod.Post, path, r.Admin, body);
                Assert.That((status, error.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.BadRequest, "invalid_file_name")), path);
            }

            Assert.That(r.Files(), Is.EqualTo(before), "nothing was created, replaced or removed");
            Assert.That(File.ReadAllText(r.PathOf("good.oar")), Is.EqualTo("12345"));
            Assert.That((await r.F.Call(HttpMethod.Get, "/v1/jobs", r.Admin)).Body.GetProperty("jobs").GetArrayLength(), Is.EqualTo(0), "no job was started");
            Assert.That(Directory.Exists(Path.Combine(Path.GetTempPath(), "escape.oar")), Is.False);
        }

        [Test]
        public async Task AMissingFileIs404FileNotFoundBeforeAnyJobStartsAndANameThatIsADirectoryIs400()
        {
            using ContentRig r = new ContentRig();
            Directory.CreateDirectory(r.PathOf("adir"));
            File.WriteAllText(r.PathOf("empty.oar"), "");

            foreach ((string path, object body) in new (string, object)[]
            {
                (r.Base("archives:load"), new { file = "missing.oar", confirm = "load" }),
                (r.Base("archives:load"), new { file = "missing.oar", confirm = "load", dryRun = true }),
                (r.Base("archives:scan"), new { file = "missing.oar" }),
                (r.Base("terrain:load"), new { file = "missing.r32", confirm = "load" }),
            })
            {
                (HttpStatusCode status, JsonElement error) = await r.F.Call(HttpMethod.Post, path, r.Admin, body);
                Assert.That((status, error.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.NotFound, "file_not_found")), path);
            }

            foreach (string notRegular in new[] { "adir", "empty.oar" })
            {
                (HttpStatusCode status, JsonElement error) = await r.F.Call(HttpMethod.Post, r.Base("archives:load"), r.Admin, new { file = notRegular, confirm = "load" });
                Assert.That((status, error.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.BadRequest, "invalid_file_name")), notRegular);
            }

            (HttpStatusCode saveOverDir, JsonElement saveOverDirBody) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "adir", storeAssets = false, overwrite = true });
            Assert.That((saveOverDir, saveOverDirBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.BadRequest, "invalid_file_name")), "never over a directory");
            Assert.That((await r.F.Call(HttpMethod.Get, "/v1/jobs", r.Admin)).Body.GetProperty("jobs").GetArrayLength(), Is.EqualTo(0));
        }

        [Test]
        public async Task ACancelledSaveLeavesNothingUnderItsNameAndNoTemporaryFile()
        {
            using ContentRig r = new ContentRig();
            Scene scene = r.F.Created[0];
            AddCopyable(scene, UUID.Random(), "one");
            AddCopyable(scene, UUID.Random(), "two");
            File.WriteAllText(r.PathOf("taken.oar"), "the first file");
            string before = Sha(r.PathOf("taken.oar"));

            // Hold the save open before its first object is written, then cancel the job.
            using ManualResetEventSlim inSave = new ManualResetEventSlim(false);
            using ManualResetEventSlim release = new ManualResetEventSlim(false);
            r.Gate.BeforeSaveGroup = () =>
            {
                inSave.Set();
                release.Wait(TimeSpan.FromSeconds(20));
            };

            (HttpStatusCode accepted, JsonElement job) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "taken.oar", storeAssets = false, overwrite = true });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(inSave.Wait(TimeSpan.FromSeconds(20)), Is.True, "the save is under way");
            Assert.That(r.Files().Any(n => n.StartsWith(".partial-")), Is.True, "and writes a temporary file, not the name");

            (HttpStatusCode cancelled, _) = await r.F.Call(HttpMethod.Delete, "/v1/jobs/" + job.GetProperty("jobId").GetString(), r.Admin);
            Assert.That(cancelled, Is.Not.EqualTo(HttpStatusCode.Conflict), "a save is cancellable");
            release.Set();
            await WaitForJob(r.F, r.Admin, job, "cancelled");

            Assert.That(r.Files(), Is.EqualTo(new[] { "taken.oar" }), "no temporary file is left");
            Assert.That(Sha(r.PathOf("taken.oar")), Is.EqualTo(before), "the first file is as it was: a cancelled save leaves nothing under its name");

            // And a cancelled save to a name that did not exist leaves no such name.
            r.Gate.BeforeSaveGroup = () =>
            {
                inSave.Set();
                release.Wait(TimeSpan.FromSeconds(20));
            };
            inSave.Reset();
            release.Reset();
            (_, JsonElement second) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "never.oar", storeAssets = false });
            Assert.That(inSave.Wait(TimeSpan.FromSeconds(20)), Is.True);
            await r.F.Call(HttpMethod.Delete, "/v1/jobs/" + second.GetProperty("jobId").GetString(), r.Admin);
            release.Set();
            await WaitForJob(r.F, r.Admin, second, "cancelled");
            Assert.That(r.Files(), Is.EqualTo(new[] { "taken.oar" }));
            r.Gate.BeforeSaveGroup = null;
        }

        [Test]
        public async Task OneHeavyJobAtATimePerRegionAndTheTerrainRoutesRefuseWhileAJobHoldsTheRegion()
        {
            using ContentRig r = new ContentRig();
            AddCopyable(r.F.Created[0], UUID.Random(), "one");
            using ManualResetEventSlim inSave = new ManualResetEventSlim(false);
            using ManualResetEventSlim release = new ManualResetEventSlim(false);
            r.Gate.BeforeSaveGroup = () =>
            {
                inSave.Set();
                release.Wait(TimeSpan.FromSeconds(20));
            };

            (_, JsonElement job) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "a.oar", storeAssets = false });
            Assert.That(inSave.Wait(TimeSpan.FromSeconds(20)), Is.True);

            (HttpStatusCode second, JsonElement secondBody) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "b.oar", storeAssets = false });
            Assert.That((second, secondBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "region_busy")));
            Assert.That(secondBody.GetProperty("message").GetString(), Does.Contain(job.GetProperty("jobId").GetString()), "the running job's id");
            (HttpStatusCode terrain, JsonElement terrainBody) = await r.F.Call(HttpMethod.Post, r.Base("terrain:elevate"), r.Admin, new { amount = 5 });
            Assert.That((terrain, terrainBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "region_busy")));
            (HttpStatusCode load, _) = await r.F.Call(HttpMethod.Post, r.Base("archives:scan"), r.Admin, new { file = "missing.oar" });
            Assert.That(load, Is.EqualTo(HttpStatusCode.NotFound), "a missing file is answered before the busy region is looked at");

            release.Set();
            await WaitForJob(r.F, r.Admin, job);
            r.Gate.BeforeSaveGroup = null;
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:elevate"), r.Admin, new { amount = 5 })).Status, Is.EqualTo(HttpStatusCode.OK), "and then the region is free");
        }

        [Test]
        public async Task AScanNamesTheAssetCreatorsOfAnArchiveAsAJobAndChangesNothing()
        {
            using ContentRig r = new ContentRig();
            Scene scene = r.F.Created[0];
            UUID creator = UUID.Random();
            AddCopyable(scene, UUID.Random(), "mesh object", creator);
            SceneObjectPart part = scene.GetSceneObjectPart("mesh object");
            part.Shape.SculptType = (byte)SculptType.Mesh;
            part.Shape.SculptTexture = UUID.Random();
            (_, JsonElement saveJob) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "region.oar", storeAssets = false });
            await WaitForJob(r.F, r.Admin, saveJob);

            (HttpStatusCode accepted, JsonElement job) = await r.F.Call(HttpMethod.Post, r.Base("archives:scan"), r.Admin, new { file = "region.oar" });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
            JsonElement done = await WaitForJob(r.F, r.Admin, job);

            JsonElement[] creators = done.GetProperty("result").GetProperty("creators").EnumerateArray().ToArray();
            Assert.That(creators.Select(c => (c.GetProperty("id").GetString(), c.GetProperty("assets").GetInt32())), Is.EqualTo(new[] { (creator.ToString(), 1) }));
            Assert.That(ObjectCount(scene), Is.EqualTo(1));

            string readOnly = await r.F.Token("content:read", "jobs:read");
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("archives:scan"), readOnly, new { file = "region.oar" })).Status, Is.EqualTo(HttpStatusCode.Accepted), "content:read scans");
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("archives:load"), readOnly, new { file = "region.oar", confirm = "load" })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "and cannot load");
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("archives:save"), readOnly, new { file = "x.oar", storeAssets = false })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "or save");
        }

        [Test]
        public async Task AnArchiveRouteNamesItsRegionAndAnotherRegionIsNeverTouched()
        {
            using ContentRig r = new ContentRig(2);
            UUID owner = UUID.Random();
            AddCopyable(r.F.Created[0], owner, "in A");
            AddCopyable(r.F.Created[1], owner, "in B");
            AddCopyable(r.F.Created[1], owner, "also in B");
            (_, JsonElement saveJob) = await r.F.Call(HttpMethod.Post, r.Base("archives:save"), r.Admin, new { file = "a.oar", storeAssets = false });
            await WaitForJob(r.F, r.Admin, saveJob);

            string regionB = r.F.Created[1].RegionInfo.RegionID.ToString();
            (HttpStatusCode accepted, JsonElement loadJob) = await r.F.Call(HttpMethod.Post, "/v1/running-regions/" + regionB + "/archives:load", r.Admin, new { file = "a.oar", confirm = "load" });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted));
            await WaitForJob(r.F, r.Admin, loadJob);

            Assert.That(ObjectCount(r.F.Created[0]), Is.EqualTo(1), "region A is as it was");
            Assert.That(ObjectCount(r.F.Created[1]), Is.EqualTo(1), "region B holds what the archive held");
            Assert.That((await r.F.Call(HttpMethod.Post, "/v1/running-regions/" + Guid.NewGuid() + "/archives:load", r.Admin, new { file = "a.oar", confirm = "load" })).Status, Is.EqualTo(HttpStatusCode.NotFound));
        }

        // ---- terrain ----

        private static double Height(Scene scene, int x, int y)
        {
            return scene.Heightmap[x, y];
        }

        [Test]
        public async Task TheTerrainRoutesChangeTheRegionsHeightmapAndNameTheRegion()
        {
            using ContentRig r = new ContentRig(2);
            Scene scene = r.F.Created[0];
            Scene other = r.F.Created[1];
            double otherBefore = Height(other, 10, 10);

            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:fill"), r.Admin, new { value = 21.0, confirm = "fill" })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Height(scene, 3, 3), Is.EqualTo(21.0));
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:elevate"), r.Admin, new { amount = 4.5 })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:lower"), r.Admin, new { amount = 0.5 })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:multiply"), r.Admin, new { factor = 2 })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Height(scene, 3, 3), Is.EqualTo(50.0));
            Assert.That(Height(other, 10, 10), Is.EqualTo(otherBefore), "the other region is not touched: the region is named, never selected");

            scene.Heightmap[0, 5] = 77.0;
            (HttpStatusCode flip, JsonElement flipBody) = await r.F.Call(HttpMethod.Post, r.Base("terrain:flip"), r.Admin, new { direction = "x" });
            Assert.That((flip, flipBody.GetProperty("applied").GetBoolean()), Is.EqualTo((HttpStatusCode.OK, true)));
            Assert.That(Height(scene, 255, 5), Is.EqualTo(77.0));
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:flip"), r.Admin, new { direction = "up" })).Status, Is.EqualTo(HttpStatusCode.BadRequest));

            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:rescale"), r.Admin, new { min = 0, max = 100 })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Height(scene, 255, 5), Is.EqualTo(100.0).Within(0.001));
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:fill"), r.Admin, new { value = 8.0, confirm = "fill" })).Status, Is.EqualTo(HttpStatusCode.OK));
            (HttpStatusCode flat, _) = await r.F.Call(HttpMethod.Post, r.Base("terrain:rescale"), r.Admin, new { min = 0, max = 100 });
            Assert.That(flat, Is.EqualTo(HttpStatusCode.BadRequest), "a flat terrain has nothing to stretch");
            Assert.That(Height(scene, 3, 3), Is.EqualTo(8.0), "and is left as it was");

            // bake then revert
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:bake"), r.Admin)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:elevate"), r.Admin, new { amount = 30 })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:revert"), r.Admin, new { confirm = "revert" })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Height(scene, 3, 3), Is.EqualTo(8.0));
        }

        [TestCase("{}")]
        [TestCase("{\"amount\":null}")]
        [TestCase("{\"amount\":\"high\"}")]
        [TestCase("{\"amount\":1e30}")]
        [TestCase("{\"amount\":-10001}")]
        public async Task ABadTerrainValueIsRefusedAndTheTerrainIsUntouched(string raw)
        {
            using ContentRig r = new ContentRig();
            double before = Height(r.F.Created[0], 5, 5);

            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, r.Base("terrain:elevate"));
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", r.Admin);
            request.Content = new StringContent(raw, System.Text.Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await r.F.Http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Height(r.F.Created[0], 5, 5), Is.EqualTo(before));
        }

        [Test]
        public async Task TerrainIsSavedToAFileAndLoadedBackAndTheSaveIsAtomicAndNeverReplacesWithoutOverwrite()
        {
            using ContentRig r = new ContentRig();
            Scene scene = r.F.Created[0];
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:fill"), r.Admin, new { value = 18.0, confirm = "fill" })).Status, Is.EqualTo(HttpStatusCode.OK));
            scene.Heightmap[4, 9] = 33.0;

            (HttpStatusCode saved, JsonElement savedBody) = await r.F.Call(HttpMethod.Post, r.Base("terrain:save"), r.Admin, new { file = "terrain.r32" });
            Assert.That((saved, savedBody.GetProperty("file").GetString()), Is.EqualTo((HttpStatusCode.OK, "terrain.r32")));
            Assert.That(r.Files(), Is.EqualTo(new[] { "terrain.r32" }));
            string before = Sha(r.PathOf("terrain.r32"));

            scene.Heightmap[4, 9] = 1.0;
            (HttpStatusCode exists, JsonElement existsBody) = await r.F.Call(HttpMethod.Post, r.Base("terrain:save"), r.Admin, new { file = "terrain.r32" });
            Assert.That((exists, existsBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "file_exists")));
            Assert.That(Sha(r.PathOf("terrain.r32")), Is.EqualTo(before));
            (HttpStatusCode noFormat, _) = await r.F.Call(HttpMethod.Post, r.Base("terrain:save"), r.Admin, new { file = "terrain.xyz" });
            Assert.That(noFormat, Is.EqualTo(HttpStatusCode.BadRequest), "an extension with no format");
            Assert.That(r.Files(), Is.EqualTo(new[] { "terrain.r32" }), "and nothing was created");

            (HttpStatusCode noConfirm, JsonElement noConfirmBody) = await r.F.Call(HttpMethod.Post, r.Base("terrain:load"), r.Admin, new { file = "terrain.r32" });
            Assert.That((noConfirm, noConfirmBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.BadRequest, "confirmation_required")));
            Assert.That(Height(scene, 4, 9), Is.EqualTo(1.0), "nothing was loaded");
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:load"), r.Admin, new { file = "terrain.r32", confirm = "load" })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Height(scene, 4, 9), Is.EqualTo(33.0).Within(0.01));
            (HttpStatusCode outside, _) = await r.F.Call(HttpMethod.Post, r.Base("terrain:load"), r.Admin, new { file = "terrain.r32", confirm = "load", fileWidth = 1, fileHeight = 1, startX = 5000, startY = 5000 });
            Assert.That(outside, Is.EqualTo(HttpStatusCode.BadRequest), "this region is not in that tile");
            Assert.That((await r.F.Call(HttpMethod.Post, r.Base("terrain:save"), r.Admin, new { file = "terrain.r32", overwrite = true })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(r.Files(), Is.EqualTo(new[] { "terrain.r32" }));
        }
    }
}
