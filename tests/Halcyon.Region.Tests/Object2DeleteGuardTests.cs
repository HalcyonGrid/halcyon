using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Handoff brief 64 stage b, item 3: <c>DELETE /object2/&lt;id&gt;/&lt;handle&gt;/</c> is the sender's way of cancelling an object whose create it gave up on. It used to remove ANY object of the region
    /// by id for a caller with the grid key, and to store any nonce for five minutes with no bound. Now it acts only on an object that came in through a create with that nonce (or, for a create that has not
    /// arrived yet, records a bounded, short-lived cancel for exactly that object and nonce), and is single use.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class Object2DeleteGuardTests
    {
        private const string Key = "key";   // what Initialize_Unittest gives the module

        private Scene _scene;
        private RESTInterregionComms _comms;
        private HttpClient _http;
        private string _origin;

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            int port = (int)((Halcyon.Framework.Servers.HttpServer.BaseHttpServer)_scene.CommsManager.HttpServer).Port;
            _origin = "http://127.0.0.1:" + port;
            _comms = new RESTInterregionComms();
            _comms.Initialize_Unittest(_scene);
            _comms.AddHTTPHandlers_Unittest();
            _http = new HttpClient();
            // The handler deserialises with the registered engine, as the simulator registers it.
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine());
            _scene.m_strictAccessControl = false;
        }

        [TearDown]
        public void TearDown()
        {
            _http.Dispose();
            SceneHelper.TearDownScene(_scene);
        }

        private SceneObjectGroup Rez()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            SceneObjectPart root = new SceneObjectPart(UUID.Random(), shape, new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "Somebody's object";
            root.OwnerID = UUID.Random();
            SceneObjectGroup group = new SceneObjectGroup(root);
            _scene.AddNewSceneObject(group, false);
            return group;
        }

        private async Task<int> Delete(UUID objectId, string nonce, string key = Key)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Delete, _origin + "/object2/" + objectId + "/" + _scene.RegionInfo.RegionHandle + "/"))
            {
                request.Headers.TryAddWithoutValidation("Authorization", Util.GenerateHttpAuthorization(key));
                if (nonce != null)
                    request.Headers.TryAddWithoutValidation("x-nonce-id", nonce);
                using (HttpResponseMessage response = await _http.SendAsync(request))
                    return (int)response.StatusCode;
            }
        }

        [Test]
        public async Task AnObjectThatNoCrossingBroughtInIsNotDeletedByAnyNonce()
        {
            SceneObjectGroup group = Rez();

            int status = await Delete(group.UUID, "123456789");

            Assert.That(status, Is.EqualTo(403));
            Assert.That(_scene.GetSceneObjectPart(group.UUID), Is.Not.Null, "the object must still be in the region");
        }

        [Test]
        public async Task ADeleteWithNoNonceDeletesNothing()
        {
            SceneObjectGroup group = Rez();

            int status = await Delete(group.UUID, null);

            Assert.That(status, Is.GreaterThanOrEqualTo(400));
            Assert.That(_scene.GetSceneObjectPart(group.UUID), Is.Not.Null);
        }

        [Test]
        public async Task ADeleteWithTheWrongKeyDeletesNothing()
        {
            SceneObjectGroup group = Rez();

            int status = await Delete(group.UUID, "5", "not-the-key");

            Assert.That(status, Is.EqualTo(401));
            Assert.That(_scene.GetSceneObjectPart(group.UUID), Is.Not.Null);
        }

        private SceneObjectGroup NewObject()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            SceneObjectPart root = new SceneObjectPart(UUID.Random(), shape, new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "A crossing object";
            root.OwnerID = UUID.Random();
            ((TestCommunicationsManager)_scene.CommsManager).Profiles.Set(root.OwnerID, 0);   // an object that crosses has an owner the grid knows (handoff brief 64 stage b, item 5)
            root.CreatorID = root.OwnerID;
            root.LocalId = 99;
            return new SceneObjectGroup(root);
        }

        private async Task<int> Create(SceneObjectGroup group, string nonce)
        {
            var engine = ProviderRegistry.Instance.Get<ISerializationEngine>();
            byte[] sog = engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.SerializePhysicsShapes);
            using (MemoryStream body = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(body, new ObjectPostMessage { Sog = sog, Pos = new Vector3(100, 100, 40), NumAvatars = 0, Avatars = new Guid[0] });
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, _origin + "/object2/" + group.UUID + "/" + _scene.RegionInfo.RegionHandle + "/"))
                {
                    request.Headers.TryAddWithoutValidation("Authorization", Util.GenerateHttpAuthorization(Key));
                    request.Headers.TryAddWithoutValidation("x-nonce-id", nonce);
                    request.Content = new ByteArrayContent(body.ToArray());
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                    using (HttpResponseMessage response = await _http.SendAsync(request))
                        return (int)response.StatusCode;
                }
            }
        }

        [Test]
        public async Task ACreateThenADeleteWithTheSameNonceRemovesTheObjectAndNothingElse()
        {
            SceneObjectGroup bystander = Rez();
            SceneObjectGroup crossing = NewObject();

            Assert.That(await Create(crossing, "777"), Is.EqualTo(200));
            Assert.That(_scene.GetSceneObjectPart(crossing.UUID), Is.Not.Null, "the crossing object is in the region");

            Assert.That(await Delete(bystander.UUID, "777"), Is.EqualTo(403), "the nonce belongs to the crossing object, not to the bystander");
            Assert.That(_scene.GetSceneObjectPart(bystander.UUID), Is.Not.Null);

            Assert.That(await Delete(crossing.UUID, "777"), Is.EqualTo(200));
            Assert.That(_scene.GetSceneObjectPart(crossing.UUID), Is.Null, "the cancelled crossing object is gone");

            Assert.That(await Delete(crossing.UUID, "777"), Is.EqualTo(404).Or.EqualTo(403), "single use: nothing is left to delete");
        }

        [Test]
        public async Task ACancelThatArrivesBeforeTheCreateStopsTheCreate()
        {
            SceneObjectGroup crossing = NewObject();

            Assert.That(await Delete(crossing.UUID, "888"), Is.EqualTo(404), "recorded for a create that has not come");
            Assert.That(await Create(crossing, "888"), Is.EqualTo(204), "the late create is refused");
            Assert.That(_scene.GetSceneObjectPart(crossing.UUID), Is.Null);
        }

        [Test]
        public async Task ACancelRecordedForOneObjectDoesNotStopACreateOfAnother()
        {
            SceneObjectGroup first = NewObject();
            SceneObjectGroup second = NewObject();

            Assert.That(await Delete(first.UUID, "999"), Is.EqualTo(404));
            Assert.That(await Create(second, "999"), Is.EqualTo(200), "another object with the same nonce is not the cancelled one");
        }

        [Test]
        public async Task AFloodOfDeletesWithInventedNonceIdsNeverGrowsTheStoreAndDeletesNothing()
        {
            SceneObjectGroup bystander = Rez();
            for (int i = 1; i <= PendingCrossingStore.Capacity * 3; i++)
                await Delete(UUID.Random(), i.ToString());

            Assert.That(_comms.PendingCrossings.Count, Is.LessThanOrEqualTo(PendingCrossingStore.Capacity));
            Assert.That(_scene.GetSceneObjectPart(bystander.UUID), Is.Not.Null);
        }
    }
}
