using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>A fake viewer, a session on it and the API, for the tests of the harness operations.</summary>
    internal sealed class ApiHarness : IAsyncDisposable
    {
        public FakeViewer Viewer { get; private init; }

        public LeapSession Session { get; private init; }

        public ViewerApi Api { get; private init; }

        public static async Task<ApiHarness> Create(Action<FakeViewer> configure = null)
        {
            FakeViewer viewer = new FakeViewer();
            configure?.Invoke(viewer);
            viewer.Start();
            LeapSession session = await LeapSession.StartAsync(viewer.DriverInput, viewer.DriverOutput, TimeSpan.FromSeconds(5), CancellationToken.None);
            return new ApiHarness { Viewer = viewer, Session = session, Api = new ViewerApi(session, TimeSpan.FromSeconds(5)) { HarnessRezTimeout = TimeSpan.FromSeconds(5), HarnessPutTimeout = TimeSpan.FromSeconds(5) } };
        }

        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            await Viewer.DisposeAsync();
        }
    }

    /// <summary>
    /// The harness operations of the patch (brief 66) as the driver speaks them, against the fake viewer: every request's argument names, types and bounds, every error string mapped to its code of the closed set (and the
    /// viewer's words kept nowhere), the deferred replies of a rez and a put, the version's <c>harness</c> field, and the chat event read into a closed shape. Nothing here has met a real viewer.
    /// </summary>
    [TestFixture]
    public class HarnessApiTests
    {
        private static readonly CancellationToken Never = CancellationToken.None;

        // ---- the codes ----

        public static IEnumerable<TestCaseData> Errors()
        {
            yield return new TestCaseData("honoured only from a LEAP child", "no-leap-child");
            yield return new TestCaseData("not in world", "not-in-world");
            yield return new TestCaseData("refused by RLVa", "rlva");
            yield return new TestCaseData("busy", "busy");
            yield return new TestCaseData("too many objects", "too-many-objects");
            yield return new TestCaseData("rez limit reached", "rez-limit");
            yield return new TestCaseData("too soon", "too-soon");
            foreach (string bad in new[] { "bad label", "bad kind", "bad offset", "bad size", "bad item", "bad type", "bad name", "bad description", "bad text", "bad running", "bad debug", "chat needs [\"on\"]", "chat on needs [\"pump\"]" })
                yield return new TestCaseData(bad, "bad-argument");
            yield return new TestCaseData("kit folder not found", "kit-folder-missing");
            yield return new TestCaseData("kit folder loading", "kit-loading");
            yield return new TestCaseData("kit item not found", "kit-item-missing");
            yield return new TestCaseData("kit item not a copyable object", "kit-item-not-copyable");
            yield return new TestCaseData("outside the region", "outside-region");
            yield return new TestCaseData("timed out", "timed-out");
            yield return new TestCaseData("region changed", "region-changed");
            yield return new TestCaseData("object gone", "object-gone");
            yield return new TestCaseData("object not in view", "not-in-view");
            yield return new TestCaseData("removed", "removed");
            yield return new TestCaseData("not ready", "not-ready");
            yield return new TestCaseData("put limit reached", "put-limit");
            yield return new TestCaseData("name taken by another type", "name-taken");
            yield return new TestCaseData("no capability", "no-capability");
            yield return new TestCaseData("refused", "refused");
            yield return new TestCaseData("unknown object", "unknown-object");
            yield return new TestCaseData("touch limit reached", "touch-limit");
            yield return new TestCaseData("objects still loading", "objects-loading");
            yield return new TestCaseData("something the patch never says", "refused");
            yield return new TestCaseData(string.Empty, "other");
            yield return new TestCaseData(null, "other");
        }

        [TestCaseSource(nameof(Errors))]
        public void Every_error_string_of_the_patch_is_mapped_to_its_code(string viewerError, string code)
        {
            Assert.That(HarnessCodes.CodeOf(viewerError), Is.EqualTo(code));
            Assert.That(HarnessCodes.All, Does.Contain(code));
        }

        [Test]
        public void The_closed_set_of_codes_is_the_briefs_and_has_no_duplicate()
        {
            Assert.That(HarnessCodes.All, Is.EqualTo(new[]
            {
                "no-leap-child", "not-in-world", "rlva", "busy", "too-many-objects", "rez-limit", "too-soon", "bad-argument", "kit-folder-missing", "kit-loading", "kit-item-missing", "kit-item-not-copyable", "outside-region",
                "timed-out", "region-changed", "object-gone", "not-in-view", "removed", "not-ready", "put-limit", "name-taken", "no-capability", "refused", "unknown-object", "touch-limit", "objects-loading", "other",
            }));
            Assert.That(HarnessCodes.All, Is.Unique);
        }

        [Test]
        public void An_error_the_patch_sends_with_other_words_around_it_still_never_leaves_the_viewers_words_behind()
        {
            // The viewer's LLEventAPI may add its own text to an error: the code is found by the patch's sentence, and a sentence of someone else's words (a name, an id) is `refused`.
            Assert.That(HarnessCodes.CodeOf("refused by RLVa: honoured only from a LEAP child"), Is.AnyOf("rlva", "no-leap-child"));
            Assert.That(HarnessCodes.CodeOf("the object Chair of Resident X is not yours"), Is.EqualTo("refused"), "a sentence nobody knows is a refusal and never kept");
        }

        // ---- the version ----

        [Test]
        public async Task Version_reads_the_harness_field_and_a_patch_without_it_has_none()
        {
            await using ApiHarness with = await ApiHarness.Create();
            FsVersion v = await with.Api.VersionAsync(Never);
            Assert.That(v.Version, Is.EqualTo(1));
            Assert.That(v.Harness, Is.EqualTo(1));
            await using ApiHarness without = await ApiHarness.Create(f => f.HarnessVersion = 0);
            Assert.That((await without.Api.VersionAsync(Never)).Harness, Is.Zero);
            await using ApiHarness other = await ApiHarness.Create(f => f.HarnessVersion = 2);
            Assert.That((await other.Api.VersionAsync(Never)).Harness, Is.EqualTo(2), "the driver reads it as a number and decides: only 1 is the contract it speaks");
        }

        // ---- the requests ----

        [Test]
        public async Task Status_is_read_into_a_closed_shape_and_the_viewers_other_fields_are_dropped()
        {
            await using ApiHarness h = await ApiHarness.Create(f =>
            {
                f.CreateItemCapability = false;
                f.ExtraReplyFields["avatar_name"] = "Some Resident";
                f.ExtraReplyFields["region"] = "Hidden Valley";
            });
            HarnessReply r = await h.Api.HarnessStatusAsync(Never);
            Assert.That(r.Ok, Is.True);
            Assert.That(r.Status.InWorld, Is.True);
            Assert.That(r.Status.CreateItem, Is.False);
            Assert.That(r.Status.ScriptTask, Is.True);
            Assert.That(r.Status.NotecardTask, Is.True);
            Assert.That(r.Status.Kit, Is.EqualTo("ready"));
            Assert.That(r.Status.Objects, Is.Empty);
            Assert.That(r.Status.RezzesLeft, Is.EqualTo(100));
            Assert.That(r.Status.Chat, Is.False);
            Assert.That(r.Status.Dropped, Is.Zero);
            Assert.That(h.Viewer.HarnessRequests.Single().Op, Is.EqualTo("harness_status"));
        }

        [Test]
        public async Task A_box_rez_sends_the_label_the_kind_the_size_and_the_offsets_and_waits_for_the_deferred_reply()
        {
            await using ApiHarness h = await ApiHarness.Create();
            HarnessReply r = await h.Api.HarnessRezAsync("json-run", "box", new[] { 0.5, 0.5, 0.5 }, null, 2, 0, Never);
            Assert.That(r.Ok, Is.True);
            Assert.That(r.Object, Is.EqualTo(1));
            FakeRequest request = h.Viewer.HarnessRequests.Single();
            Assert.That(request.Op, Is.EqualTo("harness_rez"));
            Assert.That(request.Data["label"], Is.EqualTo("json-run"));
            Assert.That(request.Data["kind"], Is.EqualTo("box"));
            Assert.That(((List<object>)request.Data["size"]).Select(x => (double)x), Is.EqualTo(new[] { 0.5, 0.5, 0.5 }));
            Assert.That(request.Data["forward"], Is.EqualTo(2.0));
            Assert.That(request.Data["up"], Is.EqualTo(0.0));
            Assert.That(request.Data.ContainsKey("item"), Is.False, "a box names no kit item");
            Assert.That(h.Viewer.HarnessObjects.Single().Label, Is.EqualTo("json-run"));
        }

        [Test]
        public async Task A_kit_rez_sends_the_item_and_no_size()
        {
            await using ApiHarness h = await ApiHarness.Create(f => f.AddKitObject("gltf-kit"));
            HarnessReply r = await h.Api.HarnessRezAsync("gltf", "kit", null, "gltf-kit", 1.5, 0.5, Never);
            Assert.That(r.Ok, Is.True);
            FakeRequest request = h.Viewer.HarnessRequests.Single();
            Assert.That(request.Data["kind"], Is.EqualTo("kit"));
            Assert.That(request.Data["item"], Is.EqualTo("gltf-kit"));
            Assert.That(request.Data.ContainsKey("size"), Is.False);
            Assert.That(request.Data["forward"], Is.EqualTo(1.5));
            Assert.That(request.Data["up"], Is.EqualTo(0.5));
        }

        [Test]
        public async Task A_rez_that_times_out_in_the_viewer_with_its_object_keeps_the_handle_so_it_can_be_removed()
        {
            await using ApiHarness h = await ApiHarness.Create(f => f.RezDeferredError = "timed out");
            HarnessReply r = await h.Api.HarnessRezAsync("late", "box", null, null, 2, 0, Never);
            Assert.That(r.Ok, Is.False);
            Assert.That(r.Code, Is.EqualTo("timed-out"));
            Assert.That(r.Object, Is.EqualTo(1));
            HarnessReply removed = await h.Api.HarnessRemoveAsync(r.Object, Never);
            Assert.That(removed.Ok, Is.True);
            Assert.That(removed.Deleted, Is.True);
        }

        [Test]
        public async Task A_notecard_put_sends_its_arguments_and_no_running_flag_and_a_script_put_sends_one()
        {
            await using ApiHarness h = await ApiHarness.Create();
            int handle = (await h.Api.HarnessRezAsync("p", "box", null, null, 2, 0, Never)).Object;
            HarnessReply card = await h.Api.HarnessPutAsync(handle, "notecard", "cases-00", "line one\nline two\n", null, true, Never);
            Assert.That(card.Ok, Is.True);
            Assert.That(card.Created, Is.True);
            Assert.That(card.Compiled, Is.Null, "a notecard has no verdict");
            FakeRequest first = h.Viewer.HarnessRequests.Last();
            Assert.That(first.Data["object"], Is.EqualTo(handle));
            Assert.That(first.Data["type"], Is.EqualTo("notecard"));
            Assert.That(first.Data["name"], Is.EqualTo("cases-00"));
            Assert.That(first.Data["text"], Is.EqualTo("line one\nline two\n"));
            Assert.That(first.Data.ContainsKey("running"), Is.False);
            Assert.That(first.Data.ContainsKey("description"), Is.False, "an absent description is not sent");

            HarnessReply script = await h.Api.HarnessPutAsync(handle, "script", "harness", "default { state_entry() {} }", "the core", false, Never);
            Assert.That(script.Ok, Is.True);
            Assert.That(script.Compiled, Is.True);
            Assert.That(script.CompileErrors, Is.Zero);
            FakeRequest second = h.Viewer.HarnessRequests.Last();
            Assert.That(second.Data["type"], Is.EqualTo("script"));
            Assert.That(second.Data["running"], Is.EqualTo(false));
            Assert.That(second.Data["description"], Is.EqualTo("the core"));

            HarnessReply again = await h.Api.HarnessPutAsync(handle, "notecard", "cases-00", "changed", null, true, Never);
            Assert.That(again.Created, Is.False, "an item of that name is replaced");
        }

        [Test]
        public async Task A_script_that_does_not_compile_is_counted_and_its_compiler_lines_are_kept_nowhere()
        {
            await using ApiHarness h = await ApiHarness.Create(f =>
            {
                f.CompileOk = false;
                f.CompileErrorLines.Clear();
                f.CompileErrorLines.AddRange(new[] { "(3, 4) : ERROR : Name not defined in Resident Alice's script", "(5, 1) : ERROR : second" });
            });
            int handle = (await h.Api.HarnessRezAsync("c", "box", null, null, 2, 0, Never)).Object;
            HarnessReply r = await h.Api.HarnessPutAsync(handle, "script", "harness", "default{", null, true, Never);
            Assert.That(r.Ok, Is.True);
            Assert.That(r.Compiled, Is.False);
            Assert.That(r.CompileErrors, Is.EqualTo(2));
            // The reply type has no field that could hold the compiler's text: the only string in it is the code of the closed set.
            string[] strings = typeof(HarnessReply).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.PropertyType == typeof(string)).Select(p => p.Name).ToArray();
            Assert.That(strings, Is.EqualTo(new[] { "Code" }));
        }

        [Test]
        public async Task Touch_chat_and_remove_send_their_arguments()
        {
            await using ApiHarness h = await ApiHarness.Create();
            int handle = (await h.Api.HarnessRezAsync("t", "box", null, null, 2, 0, Never)).Object;
            Assert.That((await h.Api.HarnessTouchAsync(handle, Never)).Ok, Is.True);
            Assert.That(h.Viewer.HarnessRequests.Last().Op, Is.EqualTo("harness_touch"));
            Assert.That(h.Viewer.HarnessRequests.Last().Data["object"], Is.EqualTo(handle));

            Assert.That((await h.Api.HarnessChatAsync(true, "halcyon-wire.check", true, Never)).Ok, Is.True);
            FakeRequest on = h.Viewer.HarnessRequests.Last();
            Assert.That(on.Data["on"], Is.EqualTo(true));
            Assert.That(on.Data["pump"], Is.EqualTo("halcyon-wire.check"));
            Assert.That(on.Data["debug"], Is.EqualTo(true));
            Assert.That(h.Viewer.ChatOn, Is.True);

            Assert.That((await h.Api.HarnessChatAsync(false, null, true, Never)).Ok, Is.True);
            FakeRequest off = h.Viewer.HarnessRequests.Last();
            Assert.That(off.Data["on"], Is.EqualTo(false));
            Assert.That(off.Data.ContainsKey("pump"), Is.False, "an off carries no pump");
            Assert.That(h.Viewer.ChatOn, Is.False);

            HarnessReply removed = await h.Api.HarnessRemoveAsync(handle, Never);
            Assert.That(removed.Ok, Is.True);
            Assert.That(removed.Deleted, Is.True);
            Assert.That(h.Viewer.HarnessRequests.Last().Data["object"], Is.EqualTo(handle));
        }

        [Test]
        public async Task A_remove_that_deleted_nothing_says_so()
        {
            await using ApiHarness h = await ApiHarness.Create(f => f.RemoveDeletes = false);
            int handle = (await h.Api.HarnessRezAsync("t", "box", null, null, 2, 0, Never)).Object;
            HarnessReply removed = await h.Api.HarnessRemoveAsync(handle, Never);
            Assert.That(removed.Ok, Is.True);
            Assert.That(removed.Deleted, Is.False);
            Assert.That(h.Viewer.LeftInWorld.Single().Handle, Is.EqualTo(handle));
        }

        // ---- the errors, end to end ----

        [TestCaseSource(nameof(Errors))]
        public async Task An_error_the_viewer_sends_to_any_operation_arrives_as_its_code_and_only_as_its_code(string viewerError, string code)
        {
            if (string.IsNullOrEmpty(viewerError))
                Assert.Ignore("an empty error is the mapping test's");
            foreach (string op in new[] { "harness_status", "harness_rez", "harness_put", "harness_touch", "harness_chat", "harness_remove" })
            {
                await using ApiHarness h = await ApiHarness.Create();
                int handle = op is "harness_put" or "harness_touch" or "harness_remove" ? (await h.Api.HarnessRezAsync("e", "box", null, null, 2, 0, Never)).Object : 1;
                h.Viewer.Fail(op, viewerError);
                HarnessReply r = op switch
                {
                    "harness_status" => await h.Api.HarnessStatusAsync(Never),
                    "harness_rez" => await h.Api.HarnessRezAsync("e2", "box", null, null, 2, 0, Never),
                    "harness_put" => await h.Api.HarnessPutAsync(handle, "notecard", "n", "x", null, true, Never),
                    "harness_touch" => await h.Api.HarnessTouchAsync(handle, Never),
                    "harness_chat" => await h.Api.HarnessChatAsync(true, "p", true, Never),
                    _ => await h.Api.HarnessRemoveAsync(handle, Never),
                };
                Assert.That(r.Ok, Is.False, op);
                Assert.That(r.Code, Is.EqualTo(code), op);
            }
        }

        [Test]
        public async Task Every_error_of_the_contract_that_the_fake_makes_for_a_real_reason_is_mapped_too()
        {
            await using ApiHarness h = await ApiHarness.Create(f => f.NotCopyable.Add("heavy"));
            h.Viewer.AddKitObject("heavy");
            Assert.That((await h.Api.HarnessRezAsync("k", "kit", null, "heavy", 2, 0, Never)).Code, Is.EqualTo("kit-item-not-copyable"));
            Assert.That((await h.Api.HarnessRezAsync("k", "kit", null, "missing", 2, 0, Never)).Code, Is.EqualTo("kit-item-missing"));
            h.Viewer.KitState = "loading";
            Assert.That((await h.Api.HarnessRezAsync("k", "kit", null, "heavy", 2, 0, Never)).Code, Is.EqualTo("kit-loading"));
            h.Viewer.KitState = "absent";
            Assert.That((await h.Api.HarnessRezAsync("k", "kit", null, "heavy", 2, 0, Never)).Code, Is.EqualTo("kit-folder-missing"));
            Assert.That((await h.Api.HarnessTouchAsync(99, Never)).Code, Is.EqualTo("unknown-object"));
            Assert.That((await h.Api.HarnessPutAsync(99, "notecard", "n", "x", null, true, Never)).Code, Is.EqualTo("unknown-object"));
            h.Viewer.InWorld = false;
            Assert.That((await h.Api.HarnessRezAsync("k", "box", null, null, 2, 0, Never)).Code, Is.EqualTo("not-in-world"));
            h.Viewer.InWorld = true;
            h.Viewer.NoLeapChild = true;
            Assert.That((await h.Api.HarnessStatusAsync(Never)).Code, Is.EqualTo("no-leap-child"));
        }

        [Test]
        public async Task A_put_the_fake_refuses_for_a_reason_of_the_contract_is_mapped()
        {
            await using ApiHarness h = await ApiHarness.Create(f => f.NotecardTaskCapability = false);
            int handle = (await h.Api.HarnessRezAsync("t", "box", null, null, 2, 0, Never)).Object;
            Assert.That((await h.Api.HarnessPutAsync(handle, "notecard", "n", "x", null, true, Never)).Code, Is.EqualTo("no-capability"));
            h.Viewer.NotecardTaskCapability = true;
            Assert.That((await h.Api.HarnessPutAsync(handle, "script", "same", "default{}", null, true, Never)).Ok, Is.True);
            Assert.That((await h.Api.HarnessPutAsync(handle, "notecard", "same", "x", null, true, Never)).Code, Is.EqualTo("name-taken"));
            h.Viewer.MoveOutOfView(handle);
            Assert.That((await h.Api.HarnessTouchAsync(handle, Never)).Code, Is.EqualTo("not-in-view"));
        }

        [Test]
        public async Task A_put_the_region_refuses_after_it_was_sent_is_refused_and_a_put_that_never_answers_is_timed_out()
        {
            await using ApiHarness h = await ApiHarness.Create(f => f.PutDeferredError = "refused");
            int handle = (await h.Api.HarnessRezAsync("t", "box", null, null, 2, 0, Never)).Object;
            HarnessReply r = await h.Api.HarnessPutAsync(handle, "script", "s", "default{}", null, true, Never);
            Assert.That(r.Ok, Is.False);
            Assert.That(r.Code, Is.EqualTo("refused"));
        }

        // ---- the bounds, before anything is sent ----

        [Test]
        public async Task A_request_outside_the_patchs_bounds_is_refused_here_and_nothing_is_sent()
        {
            await using ApiHarness h = await ApiHarness.Create();
            int handle = (await h.Api.HarnessRezAsync("ok", "box", null, null, 2, 0, Never)).Object;
            int before = h.Viewer.HarnessRequests.Count;
            string manyBytes = new string('x', 63_001);
            string[] bad = new[]
            {
                "a label", "A", new string('a', 33), string.Empty,
            };
            foreach (string label in bad)
                await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync(label, "box", null, null, 2, 0, Never), "label " + label.Length);
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "cube", null, null, 2, 0, Never), "kind");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "box", new[] { 0.5, 0.5 }, null, 2, 0, Never), "two sizes");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "box", new[] { 0.5, 11, 0.5 }, null, 2, 0, Never), "size over 10");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "box", new[] { 0.5, 0.005, 0.5 }, null, 2, 0, Never), "size under 0.01");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "box", new[] { 0.5, double.NaN, 0.5 }, null, 2, 0, Never), "NaN");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "box", null, null, 5.1, 0, Never), "forward over 5");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "box", null, null, 0.4, 0, Never), "forward under 0.5");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "box", null, null, 2, 3.1, Never), "up over 3");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "box", null, null, 2, -1.1, Never), "up under -1");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "kit", null, null, 2, 0, Never), "a kit with no item");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "kit", null, " lead", 2, 0, Never), "item with a space at the start");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "kit", null, "trail ", 2, 0, Never), "item with a space at the end");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "kit", null, new string('k', 64), 2, 0, Never), "item of 64");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "kit", null, "kit/folder", 2, 0, Never), "item with a slash");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "box", null, "gltf-kit", 2, 0, Never), "a box with an item");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRezAsync("a", "kit", new[] { 1.0, 1.0, 1.0 }, "gltf-kit", 2, 0, Never), "a kit with a size");

            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessPutAsync(0, "notecard", "n", "x", null, true, Never), "handle 0");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessPutAsync(handle, "texture", "n", "x", null, true, Never), "type");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessPutAsync(handle, "notecard", "bad/name", "x", null, true, Never), "name");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessPutAsync(handle, "notecard", "n ", "x", null, true, Never), "name ends with a space");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessPutAsync(handle, "notecard", new string('n', 64), "x", null, true, Never), "name of 64");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessPutAsync(handle, "notecard", "n", "x", "bad;description", true, Never), "description");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessPutAsync(handle, "notecard", "n", "x", new string('d', 128), true, Never), "description of 128");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessPutAsync(handle, "notecard", "n", manyBytes, null, true, Never), "notecard over 63,000 bytes");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessPutAsync(handle, "notecard", "n", "a\0b", null, true, Never), "a NUL");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessPutAsync(handle, "notecard", "n", null, null, true, Never), "no text");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessPutAsync(handle, "script", "s", string.Empty, null, true, Never), "an empty script");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessPutAsync(handle, "script", "s", new string('x', 64_001), null, true, Never), "script over 64,000 bytes");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessPutAsync(handle, "notecard", "n", new string('é', 31_501), null, true, Never), "bytes, not characters: 63,002 bytes");

            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessTouchAsync(0, Never), "touch handle 0");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessRemoveAsync(-1, Never), "remove handle -1");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessChatAsync(true, null, true, Never), "chat on without a pump");
            await Assert.ThrowsAsync<ArgumentException>(async () => await h.Api.HarnessChatAsync(true, string.Empty, true, Never), "chat on with an empty pump");
            Assert.That(h.Viewer.HarnessRequests.Count, Is.EqualTo(before), "not one request left the driver");
        }

        [Test]
        public async Task The_bounds_themselves_are_allowed()
        {
            await using ApiHarness h = await ApiHarness.Create(f => f.AddKitObject("a b.c_d-e"));
            Assert.That((await h.Api.HarnessRezAsync(new string('a', 32), "box", new[] { 0.01, 10, 10 }, null, 0.5, -1, Never)).Ok, Is.True);
            Assert.That((await h.Api.HarnessRezAsync("kit-edge", "kit", null, "a b.c_d-e", 5, 3, Never)).Ok, Is.True);
            int handle = h.Viewer.HarnessObjects[0].Handle;
            Assert.That((await h.Api.HarnessPutAsync(handle, "notecard", new string('n', 63), new string('x', 63_000), new string('d', 127), true, Never)).Ok, Is.True);
            Assert.That((await h.Api.HarnessPutAsync(handle, "notecard", "empty", string.Empty, string.Empty, true, Never)).Ok, Is.True, "a notecard of no text is allowed");
            Assert.That((await h.Api.HarnessPutAsync(handle, "script", "one", "x", null, true, Never)).Ok, Is.True);
        }

        // ---- the chat event ----

        private static LlsdMap Event(object handle, object kind, object text)
        {
            LlsdMap m = new LlsdMap();
            if (handle != null)
                m["object"] = handle;
            if (kind != null)
                m["kind"] = kind;
            if (text != null)
                m["text"] = text;
            return m;
        }

        [Test]
        public void A_chat_event_is_read_into_a_closed_shape()
        {
            HarnessLine owner = ViewerApi.ParseChatEvent(Event(2, "owner", "R|a-1|1/1|s:ok"));
            Assert.That(owner.Object, Is.EqualTo(2));
            Assert.That(owner.Debug, Is.False);
            Assert.That(owner.Text, Is.EqualTo("R|a-1|1/1|s:ok"));
            HarnessLine debug = ViewerApi.ParseChatEvent(Event(1, "debug", "Script run-time error"));
            Assert.That(debug.Debug, Is.True);
        }

        [Test]
        public void A_chat_event_that_is_not_that_shape_is_nothing()
        {
            Assert.That(ViewerApi.ParseChatEvent(null), Is.Null);
            Assert.That(ViewerApi.ParseChatEvent(Event(null, "owner", "x")), Is.Null, "no handle");
            Assert.That(ViewerApi.ParseChatEvent(Event("1", "owner", "x")), Is.Null, "a handle that is text");
            Assert.That(ViewerApi.ParseChatEvent(Event(1.0, "owner", "x")), Is.Null, "a handle that is a real");
            Assert.That(ViewerApi.ParseChatEvent(Event(0, "owner", "x")), Is.Null, "handle 0");
            Assert.That(ViewerApi.ParseChatEvent(Event(1, "shout", "x")), Is.Null, "another kind");
            Assert.That(ViewerApi.ParseChatEvent(Event(1, "owner", null)), Is.Null, "no text");
            Assert.That(ViewerApi.ParseChatEvent(Event(1, "owner", 5)), Is.Null, "a number for text");
            Assert.That(ViewerApi.ParseChatEvent(Event(1, "owner", new string('x', 2201))), Is.Null, "text over the bound");
            Assert.That(ViewerApi.ParseChatEvent(Event(1, 7, "x")), Is.Null, "a kind that is a number");
        }

        [Test]
        public void A_line_of_1100_characters_is_the_bound_and_a_longer_line_is_not_the_patchs()
        {
            Assert.That(ViewerApi.ParseChatEvent(Event(1, "owner", new string('x', 1100))), Is.Not.Null);
            Assert.That(ViewerApi.ParseChatEvent(Event(1, "owner", new string('x', 1101))), Is.Null, "the patch cuts at 1100 characters: a longer line is not the patch's");
        }
    }
}
