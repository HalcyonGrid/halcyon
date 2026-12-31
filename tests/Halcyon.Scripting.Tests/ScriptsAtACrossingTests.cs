using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.CoreModules.Scripting.HttpRequest;
using Halcyon.Region.Framework;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What a script keeps and loses at a region crossing (docs/crossings.md "What a script loses at a crossing"): two real regions of one process, each with its own script
    /// engine, and an object with one script that crosses from the first to the second as the object's message carries it (the scripts stopped when the transit begins, the state taken at the send,
    /// the left region's script unloaded, the entered region loading the script from the state the object carries).
    /// <para>
    /// What reaches a script after its state was taken is not lost: the region left forwards it to the region entered, and does not cancel the requests of a script it unloads for a
    /// crossing. In these tests the region left's forwarder sends to the other region's scene (<see cref="CrossingRegion.CrossedTo"/>), which has opened a window for each script as it does when it answers a crossing's post.
    /// </para>
    /// </summary>
    [TestFixture]
    public class ScriptsAtACrossingTests
    {
        private UUID _item;
        private UUID _asset;
        private CrossingRegion _left;
        private CrossingRegion _entered;

        [SetUp]
        public void SetUp()
        {
            _item = UUID.Random();
            _asset = UUID.Random();
        }

        [TearDown]
        public void TearDown()
        {
            _left?.Dispose();
            _entered?.Dispose();
        }

        private CrossingRegion Left(string source)
        {
            // Both regions are made before the script starts: making one takes seconds (the engine prepares its code), which are no part of what the tests time.
            _entered = new CrossingRegion(1001, "Entered");
            _left = new CrossingRegion(1000, "Left");
            _left.RezObject(_item, _asset, source);
            _left.StartScripts(ScriptStartFlags.None);
            Assert.That(_left.WaitFor("started"), Is.True, "the setup: the script runs in the region it starts in\n" + _left.LogText());
            return _left;
        }

        private bool Running(CrossingRegion region)
        {
            IDictionary<UUID, bool> running = region.Engine.GetScriptsRunning(new[] { _item });
            return running != null && running.TryGetValue(_item, out bool on) && on;
        }

        /// <summary>The region left's side of an object's crossing: its scripts stop when the transit begins and the state is taken as the object's message is written.</summary>
        private byte[] Leave(out double stoppedMilliseconds, Action afterTheStop = null)
        {
            Assert.That(_left.Group.StartTransit(), Is.True);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => !Running(_left), 10000), Is.True, "the script stops when the transit begins");
            afterTheStop?.Invoke();
            byte[] state = _left.Part.Inventory.GetBinaryScriptStates(StopScriptReason.None)[_item];
            stoppedMilliseconds = _left.Group.MillisecondsInTransit.Value;
            return state;
        }

        /// <summary>The object is deleted in the region left, which unloads the script there (what a reply addressed to it does after that is the question of some tests).</summary>
        private void Unload()
        {
            using System.Threading.ManualResetEventSlim unloaded = new System.Threading.ManualResetEventSlim(false);
            _left.Scene.EventManager.TriggerRemoveScript(_left.Part.LocalId, _item, _left.Part, (part, item, allowedDrop, fireEvents, replaceArgs) => unloaded.Set(), null, false, false);
            Assert.That(unloaded.Wait(10000), Is.True, "the script is unloaded");
        }

        /// <summary>
        /// The region entered's side: the object with the state it carries, and the scripts started as a crossing starts them. The region has taken the object and answered the post, acknowledging script forwarding
        /// (<paramref name="forwarding"/>) or not (a region of the previous minor), before the region left deletes its copy.
        /// </summary>
        private CrossingRegion Enter(string source, byte[] state, double? stoppedMilliseconds, int millisecondsBeforeTheLoad = 0, bool prepare = false, bool forwarding = true)
        {
            Arrive(source, state, stoppedMilliseconds, forwarding);
            if (prepare)
                Prepare(_entered);
            if (millisecondsBeforeTheLoad > 0)
                System.Threading.Thread.Sleep(millisecondsBeforeTheLoad);
            Load();
            return _entered;
        }

        /// <summary>The object is in the region entered and its post has been answered, and its scripts are not started yet.</summary>
        private void Arrive(string source, byte[] state, double? stoppedMilliseconds, bool forwarding = true)
        {
            _entered.RezObject(_item, _asset, source);
            _entered.Part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [_item] = state });
            Received(_entered, stoppedMilliseconds);
            _left.CrossedTo(_entered, forwarding);
        }

        private void Load()
        {
            _entered.StartScripts(ScriptStartFlags.FromCrossing);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(_entered), 20000), Is.True, "the script runs in the region entered\n" + _entered.LogText());
        }

        /// <summary>The region left has sent the events it was to send for the script (the scheduler of the engine takes an event to the forwarder on its own thread, so the first thing is to wait for them) and everything it holds.</summary>
        private void Forwarded(int events = 1)
        {
            Assert.That(System.Threading.SpinWait.SpinUntil(() => { lock (_left.ForwardedMessages) return _left.ForwardedMessages.Sum(m => m.Message.Events.Count) >= events; }, 10000), Is.True, "the region left sends " + events + " events\n" + _left.LogText());
            Assert.That(_left.Scene.ScriptEventForwarder.WhenIdle(_item).Wait(10000), Is.True, "the region left has sent what it holds");
        }

        /// <summary>What the region does when the object has arrived and is about to be put in (Scene.IncomingCreateObject): the engine is told the scripts are coming.</summary>
        private static void Prepare(CrossingRegion region)
        {
            region.Scene.EventManager.TriggerPrepareScriptPrograms(region.Group);
        }

        /// <summary>The object's message has been received in the region entered (what the message carries of the time the sender had the scripts stopped is set here).</summary>
        private static void Received(CrossingRegion region, double? stoppedMilliseconds)
        {
            region.Group.ScriptsStoppedByCrossing = CrossingStop.From(stoppedMilliseconds, System.Diagnostics.Stopwatch.GetTimestamp());
        }

        private static void Post(CrossingRegion region, UUID item, string name, params object[] args)
        {
            Assert.That(region.Engine.PostScriptEvent(item, name, args), Is.True);
        }

        // ---- what reaches a script after its state was taken: before 10.1 all of it was lost ------------------------------------------------------------------------------------

        private const string Events = "default { state_entry() { llRegionSay(7, \"started\"); } touch_start(integer n) { llRegionSay(7, \"touched\"); } touch_end(integer n) { llRegionSay(7, \"alive\"); } }";

        [Test]
        public void AnEventPostedToTheScriptAfterTheSnapshotReachesItInTheRegionEntered()
        {
            Left(Events);
            byte[] state = Leave(out double stopped);
            Post(_left, _item, "touch_start", 1);   // after the snapshot, before the unload: it is queued for a script that waits for its crossing
            Enter(Events, state, stopped);
            Unload();
            Forwarded();

            Post(_entered, _item, "touch_end", 1);
            Assert.That(_entered.WaitFor("alive"), Is.True, "the setup: the script in the region entered runs events\n" + _entered.LogText());

            Assert.That(_entered.Said, Does.Contain("touched"), "the event the left region queued after the snapshot: before 10.1 it stayed in the interpreter that is discarded with the object");
        }

        private const string Http = "default { state_entry() { llHTTPRequest(\"http://example.invalid/\", [], \"\"); llRegionSay(7, \"started\"); } http_response(key r, integer s, list m, string b) { llRegionSay(7, \"reply:\" + b); } touch_end(integer n) { llRegionSay(7, \"alive\"); } }";

        [Test]
        public void AnHttpResponseThatComesAfterTheSnapshotReachesTheScriptInTheRegionEntered()
        {
            Left(Http);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => { lock (_left.HttpModule.Started) return _left.HttpModule.Started.Count == 1; }, 10000), Is.True, "the setup: the request is made");
            (UUID reqId, uint localId, UUID _) = _left.HttpModule.Started.Single();
            byte[] state = Leave(out double stopped);
            Enter(Http, state, stopped);
            Unload();

            List<(uint LocalId, UUID ItemId)> stops;
            lock (_left.HttpModule.Stopped)
                stops = _left.HttpModule.Stopped.ToList();

            // The reply arrives: the region left's HTTP module has it (what its poller reads, run here by hand).
            _left.HttpModule.Completed.Enqueue(new HttpRequestObject { ReqID = reqId, LocalID = localId, ItemID = _item, RegionID = _left.Scene.RegionInfo.RegionID, Status = 200, ResponseBody = "pong" });
            new Halcyon.Scripting.Shared.Api.AsyncCommandManager(_left.Engine).HttpRequestPlugin.CheckHttpRequests();
            Forwarded();
            Post(_entered, _item, "touch_end", 1);
            Assert.That(_entered.WaitFor("alive"), Is.True, "the setup: the script in the region entered runs events");

            Assert.Multiple(() =>
            {
                Assert.That(stops, Is.Empty, "the crossing does not cancel the request (before 10.1 the unload did: the region's HTTP module was told to stop it)");
                Assert.That(_entered.Said, Does.Contain("reply:pong"), "the reply that came after the snapshot: before 10.1 nothing delivered it to the region entered");
            });
        }

        private const string Dataserver = "default { state_entry() { llRegionSay(7, \"started\"); } dataserver(key q, string d) { llRegionSay(7, \"data:\" + d); } touch_end(integer n) { llRegionSay(7, \"alive\"); } }";

        [Test]
        public void ADataserverReplyOutstandingAtTheSnapshotReachesTheScriptInTheRegionEntered()
        {
            Left(Dataserver);
            Halcyon.Scripting.Shared.Api.AsyncCommandManager commands = new Halcyon.Scripting.Shared.Api.AsyncCommandManager(_left.Engine);
            commands.DataserverPlugin.RegisterRequest(_left.Part.LocalId, _item, "request-1");   // what a script's llGetNotecardLine or llRequestAgentData leaves outstanding
            byte[] state = Leave(out double stopped);
            Enter(Dataserver, state, stopped);
            Unload();

            commands.DataserverPlugin.DataserverReply("request-1", "hello");   // the answer arrives in the region left
            Forwarded();
            Post(_entered, _item, "touch_end", 1);
            Assert.That(_entered.WaitFor("alive"), Is.True, "the setup: the script in the region entered runs events");

            Assert.That(_entered.Said, Does.Contain("data:hello"), "the answer: before 10.1 the unload removed the request, and the region entered never knew of it");
        }

        [Test]
        public void ADataserverRequestIsKeptWhileTheScriptWaitsForItsCrossingAndWhenTheCrossingFails()
        {
            Left(Dataserver);
            Halcyon.Scripting.Shared.Api.AsyncCommandManager commands = new Halcyon.Scripting.Shared.Api.AsyncCommandManager(_left.Engine);
            commands.DataserverPlugin.RegisterRequest(_left.Part.LocalId, _item, "request-1");
            Leave(out double _);   // the script waits for the crossing (before 10.1 this dropped the request)

            _left.Group.EndTransit(false);   // the region entered did not take the object
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(_left), 10000), Is.True, "the script is enabled again where it was");
            commands.DataserverPlugin.DataserverReply("request-1", "late");

            Assert.That(_left.WaitFor("data:late"), Is.True, "the answer reaches the script that is still here\n" + _left.LogText());
        }

        [Test]
        public void ADataserverRequestOfAScriptRemovedForGoodIsCancelled()
        {
            Left(Dataserver);
            Halcyon.Scripting.Shared.Api.AsyncCommandManager commands = new Halcyon.Scripting.Shared.Api.AsyncCommandManager(_left.Engine);
            commands.DataserverPlugin.RegisterRequest(_left.Part.LocalId, _item, "request-1");
            Unload();   // deleted here, not crossed

            commands.DataserverPlugin.DataserverReply("request-1", "nobody");   // nothing is waiting for it
            System.Threading.Thread.Sleep(300);

            Assert.That(_left.Said, Does.Not.Contain("data:nobody"));
            Assert.That(_left.ForwardedMessages, Is.Empty);
            Assert.That(_left.Scene.ScriptEventForwarder.IsForwarding(_item), Is.False);
        }

        [Test]
        public void ADataserverRequestOfAScriptThatCrossedToANeighbourThatDoesNotAcknowledgeIsCancelledAsBefore()
        {
            Left(Dataserver);
            Halcyon.Scripting.Shared.Api.AsyncCommandManager commands = new Halcyon.Scripting.Shared.Api.AsyncCommandManager(_left.Engine);
            commands.DataserverPlugin.RegisterRequest(_left.Part.LocalId, _item, "request-1");
            byte[] state = Leave(out double stopped);
            Enter(Dataserver, state, stopped, forwarding: false);
            Unload();

            commands.DataserverPlugin.DataserverReply("request-1", "dropped");
            Post(_entered, _item, "touch_end", 1);
            Assert.That(_entered.WaitFor("alive"), Is.True);
            System.Threading.Thread.Sleep(300);

            Assert.That(_entered.Said, Does.Not.Contain("data:dropped"));
            Assert.That(_left.ForwardedMessages, Is.Empty, "nothing is sent to a region that did not acknowledge");
        }

        // ---- the forwarding: what it does and does not do ---------------------------------------------------------------------------------------------------------------------

        private const string Messages = "default { state_entry() { llRegionSay(7, \"started\"); } link_message(integer s, integer n, string m, key id) { llRegionSay(7, \"lm:\" + m); } timer() { llRegionSay(7, \"tick\"); } touch_end(integer n) { llRegionSay(7, \"alive\"); } }";

        private static void LinkMessage(CrossingRegion region, UUID item, string text)
        {
            Post(region, item, "link_message", 0, 1, text, UUID.Zero.ToString());
        }

        private List<string> LinkMessagesSaid()
        {
            return _entered.Said.Where(t => t.StartsWith("lm:")).ToList();
        }

        [Test]
        public void EventsThatReachedTheScriptAfterTheSnapshotArriveInTheOrderTheyReachedItAndBeforeWhatTheRegionEnteredRaises()
        {
            Left(Messages);
            byte[] state = Leave(out double stopped);
            LinkMessage(_left, _item, "a");   // all three after the snapshot: queued in the interpreter of the region left
            LinkMessage(_left, _item, "b");
            LinkMessage(_left, _item, "c");
            Enter(Messages, state, stopped);
            Unload();
            LinkMessage(_left, _item, "d");   // after the unload: nothing is loaded here any more, and the forwarding entry takes it
            Forwarded(4);

            LinkMessage(_entered, _item, "own");   // the region entered raises its own, after the forwarded ones have been posted
            Assert.That(System.Threading.SpinWait.SpinUntil(() => LinkMessagesSaid().Count == 5, 10000), Is.True, "all five arrive\n" + _entered.LogText());

            Assert.That(LinkMessagesSaid(), Is.EqualTo(new[] { "lm:a", "lm:b", "lm:c", "lm:d", "lm:own" }));
            Assert.That(_left.ForwardedMessages.SelectMany(m => m.Message.Events).Select(e => e.Sequence), Is.EqualTo(new uint[] { 1, 2, 3, 4 }), "numbered from 1 within the crossing");
            Assert.That(_left.ForwardedMessages.Select(m => m.Message.Item).Distinct(), Is.EqualTo(new[] { _item.Guid }), "only the script's own item id is sent");
        }

        [Test]
        public void EventsForwardedBeforeTheScriptIsLoadedAreDeferredAndRunBeforeEventsTheRegionEnteredRaisesAfterTheLoad()
        {
            Left(Messages);
            byte[] state = Leave(out double stopped);
            LinkMessage(_left, _item, "a");
            LinkMessage(_left, _item, "b");
            Arrive(Messages, state, stopped);   // the object is in the region entered and its post is answered; its script has not been loaded yet
            Unload();
            Forwarded(2);

            Load();
            LinkMessage(_entered, _item, "own");
            Assert.That(System.Threading.SpinWait.SpinUntil(() => LinkMessagesSaid().Count == 3, 10000), Is.True, "all three arrive\n" + _entered.LogText());

            Assert.That(LinkMessagesSaid(), Is.EqualTo(new[] { "lm:a", "lm:b", "lm:own" }), "the order chosen: what the state carried, what the load raises, the forwarded events in their sequence, then what the region raises after the load");
        }

        [Test]
        public void EventsTheStateAlreadyCarriesAreNotForwardedAgain()
        {
            Left(Messages);
            byte[] state = Leave(out double stopped, afterTheStop: () =>
            {
                LinkMessage(_left, _item, "before");   // queued for the stopped script before its state is taken: in the state
                System.Threading.Thread.Sleep(200);    // the scheduler has put it in the script's queue
            });
            LinkMessage(_left, _item, "after");
            Enter(Messages, state, stopped);
            Unload();
            Forwarded();
            Post(_entered, _item, "touch_end", 1);
            Assert.That(_entered.WaitFor("alive"), Is.True);

            Assert.That(System.Threading.SpinWait.SpinUntil(() => LinkMessagesSaid().Count >= 2, 10000), Is.True, "both run\n" + _entered.LogText());
            System.Threading.Thread.Sleep(300);
            Assert.That(LinkMessagesSaid(), Is.EqualTo(new[] { "lm:before", "lm:after" }), "once each, in order: the first came in the state, the second was forwarded");
        }

        [Test]
        public void ATimerEventThatFiresInTheRegionLeftAfterTheSnapshotIsNotForwarded()
        {
            Left(Messages);
            byte[] state = Leave(out double stopped);
            Post(_left, _item, "timer");   // the region entered schedules the script's own timer from the state: this one would be a second
            LinkMessage(_left, _item, "a");
            Enter(Messages, state, stopped);
            Unload();
            Forwarded();
            Assert.That(System.Threading.SpinWait.SpinUntil(() => LinkMessagesSaid().Count == 1, 10000), Is.True, "the setup: the other event arrives\n" + _entered.LogText());

            Assert.That(_entered.Said, Does.Not.Contain("tick"));
        }

        [Test]
        public void AScriptRemovedForGoodCancelsItsRequestsAndForwardsNothing()
        {
            Left(Http);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => { lock (_left.HttpModule.Started) return _left.HttpModule.Started.Count == 1; }, 10000), Is.True);
            Leave(out double _);

            Unload();   // the object was deleted here, not crossed: the request is cancelled, as it always was
            lock (_left.HttpModule.Stopped)
                Assert.That(_left.HttpModule.Stopped, Has.Count.EqualTo(1), "a real removal cancels the request");

            Assert.That(_left.Scene.ScriptEventForwarder.IsForwarding(_item), Is.False, "and forwards nothing: nobody is to be sent anything");
        }

        [Test]
        public void AReplyThatComesWhileTheObjectIsOutOfTheSceneGraphReachesTheScript()
        {
            Left(Http);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => { lock (_left.HttpModule.Started) return _left.HttpModule.Started.Count == 1; }, 10000), Is.True);
            (UUID reqId, uint localId, UUID _) = _left.HttpModule.Started.Single();
            byte[] state = Leave(out double stopped);
            // The crossing takes the group out of the scene graph when it starts: a reply addressed to the prim finds no prim from then on, though the script is still loaded here until the object is deleted.
            _left.Scene.SceneGraph.RemoveGroupFromSceneGraph(_left.Group.LocalId, false, true);
            _left.HttpModule.Completed.Enqueue(new HttpRequestObject { ReqID = reqId, LocalID = localId, ItemID = _item, RegionID = _left.Scene.RegionInfo.RegionID, Status = 200, ResponseBody = "early" });
            new Halcyon.Scripting.Shared.Api.AsyncCommandManager(_left.Engine).HttpRequestPlugin.CheckHttpRequests();

            Enter(Http, state, stopped);
            Unload();
            Forwarded();
            Post(_entered, _item, "touch_end", 1);
            Assert.That(_entered.WaitFor("alive"), Is.True);

            Assert.That(_entered.Said, Does.Contain("reply:early"), "queued for the stopped script, and forwarded when it was unloaded");
        }

        [Test]
        public void AReplyThatComesAfterTheUnloadWhileTheObjectIsOutOfTheSceneGraphIsForwarded()
        {
            Left(Http);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => { lock (_left.HttpModule.Started) return _left.HttpModule.Started.Count == 1; }, 10000), Is.True);
            (UUID reqId, uint localId, UUID _) = _left.HttpModule.Started.Single();
            byte[] state = Leave(out double stopped);
            _left.Scene.SceneGraph.RemoveGroupFromSceneGraph(_left.Group.LocalId, false, true);
            Enter(Http, state, stopped);
            Unload();

            _left.HttpModule.Completed.Enqueue(new HttpRequestObject { ReqID = reqId, LocalID = localId, ItemID = _item, RegionID = _left.Scene.RegionInfo.RegionID, Status = 200, ResponseBody = "late" });
            new Halcyon.Scripting.Shared.Api.AsyncCommandManager(_left.Engine).HttpRequestPlugin.CheckHttpRequests();
            Forwarded();
            Post(_entered, _item, "touch_end", 1);
            Assert.That(_entered.WaitFor("alive"), Is.True);

            Assert.That(_entered.Said, Does.Contain("reply:late"));
        }

        [Test]
        public void ANeighbourThatDoesNotAcknowledgeForwardingIsSentNothingAndThingsAreAsTheyWereBefore()
        {
            Left(Http);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => { lock (_left.HttpModule.Started) return _left.HttpModule.Started.Count == 1; }, 10000), Is.True);
            (UUID reqId, uint localId, UUID _) = _left.HttpModule.Started.Single();
            byte[] state = Leave(out double stopped);
            Post(_left, _item, "touch_start", 1);
            Enter(Http, state, stopped, forwarding: false);   // a region of the previous minor took the object and said nothing of forwarding
            Unload();

            _left.HttpModule.Completed.Enqueue(new HttpRequestObject { ReqID = reqId, LocalID = localId, ItemID = _item, RegionID = _left.Scene.RegionInfo.RegionID, Status = 200, ResponseBody = "pong" });
            new Halcyon.Scripting.Shared.Api.AsyncCommandManager(_left.Engine).HttpRequestPlugin.CheckHttpRequests();
            Post(_entered, _item, "touch_end", 1);
            Assert.That(_entered.WaitFor("alive"), Is.True);
            System.Threading.Thread.Sleep(300);

            Assert.Multiple(() =>
            {
                Assert.That(_left.ForwardedMessages, Is.Empty, "nothing is sent to a region that did not acknowledge");
                Assert.That(_left.Scene.ScriptEventForwarder.IsForwarding(_item), Is.False);
                lock (_left.HttpModule.Stopped)
                    Assert.That(_left.HttpModule.Stopped, Has.Count.EqualTo(1), "the request is cancelled when the script is unloaded, as it was");
                Assert.That(_entered.Said, Does.Not.Contain("reply:pong"), "the reply is dropped, as it was");
                Assert.That(_entered.Said, Does.Not.Contain("touched"), "and so is the event queued after the snapshot");
            });
        }

        [Test]
        public void AFailedCrossingLeavesTheScriptItsRequestsItsEventsAndNoForwardingEntry()
        {
            Left(Http);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => { lock (_left.HttpModule.Started) return _left.HttpModule.Started.Count == 1; }, 10000), Is.True);
            (UUID reqId, uint localId, UUID _) = _left.HttpModule.Started.Single();
            Leave(out double _);
            Post(_left, _item, "touch_end", 1);   // queued for the stopped script

            _left.Group.EndTransit(false);   // the region entered did not take the object: the script is enabled again where it was
            Assert.That(_left.WaitFor("alive"), Is.True, "the event queued while the script waited runs when it is enabled\n" + _left.LogText());

            _left.HttpModule.Completed.Enqueue(new HttpRequestObject { ReqID = reqId, LocalID = localId, ItemID = _item, RegionID = _left.Scene.RegionInfo.RegionID, Status = 200, ResponseBody = "pong" });
            new Halcyon.Scripting.Shared.Api.AsyncCommandManager(_left.Engine).HttpRequestPlugin.CheckHttpRequests();
            Assert.That(_left.WaitFor("reply:pong"), Is.True, "its request was never cancelled, so the reply arrives where it always did");

            lock (_left.HttpModule.Stopped)
                Assert.That(_left.HttpModule.Stopped, Is.Empty);
            Assert.That(_left.Scene.ScriptEventForwarder.IsForwarding(_item), Is.False);
            Assert.That(_left.ForwardedMessages, Is.Empty);
        }

        [Test]
        public void TheXmlRpcChannelsOfACrossedScriptAreReleasedAsBefore()
        {
            Left(Events);
            byte[] state = Leave(out double stopped);
            Enter(Events, state, stopped);
            Unload();

            lock (_left.XmlRpc.ChannelsDeleted)
                Assert.That(_left.XmlRpc.ChannelsDeleted, Does.Contain(_item), "a channel is bound to the region, so it is released at a region change (llRequestURL's URLs the same: they are not forwarded)");
        }

        [Test]
        public void TheForwardingEntryEndsWhenTheScriptIsLoadedInTheRegionLeftAgain()
        {
            Left(Events);
            byte[] state = Leave(out double stopped);
            Enter(Events, state, stopped);
            Unload();
            Assert.That(_left.Scene.ScriptEventForwarder.IsForwarding(_item), Is.True);

            _left.Group.EndTransit(true);
            _left.StartScripts(ScriptStartFlags.None);   // the object came back
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(_left), 20000), Is.True);

            Assert.That(_left.Scene.ScriptEventForwarder.IsForwarding(_item), Is.False, "the script is here: what reaches it is its own");
        }

        [Test]
        public void ARegionKeepsNothingOfAScriptThatCrossedOnceItNoLongerForwardsForIt()
        {
            Left(Events);
            byte[] state = Leave(out double stopped);
            Enter(Events, state, stopped);
            Unload();
            Assert.That(_left.Engine.Scheduler.PrimsWithScripts, Is.EqualTo(1), "the setup: a reply for the prim finds the script while the region forwards for it");

            _left.Scene.ScriptEventForwarder.Remove(_item);   // as when its time is over
            _item = UUID.Random();
            _left.RezObject(_item, _asset, Events);
            _left.StartScripts(ScriptStartFlags.None);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(_left), 20000), Is.True);
            Unload();

            Assert.That(_left.Engine.Scheduler.PrimsWithScripts, Is.EqualTo(0), "objects cross out all day: the next script that goes takes with it what was kept for the last");
        }

        // ---- the timer: late by the time the script was stopped ----------------------------------------------------------------------------------------------------------

        private const string Timer = "default { state_entry() { llSetTimerEvent(1.5); llRegionSay(7, \"started\"); } timer() { llRegionSay(7, \"tick\"); } }";

        private double SecondsFromTheTimerBeingSet(CrossingRegion region, string line, int which)
        {
            long set = _left.Chat.Said.First(s => s.Text == "started").Timestamp;
            long said = region.Chat.Said.Where(s => s.Text == line).ElementAt(which).Timestamp;
            return System.Diagnostics.Stopwatch.GetElapsedTime(set, said).TotalSeconds;
        }

        [Test]
        public void ATimerKeepsItsTimeWhileTheScriptIsStopped()
        {
            Left(Timer);
            System.Threading.Thread.Sleep(400);
            byte[] state = Leave(out double stopped);
            Enter(Timer, state, stopped, millisecondsBeforeTheLoad: 600);   // the region entered takes 0.6 s before the scripts load, and the script compiles there
            Assert.That(System.Threading.SpinWait.SpinUntil(() => _entered.Chat.Said.Any(s => s.Text == "tick"), 15000), Is.True, "the timer fires in the region entered");

            double first = SecondsFromTheTimerBeingSet(_entered, "tick", 0);
            TestContext.Out.WriteLine("The first tick after the crossing: {0:0.00} s after the timer was set; its interval is 1.5 s, and the script was stopped from 0.4 s (the state taken at {1:0.00} s)", first, 0.4);
            Assert.That(first, Is.InRange(1.3, 2.0), "the first tick comes one interval after the timer was set, whatever the script was doing (before the fix it was 2.1 s or more; the room above 1.5 is for a loaded machine)");
        }

        [Test]
        public void AMessageThatCarriesNoStoppedTimeLeavesTheTimerAsItWas()
        {
            Left(Timer);
            System.Threading.Thread.Sleep(400);
            byte[] state = Leave(out double _);
            Enter(Timer, state, null, millisecondsBeforeTheLoad: 600);   // a neighbour of the previous minor sends no time
            Assert.That(System.Threading.SpinWait.SpinUntil(() => _entered.Chat.Said.Any(s => s.Text == "tick"), 15000), Is.True);

            double first = SecondsFromTheTimerBeingSet(_entered, "tick", 0);
            TestContext.Out.WriteLine("No time sent: the first tick came {0:0.00} s after the timer was set (interval 1.5 s)", first);
            Assert.That(first, Is.GreaterThan(2.0), "as before: the wait counts from the load, so the tick is late by what the region entered took (0.6 s and the load: " + first.ToString("0.00") + " s)");
        }

        private const string Timer2 = "default { state_entry() { llSetTimerEvent(2.0); llRegionSay(7, \"started\"); } timer() { llRegionSay(7, \"tick\"); } }";

        [Test]
        public void ATimerThatFellDueWhileTheScriptWasStoppedFiresOnceAtOnceAndThenKeepsItsInterval()
        {
            Left(Timer2);
            System.Threading.Thread.Sleep(300);
            byte[] state = Leave(out double stopped);
            Enter(Timer2, state, stopped, millisecondsBeforeTheLoad: 3500);   // it fell due 1.8 s before the load
            long loaded = System.Diagnostics.Stopwatch.GetTimestamp();

            Assert.That(System.Threading.SpinWait.SpinUntil(() => _entered.Chat.Said.Any(s => s.Text == "tick"), 15000), Is.True, "the timer fires");
            long first = _entered.Chat.Said.First(s => s.Text == "tick").Timestamp;
            TestContext.Out.WriteLine("The overdue timer's first event: {0:0.00} s after the script was running in the region entered", System.Diagnostics.Stopwatch.GetElapsedTime(loaded, first).TotalSeconds);
            Assert.That(System.Diagnostics.Stopwatch.GetElapsedTime(loaded, first).TotalSeconds, Is.LessThan(1.0), "at once: it was already due when the script was loaded");

            System.Threading.Thread.Sleep(2400);
            List<long> ticks = _entered.Chat.Said.Where(s => s.Text == "tick").Select(s => s.Timestamp).ToList();
            Assert.That(ticks.Count, Is.InRange(2, 3), "once, not once for every interval that fell due: then one every two seconds");
            Assert.That(System.Diagnostics.Stopwatch.GetElapsedTime(ticks[0], ticks[1]).TotalSeconds, Is.EqualTo(2.0).Within(0.5), "the interval is kept");
        }

        [Test]
        public void TheTimeBeforeTheStateWasTakenIsNotCountedTwice()
        {
            const string slow = "default { state_entry() { llSetTimerEvent(2.0); llRegionSay(7, \"started\"); } timer() { llRegionSay(7, \"tick\"); } }";
            Left(slow);
            System.Threading.Thread.Sleep(300);
            Assert.That(_left.Group.StartTransit(), Is.True);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => !Running(_left), 10000), Is.True);
            System.Threading.Thread.Sleep(800);   // stopped for 0.8 s before the state is taken: the wait the state carries already counts it
            byte[] state = _left.Part.Inventory.GetBinaryScriptStates(StopScriptReason.None)[_item];
            double stopped = _left.Group.MillisecondsInTransit.Value;

            Enter(slow, state, stopped);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => _entered.Chat.Said.Any(s => s.Text == "tick"), 15000), Is.True);

            double first = SecondsFromTheTimerBeingSet(_entered, "tick", 0);
            TestContext.Out.WriteLine("Stopped 0.8 s before the state was taken: the first tick came {0:0.00} s after the timer was set (interval 2.0 s)", first);
            Assert.That(first, Is.InRange(1.7, 2.6), "one interval after the timer was set: counted twice it would fire early, at " + first.ToString("0.00") + " s");
        }

        [TestCase("changed", 0x100)]   // CHANGED_REGION, which the region entered raises for the object
        [TestCase("on_rez", 0)]
        public void ATimerTheScriptSetsAgainAfterTheCrossingIsOneTimerNotTwo(string eventName, int argument)
        {
            const string rearms = "default { state_entry() { llSetTimerEvent(1.0); llRegionSay(7, \"started\"); } changed(integer c) { if (c & CHANGED_REGION) { llSetTimerEvent(1.0); llRegionSay(7, \"rearmed\"); } } on_rez(integer p) { llSetTimerEvent(1.0); llRegionSay(7, \"rearmed\"); } timer() { llRegionSay(7, \"tick\"); } }";
            Left(rearms);
            System.Threading.Thread.Sleep(300);
            byte[] state = Leave(out double stopped);
            Enter(rearms, state, stopped, millisecondsBeforeTheLoad: 200);
            Post(_entered, _item, eventName, argument);
            Assert.That(_entered.WaitFor("rearmed"), Is.True, "the setup: the script sets its timer again\n" + _entered.LogText());

            long rearmed = _entered.Chat.Said.First(s => s.Text == "rearmed").Timestamp;
            System.Threading.Thread.Sleep(3500);
            int afterwards = _entered.Chat.Said.Count(s => s.Text == "tick" && s.Timestamp > rearmed);

            Assert.That(afterwards, Is.InRange(2, 4), "one timer of one second in 3.5 s, not two (which would be about 6): " + afterwards);
        }

        // ---- the cost of a script stays with the region its object is in ----------------------------------------------------------------------------------------------------

        private const string Busy = "default { state_entry() { llSetTimerEvent(0.1); llRegionSay(7, \"started\"); } timer() { integer i; for (i = 0; i < 20000; ++i) { } } }";

        [Test]
        public void TheTimeAScriptRunsCountsInTheRegionItsObjectIsInFromItsFirstSliceThereAndNoLongerInTheRegionLeft()
        {
            using Microsoft.Extensions.Diagnostics.Metrics.Testing.MetricCollector<double> time = new Microsoft.Extensions.Diagnostics.Metrics.Testing.MetricCollector<double>(null, ScriptingMetrics.MeterName, "halcyon.script.execution.time");
            double Seconds(string region)
            {
                time.RecordObservableInstruments();
                var measurement = time.GetMeasurementSnapshot().Last(m => (string)m.Tags["halcyon.region.name"] == region);
                Assert.That(measurement.Tags.Keys, Is.EquivalentTo(new[] { "halcyon.region.id", "halcyon.region.name" }), "the region is the only attribute: no item, owner or object");
                return measurement.Value;
            }

            Left(Busy);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Seconds("Left") > 0, 10000), Is.True, "the script's time counts in the region it runs in");
            byte[] state = Leave(out double stopped);
            Unload();
            System.Threading.Thread.Sleep(300);
            double leftWhenItLeft = Seconds("Left");

            Enter(Busy, state, stopped);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Seconds("Entered") > 0, 10000), Is.True, "and from its first slice in the region entered it counts there");
            System.Threading.Thread.Sleep(1000);

            Assert.That(Seconds("Left"), Is.EqualTo(leftWhenItLeft), "and no longer in the region left");
            Assert.That(Seconds("Entered"), Is.LessThan(30), "seconds");
        }

        // ---- the program is got ready while the object arrives ----------------------------------------------------------------------------------------------------------------

        [Test]
        public void AProgramTheRegionEnteredHasNeverRunIsCompiledWhileTheObjectArrivesAndTheLoadFindsItReady()
        {
            Left(Timer);
            byte[] state = Leave(out double stopped);
            CrossingRegion.ForgetCompiledProgram(_asset);
            int compiledBefore = _entered.Compiles(_asset);

            _entered.RezObject(_item, _asset, Timer);
            _entered.Part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [_item] = state });
            Received(_entered, stopped);
            Prepare(_entered);

            Assert.That(System.Threading.SpinWait.SpinUntil(() => _entered.Compiles(_asset) == compiledBefore + 1, 15000), Is.True, "the program is compiled before anything asks for the script to load\n" + _entered.LogText());
            _entered.StartScripts(ScriptStartFlags.FromCrossing);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(_entered), 15000), Is.True);

            Assert.That(_entered.LogText(), Does.Contain("Starting recovered script " + _asset), "the load took the program that was got ready");
            Assert.That(_entered.Compiles(_asset), Is.EqualTo(compiledBefore + 1), "and did not compile it again");
        }

        [Test]
        public void AScriptThatLoadsWhileItsProgramIsStillBeingGotReadyWaitsForThatCompileAndDoesNotStartAnother()
        {
            Left(Timer);
            byte[] state = Leave(out double stopped);
            CrossingRegion.ForgetCompiledProgram(_asset);
            int compiledBefore = _entered.Compiles(_asset);

            Enter(Timer, state, stopped, prepare: true);   // the load follows the preparation at once
            System.Threading.Thread.Sleep(500);

            Assert.That(_entered.Compiles(_asset), Is.EqualTo(compiledBefore + 1), "one compile, the one the load waited for");
        }

        [Test]
        public void TwoScriptsOfOneAssetThatLoadTogetherShareOneCompile()
        {
            // The window between an asset being read and its compile starting: a load that comes in it starts no second read and no second compile.
            using CrossingRegion region = new CrossingRegion(1002, "Alone");
            region.RezObject(_item, _asset, Timer);
            UUID secondItem = UUID.Random();
            region.Part.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = secondItem, AssetID = _asset, Name = "script 2", OwnerID = region.Owner, CreatorID = region.Owner, ParentID = region.Part.UUID, ParentPartID = region.Part.UUID,
                Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, BasePermissions = 0x7fffffff, CurrentPermissions = 0x7fffffff,
            }, false, false);
            CrossingRegion.ForgetCompiledProgram(_asset);
            int compiledBefore = region.Compiles(_asset);

            region.StartScripts(ScriptStartFlags.None);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => region.Chat.Said.Count(s => s.Text == "started") == 2, 20000), Is.True, "both scripts run\n" + region.LogText());

            Assert.That(region.Compiles(_asset), Is.EqualTo(compiledBefore + 1), "one read and one compile for the two");
        }

        [Test]
        public void ProgramsAlreadyInMemoryOrOnDiskAreNotCompiledAgainByTheArrivalOfAnObject()
        {
            Left(Timer);
            int compiledBefore = _left.Compiles(_asset);

            Prepare(_left);   // the program is loaded in this region: an object of the same script arrives
            byte[] state = Leave(out double stopped);
            Enter(Timer, state, stopped, prepare: true);   // and the region entered finds it on disk, where the first compile left it
            System.Threading.Thread.Sleep(500);

            Assert.That(_left.Compiles(_asset), Is.EqualTo(compiledBefore), "nothing was compiled for either arrival");
            Assert.That(_entered.LogText(), Does.Not.Contain("Compilation failed"));
        }

        /// <summary>Milliseconds from a crossed script's load being requested to it running, as the region says (the debug line), for the script of the last <see cref="Enter"/>.</summary>
        private double MillisecondsToRunning()
        {
            System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(_entered.LogText(), @"\[CROSSING\]: " + _item + @" script running ([0-9.]+) ms");
            Assert.That(match.Success, Is.True, "the region said when the script was running");
            return double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>A script of a size that takes a while to compile (a few hundred functions, about 40 kB of text), with the timer script's events.</summary>
        private static string BigScript(int functions)
        {
            System.Text.StringBuilder source = new System.Text.StringBuilder();
            for (int i = 0; i < functions; i++)
                source.Append("integer f").Append(i).Append("(integer x) { integer i; list l = [x, \"a\", 1.5]; for (i = 0; i < x; ++i) { x += i * 2; if (x > 100) { x -= 3; } else { l += [x]; } } return x + llGetListLength(l); }\n");
            source.Append(Timer);
            return source.ToString();
        }

        [Test, Explicit("A measurement, not a test: about two minutes; prints the time from a crossed script's load being requested to it running, with and without the program being got ready while the object arrives (docs/crossings.md)")]
        public void TheFirstLoadOfACrossedScriptInARegionWithAndWithoutItsProgramGotReady()
        {
            List<(string Case, bool Cold, bool Prepare, int Lead)> cases = new List<(string, bool, bool, int)>
            {
                ("compile in the region, program not prepared (the arrival takes 50 ms)", true, false, 50),
                ("compile in the region, prepared on receipt, load 50 ms later", true, true, 50),
                ("compile in the region, prepared on receipt, load at once", true, true, 0),
                ("compile in the region, prepared on receipt, load 400 ms later", true, true, 400),
                ("program on the region's disk, not prepared", false, false, 50),
                ("program on the region's disk, prepared on receipt, load 50 ms later", false, true, 50),
            };
            foreach (var c in cases)
            {
                List<double> measured = new List<double>();
                List<double> compiled = new List<double>();
                for (int trial = 0; trial < 5; trial++)
                {
                    SetUp();
                    try
                    {
                        string big = BigScript(300);
                        Left(big);
                        byte[] state = Leave(out double stopped);
                        if (c.Cold)
                            CrossingRegion.ForgetCompiledProgram(_asset);
                        Enter(big, state, stopped, c.Lead, c.Prepare);
                        measured.Add(MillisecondsToRunning());
                        compiled.Add(System.Text.RegularExpressions.Regex.Matches(_entered.LogText(), @"Compiled script " + _asset + @" \(([0-9]+)ms\)").Cast<System.Text.RegularExpressions.Match>().Select(m => double.Parse(m.Groups[1].Value)).DefaultIfEmpty(0).Last());
                    }
                    finally
                    {
                        TearDown();
                    }
                }
                measured.Sort();
                compiled.Sort();
                TestContext.Out.WriteLine("{0,-75} median {1,6:0.0} ms   (all: {2}; the compile: {3} ms)", c.Case, measured[measured.Count / 2], string.Join(", ", measured.Select(m => m.ToString("0.0"))), string.Join(", ", compiled.Select(m => m.ToString("0"))));
            }
        }

        // ---- the stop belongs to one arrival, and a refused object prepares nothing ---------------------------------------------------------------

        /// <summary>The region entered receives the object as the message handler hands it over: not yet in the scene, its state on it, the stop and the receipt set, and the region's own arrival code run.</summary>
        private bool Arrive(byte[] state, double stopped, bool ownerKnown, out SceneObjectGroup arrived)
        {
            arrived = _entered.BuildObject(_item, _asset, Timer, false);
            arrived.RootPart.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [_item] = state });
            if (ownerKnown)
                arrived.RootPart.GroupID = _entered.Owner;   // deeded to a group: the region takes the owner as known without asking the (absent) user service
            arrived.TimeReceived = Halcyon.Framework.Util.GetLongTickCount();
            arrived.ScriptsStoppedByCrossing = CrossingStop.From(stopped, System.Diagnostics.Stopwatch.GetTimestamp());
            return _entered.Scene.IncomingCreateObject(arrived, new List<UUID>());
        }

        [Test]
        public void ACopyOfACrossedObjectForACrossingInsideTheProcessCarriesNoStoppedTime()
        {
            Left(Timer);
            _left.Group.ScriptsStoppedByCrossing = CrossingStop.From(500, System.Diagnostics.Stopwatch.GetTimestamp());

            SceneObjectGroup copy = (SceneObjectGroup)_left.Group.CloneForNewScene();

            Assert.That(copy.ScriptsStoppedByCrossing, Is.Null, "the old sender's time and the time since the first receipt would make every timer fire at once");
        }

        [Test]
        public void TheStoppedTimeIsGoneOnceTheArrivedObjectsScriptsAreQueued()
        {
            Left(Timer);
            byte[] state = Leave(out double stopped);

            Assert.That(Arrive(state, stopped, true, out SceneObjectGroup arrived), Is.True, "the setup: the region accepts the object\n" + _entered.LogText());

            Assert.That(arrived.ScriptsStoppedByCrossing, Is.Null, "the object that crossed in is no longer one that crossed: the next crossing starts afresh");
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(_entered), 15000), Is.True, "and the script runs");
        }

        [Test]
        public void AnObjectTheRegionRefusesPreparesNothing()
        {
            Left(Timer);
            byte[] state = Leave(out double stopped);
            CrossingRegion.ForgetCompiledProgram(_asset);
            int compiledBefore = _entered.Compiles(_asset);

            Assert.That(Arrive(state, stopped, false, out SceneObjectGroup _), Is.False, "the setup: an owner the grid does not know is refused");
            System.Threading.Thread.Sleep(1500);

            Assert.That(_entered.Compiles(_asset), Is.EqualTo(compiledBefore), "no fetch and no compile for an object that is sent back");
        }

        [Test]
        public void AnObjectOfABannedOwnerPreparesNothing()
        {
            Left(Timer);
            byte[] state = Leave(out double stopped);
            CrossingRegion.ForgetCompiledProgram(_asset);
            int compiledBefore = _entered.Compiles(_asset);
            _entered.Scene.RegionInfo.EstateSettings.AddBan(new Halcyon.Framework.EstateBan { BannedUserID = _entered.Owner });

            Assert.That(Arrive(state, stopped, true, out SceneObjectGroup _), Is.False, "the setup: the region's own check of the object turns it away\n" + _entered.LogText());
            System.Threading.Thread.Sleep(1500);

            Assert.That(_entered.Compiles(_asset), Is.EqualTo(compiledBefore), "nothing was prepared for it");
        }

        // ---- what a crossing carries, and must go on carrying (the guard of Part 2) ---------------------------------------------------------------------------------------

        private const string Holds = "default { state_entry() { llListen(5, \"\", NULL_KEY, \"\"); llSensorRepeat(\"\", NULL_KEY, AGENT, 20.0, PI, 2.0); llRegionSay(7, \"started\"); } }";

        [Test]
        public void ListensAndTheSensorRepeatAreBackAfterACrossing()
        {
            Left(Holds);
            Assert.That(_left.Chat.Listens.Count, Is.EqualTo(1), "the setup: the script listens in the region it starts in");
            byte[] state = Leave(out double stopped);
            Unload();

            Enter(Holds, state, stopped);

            Assert.That(System.Threading.SpinWait.SpinUntil(() => { lock (_entered.Chat.Listens) return _entered.Chat.Listens.Count == 1; }, 10000), Is.True, "the listen is made again in the region entered");
            Assert.That(_entered.Chat.Listens.Single().Channel, Is.EqualTo(5));
            Assert.That(Halcyon.Scripting.Shared.Api.AsyncCommandManager.GetSerializationData(_entered.Engine, _item), Is.Not.Empty, "the sensor repeat is set again (it serialises as a 'sensor' entry)");
        }

        [Test]
        public void TheControlsAScriptTookAreInTheStateTheObjectCarries()
        {
            // What the region entered restores them from (LSLSystemAPI.OnScriptInjected reads the Control entry): the script's state, through the protobuf the object's message holds.
            Halcyon.Phlox.VM.CompiledScript program = new Halcyon.Phlox.VM.CompiledScript { ByteCode = new byte[16], ConstPool = new object[0], StateEvents = new[] { new Halcyon.Phlox.VM.EventInfo[0] }, NumGlobals = 0, AssetId = UUID.Random() };
            Halcyon.Phlox.VM.RuntimeState taken = new Halcyon.Phlox.VM.Interpreter(program, null).ScriptState;
            taken.MiscAttributes[(int)Halcyon.Phlox.VM.RuntimeState.MiscAttr.Control] = new object[] { 0x40, 1, 0 };

            Halcyon.Phlox.Serialization.SerializedRuntimeState sent = Halcyon.Phlox.Serialization.SerializedRuntimeState.FromRuntimeState(taken);
            using System.IO.MemoryStream wire = new System.IO.MemoryStream();
            ProtoBuf.Serializer.Serialize(wire, sent);
            wire.Position = 0;
            Halcyon.Phlox.VM.RuntimeState received = ProtoBuf.Serializer.Deserialize<Halcyon.Phlox.Serialization.SerializedRuntimeState>(wire).ToRuntimeState();

            object[] control = received.MiscAttributes[(int)Halcyon.Phlox.VM.RuntimeState.MiscAttr.Control];
            Assert.That(control.Select(v => Convert.ToInt32(v)), Is.EqualTo(new[] { 0x40, 1, 0 }));
        }
    }
}
