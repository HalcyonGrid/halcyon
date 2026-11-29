using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What the viewer's AgentFOV and AgentHeightWidth messages may say (handoff brief 105 batch S1-3, SECURITY: the numbers are a viewer's own). The region keeps them on the presence for
    /// <c>llGetCameraFOV</c>, <c>llGetCameraAspect</c> and <c>llWorldPosToHUD</c>; a value that is not a number, or a window with a zero side, is dropped and the old value stays, and the rest is
    /// held to a range no viewer's controls leave.
    /// </summary>
    [TestFixture]
    public class ViewerCameraSettingsTests
    {
        // ---- the bounds

        [TestCase(1.0472f, 1.0472f)]
        [TestCase(0.5f, 0.5f)]
        [TestCase(3.0f, 3.0f)]
        public void AFieldOfViewAViewerCanSendIsKeptAsItIs(float sent, float kept)
        {
            Assert.That(ViewerCameraSettings.TryReadFieldOfView(sent, out float fov), Is.True);
            Assert.That(fov, Is.EqualTo(kept));
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void AFieldOfViewThatIsNotANumberIsDropped(float sent)
        {
            Assert.That(ViewerCameraSettings.TryReadFieldOfView(sent, out _), Is.False);
        }

        [TestCase(0f)]
        [TestCase(-5f)]
        [TestCase(float.MinValue)]
        public void ATooSmallFieldOfViewIsHeldToTheLowBound(float sent)
        {
            Assert.That(ViewerCameraSettings.TryReadFieldOfView(sent, out float fov), Is.True);
            Assert.That(fov, Is.EqualTo(ViewerCameraSettings.MinFieldOfView));
            Assert.That(fov, Is.GreaterThan(0f), "never zero: a script that divides by the tangent of it stays finite");
        }

        [TestCase(3.14159f)]
        [TestCase(4f)]
        [TestCase(1e30f)]
        [TestCase(float.MaxValue)]
        public void ATooLargeFieldOfViewIsHeldToTheHighBound(float sent)
        {
            Assert.That(ViewerCameraSettings.TryReadFieldOfView(sent, out float fov), Is.True);
            Assert.That(fov, Is.EqualTo(ViewerCameraSettings.MaxFieldOfView));
            Assert.That(fov, Is.LessThan((float)System.Math.PI), "a flat lens has no field of view at pi: its tangent is finite below it");
        }

        [Test]
        public void TheWindowSizeIsKeptAsWidthOverHeight()
        {
            Assert.That(ViewerCameraSettings.TryReadAspect(1920, 1080, out float aspect), Is.True);
            Assert.That(aspect, Is.EqualTo(1920f / 1080f).Within(1e-6f));
            Assert.That(ViewerCameraSettings.TryReadAspect(600, 800, out aspect), Is.True);
            Assert.That(aspect, Is.EqualTo(0.75f).Within(1e-6f), "a window taller than wide is under 1");
        }

        [TestCase((ushort)0, (ushort)100)]
        [TestCase((ushort)100, (ushort)0)]
        [TestCase((ushort)0, (ushort)0)]
        public void AWindowWithAZeroSideIsDropped(ushort width, ushort height)
        {
            Assert.That(ViewerCameraSettings.TryReadAspect(width, height, out _), Is.False);
        }

        [Test]
        public void AnAbsurdWindowRatioIsHeldToTheBounds()
        {
            Assert.That(ViewerCameraSettings.TryReadAspect(65535, 1, out float aspect), Is.True);
            Assert.That(aspect, Is.EqualTo(ViewerCameraSettings.MaxAspect));
            Assert.That(ViewerCameraSettings.TryReadAspect(1, 65535, out aspect), Is.True);
            Assert.That(aspect, Is.EqualTo(ViewerCameraSettings.MinAspect));
            Assert.That(aspect, Is.GreaterThan(0f));
        }

        // ---- the generation counter

        [Test]
        public void TheFirstMessageIsTakenWhateverItsCounterAndAnOlderOneAfterItIsNot()
        {
            var counter = new ViewerGenCounter();
            Assert.That(counter.TakeIfNewer(0), Is.True, "a viewer that counts from 0 is heard");
            Assert.That(counter.TakeIfNewer(0), Is.False, "the same message again");
            Assert.That(counter.TakeIfNewer(5), Is.True);
            Assert.That(counter.TakeIfNewer(3), Is.False, "a late one does not overwrite a newer");
            Assert.That(counter.TakeIfNewer(6), Is.True);
        }

        [Test]
        public void TheCounterMayWrapRound()
        {
            var counter = new ViewerGenCounter();
            Assert.That(counter.TakeIfNewer(uint.MaxValue - 1), Is.True);
            Assert.That(counter.TakeIfNewer(2), Is.True, "past the end of 32 bits is newer");
            Assert.That(counter.TakeIfNewer(uint.MaxValue), Is.False, "and what went before the wrap is older");
        }

        // ---- the presence keeps them

        private Scene scene;
        private MockClientAPI client;
        private ScenePresence presence;

        [SetUp]
        public void SetUp()
        {
            scene = SceneHelper.CreateFullScene(19173, 1000, 1000);
            client = new MockClientAPI { AgentId = UUID.Random() };
            presence = new ScenePresence(scene, 256f, client) { UUID = client.AgentId, IsChildAgent = false };
            presence.RegisterToEvents();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(scene);
        }

        [Test]
        public void NothingIsKnownUntilTheViewerHasSentIt()
        {
            Assert.That(presence.CameraFieldOfView, Is.Zero);
            Assert.That(presence.CameraAspect, Is.Zero);
        }

        [Test]
        public void TheClientsMessagesReachThePresence()
        {
            client.RaiseAgentFOV(1.2f);
            client.RaiseAgentHeightWidth(720, 1280);

            Assert.That(presence.CameraFieldOfView, Is.EqualTo(1.2f));
            Assert.That(presence.CameraAspect, Is.EqualTo(1280f / 720f).Within(1e-6f));
        }

        [Test]
        public void AHostileViewerCannotMakeTheValuesNotANumberOrAbsurd()
        {
            client.RaiseAgentFOV(1.0f);
            client.RaiseAgentHeightWidth(100, 200);

            client.RaiseAgentFOV(float.NaN);
            client.RaiseAgentFOV(float.PositiveInfinity);
            client.RaiseAgentHeightWidth(0, 500);
            client.RaiseAgentHeightWidth(500, 0);
            Assert.That(presence.CameraFieldOfView, Is.EqualTo(1.0f), "what is not a number leaves the old value");
            Assert.That(presence.CameraAspect, Is.EqualTo(2f), "a zero side leaves the old value");

            client.RaiseAgentFOV(1e30f);
            client.RaiseAgentHeightWidth(1, 65535);
            Assert.That(presence.CameraFieldOfView, Is.EqualTo(ViewerCameraSettings.MaxFieldOfView));
            Assert.That(presence.CameraAspect, Is.EqualTo(ViewerCameraSettings.MaxAspect));
            Assert.That(float.IsFinite(presence.CameraFieldOfView) && float.IsFinite(presence.CameraAspect), Is.True);
        }

        [Test]
        public void AnAgentUpdatesCameraFrameIsKept()
        {
            presence.SetCameraFrame(new Vector3(1, 2, 3), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);

            Assert.That(presence.CameraPosition, Is.EqualTo(new Vector3(1, 2, 3)));
            Assert.That(presence.CameraAtAxis, Is.EqualTo(Vector3.UnitX));
            Assert.That(presence.CameraLeftAxis, Is.EqualTo(Vector3.UnitY));
            Assert.That(presence.CameraUpAxis, Is.EqualTo(Vector3.UnitZ));
        }
    }
}
