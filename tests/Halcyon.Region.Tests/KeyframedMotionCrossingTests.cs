using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Data.Thoosa.Serialization;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A keyframed motion on an object that crosses a border carries on from the same place in the world: the region entered shifts the motion's initial position by the offset between the two regions on X and Y, whatever
    /// step the object took as it crossed, and leaves Z alone. Through the real <c>/object2/</c> create of an object from another process, and through a crossing inside one process.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class KeyframedMotionCrossingTests
    {
        private const string Key = "key";
        private const float Size = Constants.RegionSize;
        private const float Step = 0.7f;

        private Scene _scene;
        private RESTInterregionComms _comms;
        private HttpClient _http;
        private string _origin;
        private UUID _owner;
        private int _nonce;

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _owner = UUID.Random();
            ((TestCommunicationsManager)_scene.CommsManager).Profiles.Set(_owner, 0);
            int port = (int)((Halcyon.Framework.Servers.HttpServer.BaseHttpServer)_scene.CommsManager.HttpServer).Port;
            _origin = "http://127.0.0.1:" + port;
            _comms = new RESTInterregionComms();
            _comms.Initialize_Unittest(_scene);
            _comms.AddHTTPHandlers_Unittest();
            _http = new HttpClient();
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine());
            _scene.m_strictAccessControl = false;
        }

        [TearDown]
        public void TearDown()
        {
            _http.Dispose();
            SceneHelper.TearDownScene(_scene);
        }

        private SceneObjectGroup NewMovingObject(Vector3 position, Vector3 initialPosition)
        {
            SceneObjectPart root = new SceneObjectPart(_owner, PrimitiveBaseShape.CreateBox(), position, Quaternion.Identity, Vector3.Zero, false);
            root.Name = "A moving object";
            root.OwnerID = _owner;
            root.CreatorID = _owner;
            root.LocalId = 99;
            SceneObjectGroup group = new SceneObjectGroup(root);
            root.KeyframeAnimation = new KeyframeAnimation
            {
                CurrentMode = KeyframeAnimation.Modes.Loop,
                CurrentCommand = KeyframeAnimation.Commands.Play,
                PositionList = new[] { new Vector3(20f, 20f, 0f) },
                TimeList = new[] { TimeSpan.FromHours(1) },
                InitialPosition = initialPosition,
                InitialRotation = Quaternion.Identity,
            };
            return group;
        }

        /// <summary>The object as another process sends it: its snapshot holds where it last stood in the region left, and the post says where it stands in this one.</summary>
        private async Task<SceneObjectGroup> Arrive(SceneObjectGroup group, Vector3 newPosition)
        {
            byte[] sog;
            using (MemoryStream ms = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(ms, SceneObjectGroupSnapshot.FromSceneObjectGroup(group, SerializationFlags.SerializePhysicsShapes));
                sog = ms.ToArray();
            }

            SceneObjectPart standing = _scene.GetSceneObjectPart(group.UUID);
            if (standing != null)
                _scene.DeleteSceneObject(standing.ParentGroup, false);

            using (MemoryStream body = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(body, new ObjectPostMessage { Sog = sog, Pos = newPosition, NumAvatars = 0, Avatars = new Guid[0] });
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, _origin + "/object2/" + group.UUID + "/" + _scene.RegionInfo.RegionHandle + "/"))
                {
                    request.Headers.TryAddWithoutValidation("Authorization", Util.GenerateHttpAuthorization(Key));
                    request.Headers.TryAddWithoutValidation("x-nonce-id", (++_nonce + 7000).ToString());
                    request.Content = new ByteArrayContent(body.ToArray());
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                    using (HttpResponseMessage response = await _http.SendAsync(request))
                        Assert.That((int)response.StatusCode, Is.EqualTo(200));
                }
            }

            return _scene.GetSceneObjectPart(group.UUID).ParentGroup;
        }

        /// <summary>The last position inside the region left, along one axis, of an object that crosses the border in direction <paramref name="direction"/>.</summary>
        private static float Before(int direction) => direction > 0 ? Size - 0.3f : direction < 0 ? 0.3f : 100f;

        /// <summary>The position in the region entered, along one axis: a step further on, one region over.</summary>
        private static float After(int direction) => Before(direction) + direction * Step - direction * Size;

        private static void AssertAt(Vector3 actual, Vector3 expected)
        {
            Assert.That(actual.X, Is.EqualTo(expected.X).Within(0.001f), "X of " + actual);
            Assert.That(actual.Y, Is.EqualTo(expected.Y).Within(0.001f), "Y of " + actual);
            Assert.That(actual.Z, Is.EqualTo(expected.Z).Within(0.001f), "Z of " + actual);
        }

        [TestCase(1, 0)]
        [TestCase(-1, 0)]
        [TestCase(0, 1)]
        [TestCase(0, -1)]
        [TestCase(1, 1)]
        [TestCase(-1, -1)]
        [TestCase(1, -1)]
        [TestCase(-1, 1)]
        public async Task TheMotionIsShiftedByTheOffsetBetweenTheRegions(int east, int north)
        {
            Vector3 initial = new Vector3(Before(east) - east * 5f, Before(north) - north * 5f, 40f);
            SceneObjectGroup group = NewMovingObject(new Vector3(Before(east), Before(north), 41f), initial);

            SceneObjectGroup arrived = await Arrive(group, new Vector3(After(east), After(north), 41.5f));

            AssertAt(arrived.RootPart.KeyframeAnimation.InitialPosition, initial - new Vector3(east * Size, north * Size, 0f));
        }

        [Test]
        public async Task SeveralCrossingsInARowAddNoError()
        {
            Vector3 initial = new Vector3(250f, 100f, 40f);
            SceneObjectGroup group = NewMovingObject(new Vector3(Before(1), 100f, 41f), initial);

            for (int i = 0; i < 3; i++)
            {
                group = await Arrive(group, new Vector3(After(1), 100f, 41.5f));
                AssertAt(group.RootPart.KeyframeAnimation.InitialPosition, initial - new Vector3(Size, 0f, 0f));

                group.RootPart.SetGroupPositionDirect(new Vector3(Before(-1), 100f, 41f));
                group = await Arrive(group, new Vector3(After(-1), 100f, 41.5f));
                AssertAt(group.RootPart.KeyframeAnimation.InitialPosition, initial);

                group.RootPart.SetGroupPositionDirect(new Vector3(Before(1), 100f, 41f));
            }
        }

        [Test]
        public void ACrossingInsideOneProcessShiftsTheMotionTheSame()
        {
            Scene entered = SceneHelper.CreateFullScene(0, 1001, 1000);
            try
            {
                entered.m_strictAccessControl = false;
                ((TestCommunicationsManager)entered.CommsManager).Profiles.Set(_owner, 0);
                LocalInterregionComms local = new LocalInterregionComms();
                local.Init(_scene);
                local.Init(entered);
                Vector3 initial = new Vector3(250f, 100f, 40f);
                SceneObjectGroup group = NewMovingObject(new Vector3(Before(1), 100f, 41f), initial);
                group.TimeReceived = Util.GetLongTickCount();
                _scene.AddNewSceneObject(group, false);
                group.RootPart.SetGroupPositionDirect(new Vector3(Before(1), 100f, 41f));

                Assert.That(local.SendCreateObject(entered.RegionInfo.RegionHandle, group, new List<UUID>(), true, new Vector3(After(1), 100f, 41.5f), false), Is.True);

                SceneObjectPart part = entered.GetSceneObjectPart(group.UUID);
                AssertAt(part.KeyframeAnimation.InitialPosition, initial - new Vector3(Size, 0f, 0f));
            }
            finally
            {
                SceneHelper.TearDownScene(entered);
            }
        }
    }
}
