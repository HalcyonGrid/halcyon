using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Physics;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The provisional root (ADR 0045 points 2, 6 and 7, handoff brief 63c-3 items 2, 3 and 5): the region entered simulates the avatar from the acceptance of the crossing's update with a character of its own, tells
    /// nobody, hands the character to the root when the viewer arrives, and removes it on a cancel or a time-out.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ProvisionalRootTests
    {
        private const uint Forward = (uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;
        private const ulong Chain = ControlsTestKit.Chain;

        private Scene _scene;
        private MockClientAPI _client;
        private ScenePresence _presence;
        private ulong _sender;
        private ulong _otherRegistered;
        private ulong _stranger;
        private long _clock = 1_000_000;       // the physics clock
        private long _provisionalClock = 5_000;   // the presence's own
        private uint _frame = 1;

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            ((JoltScene)_scene.PhysicsScene).CharacterClock = () => (ulong)Interlocked.Read(ref _clock);
            SimpleRegionInfo west = Neighbour(999, 1000);
            SimpleRegionInfo north = Neighbour(1000, 1001);
            _sender = west.RegionHandle;
            _otherRegistered = north.RegionHandle;
            _stranger = Neighbour(1002, 1000).RegionHandle;
            _scene.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo> { west, north });
            (_client, _presence) = NewChild();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private static SimpleRegionInfo Neighbour(uint x, uint y)
        {
            return new SimpleRegionInfo(x, y, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1");
        }

        private (MockClientAPI, ScenePresence) NewChild()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            ScenePresence presence = ControlsTestKit.Present(_scene, client, child: true);
            presence.ProvisionalClock = () => Interlocked.Read(ref _provisionalClock);
            return (client, presence);
        }

        private AgentData Update(UUID agent, uint epoch, uint controlFlags = 0, float suspended = 0f, Vector3? velocity = null, AgentLocomotionFlags flags = AgentLocomotionFlags.Crossing)
        {
            AgentData data = ControlsTestKit.CrossingUpdate(agent, _sender, epoch, flags, controlFlags);
            data.Position = new Vector3(128f, 100f, (float)_scene.Heightmap[128, 100] + 1.5f);
            data.Velocity = velocity ?? new Vector3(0f, 5f, 0f);
            data.SuspendedMilliseconds = suspended;
            data.BodyRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(Math.PI / 2));   // facing +Y
            data.HeadRotation = data.BodyRotation;
            data.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());   // a body with a hip height: a walk has a speed
            data.SerializedAttachments = null;   // none to rez: the root needs no serialization engine
            return data;
        }

        private ChildAgentUpdate2Response Cross(ScenePresence presence, UUID agent, uint epoch, uint controlFlags = 0, float suspended = 0f, Vector3? velocity = null)
        {
            AgentData data = Update(agent, epoch, controlFlags, suspended, velocity);
            data.AgentDataCreatedOn = presence.CrossingClock();
            return _scene.IncomingChildAgentDataUpdate2(data);
        }

        private void Step(int frames)
        {
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                ((JoltScene)_scene.PhysicsScene).QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                {
                    for (int i = 0; i < frames; i++)
                    {
                        Interlocked.Add(ref _clock, JoltScene.TIMESTEP);
                        scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, _frame++, false);
                    }
                    done.Set();
                }));
                Assert.That(done.Wait(30000), Is.True, "the physics steps did not run");
            }
        }

        private static float Speed(ScenePresence presence)
        {
            Vector3 v = presence.PhysicsActor.Velocity;
            return new Vector3(v.X, v.Y, 0f).Length();
        }

        // ---- item 2: the character starts at the acceptance ------------------------------------------------------------------------------

        [Test]
        public void AnAcceptedCrossingStartsACharacterAtTheMovedOnPositionAndTheAvatarIsStillAChild()
        {
            Assert.That(Cross(_presence, _client.AgentId, epoch: 5, suspended: 200f), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            Assert.That(_presence.IsProvisionalRoot, Is.True);
            Assert.That(_presence.IsChildAgent, Is.True, "every viewer-facing question still sees a child");
            Assert.That(_presence.PhysicsActor, Is.Not.Null);
            Assert.That(_presence.PhysicsActor.Position.Y, Is.EqualTo(101f).Within(0.01f), "5 m/s for the 200 ms it was suspended");
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.Started), Is.EqualTo(1));
        }

        [Test]
        public void ACrossingWithNoEpochATeleportAndASeatedAvatarGetNoCharacter()
        {
            Assert.That(Cross(_presence, _client.AgentId, epoch: 0), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(_presence.IsProvisionalRoot, Is.False, "a region of the previous minor sends no epoch: today's crossing");
            Assert.That(_presence.PhysicsActor, Is.Null);

            (MockClientAPI tpClient, ScenePresence tp) = NewChild();
            AgentData teleport = Update(tpClient.AgentId, 5, flags: AgentLocomotionFlags.Teleport);
            Assert.That(_scene.IncomingChildAgentDataUpdate2(teleport), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(tp.IsProvisionalRoot, Is.False, "a teleport keeps the dead reckoning");

            (MockClientAPI seatedClient, ScenePresence seated) = NewChild();
            AgentData ride = Update(seatedClient.AgentId, 5);
            ride.SatOnGroup = UUID.Random();
            _scene.IncomingChildAgentDataUpdate2(ride);
            Assert.That(seated.IsProvisionalRoot, Is.False, "the object's physics carries a seated avatar");
        }

        [Test]
        public void TheUpdatesControlsRunTheCharacterAStopHoldsNoKeyAndTheCharacterStops()
        {
            Cross(_presence, _client.AgentId, epoch: 5, controlFlags: 0);
            _presence.UpdateMovement();
            Step(90);

            Assert.That(_presence.PhysicsActor.Position.Y - 100f, Is.LessThan(2.5f), "the viewer had let go of the keys: the character brakes from 5 m/s (unbraked it would have gone 6.75 m)");
        }

        [Test]
        public void AForwardedControlRunsTheCharacterBeforeTheViewerHasArrived()
        {
            Cross(_presence, _client.AgentId, epoch: 5, controlFlags: 0, velocity: Vector3.Zero);
            Step(30);
            float startY = _presence.PhysicsActor.Position.Y;
            Assert.That(Math.Abs(startY - 100f), Is.LessThan(1f), "it stood");

            ControlsOutcome outcome = _scene.IncomingForwardedControls(_client.AgentId, new ControlsForwardMessage
            {
                SenderRegion = _sender, Epoch = 5, Sequence = 1, ControlFlags = Forward,
                BodyRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(Math.PI / 2)), HeadRotation = Quaternion.Identity,
                CameraAtAxis = Vector3.UnitY, CameraLeftAxis = -Vector3.UnitX, CameraUpAxis = Vector3.UnitZ, Far = 64f,
            });
            _presence.UpdateMovement();
            Step(90);

            Assert.That(outcome, Is.EqualTo(ControlsOutcome.Delivered));
            Assert.That(_presence.PhysicsActor.Position.Y - startY, Is.GreaterThan(0.8f), "a walk along +Y (1.5 m/s, from rest), set going by the viewer's key");
        }

        [Test]
        public void NobodyIsToldOfTheProvisionalAvatar()
        {
            (MockClientAPI watcherClient, ScenePresence watcher) = NewChild();
            watcher.IsChildAgent = false;
            int before = watcherClient.AvatarTerseUpdatesSent;
            int ownBefore = _client.AvatarTerseUpdatesSent;

            Cross(_presence, _client.AgentId, epoch: 5, controlFlags: Forward);
            _presence.UpdateMovement();
            _presence.SendTerseUpdateToAllClients();
            Step(30);
            _presence.Update();

            Assert.That(watcherClient.AvatarTerseUpdatesSent, Is.EqualTo(before), "another viewer in the region sees the avatar from its root, not before");
            Assert.That(_client.AvatarTerseUpdatesSent, Is.EqualTo(ownBefore), "and the avatar's own viewer is sent nothing about it");
        }

        [Test]
        public void TheCharacterIsKeptInsideTheRegionAndNoBorderCrossingRunsForIt()
        {
            Cross(_presence, _client.AgentId, epoch: 5, controlFlags: Forward, velocity: new Vector3(0f, 5f, 0f));
            _presence.PhysicsActor.Position = new Vector3(-3f, 100f, _presence.PhysicsActor.Position.Z);

            _presence.Update();

            Assert.That(_presence.PhysicsActor.Position.X, Is.GreaterThanOrEqualTo(0f), "put back inside by the heartbeat");
            Assert.That(_presence.IsProvisionalRoot, Is.True, "and it is no second crossing");
        }

        // ---- the viewer arrives: the root takes the character ---------------------------------------------------------------------------

        [Test]
        public void TheRootTakesTheCharactersPoseWithNoDeadReckoningAndAddsNoSecondCharacter()
        {
            Cross(_presence, _client.AgentId, epoch: 5, controlFlags: 0, velocity: new Vector3(0f, 5f, 0f));
            JoltCharacter character = _presence.PhysicsActor;
            Step(15);
            Vector3 where = character.Position;
            ulong later = _presence.CrossingClock() + 2000;   // the viewer arrives 2 s later: the old dead reckoning would add 10 m
            _presence.CrossingClock = () => later;

            SceneObjectPart parent = _presence.MakeRootAgent(_presence.AbsolutePosition);
            _presence.PostProcessMakeRootAgent(parent, false);

            Assert.That(_presence.IsChildAgent, Is.False);
            Assert.That(_presence.IsProvisionalRoot, Is.False);
            Assert.That(_presence.PhysicsActor, Is.SameAs(character), "the same body, not a second one");
            Assert.That(_presence.AbsolutePosition.Y, Is.EqualTo(where.Y).Within(0.5f), "its own pose, not dead reckoned");
            Assert.That(character.LocalID, Is.EqualTo(_presence.LocalId), "under the id the root has");
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.Taken), Is.EqualTo(1));
        }

        [Test]
        public void AnArrivalWithNoProvisionalCharacterIsDeadReckonedAndGetsItsCharacterAsEver()
        {
            Cross(_presence, _client.AgentId, epoch: 0, velocity: new Vector3(0f, 5f, 0f));

            SceneObjectPart parent = _presence.MakeRootAgent(_presence.AbsolutePosition);
            _presence.PostProcessMakeRootAgent(parent, false);

            Assert.That(_presence.IsChildAgent, Is.False);
            Assert.That(_presence.PhysicsActor, Is.Not.Null, "the character of today's arrival");
        }

        // ---- a teleport is no crossing: a stale provisional character of an earlier crossing is not its pose ---------------------------

        [Test]
        public void ATeleportIntoARegionHoldingAStaleProvisionalCharacterLandsWhereTheTeleportSaysAndNotAtTheCharactersPose()
        {
            Cross(_presence, _client.AgentId, epoch: 5, velocity: new Vector3(0f, 5f, 0f));
            Assert.That(_presence.IsProvisionalRoot, Is.True);

            AgentData teleport = Update(_client.AgentId, 6, flags: AgentLocomotionFlags.Teleport);
            teleport.Position = new Vector3(40f, 40f, (float)_scene.Heightmap[40, 40] + 1.5f);
            Assert.That(_scene.IncomingChildAgentDataUpdate2(teleport), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(_presence.IsProvisionalRoot, Is.False, "the crossing's character is not the teleport's");
            Step(5);
            _presence.Update();

            SceneObjectPart parent = _presence.MakeRootAgent(_presence.AbsolutePosition);
            _presence.PostProcessMakeRootAgent(parent, false);

            Assert.That(_presence.AbsolutePosition.X, Is.EqualTo(40f).Within(1f), "where the teleport put it");
            Assert.That(_presence.PhysicsActor.Position.X, Is.EqualTo(40f).Within(1f), "and its body is there too");
        }

        [Test]
        public void ACharacterThatSomehowSurvivesToAnArrivalByTeleportIsNotTaken()
        {
            Cross(_presence, _client.AgentId, epoch: 5, velocity: new Vector3(0f, 5f, 0f));
            // the flags of the avatar's last update say teleport while the character of a crossing is still there (whatever left it): the arrival itself checks the flags
            typeof(ScenePresence).GetField("m_locomotionFlags", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(_presence, AgentLocomotionFlags.Teleport);
            Vector3 teleportedTo = new Vector3(40f, 40f, (float)_scene.Heightmap[40, 40] + 1.5f);

            SceneObjectPart parent = _presence.MakeRootAgent(teleportedTo);
            _presence.PostProcessMakeRootAgent(parent, false);

            Assert.That(_presence.AbsolutePosition.X, Is.EqualTo(40f).Within(1f), "dead reckoned from where the teleport put it, not the pose of a character of another crossing");
            Assert.That(_presence.PhysicsActor.Position.X, Is.EqualTo(40f).Within(1f));
        }

        // ---- item 3: the cancel and the time-out ------------------------------------------------------------------------------------------

        [Test]
        public void ACancelFromTheSenderOfTheEpochRemovesTheCharacterAndKeepsTheChild()
        {
            Cross(_presence, _client.AgentId, epoch: 5);

            CrossingAnswer answer = _scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5);

            Assert.That(answer, Is.EqualTo(CrossingAnswer.Removed));
            Assert.That(_presence.IsProvisionalRoot, Is.False);
            Assert.That(_presence.PhysicsActor, Is.Null);
            Assert.That(_presence.IsChildAgent, Is.True);
            Assert.That(_presence.HasOpenIncomingControlsWindow, Is.False, "the crossing is taken back: no more controls for it");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown));
        }

        [Test]
        public void ACancelNeverTakesARootBackToAChild()
        {
            Cross(_presence, _client.AgentId, epoch: 5);
            SceneObjectPart parent = _presence.MakeRootAgent(_presence.AbsolutePosition);
            _presence.PostProcessMakeRootAgent(parent, false);

            CrossingAnswer answer = _scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5);

            Assert.That(answer, Is.EqualTo(CrossingAnswer.Nothing));
            Assert.That(_presence.IsChildAgent, Is.False);
            Assert.That(_presence.PhysicsActor, Is.Not.Null);
        }

        [Test]
        public void ACancelBeforeItsUpdateRecordsBothChainAndEpochSoTheLateUpdateIsRefusedAndAnotherIsNot()
        {
            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Recorded));

            Assert.That(Cross(_presence, _client.AgentId, epoch: 5), Is.EqualTo(ChildAgentUpdate2Response.AccessDenied), "the update that comes late is refused");
            Assert.That(_presence.IsProvisionalRoot, Is.False);
            Assert.That(_presence.Authority.Epoch, Is.EqualTo(0u), "and nothing was recorded for it");
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.RefusedAfterCancel), Is.EqualTo(1));

            AgentData otherChain = Update(_client.AgentId, 5);
            otherChain.AuthorityChain = Chain + 1;
            Assert.That(_scene.IncomingChildAgentDataUpdate2(otherChain), Is.EqualTo(ChildAgentUpdate2Response.Ok), "the same epoch of another chain is another crossing");
            Assert.That(Cross(_presence, _client.AgentId, epoch: 6), Is.EqualTo(ChildAgentUpdate2Response.Ok), "and a retry with a higher epoch of the cancelled chain is taken");
        }

        [Test]
        public void ACancelThatFailsItsChecksChangesAndRecordsNothing()
        {
            Cross(_presence, _client.AgentId, epoch: 5);

            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _stranger, Chain, 5), Is.EqualTo(CrossingAnswer.Refused), "a region the grid does not know");
            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _otherRegistered, Chain, 5), Is.EqualTo(CrossingAnswer.Refused), "a registered region that did not send this crossing");
            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _scene.RegionInfo.RegionHandle, Chain, 5), Is.EqualTo(CrossingAnswer.Refused), "this region itself");
            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 0), Is.EqualTo(CrossingAnswer.Refused), "no epoch");
            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 4), Is.EqualTo(CrossingAnswer.Nothing), "an older epoch of the chain");
            Assert.That(_scene.IncomingCrossingCancel(UUID.Random(), _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Nothing), "an avatar with no presence here: nothing recorded");

            Assert.That(_presence.IsProvisionalRoot, Is.True, "the crossing is untouched");
            Assert.That(_presence.IsCrossingCancelled(Chain, 5, _sender), Is.False);
            Assert.That(_presence.IsCrossingCancelled(Chain, 4, _sender), Is.False);
        }

        [Test]
        public void WithNoCompleteAgentMovementWithinTheTimeOutTheCharacterIsRemovedByTheRegionAlone()
        {
            Cross(_presence, _client.AgentId, epoch: 5);

            long timeout = (long)ProvisionalRules.Timeout.TotalMilliseconds;
            Interlocked.Add(ref _provisionalClock, timeout - 1_000);
            _presence.Update();
            Assert.That(_presence.IsProvisionalRoot, Is.True, "a second before the time-out");

            Interlocked.Add(ref _provisionalClock, 1_001);
            _presence.Update();

            Assert.That(_presence.IsProvisionalRoot, Is.False);
            Assert.That(_presence.PhysicsActor, Is.Null);
            Assert.That(_presence.IsChildAgent, Is.True);
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.TimedOut), Is.EqualTo(1));
        }

        // ---- the time-out's tombstone: the viewer that comes late is refused, because the region left is told the crossing is unknown ----

        [Test]
        public void ALateCompleteAgentMovementAfterTheTimeOutIsRefusedAndTheAvatarStaysAChild()
        {
            Cross(_presence, _client.AgentId, epoch: 5);
            Interlocked.Add(ref _provisionalClock, (long)ProvisionalRules.Timeout.TotalMilliseconds + 1);
            _presence.Update();
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown), "the region left is told: no such crossing, it may take the avatar back");

            _presence.CompleteMovement();

            Assert.That(_presence.IsChildAgent, Is.True, "this region does not make a second root: the region left is the avatar's root");
            Assert.That(_presence.PhysicsActor, Is.Null);
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(0), "and the viewer is told nothing: no AgentMovementComplete, so its own region does not change");
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.ArrivalRefused), Is.EqualTo(1));
        }

        [Test]
        public void ACompleteAgentMovementAfterACancelIsRefusedToo()
        {
            Cross(_presence, _client.AgentId, epoch: 5);
            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Removed));

            _presence.CompleteMovement();

            Assert.That(_presence.IsChildAgent, Is.True);
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(0));
        }

        [Test]
        public void ANewerCrossingAfterATombstoneIsTakenAndItsArrivalIsNotRefused()
        {
            Cross(_presence, _client.AgentId, epoch: 5);
            Interlocked.Add(ref _provisionalClock, (long)ProvisionalRules.Timeout.TotalMilliseconds + 1);
            _presence.Update();

            Assert.That(Cross(_presence, _client.AgentId, epoch: 6), Is.EqualTo(ChildAgentUpdate2Response.Ok), "the avatar crosses again");
            _presence.CompleteMovement();

            Assert.That(_presence.IsChildAgent, Is.False, "an arrival of a crossing nobody cancelled");
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(1));
        }

        [Test]
        public void TheTombstonesAreKeyedByTheCrossingAndBounded()
        {
            ulong other = _otherRegistered;
            for (uint epoch = 1; epoch <= 3; epoch++)
                _scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, epoch);
            _scene.IncomingCrossingCancel(_client.AgentId, other, Chain, 1);

            Assert.That(_presence.IsCrossingCancelled(Chain, 1, _sender), Is.True, "every crossing's own record is kept, not one slot per avatar");
            Assert.That(_presence.IsCrossingCancelled(Chain, 3, _sender), Is.True);
            Assert.That(_presence.IsCrossingCancelled(Chain, 1, other), Is.True, "another sender's crossing of the same number is another record");
            Assert.That(_presence.IsCrossingCancelled(Chain, 4, _sender), Is.False);

            for (uint epoch = 10; epoch < 10 + 2 * ScenePresence.MaxCrossingTombstones; epoch++)
                _scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, epoch);
            Assert.That(_presence.IsCrossingCancelled(Chain, 1, _sender), Is.False, "the oldest are dropped: a bounded list");
            Assert.That(_presence.IsCrossingCancelled(Chain, 10 + 2 * ScenePresence.MaxCrossingTombstones - 1, _sender), Is.True);
        }

        [Test]
        public void ATombstoneIsForgottenAfter60Seconds()
        {
            _scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5);
            Interlocked.Add(ref _provisionalClock, 59_000);
            Assert.That(_presence.IsCrossingCancelled(Chain, 5, _sender), Is.True);
            Interlocked.Add(ref _provisionalClock, 2_000);
            Assert.That(_presence.IsCrossingCancelled(Chain, 5, _sender), Is.False);
        }

        // ---- the start of the character -------------------------------------------------------------------------------------------------

        [Test]
        public void TheCharacterStartsAboveTheGroundAsTheRootsDoesWhenTheUpdatesPositionIsInsideIt()
        {
            AgentData update = Update(_client.AgentId, 5, velocity: Vector3.Zero);
            float ground = (float)_scene.Heightmap[128, 100];
            update.Position = new Vector3(128f, 100f, ground - 5f);
            update.AgentDataCreatedOn = _presence.CrossingClock();

            Assert.That(_scene.IncomingChildAgentDataUpdate2(update), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            Assert.That(_presence.PhysicsActor.Position.Z, Is.GreaterThanOrEqualTo(ground), "the lift MakeRootAgent applies to an arrival under the terrain");
        }

        [Test]
        public void ARetryOfTheCrossingReplacesTheStateKeepsTheVelocityAndIsCounted()
        {
            Cross(_presence, _client.AgentId, epoch: 5, velocity: new Vector3(0f, 5f, 0f));
            Cross(_presence, _client.AgentId, epoch: 6, velocity: new Vector3(0f, 5f, 0f));

            Assert.That(_presence.IsProvisionalRoot, Is.True);
            Assert.That(_presence.ProvisionalEpoch, Is.EqualTo(6u));
            Assert.That(_presence.PhysicsActor.Velocity.Y, Is.EqualTo(5f).Within(0.5f), "the retry's update carries the velocity, and replacing a body must not zero it");
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.Started), Is.EqualTo(2));
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.Replaced), Is.EqualTo(1), "the earlier state was replaced, so 'started minus the ends' still counts the avatars running");
        }

        [Test]
        public void AProvisionalAvatarCannotBeDamagedBecauseNoViewerIsAttachedToIt()
        {
            _presence.Invulnerable = false;   // left over from an earlier stay in a parcel that allows damage
            Assert.That(_presence.CanBeDamaged, Is.True);

            Cross(_presence, _client.AgentId, epoch: 5);

            Assert.That(_presence.CanBeDamaged, Is.False);
        }

        [Test]
        public void AChildPresenceSendsNoTerseUpdateToAnyone()
        {
            (MockClientAPI watcherClient, ScenePresence watcher) = NewChild();
            watcher.IsChildAgent = false;
            int before = watcherClient.AvatarTerseUpdatesSent;

            _presence.SendTerseUpdateToAllClients();   // a child that is not provisional either

            Assert.That(watcherClient.AvatarTerseUpdatesSent, Is.EqualTo(before));
        }

        // ---- the race between the time-out and the viewer's arrival -------------------------------------------------------------------

        [Test]
        public void AnArrivalThatInterleavesWithATimeOutLeavesARootWithItsOwnCharacter()
        {
            Cross(_presence, _client.AgentId, epoch: 5, velocity: new Vector3(0f, 5f, 0f));
            SceneObjectPart arrived = null;
            // the viewer's CompleteAgentMovement runs exactly between the time-out's taking of the state and its removal of the character
            _presence.AfterProvisionalCaptured = () =>
            {
                _presence.AfterProvisionalCaptured = null;
                arrived = _presence.MakeRootAgent(_presence.AbsolutePosition);
                _presence.PostProcessMakeRootAgent(arrived, false);
            };
            Interlocked.Add(ref _provisionalClock, 31_000);

            _presence.Update();

            Assert.That(_presence.IsChildAgent, Is.False, "the viewer arrived");
            Assert.That(_presence.PhysicsActor, Is.Not.Null, "and the root has a body: the time-out removed only the character it had taken");
        }

        // ---- item 5: the bound -------------------------------------------------------------------------------------------------------------

        [Test]
        public void ARegionHoldsAtMost64ProvisionalAvatarsAndRefusesTheNextBeforeAnythingChanges()
        {
            (MockClientAPI firstClient, ScenePresence first) = (_client, _presence);
            Assert.That(Cross(first, firstClient.AgentId, epoch: 5), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            for (int i = 1; i < ProvisionalRules.PerRegion; i++)
            {
                (MockClientAPI client, ScenePresence presence) = NewChild();
                Assert.That(Cross(presence, client.AgentId, epoch: 5), Is.EqualTo(ChildAgentUpdate2Response.Ok), "avatar " + i);
            }

            // the windows of the first crossings are over (5 s), the provisional avatars are not (10 s)
            foreach (ScenePresence p in _scene.GetScenePresences())
                p.CloseIncomingControlsWindow();

            (MockClientAPI last, ScenePresence over) = NewChild();
            ChildAgentUpdate2Response answer = Cross(over, last.AgentId, epoch: 5);

            Assert.That(answer, Is.EqualTo(ChildAgentUpdate2Response.AccessDenied), "the region left bounces it");
            Assert.That(over.IsProvisionalRoot, Is.False);
            Assert.That(over.Authority.Epoch, Is.EqualTo(0u), "no epoch recorded, no window opened");
            Assert.That(over.HasOpenIncomingControlsWindow, Is.False);
            Assert.That(over.PhysicsActor, Is.Null);
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.OverCap), Is.EqualTo(1));

            // an avatar that is one of the 64 may cross again (a retry with a higher epoch): it is not counted twice
            Assert.That(Cross(first, firstClient.AgentId, epoch: 6), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(Cross(first, firstClient.AgentId, epoch: 7), Is.EqualTo(ChildAgentUpdate2Response.Ok), "and one of the 64 retrying is not over the cap");
        }

        [Test]
        public void AQueryOfAnAvatarThatIsAlreadyARootAnswersRootWhateverWasRecordedAboutItsCrossingWhileItWasAChild()
        {
            // a crossing that was taken and had no character (a seated avatar), cancelled while it was a child (recorded), and a viewer that arrived all the same
            AgentData ride = Update(_client.AgentId, 5);
            ride.SatOnGroup = UUID.Random();
            Assert.That(_scene.IncomingChildAgentDataUpdate2(ride), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Nothing));
            Assert.That(_presence.IsCrossingCancelled(Chain, 5, _sender), Is.True);
            _presence.IsChildAgent = false;

            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Root));
        }

        // ---- item 4, the region entered's side: the query ------------------------------------------------------------------------------------

        [Test]
        public void TheQueryAnswersProvisionalRootOrUnknownAndRefusesWhatFailsItsChecks()
        {
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown), "no crossing yet");

            Cross(_presence, _client.AgentId, epoch: 5);
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Provisional));
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 4), Is.EqualTo(CrossingAnswer.Unknown), "another epoch");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain + 1, 5), Is.EqualTo(CrossingAnswer.Unknown), "another chain");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _otherRegistered, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown), "not the crossing's sender");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _stranger, Chain, 5), Is.EqualTo(CrossingAnswer.Refused), "not registered");

            SceneObjectPart parent = _presence.MakeRootAgent(_presence.AbsolutePosition);
            _presence.PostProcessMakeRootAgent(parent, false);
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Root));
        }

        // ---- a crossing this region took and the avatar has gone on from: never "unknown" (review of 63c-3, round 2, item 1) ------------------

        /// <summary>The avatar crossed in from the sender with epoch 5, the viewer arrived (a root), and the release was lost.</summary>
        private void TakeTheCrossingAndBecomeRoot()
        {
            Assert.That(Cross(_presence, _client.AgentId, epoch: 5), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            _presence.CompleteMovement();
            Assert.That(_presence.IsChildAgent, Is.False, "the viewer arrived");
        }

        [Test]
        public void ACrossingTakenAndGoneOnToAnotherRegionOrBackIsAnsweredSupersededNeverUnknown()
        {
            TakeTheCrossingAndBecomeRoot();
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Root), "still the root of that crossing");

            // the avatar crosses on (to a third region, or back to the sender): this region sends with the next epoch of the chain, and holds it
            _presence.Authority.NextForSending(_scene.RegionInfo.RegionHandle);

            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Superseded), "this region took epoch 5: the region left must not take the avatar back");
        }

        [Test]
        public void ACrossingTakenAndGoneOnByATeleportWhoseCloseHasRemovedThePresenceIsAnsweredSuperseded()
        {
            TakeTheCrossingAndBecomeRoot();
            _presence.Authority.NextForSending(_scene.RegionInfo.RegionHandle);
            _scene.RemoveClient(_client.AgentId);
            Assert.That(_scene.GetScenePresence(_client.AgentId), Is.Null, "the presence is closed");

            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Superseded));
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 4), Is.EqualTo(CrossingAnswer.Unknown), "another epoch was not taken");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _otherRegistered, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown), "another sender's crossing of the same number was not taken");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain + 1, 5), Is.EqualTo(CrossingAnswer.Unknown), "another chain");
        }

        [Test]
        public void AClosedPresenceThatTookNothingStaysUnknownAndSoDoesAHigherEpochThatWasNeverTaken()
        {
            // never had it: a region that restarted, or never took the crossing, answers unknown (the one residual of "never two roots", docs/crossings.md)
            Assert.That(_scene.IncomingCrossingQuery(UUID.Random(), _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown));

            // epoch 5 was cancelled here and never taken; epoch 7 was taken: holding a higher epoch of the chain is not proof that 5 was taken
            Cross(_presence, _client.AgentId, epoch: 5);
            Assert.That(_scene.IncomingCrossingCancel(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Removed));
            Cross(_presence, _client.AgentId, epoch: 7);
            _presence.CompleteMovement();
            Assert.That(_presence.IsChildAgent, Is.False);
            _presence.Authority.NextForSending(_scene.RegionInfo.RegionHandle);

            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown), "refused here, so the region left may take the avatar back");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 7), Is.EqualTo(CrossingAnswer.Superseded));
        }

        [Test]
        public void TheRecordOfATakenCrossingIsForgottenAfter60SecondsAndBounded()
        {
            long clock = 1_000;
            _scene.TakenCrossings.Clock = () => Interlocked.Read(ref clock);
            TakeTheCrossingAndBecomeRoot();
            _presence.Authority.NextForSending(_scene.RegionInfo.RegionHandle);
            _scene.RemoveClient(_client.AgentId);

            Interlocked.Add(ref clock, 59_000);
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Superseded));
            Interlocked.Add(ref clock, 2_000);
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown), "a record that old is of no use to a region left that decided long ago");

            for (int i = 0; i < ProvisionalRules.MaxTakenCrossings + 10; i++)
                _scene.TakenCrossings.Record(UUID.Random(), _sender, Chain, 5);
            Assert.That(_scene.TakenCrossings.Count, Is.EqualTo(ProvisionalRules.MaxTakenCrossings), "bounded: the oldest are dropped");
        }

        // ---- the arrival and the time-out (review of 63c-3, round 2, item 2) -----------------------------------------------------------------

        [Test]
        public void ATimeOutThatFiresBetweenTheArrivalsCheckAndTheTakeOfTheCharacterStillRefusesTheArrival()
        {
            Cross(_presence, _client.AgentId, epoch: 5);
            // the arrival's first check has passed (the crossing is not tombstoned yet); the heartbeat's time-out then runs to its end, before the arrival takes the state
            _presence.AfterArrivalCheck = () =>
            {
                _presence.AfterArrivalCheck = null;
                Interlocked.Add(ref _provisionalClock, (long)ProvisionalRules.Timeout.TotalMilliseconds + 1);
                _presence.Update();
            };

            _presence.CompleteMovement();

            Assert.That(_presence.IsChildAgent, Is.True, "no second root: the region left is told unknown and takes the avatar back");
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(0), "and the viewer is sent no AgentMovementComplete");
            Assert.That(_presence.PhysicsActor, Is.Null, "the dead-reckoned character of a root was never made");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown));
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.ArrivalRefused), Is.EqualTo(1));

            // and a retry's arrival is not taken for a duplicate
            Assert.That(Cross(_presence, _client.AgentId, epoch: 6), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            _presence.CompleteMovement();
            Assert.That(_presence.IsChildAgent, Is.False);
        }

        // ---- a crossing taken with no character (seated, a bot) times out like the others (review of 63c-3, round 2, item 3) -----------------

        private ChildAgentUpdate2Response CrossSeated(uint epoch)
        {
            AgentData ride = Update(_client.AgentId, epoch);
            ride.SatOnGroup = UUID.Random();
            ride.AgentDataCreatedOn = _presence.CrossingClock();
            return _scene.IncomingChildAgentDataUpdate2(ride);
        }

        [Test]
        public void ASeatedCrossingWithNoCharacterIsAnsweredProvisionalAndThenUnknownAfterTheSameTimeOut()
        {
            Assert.That(CrossSeated(5), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(_presence.IsProvisionalRoot, Is.False, "no character for a seated avatar");
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Provisional));

            long timeout = (long)ProvisionalRules.Timeout.TotalMilliseconds;
            Interlocked.Add(ref _provisionalClock, timeout - 1_000);
            _presence.Update();
            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Provisional), "a second before the time-out");

            Interlocked.Add(ref _provisionalClock, 1_001);
            _presence.Update();

            Assert.That(_scene.IncomingCrossingQuery(_client.AgentId, _sender, Chain, 5), Is.EqualTo(CrossingAnswer.Unknown), "the region left may roll back, as 10.0.x did");
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.TimedOut), Is.EqualTo(1));
            _presence.CompleteMovement();
            Assert.That(_presence.IsChildAgent, Is.True, "and a late arrival of that crossing is refused");
            Assert.That(_client.MovedIntoRegion, Is.EqualTo(0));
        }

        [Test]
        public void ARetryOfASeatedCrossingReplacesTheWatchAndTheTimeOutCountsFromTheRetry()
        {
            (MockClientAPI otherClient, ScenePresence other) = NewChild();
            AgentData first = Update(otherClient.AgentId, 5);
            first.SatOnGroup = UUID.Random();
            first.AgentDataCreatedOn = other.CrossingClock();
            _scene.IncomingChildAgentDataUpdate2(first);
            Interlocked.Add(ref _provisionalClock, 25_000);
            AgentData retry = Update(otherClient.AgentId, 6);
            retry.SatOnGroup = UUID.Random();
            retry.AgentDataCreatedOn = other.CrossingClock();
            _scene.IncomingChildAgentDataUpdate2(retry);
            Interlocked.Add(ref _provisionalClock, 25_000);
            other.Update();
            Assert.That(_scene.IncomingCrossingQuery(otherClient.AgentId, _sender, Chain, 6), Is.EqualTo(CrossingAnswer.Provisional), "30 s from the retry, not from the first try");
        }
    }
}
