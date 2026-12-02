using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Halcyon.Physics.Manager;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests.Spike84
{
    /// <summary>
    /// Brief 84 item 4: the 256-hull cap (<c>JoltPrim.MAX_DYNAMIC_COMPLEXITY</c>) as it behaves. Each step writes its own result line before the next begins, so a native crash is recorded at the step that caused it.
    /// <list type="bullet">
    /// <item><see cref="LinkPastTheCap"/> (4a): a physical root with children linked on one at a time past 256 hulls, then fall and rest, then unlink and relink attached and unattached children.</item>
    /// <item><see cref="MakePhysicalAtOnce"/> (4b): a non-physical set of N parts made physical in one go, and what is left after a refusal.</item>
    /// </list>
    /// SPIKE84_N parts (4a: the number of parts to link, root included), SPIKE84_KIND box|hollow.
    /// </summary>
    [TestFixture, Explicit, Category("Spike84")]
    public class Item4Cap
    {
        [Test]
        public void LinkPastTheCap()
        {
            int n = Results.EnvInt("SPIKE84_N", 300);
            string kindName = Results.Env("SPIKE84_KIND", "box");
            PartKind kind = kindName == "hollow" ? PartKind.Hollow : kindName == "unique" ? PartKind.Unique : PartKind.Box;
            string tag = $"I4a n={n} kind={kindName}";
            Results.Write("START " + tag);

            using Rig rig = new Rig();
            JoltPrim[] prims = rig.SeparatePrims(kind, n, true, 3f);
            JoltPrim root = prims[0];
            List<string> warnings = new List<string>();
            root.OnComplexityError += message => { lock (warnings) warnings.Add(message); };
            // brief 85: a child left out of the body is told once for a link, with the count, on its own event
            root.OnChildrenLeftOut += count => { lock (warnings) warnings.Add("left out: " + count); };

            // linked one at a time, each waited for, as a script or a viewer link of one prim after another does
            int firstOut = -1;
            List<int> out_ = new List<int>();
            for (int i = 1; i < n; i++)
            {
                prims[i].LinkToNewParent(root, Rig.Cell(i, n), Quaternion.Identity);
                rig.WaitForChildren(root, i);
                bool attached = false;
                int hulls = 0;
                rig.RunSync(s => { attached = root.ChildShapes[prims[i]].Attached; hulls = root.TotalComplexity; });
                if (!attached)
                {
                    out_.Add(i);
                    if (firstOut < 0) firstOut = i;
                }
            }

            string Ranges(List<int> list)
            {
                List<string> parts = new List<string>();
                for (int k = 0; k < list.Count;)
                {
                    int j = k;
                    while (j + 1 < list.Count && list[j + 1] == list[j] + 1) j++;
                    parts.Add(k == j ? list[k].ToString() : list[k] + "-" + list[j]);
                    k = j + 1;
                }

                return string.Join(",", parts);
            }

            lock (warnings)
            {
                Results.Write($"{tag} step=linked hulls={root.TotalComplexity} children_recorded={root.ChildShapes.Count} first_unattached_index={firstOut} unattached_count={out_.Count} unattached_indices={Ranges(out_)} warnings={warnings.Count} first_warning=\"{(warnings.Count > 0 ? warnings[0] : "")}\"");
            }

            int attachedParts = n - out_.Count;
            string State() => $"hulls={root.TotalComplexity} mass={root.Mass:F1} com=({root.CenterOfMass.X:F3},{root.CenterOfMass.Y:F3},{root.CenterOfMass.Z:F3}) attached_parts={attachedParts}";

            // expected centre of mass for boxes (not for the parts of different sizes): the mean of the attached cells' offsets (every box has the same mass)
            if (kind == PartKind.Box)
            {
                LibreMetaverse.Vector3 sum = LibreMetaverse.Vector3.Zero;
                for (int i = 0; i < n; i++)
                    if (!out_.Contains(i)) sum += Rig.Cell(i, n);
                LibreMetaverse.Vector3 mean = sum / attachedParts;
                Results.Write($"{tag} step=expected expected_mass={75f * attachedParts:F1} expected_com=({mean.X:F3},{mean.Y:F3},{mean.Z:F3}) all_n_mass_if_every_part_counted={75f * n:F1}");
            }

            rig.Step(1);
            Results.Write($"{tag} step=before-fall {State()} is_physical={root.IsPhysical}");
            double[] times = rig.StepTimed(300);
            LibreMetaverse.Vector3 at = root.Position;
            bool active = true;
            rig.RunSync(s => active = s.World.Bodies.IsActive(root.Body));
            Results.Write($"{tag} step=after-300-frames-fall-and-rest root_z={at.Z:F3} root_x={at.X:F3} expected_rest_z_if_flat={Rig.Ground + Rig.Pitch / 2f:F3} velocity={root.Velocity.Length():F4} active={active} step_median_ms={Results.F(Rig.Median(times))} {State()}");

            // where the parts are: a short ray down from just above a cell's top face. A part that is in the body is hit at once; a cell whose part is not in the body is empty, and the ray runs on to the part below it
            int presentAttached = 0, probedAttached = 0, presentOut = 0, probedOut = 0;
            LibreMetaverse.Vector3 rootAt = root.Position;
            foreach (int i in new[] { 1, n / 4, n / 2, 255 < n ? 255 : n - 1, 256 < n ? 256 : n - 1, n - 1 }.Distinct())
            {
                bool isOut = out_.Contains(i);
                LibreMetaverse.Vector3 cell = Rig.Cell(i, n);
                float half = kind == PartKind.Unique ? (0.30f + (i % 300) * 0.0005f) / 2f : Rig.Pitch / 2f;
                var hits = rig.Scene.RayCastWorld(new LibreMetaverse.Vector3(rootAt.X + cell.X, rootAt.Y + cell.Y, rootAt.Z + cell.Z + half + 0.1f), new LibreMetaverse.Vector3(0f, 0f, -1f), 0.3f, 1);
                bool present = hits.Count > 0 && ReferenceEquals(hits[0].CollisionActor, root);
                if (isOut) { probedOut++; if (present) presentOut++; }
                else { probedAttached++; if (present) presentAttached++; }
            }

            Results.Write($"{tag} step=rays probed_attached={probedAttached} part_found_in_body={presentAttached} probed_unattached={probedOut} part_found_in_body_unattached={presentOut}");

            // the unattached children: do they have a body of their own?
            int own = 0;
            rig.RunSync(s => { foreach (int i in out_) if (!prims[i].IsChild) own++; });
            Results.Write($"{tag} step=unattached-children-with-a-body-of-their-own count={own} of {out_.Count}");

            // unlink an attached child and relink it: room for exactly one hull again
            int victim = 10 < n ? 10 : n - 1;
            prims[victim].DelinkFromParent(rootAt + Rig.Cell(victim, n), Quaternion.Identity);
            rig.WaitFor(root, prims[victim]);
            rig.Step(2);
            Results.Write($"{tag} step=unlinked-attached index={victim} {State()} children_recorded={root.ChildShapes.Count} victim_has_body={!prims[victim].IsChild} victim_physical={prims[victim].IsPhysical}");
            if (out_.Count > 0)
            {
                // with a hull free, does the next unattached child, linked afresh, get in?
                int retry = out_[0];
                Results.Write($"{tag} step=about-to-unlink-an-unattached-child index={retry}");
                prims[retry].DelinkFromParent(rootAt + Rig.Cell(retry, n), Quaternion.Identity);
                rig.WaitFor(root, prims[retry]);
                rig.Step(2);
                Results.Write($"{tag} step=unlinked-unattached index={retry} {State()} children_recorded={root.ChildShapes.Count} has_body={!prims[retry].IsChild} physical={prims[retry].IsPhysical}");

                prims[retry].LinkToNewParent(root, Rig.Cell(retry, n), Quaternion.Identity);
                rig.WaitFor(root, prims[retry]);
                rig.Step(2);
                bool attachedNow = root.ChildShapes.TryGetValue(prims[retry], out RelatedShapes r) && r.Attached;
                Results.Write($"{tag} step=relinked-previously-unattached index={retry} attached_now={attachedNow} {State()} children_recorded={root.ChildShapes.Count}");
            }

            prims[victim].LinkToNewParent(root, Rig.Cell(victim, n), Quaternion.Identity);
            rig.WaitFor(root, prims[victim]);
            rig.Step(2);
            bool victimIn = root.ChildShapes.TryGetValue(prims[victim], out RelatedShapes rv) && rv.Attached;
            Results.Write($"{tag} step=relinked-victim index={victim} attached_now={victimIn} hulls={root.TotalComplexity} children_recorded={root.ChildShapes.Count}");

            rig.Step(60);
            Results.Write($"{tag} step=final-step-ok root_z={root.Position.Z:F3} finite={float.IsFinite(root.Position.Z)}");
            Results.Write("END ok " + tag);
        }

        [Test]
        public void MakePhysicalAtOnce()
        {
            int n = Results.EnvInt("SPIKE84_N", 257);
            string kindName = Results.Env("SPIKE84_KIND", "box");
            PartKind kind = kindName == "hollow" ? PartKind.Hollow : kindName == "unique" ? PartKind.Unique : PartKind.Box;
            string tag = $"I4b n={n} kind={kindName}";
            Results.Write("START " + tag);

            using Rig rig = new Rig();
            JoltPrim[] prims = rig.RezSetAll(kind, n, false, 0.3f);
            JoltPrim root = prims[0];
            List<string> warnings = new List<string>();
            root.OnComplexityError += message => { lock (warnings) warnings.Add(message); };
            rig.Step(2);
            Results.Write($"{tag} step=static-set hulls={root.TotalComplexity} children={root.ChildShapes.Count} is_physical={root.IsPhysical} (hulls counted as for a static set: one per part)");

            Stopwatch sw = Stopwatch.StartNew();
            rig.Scene.AddPhysicsActorTaint(root, TaintType.MadeDynamic);
            rig.WaitFor(root);
            double askMs = sw.Elapsed.TotalMilliseconds;
            rig.Step(2);
            int out_ = 0;
            rig.RunSync(s => out_ = root.ChildShapes.Values.Count(c => !c.Attached));
            lock (warnings)
            {
                Results.Write($"{tag} step=made-physical ask_to_answer_ms={Results.F(askMs)} is_physical={root.IsPhysical} hulls={root.TotalComplexity} children={root.ChildShapes.Count} unattached={out_} warnings={warnings.Count} first_warning=\"{(warnings.Count > 0 ? warnings[0] : "")}\"");
            }

            // after a refusal: is the set still a working static object?
            double[] times = rig.StepTimed(30);
            var hits = rig.Scene.RayCastWorld(new LibreMetaverse.Vector3(root.Position.X, root.Position.Y, root.Position.Z + 20f), new LibreMetaverse.Vector3(0f, 0f, -1f), 60f, 1);
            Results.Write($"{tag} step=after-answer step_median_ms={Results.F(Rig.Median(times))} ray_hits_object={hits.Count > 0 && ReferenceEquals(hits[0].CollisionActor, root)} root_z={root.Position.Z:F3}");

            if (!root.IsPhysical && n > 1)
            {
                // unlink children until it is allowed, then ask again
                int removed = 0;
                int limit = kind == PartKind.Box ? n - 256 : n - 11;   // a hollow part counts 22 hulls when physical: 11 fit
                for (int i = n - 1; i >= 1 && removed < limit; i--)
                {
                    prims[i].DelinkFromParent(Rig.RootAt(n, 0.3f) + Rig.Cell(i, n), Quaternion.Identity);
                    removed++;
                }

                rig.WaitFor(root);
                rig.Step(2);
                warnings.Clear();
                rig.Scene.AddPhysicsActorTaint(root, TaintType.MadeDynamic);
                rig.WaitFor(root);
                rig.Step(60);
                Results.Write($"{tag} step=asked-again-after-unlinking-{removed} is_physical={root.IsPhysical} hulls={root.TotalComplexity} warnings={warnings.Count} root_z={root.Position.Z:F3}");
            }

            Results.Write("END ok " + tag);
        }
    }
}
