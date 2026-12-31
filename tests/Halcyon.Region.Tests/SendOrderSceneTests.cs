using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What a viewer is sent, and in which order, when the region comes to show it the objects around it: a group with a sitting avatar first, then what is in front of the camera, nearest first, then the rest, nearest
    /// first. The camera is on the viewer's avatar at (128, 128, 32) and looks along +X unless a test says otherwise; the draw distance is the default 32 m.
    /// </summary>
    [TestFixture]
    public class SendOrderSceneTests
    {
        private static readonly Vector3 Eye = new Vector3(128f, 128f, 32f);

        private PrivacyWorld m_world;
        private uint m_nextLocalId = 4000;

        [SetUp]
        public void SetUp()
        {
            m_world = new PrivacyWorld();
        }

        [TearDown]
        public void TearDown()
        {
            m_world.Dispose();
        }

        private SceneObjectGroup Box(Vector3 at, string name)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(1f, 1f, 1f);
            UUID owner = UUID.Random();
            SceneObjectPart part = new SceneObjectPart(owner, shape, at, Quaternion.Identity, Vector3.Zero, false) { Name = name, OwnerID = owner, CreatorID = owner, LocalId = m_nextLocalId++ };
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_world.Scene.AddNewSceneObject(group, false);
            group.AbsolutePosition = at;
            return group;
        }

        /// <summary>The viewer's avatar, made after the objects so that the objects are not sent to it as they are made; the camera looks along <paramref name="at"/> (zero: the viewer has sent no agent update yet).</summary>
        private PrivacyWorld.Avatar Viewer(Vector3 at)
        {
            PrivacyWorld.Avatar viewer = m_world.AddAvatar(new Vector3(Eye.X, Eye.Y, 30f), "Vera Viewer", useCulling: true);
            viewer.Presence.SetCameraFrame(Eye, at, Vector3.Zero, Vector3.UnitZ);
            return viewer;
        }

        private static void ShowDistantPrims(PrivacyWorld.Avatar viewer)
        {
            MethodInfo method = typeof(Halcyon.Region.CoreModules.Agent.SceneView.SceneView).GetMethod("CheckForDistantPrimsToShow", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null);
            method.Invoke(viewer.Presence.SceneView, null);
        }

        private static List<string> Names(PrivacyWorld.Avatar viewer)
        {
            lock (viewer.Viewer.PrimitivesSent)
                return viewer.Viewer.PrimitivesSent.Cast<SceneObjectPart>().Select(p => p.Name).ToList();
        }

        [Test]
        public void ASittingGroupComesFirst_ThenWhatIsInFrontNearestFirst_ThenTheRestNearestFirst()
        {
            Box(new Vector3(116f, 128f, 32f), "behind far");
            Box(new Vector3(150f, 128f, 32f), "front far");
            Box(new Vector3(123f, 128f, 32f), "behind near");
            SceneObjectGroup seat = Box(new Vector3(100f, 128f, 32f), "seat");
            Box(new Vector3(138f, 128f, 32f), "front mid");
            PrivacyWorld.Avatar sitter = m_world.AddAvatar(new Vector3(90f, 40f, 30f), "Sid Sitter");
            seat.AddSeatedAvatar(seat.RootPart.UUID, sitter.Presence, false);
            PrivacyWorld.Avatar viewer = Viewer(Vector3.UnitX);

            ShowDistantPrims(viewer);

            Assert.That(Names(viewer), Is.EqualTo(new[] { "seat", "front mid", "front far", "behind near", "behind far" }));
        }

        [Test]
        public void AFarObjectInFrontIsSentBeforeANearObjectBehind()
        {
            Box(new Vector3(124f, 128f, 32f), "near behind");
            Box(new Vector3(154f, 128f, 32f), "far in front");
            PrivacyWorld.Avatar viewer = Viewer(Vector3.UnitX);

            ShowDistantPrims(viewer);

            Assert.That(Names(viewer), Is.EqualTo(new[] { "far in front", "near behind" }));
        }

        [Test]
        public void TurningTheCameraRoundTurnsTheOrderRound()
        {
            Box(new Vector3(124f, 128f, 32f), "west near");
            Box(new Vector3(154f, 128f, 32f), "east far");
            PrivacyWorld.Avatar viewer = Viewer(-Vector3.UnitX);

            ShowDistantPrims(viewer);

            Assert.That(Names(viewer), Is.EqualTo(new[] { "west near", "east far" }));
        }

        [Test]
        public void BeforeTheFirstAgentUpdateTheOrderIsByDistanceAlone()
        {
            Box(new Vector3(154f, 128f, 32f), "far");
            Box(new Vector3(124f, 128f, 32f), "near");
            Box(new Vector3(138f, 128f, 32f), "middle");
            PrivacyWorld.Avatar viewer = Viewer(Vector3.Zero);

            ShowDistantPrims(viewer);

            Assert.That(Names(viewer), Is.EqualTo(new[] { "near", "middle", "far" }));
        }

        [Test]
        public void NothingIsWithheld_EveryObjectInTheDrawDistanceIsSent_InFrontOrNot()
        {
            Box(new Vector3(124f, 128f, 32f), "behind");
            Box(new Vector3(128f, 110f, 32f), "beside");
            Box(new Vector3(128f, 128f, 80f), "above");
            Box(new Vector3(200f, 128f, 32f), "far in front");
            Box(new Vector3(60f, 128f, 32f), "far behind");
            PrivacyWorld.Avatar viewer = Viewer(Vector3.UnitX);

            ShowDistantPrims(viewer);

            Assert.That(Names(viewer), Is.EquivalentTo(new[] { "behind", "beside", "above", "far in front", "far behind" }));
        }
    }
}
