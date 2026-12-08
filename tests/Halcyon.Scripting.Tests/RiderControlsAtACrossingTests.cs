using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// A vehicle's rider and the driver's controls at a crossing (ADR 0045 point 5, handoff brief 63c-4 item 1): two real regions with a script engine each, a vehicle whose script took its rider's controls in the region it
    /// left, and the rider's crossing accepted by the region entered. The scripts' crossed-avatar handling runs at the <b>acceptance</b> (not at the viewer's arrival), so the controls the region left forwards reach the
    /// vehicle's script as <c>control</c> events through the window, whether the script was loaded by then or is still being loaded.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class RiderControlsAtACrossingTests
    {
        private string Vehicle()
        {
            return "default { state_entry() { llRequestPermissions(\"" + _riderId + "\", PERMISSION_TAKE_CONTROLS); } " +
                "run_time_permissions(integer p) { if (p & PERMISSION_TAKE_CONTROLS) { llTakeControls(CONTROL_FWD | CONTROL_BACK, TRUE, FALSE); llRegionSay(7, \"started\"); } } " +
                "control(key id, integer level, integer edge) { llRegionSay(7, \"control \" + (string)level + \" \" + (string)edge); } " +
                "touch_end(integer n) { llRegionSay(7, \"alive\"); } }";
        }

        private const uint AtPos = (uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;

        private UUID _item;
        private UUID _asset;
        private UUID _riderId;
        private CrossingRegion _left;
        private CrossingRegion _entered;
        private ulong _sender;
        private ScenePresence _rider;
        private MockClientAPI _riderClient;

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            _item = UUID.Random();
            _asset = UUID.Random();
            _riderId = UUID.Random();
        }

        [TearDown]
        public void TearDown()
        {
            _left?.Dispose();
            _entered?.Dispose();
        }

        private static ScenePresence Present(Scene scene, MockClientAPI client, bool child)
        {
            ScenePresence presence = new ScenePresence(scene, 256f, client) { UUID = client.AgentId, LocalId = 1000u + (uint)Random.Shared.Next(0, 100000), IsChildAgent = child };
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(presence, new Halcyon.Region.CoreModules.Agent.SceneView.SceneView(presence, false));
            typeof(ScenePresence).GetField("m_connection", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(presence, new Halcyon.Region.Framework.Connection.AvatarConnection(new AgentCircuitData { AgentID = client.AgentId, CapsPath = "caps-" + client.AgentId }, Halcyon.Region.Framework.Connection.EstablishedBy.Login));
            scene.SceneContents.AddScenePresence(presence);
            return presence;
        }

        /// <summary>The vehicle's script has taken its rider's controls in the region left and is stopped for the crossing: what the object's message carries.</summary>
        private byte[] LeaveWithTheDriversControls(out double stoppedMilliseconds)
        {
            _entered = new CrossingRegion(1001, "Entered");
            _left = new CrossingRegion(1000, "Left");
            _entered.Scene.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo> { new SimpleRegionInfo(1000, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1") });
            _sender = new SimpleRegionInfo(1000, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1").RegionHandle;

            _left.RezObject(_item, _asset, Vehicle());
            MockClientAPI driver = new MockClientAPI { AgentId = _riderId, Scene = _left.Scene };
            ScenePresence seated = Present(_left.Scene, driver, child: false);
            _left.Part.AddSeatedAvatar(seated, false);
            _left.StartScripts(ScriptStartFlags.None);
            Assert.That(_left.WaitFor("started"), Is.True, "the setup: the script runs in the region it starts in and takes the driver's controls\n" + _left.LogText());
            Assert.That(seated.ScriptedControlCount, Is.EqualTo(1), "the setup: the driver's controls are the script's; perms " + _left.Item.PermsGranter + " " + _left.Item.PermsMask + "\n" + _left.LogText());

            Assert.That(_left.Group.StartTransit(), Is.True);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => !Running(_left), 10000), Is.True, "the script stops when the transit begins");
            byte[] state = _left.Part.Inventory.GetBinaryScriptStates(StopScriptReason.None)[_item];
            stoppedMilliseconds = _left.Group.MillisecondsInTransit.Value;
            return state;
        }

        private bool Running(CrossingRegion region)
        {
            IDictionary<UUID, bool> running = region.Engine.GetScriptsRunning(new[] { _item });
            return running != null && running.TryGetValue(_item, out bool on) && on;
        }

        /// <summary>The object arrives in the region entered, as Scene.IncomingCreateObject puts it in: the scripts are started from the state it carries, and the load goes on in the engine.</summary>
        private void TheObjectArrives(byte[] state, double stoppedMilliseconds, bool waitForTheScript, bool presentTheRider = true)
        {
            _entered.RezObject(_item, _asset, Vehicle());
            _entered.Item.PermsGranter = _riderId;
            _entered.Item.PermsMask = ScriptBaseClass.PERMISSION_TAKE_CONTROLS;
            _entered.Part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { [_item] = state });
            _entered.Group.ScriptsStoppedByCrossing = CrossingStop.From(stoppedMilliseconds, System.Diagnostics.Stopwatch.GetTimestamp());
            _entered.Group.AvatarsToExpect = 1;
            _entered.Scene.EventManager.TriggerPrepareScriptPrograms(_entered.Group);
            _entered.StartScripts(ScriptStartFlags.FromCrossing);
            if (waitForTheScript)
                Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(_entered), 20000), Is.True, "the script runs in the region entered\n" + _entered.LogText());

            if (!presentTheRider)
                return;
            _riderClient = new MockClientAPI { AgentId = _riderId, Scene = _entered.Scene };
            _rider = Present(_entered.Scene, _riderClient, child: true);
        }

        private ChildAgentUpdate2Response AcceptTheRider(uint epoch)
        {
            AgentData data = new AgentData
            {
                AgentID = _riderId, RegionHandle = _sender, SessionID = UUID.Random(), Appearance = new AvatarAppearance(_riderId), Groups = new AgentGroupData[0],
                Anims = new[] { new Halcyon.Framework.Animation(UUID.Random(), 1, UUID.Zero) }, AgentPrefs = new AgentPreferencesData(), Throttles = new byte[28], CallbackURI = null,
                RemoteAgents = new List<RemotePresenceInfo>(), SerializedAttachments = null, Position = new Vector3(2f, 128f, 31f), Velocity = new Vector3(40f, 0f, 0f), Size = new Vector3(0f, 0f, 1.8f),
                BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity, ControlFlags = 0, AtAxis = Vector3.UnitX, LeftAxis = Vector3.UnitY, UpAxis = Vector3.UnitZ, Far = 64f,
                LocomotionFlags = AgentLocomotionFlags.Crossing, AuthorityEpoch = epoch, AuthorityChain = epoch == 0 ? 0UL : 0xC0FFEEUL,
                SatOnGroup = _entered.Group.UUID, SatOnPrim = _entered.Part.UUID, SatOnPrimOffset = new Vector3(0f, 0f, 0.5f),
                AgentDataCreatedOn = _rider.CrossingClock(),
            };
            return _entered.Scene.IncomingChildAgentDataUpdate2(data);
        }

        private ControlsOutcome ForwardTheDriversKey(uint sequence, uint flags, uint epoch = 5)
        {
            return _entered.Scene.IncomingForwardedControls(_riderId, new ControlsForwardMessage
            {
                SenderRegion = _sender, Epoch = epoch, Sequence = sequence, ControlFlags = flags,
                BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity,
                CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ, Far = 64f,
            });
        }

        private bool TheScriptSaid(string line, int milliseconds = 15000)
        {
            return System.Threading.SpinWait.SpinUntil(() => _entered.Said.Contains(line), milliseconds);
        }

        // ---- the controls reach the vehicle's script through the window ---------------------------------------------------------------------------

        [Test]
        public void ADriversKeyForwardedToTheAcceptedRiderIsAControlEventForTheVehiclesScript()
        {
            byte[] state = LeaveWithTheDriversControls(out double stopped);
            TheObjectArrives(state, stopped, waitForTheScript: true);
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0), "the setup: nothing is registered for a rider that has not been accepted");

            Assert.That(AcceptTheRider(5), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(System.Threading.SpinWait.SpinUntil(() => _rider.ScriptedControlCount == 1, 15000), Is.True, "the vehicle's script took the rider's controls again at the acceptance, with no viewer attached\n" + _entered.LogText());
            Assert.That(_rider.IsHeld, Is.True, "no viewer is attached: the rider is held (ADR 0048 point 3)");

            Assert.That(ForwardTheDriversKey(1, AtPos), Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(TheScriptSaid("control 1 1"), Is.True, "the driver's forward key reached the script as a control event (held 1, changed 1): said so " + string.Join("|", _entered.Said) + "\n" + _entered.LogText());

            Assert.That(ForwardTheDriversKey(2, 0), Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(TheScriptSaid("control 0 1"), Is.True, "and its release");
        }

        [Test]
        public void ARiderTheVehiclesMessageCarriesIsHeldAtTheAcceptanceAndTheDriversKeyReachesTheScript()
        {
            byte[] state = LeaveWithTheDriversControls(out double stopped);
            TheObjectArrives(state, stopped, waitForTheScript: true, presentTheRider: false);
            MockClientAPI standIn = null;
            _entered.Scene.HeldPresenceFactory = (entry, held) =>
            {
                standIn = new MockClientAPI { AgentId = entry.AgentId, Scene = _entered.Scene };
                _rider = Present(_entered.Scene, standIn, child: true);
                return _rider;
            };
            AgentData data = new AgentData
            {
                AgentID = _riderId, RegionHandle = _sender, SessionID = UUID.Random(), Appearance = new AvatarAppearance(_riderId), Groups = new AgentGroupData[0],
                Anims = new Halcyon.Framework.Animation[0], AgentPrefs = new AgentPreferencesData(), Throttles = new byte[28], RemoteAgents = new List<RemotePresenceInfo>(),
                Position = new Vector3(2f, 128f, 31f), Velocity = new Vector3(40f, 0f, 0f), Size = new Vector3(0f, 0f, 1.8f), BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity,
                AtAxis = Vector3.UnitX, LeftAxis = Vector3.UnitY, UpAxis = Vector3.UnitZ, Far = 64f, LocomotionFlags = AgentLocomotionFlags.Crossing, AuthorityEpoch = 5, AuthorityChain = 0xC0FFEEUL,
                SatOnGroup = _entered.Group.UUID, SatOnPrim = _entered.Part.UUID, SatOnPrimOffset = new Vector3(0f, 0f, 0.5f),
            };
            HeldRiderCarriage carriage = new HeldRiderCarriage();
            carriage.Entries.Add(new HeldRiderEntry
            {
                AgentId = _riderId, SessionId = data.SessionID, SeatPart = _entered.Part.UUID, State = data, TimeLeft = TimeSpan.FromSeconds(20),
                Circuit = new AgentCircuitData { AgentID = _riderId, SessionID = data.SessionID, SecureSessionID = UUID.Random(), CircuitCode = 91, CapsPath = "caps-held", FirstName = "Held", LastName = "Rider" },
            });

            _entered.Scene.TakeHeldRiders(_entered.Group, carriage);

            Assert.That(carriage.Taken, Is.EquivalentTo(new[] { _riderId }));
            Assert.That(_rider.IsHeld, Is.True, "held in the region entered: seated, no viewer attached");
            Assert.That(System.Threading.SpinWait.SpinUntil(() => _rider.ScriptedControlCount == 1, 15000), Is.True, "the vehicle's script took the rider's controls again, with no viewer attached\n" + _entered.LogText());
            Assert.That(ForwardTheDriversKey(1, AtPos), Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(TheScriptSaid("control 1 1"), Is.True, "the driver's forward key reached the script as a control event: said so " + string.Join("|", _entered.Said));
        }

        [Test]
        public void TheSameHoldsWhenTheRiderIsAcceptedBeforeTheScriptHasFinishedLoading()
        {
            byte[] state = LeaveWithTheDriversControls(out double stopped);
            TheObjectArrives(state, stopped, waitForTheScript: false);

            Assert.That(AcceptTheRider(5), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(System.Threading.SpinWait.SpinUntil(() => _rider.ScriptedControlCount == 1, 20000), Is.True, "the event the engine deferred until the script was ready registered the controls\n" + _entered.LogText());

            Assert.That(ForwardTheDriversKey(1, AtPos), Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(TheScriptSaid("control 1 1"), Is.True, "a control event: said so " + string.Join("|", _entered.Said));
        }

        [Test]
        public void ACrossingTheRegionLeftDidNotAcknowledgeLeavesTheControlsToTheRoot()
        {
            byte[] state = LeaveWithTheDriversControls(out double stopped);
            TheObjectArrives(state, stopped, waitForTheScript: true);

            Assert.That(AcceptTheRider(0), Is.EqualTo(ChildAgentUpdate2Response.Ok), "a region of the previous minor sends no epoch");
            System.Threading.Thread.Sleep(1000);
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0), "as 10.0.x: nothing is registered before the viewer arrives");
            Assert.That(ForwardTheDriversKey(1, AtPos), Is.Not.EqualTo(ControlsOutcome.Delivered));

            _rider.CompleteMovement();
            Assert.That(System.Threading.SpinWait.SpinUntil(() => _rider.ScriptedControlCount == 1, 15000), Is.True, "the root registers them, as it always did");
        }

        // ---- undone ---------------------------------------------------------------------------------------------------------------------------

        [Test]
        public void ACancelTakesTheRiderOffTheSeatAndTheScriptLosesItsControls()
        {
            byte[] state = LeaveWithTheDriversControls(out double stopped);
            TheObjectArrives(state, stopped, waitForTheScript: true);
            AcceptTheRider(5);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => _rider.ScriptedControlCount == 1, 15000), Is.True, "the setup\n" + _entered.LogText());
            Assert.That(ForwardTheDriversKey(1, AtPos), Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(TheScriptSaid("control 1 1"), Is.True, "the setup: the window works");

            Assert.That(_entered.Scene.IncomingCrossingCancel(_riderId, _sender, 0xC0FFEEUL, 5), Is.EqualTo(CrossingAnswer.Removed), "the held avatar is removed");

            Assert.That(_entered.Group.IsSeatedAnywhere(_riderId), Is.False, "the rider is not on the seat of a vehicle it did not arrive on");
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0), "no script holds the controls of an avatar that is not here");
            Assert.That(_entered.Item.PermsGranter, Is.EqualTo(_riderId), "the script keeps the permission it was granted: the undo of the acceptance leaves it as the crossing left it (ADR 0047 point 7)");
            Assert.That(_entered.Item.PermsMask & ScriptBaseClass.PERMISSION_TAKE_CONTROLS, Is.Not.EqualTo(0));
            int said = _entered.Said.Count(s => s.StartsWith("control"));
            _rider.SendControlToScripts(AtPos);
            System.Threading.Thread.Sleep(1000);
            Assert.That(_entered.Said.Count(s => s.StartsWith("control")), Is.EqualTo(said), "a key reaches no script");
            Assert.That(_entered.Scene.IncomingCrossingQuery(_riderId, _sender, 0xC0FFEEUL, 5), Is.EqualTo(CrossingAnswer.Unknown), "the region left may take the rider back");
        }

        [Test]
        public void AnUpdateOfAHeldRideWithNoEpochLeavesTheHoldAndTheTakeoverKeepsTheControls()
        {
            byte[] state = LeaveWithTheDriversControls(out double stopped);
            TheObjectArrives(state, stopped, waitForTheScript: true);
            AcceptTheRider(5);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => _rider.ScriptedControlCount == 1, 15000), Is.True, "the setup\n" + _entered.LogText());

            // an update of the same ride with no epoch: the avatar is a root here, and an update of a root is ignored (the hold is not undone: nothing would end it at the region left)
            Assert.That(AcceptTheRider(0), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(_rider.IsHeld, Is.True);
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(1));

            // and the viewer arrives: the takeover keeps the controls
            _rider.CompleteMovement();
            Assert.That(_rider.IsHeld, Is.False);
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(1), "the same registration");
            _rider.SendControlToScripts(AtPos);
            Assert.That(TheScriptSaid("control 1 1"), Is.True, "and a key reaches it: said so " + string.Join("|", _entered.Said));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ACancelBeforeTheScriptIsReadyAndACancelAfterItLeaveTheScriptInTheSameState(bool scriptReadyFirst)
        {
            byte[] state = LeaveWithTheDriversControls(out double stopped);
            TheObjectArrives(state, stopped, waitForTheScript: scriptReadyFirst);
            AcceptTheRider(5);
            if (scriptReadyFirst)
                Assert.That(System.Threading.SpinWait.SpinUntil(() => _rider.ScriptedControlCount == 1, 15000), Is.True, "the setup\n" + _entered.LogText());

            _entered.Scene.IncomingCrossingCancel(_riderId, _sender, 0xC0FFEEUL, 5);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(_entered), 20000), Is.True, "the script runs in the region entered");
            System.Threading.Thread.Sleep(1000);

            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0), "no controls held");
            Assert.That(_entered.Group.IsSeatedAnywhere(_riderId), Is.False);
            Assert.That(_entered.Item.PermsGranter, Is.EqualTo(_riderId), "the permission is the one the crossing left, either way");
            Assert.That(_entered.Item.PermsMask & ScriptBaseClass.PERMISSION_TAKE_CONTROLS, Is.Not.EqualTo(0));
            _rider.CompleteMovement();   // refused for a cancelled crossing: the rider stays a child
            Assert.That(_rider.IsChildAgent, Is.True);
        }

        [Test]
        public void ARideThatArrivesThroughTheAcceptanceHasOneRegistrationAndOneHandlerAndItsControlsStillWorkAtTheRoot()
        {
            byte[] state = LeaveWithTheDriversControls(out double stopped);
            TheObjectArrives(state, stopped, waitForTheScript: true);
            AcceptTheRider(5);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => _rider.ScriptedControlCount == 1, 15000), Is.True, "the setup\n" + _entered.LogText());
            Assert.That(HandlersOn("OnMustReleaseControls"), Is.EqualTo(1), "the setup: one handler to give the controls up on a stand");

            _rider.CompleteMovement();

            Assert.That(_rider.IsChildAgent, Is.False);
            System.Threading.Thread.Sleep(1000);   // a second ready event would arrive on the engine's thread
            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(1), "one registration, not two");
            Assert.That(HandlersOn("OnMustReleaseControls"), Is.EqualTo(1), "one handler");
            Assert.That(HandlersOn("OnMustWithdrawControls"), Is.EqualTo(1), "and one to take them back at an undo");
            _rider.SendControlToScripts(AtPos);
            Assert.That(TheScriptSaid("control 1 1"), Is.True, "and the driver's key reaches the script at the root: said so " + string.Join("|", _entered.Said));
        }

        private int HandlersOn(string eventName)
        {
            Delegate handler = (Delegate)typeof(ScenePresence).GetField(eventName, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(_rider);
            return handler == null ? 0 : handler.GetInvocationList().Length;
        }

        [Test]
        public void ACancelBeforeTheScriptIsReadyKeepsTheLateReadyEventFromTakingTheControls()
        {
            byte[] state = LeaveWithTheDriversControls(out double stopped);
            TheObjectArrives(state, stopped, waitForTheScript: false);

            AcceptTheRider(5);
            _entered.Scene.IncomingCrossingCancel(_riderId, _sender, 0xC0FFEEUL, 5);
            Assert.That(System.Threading.SpinWait.SpinUntil(() => Running(_entered), 20000), Is.True, "the script runs in the region entered");
            System.Threading.Thread.Sleep(1500);

            Assert.That(_rider.ScriptedControlCount, Is.EqualTo(0), "the script was ready only after the cancel: it must not take the controls of a rider that was taken off the seat");
            Assert.That(_entered.Group.IsSeatedAnywhere(_riderId), Is.False);
        }
    }
}
