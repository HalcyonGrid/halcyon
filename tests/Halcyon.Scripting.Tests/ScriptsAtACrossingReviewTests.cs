using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.CoreModules.Scripting.HttpRequest;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What the review of the forwarding of a script's events at a crossing (handoff brief 123 A6) found: replies of a module the regions of a process share, an object that comes back to the region it left, the order in which
    /// the events of a script arrive, and a reply that is for every script of a prim.
    /// </summary>
    [TestFixture]
    public class ScriptsAtACrossingReviewTests
    {
        private const string Messages = "default { state_entry() { llRegionSay(7, \"started\"); } link_message(integer s, integer n, string m, key id) { llRegionSay(7, \"lm:\" + m); } touch_end(integer n) { llRegionSay(7, \"alive\"); } }";
        private const string HttpSource = "default { state_entry() { llHTTPRequest(\"http://example.invalid/\", [], \"\"); llRegionSay(7, \"started\"); } http_response(key r, integer s, list m, string b) { llRegionSay(7, \"reply:\" + b); } }";

        private readonly List<IDisposable> _disposables = new List<IDisposable>();

        [TearDown]
        public void TearDown()
        {
            foreach (IDisposable disposable in _disposables)
                disposable.Dispose();
            _disposables.Clear();
        }

        private CrossingRegion Region(uint locX, string name, CrossingRegion.Http shared = null)
        {
            CrossingRegion region = new CrossingRegion(locX, name, shared);
            _disposables.Add(region);
            return region;
        }

        private static bool Running(CrossingRegion region, UUID item)
        {
            IDictionary<UUID, bool> running = region.Engine.GetScriptsRunning(new[] { item });
            return running != null && running.TryGetValue(item, out bool on) && on;
        }

        /// <summary>The region left's side of an object's crossing: the scripts stop when the transit begins, and the state is taken.</summary>
        private static Dictionary<UUID, byte[]> Leave(CrossingRegion region, params UUID[] items)
        {
            Assert.That(region.Group.StartTransit(), Is.True);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => items.All(i => !Running(region, i)), 10000), Is.True, "the scripts stop when the transit begins");
            return region.Part.Inventory.GetBinaryScriptStates(StopScriptReason.None);
        }

        private static void Unload(CrossingRegion region, UUID item)
        {
            using System.Threading.ManualResetEventSlim unloaded = new System.Threading.ManualResetEventSlim(false);
            region.Scene.EventManager.TriggerRemoveScript(region.Part.LocalId, item, region.Part, (part, it, allowedDrop, fireEvents, replaceArgs) => unloaded.Set(), null, false, false);
            Assert.That(unloaded.Wait(10000), Is.True, "the script is unloaded");
        }

        private static int Forwarded(CrossingRegion region)
        {
            lock (region.ForwardedMessages)
                return region.ForwardedMessages.Sum(m => m.Message.Events.Count);
        }

        private static void AddScript(CrossingRegion region, UUID item, UUID asset, string source)
        {
            region.Scene.CommsManager.AssetCache.AddAsset(
                new AssetBase(asset, "script", (sbyte)AssetType.LSLText, UUID.Zero.ToString()) { Data = System.Text.Encoding.UTF8.GetBytes(source) }, AssetRequestInfo.InternalRequest());
            region.Part.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, AssetID = asset, Name = "script " + item, OwnerID = region.Owner, CreatorID = region.Owner, ParentID = region.Part.UUID, ParentPartID = region.Part.UUID,
                Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, BasePermissions = 0x7fffffff, CurrentPermissions = 0x7fffffff,
            }, false, false);
        }

        /// <summary>
        /// One crossing of the object as a region does it: the script stops and its state is taken, <paramref name="afterTheSnapshot"/> is what reaches it then, the region entered takes the object (a window for the script) and
        /// loads the script from the state, and the region left unloads it, which starts its forwarding. The object has the same script in each region it comes to (the harness makes a new object for each).
        /// </summary>
        private static void Hop(CrossingRegion from, CrossingRegion to, UUID item, UUID asset, long crossingId, Action afterTheSnapshot = null)
        {
            byte[] state = Leave(from, item)[item];
            afterTheSnapshot?.Invoke();
            if (to.Group != null)
                to.Scene.SceneGraph.RemoveGroupFromSceneGraph(to.Group.LocalId, false, true);   // the copy that was left here when the object went on
            to.RezObject(item, asset, Messages);
            to.Part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [item] = state });
            from.CrossedTo(to, true, crossingId);
            to.StartScripts(ScriptStartFlags.FromCrossing);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(to, item), 20000), Is.True, "the script runs in the region entered");
            Unload(from, item);
        }

        private static void LinkMessage(CrossingRegion region, UUID item, string text)
        {
            Assert.That(region.Engine.PostScriptEvent(item, "link_message", new object[] { 0, 1, text, UUID.Zero.ToString() }), Is.True);
        }

        private static List<string> LinkMessagesSaid(CrossingRegion region)
        {
            return region.Said.Where(t => t.StartsWith("lm:")).ToList();
        }

        // ---- 1: the HTTP module is shared by the regions of a process ----------------------------------------------------------------------------------------------------------

        [Test]
        public void AnHttpReplyForASecondRegionOfTheProcessReachesItsScript()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            CrossingRegion.Http shared = new CrossingRegion.Http();   // HttpRequestModule is shared: one queue of completed requests for every region of the process
            CrossingRegion first = Region(1000, "First", shared);
            CrossingRegion second = Region(1001, "Second", shared);
            second.RezObject(item, asset, HttpSource);
            second.StartScripts(ScriptStartFlags.None);
            Assert.That(second.WaitFor("started"), Is.True);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => { lock (shared.Started) return shared.Started.Count == 1; }, 10000), Is.True);
            (UUID reqId, uint localId, UUID _) = shared.Started.Single();

            Assert.That(shared.StartedIn.Single(), Is.EqualTo(second.Scene.RegionInfo.RegionID), "the engine of the script tells the module the region the request is made in");

            shared.Completed.Enqueue(new HttpRequestObject { ReqID = reqId, LocalID = localId, ItemID = item, RegionID = shared.StartedIn.Single(), Status = 200, ResponseBody = "pong" });
            new Halcyon.Scripting.Shared.Api.AsyncCommandManager(first.Engine).HttpRequestPlugin.CheckHttpRequests();   // what the first engine's poller does

            Assert.That(second.WaitFor("reply:pong", 5000), Is.True, "the reply goes to the region the request was made in, not to the engine that polls");
        }

        [Test]
        public void AnHttpReplyThatNamesNoRegionIsOfferedToEachEngineUntilOneTakesIt()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            CrossingRegion.Http shared = new CrossingRegion.Http();
            CrossingRegion first = Region(1000, "First", shared);
            CrossingRegion second = Region(1001, "Second", shared);
            second.RezObject(item, asset, HttpSource);
            second.StartScripts(ScriptStartFlags.None);
            Assert.That(second.WaitFor("started"), Is.True);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => { lock (shared.Started) return shared.Started.Count == 1; }, 10000), Is.True);
            (UUID reqId, uint localId, UUID _) = shared.Started.Single();

            shared.Completed.Enqueue(new HttpRequestObject { ReqID = reqId, LocalID = localId, ItemID = item, Status = 200, ResponseBody = "pong" });
            new Halcyon.Scripting.Shared.Api.AsyncCommandManager(first.Engine).HttpRequestPlugin.CheckHttpRequests();

            Assert.That(second.WaitFor("reply:pong", 5000), Is.True);
        }

        // ---- 2: an object that comes back to the region it left ---------------------------------------------------------------------------------------------------------

        [Test]
        public void AnObjectThatCrossesBackWithinTheMinuteIsNotSentWhatItsOwnRegionHolds()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            CrossingRegion a = Region(1000, "A");
            CrossingRegion b = Region(1001, "B");
            a.RezObject(item, asset, Messages);
            a.StartScripts(ScriptStartFlags.None);
            Assert.That(a.WaitFor("started"), Is.True);

            // A -> B
            byte[] toB = Leave(a, item)[item];
            b.RezObject(item, asset, Messages);
            b.Part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [item] = toB });
            a.CrossedTo(b, true);
            b.StartScripts(ScriptStartFlags.FromCrossing);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(b, item), 20000), Is.True);
            Unload(a, item);
            Assert.That(a.Scene.ScriptEventForwarder.IsForwarding(item), Is.True, "the setup: A forwards for the script");

            // B -> A, within the minute, and A has not loaded the script yet
            byte[] toA = Leave(b, item)[item];
            Assert.That(b.Engine.PostScriptEvent(item, "link_message", new object[] { 0, 1, "x", UUID.Zero.ToString() }), Is.True);   // after B's snapshot
            a.Part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [item] = toA });
            b.CrossedTo(a, true);
            Unload(b, item);

            Assert.That(System.Threading.SpinWait.SpinUntil(() => Forwarded(b) == 1, 10000), Is.True, "B sends A what reached the script after its snapshot");
            Assert.That(System.Threading.SpinWait.SpinUntil(() => a.Engine.Scheduler.PendingEventCount == 0, 10000), Is.True, "A has taken it up");
            System.Threading.Thread.Sleep(300);   // the scheduler clears what is pending before it has dealt with it
            Assert.That(a.Scene.ScriptEventForwarder.WhenIdle(item).Wait(10000), Is.True);
            Assert.That(Forwarded(a), Is.EqualTo(0), "A is where the script is going: it sends nothing back to B (the event would be bounced between the regions until the caps were spent)");
            Assert.That(a.Scene.ScriptEventForwarder.IsForwarding(item), Is.False);
            Assert.That(b.Scene.ScriptForwardWindows.IsOpen(item), Is.True, "B's window for the script stays open while B forwards for it (what A sent on in the minute is relayed)");
            LinkMessage(b, item, "y");   // reaches the script's copy in B once more
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Forwarded(b) == 2, 10000), Is.True, "B sends it to A: once");
            System.Threading.Thread.Sleep(300);
            Assert.That(Forwarded(a), Is.EqualTo(0), "and A, which holds the script's window and no forwarding entry, keeps it and does not send it back");
            Assert.That(Forwarded(b), Is.EqualTo(2), "B sent nothing more: what A holds is not bounced");

            a.StartScripts(ScriptStartFlags.FromCrossing);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(a, item), 20000), Is.True);
            Assert.That(a.Engine.PostScriptEvent(item, "touch_end", new object[] { 1 }), Is.True);
            Assert.That(a.WaitFor("alive"), Is.True);
            Assert.That(a.Said, Does.Contain("lm:x"), "the event is kept for the script until it loads");
            Assert.That(a.Said, Does.Contain("lm:y"));
            Assert.That(LinkMessagesSaid(a), Is.EqualTo(new[] { "lm:x", "lm:y" }), "each once, in the order it reached the script");
        }

        [Test]
        public void AScriptThatLeavesAgainWithinTheMinuteGetsWhatTheFirstRegionSendsOnThroughTheSecond()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            CrossingRegion a = Region(1000, "A");
            CrossingRegion b = Region(1001, "B");
            CrossingRegion c = Region(1002, "C");
            a.RezObject(item, asset, Messages);
            a.StartScripts(ScriptStartFlags.None);
            Assert.That(a.WaitFor("started"), Is.True);

            Hop(a, b, item, asset, 1);
            Hop(b, c, item, asset, 2, () => LinkMessage(b, item, "b1"));   // after B's snapshot
            Assert.That(b.Scene.ScriptForwardWindows.IsOpen(item), Is.True, "B's window for the script stays open while B forwards for it");

            // what reaches the script in A after the second crossing: A forwards it to B, and B relays it to C
            LinkMessage(a, item, "e1");
            LinkMessage(a, item, "e2");

            Assert.That(System.Threading.SpinWait.SpinUntil(() => LinkMessagesSaid(c).Count >= 3, 20000), Is.True, string.Join("|", c.Said) + "\n" + a.LogText());
            Assert.That(LinkMessagesSaid(c), Is.EqualTo(new[] { "lm:b1", "lm:e1", "lm:e2" }), "in the order it reached the script, each once");
        }

        [Test]
        public void AReplyThatReachesTheFirstRegionAfterTheSecondCrossingArrivesAtTheScriptInTheThird()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            CrossingRegion.Http shared = new CrossingRegion.Http();
            CrossingRegion a = Region(1000, "A", shared);
            CrossingRegion b = Region(1001, "B", shared);
            CrossingRegion c = Region(1002, "C", shared);
            const string source = "default { state_entry() { llHTTPRequest(\"http://example.invalid/\", [], \"\"); llRegionSay(7, \"started\"); } http_response(key r, integer s, list m, string b) { llRegionSay(7, \"reply:\" + b); } touch_end(integer n) { llRegionSay(7, \"alive\"); } }";
            a.RezObject(item, asset, source);
            a.StartScripts(ScriptStartFlags.None);
            Assert.That(a.WaitFor("started"), Is.True);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => { lock (shared.Started) return shared.Started.Count == 1; }, 10000), Is.True);
            (UUID reqId, uint localId, UUID _) = shared.Started.Single();

            byte[] toB = Leave(a, item)[item];
            b.RezObject(item, asset, source);
            b.Part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [item] = toB });
            a.CrossedTo(b, true, 1);
            b.StartScripts(ScriptStartFlags.FromCrossing);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(b, item), 20000), Is.True);
            Unload(a, item);
            byte[] toC = Leave(b, item)[item];
            c.RezObject(item, asset, source);
            c.Part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [item] = toC });
            b.CrossedTo(c, true, 2);
            c.StartScripts(ScriptStartFlags.FromCrossing);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(c, item), 20000), Is.True);
            Unload(b, item);

            // the reply comes to the request's region, A, after the script has crossed twice
            shared.Completed.Enqueue(new HttpRequestObject { ReqID = reqId, LocalID = localId, ItemID = item, RegionID = a.Scene.RegionInfo.RegionID, Status = 200, ResponseBody = "late" });
            new Halcyon.Scripting.Shared.Api.AsyncCommandManager(a.Engine).HttpRequestPlugin.CheckHttpRequests();

            Assert.That(c.WaitFor("reply:late", 20000), Is.True, "A forwarded it to B, which relayed it to C\n" + a.LogText());
        }

        [Test]
        public void AScriptThatComesBackToARegionHoldingItsWindowAndAForwardingEntryIsDeliveredEachEventOnce()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            CrossingRegion a = Region(1000, "A");
            CrossingRegion b = Region(1001, "B");
            CrossingRegion c = Region(1002, "C");
            a.RezObject(item, asset, Messages);
            a.StartScripts(ScriptStartFlags.None);
            Assert.That(a.WaitFor("started"), Is.True);

            Hop(a, b, item, asset, 1);
            Hop(b, c, item, asset, 2);
            Assert.That(b.Scene.ScriptForwardWindows.IsOpen(item), Is.True, "the setup: B holds the window of A's crossing and a forwarding entry to C");
            Assert.That(b.Scene.ScriptEventForwarder.IsForwarding(item), Is.True);

            Hop(c, b, item, asset, 3, () => LinkMessage(c, item, "c1"));   // back into B, which holds both
            Assert.That(b.Scene.ScriptEventForwarder.IsForwarding(item), Is.False, "the script is in B again: nothing of it is sent on to C");

            LinkMessage(a, item, "e1");   // A still forwards to B, for its crossing

            Assert.That(System.Threading.SpinWait.SpinUntil(() => LinkMessagesSaid(b).Count >= 2, 20000), Is.True, string.Join("|", b.Said));
            System.Threading.Thread.Sleep(500);
            Assert.That(LinkMessagesSaid(b), Is.EqualTo(new[] { "lm:c1", "lm:e1" }).Or.EqualTo(new[] { "lm:e1", "lm:c1" }), "each once");
            Assert.That(Forwarded(b), Is.EqualTo(0), "B sends nothing to C: the script is here");
            Assert.That(c.Said.Count(t => t == "lm:e1"), Is.EqualTo(0), "and C is sent nothing of it");
        }

        // ---- 3: order -------------------------------------------------------------------------------------------------------------------------------------------------

        /// <summary>An appender that holds the thread that logs a message beginning so, until it is released: the master thread of an engine that compiles a script is held there, with the events that reach it waiting.</summary>
        private sealed class HoldAtMessage : log4net.Appender.IAppender
        {
            private readonly string _prefix;
            public readonly System.Threading.ManualResetEventSlim Reached = new System.Threading.ManualResetEventSlim(false);
            public readonly System.Threading.ManualResetEventSlim Release = new System.Threading.ManualResetEventSlim(false);

            public HoldAtMessage(string prefix) { _prefix = prefix; }
            public string Name { get; set; } = "hold-at-message";
            public void Close() { }
            public void DoAppend(log4net.Core.LoggingEvent loggingEvent)
            {
                if (loggingEvent.RenderedMessage != null && loggingEvent.RenderedMessage.StartsWith(_prefix, StringComparison.Ordinal))
                {
                    Reached.Set();
                    Release.Wait(30000);
                }
            }
        }

        [Test]
        public void AForwardedEventThatArrivesWhileTheScriptCompilesRunsAfterTheDeferredOnes()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            CrossingRegion entered = Region(1001, "Entered");
            CrossingRegion left = Region(1000, "Left");
            left.RezObject(item, asset, Messages);
            left.StartScripts(ScriptStartFlags.None);
            Assert.That(left.WaitFor("started"), Is.True);

            byte[] state = Leave(left, item)[item];
            Assert.That(left.Engine.PostScriptEvent(item, "link_message", new object[] { 0, 1, "a", UUID.Zero.ToString() }), Is.True);
            Assert.That(left.Engine.PostScriptEvent(item, "link_message", new object[] { 0, 1, "b", UUID.Zero.ToString() }), Is.True);
            entered.RezObject(item, asset, Messages);
            entered.Part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [item] = state });
            left.CrossedTo(entered, true);
            Unload(left, item);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Forwarded(left) == 2 && entered.Engine.Scheduler.PendingEventCount == 0, 10000), Is.True, "a and b are sent, and are deferred in the region entered (the script is not loaded)");

            // the region entered compiles on its master thread: the thread is held there, and events reach the script meanwhile
            CrossingRegion.ForgetCompiledProgram(asset);
            HoldAtMessage hold = new HoldAtMessage("[Phlox]: Compiled script " + asset);
            log4net.Repository.Hierarchy.Hierarchy repository = (log4net.Repository.Hierarchy.Hierarchy)log4net.LogManager.GetRepository(typeof(ScriptLoader).Assembly);
            repository.Root.AddAppender(hold);
            try
            {
                entered.StartScripts(ScriptStartFlags.FromCrossing);
                Assert.That(hold.Reached.Wait(30000), Is.True, "the setup: the region entered compiles the script");
                for (int i = 0; i < 5; i++)
                {
                    PostedEvent evt = new PostedEvent { EventType = SupportedEventList.Events.LINK_MESSAGE, Args = new object[] { 0, 1, "c" + i, UUID.Zero.ToString() } };
                    Assert.That(entered.Engine.PostForwardedScriptEvent(item, SerializedPostedEvent.ToBytes(evt)), Is.True);
                }
                Assert.That(entered.Engine.Scheduler.PendingEventCount, Is.EqualTo(5), "the setup: they wait while the master thread compiles");
            }
            finally
            {
                hold.Release.Set();
                repository.Root.RemoveAppender(hold);
            }

            Assert.That(System.Threading.SpinWait.SpinUntil(() => entered.Said.Count(t => t.StartsWith("lm:")) >= 7, 20000), Is.True, string.Join("|", entered.Said));
            Assert.That(entered.Said.Where(t => t.StartsWith("lm:")).ToList(), Is.EqualTo(new[] { "lm:a", "lm:b", "lm:c0", "lm:c1", "lm:c2", "lm:c3", "lm:c4" }),
                "what was deferred is raised before what reached the script while it compiled");
        }

        // ---- 4: a reply is for every script of the prim ---------------------------------------------------------------------------------------------------------------

        private const string ReplyA = "default { state_entry() { llRegionSay(7, \"up\"); } http_response(key r, integer s, list m, string b) { llRegionSay(7, \"A:\" + b); } touch_end(integer n) { llRegionSay(7, \"alive\"); } }";
        private const string ReplyB = "default { state_entry() { llRegionSay(7, \"up\"); } http_response(key r, integer s, list m, string b) { llRegionSay(7, \"B:\" + b); } }";

        private void AReplyAfterThePrimLeftTheScene(bool unloadFirst)
        {
            UUID itemA = UUID.Random(), itemB = UUID.Random(), assetA = UUID.Random(), assetB = UUID.Random();
            CrossingRegion entered = Region(1001, "Entered");
            CrossingRegion left = Region(1000, "Left");
            left.RezObject(itemA, assetA, ReplyA);
            AddScript(left, itemB, assetB, ReplyB);
            left.StartScripts(ScriptStartFlags.None);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => left.Said.Count(t => t == "up") == 2, 20000), Is.True, "the setup: both scripts of the prim run");

            Dictionary<UUID, byte[]> states = Leave(left, itemA, itemB);
            left.Scene.SceneGraph.RemoveGroupFromSceneGraph(left.Group.LocalId, false, true);   // a crossing takes the group out of the scene graph when it starts
            entered.RezObject(itemA, assetA, ReplyA);
            AddScript(entered, itemB, assetB, ReplyB);
            entered.Part.SetSavedScriptStates(states);
            left.CrossedTo(entered, true);
            if (unloadFirst)
            {
                Unload(left, itemA);
                Unload(left, itemB);
            }

            // the reply is addressed to the prim, by the script that asked: it is for every script of the prim, as it is while the prim is in the scene
            object[] args = new object[] { UUID.Random().ToString(), 200, new object[0], "late" };
            Assert.That(left.Engine.PostReplyEvent(left.Part.LocalId, itemA, new EventParams("http_response", args, new DetectParams[0])), Is.False, "the prim is not in the scene");
            if (!unloadFirst)
            {
                Unload(left, itemA);
                Unload(left, itemB);
            }

            Assert.That(System.Threading.SpinWait.SpinUntil(() => Forwarded(left) >= 2, 10000), Is.True, "each script's reply is forwarded: " + Forwarded(left) + "\n" + left.LogText());
            entered.StartScripts(ScriptStartFlags.FromCrossing);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(entered, itemA) && Running(entered, itemB), 20000), Is.True);
            Assert.That(entered.Engine.PostScriptEvent(itemA, "touch_end", new object[] { 1 }), Is.True);
            Assert.That(entered.WaitFor("alive"), Is.True);

            Assert.That(entered.Said, Does.Contain("A:late"));
            Assert.That(entered.Said, Does.Contain("B:late"), "the script that did not make the request is a script of the prim");
        }

        [Test]
        public void AReplyAfterThePrimLeftTheSceneReachesEveryScriptOfThePrimWhileTheyAreLoaded()
        {
            AReplyAfterThePrimLeftTheScene(unloadFirst: false);
        }

        [Test]
        public void AReplyAfterThePrimLeftTheSceneReachesEveryScriptOfThePrimAfterTheyAreUnloaded()
        {
            AReplyAfterThePrimLeftTheScene(unloadFirst: true);
        }

        // ---- 6: a capture that is not for a crossing ------------------------------------------------------------------------------------------------------------------

        [Test]
        public void ACaptureForATakeOrACopyKeepsNoQueueForForwarding()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            CrossingRegion region = Region(1000, "Region");
            region.RezObject(item, asset, Messages);
            region.StartScripts(ScriptStartFlags.None);
            Assert.That(region.WaitFor("started"), Is.True);

            region.Part.Inventory.GetBinaryScriptStates(StopScriptReason.None);   // what a take-copy and any PreSerialize do: the script keeps running

            Assert.That(region.Engine.Scheduler.CapturedEventSets, Is.EqualTo(0), "the queue of a script that goes on running is not kept: it would stay as long as the script lives");
        }

        [Test]
        public void ACaptureForACrossingKeepsTheQueueUntilTheScriptIsUnloadedOrTheCrossingFails()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            CrossingRegion region = Region(1000, "Region");
            region.RezObject(item, asset, Messages);
            region.StartScripts(ScriptStartFlags.None);
            Assert.That(region.WaitFor("started"), Is.True);

            Leave(region, item);
            Assert.That(region.Engine.Scheduler.CapturedEventSets, Is.EqualTo(1), "the setup: the crossing's capture is kept, to tell what is queued after it");

            region.Group.EndTransit(false);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => region.Engine.Scheduler.CapturedEventSets == 0, 10000), Is.True, "the crossing failed: nothing is kept");
        }

        // ---- 7: controls, key arguments, the deferral cap --------------------------------------------------------------------------------------------------------------

        [Test]
        public void AControlThatReachesTheScriptAfterTheSnapshotIsNotForwarded()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            CrossingRegion entered = Region(1001, "Entered");
            CrossingRegion left = Region(1000, "Left");
            left.RezObject(item, asset, Messages);
            left.StartScripts(ScriptStartFlags.None);
            Assert.That(left.WaitFor("started"), Is.True);

            byte[] state = Leave(left, item)[item];
            Assert.That(left.Engine.PostScriptEvent(item, "control", new object[] { UUID.Random().ToString(), 1, 1 }), Is.True);   // the controls of the avatar are forwarded as controls to the region entered, which raises the event
            Assert.That(left.Engine.PostScriptEvent(item, "link_message", new object[] { 0, 1, "after", UUID.Zero.ToString() }), Is.True);
            entered.RezObject(item, asset, Messages);
            entered.Part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [item] = state });
            left.CrossedTo(entered, true);
            Unload(left, item);

            Assert.That(System.Threading.SpinWait.SpinUntil(() => Forwarded(left) >= 1, 10000), Is.True);
            Assert.That(left.Scene.ScriptEventForwarder.WhenIdle(item).Wait(10000), Is.True);
            Assert.That(Forwarded(left), Is.EqualTo(1), "only the link message: a control sent as well would be raised twice in the region entered");
            lock (left.ForwardedMessages)
            {
                PostedEvent only = SerializedPostedEvent.FromBytes(left.ForwardedMessages.SelectMany(m => m.Message.Events).Single().Event);
                Assert.That(only.EventType, Is.EqualTo(SupportedEventList.Events.LINK_MESSAGE));
            }
        }

        [Test]
        public void AGameControlThatReachesTheScriptAfterTheSnapshotIsNotForwarded()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            CrossingRegion entered = Region(1001, "Entered");
            CrossingRegion left = Region(1000, "Left");
            left.RezObject(item, asset, Messages);
            left.StartScripts(ScriptStartFlags.None);
            Assert.That(left.WaitFor("started"), Is.True);

            byte[] state = Leave(left, item)[item];
            Assert.That(left.Engine.PostGameControl(item, new Halcyon.Region.Framework.Interfaces.GameControlPost { Avatar = UUID.Random(), ButtonLevels = 1, Axes = new float[6], ModeAxes = new short[0] }), Is.True);   // the region entered raises it from the state the avatar's controls forward
            Assert.That(left.Engine.PostScriptEvent(item, "link_message", new object[] { 0, 1, "after", UUID.Zero.ToString() }), Is.True);
            entered.RezObject(item, asset, Messages);
            entered.Part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [item] = state });
            left.CrossedTo(entered, true);
            Unload(left, item);

            Assert.That(System.Threading.SpinWait.SpinUntil(() => Forwarded(left) >= 1, 10000), Is.True);
            Assert.That(left.Scene.ScriptEventForwarder.WhenIdle(item).Wait(10000), Is.True);
            Assert.That(Forwarded(left), Is.EqualTo(1), "only the link message: a game_control sent as well would run twice in the region entered");
            lock (left.ForwardedMessages)
            {
                PostedEvent only = SerializedPostedEvent.FromBytes(left.ForwardedMessages.SelectMany(m => m.Message.Events).Single().Event);
                Assert.That(only.EventType, Is.EqualTo(SupportedEventList.Events.LINK_MESSAGE));
            }
        }

        private const string ObjectRez = "default { state_entry() { llRegionSay(7, \"started\"); } object_rez(key id) { llRegionSay(7, \"rez:\" + (string)id); } touch_end(integer n) { llRegionSay(7, \"alive\"); } }";

        [Test]
        public void AnObjectRezEventWithAUuidArgumentReachesTheScriptInTheRegionEntered()
        {
            UUID item = UUID.Random(), asset = UUID.Random(), rezzed = UUID.Random();
            CrossingRegion entered = Region(1001, "Entered");
            CrossingRegion left = Region(1000, "Left");
            left.RezObject(item, asset, ObjectRez);
            left.StartScripts(ScriptStartFlags.None);
            Assert.That(left.WaitFor("started"), Is.True);

            byte[] state = Leave(left, item)[item];
            Assert.That(left.Engine.PostScriptEvent(item, "object_rez", new object[] { rezzed }), Is.True);   // llRezObject's host function posts the key as a UUID
            entered.RezObject(item, asset, ObjectRez);
            entered.Part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [item] = state });
            left.CrossedTo(entered, true);
            Unload(left, item);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Forwarded(left) >= 1, 10000), Is.True);
            Assert.That(left.Scene.ScriptEventForwarder.WhenIdle(item).Wait(10000), Is.True);

            entered.StartScripts(ScriptStartFlags.FromCrossing);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(entered, item), 20000), Is.True);
            Assert.That(entered.Engine.PostScriptEvent(item, "touch_end", new object[] { 1 }), Is.True);
            Assert.That(entered.WaitFor("alive"), Is.True);

            Assert.That(entered.Said, Does.Contain("rez:" + rezzed), "the key the host posted as a UUID is carried as the key the script reads");
        }

        [Test]
        public void ForwardedEventsBeyondTheDeferralCapAreDroppedAndTold()
        {
            UUID item = UUID.Random();
            CrossingRegion entered = Region(1001, "Entered");   // the script is not loaded here
            int cap = DeferredEventManager.MaxDeferredEvents;
            for (int i = 0; i < cap + 2; i++)
            {
                PostedEvent evt = new PostedEvent { EventType = SupportedEventList.Events.LINK_MESSAGE, Args = new object[] { 0, 1, "m" + i, UUID.Zero.ToString() } };
                Assert.That(entered.Engine.PostForwardedScriptEvent(item, SerializedPostedEvent.ToBytes(evt)), Is.True);
            }
            List<string> Told() { return entered.Log.GetEvents().Select(e => e.RenderedMessage).Where(m => m.Contains("a forwarded event was dropped")).ToList(); }
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Told().Count >= 2, 10000), Is.True, "the events are taken up on the scheduler's thread");

            List<string> told = Told();
            Assert.That(told, Has.Count.EqualTo(2), "one line for each event dropped");
            Assert.That(told[0], Does.Contain(item.ToString()).And.Contain(cap.ToString()), "the script's id and the number only");
        }
    }
}
