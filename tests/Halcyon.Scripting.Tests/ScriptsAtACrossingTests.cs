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
    /// What a script keeps and loses at a region crossing (handoff brief 109, docs/crossings.md "What a script loses at a crossing"): two real regions of one process, each with its own script
    /// engine, and an object with one script that crosses from the first to the second as the object's message carries it (the scripts stopped when the transit begins, the state taken at the send,
    /// the left region's script unloaded, the entered region loading the script from the state the object carries).
    /// <para>
    /// The tests marked <c>[Explicit]</c> are known defects, run on request to list what is lost today: the replies and events of a crossed script are lost (fixed by brief 109 Part 2.2, a 10.x item, which
    /// removes the marks). They assert what the fix will deliver, so each one fails today with the line the script did not say.
    /// </para>
    /// </summary>
    [TestFixture]
    public class ScriptsAtACrossingTests
    {
        private const string Known = "A known defect, listed on request: a crossed script loses what was addressed to it after the state was taken (brief 109 Part 2.2, a 10.x fix, removes this mark)";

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
        private byte[] Leave(out double stoppedMilliseconds)
        {
            Assert.That(_left.Group.StartTransit(), Is.True);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => !Running(_left), 10000), Is.True, "the script stops when the transit begins");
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

        /// <summary>The region entered's side: the object with the state it carries, and the scripts started as a crossing starts them.</summary>
        private CrossingRegion Enter(string source, byte[] state, double? stoppedMilliseconds, int millisecondsBeforeTheLoad = 0, bool prepare = false)
        {
            _entered.RezObject(_item, _asset, source);
            _entered.Part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [_item] = state });
            Received(_entered, stoppedMilliseconds);
            if (prepare)
                Prepare(_entered);
            if (millisecondsBeforeTheLoad > 0)
                System.Threading.Thread.Sleep(millisecondsBeforeTheLoad);
            _entered.StartScripts(ScriptStartFlags.FromCrossing);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(_entered), 20000), Is.True, "the script runs in the region entered\n" + _entered.LogText());
            return _entered;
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

        // ---- the losses: known defects, run on request -----------------------------------------------------------------------------------------------------------------

        private const string Events = "default { state_entry() { llRegionSay(7, \"started\"); } touch_start(integer n) { llRegionSay(7, \"touched\"); } touch_end(integer n) { llRegionSay(7, \"alive\"); } }";

        [Test, Explicit(Known)]
        public void AnEventPostedToTheScriptAfterTheSnapshotReachesItInTheRegionEntered()
        {
            Left(Events);
            byte[] state = Leave(out double stopped);
            Post(_left, _item, "touch_start", 1);   // after the snapshot, before the unload: it is queued for a script that waits for its crossing
            Unload();

            Enter(Events, state, stopped);
            Post(_entered, _item, "touch_end", 1);
            Assert.That(_entered.WaitFor("alive"), Is.True, "the setup: the script in the region entered runs events\n" + _entered.LogText());

            Assert.That(_entered.Said, Does.Contain("touched"), "the event the left region queued after the snapshot: today it stays in the interpreter that is discarded with the object");
        }

        private const string Http = "default { state_entry() { llHTTPRequest(\"http://example.invalid/\", [], \"\"); llRegionSay(7, \"started\"); } http_response(key r, integer s, list m, string b) { llRegionSay(7, \"reply:\" + b); } touch_end(integer n) { llRegionSay(7, \"alive\"); } }";

        [Test, Explicit(Known)]
        public void AnHttpResponseThatComesAfterTheSnapshotReachesTheScriptInTheRegionEntered()
        {
            Left(Http);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => { lock (_left.HttpModule.Started) return _left.HttpModule.Started.Count == 1; }, 10000), Is.True, "the setup: the request is made");
            (UUID reqId, uint localId, UUID _) = _left.HttpModule.Started.Single();
            byte[] state = Leave(out double stopped);
            Unload();

            List<(uint LocalId, UUID ItemId)> stops;
            lock (_left.HttpModule.Stopped)
                stops = _left.HttpModule.Stopped.ToList();

            Enter(Http, state, stopped);
            // The reply arrives: the region left's HTTP module has it (what its poller reads, run here by hand).
            _left.HttpModule.Completed.Enqueue(new HttpRequestObject { ReqID = reqId, LocalID = localId, ItemID = _item, Status = 200, ResponseBody = "pong" });
            new Halcyon.Scripting.Shared.Api.AsyncCommandManager(_left.Engine).HttpRequestPlugin.CheckHttpRequests();
            Post(_entered, _item, "touch_end", 1);
            Assert.That(_entered.WaitFor("alive"), Is.True, "the setup: the script in the region entered runs events");

            Assert.Multiple(() =>
            {
                Assert.That(stops, Is.Empty, "the crossing does not cancel the request (today the unload does: the region's HTTP module is told to stop it)");
                Assert.That(_entered.Said, Does.Contain("reply:pong"), "the reply that came after the snapshot: today nothing delivers it to the region entered");
            });
        }

        private const string Dataserver = "default { state_entry() { llRegionSay(7, \"started\"); } dataserver(key q, string d) { llRegionSay(7, \"data:\" + d); } touch_end(integer n) { llRegionSay(7, \"alive\"); } }";

        [Test, Explicit(Known)]
        public void ADataserverReplyOutstandingAtTheSnapshotReachesTheScriptInTheRegionEntered()
        {
            Left(Dataserver);
            Halcyon.Scripting.Shared.Api.AsyncCommandManager commands = new Halcyon.Scripting.Shared.Api.AsyncCommandManager(_left.Engine);
            commands.DataserverPlugin.RegisterRequest(_left.Part.LocalId, _item, "request-1");   // what a script's llGetNotecardLine or llRequestAgentData leaves outstanding
            byte[] state = Leave(out double stopped);
            Unload();

            Enter(Dataserver, state, stopped);
            commands.DataserverPlugin.DataserverReply("request-1", "hello");   // the answer arrives in the region left
            Post(_entered, _item, "touch_end", 1);
            Assert.That(_entered.WaitFor("alive"), Is.True, "the setup: the script in the region entered runs events");

            Assert.That(_entered.Said, Does.Contain("data:hello"), "the answer: today the unload removed the request, and the region entered never knew of it");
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
            Enter(Timer2, state, stopped, millisecondsBeforeTheLoad: 3500);   // it fell due 1.8 s before the load (before the fix it waited 1.7 s more)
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
            // The window between an asset being read and its compile starting: a load that comes in it used to start a second read and a second compile (review of brief 109, F4).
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

        /// <summary>Milliseconds from a crossed script's load being requested to it running, as the region says (the debug line of brief 63c-0), for the script of the last <see cref="Enter"/>.</summary>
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

        // ---- the stop belongs to one arrival, and a refused object prepares nothing (review of brief 109) ---------------------------------------------------------------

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
