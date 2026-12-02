using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Halcyon.Physics.Meshing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests.Spike84
{
    /// <summary>
    /// Brief 84 item 1: what it costs to make a link set of N parts, by the paths the region uses. One size, kind and physicality per run (environment: SPIKE84_N, SPIKE84_KIND box|hollow, SPIKE84_PHYS 0|1,
    /// SPIKE84_REPS, SPIKE84_VARIANTS), one test process per run (run-spike84.sh), so a native crash is recorded against its size.
    /// <list type="bullet">
    /// <item>a: the viewer link as sent: N-1 <c>PrepChildPrimAndLinkCmd</c> (meshing, then <c>LinkPrimAsChildSync(delayInertiaRecalc: false)</c>), wall clock from the first queued to the last linked.</item>
    /// <item>a2: the same call as a, <c>LinkPrimAsChildSync(..., false)</c> in a loop on the simulation thread with the shapes meshed beforehand: the engine's own part of a, with the curve at checkpoints.</item>
    /// <item>c: the same loop with <c>delayInertiaRecalc: true</c> and one <c>UpdateMassAndInertia</c> at the end: what the rez of a stored object does, without the rez's meshing and prim creation.</item>
    /// <item>b: the rez of a stored object, <c>BulkAddPrimShapes</c> with all N parts (meshing, creating, linking with the delay, one recalculation).</item>
    /// <item>u: one <c>UpdateMassAndInertia</c> on the finished set (the unit cost the per-child recalculation pays N times).</item>
    /// </list>
    /// Prints; asserts nothing about the numbers.
    /// </summary>
    [TestFixture, Explicit, Category("Spike84")]
    public class Item1Build
    {
        private static readonly int[] Checkpoints = { 32, 128, 255, 256, 257, 1000, 5000, 10000 };

        [Test]
        public void BuildCost()
        {
            int n = Results.EnvInt("SPIKE84_N", 128);
            string kindName = Results.Env("SPIKE84_KIND", "box");
            PartKind kind = kindName == "hollow" ? PartKind.Hollow : PartKind.Box;
            bool physical = Results.Env("SPIKE84_PHYS", "0") == "1";
            string physName = Results.Env("SPIKE84_PHYS", "0");
            int reps = Results.EnvInt("SPIKE84_REPS", n <= 1000 ? 5 : 3);
            string variants = Results.Env("SPIKE84_VARIANTS", "a,a2,c,b,u");
            string tag = $"I1 n={n} kind={kindName} phys={physName}";

            Results.Write("START " + tag);
            try
            {
                foreach (string variant in variants.Split(','))
                {
                    List<double> times = new List<double>();
                    string extra = string.Empty;
                    for (int rep = 0; rep < reps + 1; rep++)   // the first is the warm-up and is not counted
                    {
                        using Rig rig = new Rig();
                        double ms;
                        switch (variant)
                        {
                            case "a": ms = ViewerLink(rig, kind, n, physical, out extra); break;
                            case "a2": ms = EngineLoop(rig, kind, n, physical, false, rep == reps, out extra); break;
                            case "c": ms = EngineLoop(rig, kind, n, physical, true, false, out extra); break;
                            case "b": ms = Rez(rig, kind, n, physical, out extra); break;
                            case "u": ms = UnitCost(rig, kind, n, physical, out extra); break;
                            default: throw new ArgumentException(variant);
                        }

                        if (rep > 0) times.Add(ms);
                        // a run that is already very slow is not repeated: three more of it would only cost the session
                        if (ms > 120000 && rep >= 1)
                        {
                            Results.Write($"{tag} variant={variant} note=stopped repeating after {ms:F0} ms");
                            break;
                        }
                    }

                    Results.Write($"{tag} variant={variant} reps={times.Count} median_ms={Results.F(Rig.Median(times))} worst_ms={Results.F(Rig.Worst(times))} all={string.Join("/", times.Select(Results.F))} {extra}");
                }

                Results.Write("END ok " + tag);
            }
            catch (Exception e)
            {
                Results.Write("END exception " + tag + " " + e.GetType().Name + ": " + e.Message.Replace('\n', ' '));
                throw;
            }
        }

        private static string Describe(JoltPrim root)
        {
            return $"complexity={root.TotalComplexity} children={root.ChildShapes.Count} unattached={root.ChildShapes.Values.Count(s => !s.Attached)}";
        }

        private static double ViewerLink(Rig rig, PartKind kind, int n, bool physical, out string extra)
        {
            JoltPrim[] prims = rig.SeparatePrims(kind, n, physical, 40f);
            Stopwatch sw = Stopwatch.StartNew();
            // brief 85: the region opens a batch on the root round the links of one viewer link (SPIKE85_BATCH=1)
            bool batch = Results.Env("SPIKE85_BATCH", "0") == "1";
            if (batch) prims[0].BeginLinkBatch();
            for (int i = 1; i < n; i++)
                prims[i].LinkToNewParent(prims[0], Rig.Cell(i, n), Quaternion.Identity);
            if (batch) prims[0].EndLinkBatch();
            rig.WaitForChildren(prims[0], n - 1);
            sw.Stop();
            string d = string.Empty;
            rig.RunSync(s => d = Describe(prims[0]));
            extra = d;
            return sw.Elapsed.TotalMilliseconds;
        }

        private static double EngineLoop(Rig rig, PartKind kind, int n, bool physical, bool delay, bool recordCurve, out string extra)
        {
            JoltPrim[] prims = rig.SeparatePrims(kind, n, physical, 40f);
            PhysicsShape[] shapes = new PhysicsShape[n];
            using (CountdownEvent done = new CountdownEvent(Math.Max(1, n - 1)))
            {
                if (n == 1) done.Signal();
                for (int i = 1; i < n; i++)
                {
                    int idx = i;
                    rig.Scene.MeshingStageImpl.QueueForMeshing(prims[i].SOPName, prims[i].Shape, prims[i].Size, MeshingStage.SCULPT_MESH_LOD, physical, null, false, shape =>
                    {
                        shapes[idx] = shape;
                        done.Signal();
                    });
                }

                if (!done.Wait(600000)) throw new TimeoutException("meshing did not finish");
            }

            double total = 0;
            string desc = string.Empty;
            rig.RunSync(scene =>
            {
                JoltPrim root = prims[0];
                Stopwatch sw = Stopwatch.StartNew();
                StringBuilderLite curveText = new StringBuilderLite();
                for (int i = 1; i < n; i++)
                {
                    prims[i].Parent = root;
                    root.LinkPrimAsChildSync(shapes[i], prims[i], Rig.Cell(i, n), Quaternion.Identity, delay);
                    if (recordCurve && Array.IndexOf(Checkpoints, i + 1) >= 0)
                        curveText.Add($"{i + 1}:{sw.Elapsed.TotalMilliseconds:F1}");
                }

                if (delay) root.UpdateMassAndInertia();
                total = sw.Elapsed.TotalMilliseconds;
                string curve = curveText.ToString();
                desc = Describe(root);
                if (curve.Length > 0) desc += " curve_parts:cumulative_ms=" + curve;
            });
            extra = desc;
            return total;
        }

        private static double Rez(Rig rig, PartKind kind, int n, bool physical, out string extra)
        {
            Stopwatch sw = Stopwatch.StartNew();
            JoltPrim root = rig.RezSet(kind, n, physical, 40f);
            sw.Stop();
            string d = string.Empty;
            rig.RunSync(s => d = Describe(root));
            extra = d;
            return sw.Elapsed.TotalMilliseconds;
        }

        private static double UnitCost(Rig rig, PartKind kind, int n, bool physical, out string extra)
        {
            JoltPrim root = rig.RezSet(kind, n, physical, 40f);
            double[] times = new double[5];
            rig.RunSync(s =>
            {
                for (int i = 0; i < times.Length; i++)
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    root.UpdateMassAndInertia();
                    times[i] = sw.Elapsed.TotalMilliseconds;
                }
            });
            extra = $"updatemass_ms_of_5={string.Join("/", times.Select(Results.F))}";
            return Rig.Median(times);
        }

        private sealed class StringBuilderLite
        {
            private readonly List<string> _parts = new List<string>();
            public void Add(string s) => _parts.Add(s);
            public override string ToString() => string.Join(",", _parts);
        }
    }
}
