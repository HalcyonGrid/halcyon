using System;
using System.Collections.Generic;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// The box stack of the test world's region A (brief 79d stage 7, ADR physics/0008 "For the owner" 4), measured with an avatar of the middle sliders against stacks of wood 2.4 m high: a walk (5 s of
    /// the key) and a run (3 s) from 4 m away, and flight at 15.36 m/s. 0.5 m boxes of 75 kg stand against a walk and a run; 0.4 m boxes of 38 kg fall to a walk (and slide 0.3 m under a run); 0.3 m boxes
    /// of 16 kg fall to both. Every size falls to an avatar flying into it (the airborne shove). The seed's stack is the 0.3 m one.
    /// </summary>
    public partial class JoltPrimTests
    {
        private int BoxesThatFell(float size, string approach)
        {
            List<JoltPrim> boxes = BoxStack(128f, 128f, size, (int)Math.Round(2.5f / size));
            var starts = new List<Vector3>();
            foreach (JoltPrim b in boxes) starts.Add(PositionOf(b));

            bool flying = approach == "fly";
            JoltCharacter avatar = flying
                ? AddAvatar(new Vector3(118f, 128f, Ground + 0.9f), true, MiddleBody.mass, MiddleBody.hip)
                : StandAvatar(MiddleBody, 124f, 128f);
            avatar.SetAlwaysRun = approach == "run";
            avatar.Velocity = new Vector3(flying ? AvatarBody.FlySpeed : AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity), 0f, 0f);
            Seconds(approach == "walk" ? 5f : 3f);
            avatar.Velocity = Vector3.Zero;
            Seconds(4f);

            int fell = 0;
            for (int i = 0; i < boxes.Count; i++)
            {
                if (starts[i].Z - PositionOf(boxes[i]).Z > size * 0.5f) fell++;
            }

            return fell;
        }

        [TestCase(0.5f, "walk", false)]
        [TestCase(0.5f, "run", false)]
        [TestCase(0.5f, "fly", true)]
        [TestCase(0.4f, "fly", true)]
        [TestCase(0.3f, "walk", true)]
        [TestCase(0.3f, "run", true)]
        [TestCase(0.3f, "fly", true)]
        public void AStackOfWoodenBoxesFallsToAPersonOnlyWhenTheBoxesAreLightEnough(float size, string approach, bool falls)
        {
            int fell = BoxesThatFell(size, approach);

            if (falls) Assert.That(fell, Is.GreaterThanOrEqualTo(3), "boxes that fell");
            else Assert.That(fell, Is.EqualTo(0), "boxes that fell");
        }
    }
}
