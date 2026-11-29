using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Region.Data.Thoosa.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

using System.Diagnostics;
using System.Linq;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Linkset data on a crossing (handoff brief 105 batch S2-1, ADR scripting/0003 point 11): the store travels in the <c>/object2/</c> body (Thoosa group member 5) and in each attachment of an
    /// <c>/agent2/</c> body, as bytes, and the region entered checks and installs it before the object starts; a damaged store drops only the store. No crossing behaviour changes beyond carrying the
    /// bytes. The sizes and the bounds are in <see cref="InterregionBodySizeTests"/>; the times below are reported, with a generous ceiling.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class LinksetDataCrossingTests
    {
        private const string Key = "key";

        private Scene _scene;
        private RESTInterregionComms _comms;
        private HttpClient _http;
        private string _origin;
        private TestCommunicationsManager _comm;
        private int _nonce;

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _comm = (TestCommunicationsManager)_scene.CommsManager;
            int port = (int)((Halcyon.Framework.Servers.HttpServer.BaseHttpServer)_scene.CommsManager.HttpServer).Port;
            _origin = "http://127.0.0.1:" + port;
            _comms = new RESTInterregionComms();
            _comms.Initialize_Unittest(_scene);
            _comms.AddHTTPHandlers_Unittest();
            _http = new HttpClient();
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine());
            _scene.m_strictAccessControl = false;   // the owner checks below must hold with strict access control OFF
        }

        [TearDown]
        public void TearDown()
        {
            _http.Dispose();
            SceneHelper.TearDownScene(_scene);
        }

        private SceneObjectGroup NewObject(UUID owner, int children = 0)
        {
            SceneObjectPart root = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "A crossing object";
            root.OwnerID = owner;
            root.CreatorID = owner;
            root.LocalId = 99;
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 0; i < children; i++)
            {
                SceneObjectPart child = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(100, 100, 41), Quaternion.Identity, Vector3.Zero, false);
                child.OwnerID = owner;
                child.LocalId = (uint)(100 + i);
                group.AddPart(child);
            }
            return group;
        }

        private async Task<int> Create(SceneObjectGroup group, Action<SceneObjectGroupSnapshot> tamper = null)
        {
            SceneObjectGroupSnapshot snapshot = SceneObjectGroupSnapshot.FromSceneObjectGroup(group, SerializationFlags.SerializePhysicsShapes);
            tamper?.Invoke(snapshot);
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
                    request.Headers.TryAddWithoutValidation("x-nonce-id", (++_nonce + 5000).ToString());
                    request.Content = new ByteArrayContent(body.ToArray());
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                    using (HttpResponseMessage response = await _http.SendAsync(request))
                        return (int)response.StatusCode;
                }
            }
        }

        private static void FillStore(SceneObjectGroup group)
        {
            group.LinksetData.Write("big", new string('x', 131072 - 3), out _);
            Assert.That(group.LinksetData.Available, Is.EqualTo(0), "the setup: a full store");
        }

        [Test]
        public async Task AnObjectWithAFullStoreCrossesAndTheBytesArriveEqual()
        {
            UUID owner = UUID.Random();
            _comm.Profiles.Set(owner, 0);
            SceneObjectGroup group = NewObject(owner, 2);
            FillStore(group);
            byte[] sent = group.LinksetData.ToBytes();

            Assert.That(await Create(group), Is.EqualTo(200));

            SceneObjectPart part = _scene.GetSceneObjectPart(group.UUID);
            Assert.That(part, Is.Not.Null);
            Assert.That(part.ParentGroup.LinksetData.ToBytes(), Is.EqualTo(sent));
            Assert.That(part.ParentGroup.LinksetData.Available, Is.EqualTo(0));
            Assert.That(sent.Length, Is.LessThanOrEqualTo(LinksetData.MaxEncodedBytes));
        }

        [Test]
        public async Task AProtectedPairCrossesWithItsCheckSoItsPassPhraseStillOpensIt()
        {
            UUID owner = UUID.Random();
            _comm.Profiles.Set(owner, 0);
            SceneObjectGroup group = NewObject(owner);
            group.LinksetData.WriteProtected("secret", "value", "pw", out _);

            Assert.That(await Create(group), Is.EqualTo(200));

            LinksetData arrived = _scene.GetSceneObjectPart(group.UUID).ParentGroup.LinksetData;
            Assert.That(arrived.ReadProtected("secret", "pw"), Is.EqualTo("value"));
            Assert.That(arrived.ReadProtected("secret", "other"), Is.EqualTo(string.Empty));
        }

        [Test]
        public async Task ACorruptStoreIsDroppedAndTheObjectStillStartsWithAnEmptyStore()
        {
            UUID owner = UUID.Random();
            _comm.Profiles.Set(owner, 0);
            SceneObjectGroup group = NewObject(owner, 1);
            group.LinksetData.Write("k", "v", out _);

            Assert.That(await Create(group, snapshot => snapshot.LinksetData = new byte[] { 1, 0x80, 0x00, 0x01, 0x02 }), Is.EqualTo(200));

            SceneObjectPart part = _scene.GetSceneObjectPart(group.UUID);
            Assert.That(part, Is.Not.Null, "the object is rezzed");
            Assert.That(part.ParentGroup.LinksetData.IsEmpty, Is.True);
            Assert.That(part.ParentGroup.GetParts().Count, Is.EqualTo(2));
        }

        // ---- an avatar's attachments, in the /agent2/ body

        [Test]
        public void EachAttachmentOfAnAgentBodyCarriesItsStoreAndAFullOutfitStillReadsBack()
        {
            Halcyon.Region.Data.Thoosa.Engines.SerializationEngine engine = new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine();
            List<byte[]> stores = new List<byte[]>();
            List<byte[]> attachments = new List<byte[]>();
            for (int i = 0; i < 10; i++)
            {
                SceneObjectGroup attachment = NewObject(UUID.Random(), 1);
                if (i % 2 == 0)
                    FillStore(attachment);
                stores.Add(attachment.LinksetData.ToBytes());
                attachments.Add(engine.SceneObjectSerializer.SerializeGroupToBytes(attachment, SerializationFlags.FromCrossing | SerializationFlags.StopScripts));
            }
            AgentData data = new AgentData
            {
                AgentID = UUID.Random(), SessionID = UUID.Random(), Appearance = new AvatarAppearance(UUID.Random()), Groups = new AgentGroupData[0], Anims = new Halcyon.Framework.Animation[0],
                AgentPrefs = new AgentPreferencesData(), Throttles = new byte[28], CallbackURI = "http://sim.example.org:9000/agent/", SerializedAttachments = attachments, RemoteAgents = new List<RemotePresenceInfo>(),
            };

            MemoryStream body = new MemoryStream();
            ProtoBuf.Serializer.Serialize(body, AgentPutMessage.FromAgentData(data));
            AgentPutMessage arrived = ProtoBuf.Serializer.Deserialize<AgentPutMessage>(new MemoryStream(body.ToArray()));

            Assert.That(arrived.SerializedAttachments, Has.Count.EqualTo(10));
            for (int i = 0; i < 10; i++)
            {
                SceneObjectGroup read = engine.SceneObjectSerializer.DeserializeGroupFromBytes(arrived.SerializedAttachments[i], RemoteObjectRules.MaxParts);
                Assert.That(read.LinksetData.ToBytes(), Is.EqualTo(stores[i]), "attachment " + i);
            }
        }

        // ---- what a full store costs on the send and the receive side (reported; the ceilings are generous)

        [Test]
        public void TheCostOfAFullStoreOnTheCrossingPathIsReported()
        {
            Halcyon.Region.Data.Thoosa.Engines.SerializationEngine engine = new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine();
            SceneObjectGroup group = NewObject(UUID.Random(), 3);
            FillStore(group);
            for (int i = 0; i < 20; i++) engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.FromCrossing);   // warm up

            const int Runs = 200;
            Stopwatch copy = Stopwatch.StartNew();
            for (int i = 0; i < Runs; i++) group.LinksetData.ToBytes();
            copy.Stop();

            byte[] withStore = null;
            Stopwatch serialize = Stopwatch.StartNew();
            for (int i = 0; i < Runs; i++) withStore = engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.FromCrossing);
            serialize.Stop();
            group.LinksetData.Reset();
            byte[] without = engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.FromCrossing);

            Stopwatch read = Stopwatch.StartNew();
            for (int i = 0; i < Runs; i++) engine.SceneObjectSerializer.DeserializeGroupFromBytes(withStore, RemoteObjectRules.MaxParts);
            read.Stop();

            double copyMs = copy.Elapsed.TotalMilliseconds / Runs, serializeMs = serialize.Elapsed.TotalMilliseconds / Runs, readMs = read.Elapsed.TotalMilliseconds / Runs;
            TestContext.Out.WriteLine("[linkset data crossing] full store: {0:N0} bytes on the wire; copy under the lock {1:F3} ms; serialize the group with it {2:F3} ms; read and check it {3:F3} ms",
                withStore.Length - without.Length, copyMs, serializeMs, readMs);

            Assert.That(withStore.Length - without.Length, Is.LessThan(LinksetData.MaxEncodedBytes + 16), "the store's bytes and a few of framing");
            Assert.That(copyMs, Is.LessThan(5.0));
            Assert.That(readMs, Is.LessThan(50.0));
        }
    }
}
