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
    }
}
