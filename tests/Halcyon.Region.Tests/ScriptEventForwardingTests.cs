using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Clients;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Region.Data.Thoosa.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>A script engine that takes the forwarded events and remembers them, in order.</summary>
    internal sealed class RecordingScriptModule : IScriptModule
    {
        public readonly List<(UUID Item, byte[] Event)> Forwarded = new List<(UUID, byte[])>();
        public Func<byte[], bool> Takes = bytes => true;

        public bool PostForwardedScriptEvent(UUID itemID, byte[] serializedEvent)
        {
            lock (Forwarded)
                Forwarded.Add((itemID, serializedEvent));
            return Takes(serializedEvent);
        }

        public List<(UUID Item, byte[] Event)> Events() { lock (Forwarded) return Forwarded.ToList(); }

        public string ScriptEngineName { get { return "recording"; } }
        public string Name { get { return "RecordingEngine"; } }
        public Type ReplaceableInterface { get { return null; } }
        public string GetAssemblyName(UUID itemID) { throw new NotImplementedException(); }
        public string GetXMLState(UUID itemID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
        public ScriptRuntimeInformation GetScriptInformation(UUID itemId) { throw new NotImplementedException(); }
        public IDictionary<UUID, bool> GetScriptsRunning(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
        public IDictionary<UUID, bool> GetScriptsEnabled(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
        public bool PostScriptEvent(UUID itemID, string name, object[] args) { throw new NotImplementedException(); }
        public bool PostObjectEvent(uint localId, string name, object[] args) { throw new NotImplementedException(); }
        public void DisableScriptTraces() { }
        public byte[] GetBinaryStateSnapshot(UUID uUID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
        public Dictionary<UUID, byte[]> GetBytecodeForAssets(IEnumerable<UUID> assetIds) { throw new NotImplementedException(); }
        public void ResumeAfterDerezStop(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
        public void Initialize(IConfigSource source) { }
        public void AddRegion(Scene scene) { }
        public void RegionLoaded(Scene scene) { }
        public void RemoveRegion(Scene scene) { }
        public void PostInitialize() { }
        public void Close() { }
    }

    /// <summary>
    /// The region entered's record of the crossings it acknowledged (handoff brief 109 Part 2): which script of which object takes forwarded events, from which crossing, where it is in the sequence, and for how long.
    /// </summary>
    [TestFixture]
    public class ScriptForwardWindowsTests
    {
        private long _now;
        private ScriptForwardWindows _windows;
        private readonly UUID _object = UUID.Random();
        private readonly UUID _a = UUID.Random();
        private readonly UUID _b = UUID.Random();
        private const long Crossing = 77;
        private readonly List<byte[]> _delivered = new List<byte[]>();

        [SetUp]
        public void SetUp()
        {
            _now = 1_000_000;
            _windows = new ScriptForwardWindows(() => _now);
            _delivered.Clear();
        }

        private static List<ForwardedScriptEvent> Events(params uint[] sequences)
        {
            return sequences.Select(n => new ForwardedScriptEvent { Sequence = n, Event = new[] { (byte)n } }).ToList();
        }

        private ScriptForwardOutcome Take(UUID item, params uint[] sequences)
        {
            return _windows.Take(_object, item, Crossing, Events(sequences), bytes => { _delivered.Add(bytes); return true; });
        }

        private List<int> Delivered() { return _delivered.Select(b => (int)b[0]).ToList(); }

        [Test]
        public void ACrossingOpensAWindowForEachScriptOfTheObject()
        {
            Assert.That(_windows.Open(_object, Crossing, new[] { _a, _b }), Is.True);

            Assert.That(_windows.Count, Is.EqualTo(2));
            Assert.That(Take(_a, 1), Is.EqualTo(ScriptForwardOutcome.Taken));
            Assert.That(Take(_b, 1), Is.EqualTo(ScriptForwardOutcome.Taken));
        }

        [Test]
        public void ANoncrossedScriptHasNoWindowAndIsUnknown()
        {
            _windows.Open(_object, Crossing, new[] { _a });

            Assert.That(Take(UUID.Random(), 1), Is.EqualTo(ScriptForwardOutcome.UnknownCrossing), "another item's id: this crossing holds no such script");
            Assert.That(Take(_b, 1), Is.EqualTo(ScriptForwardOutcome.UnknownCrossing));
            Assert.That(_delivered, Is.Empty);
        }

        [Test]
        public void AnotherCrossingOrAnotherObjectOfTheSameScriptIsRefusedAndTheWindowIsKept()
        {
            _windows.Open(_object, Crossing, new[] { _a });

            Assert.That(_windows.Take(_object, _a, Crossing + 1, Events(1), bytes => true), Is.EqualTo(ScriptForwardOutcome.Refused), "another crossing's identifier");
            Assert.That(_windows.Take(UUID.Random(), _a, Crossing, Events(1), bytes => true), Is.EqualTo(ScriptForwardOutcome.Refused), "another object");
            Assert.That(Take(_a, 1), Is.EqualTo(ScriptForwardOutcome.Taken), "the refusals changed nothing");
        }

        [Test]
        public void EventsAreDeliveredInTheirSequenceAndEachOnlyOnce()
        {
            _windows.Open(_object, Crossing, new[] { _a });

            Assert.That(Take(_a, 1, 2, 3), Is.EqualTo(ScriptForwardOutcome.Taken));
            Assert.That(Take(_a, 3), Is.EqualTo(ScriptForwardOutcome.Stale), "a duplicate");
            Assert.That(Take(_a, 1, 2), Is.EqualTo(ScriptForwardOutcome.Stale), "older ones, late");
            Assert.That(Take(_a, 2, 4, 5), Is.EqualTo(ScriptForwardOutcome.Taken), "a message that mixes an older with new ones takes the new ones");

            Assert.That(Delivered(), Is.EqualTo(new[] { 1, 2, 3, 4, 5 }));
        }

        [Test]
        public void AnEventOutOfOrderInsideOneMessageIsDroppedAsOlderAndNeverPostedBehindOneThatFollowedIt()
        {
            _windows.Open(_object, Crossing, new[] { _a });

            Assert.That(Take(_a, 1, 3, 2, 4), Is.EqualTo(ScriptForwardOutcome.Taken));

            Assert.That(Delivered(), Is.EqualTo(new[] { 1, 3, 4 }), "2 came after 3 and is dropped, never posted behind it");
        }

        [Test]
        public void ASkippedSequenceNumberIsNotWaitedFor()
        {
            _windows.Open(_object, Crossing, new[] { _a });

            Take(_a, 1);
            Take(_a, 3);

            Assert.That(Delivered(), Is.EqualTo(new[] { 1, 3 }), "the sender does not resend: a lost message is a gap, not a stop");
        }

        [Test]
        public void SequenceZeroIsNeverTaken()
        {
            _windows.Open(_object, Crossing, new[] { _a });

            Assert.That(Take(_a, 0), Is.EqualTo(ScriptForwardOutcome.Stale));
            Assert.That(_delivered, Is.Empty);
        }

        [Test]
        public void ASecondCrossingOfTheSameScriptKeepsTheFirstAndEachCountsItsSequenceFromOne()
        {
            // the region the script came from still forwards for the first crossing (a script that crosses twice in a minute: A to B to C to B, whose first crossing's sender is A)
            _windows.Open(_object, Crossing, new[] { _a });
            Take(_a, 1, 2);

            _windows.Open(_object, Crossing + 5, new[] { _a });

            Assert.That(_windows.Take(_object, _a, Crossing, Events(3), bytes => { _delivered.Add(bytes); return true; }), Is.EqualTo(ScriptForwardOutcome.Taken), "the older crossing goes on, from where it was (the third event is new)");
            Assert.That(_windows.Take(_object, _a, Crossing + 5, Events(1), bytes => { _delivered.Add(bytes); return true; }), Is.EqualTo(ScriptForwardOutcome.Taken), "the new one counts from 1");
            Assert.That(_windows.Take(_object, _a, Crossing + 6, Events(1), bytes => true), Is.EqualTo(ScriptForwardOutcome.Refused), "any other crossing is still refused");
        }

        [Test]
        public void AWindowOfAScriptThatLeftStaysOpenForItsTimeAndIsArrivingNoMore()
        {
            _windows.Open(_object, Crossing, new[] { _a });
            Assert.That(_windows.IsArriving(_a), Is.True);

            _windows.MarkLeft(_a);

            Assert.That(_windows.IsOpen(_a), Is.True, "the region relays what the region it came from sends on");
            Assert.That(_windows.IsArriving(_a), Is.False, "the script is not coming: what reaches it is not kept for it");
            Assert.That(_windows.HasLeft(_a), Is.True);
            Assert.That(_windows.Take(_object, _a, Crossing, Events(1), bytes => true), Is.EqualTo(ScriptForwardOutcome.Taken));

            _windows.Open(_object, Crossing + 1, new[] { _a });   // it comes back
            Assert.That(_windows.IsArriving(_a), Is.True);
            Assert.That(_windows.HasLeft(_a), Is.False);
        }

        [Test]
        public void AWindowEndsAfterItsTimeAndAnExpiredOneIsAsGoodAsNone()
        {
            _windows.Open(_object, Crossing, new[] { _a });

            _now += (ScriptForwardWindows.Seconds - 1) * 1000L;
            Assert.That(Take(_a, 1), Is.EqualTo(ScriptForwardOutcome.Taken));
            _now += 2000;
            Assert.That(Take(_a, 2), Is.EqualTo(ScriptForwardOutcome.UnknownCrossing));
            Assert.That(_windows.Count, Is.EqualTo(0), "and it is forgotten");
        }

        [Test]
        public void AScriptTakesOnlyAFixedNumberOfEventsInOneCrossing()
        {
            _windows.Open(_object, Crossing, new[] { _a });

            for (uint n = 1; n <= ScriptForwardWindows.MaxEventsPerItem; n++)
                Assert.That(Take(_a, n), Is.EqualTo(ScriptForwardOutcome.Taken));

            Assert.That(Take(_a, (uint)ScriptForwardWindows.MaxEventsPerItem + 1), Is.EqualTo(ScriptForwardOutcome.Full));
            Assert.That(_delivered, Has.Count.EqualTo(ScriptForwardWindows.MaxEventsPerItem));
        }

        [Test]
        public void TheRegionHoldsAtMostAFixedNumberOfWindowsAndAnOverflowIsNotAcknowledged()
        {
            Assert.That(_windows.Open(_object, Crossing, Enumerable.Range(0, ScriptForwardWindows.MaxItems).Select(_ => UUID.Random())), Is.True);

            Assert.That(_windows.Open(UUID.Random(), Crossing + 1, new[] { UUID.Random() }), Is.False, "over the cap: the crossing is taken and not acknowledged, so the region left forwards nothing for it");
            Assert.That(_windows.Count, Is.EqualTo(ScriptForwardWindows.MaxItems));
        }

        [Test]
        public void ExpiredWindowsDoNotCountAgainstTheCap()
        {
            _windows.Open(_object, Crossing, Enumerable.Range(0, ScriptForwardWindows.MaxItems).Select(_ => UUID.Random()));
            _now += (ScriptForwardWindows.Seconds + 1) * 1000L;

            Assert.That(_windows.Open(UUID.Random(), Crossing + 1, new[] { UUID.Random() }), Is.True);
        }

        [Test]
        public void AnObjectWithNoScriptsIsAcknowledgedAndHoldsNothing()
        {
            Assert.That(_windows.Open(_object, Crossing, new UUID[0]), Is.True);
            Assert.That(_windows.Count, Is.EqualTo(0));
        }

        [Test]
        public void AnEventTheEngineDoesNotTakeIsDroppedAndTheSequenceMovesOn()
        {
            _windows.Open(_object, Crossing, new[] { _a });

            Assert.That(_windows.Take(_object, _a, Crossing, Events(1, 2), bytes => { _delivered.Add(bytes); return bytes[0] != 1; }), Is.EqualTo(ScriptForwardOutcome.Taken));

            Assert.That(Delivered(), Is.EqualTo(new[] { 1, 2 }), "both were offered once");
            Assert.That(Take(_a, 2), Is.EqualTo(ScriptForwardOutcome.Stale));
        }
    }

    /// <summary>
    /// The region left's side (handoff brief 109 Part 2): a forwarding entry for each crossed script, for a minute, that numbers what reaches the script and sends it, one message at a time, to the region entered.
    /// </summary>
    [TestFixture]
    public class ScriptEventForwarderTests
    {
        private long _now;
        private ScriptEventForwarder _forwarder;
        private readonly UUID _item = UUID.Random();
        private readonly ScriptCrossing _crossing = new ScriptCrossing(new SimpleRegionInfo(1001, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1"), UUID.Random(), 4242);
        private readonly List<ScriptEventsForwardMessage> _sent = new List<ScriptEventsForwardMessage>();
        private Func<ScriptEventsForwardMessage, (int, string)> _answer = message => (200, "taken");
        private int _inFlight, _mostInFlight;

        [SetUp]
        public void SetUp()
        {
            _now = 1_000_000;
            lock (_sent)
                _sent.Clear();   // one fixture object serves every test
            _answer = message => (200, "taken");
            _inFlight = _mostInFlight = 0;
            _forwarder = new ScriptEventForwarder(() => _now)
            {
                Transport = async (crossing, message) =>
                {
                    int now = Interlocked.Increment(ref _inFlight);
                    _mostInFlight = Math.Max(_mostInFlight, now);
                    await Task.Delay(5);
                    lock (_sent)
                        _sent.Add(message);
                    Interlocked.Decrement(ref _inFlight);
                    return _answer(message);
                },
            };
        }

        private List<int> Sent() { lock (_sent) return _sent.SelectMany(m => m.Events).Select(e => (int)e.Event[0]).ToList(); }

        [Test]
        public void AnItemWithNoEntryTakesNothing()
        {
            Assert.That(_forwarder.IsForwarding(_item), Is.False);
            Assert.That(_forwarder.TryForward(_item, new byte[] { 1 }), Is.False, "the caller defers or drops it, as it did");
        }

        [Test]
        public void EventsAreNumberedFromOneInTheOrderTheyCameAndSentWithTheCrossingAndTheItem()
        {
            _forwarder.Begin(_item, _crossing);

            for (byte n = 1; n <= 5; n++)
                Assert.That(_forwarder.TryForward(_item, new[] { n }), Is.True);
            Assert.That(_forwarder.WhenIdle(_item).Wait(5000), Is.True);

            Assert.That(Sent(), Is.EqualTo(new[] { 1, 2, 3, 4, 5 }));
            Assert.That(_sent.SelectMany(m => m.Events).Select(e => e.Sequence), Is.EqualTo(new uint[] { 1, 2, 3, 4, 5 }));
            Assert.That(_sent.Select(m => m.Crossing).Distinct(), Is.EqualTo(new[] { 4242L }));
            Assert.That(_sent.Select(m => m.Item).Distinct(), Is.EqualTo(new[] { _item.Guid }));
        }

        [Test]
        public void OneMessageIsInFlightAtATimeForAScriptSoTheyCannotArriveOutOfOrder()
        {
            _forwarder.Begin(_item, _crossing);

            for (byte n = 1; n <= 40; n++)
            {
                _forwarder.TryForward(_item, new[] { n });
                if (n % 4 == 0)
                    Thread.Sleep(7);
            }
            Assert.That(_forwarder.WhenIdle(_item).Wait(5000), Is.True);

            Assert.That(_mostInFlight, Is.EqualTo(1));
            Assert.That(Sent(), Is.EqualTo(Enumerable.Range(1, 40)));
        }

        [Test]
        public void AMessageIsNotLongerThanTheWireTakes()
        {
            _forwarder.Begin(_item, _crossing);

            for (int n = 0; n < ScriptEventForwarder.MaxQueued; n++)
                _forwarder.TryForward(_item, new byte[] { (byte)(n + 1) });
            Assert.That(_forwarder.WhenIdle(_item).Wait(5000), Is.True);

            Assert.That(_sent.All(m => m.Events.Count <= ScriptForwarding.MaxEventsPerMessage), Is.True);
        }

        [Test]
        public void AnEventOverTheBoundIsDroppedAndTheOthersGoOn()
        {
            _forwarder.Begin(_item, _crossing);

            Assert.That(_forwarder.TryForward(_item, new byte[ScriptForwarding.MaxEventBytes + 1]), Is.True, "taken by the forwarder, which drops it: the caller must not defer it too");
            _forwarder.TryForward(_item, new byte[] { 9 });
            Assert.That(_forwarder.WhenIdle(_item).Wait(5000), Is.True);

            Assert.That(Sent(), Is.EqualTo(new[] { 9 }));
        }

        [Test]
        public void AnAnswerOf409IsADuplicateAndSendingGoesOn()
        {
            _forwarder.Begin(_item, _crossing);
            _answer = message => message.Events[0].Sequence == 1 ? (409, "stale") : (200, "taken");

            _forwarder.TryForward(_item, new byte[] { 1 });
            Assert.That(_forwarder.WhenIdle(_item).Wait(5000), Is.True);
            _forwarder.TryForward(_item, new byte[] { 2 });
            Assert.That(_forwarder.WhenIdle(_item).Wait(5000), Is.True);

            Assert.That(Sent(), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(_forwarder.IsForwarding(_item), Is.True);
        }

        [TestCase(400)]
        [TestCase(404)]
        [TestCase(403)]
        [TestCase(429)]
        [TestCase(500)]
        [TestCase(0)]   // a closed connection, or no answer in time
        public void AnythingElseIsNotThereAndTheEntryEndsWithWhatWasLeftOfItsQueue(int status)
        {
            _forwarder.Begin(_item, _crossing);
            _answer = message => (status, null);

            _forwarder.TryForward(_item, new byte[] { 1 });
            Assert.That(_forwarder.WhenIdle(_item).Wait(5000), Is.True);

            Assert.That(_forwarder.IsForwarding(_item), Is.False, "nothing is sent to a region that says it is not there, and nothing is retried");
            Assert.That(_forwarder.TryForward(_item, new byte[] { 2 }), Is.False);
            Assert.That(Sent(), Is.EqualTo(new[] { 1 }));
        }

        [Test]
        public void AnEntryLastsAMinuteAndAnExpiredOneIsAsGoodAsNone()
        {
            _forwarder.Begin(_item, _crossing);

            _now += (ScriptForwarding.ForwardingSeconds - 1) * 1000L;
            Assert.That(_forwarder.TryForward(_item, new byte[] { 1 }), Is.True);
            _now += 2000;
            Assert.That(_forwarder.IsForwarding(_item), Is.False);
            Assert.That(_forwarder.TryForward(_item, new byte[] { 2 }), Is.False);
            Assert.That(_forwarder.Count, Is.EqualTo(0));
        }

        [Test]
        public void RemoveEndsTheEntryAndAFreshCrossingStartsItsNumbersAgain()
        {
            _forwarder.Begin(_item, _crossing);
            _forwarder.TryForward(_item, new byte[] { 1 });
            Assert.That(_forwarder.WhenIdle(_item).Wait(5000), Is.True);

            _forwarder.Remove(_item);
            Assert.That(_forwarder.IsForwarding(_item), Is.False);

            _forwarder.Begin(_item, new ScriptCrossing(_crossing.Target, _crossing.ObjectId, 5151));
            _forwarder.TryForward(_item, new byte[] { 2 });
            Assert.That(_forwarder.WhenIdle(_item).Wait(5000), Is.True);

            Assert.That(_sent.Last().Crossing, Is.EqualTo(5151L));
            Assert.That(_sent.Last().Events.Select(e => e.Sequence), Is.EqualTo(new uint[] { 1 }));
        }

        [Test]
        public void TheRegionHoldsAtMostAFixedNumberOfEntries()
        {
            for (int n = 0; n < ScriptEventForwarder.MaxEntries; n++)
                Assert.That(_forwarder.Begin(UUID.Random(), _crossing), Is.True);

            Assert.That(_forwarder.Begin(UUID.Random(), _crossing), Is.False, "over the cap: that script's events are dropped, as they were");
            _now += (ScriptForwarding.ForwardingSeconds + 1) * 1000L;
            Assert.That(_forwarder.Begin(UUID.Random(), _crossing), Is.True, "and expired entries make room");
        }

        [Test]
        public void AScriptHoldsAtMostAFixedNumberOfEventsWaitingToBeSent()
        {
            // The transport waits, so nothing is sent while the queue fills.
            TaskCompletionSource<bool> gate = new TaskCompletionSource<bool>();
            _forwarder.Transport = async (crossing, message) => { await gate.Task; return (200, "taken"); };
            _forwarder.Begin(_item, _crossing);

            _forwarder.TryForward(_item, new byte[] { 0 });   // taken by the pump, which waits on the gate
            Thread.Sleep(50);
            int accepted = 0;
            for (int n = 0; n < ScriptEventForwarder.MaxQueued + 10; n++)
                if (_forwarder.TryForward(_item, new byte[] { 1 }))
                    accepted++;

            Assert.That(accepted, Is.EqualTo(ScriptEventForwarder.MaxQueued + 10), "the call always says the entry has the event (the caller must not defer it)");
            gate.SetResult(true);
            Assert.That(_forwarder.WhenIdle(_item).Wait(5000), Is.True);
        }
    }

    /// <summary>
    /// <c>PUT /object2/&lt;object&gt;/&lt;region handle&gt;/scriptevents</c> (handoff brief 109 Part 2, ADR 0045 point 8): the checks of the endpoint, in their order, each refused with its status and one fixed word and nothing of the message in
    /// the answer, and what a region of the previous minor does with the same route. Over a real server.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ScriptEventsEndpointTests
    {
        private const string Key = "key";
        private const long Crossing = 90210;

        private Scene _scene;
        private BaseHttpServer _server;
        private RESTInterregionComms _comms;
        private RecordingScriptModule _engine;
        private UUID _object;
        private UUID _script;
        private UUID _other;

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _server = (BaseHttpServer)_scene.CommsManager.HttpServer;
            _comms = new RESTInterregionComms();
            _comms.Initialize_Unittest(_scene);
            _comms.AddHTTPHandlers_Unittest();
            _engine = new RecordingScriptModule();
            _scene.RegisterModuleInterface<IScriptModule>(_engine);

            _object = UUID.Random();
            _script = UUID.Random();
            _other = UUID.Random();
            Assert.That(_scene.ScriptForwardWindows.Open(_object, Crossing, new[] { _script }), Is.True);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private ScriptEventsForwardMessage Message(UUID? item = null, long? crossing = null, params uint[] sequences)
        {
            return new ScriptEventsForwardMessage
            {
                Crossing = crossing ?? Crossing, Item = (item ?? _script).Guid,
                Events = (sequences.Length == 0 ? new uint[] { 1 } : sequences).Select(n => new ForwardedScriptEvent { Sequence = n, Event = new[] { (byte)n } }).ToList(),
            };
        }

        private static byte[] Bytes(ScriptEventsForwardMessage message)
        {
            using MemoryStream body = new MemoryStream();
            ProtoBuf.Serializer.Serialize(body, message);
            return body.ToArray();
        }

        private string Route(UUID? obj = null, ulong? region = null)
        {
            return "/object2/" + (obj ?? _object) + "/" + (region ?? _scene.RegionInfo.RegionHandle) + "/scriptevents";
        }

        private async Task<(int Status, string Body)> Put(byte[] body, string key = Key, UUID? obj = null, ulong? region = null)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, "http://127.0.0.1:" + _server.Port + Route(obj, region));
            if (key != null)
                request.Headers.Authorization = AuthenticationHeaderValue.Parse(Util.GenerateHttpAuthorization(key));
            request.Content = new ByteArrayContent(body);
            using HttpResponseMessage answer = await http.SendAsync(request);
            return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync());
        }

        [Test]
        public async Task AMessageWithTheRightKeyIsTakenAnsweredOkAndPostedToTheEngineInOrder()
        {
            (int status, string word) = await Put(Bytes(Message(sequences: new uint[] { 1, 2, 3 })));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(word, Is.EqualTo("taken"));
            Assert.That(_engine.Events().Select(e => (e.Item, (int)e.Event[0])), Is.EqualTo(new[] { (_script, 1), (_script, 2), (_script, 3) }));
        }

        [TestCase(null)]
        [TestCase("wrong")]
        public async Task AMessageWithNoKeyOrTheWrongKeyIs401AndItsBodyIsNotRead(string key)
        {
            // declares ten gigabytes and sends none: a handler that read before it checked would wait for them
            string[] headers = key == null
                ? new[] { "Content-Type: application/octet-stream", "Content-Length: 10737418240" }
                : new[] { "Authorization: " + Util.GenerateHttpAuthorization(key), "Content-Type: application/octet-stream", "Content-Length: 10737418240" };

            (int status, _) = await RawHttp.Send((int)_server.Port, "PUT", Route(), headers, null);

            Assert.That(status, Is.EqualTo(401));
            Assert.That(_engine.Events(), Is.Empty);
        }

        [Test]
        public async Task AMessageOverTheBoundIs413UnreadAndTheKeyIsCheckedFirst()
        {
            string[] headers = { "Authorization: " + Util.GenerateHttpAuthorization(Key), "Content-Type: application/octet-stream", "Content-Length: " + (InterregionBounds.ScriptEventsBytes + 1) };
            (int status, _) = await RawHttp.Send((int)_server.Port, "PUT", Route(), headers, null);
            Assert.That(status, Is.EqualTo(413));

            string[] noKey = { "Content-Type: application/octet-stream", "Content-Length: " + (InterregionBounds.ScriptEventsBytes + 1) };
            (int refused, _) = await RawHttp.Send((int)_server.Port, "PUT", Route(), noKey, null);
            Assert.That(refused, Is.EqualTo(401), "the same body with no key is a 401: the key comes before the size");
            Assert.That(_engine.Events(), Is.Empty);
        }

        [Test]
        public async Task ARegionThatIsNotOfThisProcessIs421()
        {
            (int status, string word) = await Put(Bytes(Message()), region: _scene.RegionInfo.RegionHandle + 256UL * 256 * 256);

            Assert.That(status, Is.EqualTo(421));
            Assert.That(word, Is.EqualTo("Not here"));
        }

        [Test]
        public async Task ABodyThatIsNotAMessageIs400AndSoIsOneWithNoEventsTooManyOrAnEmptyOne()
        {
            Assert.That((await Put(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF })).Status, Is.EqualTo(400));

            ScriptEventsForwardMessage none = Message();
            none.Events = new List<ForwardedScriptEvent>();
            Assert.That((await Put(Bytes(none))).Status, Is.EqualTo(400), "no events");

            ScriptEventsForwardMessage many = Message(sequences: Enumerable.Range(1, ScriptForwarding.MaxEventsPerMessage + 1).Select(n => (uint)n).ToArray());
            Assert.That((await Put(Bytes(many))).Status, Is.EqualTo(400), "more events than a message carries");

            ScriptEventsForwardMessage empty = Message();
            empty.Events[0].Event = new byte[0];
            Assert.That((await Put(Bytes(empty))).Status, Is.EqualTo(400), "an event with nothing in it");

            ScriptEventsForwardMessage big = Message();
            big.Events[0].Event = new byte[ScriptForwarding.MaxEventBytes + 1];
            Assert.That((await Put(Bytes(big))).Status, Is.EqualTo(400), "an event over the bound");

            ScriptEventsForwardMessage noItem = Message(item: UUID.Zero);
            Assert.That((await Put(Bytes(noItem))).Status, Is.EqualTo(400), "no script named");

            Assert.That(_engine.Events(), Is.Empty);
        }

        [Test]
        public async Task AMessageForAnotherItemsIdIsUnknownAndNothingIsPosted()
        {
            (int status, string word) = await Put(Bytes(Message(item: _other)));

            Assert.That(status, Is.EqualTo(404), "this crossing holds no such script");
            Assert.That(word, Is.EqualTo("unknown"));
            Assert.That(_engine.Events(), Is.Empty);
        }

        [Test]
        public async Task AMessageOfAnotherCrossingOrForAnotherObjectIs403AndTheRightOneStillWorks()
        {
            Assert.That((await Put(Bytes(Message(crossing: Crossing + 1)))).Status, Is.EqualTo(403), "another crossing's identifier");
            Assert.That((await Put(Bytes(Message()), obj: UUID.Random())).Status, Is.EqualTo(403), "the script of another object");
            Assert.That(_engine.Events(), Is.Empty);

            Assert.That((await Put(Bytes(Message()))).Status, Is.EqualTo(200));
        }

        [Test]
        public async Task ADuplicateIs409AndAnOlderMessageIsDroppedWhileAFreshOneIsTaken()
        {
            Assert.That((await Put(Bytes(Message(sequences: new uint[] { 1, 2 })))).Status, Is.EqualTo(200));

            (int duplicate, string word) = await Put(Bytes(Message(sequences: new uint[] { 2 })));
            Assert.That(duplicate, Is.EqualTo(409));
            Assert.That(word, Is.EqualTo("stale"));
            Assert.That((await Put(Bytes(Message(sequences: new uint[] { 1 })))).Status, Is.EqualTo(409), "an older one that arrived late");
            Assert.That((await Put(Bytes(Message(sequences: new uint[] { 3 })))).Status, Is.EqualTo(200));

            Assert.That(_engine.Events().Select(e => (int)e.Event[0]), Is.EqualTo(new[] { 1, 2, 3 }));
        }

        [Test]
        public async Task AScriptThatHasTakenAsManyAsItMayIs429()
        {
            _scene.ScriptForwardWindows.Open(_object, Crossing, new[] { _script });   // a fresh window for the same crossing
            for (uint n = 1; n <= ScriptForwardWindows.MaxEventsPerItem; n += (uint)ScriptForwarding.MaxEventsPerMessage)
            {
                uint[] batch = Enumerable.Range((int)n, Math.Min(ScriptForwarding.MaxEventsPerMessage, ScriptForwardWindows.MaxEventsPerItem - (int)n + 1)).Select(x => (uint)x).ToArray();
                Assert.That((await Put(Bytes(Message(sequences: batch)))).Status, Is.EqualTo(200));
            }

            (int status, string word) = await Put(Bytes(Message(sequences: new uint[] { (uint)ScriptForwardWindows.MaxEventsPerItem + 1 })));

            Assert.That(status, Is.EqualTo(429));
            Assert.That(word, Is.EqualTo("full"));
        }

        [Test]
        public async Task AFailureOfTheEngineInTakingAGoodMessageIs500AndAnEventItDoesNotTakeIsOnlyDropped()
        {
            _engine.Takes = bytes => false;   // not an event this engine takes
            Assert.That((await Put(Bytes(Message(sequences: new uint[] { 1 })))).Status, Is.EqualTo(200), "dropped, and not the sender's fault: there is nothing for it to repair");

            _scene.UnregisterModuleInterface<IScriptModule>(_engine);
            (int status, string word) = await Put(Bytes(Message(sequences: new uint[] { 2 })));
            Assert.That(status, Is.EqualTo(500));
            Assert.That(word, Is.EqualTo("Error"), "one fixed word, nothing of the message");
        }

        [Test]
        public async Task TheBodyOfAScriptEventsMessageIsNotAnObjectAndTheCreateRouteRefusesIt()
        {
            // what a region of the previous minor would do with it if it were sent there (it is not: there is no PUT route, and nothing is sent without the acknowledgement)
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + _server.Port + "/object2/" + _object + "/" + _scene.RegionInfo.RegionHandle + "/");
            request.Headers.Authorization = AuthenticationHeaderValue.Parse(Util.GenerateHttpAuthorization(Key));
            request.Headers.TryAddWithoutValidation("x-nonce-id", "1");
            request.Content = new ByteArrayContent(Bytes(Message()));

            using HttpResponseMessage answer = await http.SendAsync(request);

            Assert.That((int)answer.StatusCode, Is.GreaterThanOrEqualTo(400));
            Assert.That(_scene.GetSceneObjectPart(_object), Is.Null);
        }

        [Test]
        public async Task TheSendersCallReachesTheEndpointAndReadsItsAnswer()
        {
            SimpleRegionInfo entered = new SimpleRegionInfo(_scene.RegionInfo.RegionLocX, _scene.RegionInfo.RegionLocY, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1") { HttpPort = _server.Port };

            (int ok, string okWord) = await new RegionClient(Key).DoScriptEventsForwardAsync(entered, _object, Message(sequences: new uint[] { 1 }));
            (int wrong, _) = await new RegionClient("another key").DoScriptEventsForwardAsync(entered, _object, Message(sequences: new uint[] { 2 }));
            (int nobody, string nothing) = await new RegionClient(Key).DoScriptEventsForwardAsync(new SimpleRegionInfo(1, 1, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1") { HttpPort = 1 }, _object, Message());

            Assert.That((ok, okWord), Is.EqualTo((200, "taken")));
            Assert.That(wrong, Is.EqualTo(401));
            Assert.That((nobody, nothing), Is.EqualTo((0, (string)null)), "a closed connection is no answer");
            Assert.That(_engine.Events(), Has.Count.EqualTo(1));
        }

        [Test]
        public void NoMemberOfTheMessageIsAPositionAVelocityOrAForceAndTheFirstFieldIsAVarint()
        {
            // a forwarded event is what reached a script, as bytes the engine reads and checks: the message adds nothing a region could be moved by
            Assert.That(typeof(ScriptEventsForwardMessage).GetFields().Select(f => f.Name), Is.EquivalentTo(new[] { "Crossing", "Item", "Events" }));
            Assert.That(typeof(ForwardedScriptEvent).GetFields().Select(f => f.Name), Is.EquivalentTo(new[] { "Sequence", "Event" }));
            byte[] body = Bytes(Message());
            Assert.That(body[0], Is.EqualTo(0x08), "field 1, wire type 0 (a varint): a reader of the previous minor, which reads field 1 of an object message as bytes, does not take it for one");
        }
    }

    /// <summary>
    /// The acknowledgement (handoff brief 109 Part 2, ADR 0047 point 7): a region that takes a crossing's post opens a window for each script of the object and says so in a response header that names the crossing, and the sender
    /// reads it. A region of the previous minor sends no header, so nothing is forwarded to it.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ScriptForwardingAcknowledgementTests
    {
        private const string Key = "key";

        private Scene _scene;
        private RESTInterregionComms _comms;
        private HttpClient _http;
        private string _origin;
        private TestCommunicationsManager _comm;
        private UUID _owner;

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _comm = (TestCommunicationsManager)_scene.CommsManager;
            _origin = "http://127.0.0.1:" + (int)((BaseHttpServer)_scene.CommsManager.HttpServer).Port;
            _comms = new RESTInterregionComms();
            _comms.Initialize_Unittest(_scene);
            _comms.AddHTTPHandlers_Unittest();
            _http = new HttpClient();
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine());
            _scene.m_strictAccessControl = false;
            _owner = UUID.Random();
            _comm.Profiles.Set(_owner, 0);
        }

        [TearDown]
        public void TearDown()
        {
            _http.Dispose();
            SceneHelper.TearDownScene(_scene);
        }

        private SceneObjectGroup ObjectWithScripts(UUID owner, int scripts)
        {
            SceneObjectPart root = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "A crossing object", OwnerID = owner, CreatorID = owner, LocalId = 99 };
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 0; i < scripts; i++)
            {
                root.Inventory.AddInventoryItem(new TaskInventoryItem
                {
                    ItemID = UUID.Random(), AssetID = UUID.Random(), Name = "script " + i, OwnerID = owner, CreatorID = owner, ParentID = root.UUID, ParentPartID = root.UUID,
                    Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, BasePermissions = 0x7fffffff, CurrentPermissions = 0x7fffffff,
                }, false, false);
            }
            return group;
        }

        private async Task<(int Status, string Header)> Post(SceneObjectGroup group, string nonce)
        {
            SceneObjectGroupSnapshot snapshot = SceneObjectGroupSnapshot.FromSceneObjectGroup(group, SerializationFlags.SerializePhysicsShapes);
            byte[] sog;
            using (MemoryStream ms = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(ms, snapshot);
                sog = ms.ToArray();
            }

            using (MemoryStream body = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(body, new ObjectPostMessage { Sog = sog, Pos = new Vector3(100, 100, 40), NumAvatars = 0, Avatars = new Guid[0] });
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, _origin + "/object2/" + group.UUID + "/" + _scene.RegionInfo.RegionHandle + "/"))
                {
                    request.Headers.TryAddWithoutValidation("Authorization", Util.GenerateHttpAuthorization(Key));
                    if (nonce != null)
                        request.Headers.TryAddWithoutValidation("x-nonce-id", nonce);
                    request.Content = new ByteArrayContent(body.ToArray());
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    using (HttpResponseMessage response = await _http.SendAsync(request))
                        return ((int)response.StatusCode, response.Headers.TryGetValues(ScriptForwarding.AcknowledgementHeader, out IEnumerable<string> values) ? string.Join(",", values) : null);
                }
            }
        }

        [Test]
        public async Task ATakenCrossingIsAcknowledgedWithItsNonceAndEachScriptHasAWindow()
        {
            SceneObjectGroup group = ObjectWithScripts(_owner, 2);

            (int status, string header) = await Post(group, "123456789012");

            Assert.That(status, Is.EqualTo(200));
            Assert.That(header, Is.EqualTo("123456789012"));
            Assert.That(_scene.ScriptForwardWindows.Count, Is.EqualTo(2));
            foreach (TaskInventoryItem script in group.RootPart.Inventory.GetScripts())
                Assert.That(_scene.ScriptForwardWindows.Take(group.UUID, script.ItemID, 123456789012, new List<ForwardedScriptEvent> { new ForwardedScriptEvent { Sequence = 1, Event = new byte[] { 1 } } }, bytes => true), Is.EqualTo(ScriptForwardOutcome.Taken));
        }

        [Test]
        public async Task ACrossingThatCarriesNoNonceIsTakenAndNotAcknowledged()
        {
            (int status, string header) = await Post(ObjectWithScripts(_owner, 1), null);

            Assert.That(status, Is.EqualTo(200));
            Assert.That(header, Is.Null);
            Assert.That(_scene.ScriptForwardWindows.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task ACrossingThatIsRefusedIsNotAcknowledgedAndOpensNothing()
        {
            (int status, string header) = await Post(ObjectWithScripts(UUID.Random(), 1), "55");   // an owner the grid does not know

            Assert.That(status, Is.GreaterThanOrEqualTo(400));
            Assert.That(header, Is.Null);
            Assert.That(_scene.ScriptForwardWindows.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task ACrossingTheRegionHasNoRoomForIsTakenAndNotAcknowledged()
        {
            _scene.ScriptForwardWindows.Open(UUID.Random(), 1, Enumerable.Range(0, ScriptForwardWindows.MaxItems).Select(_ => UUID.Random()));

            (int status, string header) = await Post(ObjectWithScripts(_owner, 1), "56");

            Assert.That(status, Is.EqualTo(200), "an object is never refused for this");
            Assert.That(header, Is.Null, "so the region left forwards nothing for it, as for a region of the previous minor");
        }

        [Test]
        public async Task ACrossingThatComesBackEndsTheForwardingThisRegionHeldForItsScripts()
        {
            // The object left this region a moment ago (its scripts have forwarding entries) and now crosses back: the scripts are here again, so what reaches them is their own and is not sent on to the region they came from.
            SceneObjectGroup group = ObjectWithScripts(_owner, 2);
            ScriptCrossing crossing = new ScriptCrossing(new SimpleRegionInfo(1001, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1"), group.UUID, 42);
            List<UUID> items = group.RootPart.Inventory.GetScripts().Select(t => t.ItemID).ToList();
            foreach (UUID item in items)
                Assert.That(_scene.ScriptEventForwarder.Begin(item, crossing), Is.True);

            (int status, string header) = await Post(group, "777");

            Assert.That(status, Is.EqualTo(200));
            Assert.That(header, Is.EqualTo("777"));
            foreach (UUID item in items)
                Assert.That(_scene.ScriptEventForwarder.IsForwarding(item), Is.False, "the script is coming back: nothing of it is sent on");
        }

        [Test]
        public void ACrossingInsideTheProcessThatComesBackEndsTheForwardingThisRegionHeldForItsScripts()
        {
            Scene other = SceneHelper.CreateFullScene(0, 1001, 1000);
            try
            {
                other.m_strictAccessControl = false;
                ((TestCommunicationsManager)other.CommsManager).Profiles.Set(_owner, 0);
                LocalInterregionComms local = new LocalInterregionComms();
                local.Init(_scene);
                local.Init(other);
                SceneObjectGroup group = ObjectWithScripts(_owner, 1);
                group.TimeReceived = Halcyon.Framework.Util.GetLongTickCount();
                other.AddNewSceneObject(group, false);
                UUID item = group.RootPart.Inventory.GetScripts().Single().ItemID;
                Assert.That(_scene.ScriptEventForwarder.Begin(item, new ScriptCrossing(_scene.RegionInfo, group.UUID, 5)), Is.True);

                bool sent = local.SendCreateObject(_scene.RegionInfo.RegionHandle, group, new List<UUID>(), true, new Vector3(1, 100, 40), false);

                Assert.That(sent, Is.True);
                Assert.That(_scene.ScriptEventForwarder.IsForwarding(item), Is.False);
            }
            finally
            {
                SceneHelper.TearDownScene(other);
            }
        }

        // ---- the sender reads it ------------------------------------------------------------------------------------------------------------------------------------

        private async Task<(RegionClient.CreateObject2Ret Ret, bool Acknowledged)> Create(string header, int status = 200)
        {
            using System.Net.Sockets.TcpListener listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task server = Task.Run(async () =>
            {
                using System.Net.Sockets.TcpClient accepted = await listener.AcceptTcpClientAsync();
                using System.Net.Sockets.NetworkStream stream = accepted.GetStream();
                byte[] buffer = new byte[65536];
                string seen = "";
                while (!seen.Contains("\r\n\r\n"))
                    seen += System.Text.Encoding.ASCII.GetString(buffer, 0, await stream.ReadAsync(buffer, 0, buffer.Length));
                string reply = "HTTP/1.1 " + status + " X\r\n" + (header != null ? ScriptForwarding.AcknowledgementHeader + ": " + header + "\r\n" : "") + "Content-Length: 4\r\nConnection: close\r\n\r\nTrue";
                byte[] bytes = System.Text.Encoding.ASCII.GetBytes(reply);
                await stream.WriteAsync(bytes, 0, bytes.Length);
                await Task.Delay(100);
            });

            RegionInfo region = new RegionInfo(1001, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1") { HttpPort = (uint)port };
            RegionClient.CreateObject2Ret ret = new RegionClient(Key).DoCreateObject2Call(region, UUID.Random(), new byte[] { 1 }, true, Vector3.Zero, false, 777, new List<UUID>(), out _, out bool acknowledged, 1.0);
            await server;
            return (ret, acknowledged);
        }

        [Test]
        public async Task TheSenderReadsTheHeaderThatNamesItsCrossingAndNothingElse()
        {
            Assert.That(await Create("777"), Is.EqualTo((RegionClient.CreateObject2Ret.Ok, true)));
            Assert.That(await Create(null), Is.EqualTo((RegionClient.CreateObject2Ret.Ok, false)), "a region of the previous minor sends none");
            Assert.That(await Create("778"), Is.EqualTo((RegionClient.CreateObject2Ret.Ok, false)), "another crossing's");
            Assert.That(await Create("nonsense"), Is.EqualTo((RegionClient.CreateObject2Ret.Ok, false)));
        }

        // ---- a crossing inside one process ---------------------------------------------------------------------------------------------------------------------------

        [Test]
        public void ACrossingBetweenTwoRegionsOfOneProcessIsAcknowledgedAndSetsTheCrossingOnTheObject()
        {
            Scene entered = SceneHelper.CreateFullScene(0, 1001, 1000);
            try
            {
                entered.m_strictAccessControl = false;
                ((TestCommunicationsManager)entered.CommsManager).Profiles.Set(_owner, 0);
                LocalInterregionComms local = new LocalInterregionComms();
                local.Init(_scene);
                local.Init(entered);
                SceneObjectGroup group = ObjectWithScripts(_owner, 2);
                group.TimeReceived = Halcyon.Framework.Util.GetLongTickCount();   // the region entered turns away an object that took too long to rez
                _scene.AddNewSceneObject(group, false);

                bool sent = local.SendCreateObject(entered.RegionInfo.RegionHandle, group, new List<UUID>(), true, new Vector3(1, 100, 40), false);

                Assert.That(sent, Is.True);
                Assert.That(group.ScriptCrossing, Is.Not.Null);
                Assert.That(group.ScriptCrossing.Forwards, Is.True);
                Assert.That(group.ScriptCrossing.Target.RegionHandle, Is.EqualTo(entered.RegionInfo.RegionHandle));
                Assert.That(entered.ScriptForwardWindows.Count, Is.EqualTo(2));
            }
            finally
            {
                SceneHelper.TearDownScene(entered);
            }
        }

        [Test]
        public void ACrossingThatFailsLeavesNoCrossingOnTheObject()
        {
            Scene entered = SceneHelper.CreateFullScene(0, 1001, 1000);
            try
            {
                LocalInterregionComms local = new LocalInterregionComms();
                local.Init(_scene);
                local.Init(entered);
                SceneObjectGroup group = ObjectWithScripts(UUID.Random(), 1);   // an owner the region entered does not know: it refuses
                _scene.AddNewSceneObject(group, false);

                bool sent = local.SendCreateObject(entered.RegionInfo.RegionHandle, group, new List<UUID>(), true, new Vector3(1, 100, 40), false);

                Assert.That(sent, Is.False);
                Assert.That(group.ScriptCrossing, Is.Null, "a failed crossing: the scripts are enabled again here, with their requests, and nothing is forwarded");
                Assert.That(entered.ScriptForwardWindows.Count, Is.EqualTo(0));
            }
            finally
            {
                SceneHelper.TearDownScene(entered);
            }
        }
    }
}
