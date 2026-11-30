using System;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The camera functions of handoff brief 105 batch S1-3: <c>llGetCameraAspect</c>, <c>llGetCameraFOV</c> and <c>llWorldPosToHUD</c> (all three need <c>PERMISSION_TRACK_CAMERA</c> and read
    /// what the viewer sent: the field of view and window size it keeps on the presence, and the camera of its agent update). SECURITY: the numbers are a viewer's own; the bounds are tested in
    /// <c>ViewerCameraSettingsTests</c> and here what the functions do with a camera frame that is zero or not a number.
    /// </summary>
    [TestFixture]
    public class LslCameraFunctionTests : LslGapFixture
    {
        private const int TrackCamera = 1024;   // PERMISSION_TRACK_CAMERA
        private int nextLocalId = 74000;

        private ScenePresence Avatar(UUID? id = null)
        {
            UUID uuid = id ?? UUID.Random();
            var client = new MockClientAPI { AgentId = uuid, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = uuid, LocalId = (uint)nextLocalId++, IsChildAgent = false, Firstname = "Cam", Lastname = "Era" };
            presence.RegisterToEvents();
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            World.SceneContents.AddScenePresence(presence);
            return presence;
        }

        /// <summary>A prim in the region with a script item that holds <paramref name="mask"/> from <paramref name="granter"/>; a HUD attachment point when <paramref name="hud"/>.</summary>
        private (SceneObjectPart host, UUID item) Granted(UUID granter, int mask = TrackCamera, bool hud = false)
        {
            SceneObjectPart host = SceneUtil.RandomSOP("Root", 1);
            host.OwnerID = Owner;
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
            host.Shape.PCode = (byte)PCode.Prim;   // the fixture's shape has another code, and an attachment is a prim
            if (hud)
                host.Shape.State = 35;   // ATTACH_HUD_CENTER_1
            UUID item = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = granter, PermsMask = mask,
            }, false, false);
            return (host, item);
        }

        // A viewer 60 degrees tall (pi / 3), 16 : 9, the camera at the origin of a region looking east with the usual left and up axes.
        private static void Camera(ScenePresence av, float fov = (float)(Math.PI / 2), Vector3? center = null, Vector3? at = null, Vector3? left = null, Vector3? up = null)
        {
            av.SetCameraFieldOfView(fov);
            av.SetCameraWindowSize(900, 1600);
            av.SetCameraFrame(center ?? Vector3.Zero, at ?? Vector3.UnitX, left ?? Vector3.UnitY, up ?? Vector3.UnitZ);
        }

        private Vector3 Hud(SceneObjectPart host, UUID item, string pos)
        {
            return (Vector3)Run(host, "vector v; default { state_entry() { v = llWorldPosToHUD(" + pos + "); } }", item).ScriptState.Globals[0];
        }

        // ---- the names

        [Test]
        public void TheCallsCompileWithTheirSignatures()
        {
            Assert.That(Compiles("default { state_entry() { float a = llGetCameraAspect(); float f = llGetCameraFOV(); vector v = llWorldPosToHUD(<1,2,3>); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { float a = llGetCameraAspect(1); } }"), Is.False, "no arguments");
            Assert.That(Compiles("default { state_entry() { string s = llGetCameraFOV(); } }"), Is.False, "a float");
            Assert.That(Compiles("default { state_entry() { vector v = llWorldPosToHUD(); } }"), Is.False, "one argument");
            Assert.That(Compiles("default { state_entry() { float v = llWorldPosToHUD(ZERO_VECTOR); } }"), Is.False, "a vector");
        }

        // ---- llGetCameraAspect and llGetCameraFOV

        [Test]
        public void TheAspectAndTheFieldOfViewAreWhatTheViewerSent()
        {
            ScenePresence av = Avatar();
            av.SetCameraFieldOfView(1.25f);
            av.SetCameraWindowSize(720, 1280);
            var (host, item) = Granted(av.UUID);

            var results = Run(host, "float a; float f; default { state_entry() { a = llGetCameraAspect(); f = llGetCameraFOV(); } }", item).ScriptState.Globals;

            Assert.That((float)results[0], Is.EqualTo(1280f / 720f).Within(1e-5f));
            Assert.That((float)results[1], Is.EqualTo(1.25f));
            Assert.That(Delays, Is.Empty, "no forced delay (the wiki: 0.0 s)");
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void TheValuesTheViewerSentAreBoundedWhatAScriptReads()
        {
            ScenePresence av = Avatar();
            var (host, item) = Granted(av.UUID);
            av.SetCameraFieldOfView(float.NaN);
            av.SetCameraWindowSize(0, 0);

            var results = Run(host, "float a; float f; default { state_entry() { a = llGetCameraAspect(); f = llGetCameraFOV(); } }", item).ScriptState.Globals;
            Assert.That((float)results[0], Is.Zero, "nothing usable sent yet");
            Assert.That((float)results[1], Is.Zero);

            av.SetCameraFieldOfView(1e30f);
            av.SetCameraWindowSize(1, 65535);
            results = Run(host, "float a; float f; default { state_entry() { a = llGetCameraAspect(); f = llGetCameraFOV(); } }", item).ScriptState.Globals;
            Assert.That((float)results[0], Is.EqualTo(ViewerCameraSettings.MaxAspect));
            Assert.That((float)results[1], Is.EqualTo(ViewerCameraSettings.MaxFieldOfView));
        }

        [Test]
        public void BeforeTheViewerHasSentThemBothAreZero()
        {
            ScenePresence av = Avatar();
            var (host, item) = Granted(av.UUID);

            var results = Run(host, "float a; float f; default { state_entry() { a = llGetCameraAspect(); f = llGetCameraFOV(); } }", item).ScriptState.Globals;

            Assert.That((float)results[0], Is.Zero);
            Assert.That((float)results[1], Is.Zero);
            Assert.That(Say.Debug, Is.Empty, "not an error: the permission is there");
        }

        [TestCase("llGetCameraAspect")]
        [TestCase("llGetCameraFOV")]
        public void WithoutThePermissionTheAnswerIsZeroAndTheScriptIsToldOnceAndKeepsRunning(string function)
        {
            ScenePresence av = Avatar();
            Camera(av);
            var (host, item) = Granted(av.UUID, mask: 4 /* take controls only */);

            var results = Run(host, "float a; integer after; default { state_entry() { a = " + function + "(); after = 1; } }", item).ScriptState.Globals;

            Assert.That((float)results[0], Is.Zero);
            Assert.That(results[1], Is.EqualTo(1), "the script goes on");
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain(function).And.Contain("PERMISSION_TRACK_CAMERA"));
        }

        [TestCase("llGetCameraAspect")]
        [TestCase("llGetCameraFOV")]
        public void WithNoPermissionRequestedAtAllTheAnswerIsZeroToo(string function)
        {
            ScenePresence av = Avatar();
            Camera(av);
            var (host, item) = Granted(UUID.Zero, mask: 0);

            float a = (float)Run(host, "float a; default { state_entry() { a = " + function + "(); } }", item).ScriptState.Globals[0];

            Assert.That(a, Is.Zero);
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("PERMISSION_TRACK_CAMERA"));
        }

        [Test]
        public void AScriptReadsTheCameraOfTheAvatarThatGrantedAndNoOtherEvenWithTheMaskSet()
        {
            ScenePresence granter = Avatar();
            ScenePresence other = Avatar();
            granter.SetCameraFieldOfView(1.0f);
            other.SetCameraFieldOfView(2.0f);
            var (host, item) = Granted(granter.UUID);

            Assert.That((float)Run(host, "float f; default { state_entry() { f = llGetCameraFOV(); } }", item).ScriptState.Globals[0], Is.EqualTo(1.0f));
        }

        [Test]
        public void AGranterThatIsNoLongerHereIsZero()
        {
            var (host, item) = Granted(UUID.Random());   // an avatar the region does not have

            Assert.That((float)Run(host, "float f; default { state_entry() { f = llGetCameraFOV(); } }", item).ScriptState.Globals[0], Is.Zero);
            Assert.That(Say.Debug, Is.Empty, "the permission is held: nothing to shout");
        }

        [Test]
        public void ANeighbouringRegionsChildAgentHasNoCameraHere()
        {
            ScenePresence av = Avatar();
            Camera(av);
            av.IsChildAgent = true;
            var (host, item) = Granted(av.UUID);

            Assert.That((float)Run(host, "float f; default { state_entry() { f = llGetCameraFOV(); } }", item).ScriptState.Globals[0], Is.Zero);
        }

        // ---- llWorldPosToHUD

        [Test]
        public void APointStraightAheadIsAtTheCentreOfTheHud()
        {
            ScenePresence av = Avatar();
            Camera(av);
            var (host, item) = Granted(av.UUID, hud: true);

            Vector3 v = Hud(host, item, "<10.0, 0.0, 0.0>");

            Assert.That(v.X, Is.EqualTo(1f), "in front of the camera");
            Assert.That(v.Y, Is.EqualTo(0f).Within(1e-6f));
            Assert.That(v.Z, Is.EqualTo(0f).Within(1e-6f));
            Assert.That(Delays, Is.Empty, "no forced delay (the wiki: 0.0 s)");
        }

        [Test]
        public void ThePointsLeftAndUpGoTheWayOfTheHudsLeftAndUpAxes()
        {
            ScenePresence av = Avatar();
            Camera(av);   // 90 degrees tall: the top of the window is a point as far up as it is ahead
            var (host, item) = Granted(av.UUID, hud: true);

            Vector3 up = Hud(host, item, "<10.0, 0.0, 10.0>");
            Assert.That(up.Z, Is.EqualTo(0.5f).Within(1e-5f), "the top edge of the window is half a HUD unit up");
            Assert.That(up.Y, Is.EqualTo(0f).Within(1e-5f));

            Vector3 left = Hud(host, item, "<10.0, 10.0, 0.0>");
            Assert.That(left.Y, Is.EqualTo(0.5f).Within(1e-5f), "left in the world is the positive y of the HUD");

            Vector3 downRight = Hud(host, item, "<10.0, -5.0, -2.0>");
            Assert.That(downRight.Y, Is.EqualTo(-0.25f).Within(1e-5f));
            Assert.That(downRight.Z, Is.EqualTo(-0.1f).Within(1e-5f));
        }

        [Test]
        public void ANarrowerFieldOfViewSpreadsThePointsOut()
        {
            ScenePresence av = Avatar();
            Camera(av, fov: (float)(Math.PI / 3));   // 60 degrees: tan(30) = 0.5774
            var (host, item) = Granted(av.UUID, hud: true);

            Vector3 v = Hud(host, item, "<10.0, 0.0, 5.0>");

            Assert.That(v.Z, Is.EqualTo(5f / (2f * 10f * (float)Math.Tan(Math.PI / 6))).Within(1e-4f));
        }

        [Test]
        public void ThePointIsSeenFromTheCameraNotFromTheAvatar()
        {
            ScenePresence av = Avatar();
            Camera(av, center: new Vector3(100, 50, 25));
            var (host, item) = Granted(av.UUID, hud: true);

            Vector3 v = Hud(host, item, "<110.0, 50.0, 25.0>");

            Assert.That(v.X, Is.EqualTo(1f));
            Assert.That(v.Y, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(v.Z, Is.EqualTo(0f).Within(1e-5f));
        }

        [Test]
        public void TheCamerasTurnIsFollowed()
        {
            ScenePresence av = Avatar();
            Camera(av, at: Vector3.UnitY, left: -Vector3.UnitX, up: Vector3.UnitZ);   // looking north
            var (host, item) = Granted(av.UUID, hud: true);

            Vector3 ahead = Hud(host, item, "<0.0, 10.0, 0.0>");
            Assert.That(ahead.X, Is.EqualTo(1f));
            Assert.That(ahead.Y, Is.EqualTo(0f).Within(1e-5f));

            Vector3 east = Hud(host, item, "<5.0, 10.0, 0.0>");
            Assert.That(east.Y, Is.EqualTo(-0.25f).Within(1e-5f), "east is to the right of a camera that looks north");
        }

        [Test]
        public void APointBehindTheCameraIsMinusOneInXAndTheRestIsZero()
        {
            ScenePresence av = Avatar();
            Camera(av);
            var (host, item) = Granted(av.UUID, hud: true);

            Assert.That(Hud(host, item, "<-10.0, 3.0, 4.0>"), Is.EqualTo(new Vector3(-1f, 0f, 0f)));
            Assert.That(Hud(host, item, "<0.0, 3.0, 4.0>"), Is.EqualTo(new Vector3(-1f, 0f, 0f)), "level with the camera, to the side, is not in front of it");
        }

        [Test]
        public void ATouchOfAPointRightNextToTheCameraStaysFinite()
        {
            ScenePresence av = Avatar();
            Camera(av);
            var (host, item) = Granted(av.UUID, hud: true);

            Vector3 v = Hud(host, item, "<0.0000001, 1000000.0, 1000000.0>");

            Assert.That(float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z), Is.True);
        }

        [Test]
        public void AnObjectThatIsNotAHudAttachmentGetsTheZeroVectorAndNoError()
        {
            ScenePresence av = Avatar();
            Camera(av);
            var (host, item) = Granted(av.UUID, hud: false);

            Assert.That(Hud(host, item, "<10.0, 0.0, 0.0>"), Is.EqualTo(Vector3.Zero));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void AnAttachmentOnTheBodyIsNotAHud()
        {
            ScenePresence av = Avatar();
            Camera(av);
            var (host, item) = Granted(av.UUID);
            host.Shape.State = 6;   // ATTACH_HEAD

            Assert.That(Hud(host, item, "<10.0, 0.0, 0.0>"), Is.EqualTo(Vector3.Zero));
        }

        [Test]
        public void WithoutThePermissionTheZeroVectorComesBackAndTheScriptIsToldOnce()
        {
            ScenePresence av = Avatar();
            Camera(av);
            var (host, item) = Granted(av.UUID, mask: 4, hud: true);

            Assert.That(Hud(host, item, "<10.0, 0.0, 0.0>"), Is.EqualTo(Vector3.Zero));
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("llWorldPosToHUD").And.Contain("PERMISSION_TRACK_CAMERA"));
        }

        [Test]
        public void WithNoPermissionRequestedAtAllItIsTheZeroVectorToo()
        {
            ScenePresence av = Avatar();
            Camera(av);
            var (host, item) = Granted(UUID.Zero, mask: 0, hud: true);

            Assert.That(Hud(host, item, "<10.0, 0.0, 0.0>"), Is.EqualTo(Vector3.Zero));
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
        }

        [Test]
        public void WhatTheViewerHasNotSentYetGivesTheZeroVector()
        {
            ScenePresence av = Avatar();
            var (host, item) = Granted(av.UUID, hud: true);

            Assert.That(Hud(host, item, "<10.0, 0.0, 0.0>"), Is.EqualTo(Vector3.Zero), "no camera frame, no field of view");

            av.SetCameraFrame(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
            Assert.That(Hud(host, item, "<10.0, 0.0, 0.0>"), Is.EqualTo(Vector3.Zero), "a frame but no field of view");

            av.SetCameraFieldOfView(1f);
            Assert.That(Hud(host, item, "<10.0, 0.0, 0.0>").X, Is.EqualTo(1f), "both there");
        }

        [Test]
        public void ACameraFrameThatIsZeroOrNotANumberGivesTheZeroVector()
        {
            ScenePresence av = Avatar();
            var (host, item) = Granted(av.UUID, hud: true);
            av.SetCameraFieldOfView(1f);

            av.SetCameraFrame(Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero);
            Assert.That(Hud(host, item, "<10.0, 0.0, 0.0>"), Is.EqualTo(Vector3.Zero), "no axes");

            av.SetCameraFrame(Vector3.Zero, new Vector3(float.NaN, 0, 0), Vector3.UnitY, Vector3.UnitZ);
            Assert.That(Hud(host, item, "<10.0, 0.0, 0.0>"), Is.EqualTo(Vector3.Zero), "a NaN axis");

            av.SetCameraFrame(new Vector3(float.PositiveInfinity, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
            Assert.That(Hud(host, item, "<10.0, 0.0, 0.0>"), Is.EqualTo(Vector3.Zero), "an infinite camera position");

            av.SetCameraFrame(Vector3.Zero, new Vector3(float.MaxValue, float.MaxValue, 0), Vector3.UnitY, Vector3.UnitZ);
            Vector3 v = Hud(host, item, "<10.0, 0.0, 0.0>");
            Assert.That(float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z), Is.True, "a huge axis still gives a finite answer");
        }

        [Test]
        public void AxesThatAreNotOfLengthOneAreTakenAsTheirDirection()
        {
            ScenePresence av = Avatar();
            Camera(av, at: new Vector3(7, 0, 0), left: new Vector3(0, 0.1f, 0), up: new Vector3(0, 0, 30));
            var (host, item) = Granted(av.UUID, hud: true);

            Vector3 v = Hud(host, item, "<10.0, 10.0, 10.0>");

            Assert.That(v.Y, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(v.Z, Is.EqualTo(0.5f).Within(1e-5f));
        }

        [Test]
        public void APositionThatIsNotANumberOrIsInfiniteGivesTheZeroVector()
        {
            ScenePresence av = Avatar();
            Camera(av);
            var (host, item) = Granted(av.UUID, hud: true);
            var api = new LSLSystemAPI(Engine, host, host.LocalId, item);

            Assert.That(api.llWorldPosToHUD(new Vector3(10f, 0f, 0f)).X, Is.EqualTo(1f), "the setup: this api reads the granted item");
            Assert.That(api.llWorldPosToHUD(new Vector3(float.NaN, 0f, 0f)), Is.EqualTo(Vector3.Zero));
            Assert.That(api.llWorldPosToHUD(new Vector3(10f, float.PositiveInfinity, 0f)), Is.EqualTo(Vector3.Zero));
            Assert.That(api.llWorldPosToHUD(new Vector3(10f, 0f, float.NegativeInfinity)), Is.EqualTo(Vector3.Zero));
        }

        [Test]
        public void APointSoFarToTheSideThatTheHudCoordinateOverflowsGivesTheZeroVectorNotAnInfinity()
        {
            // the finite-output check of llWorldPosToHUD is reachable: a finite point a hair in front of a narrow lens and 3e38 m to the left divides to more than a float holds
            ScenePresence av = Avatar();
            Camera(av, fov: ViewerCameraSettings.MinFieldOfView);
            var (host, item) = Granted(av.UUID, hud: true);
            var api = new LSLSystemAPI(Engine, host, host.LocalId, item);

            Vector3 v = api.llWorldPosToHUD(new Vector3(0.001f, 3e38f, 0f));

            Assert.That(v, Is.EqualTo(Vector3.Zero));
            Assert.That(float.IsFinite(api.llWorldPosToHUD(new Vector3(0.001f, 0f, -3e38f)).Z), Is.True);
        }
    }
}
