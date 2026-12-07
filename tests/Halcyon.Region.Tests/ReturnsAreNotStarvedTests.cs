using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A claim (a take, a return, a delete, a wear) is refused while a no-copy item is being moved out of the object's contents, and a script that rezzes a no-copy item over and over (a rez that is then
    /// refused holds the count too) keeps the count above zero most of the time: every pass of a parcel, estate or automatic return skipped the object, and a manual return or delete was told "operation
    /// aborted". A refused claim now makes itself pending (no new move out starts) and waits a moment for the ones in flight to end, so a return claims the object within a bounded time whatever the
    /// object's scripts do; and the pending state ends when the claim is made, or after a short bound, so that it cannot hold back the owner's own rezzes.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ReturnsAreNotStarvedTests
    {
        private Scene m_scene;
        private MockClientAPI m_client;
        private UUID m_owner;
        private object m_deleter;
        private int m_savedWait;
        private int m_savedPending;

        [SetUp]
        public void SetUp()
        {
            m_savedWait = SceneObjectGroup.ClaimWaitMilliseconds;
            m_savedPending = SceneObjectGroup.ClaimPendingMilliseconds;

            m_scene = SceneHelper.CreateFullScene(0, 1000, 1000, null, null, null, new RecordingDataStore());
            m_owner = UUID.Random();
            m_client = new MockClientAPI { AgentId = m_owner, Scene = m_scene };

            m_deleter = typeof(Scene).GetField("m_asyncSceneObjectDeleter", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(m_scene);
            m_deleter.GetType().GetField("Enabled").SetValue(m_deleter, false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneObjectGroup.ClaimWaitMilliseconds = m_savedWait;
            SceneObjectGroup.ClaimPendingMilliseconds = m_savedPending;
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Group(string name)
        {
            SceneObjectPart root = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f + 3 * m_scene.GetEntities().Count, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = name, OwnerID = m_owner, CreatorID = m_owner };
            SceneObjectGroup group = new SceneObjectGroup(root);
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        /// <summary>A script that rezzes a no-copy item in a loop: each rez holds the count for <paramref name="holdMilliseconds"/> and the next starts at once.</summary>
        private static (Thread thread, Action stop) Griefer(SceneObjectGroup group, int holdMilliseconds)
        {
            bool stopped = false;
            Thread thread = new Thread(() =>
            {
                while (!Volatile.Read(ref stopped))
                {
                    if (group.TryBeginNoCopyMoveOut())
                    {
                        Thread.Sleep(holdMilliseconds);
                        group.EndNoCopyMoveOut();
                    }
                }
            }) { IsBackground = true };
            thread.Start();
            return (thread, () => { Volatile.Write(ref stopped, true); thread.Join(); });
        }

        private static void WaitUntilAMoveIsInFlight(SceneObjectGroup group)
        {
            SpinWait.SpinUntil(() => group.NoCopyMovesInFlight > 0, 5000);
            Assert.That(group.NoCopyMovesInFlight, Is.GreaterThan(0), "the rezzing script is running");
        }

        [Test]
        public void AClaimIsMadeWithinABoundedTimeWhileMoveOutsAreStartedContinuously()
        {
            SceneObjectGroup group = Group("griefer's");
            var (_, stop) = Griefer(group, 5);
            try
            {
                WaitUntilAMoveIsInFlight(group);

                Stopwatch clock = Stopwatch.StartNew();
                bool claimed = group.TryClaim();

                Assert.That(claimed, Is.True, "one attempt, made while a move out is in flight, gets the claim");
                Assert.That(clock.ElapsedMilliseconds, Is.LessThan(SceneObjectGroup.ClaimWaitMilliseconds + 500));
                Assert.That(group.IsBeingDerezzed, Is.True);
            }
            finally
            {
                stop();
            }

            Assert.That(group.NoCopyMovesInFlight, Is.EqualTo(0));
        }

        [Test]
        public void AReturnWithNoClientReturnsTheObjectWhileMoveOutsAreStartedContinuously()
        {
            SceneObjectGroup group = Group("griefer's");
            var (_, stop) = Griefer(group, 5);
            try
            {
                WaitUntilAMoveIsInFlight(group);

                // a parcel, estate or automatic return: no client, and an object that cannot be claimed is skipped without a word
                int returned = m_scene.DeRezObjects(null, new List<uint> { group.LocalId }, UUID.Zero, DeRezAction.Return, UUID.Zero);

                Assert.That(returned, Is.EqualTo(1));
                Assert.That(group.IsDeleted, Is.True, "handed to the deleter");
                Assert.That(group.IsBeingDerezzed, Is.True);
            }
            finally
            {
                stop();
            }
        }

        [Test]
        public void AManualReturnIsNotAbortedWhileMoveOutsAreStartedContinuously()
        {
            SceneObjectGroup group = Group("griefer's");
            var (_, stop) = Griefer(group, 5);
            try
            {
                WaitUntilAMoveIsInFlight(group);

                int returned = m_scene.DeRezObjects(m_client, new List<uint> { group.LocalId }, UUID.Zero, DeRezAction.Delete, UUID.Zero);

                Assert.That(returned, Is.EqualTo(1));
                Assert.That(group.IsBeingDerezzed, Is.True);
            }
            finally
            {
                stop();
            }
        }

        [Test]
        public void AnOrdinaryMoveOutWithNoClaimWaitingStartsAndEnds()
        {
            SceneObjectGroup group = Group("rezzer");

            Assert.That(group.TryBeginNoCopyMoveOut(out string refusal), Is.True, refusal);
            Assert.That(group.NoCopyMovesInFlight, Is.EqualTo(1));
            group.EndNoCopyMoveOut();
            Assert.That(group.NoCopyMovesInFlight, Is.EqualTo(0));

            Assert.That(group.TryBeginNoCopyMoveOut(), Is.True, "and again: nothing is left pending");
            group.EndNoCopyMoveOut();
        }

        [Test]
        public void AClaimThatFindsNoMoveOutInFlightDoesNotWaitOrLeaveAnythingPending()
        {
            SceneObjectGroup group = Group("plain");

            Stopwatch clock = Stopwatch.StartNew();
            Assert.That(group.TryClaim(), Is.True);
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(SceneObjectGroup.ClaimWaitMilliseconds / 2));

            group.ReleaseClaim();
            Assert.That(group.TryBeginNoCopyMoveOut(), Is.True);
            group.EndNoCopyMoveOut();
        }

        [Test]
        public void AWaitingClaimKeepsNewMoveOutsFromStartingAndEndsWhenItIsMade()
        {
            SceneObjectGroup group = Group("rezzer");
            Assert.That(group.TryBeginNoCopyMoveOut(), Is.True, "a rez is in flight");

            Task<bool> claim = Task.Run(() => group.TryClaim());

            // a new move out is refused once the claim is waiting (the ones that were let through before are ended again at once)
            bool refused = SpinWait.SpinUntil(() =>
            {
                if (!group.TryBeginNoCopyMoveOut(out string refusal))
                {
                    Assert.That(refusal, Is.EqualTo("claim pending"));
                    return true;
                }

                group.EndNoCopyMoveOut();
                return false;
            }, 5000);
            Assert.That(refused, Is.True);
            Assert.That(claim.IsCompleted, Is.False, "the claim waits for the rez in flight");

            group.EndNoCopyMoveOut();   // the rez in flight ends

            Assert.That(claim.Wait(5000), Is.True);
            Assert.That(claim.Result, Is.True, "and the claim is made");
            Assert.That(group.NoCopyMovesInFlight, Is.EqualTo(0));

            group.ReleaseClaim();
            Assert.That(group.TryBeginNoCopyMoveOut(), Is.True, "a claim that was made leaves nothing pending: the owner's rezzes go on");
            group.EndNoCopyMoveOut();
        }

        [Test]
        public void ARefusedClaimsPendingStateEndsAfterItsBound()
        {
            SceneObjectGroup group = Group("rezzer");
            SceneObjectGroup.ClaimWaitMilliseconds = 50;
            SceneObjectGroup.ClaimPendingMilliseconds = 400;
            Assert.That(group.TryBeginNoCopyMoveOut(), Is.True, "a rez that does not end");

            Assert.That(group.TryClaim(), Is.False, "gave up: the rez is still in flight");
            Assert.That(group.IsBeingDerezzed, Is.False);
            Assert.That(group.TryBeginNoCopyMoveOut(out string refusal), Is.False);
            Assert.That(refusal, Is.EqualTo("claim pending"));

            Assert.That(SpinWait.SpinUntil(() => group.TryBeginNoCopyMoveOut(), 3000), Is.True, "after the bound the owner's rezzes start again");
            Assert.That(group.NoCopyMovesInFlight, Is.EqualTo(2));
        }

        [Test]
        public void AClaimThatIsAskedAgainDoesNotRenewThePendingBound()
        {
            SceneObjectGroup group = Group("rezzer");
            SceneObjectGroup.ClaimWaitMilliseconds = 20;
            SceneObjectGroup.ClaimPendingMilliseconds = 500;
            Assert.That(group.TryBeginNoCopyMoveOut(), Is.True);
            Stopwatch clock = Stopwatch.StartNew();

            Assert.That(group.TryClaim(), Is.False);
            while (clock.ElapsedMilliseconds < 350)
            {
                Assert.That(group.TryClaim(), Is.False, "asked again and again");
                Thread.Sleep(30);
            }

            Assert.That(SpinWait.SpinUntil(() => group.TryBeginNoCopyMoveOut(), 2000), Is.True);
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(1500), "the bound ran from the first refusal");
        }

        [Test]
        public void AClaimOnAnObjectThatIsAlreadyClaimedIsRefusedAtOnce()
        {
            SceneObjectGroup group = Group("taken");
            Assert.That(group.TryClaim(), Is.True);

            Stopwatch clock = Stopwatch.StartNew();
            Assert.That(group.TryClaim(), Is.False);
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(SceneObjectGroup.ClaimWaitMilliseconds / 2));
        }

        // ---- the inventory add keeps its 10.0.1 shape; the answer is a new method ----

        [Test]
        public void AddInventoryItemKeepsItsVoidSignatureAndTryAddInventoryItemAnswers()
        {
            Assert.That(typeof(IEntityInventory).GetMethod("AddInventoryItem").ReturnType, Is.EqualTo(typeof(void)));
            Assert.That(typeof(SceneObjectPartInventory).GetMethod("AddInventoryItem", new[] { typeof(TaskInventoryItem), typeof(bool), typeof(bool) }).ReturnType, Is.EqualTo(typeof(void)));
            Assert.That(typeof(IEntityInventory).GetMethod("TryAddInventoryItem").ReturnType, Is.EqualTo(typeof(bool)));

            SceneObjectGroup group = Group("holder");
            TaskInventoryItem Note(string name) => new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = name, OwnerID = m_owner, CreatorID = m_owner, ParentID = group.UUID, ParentPartID = group.UUID,
                Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All, NextPermissions = (uint)PermissionMask.All,
            };

            TaskInventoryItem one = Note("one"), two = Note("two"), three = Note("three"), four = Note("four");
            Assert.That(group.RootPart.Inventory.TryAddInventoryItem(one, false, false), Is.True);
            group.RootPart.Inventory.AddInventoryItem(two, false, false);
            Assert.That(group.RootPart.Inventory.GetInventoryItem(two.ItemID), Is.Not.Null, "the void one adds as before");

            Assert.That(group.TryClaim(), Is.True);

            Assert.That(group.RootPart.Inventory.TryAddInventoryItem(three, false, false), Is.False, "refused while the object is claimed");
            group.RootPart.Inventory.AddInventoryItem(four, false, false);
            Assert.That(group.RootPart.Inventory.GetInventoryItem(three.ItemID), Is.Null);
            Assert.That(group.RootPart.Inventory.GetInventoryItem(four.ItemID), Is.Null, "the void one is refused the same way");
        }
    }
}
