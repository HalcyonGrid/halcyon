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

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Handoff brief 64 stage b, item 5: what arrives in an <c>/object2/</c> create is not believed. Its size in parts is bounded before it is built, the bytecode it carries is dropped (the script is
    /// compiled again from its asset: Phlox has no verifier, and a bytecode that runs is code), and the owner must be an account the grid knows (or the group the object is deeded to), whether or not the
    /// region runs strict access control.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class RemoteObjectTests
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

        [Test]
        public async Task AnObjectOfAKnownOwnerIsRezzed()
        {
            UUID owner = UUID.Random();
            _comm.Profiles.Set(owner, 0);
            SceneObjectGroup group = NewObject(owner);

            Assert.That(await Create(group), Is.EqualTo(200));
            Assert.That(_scene.GetSceneObjectPart(group.UUID), Is.Not.Null);
        }

        [Test]
        public async Task AnObjectWhoseOwnerTheGridDoesNotKnowIsRefusedEvenWithoutStrictAccessControl()
        {
            SceneObjectGroup group = NewObject(UUID.Random());

            int status = await Create(group);

            Assert.That(status, Is.GreaterThanOrEqualTo(400));
            Assert.That(_scene.GetSceneObjectPart(group.UUID), Is.Null);
        }

        [Test]
        public async Task AnObjectWithNoOwnerIsRefused()
        {
            SceneObjectGroup group = NewObject(UUID.Zero);

            Assert.That(await Create(group), Is.GreaterThanOrEqualTo(400));
            Assert.That(_scene.GetSceneObjectPart(group.UUID), Is.Null);
        }

        [Test]
        public async Task AnObjectDeededToAGroupNeedsNoUserOwner()
        {
            UUID groupId = UUID.Random();
            SceneObjectGroup group = NewObject(groupId);
            group.RootPart.GroupID = groupId;   // owner == group: deeded

            Assert.That(await Create(group), Is.EqualTo(200));
        }

        [Test]
        public async Task AnObjectOverThePartBoundIsRefusedAndNothingIsRezzed()
        {
            UUID owner = UUID.Random();
            _comm.Profiles.Set(owner, 0);
            SceneObjectGroup group = NewObject(owner, 1);

            int status = await Create(group, snapshot =>
            {
                SceneObjectPartSnapshot child = snapshot.ChildParts[0];
                snapshot.ChildParts = new SceneObjectPartSnapshot[RemoteObjectRules.MaxParts];   // one root and MaxParts children: one over
                for (int i = 0; i < snapshot.ChildParts.Length; i++)
                    snapshot.ChildParts[i] = child;
            });

            Assert.That(status, Is.EqualTo(400));
            Assert.That(_scene.GetSceneObjectPart(group.UUID), Is.Null);
        }

        [Test]
        public async Task AnObjectAtThePartBoundIsAccepted()
        {
            UUID owner = UUID.Random();
            _comm.Profiles.Set(owner, 0);
            SceneObjectGroup group = NewObject(owner, RemoteObjectRules.MaxParts - 1);   // the root and MaxParts - 1 children

            Assert.That(await Create(group), Is.EqualTo(200));
            Assert.That(_scene.GetSceneObjectPart(group.UUID).ParentGroup.GetParts().Count, Is.EqualTo(RemoteObjectRules.MaxParts));
        }

        [Test]
        public async Task BytecodeInTheMessageIsNeverKept()
        {
            UUID owner = UUID.Random();
            _comm.Profiles.Set(owner, 0);
            SceneObjectGroup group = NewObject(owner);

            int status = await Create(group, snapshot => snapshot.RootPart.SeralizedScriptBytecode = new Dictionary<Guid, byte[]> { [Guid.NewGuid()] = new byte[] { 1, 2, 3, 4 } });

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_scene.GetSceneObjectPart(group.UUID).SerializedScriptByteCode, Is.Null, "the script is loaded from its asset and compiled here, never run from the sender's bytes");
        }

        // ---- an attachment is never created by /object2/ (review of brief 64b, item 1) -------------------------------------------------

        private ScenePresence Present(UUID agent)
        {
            ScenePresence presence = new ScenePresence(_scene, 256f, new MockClientAPI { AgentId = agent, Scene = _scene }) { UUID = agent, LocalId = 4242, IsChildAgent = false };
            _scene.SceneContents.AddScenePresence(presence);
            return presence;
        }

        [Test]
        public async Task AnAttachmentPostedToObject2IsRefusedAndNothingIsRecordedOrAttached()
        {
            UUID victim = UUID.Random();
            _comm.Profiles.Set(victim, 0);
            ScenePresence presence = Present(victim);
            SceneObjectGroup group = NewObject(victim);
            group.RootPart.Shape.State = (byte)AttachmentPoint.Chest;   // the root part's attachment point is what makes it an attachment
            group.SetFromItemID(UUID.Random());
            Assert.That(group.IsAttachment, Is.True);

            int status = await Create(group);

            Assert.That(status, Is.EqualTo(400));
            Assert.That(_comms.PendingCrossings.Count, Is.EqualTo(0), "a refused create leaves no record for a later delete to match");
            Assert.That(_scene.GetSceneObjectPart(group.UUID), Is.Null);
            Assert.That(presence.GetAttachments(), Is.Empty);
        }

        [Test]
        public void TheSceneRefusesAnIncomingAttachmentOnItsOwnSoTheInProcessPathIsCoveredToo()
        {
            UUID victim = UUID.Random();
            _comm.Profiles.Set(victim, 0);
            Present(victim);
            SceneObjectGroup group = NewObject(victim);
            group.RootPart.Shape.State = (byte)AttachmentPoint.Chest;

            Assert.That(_scene.IncomingCreateObject(group, new List<UUID>()), Is.False);
            Assert.That(_scene.GetSceneObjectPart(group.UUID), Is.Null);
        }

        // ---- owners the grid does not know are remembered for a moment (review of brief 64b, item 8) ------------------------------------

        [Test]
        public void AnOwnerTheGridDoesNotKnowIsLookedUpOnceAndNotOncePerObject()
        {
            UUID stranger = UUID.Random();
            int before = _comm.ProfileCalls;

            for (int i = 0; i < 25; i++)
            {
                Assert.That(_scene.AuthorizeUserObject(NewObject(stranger), null, out _), Is.False);
            }

            Assert.That(_comm.ProfileCalls - before, Is.EqualTo(1), "a refused owner costs the user service (up to three tries each) once, not once per object");
        }

        [Test]
        public void AnUnknownOwnerIsLookedUpAgainWhenTheRememberedAnswerHasExpired()
        {
            UUID owner = UUID.Random();
            long now = 1_000_000;
            _scene.IncomingOwnerClock = () => now;
            Assert.That(_scene.AuthorizeUserObject(NewObject(owner), null, out _), Is.False);

            _comm.Profiles.Set(owner, 0);   // the account is made, or the user server is back
            Assert.That(_scene.AuthorizeUserObject(NewObject(owner), null, out _), Is.False, "still remembered as unknown for the interval");

            now += (long)Scene.UnknownOwnerLifetime.TotalMilliseconds + 1;
            Assert.That(_scene.AuthorizeUserObject(NewObject(owner), null, out _), Is.True, "and known once it has expired");
        }

        [Test]
        public void AnOwnerWhoseLookupFailedIsNotRememberedAsUnknownAndTheNextCrossingAsksAgain()
        {
            UUID owner = UUID.Random();
            _comm.Profiles.LookupsFail = true;   // the user service could not be asked (a timeout, a refused call): it answers nothing

            Assert.That(_scene.AuthorizeUserObject(NewObject(owner), null, out string reason), Is.False, "this crossing is refused: the owner could not be checked");
            Assert.That(reason, Does.Not.Contain("not an account"), "and it does not say the owner is no account: that was not the answer");
            Assert.That(_scene.UnknownOwnerCount, Is.EqualTo(0), "a lookup that failed is not an answer, and is not remembered");

            _comm.Profiles.LookupsFail = false;
            _comm.Profiles.Set(owner, 0);   // the user server is back, or the account was there all along
            Assert.That(_scene.AuthorizeUserObject(NewObject(owner), null, out _), Is.True, "the next crossing asks again, at once, and is let in (no wait of 60 s)");
        }

        [Test]
        public void AnOwnerWhoseLookupThrewIsNotRememberedAsUnknownEither()
        {
            UUID owner = UUID.Random();
            _comm.Profiles.LookupsThrow = true;

            Assert.That(_scene.AuthorizeUserObject(NewObject(owner), null, out _), Is.False);
            Assert.That(_scene.UnknownOwnerCount, Is.EqualTo(0));

            _comm.Profiles.LookupsThrow = false;
            _comm.Profiles.Set(owner, 0);
            Assert.That(_scene.AuthorizeUserObject(NewObject(owner), null, out _), Is.True);
        }

        [Test]
        public void TheRememberedUnknownOwnersAreBounded()
        {
            for (int i = 0; i < Scene.UnknownOwnerCapacity * 2; i++)
                _scene.AuthorizeUserObject(NewObject(UUID.Random()), null, out _);

            Assert.That(_scene.UnknownOwnerCount, Is.LessThanOrEqualTo(Scene.UnknownOwnerCapacity));
        }

        [Test]
        public void AKnownOwnerIsNeverRememberedAsUnknown()
        {
            UUID owner = UUID.Random();
            _comm.Profiles.Set(owner, 0);

            Assert.That(_scene.AuthorizeUserObject(NewObject(owner), null, out _), Is.True);
            Assert.That(_scene.AuthorizeUserObject(NewObject(owner), null, out _), Is.True);
            Assert.That(_scene.UnknownOwnerCount, Is.EqualTo(0));
        }

        [Test]
        public async Task ACreateWhenTheStoreIsFullOfCreatesUnderWayIsTurnedAwayBusyAndNothingIsRezzed()
        {
            UUID owner = UUID.Random();
            _comm.Profiles.Set(owner, 0);
            for (int i = 0; i < Halcyon.Region.CoreModules.ServiceConnectors.Interregion.PendingCrossingStore.Capacity; i++)
                _comms.PendingCrossings.BeginCreate(_scene.RegionInfo.RegionHandle, 900_000 + i, UUID.Random());   // creates under way, none completed
            SceneObjectGroup group = NewObject(owner);

            Assert.That(await Create(group), Is.EqualTo(503));
            Assert.That(_scene.GetSceneObjectPart(group.UUID), Is.Null);
        }

        [Test]
        public void TheRulesDropBytecodeFromEveryPart()
        {
            SceneObjectGroup group = NewObject(UUID.Random(), 2);
            foreach (SceneObjectPart part in group.GetParts())
                part.SerializedScriptByteCode = new Dictionary<UUID, byte[]> { [UUID.Random()] = new byte[] { 9 } };

            RemoteObjectRules.DropWireBytecode(group);

            foreach (SceneObjectPart part in group.GetParts())
                Assert.That(part.SerializedScriptByteCode, Is.Null);
        }
    }
}
