/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// What a script does to a prim in the moments after it links it: the commands sent while the
    /// physics engine is still building the linkset must not be lost.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>
        /// A script links a prim to a root and, in the same breath, moves it, makes it stone and
        /// subscribes it to collision events. Nothing waits for the link.
        /// </summary>
        private (JoltPrim root, JoltPrim child) LinkAndConfigureAtOnce(float rootX)
        {
            JoltPrim root = AddDeadBox(new Vector3(rootX, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltPrim child = AddDeadBox(new Vector3(rootX + 4f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

            child.LinkToNewParent(root, new Vector3(4f, 0f, 0f), Quaternion.Identity);

            // What the region does for llSetPos on a child, llSetLinkPrimitiveParams(PRIM_MATERIAL) and
            // a collision event subscription, all straight away.
            child.UpdateOffsetPosition(new Vector3(6f, 0f, 0f), Quaternion.Identity);
            child.SetMaterial(Material.STONE, false, MaterialChanges.All);
            child.SubscribeCollisionEvents(0);

            WaitForLink(root, child);
            WaitFor(root, child);
            return (root, child);
        }

        [Test]
        public void ThePositionOfAChildSetWhileItIsBeingLinkedIsApplied()
        {
            var (root, child) = LinkAndConfigureAtOnce(50f);

            Assert.That(child.IsChild, Is.True);
            Assert.That(RayDown(56f, 120f)[0].CollisionActor, Is.SameAs(root), "the child's shape is where it was moved to");
            Assert.That(RayDown(54f, 120f)[0].CollisionActor, Is.Null, "and not where it was linked");
            Assert.That(PositionOf(child), Is.EqualTo(new Vector3(6f, 0f, 0f)), "its offset is the new one");
        }

        [Test]
        public void TheMaterialOfAChildSetWhileItIsBeingLinkedIsApplied()
        {
            var (root, child) = LinkAndConfigureAtOnce(60f);

            Assert.That(child.PrimMaterial.Density, Is.EqualTo(Material.STONE.Density));
            Assert.That(root.PrimMaterial.Density, Is.EqualTo(Material.WOOD.Density), "the root's is as it was");
        }

        [Test]
        public void ACollisionSubscriptionOfAChildMadeWhileItIsBeingLinkedHearsItsTouches()
        {
            var (root, child) = LinkAndConfigureAtOnce(70f);
            CollisionLog childLog = new CollisionLog(child);

            Assert.That(child.SubscribedEvents(), Is.True);

            // Dropped onto the child at its new place.
            JoltPrim box = AddDeadBox(new Vector3(76f, 120f, Ground + 2.51f), new Vector3(0.5f, 0.5f, 0.5f), JoltScene.AddPrimShapeFlags.Physical);
            Subscribe(box);
            Seconds(2f);

            Assert.That(childLog.Count(CollisionEventUpdateType.CollisionBegan, box.LocalID), Is.EqualTo(1), childLog.Describe());
        }

        [Test]
        public void CommandsSentToAChildWhileItIsBeingLinkedRunInOrderAfterTheLink()
        {
            JoltPrim root = AddDeadBox(new Vector3(90f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltPrim child = AddDeadBox(new Vector3(94f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

            child.LinkToNewParent(root, new Vector3(4f, 0f, 0f), Quaternion.Identity);
            child.UpdateOffsetPosition(new Vector3(5f, 0f, 0f), Quaternion.Identity);
            child.UpdateOffsetPosition(new Vector3(7f, 0f, 0f), Quaternion.Identity);
            child.SetMaterial(Material.STONE, false, MaterialChanges.All);
            child.SetMaterial(Material.GLASS, false, MaterialChanges.All);
            WaitForLink(root, child);
            WaitFor(root, child);

            Assert.That(PositionOf(child).X, Is.EqualTo(7f), "the last one wins");
            Assert.That(RayDown(97f, 120f)[0].CollisionActor, Is.SameAs(root));
            Assert.That(RayDown(95f, 120f)[0].CollisionActor, Is.Null);
            Assert.That(child.PrimMaterial.Density, Is.EqualTo(Material.GLASS.Density), "the last one wins");

            // The command queue is not left holding anything for the child: later commands run.
            child.UpdateOffsetPosition(new Vector3(3f, 0f, 0f), Quaternion.Identity);
            WaitFor(root, child);
            Assert.That(RayDown(93f, 120f)[0].CollisionActor, Is.SameAs(root));
        }

        [Test]
        public void AChildUnlinkedWhileItIsBeingLinkedIsUnlinkedWhenTheLinkIsDone()
        {
            JoltPrim root = AddDeadBox(new Vector3(120f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltPrim child = AddDeadBox(new Vector3(124f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

            // On the simulation thread, so that neither command can run before the second is asked for: a script that links and unlinks in one breath (this threw "parent was null"
            // whenever the simulation thread had not yet run the link).
            RunSync(scene =>
            {
                child.LinkToNewParent(root, new Vector3(4f, 0f, 0f), Quaternion.Identity);
                child.DelinkFromParent(new Vector3(124f, 120f, Ground + 2f), Quaternion.Identity);
            });
            WaitUntilNotBeingLinked(child);
            WaitFor(root, child);

            Assert.That(child.IsBeingLinked, Is.False);
            Assert.That(child.IsChild, Is.False, "the unlink ran after the link");
            Assert.That(root.TotalComplexity, Is.EqualTo(1));
            Assert.That(RayDown(124f, 120f)[0].CollisionActor, Is.SameAs(child), "the child is a body of its own where it was put");
        }

        [Test]
        public void AnUnlinkOfAPrimThatIsNotAChildIsNothing()
        {
            JoltPrim lone = AddDeadBox(new Vector3(130f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

            Assert.DoesNotThrow(() => lone.DelinkFromParent(new Vector3(130f, 120f, Ground + 2f), Quaternion.Identity));
            WaitFor(lone);
            Assert.That(lone.IsChild, Is.False);
        }

        [Test]
        public void ACommandSentToAChildAfterItsLinkIsStillApplied()
        {
            JoltPrim root = AddDeadBox(new Vector3(100f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltPrim child = AddDeadBox(new Vector3(104f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            child.LinkToNewParent(root, new Vector3(4f, 0f, 0f), Quaternion.Identity);
            WaitForLink(root, child);

            child.UpdateOffsetPosition(new Vector3(8f, 0f, 0f), Quaternion.Identity);
            WaitFor(root, child);

            Assert.That(RayDown(108f, 120f)[0].CollisionActor, Is.SameAs(root));
            Assert.That(RayDown(104f, 120f)[0].CollisionActor, Is.Null);
        }

        /// <summary>Collects what the physics layer logs at error level while a test runs.</summary>
        private sealed class ErrorCapture : IDisposable
        {
            private readonly Hierarchy _repository;
            private readonly MemoryAppender _appender = new MemoryAppender();
            private readonly Level _previousLevel;

            public ErrorCapture()
            {
                _repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(JoltScene).Assembly);
                _previousLevel = _repository.Root.Level;
                _appender.Threshold = Level.Error;
                _appender.ActivateOptions();
                _repository.Root.AddAppender(_appender);
                _repository.Root.Level = Level.All;
                _repository.Configured = true;
            }

            public IList<string> Errors
            {
                get
                {
                    return _appender.GetEvents()
                        .SelectMany(e => e.ExceptionObject == null ? new[] { e.RenderedMessage } : new[] { e.RenderedMessage, e.ExceptionObject.ToString() })
                        .ToList();
                }
            }

            public void Dispose()
            {
                _repository.Root.RemoveAppender(_appender);
                _repository.Root.Level = _previousLevel;
            }
        }

        private void WaitUntilNotBeingLinked(JoltPrim child)
        {
            for (int i = 0; i < 300; i++)
            {
                bool linking = true;
                RunSync(scene => linking = child.IsBeingLinked);
                if (!linking) return;

                Thread.Sleep(10);
            }
        }

        [Test]
        public void ALinkToAParentDeletedBeforeTheLinkRanLeavesTheChildFree()
        {
            using (ErrorCapture log = new ErrorCapture())
            {
                JoltPrim root = AddDeadBox(new Vector3(110f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                JoltPrim child = AddDeadBox(new Vector3(114f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

                RunSync(scene =>
                {
                    Commands.PrepChildPrimAndLinkCmd link = child.CreateLinkCommand(root, new Vector3(4f, 0f, 0f), Quaternion.Identity);
                    scene.RemovePrimSync(root);
                    link.Execute(scene);
                });
                Step(2);

                Assert.That(child.IsBeingLinked, Is.False, "the marker does not outlive the request");
                Assert.That(child.IsChild, Is.False);
                Assert.That(log.Errors, Is.Empty);

                // And what is sent to it now is its own, not the dead parent's.
                child.UpdateOffsetPosition(new Vector3(2f, 0f, 0f), Quaternion.Identity);
                Step(2);
                Assert.That(PositionOf(child).X, Is.Not.EqualTo(2f), "an offset is for a child, and it is not one");
            }
        }

        [Test]
        public void ALinkOfAChildDeletedBeforeTheLinkRanLeavesTheParentAlone()
        {
            using (ErrorCapture log = new ErrorCapture())
            {
                JoltPrim root = AddDeadBox(new Vector3(120f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                JoltPrim child = AddDeadBox(new Vector3(124f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

                RunSync(scene =>
                {
                    Commands.PrepChildPrimAndLinkCmd link = child.CreateLinkCommand(root, new Vector3(4f, 0f, 0f), Quaternion.Identity);
                    scene.RemovePrimSync(child);
                    link.Execute(scene);
                });
                Step(2);

                Assert.That(child.IsBeingLinked, Is.False);
                Assert.That(root.ChildShapes, Is.Empty, "nothing was linked to the parent");
                Assert.That(RayDown(120f, 120f)[0].CollisionActor, Is.SameAs(root), "and the parent is as it was");
                Assert.That(log.Errors, Is.Empty);
            }
        }

        [Test]
        public void ALinkWhoseParentIsDeletedWhileTheChildIsBeingMeshedIsAbandonedCleanly()
        {
            using (ErrorCapture log = new ErrorCapture())
            {
                JoltPrim root = AddDeadBox(new Vector3(130f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                JoltPrim child = AddDeadBox(new Vector3(134f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

                // The first stage runs and sends the child to be meshed; the parent is deleted before the mesh comes back.
                RunSync(scene =>
                {
                    Commands.PrepChildPrimAndLinkCmd link = child.CreateLinkCommand(root, new Vector3(4f, 0f, 0f), Quaternion.Identity);
                    link.Execute(scene);
                    scene.RemovePrimSync(root);
                });
                WaitUntilNotBeingLinked(child);
                Step(2);

                Assert.That(child.IsBeingLinked, Is.False, "the marker does not outlive the request");
                Assert.That(child.IsChild, Is.False, "not left the child of a parent that is gone");
                Assert.That(log.Errors, Is.Empty);

                // The child's commands are not held behind the link that never finished, and it is still a working prim.
                child.Position = new Vector3(134f, 121f, Ground + 2f);
                WaitFor(child);
                Step(2);
                Assert.That(PositionOf(child).Y, Is.EqualTo(121f).Within(0.01f));
                Assert.That(RayDown(134f, 121f)[0].CollisionActor, Is.SameAs(child));
            }
        }

        [Test]
        public void ALinkWhoseChildIsDeletedWhileItIsBeingMeshedIsAbandonedCleanly()
        {
            using (ErrorCapture log = new ErrorCapture())
            {
                JoltPrim root = AddDeadBox(new Vector3(140f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                JoltPrim child = AddDeadBox(new Vector3(144f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

                RunSync(scene =>
                {
                    Commands.PrepChildPrimAndLinkCmd link = child.CreateLinkCommand(root, new Vector3(4f, 0f, 0f), Quaternion.Identity);
                    link.Execute(scene);
                    scene.RemovePrimSync(child);
                });
                WaitUntilNotBeingLinked(child);
                Step(2);

                Assert.That(child.IsBeingLinked, Is.False);
                Assert.That(root.ChildShapes, Is.Empty, "a removed body is not linked");
                Assert.That(log.Errors, Is.Empty);
                Assert.That(RayDown(144f, 120f)[0].CollisionActor, Is.Null, "the child is gone, and no shape of it was added to the parent");
            }
        }

        [Test]
        public void CommandsWaitingBehindALinkForAChildThatIsDeletedAreNotAppliedToIt()
        {
            using (ErrorCapture log = new ErrorCapture())
            {
                JoltPrim root = AddDeadBox(new Vector3(150f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                JoltPrim child = AddDeadBox(new Vector3(154f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

                RunSync(scene =>
                {
                    child.LinkToNewParent(root, new Vector3(4f, 0f, 0f), Quaternion.Identity);
                    child.UpdateOffsetPosition(new Vector3(6f, 0f, 0f), Quaternion.Identity);
                    child.SetMaterial(Material.STONE, false, MaterialChanges.All);
                    child.SubscribeCollisionEvents(0);
                    scene.RemovePrimSync(child);
                });
                WaitUntilNotBeingLinked(child);
                Seconds(0.5f);

                Assert.That(root.ChildShapes, Is.Empty);
                Assert.That(RayDown(156f, 120f)[0].CollisionActor, Is.Null, "the offset of a deleted child was not applied to the parent's shape");
                Assert.That(child.Disposed, Is.True);
                Assert.That(log.Errors, Is.Empty);
            }
        }

        [Test]
        public void CommandsWaitingBehindALinkForAParentThatIsDeletedDoNotBreakTheScene()
        {
            using (ErrorCapture log = new ErrorCapture())
            {
                JoltPrim root = AddDeadBox(new Vector3(160f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                JoltPrim child = AddDeadBox(new Vector3(164f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

                RunSync(scene =>
                {
                    child.LinkToNewParent(root, new Vector3(4f, 0f, 0f), Quaternion.Identity);
                    child.UpdateOffsetPosition(new Vector3(6f, 0f, 0f), Quaternion.Identity);
                    child.SetMaterial(Material.STONE, false, MaterialChanges.All);
                    scene.RemovePrimSync(root);
                });
                WaitUntilNotBeingLinked(child);
                Seconds(0.5f);

                Assert.That(child.IsBeingLinked, Is.False);
                Assert.That(log.Errors, Is.Empty);
                Step(5);
                JoltPrim other = AddDeadBox(new Vector3(170f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                Assert.That(RayDown(170f, 120f)[0].CollisionActor, Is.SameAs(other), "the scene goes on");
            }
        }

        [Test]
        public void AnEarlierLinkFinishingDoesNotClearTheMarkerOfALaterRequest()
        {
            JoltPrim first = AddDeadBox(new Vector3(180f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltPrim second = AddDeadBox(new Vector3(190f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltPrim child = AddDeadBox(new Vector3(184f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

            Commands.PrepChildPrimAndLinkCmd firstLink = child.CreateLinkCommand(first, new Vector3(4f, 0f, 0f), Quaternion.Identity);
            child.CreateLinkCommand(second, new Vector3(-6f, 0f, 0f), Quaternion.Identity);
            Assert.That(child.IsBeingLinked, Is.True);

            // Only the first runs, as if the second were still on its way.
            m_scene.QueueCommand(firstLink);
            WaitForLink(first, child);
            WaitFor(first, child);

            Assert.That(child.IsBeingLinked, Is.True, "the second request is still pending: the first one's end is not the second's");
        }
    }
}
