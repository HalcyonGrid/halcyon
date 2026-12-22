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
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// A placement into a pile of objects (llSetPos of a one metre cube into a stack of boxes): the engine pushes the
    /// bodies it overlaps out of the way, and the speed it gives them in doing so is bounded
    /// (<see cref="JoltScene.PlacementSpeedBound"/>, for <see cref="JoltScene.PlacementWatchSteps"/> steps): "pushed out, not thrown".
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>The steps measured after a placement: the whole of the watch, which is when the bound holds (what a toppled pile does with gravity later is its own).</summary>
        private const int PlacementSteps = JoltScene.PlacementWatchSteps;

        private static readonly string[] PileMovers = { "free physical@1000", "free physical@1000000", "selected physical@1000000", "non-physical, moved before@0" };

        private static readonly string[] PileShapes = { "3x3x2", "2x2x4", "3x2x3" };

        private List<JoltPrim> BuildPile(string shape, Material material = null)
        {
            string[] dims = shape.Split('x');
            int nx = int.Parse(dims[0]), ny = int.Parse(dims[1]), nz = int.Parse(dims[2]);
            List<JoltPrim> pile = new List<JoltPrim>();
            for (int k = 0; k < nz; k++)
                for (int i = 0; i < nx; i++)
                    for (int j = 0; j < ny; j++)
                        pile.Add(AddPhysicalBox(new Vector3(100f + i * 0.5f, 100f + j * 0.5f, Ground + 0.25f + k * 0.5f + 0.005f), new Vector3(0.5f, 0.5f, 0.5f), material ?? Material.WOOD));

            Seconds(3f);
            foreach (JoltPrim box in pile)
            {
                Vector3 v = Vector3.Zero;
                RunSync(scene => v = box.BodyLinearVelocity);
                Assert.That(v.Length(), Is.LessThan(0.05f), "the pile is settled");
            }

            return pile;
        }

        private JoltPrim MakeMover(string kind, Vector3 position, float density)
        {
            if (kind == "non-physical, moved before")
            {
                JoltPrim box = AddBox(position, new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                box.Position = position + new Vector3(0f, 0f, 0.2f);
                Step(3);
                return box;
            }

            JoltPrim mover = AddPhysicalBox(position, new Vector3(1f, 1f, 1f), OfDensity(density));
            if (kind == "selected physical")
            {
                mover.Selected = true;
                WaitFor(mover);
                Step(2);
            }

            return mover;
        }

        /// <summary>Whether two axis-aligned cubes, of the given half sizes, overlap by more than a millimetre on every axis (cubes that only touch do not).</summary>
        private static bool Overlaps(Vector3 a, float halfA, Vector3 b, float halfB)
        {
            float reach = halfA + halfB - 0.001f;
            return Math.Abs(a.X - b.X) < reach && Math.Abs(a.Y - b.Y) < reach && Math.Abs(a.Z - b.Z) < reach;
        }

        private float PeakPileSpeed(List<JoltPrim> pile, int steps)
        {
            float peak = 0f;
            for (int step = 0; step < steps; step++)
            {
                Step(1);
                foreach (JoltPrim box in pile)
                {
                    Vector3 v = Vector3.Zero;
                    RunSync(scene => v = box.BodyLinearVelocity);
                    peak = Math.Max(peak, v.Length());
                }
            }

            return peak;
        }

        [Test]
        public void APlacementIntoAPileGivesWhatItOverlapsNoMoreThanTheBound(
            [ValueSource(nameof(PileShapes))] string shape,
            [ValueSource(nameof(PileMovers))] string mover_,
            [Values(0f, 0.25f)] float deeper,
            [Values("wood", "stone")] string pileMaterial)
        {
            // The kind of mover and its density: a metre cube of wood (1000 kg), an absurd one (a million), a selected one (kinematic), a non-physical one (kinematic).
            string kind = mover_.Split('@')[0];
            float density = float.Parse(mover_.Split('@')[1]);

            // Real densities (ADR physics/0007 item 2): the pile is wood (600 kg/m^3) or stone (2700), the guards are the same.
            List<JoltPrim> pile = BuildPile(shape, pileMaterial == "stone" ? Material.STONE : Material.WOOD);
            string[] dims = shape.Split('x');
            int nx = int.Parse(dims[0]), ny = int.Parse(dims[1]), nz = int.Parse(dims[2]);
            JoltPrim mover = MakeMover(kind, new Vector3(100f + nx * 0.25f - 0.25f, 100f + ny * 0.25f - 0.25f, Ground + nz * 0.5f + 3f), density);
            Seconds(0.2f);

            Vector3 placedAt = new Vector3(100f + nx * 0.25f - 0.25f, 100f + ny * 0.25f - 0.25f, Ground + Math.Min(nz * 0.5f, 2f) / 2f + deeper);

            // The boxes the placement overlaps: the bound is theirs. A box under them that the mover does not reach can be squeezed against the ground and leave faster (a known limit of 10.1).
            List<JoltPrim> overlapped = pile.Where(box => Overlaps(PositionOf(box), 0.25f, placedAt, 0.5f)).ToList();
            Assert.That(overlapped, Is.Not.Empty, "the placement overlaps the pile");

            mover.Position = placedAt;
            WaitFor(mover);

            float peak = PeakPileSpeed(overlapped, PlacementSteps);

            Assert.That(peak, Is.LessThanOrEqualTo(JoltScene.PlacementSpeedBound + 0.05f), "what the placement overlapped was pushed, not thrown");
        }

        [Test]
        public void ABodyAlreadyMovingFasterThanTheBoundIsNotSlowedByAPlacementNearIt()
        {
            RecreateWeightless();
            JoltPrim ball = AddPhysicalBox(new Vector3(60f, 60f, Ground + 5f), new Vector3(0.3f, 0.3f, 0.3f));
            ball.AddForce(new Vector3(0f, 10f * ball.Mass, 0f), ForceType.GlobalLinearImpulse);
            Step(1);

            // Placed so that the ball, on its way, is inside the mover.
            JoltPrim mover = AddPhysicalBox(new Vector3(60f, 40f, Ground + 5f), new Vector3(1f, 1f, 1f), OfDensity(1f));
            mover.Position = new Vector3(60f, 60.2f, Ground + 5f);
            WaitFor(mover);

            float slowest = float.MaxValue;
            for (int i = 0; i < PlacementSteps; i++)
            {
                Step(1);
                Vector3 v = Vector3.Zero;
                RunSync(scene => v = ball.BodyLinearVelocity);
                slowest = Math.Min(slowest, v.Length());
            }

            Assert.That(slowest, Is.GreaterThan(7f), "a body that was going at 10 m/s is not held to the bound");
        }
    }
}
