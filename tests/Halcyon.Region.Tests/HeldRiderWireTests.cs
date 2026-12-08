using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Clients;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Region.Data.Thoosa.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using ProtoBuf;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A held rider on the wire (ADR 0048 point 3, ADR 0047 point 3; A8 stage 2): the vehicle's <c>ObjectPostMessage</c> field 6 and the <c>X-Halcyon-Held-Riders</c> header. A region of the previous minor ignores the field and sends
    /// no header, which reads as "none taken"; the sender never takes more than it sent.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class HeldRiderWireTests
    {
        private const string Key = "key";
        private static readonly UUID Rider = new UUID("00000000-0000-4000-8000-0000000000a1");

        private static HeldRiderEntry Entry(UUID? agent = null, int messages = 2)
        {
            UUID id = agent ?? Rider;
            AgentData state = ControlsTestKit.CrossingUpdate(id, 0x3E8000003E7, 6, AgentLocomotionFlags.Crossing, controlFlags: 3);
            state.SatOnGroup = UUID.Random();
            state.SatOnPrim = UUID.Random();
            state.SatOnPrimOffset = new Vector3(0f, 0f, 0.5f);
            HeldRiderEntry entry = new HeldRiderEntry
            {
                AgentId = id, SessionId = state.SessionID, SeatPart = state.SatOnPrim, State = state,
                Circuit = new AgentCircuitData { AgentID = id, SessionID = state.SessionID, SecureSessionID = UUID.Random(), CircuitCode = 77, CapsPath = "caps-new", FirstName = "Held", LastName = "Rider", ClientVersion = "Firestorm" },
                TimeLeft = TimeSpan.FromMilliseconds(12_345.5),
            };
            for (int i = 0; i < messages; i++)
                entry.Messages.Add(new GridInstantMessage { fromAgentID = UUID.Random().Guid, fromAgentName = "A Friend", toAgentID = id.Guid, dialog = 0, message = "hello " + i, Position = new Vector3(1f, 2f, 3f), timestamp = 99 });
            return entry;
        }

        private static byte[] Serialized(object message)
        {
            using MemoryStream body = new MemoryStream();
            ProtoBuf.Serializer.Serialize(body, message);
            return body.ToArray();
        }

        /// <summary>What a region of the previous minor knows of the object's message: fields 1 to 5.</summary>
        [ProtoContract]
        private class PreviousMinorObjectPostMessage
        {
            [ProtoMember(1)] public byte[] Sog;
            [ProtoMember(2)] public Vector3? Pos;
            [ProtoMember(3)] public int NumAvatars;
            [ProtoMember(4)] public Guid[] Avatars;
            [ProtoMember(5)] public double? SuspendedMilliseconds;
        }

        private static HeldRiderEntry StandingEntry()
        {
            HeldRiderEntry entry = Entry();
            entry.SeatPart = UUID.Zero;
            entry.State.SatOnGroup = UUID.Zero;
            entry.State.SatOnPrim = UUID.Zero;
            return entry;
        }

        /// <summary>What a region of this minor before the first-region field knows of a held rider message: fields 1 to 7.</summary>
        [ProtoContract]
        private class HeldRiderMessageBeforeTheFirstRegion
        {
            [ProtoMember(1)] public Guid AgentId;
            [ProtoMember(2)] public Guid SessionId;
            [ProtoMember(3)] public Guid SeatPart;
            [ProtoMember(6)] public double TimeLeftMilliseconds;
        }

        [Test]
        public void AnEntryThatClaimsMoreThanThirtySecondsIsReadAsThirtyAtMostWhateverCarriesIt()
        {
            HeldRiderEntry sent = Entry();
            sent.TimeLeft = TimeSpan.FromMinutes(10);

            HeldRiderEntry got = HeldRiderEntry.FromMessage(ProtoBuf.Serializer.Deserialize<HeldRiderMessage>(new MemoryStream(Serialized(sent.ToMessage()))));

            Assert.That(got.Remaining(), Is.LessThanOrEqualTo(TimeSpan.FromSeconds(30)), "a vehicle's rider entry, as an avatar on foot's, is never held longer than the 30 s");
        }

        [Test]
        public void TheFirstRegionIsAnOptionalVarintAtFieldEightAndAbsentIsZero()
        {
            byte[] bytes = Serialized(new HeldRiderMessage { FirstRegion = 300 });
            Assert.That(bytes, Is.EqualTo(new byte[] { 0x40, 0xAC, 0x02 }), "field 8, wire type 0 (a varint), 300");
            Assert.That(Serialized(new HeldRiderMessage { FirstRegion = 0 }), Is.Empty, "0 is not written: the previous build's message and this one with no field are the same bytes");
            Assert.That(ProtoBuf.Serializer.Deserialize<HeldRiderMessage>(new MemoryStream(new byte[0])).FirstRegion, Is.EqualTo(0UL));
        }

        [Test]
        public void TheFirstRegionSurvivesTheWireInsideTheVehiclesMessageAndInTheStandaloneEntry()
        {
            HeldRiderEntry sent = Entry();
            sent.FirstRegion = 0x3E8000003E7UL;
            ObjectPostMessage message = new ObjectPostMessage { Sog = new byte[] { 1 }, NumAvatars = 0, Avatars = new Guid[0], HeldRiders = new List<HeldRiderMessage> { sent.ToMessage() } };

            ObjectPostMessage read = ProtoBuf.Serializer.Deserialize<ObjectPostMessage>(new MemoryStream(Serialized(message)));
            HeldRiderEntry got = HeldRiderEntry.FromMessage(read.HeldRiders.Single());
            HeldRiderEntry alone = HeldRiderEntry.FromMessage(ProtoBuf.Serializer.Deserialize<HeldRiderMessage>(new MemoryStream(Serialized(StandingWith(0x3E8000003E7UL).ToMessage()))), standing: true);

            Assert.That(got.FirstRegion, Is.EqualTo(0x3E8000003E7UL));
            Assert.That(alone.FirstRegion, Is.EqualTo(0x3E8000003E7UL));
            Assert.That(HeldRiderEntry.FromMessage(ProtoBuf.Serializer.Deserialize<HeldRiderMessage>(new MemoryStream(Serialized(Entry().ToMessage())))).FirstRegion, Is.EqualTo(0UL), "an entry that does not carry it: not known");
        }

        private static HeldRiderEntry StandingWith(ulong firstRegion)
        {
            HeldRiderEntry entry = StandingEntry();
            entry.FirstRegion = firstRegion;
            return entry;
        }

        [Test]
        public void AReaderThatDoesNotKnowTheFieldSkipsItAndTheVehiclesMessageOfThePreviousMinorNeverReadsTheEntryAtAll()
        {
            HeldRiderEntry sent = Entry();
            sent.FirstRegion = 777;

            HeldRiderMessageBeforeTheFirstRegion before = ProtoBuf.Serializer.Deserialize<HeldRiderMessageBeforeTheFirstRegion>(new MemoryStream(Serialized(sent.ToMessage())));
            Assert.That(before.AgentId, Is.EqualTo(sent.AgentId.Guid), "what it knows is read as before");
            Assert.That(before.TimeLeftMilliseconds, Is.GreaterThan(0.0));

            ObjectPostMessage message = new ObjectPostMessage { Sog = new byte[] { 1, 2 }, NumAvatars = 0, Avatars = new Guid[0], HeldRiders = new List<HeldRiderMessage> { sent.ToMessage() } };
            PreviousMinorObjectPostMessage old = ProtoBuf.Serializer.Deserialize<PreviousMinorObjectPostMessage>(new MemoryStream(Serialized(message)));
            Assert.That(old.Sog, Is.EqualTo(new byte[] { 1, 2 }), "the previous minor skips the held riders field, and the new field inside it with it");
        }

        [Test]
        public void TheEntryOfAnAvatarOnFootHasNoSeatAndIsTheSameMessageAsARidersWithTheSeatLeftEmpty()
        {
            HeldRiderMessage onFoot = StandingEntry().ToMessage();

            HeldRiderEntry got = HeldRiderEntry.FromMessage(ProtoBuf.Serializer.Deserialize<HeldRiderMessage>(new MemoryStream(Serialized(onFoot))), standing: true);

            Assert.That(got, Is.Not.Null);
            Assert.That(got.SeatPart, Is.EqualTo(UUID.Zero));
            Assert.That(got.AgentId, Is.EqualTo(Rider));
            Assert.That(got.State.AuthorityEpoch, Is.EqualTo(6u));
            Assert.That(got.State.AuthorityChain, Is.EqualTo(ControlsTestKit.Chain));
            Assert.That(got.State.SatOnGroup, Is.EqualTo(UUID.Zero));
            Assert.That(got.Circuit.CapsPath, Is.EqualTo("caps-new"));
            Assert.That(got.Remaining(), Is.GreaterThan(TimeSpan.FromSeconds(11)).And.LessThanOrEqualTo(TimeSpan.FromMilliseconds(12_346)));
            Assert.That(got.Messages, Has.Count.EqualTo(2));
        }

        [Test]
        public void AnEntryWithNoSeatIsTakenOnlyWhereTheCallerSaysTheAvatarIsOnFootSoAVehiclesMessageNeverCarriesOne()
        {
            HeldRiderMessage onFoot = StandingEntry().ToMessage();

            Assert.That(HeldRiderEntry.FromMessage(onFoot), Is.Null, "a vehicle's message: a rider has a seat");
            Assert.That(HeldRiderEntry.FromMessage(onFoot, standing: true), Is.Not.Null);
            HeldRiderMessage noAgent = StandingEntry().ToMessage();
            noAgent.AgentId = Guid.Empty;
            Assert.That(HeldRiderEntry.FromMessage(noAgent, standing: true), Is.Null, "an agent is always named");
        }

        [Test]
        public void ARegionOfThePreviousMinorNeverSeesTheEntryOfAnAvatarOnFootBecauseItIsSentOnTheRouteItDoesNotHave()
        {
            // the previous minor has no POST /agent2/<agent>/<handle>/held: its method for /agent2/ is PUT, GET and DELETE, so a POST is an unknown route (404), and the body is never sent (Expect: 100-continue)
            Assert.That(AuthorityEpoch.HeldAction, Is.EqualTo("held"));
            Assert.That(new HeldAvatarReply { Status = 404 }.HasNoRoute, Is.True);
            Assert.That(new HeldAvatarReply { Status = 404 }.Taken, Is.False);
        }

        [Test]
        public void AHeldRiderEntrySurvivesTheWireWithItsStateItsCircuitItsTimeLeftAndItsMessages()
        {
            HeldRiderEntry sent = Entry();
            ObjectPostMessage message = new ObjectPostMessage { Sog = new byte[] { 1, 2 }, NumAvatars = 0, Avatars = new Guid[0], HeldRiders = new List<HeldRiderMessage> { sent.ToMessage() } };

            ObjectPostMessage read = ProtoBuf.Serializer.Deserialize<ObjectPostMessage>(new MemoryStream(Serialized(message)));
            HeldRiderEntry got = HeldRiderEntry.FromMessage(read.HeldRiders.Single());

            Assert.That(got.AgentId, Is.EqualTo(sent.AgentId));
            Assert.That(got.SessionId, Is.EqualTo(sent.SessionId));
            Assert.That(got.SeatPart, Is.EqualTo(sent.SeatPart));
            Assert.That(got.State.AuthorityEpoch, Is.EqualTo(6u), "the next epoch of the rider's chain");
            Assert.That(got.State.AuthorityChain, Is.EqualTo(sent.State.AuthorityChain));
            Assert.That(got.State.RegionHandle, Is.EqualTo(sent.State.RegionHandle), "the sender");
            Assert.That(got.State.ControlFlags, Is.EqualTo(3u));
            Assert.That(got.Circuit.CircuitCode, Is.EqualTo(77u));
            Assert.That(got.Circuit.CapsPath, Is.EqualTo("caps-new"), "the new capability path the sender chose");
            Assert.That(got.Circuit.SecureSessionID, Is.EqualTo(sent.Circuit.SecureSessionID));
            // a duration, not a clock; and what the entry has been on its way (here: the few milliseconds of this test) is no longer left
            Assert.That(got.TimeLeft.TotalMilliseconds, Is.LessThanOrEqualTo(12_345.5).And.GreaterThan(12_345.5 - 2_000), "a duration: no clock has to agree");
            Assert.That(got.Messages.Select(m => m.message), Is.EqualTo(new[] { "hello 0", "hello 1" }));
            Assert.That(got.Messages[0].Position, Is.EqualTo(new Vector3(1f, 2f, 3f)));
        }

        [Test]
        public void TheTimeAnEntryHasBeenOnItsWayIsNotLeftWhenItIsWrittenOrTaken()
        {
            HeldRiderEntry entry = Entry();
            entry.TimeLeft = TimeSpan.FromSeconds(10);
            entry.MeasuredAt = System.Diagnostics.Stopwatch.GetTimestamp() - 3 * System.Diagnostics.Stopwatch.Frequency;   // measured 3 s ago

            Assert.That(entry.ToMessage().TimeLeftMilliseconds, Is.EqualTo(7_000).Within(500), "what the entry spent on its way is subtracted when it is written");
            Assert.That(entry.Remaining().TotalMilliseconds, Is.EqualTo(7_000).Within(500));

            entry.MeasuredAt = System.Diagnostics.Stopwatch.GetTimestamp() - 30 * System.Diagnostics.Stopwatch.Frequency;
            Assert.That(entry.Remaining(), Is.EqualTo(TimeSpan.Zero), "never below zero: an entry whose time went on its way is refused");
            Assert.That(entry.ToMessage().TimeLeftMilliseconds, Is.EqualTo(0));
        }

        [Test]
        public void AnObjectMessageWithHeldRidersIsReadByAReaderOfThePreviousMinorAsTheObjectAloneWithNoRidersToWaitFor()
        {
            ObjectPostMessage message = new ObjectPostMessage { Sog = new byte[] { 9 }, NumAvatars = 0, Avatars = new Guid[0], SuspendedMilliseconds = 4.5, HeldRiders = new List<HeldRiderMessage> { Entry().ToMessage() } };

            PreviousMinorObjectPostMessage old = ProtoBuf.Serializer.Deserialize<PreviousMinorObjectPostMessage>(new MemoryStream(Serialized(message)));

            Assert.That(old.Sog, Is.EqualTo(new byte[] { 9 }));
            Assert.That(old.NumAvatars, Is.EqualTo(0));
            Assert.That(old.Avatars?.Length ?? 0, Is.EqualTo(0), "the held rider is not in the list, so a region that ignores field 6 waits for nobody");
            Assert.That(old.SuspendedMilliseconds, Is.EqualTo(4.5));
        }

        [Test]
        public void AMessageFromTheSenderWithNoHeldRidersIsTheBytesOfTheMessageBefore()
        {
            ObjectPostMessage message = new ObjectPostMessage { Sog = new byte[] { 9 }, NumAvatars = 1, Avatars = new[] { Guid.NewGuid() }, SuspendedMilliseconds = 4.5 };
            PreviousMinorObjectPostMessage old = new PreviousMinorObjectPostMessage { Sog = message.Sog, NumAvatars = 1, Avatars = message.Avatars, SuspendedMilliseconds = 4.5 };

            Assert.That(Serialized(message), Is.EqualTo(Serialized(old)), "field 6 is absent when there is nothing in it");
        }

        // ---- the sender -----------------------------------------------------------------------------------------------------------------------------------

        private static async Task<(RegionClient.CreateObject2Ret Ret, HeldRiderCarriage Carriage, ObjectPostMessage Sent)> Create(string header, params HeldRiderEntry[] entries)
        {
            using System.Net.Sockets.TcpListener listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            byte[] received = null;
            Task server = Task.Run(async () =>
            {
                using System.Net.Sockets.TcpClient accepted = await listener.AcceptTcpClientAsync();
                using System.Net.Sockets.NetworkStream stream = accepted.GetStream();
                MemoryStream all = new MemoryStream();
                byte[] buffer = new byte[65536];
                int headerEnd = -1;
                int contentLength = 0;
                while (true)
                {
                    int n = await stream.ReadAsync(buffer, 0, buffer.Length);
                    if (n <= 0)
                        break;
                    all.Write(buffer, 0, n);
                    string seen = System.Text.Encoding.ASCII.GetString(all.ToArray());
                    headerEnd = seen.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (headerEnd >= 0)
                    {
                        int at = seen.IndexOf("Content-Length:", StringComparison.OrdinalIgnoreCase);
                        contentLength = at >= 0 ? int.Parse(seen.Substring(at + 15, seen.IndexOf("\r\n", at, StringComparison.Ordinal) - at - 15).Trim()) : 0;
                        if (all.Length >= headerEnd + 4 + contentLength)
                            break;
                    }
                }
                received = all.ToArray().Skip(headerEnd + 4).ToArray();
                string reply = "HTTP/1.1 200 X\r\n" + (header != null ? HeldRiderWire.ConfirmationHeader + ": " + header + "\r\n" : "") + (_pathsToSay != null ? HeldRiderWire.PathsHeader + ": " + _pathsToSay + "\r\n" : "") + "Content-Length: 4\r\nConnection: close\r\n\r\nTrue";
                byte[] bytes = System.Text.Encoding.ASCII.GetBytes(reply);
                await stream.WriteAsync(bytes, 0, bytes.Length);
                await Task.Delay(100);
            });

            HeldRiderCarriage carriage = new HeldRiderCarriage();
            carriage.Entries.AddRange(entries);
            RegionInfo region = new RegionInfo(1001, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1") { HttpPort = (uint)port };
            RegionClient.CreateObject2Ret ret = new RegionClient(Key).DoCreateObject2Call(region, UUID.Random(), new byte[] { 1 }, true, Vector3.Zero, false, 777, new List<UUID>(), out _, out _, 1.0, carriage);
            await server;
            ObjectPostMessage sent = ProtoBuf.Serializer.Deserialize<ObjectPostMessage>(new MemoryStream(received));
            return (ret, carriage, sent);
        }

        /// <summary>What the stand-in region says in <see cref="HeldRiderWire.PathsHeader"/> (null: nothing).</summary>
        private static string _pathsToSay;

        /// <summary>The paths header of the last answer <see cref="Post"/> read.</summary>
        private string _pathsHeaderRead;

        [Test]
        public async Task TheSenderReadsTheCapabilityPathTheRegionEnteredRegisteredForATakenRiderAndNothingThatIsNotOne()
        {
            UUID other = UUID.Random();
            _pathsToSay = Rider + "=caps-the-holders-own," + other + "=caps-for-nobody-sent";
            (_, HeldRiderCarriage carriage, _) = await Create(Rider.ToString(), Entry());
            Assert.That(carriage.Paths, Is.EquivalentTo(new Dictionary<UUID, string> { { Rider, "caps-the-holders-own" } }), "the path of a rider that was taken, and none for one that was not sent");

            _pathsToSay = Rider + "=../../etc,";
            (_, carriage, _) = await Create(Rider.ToString(), Entry());
            Assert.That(carriage.Paths, Is.Empty, "a path that is not made of what a capability path has never reaches a viewer");

            _pathsToSay = Rider + "=caps-not-taken";
            (_, carriage, _) = await Create(null, Entry());
            Assert.That(carriage.Paths, Is.Empty, "no path for an entry that was not taken");

            _pathsToSay = null;
            (_, carriage, _) = await Create(Rider.ToString(), Entry());
            Assert.That(carriage.Taken, Is.EquivalentTo(new[] { Rider }));
            Assert.That(carriage.Paths, Is.Empty, "a region that sends no header: the path of the entry stands");
        }

        [Test]
        public async Task TheSenderPutsTheHeldRidersInField6AndNotInTheAvatarsList()
        {
            (_, HeldRiderCarriage carriage, ObjectPostMessage sent) = await Create(null, Entry());

            Assert.That(sent.HeldRiders, Has.Count.EqualTo(1));
            Assert.That(sent.HeldRiders[0].AgentId, Is.EqualTo(Rider.Guid));
            Assert.That(sent.Avatars?.Length ?? 0, Is.EqualTo(0));
            Assert.That(sent.NumAvatars, Is.EqualTo(0));
        }

        [Test]
        public async Task TheSenderReadsTheEntriesTheRegionEnteredSaysItTookAndNothingMore()
        {
            UUID other = UUID.Random();
            (_, HeldRiderCarriage carriage, _) = await Create(Rider + "," + other, Entry());
            Assert.That(carriage.Taken, Is.EquivalentTo(new[] { Rider }), "an agent that was not sent is never taken");

            (_, carriage, _) = await Create(null, Entry());
            Assert.That(carriage.Taken, Is.Empty, "a region of the previous minor sends no header: no entry was taken");

            (_, carriage, _) = await Create("not an id, " + Rider, Entry());
            Assert.That(carriage.Taken, Is.EquivalentTo(new[] { Rider }), "a part that is not an id is skipped");
        }

        [Test]
        public async Task ACrossingWithNoHeldRidersSendsNoFieldAndReadsNoHeader()
        {
            (_, HeldRiderCarriage carriage, ObjectPostMessage sent) = await Create(Rider.ToString());

            Assert.That(sent.HeldRiders, Is.Null.Or.Empty);
            Assert.That(carriage.Taken, Is.Empty);
        }

        // ---- the receiver ---------------------------------------------------------------------------------------------------------------------------------

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        private Scene _scene;
        private TestCommunicationsManager _comm;
        private HttpClient _http;
        private string _origin;
        private UUID _owner;

        private void StartTheRegion()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _comm = (TestCommunicationsManager)_scene.CommsManager;
            _origin = "http://127.0.0.1:" + (int)((BaseHttpServer)_scene.CommsManager.HttpServer).Port;
            RESTInterregionComms comms = new RESTInterregionComms();
            comms.Initialize_Unittest(_scene);
            comms.AddHTTPHandlers_Unittest();
            _http = new HttpClient();
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine());
            _scene.m_strictAccessControl = false;
            _owner = UUID.Random();
            _comm.Profiles.Set(_owner, 0);
        }

        [TearDown]
        public void TearDown()
        {
            _pathsToSay = null;
            _http?.Dispose();
            if (_scene != null)
                SceneHelper.TearDownScene(_scene);
        }

        private async Task<(int Status, string Header)> Post(HeldRiderEntry entry)
        {
            SceneObjectPart root = new SceneObjectPart(_owner, PrimitiveBaseShape.CreateBox(), new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "A vehicle", OwnerID = _owner, CreatorID = _owner, LocalId = 99 };
            SceneObjectGroup group = new SceneObjectGroup(root);
            entry.SeatPart = root.UUID;
            entry.State.SatOnGroup = group.UUID;
            entry.State.SatOnPrim = root.UUID;
            byte[] sog;
            using (MemoryStream ms = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(ms, SceneObjectGroupSnapshot.FromSceneObjectGroup(group, SerializationFlags.SerializePhysicsShapes));
                sog = ms.ToArray();
            }

            byte[] body = Serialized(new ObjectPostMessage { Sog = sog, Pos = new Vector3(100, 100, 40), NumAvatars = 0, Avatars = new Guid[0], HeldRiders = new List<HeldRiderMessage> { entry.ToMessage() } });
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, _origin + "/object2/" + group.UUID + "/" + _scene.RegionInfo.RegionHandle + "/"))
            {
                request.Headers.TryAddWithoutValidation("Authorization", Util.GenerateHttpAuthorization("key"));
                request.Headers.TryAddWithoutValidation("x-nonce-id", "5150");
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                using (HttpResponseMessage response = await _http.SendAsync(request))
                {
                    _pathsHeaderRead = response.Headers.TryGetValues(HeldRiderWire.PathsHeader, out IEnumerable<string> paths) ? string.Join(",", paths) : null;
                    return ((int)response.StatusCode, response.Headers.TryGetValues(HeldRiderWire.ConfirmationHeader, out IEnumerable<string> values) ? string.Join(",", values) : null);
                }
            }
        }

        [Test]
        public async Task ARegionThatTakesTheEntryNamesItsAgentInTheAnswersHeader()
        {
            StartTheRegion();
            _scene.HeldPresenceFactory = (entry, standIn) =>
            {
                ScenePresence presence = new ScenePresence(_scene, 256f, standIn) { UUID = entry.AgentId, LocalId = 4242, IsChildAgent = true };
                typeof(ScenePresence).GetField("m_sceneView", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .SetValue(presence, new Halcyon.Region.CoreModules.Agent.SceneView.SceneView(presence, false));
                typeof(ScenePresence).GetField("m_connection", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .SetValue(presence, new Halcyon.Region.Framework.Connection.AvatarConnection(entry.Circuit, Halcyon.Region.Framework.Connection.EstablishedBy.ChildAgent));
                _scene.SceneContents.AddScenePresence(presence);
                return presence;
            };

            (int status, string header) = await Post(Entry());

            Assert.That(status, Is.EqualTo(200));
            Assert.That(header, Is.EqualTo(Rider.ToString()));
            Assert.That(_pathsHeaderRead, Is.EqualTo(Rider + "=caps-new"), "the path this region registered for the viewer: the entry's here, as it made the presence");
            Assert.That(_scene.GetScenePresence(Rider)?.IsHeld, Is.True);
        }

        [Test]
        public async Task ARegionThatTakesNoEntryAnswersTheObjectAloneWithNoHeader()
        {
            StartTheRegion();
            _scene.HeldPresenceFactory = (entry, standIn) => null;

            (int status, string header) = await Post(Entry());

            Assert.That(status, Is.EqualTo(200), "the vehicle is taken all the same");
            Assert.That(header, Is.Null);
        }
    }
}
