using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>A body sleeps when it is still, and not when it only stays near one place for a moment, as a ball does that turns round on a slope.</summary>
    public partial class JoltPrimTests
    {
        private const float RollingBall = 0.5f;

        /// <summary>A ball on a smooth prim that falls towards +X, 20 m from each of its ends; as a linkset it carries a small box at its centre.</summary>
        private JoltPrim AddBallOnARamp(float slope, Material material, bool linkset)
        {
            Quaternion tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan(slope));
            Vector3 middle = new Vector3(120f, 120f, Ground + 5f);
            JoltPrim ramp = AddBox(middle, new Vector3(40f, 10f, 1f), JoltScene.AddPrimShapeFlags.None, null, tilt);
            JoltPrim ball = AddPhysicalSphere(middle + new Vector3(0f, 0f, 0.5f + RollingBall / 2f) * tilt, RollingBall, material);
            WaitFor(ramp, ball);
            if (linkset)
            {
                JoltPrim box = AddPhysicalBox(middle + new Vector3(0f, 0f, 3f), new Vector3(0.1f, 0.1f, 0.1f), material);
                box.LinkToNewParent(ball, Vector3.Zero, Quaternion.Identity);
                WaitForLink(ball, box);
            }

            return ball;
        }

        /// <summary>Pushed up a slope at any speed it comes to a stop and rolls down again past where it started: nothing holds it there.</summary>
        [Test]
        public void ABallPushedUpASlopeRollsBackDown([Values(0.03f, 0.07f)] float slope, [Values] bool linkset, [Values(0.05f, 0.1f, 0.15f, 0.2f, 0.3f, 0.4f, 0.6f, 1f)] float speed)
        {
            JoltPrim ball = AddBallOnARamp(slope, Material.STONE, linkset);
            float start = PositionOf(ball).X;
            RunSync(scene => scene.World.Bodies.SetLinearAndAngularVelocity(ball.Body, new System.Numerics.Vector3(-speed, 0f, 0f), new System.Numerics.Vector3(0f, -speed / (RollingBall / 2f), 0f)));

            float seconds = 0f;
            for (; seconds < 40f && PositionOf(ball).X < start + 1f; seconds += 0.5f) Seconds(0.5f);

            Assert.That(PositionOf(ball).X, Is.GreaterThanOrEqualTo(start + 1f), "asleep: " + IsAsleep(ball) + ", " + (start - PositionOf(ball).X) + " m up after " + seconds + " s");
        }

        /// <summary>What lies still falls asleep and stays asleep, also what lies on other things.</summary>
        [Test]
        public void WhatHasComeToRestFallsAsleep()
        {
            List<JoltPrim> bodies = new List<JoltPrim>();
            for (int i = 0; i < 4; i++) bodies.Add(AddPhysicalBox(new Vector3(100.3f, 100.4f, Ground + 0.3f + i * 0.55f), new Vector3(0.5f, 0.5f, 0.5f)));
            for (int i = 0; i < 6; i++) bodies.Add(AddPhysicalBox(new Vector3(110f + i * 0.4f, 100f + i * 0.3f, Ground + 0.5f + i * 0.5f), new Vector3(1.2f, 0.3f, 0.1f + i * 0.05f)));
            bodies.Add(AddPhysicalSphere(new Vector3(130f, 100f, Ground + 1f), 0.5f, Material.RUBBER));
            bodies.Add(AddPhysicalBox(new Vector3(140f, 100f, Ground + 0.5f), new Vector3(1f, 1f, 0.02f)));
            WaitFor(bodies.ToArray());

            float seconds = 0f;
            for (; seconds < 40f && !bodies.All(IsAsleep); seconds += 0.5f) Seconds(0.5f);
            TestContext.Out.WriteLine("all asleep after " + seconds + " s");

            Assert.That(seconds, Is.LessThan(40f), String.Join(", ", bodies.Select(b => IsAsleep(b) ? "asleep" : "awake")));
            Seconds(3f);
            Assert.That(bodies.All(IsAsleep), Is.True);
        }

        /// <summary>A body that moves without getting anywhere is not kept awake for ever.</summary>
        [Test]
        public void ABodyThatOnlyTurnsVerySlowlyFallsAsleepAfterAll()
        {
            JoltPrim box = AddPhysicalBox(new Vector3(100f, 100f, Ground + 20f), new Vector3(0.5f, 0.5f, 0.5f));
            WaitFor(box);
            RunSync(scene =>
            {
                scene.World.Bodies.SetGravityFactor(box.Body, 0f);
                scene.World.Bodies.SetLinearAndAngularVelocity(box.Body, System.Numerics.Vector3.Zero, new System.Numerics.Vector3(0f, 0f, 0.02f));
            });

            Seconds(2f);
            Assert.That(IsAsleep(box), Is.False);
            Seconds(4f);
            Assert.That(IsAsleep(box), Is.True);
        }

        /// <summary>The mass another thread reads, as a script does, is the whole object's at every moment, also while physics is switched off and on.</summary>
        [Test]
        public void TheMassReadWhilePhysicsIsSwitchedIsTheWholeObjects()
        {
            JoltPrim root = LinkedKit(true)[0];
            float whole = root.Mass;
            HashSet<float> others = new HashSet<float>();
            bool done = false;
            Thread reader = new Thread(() =>
            {
                while (!Volatile.Read(ref done))
                {
                    float mass = root.Mass;
                    if (Math.Abs(mass - whole) > whole * 0.001f) others.Add(mass);
                }
            });
            reader.Start();
            try
            {
                for (int i = 0; i < 200; i++)
                {
                    m_scene.QueueCommand(new Commands.SetPhysicalityCmd(root, i % 2 == 1));
                    WaitFor(root);
                }
            }
            finally
            {
                Volatile.Write(ref done, true);
                reader.Join();
            }

            Assert.That(others, Is.Empty);
            Assert.That(whole, Is.GreaterThan(0f));
        }
    }
}
