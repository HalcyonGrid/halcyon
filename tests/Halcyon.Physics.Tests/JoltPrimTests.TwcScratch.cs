using System;
using System.Collections.Generic;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;

namespace Halcyon.Physics.Tests
{
    public partial class JoltPrimTests
    {
        [Test]
        public void TwcScratchInside()
        {
            PrimitiveBaseShape pbs = PrimShapes.Box().Twist(0.5f).Sized(2f, 2f, 2f);
            PrimOracle oracle = PrimOracle.Of(pbs);
            AddStaticPrim(pbs, SolidAt);
            foreach (float dz in new[] { -0.5f, 0f, 0.5f })
            {
                JoltCharacter avatar = AddAvatar(new Vector3(SolidAt.X, SolidAt.Y, SolidAt.Z + dz));
                for (int i = 0; i < 4; i++)
                {
                    Seconds(1f);
                    Vector3 p = Where(avatar);
                    TestContext.Out.WriteLine("dz {0} t {1}: {2} inside {3}", dz, i + 1, p, oracle.Contains(Num(p - SolidAt)));
                }
                avatar.Velocity = new Vector3(2f, 0f, 0f);
                Seconds(3f);
                Vector3 q = Where(avatar);
                TestContext.Out.WriteLine("dz {0} walking: {1} inside {2}", dz, q, oracle.Contains(Num(q - SolidAt)));
                m_scene.RemoveAvatar(avatar);
                Seconds(0.2f);
            }
        }
    }
}
