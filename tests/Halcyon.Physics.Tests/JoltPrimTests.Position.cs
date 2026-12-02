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
    /// Setting the position or rotation of a physical object through the physics layer: it moves, to where it was told to, and goes on
    /// with whatever it was doing. (<c>llSetPos</c> on a free physical object does not get here: the scripting layer does nothing for it,
    /// as Second Life does, ADR physics/0005, Amendment 2026-11-23; <c>llSetRegionPos</c> and <c>llSetRot</c> do.)
    /// </summary>
    public partial class JoltPrimTests
    {
        [Test]
        public void SettingThePositionOfAFreePhysicalObjectMovesIt()
        {
            JoltPrim box = AddPhysicalBox(new Vector3(40f, 40f, Ground + 0.5f), new Vector3(1f, 1f, 1f));
            Seconds(2f);
            Assert.That(PositionOf(box).X, Is.EqualTo(40f).Within(0.01f));

            // As the region does for llSetRegionPos on the root prim of an object nobody has selected.
            box.Position = new Vector3(55f, 45f, Ground + 6f);
            WaitFor(box);
            Step(1);

            Vector3 moved = PositionOf(box);
            Assert.That(moved.X, Is.EqualTo(55f).Within(0.05f));
            Assert.That(moved.Y, Is.EqualTo(45f).Within(0.05f));
            Assert.That(moved.Z, Is.EqualTo(Ground + 6f).Within(0.1f), "where it was put, not yet fallen");

            // It was woken (it had been asleep on the ground) and falls from there.
            Seconds(3f);
            Vector3 rest = PositionOf(box);
            Assert.That(rest.X, Is.EqualTo(55f).Within(0.05f));
            Assert.That(rest.Y, Is.EqualTo(45f).Within(0.05f));
            Assert.That(rest.Z, Is.EqualTo(Ground + 0.5f).Within(0.01f), "and lands there");
        }

        [Test]
        public void ThePositionOfAMovingPhysicalObjectIsSetAndItGoesOnMoving()
        {
            RecreateWeightless();
            JoltPrim box = AddPhysicalBox(new Vector3(40f, 40f, Ground + 10f), new Vector3(1f, 1f, 1f));
            box.SetVelocity(new Vector3(2f, 0f, 0f), false);
            WaitFor(box);
            Seconds(0.5f);

            box.Position = new Vector3(100f, 100f, Ground + 20f);
            WaitFor(box);
            Seconds(1f);

            Vector3 now = PositionOf(box);
            Assert.That(now.X, Is.EqualTo(100f + 2f * 1f).Within(0.3f), "it keeps its velocity: " + now);
            Assert.That(now.Y, Is.EqualTo(100f).Within(0.01f));
            Assert.That(now.Z, Is.EqualTo(Ground + 20f).Within(0.01f));
        }

        [Test]
        public void SettingTheRotationOfAFreePhysicalObjectTurnsIt()
        {
            RecreateWeightless();
            JoltPrim box = AddPhysicalBox(new Vector3(40f, 40f, Ground + 10f), new Vector3(1f, 2f, 3f));
            Seconds(0.2f);

            Quaternion turned = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.0f);
            box.Rotation = turned;
            WaitFor(box);
            Step(1);

            Quaternion now = RotationOf(box);
            Assert.That(Math.Abs(Quaternion.Dot(now, turned)), Is.EqualTo(1f).Within(1e-4f));
            Assert.That(PositionOf(box), Is.EqualTo(new Vector3(40f, 40f, Ground + 10f)), "and has not moved");
        }

        [Test]
        public void ASelectedPhysicalObjectIsStillMovedBySettingItsPosition()
        {
            RecreateWeightless();
            JoltPrim box = AddPhysicalBox(new Vector3(40f, 40f, Ground + 10f), new Vector3(1f, 1f, 1f));
            box.Selected = true;
            WaitFor(box);
            Step(2);

            box.Position = new Vector3(60f, 40f, Ground + 10f);
            WaitFor(box);
            Step(3);

            Assert.That(PositionOf(box).X, Is.EqualTo(60f).Within(0.05f));
        }

        [Test]
        public void SettingThePositionOfALinksetsRootMovesTheWholeLinkset()
        {
            RecreateWeightless();
            JoltPrim root = AddPhysicalBox(new Vector3(40f, 40f, Ground + 10f), new Vector3(1f, 1f, 1f));
            JoltPrim child = AddPhysicalBox(new Vector3(43f, 40f, Ground + 10f), new Vector3(1f, 1f, 1f));
            child.LinkToNewParent(root, new Vector3(3f, 0f, 0f), Quaternion.Identity);
            WaitForLink(root, child);

            root.Position = new Vector3(80f, 80f, Ground + 10f);
            WaitFor(root);
            Step(1);

            Assert.That(RayDown(83f, 80f)[0].CollisionActor, Is.SameAs(root), "the child's shape went with it");
            Assert.That(RayDown(43f, 40f)[0].CollisionActor, Is.Null);
        }
    }
}
