using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests.Spike84
{
    /// <summary>
    /// Brief 84 item 5: the scene layer's own cost of a link, with the physics engine left out (the scene has none): <c>SceneObjectGroup.LinkOtherGroupPrimsToThisGroup</c> called once per child group on a complete
    /// test scene, timed as a total and at checkpoints. One size per process (SPIKE84_N), 3 repetitions.
    /// </summary>
    [TestFixture, Explicit, Category("Spike84")]
    public class Item5SceneLayer
    {
        private static readonly int[] Checkpoints = { 32, 128, 255, 256, 257, 1000, 5000, 10000 };

        [Test]
        public void LinkGroups()
        {
            int n = Results.EnvInt("SPIKE84_N", 128);
            int reps = Results.EnvInt("SPIKE84_REPS", 3);
            string tag = $"I5 n={n}";
            Results.Write("START " + tag);
            try
            {
                List<double> totals = new List<double>();
                string curve = string.Empty;
                for (int rep = 0; rep < reps + 1; rep++)
                {
                    Scene world = Halcyon.Testing.SceneHelper.CreateFullScene(0, 1000, 1000);
                    JoltScene physics = (JoltScene)world.PhysicsScene;
                    try
                    {
                        UUID owner = UUID.Random();
                        SceneObjectGroup[] groups = new SceneObjectGroup[n];
                        int g = Rig.Side(n);
                        for (int i = 0; i < n; i++)
                        {
                            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
                            shape.Scale = new Vector3(Rig.Pitch, Rig.Pitch, Rig.Pitch);
                            Vector3 at = new Vector3(100f + i % g * Rig.Pitch, 100f + i / g % g * Rig.Pitch, 40f + i / (g * g) * Rig.Pitch);
                            SceneObjectPart part = new SceneObjectPart(owner, shape, at, Quaternion.Identity, Vector3.Zero, false);
                            part.Name = "part" + i;
                            part.OwnerID = owner;
                            groups[i] = new SceneObjectGroup(part);
                            world.AddNewSceneObject(groups[i], false);
                        }

                        // physics left out: the groups were made with a physics engine (the scene cannot add an object without one), and it is taken away before the links,
                        // so that linking finds no engine to join (a prim already in the engine keeps its body, which nothing touches)
                        world.PhysicsScene = null;
                        Stopwatch sw = Stopwatch.StartNew();
                        List<string> points = new List<string>();
                        if (Results.Env("SPIKE85_BATCH", "0") == "1")
                        {
                            // brief 85 item 2: the groups linked in one pass, as a viewer's link does now
                            groups[0].LinkOtherGroupsPrimsToThisGroup(groups.Skip(1).ToList());
                        }
                        else
                        {
                            for (int i = 1; i < n; i++)
                            {
                                groups[0].LinkOtherGroupPrimsToThisGroup(groups[i]);
                                if (rep == reps && Array.IndexOf(Checkpoints, i + 1) >= 0) points.Add($"{i + 1}:{sw.Elapsed.TotalMilliseconds:F1}");
                            }
                        }

                        double ms = sw.Elapsed.TotalMilliseconds;
                        if (rep > 0) totals.Add(ms);
                        if (rep == reps) curve = string.Join(",", points) + $" parts_after={groups[0].PartCount}";
                    }
                    finally
                    {
                        Halcyon.Testing.SceneHelper.TearDownScene(world);
                        physics.Dispose();
                    }
                }

                Results.Write($"{tag} reps={totals.Count} median_ms={Results.F(Rig.Median(totals))} worst_ms={Results.F(Rig.Worst(totals))} all={string.Join("/", totals.Select(Results.F))} curve_parts:cumulative_ms={curve}");
                Results.Write("END ok " + tag);
            }
            catch (Exception e)
            {
                Results.Write("END exception " + tag + " " + e.GetType().Name + ": " + e.Message.Replace('\n', ' '));
                throw;
            }
        }
    }
}
