using System;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79 part 1, spike S2's control: a 20-box stack of 0.5 m stone boxes in the production scene (one collision step), to tell
    /// whether the bare world's collapse at one step is the region's too. Prints; asserts nothing.
    /// </summary>
    public partial class JoltPrimTests
    {
        [Test, Explicit, Category("Spike79")]
        public void Spike79_S2_SceneStackOfTwenty([Values(10, 20)] int count)
        {
            Material stone = new Material(0.6f, 0.6f, 0f, 2500f);
            JoltPrim[] boxes = new JoltPrim[count];
            for (int i = 0; i < count; i++)
            {
                boxes[i] = AddPhysicalBox(new Vector3(128f, 128f, Ground + 0.25f + 0.5f * i), new Vector3(0.5f, 0.5f, 0.5f), stone);
            }

            Seconds(2f);
            float peak = 0f;
            for (int s = 0; s < 200; s++)
            {
                Step(1);
                RunSync(scene =>
                {
                    foreach (JoltPrim b in boxes) peak = Math.Max(peak, b.BodyLinearVelocity.Length());
                });
            }

            Vector3 top = PositionOf(boxes[count - 1]);
            TestContext.Out.WriteLine(string.Format("scene stack of {0}: peak speed 2 to 5 s {1:F4}, top drift xy {2:F4}, top z error {3:F4}", count, peak,
                new Vector3(top.X - 128f, top.Y - 128f, 0f).Length(), top.Z - (Ground + 0.25f + 0.5f * (count - 1))));
        }
    }
}
