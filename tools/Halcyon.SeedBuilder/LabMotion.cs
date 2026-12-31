using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>The three groups of things that move in the motion region.</summary>
    public enum MotionGroup
    {
        /// <summary>An avatar made by the spawner (<c>botCreateBot</c>): the map change notices do not cover avatars.</summary>
        Bot,

        /// <summary>A real vehicle (<c>llSetVehicleType</c> and the vehicle parameters) with no driver: its script drives it.</summary>
        Vehicle,

        /// <summary>A physical prim moved with <c>llMoveToTarget</c>, <c>llSetHoverHeight</c> or forces.</summary>
        Physical,
    }

    /// <summary>One thing that moves in the motion region: an object (a vehicle or a physical prim), with its course.</summary>
    /// <param name="Name">The object's name (unique in the region).</param>
    /// <param name="Group">Vehicle or physical prim.</param>
    /// <param name="Kind">The script's word for how it moves: <c>airplane</c>, <c>balloon</c>, <c>car</c>, <c>hovercraft</c>; <c>target</c>, <c>hover</c>, <c>force</c>, <c>drop</c>.</param>
    /// <param name="Shape">The shape's name, for the manifest.</param>
    /// <param name="Size">The object's size in metres.</param>
    /// <param name="Colour">Red, green and blue.</param>
    /// <param name="Speed">The speed in the description, m/s.</param>
    /// <param name="Course">The waypoints, region-local metres; the first is the home. The course loops.</param>
    public sealed record MotionThing(string Name, MotionGroup Group, string Kind, string Shape, Vector3 Size, (float R, float G, float B) Colour, float Speed, IReadOnlyList<Vector3> Course)
    {
        /// <summary>Where it starts, and where it goes when it is lost: the first waypoint.</summary>
        public Vector3 Home { get { return Course[0]; } }

        /// <summary>The lowest altitude of the waypoints.</summary>
        public float Lowest { get { return Course.Min(p => p.Z); } }

        /// <summary>The highest altitude of the waypoints.</summary>
        public float Highest { get { return Course.Max(p => p.Z); } }

        /// <summary>The description the script reads: <c>kind speed lowest highest</c>.</summary>
        public string Description { get { return Kind + " " + LabMotion.Number(Speed) + " " + LabMotion.Number(Lowest) + " " + LabMotion.Number(Highest); } }

        /// <summary>The script that drives it.</summary>
        public string Script { get { return Group == MotionGroup.Vehicle ? "motion-vehicle" : "motion-physical"; } }
    }

    /// <summary>One bot of the spawner: its name, how it moves (walk or fly) and its course.</summary>
    public sealed record MotionBot(string First, string Last, string Mode, IReadOnlyList<Vector3> Course)
    {
        public string FullName { get { return First + " " + Last; } }

        public float Lowest { get { return Course.Min(p => p.Z); } }

        public float Highest { get { return Course.Max(p => p.Z); } }
    }

    /// <summary>
    /// The motion region (lab 0c, "Map Lab Motion"): a plain with one hill, and everything that moves on it, all the time, at altitudes from the ground to 200 m, so that the region's map change notices
    /// (<c>docs/map-change-notices.md</c>) have moving, stored objects to report: six bots (made by a spawner), four vehicles with no driver, eight physical prims, and one control that pauses and resumes all of it.
    /// Nothing that moves has a course within <see cref="Margin"/> m of an edge. Each object's course is a notecard in its inventory, written from the table below, so the script and the manifest cannot disagree.
    /// </summary>
    public static class LabMotion
    {
        /// <summary>The features' names in the manifest.</summary>
        public const string PhysicalFeature = "motion/physical-prim", VehicleFeature = "motion/vehicle", BotsFeature = "motion/bots", ControlFeature = "motion/control";

        /// <summary>No course comes nearer than this to an edge of the region, in metres.</summary>
        public const float Margin = 10f;

        /// <summary>The highest altitude any course reaches, in metres.</summary>
        public const float Ceiling = 200f;

        /// <summary>The channel the control listens on, and the one it speaks to the moving objects on (the scripts' <c>CONTROL_CHANNEL</c>).</summary>
        public const int ChatChannel = 7120;

        /// <summary>The name of the control object, and of the spawner.</summary>
        public const string ControlName = "Motion control", SpawnerName = "Motion bots";

        /// <summary>The item names of the notecards in the objects: the course of a vehicle or a physical prim, and the bots of the spawner.</summary>
        public const string CourseCard = "course", BotsCard = "bots";

        private static readonly Vector3 Hill = new Vector3((float)LabTerrain.HillMotion.X, (float)LabTerrain.HillMotion.Y, 0f);

        private static float Ground(double x, double y) { return (float)LabTerrain.TerrainMotion(x, y); }

        // A ring of waypoints round (cx, cy) with the radii rx and ry, one for each altitude in zs, round the compass from start degrees (counter-clockwise, or clockwise when reversed).
        private static Vector3[] Ring(float cx, float cy, float rx, float ry, float[] zs, double start = 0.0, bool reverse = false)
        {
            Vector3[] points = new Vector3[zs.Length];
            for (int i = 0; i < zs.Length; i++)
            {
                double angle = (start + (reverse ? -360.0 : 360.0) * i / zs.Length) * Math.PI / 180.0;
                points[i] = new Vector3((float)Math.Round(cx + rx * Math.Cos(angle)), (float)Math.Round(cy + ry * Math.Sin(angle)), zs[i]);
            }
            return points;
        }

        // A ring that follows the ground: each waypoint is the ground there plus lift.
        private static Vector3[] GroundRing(float cx, float cy, float rx, float ry, int count, float lift, double start = 0.0, bool reverse = false)
        {
            Vector3[] points = Ring(cx, cy, rx, ry, new float[count], start, reverse);
            for (int i = 0; i < count; i++)
                points[i] = new Vector3(points[i].X, points[i].Y, (float)Math.Round(Ground(points[i].X, points[i].Y) + lift, 1));
            return points;
        }

        // A course along given places on the ground, each waypoint the ground there plus lift.
        private static Vector3[] OnGround((float X, float Y)[] places, float lift)
        {
            return places.Select(p => new Vector3(p.X, p.Y, (float)Math.Round(Ground(p.X, p.Y) + lift, 1))).ToArray();
        }

        /// <summary>The eight physical prims: four techniques (<c>target</c>, <c>hover</c>, <c>force</c>, <c>drop</c>), seven shapes and sizes, courses over the whole region.</summary>
        public static IReadOnlyList<MotionThing> PhysicalPrims { get; } = new[]
        {
            new MotionThing("Motion prim 1 sphere", MotionGroup.Physical, "target", "sphere", new Vector3(2f, 2f, 2f), (0.9f, 0.3f, 0.3f), 6f, Ring(55, 105, 22, 22, new float[] { 40, 90, 150, 100, 60, 170, 120, 50 })),
            new MotionThing("Motion prim 2 cube", MotionGroup.Physical, "target", "box", new Vector3(1.5f, 1.5f, 1.5f), (0.3f, 0.5f, 0.95f), 9f, Ring(185, 125, 35, 20, new float[] { 200, 140, 90, 160, 70, 190 })),
            new MotionThing("Motion prim 3 torus", MotionGroup.Physical, "target", "torus", new Vector3(2.5f, 2.5f, 0.7f), (0.95f, 0.8f, 0.2f), 5f, Ring(70, 200, 25, 15, new float[] { 50, 70, 110, 60, 90, 45 })),
            new MotionThing("Motion prim 4 hover cylinder", MotionGroup.Physical, "hover", "cylinder", new Vector3(1.2f, 1.2f, 2.5f), (0.3f, 0.8f, 0.4f), 6f, Ring(130, 222, 50, 10, new float[] { 50, 110, 170, 110, 60, 140 })),
            new MotionThing("Motion prim 5 hover ball", MotionGroup.Physical, "hover", "sphere", new Vector3(1.6f, 1.6f, 1.6f), (0.8f, 0.4f, 0.9f), 7f, Ring(225, 222, 12, 12, new float[] { 35, 80, 120, 60, 100, 45 })),
            new MotionThing("Motion prim 6 force box", MotionGroup.Physical, "force", "box", new Vector3(1.2f, 1.2f, 1.2f), (1.0f, 0.55f, 0.1f), 5f, Ring(45, 160, 15, 15, new float[] { 60, 130, 90, 160, 70, 120 })),
            new MotionThing("Motion prim 7 drop sphere", MotionGroup.Physical, "drop", "sphere", new Vector3(1.8f, 1.8f, 1.8f), (0.95f, 0.95f, 0.95f), 8f, new[] { new Vector3(120, 170, 200), new Vector3(145, 175, 170), new Vector3(130, 185, 190) }),
            new MotionThing("Motion prim 8 drop box", MotionGroup.Physical, "drop", "box", new Vector3(1.4f, 1.4f, 1.4f), (0.2f, 0.2f, 0.25f), 6f, new[] { new Vector3(95, 95, 120), new Vector3(105, 105, 150), new Vector3(95, 110, 110) }),
        };

        /// <summary>The four vehicles: an airplane (a big loop that climbs and dives between 60 and 200 m), a balloon (its hover height steps between 40 and 200 m), a car (on the ground, over the hill) and a hovercraft.</summary>
        public static IReadOnlyList<MotionThing> Vehicles { get; } = new[]
        {
            new MotionThing("Motion vehicle 1 airplane", MotionGroup.Vehicle, "airplane", "box", new Vector3(5f, 2.4f, 0.6f), (0.9f, 0.9f, 0.95f), 14f, Ring(128, 128, 95, 70, new float[] { 80, 120, 160, 200, 160, 120, 80, 60 })),
            new MotionThing("Motion vehicle 2 balloon", MotionGroup.Vehicle, "balloon", "sphere", new Vector3(3f, 3f, 3.6f), (0.95f, 0.35f, 0.35f), 5f, Ring(128, 128, 30, 25, new float[] { 60, 120, 200, 140, 80, 40 })),
            new MotionThing("Motion vehicle 3 car", MotionGroup.Vehicle, "car", "box", new Vector3(3.2f, 1.6f, 0.8f), (0.25f, 0.55f, 0.95f), 8f,
                OnGround(new (float, float)[] { (50, 30), (110, 30), (170, 45), (200, 60), (235, 45), (235, 90), (200, 100), (150, 95), (100, 70), (55, 60) }, 0.9f)),
            new MotionThing("Motion vehicle 4 hovercraft", MotionGroup.Vehicle, "hovercraft", "box", new Vector3(4f, 2f, 0.6f), (0.2f, 0.75f, 0.7f), 7f, Ring(200, 180, 28, 22, new float[] { 40, 80, 120, 70, 100, 50 })),
        };

        /// <summary>The six bots: two that walk over the hill (a line over its top and back round it, and a wide loop across its flank) and four that fly, between 40 and 200 m.</summary>
        public static IReadOnlyList<MotionBot> Bots { get; } = new[]
        {
            new MotionBot("Motion", "Walker1", "walk", OnGround(new (float, float)[] { (140, 60), (165, 60), (190, 60), (215, 60), (230, 75), (190, 95), (150, 85) }, 1f)),
            new MotionBot("Motion", "Walker2", "walk", GroundRing(165, 60, 60, 38, 8, 1f, 20.0, true)),
            new MotionBot("Motion", "Flier1", "fly", Ring(128, 128, 60, 60, new float[] { 50, 100, 150, 200, 150, 100 })),
            new MotionBot("Motion", "Flier2", "fly", Ring(70, 70, 40, 40, new float[] { 40, 90, 140, 90 }, 45.0)),
            new MotionBot("Motion", "Flier3", "fly", Ring(190, 195, 35, 35, new float[] { 120, 80, 160, 100, 200, 140 }, 0.0, true)),
            new MotionBot("Motion", "Flier4", "fly", Ring(60, 200, 30, 30, new float[] { 60, 120, 70, 150, 90 }, 90.0)),
        };

        /// <summary>Every moving thing that is an object: the vehicles, then the physical prims.</summary>
        public static IEnumerable<MotionThing> Things { get { return Vehicles.Concat(PhysicalPrims); } }

        /// <summary>Where the control and the spawner stand (on the ground, the south-west corner of the plain).</summary>
        public static readonly (float X, float Y) ControlAt = (20f, 20f), SpawnerAt = (20f, 26f);

        // ---- text --------------------------------------------------------------------------------------------

        /// <summary>A number as the scripts read it: invariant, no more than one decimal.</summary>
        public static string Number(float value)
        {
            return Math.Round(value, 1).ToString("0.0", CultureInfo.InvariantCulture);
        }

        private static string Vector(Vector3 v)
        {
            return "<" + Math.Round(v.X, 1).ToString("0.#", CultureInfo.InvariantCulture) + ", " + Math.Round(v.Y, 1).ToString("0.#", CultureInfo.InvariantCulture) + ", " + Math.Round(v.Z, 1).ToString("0.#", CultureInfo.InvariantCulture) + ">";
        }

        /// <summary>The "course" notecard of a vehicle or a physical prim: its home, then its waypoints.</summary>
        public static string CourseText(MotionThing thing)
        {
            StringBuilder text = new StringBuilder();
            text.Append("# The course of ").Append(thing.Name).Append(" (").Append(thing.Kind).Append("), region metres. It loops. Written with the region: do not edit.\n");
            text.Append("home ").Append(Vector(thing.Home)).Append('\n');
            foreach (Vector3 p in thing.Course)
                text.Append(Vector(p)).Append('\n');
            return text.ToString();
        }

        /// <summary>The "bots" notecard of the spawner: for each bot "bot first last walk|fly", then its waypoints.</summary>
        public static string BotsText()
        {
            StringBuilder text = new StringBuilder();
            text.Append("# The bots of the motion region and their courses, region metres. Each loops. Written with the region: do not edit.\n");
            foreach (MotionBot bot in Bots)
            {
                text.Append("bot ").Append(bot.First).Append(' ').Append(bot.Last).Append(' ').Append(bot.Mode).Append('\n');
                foreach (Vector3 p in bot.Course)
                    text.Append(Vector(p)).Append('\n');
            }
            return text.ToString();
        }

        // ---- building ----------------------------------------------------------------------------------------

        private static string Hover(MotionThing thing)
        {
            string text = thing.Name + "\n" + thing.Kind + ", " + Number(thing.Speed) + " m/s, " + (int)thing.Lowest + " to " + (int)thing.Highest + " m, " + thing.Course.Count + " waypoints\nTouch the Motion control to pause";
            return text.Length > 254 ? text.Substring(0, 254) : text;
        }

        private static PrimitiveBaseShape ShapeOf(string shape)
        {
            switch (shape)
            {
                case "sphere": return Shapes.Sphere();
                case "cylinder": return Shapes.Cylinder();
                case "torus": return Shapes.Torus();
                default: return RegionBuilder.Box();
            }
        }

        public static void Build(LabBuilder lab)
        {
            foreach (MotionThing thing in Things)
            {
                SceneObjectGroup group = lab.Builder.Add(thing.Name, ShapeOf(thing.Shape), thing.Size, thing.Home);
                group.RootPart.Description = thing.Description;
                RegionBuilder.Colour(group.RootPart, thing.Colour.R, thing.Colour.G, thing.Colour.B);
                RegionBuilder.HoverText(group.RootPart, Hover(thing), 255, 255, 180);
                lab.Builder.AddNotecardText(group.RootPart, CourseCard, CourseText(thing));
                lab.Builder.AddScript(group.RootPart, thing.Script);
                lab.Cite(thing.Group == MotionGroup.Vehicle ? VehicleFeature : PhysicalFeature, group, false,
                    ("kind", thing.Kind),
                    ("shape", thing.Shape),
                    ("speed", Math.Round(thing.Speed, 1)),
                    ("lowestAltitude", Math.Round(thing.Lowest, 1)),
                    ("highestAltitude", Math.Round(thing.Highest, 1)),
                    ("waypoints", thing.Course.Count),
                    ("course", thing.Course.Select(p => new[] { Math.Round(p.X, 1), Math.Round(p.Y, 1), Math.Round(p.Z, 1) }).ToArray()),
                    ("home", new[] { Math.Round(thing.Home.X, 1), Math.Round(thing.Home.Y, 1), Math.Round(thing.Home.Z, 1) }),
                    ("physical", "made physical by its script when it starts"),
                    ("driver", thing.Group == MotionGroup.Vehicle ? "none: the script drives it" : "none"));
            }

            Spawner(lab);
            Control(lab);
        }

        // The spawner: a small box on the ground, with the "bots" notecard and the script that makes the bots.
        private static void Spawner(LabBuilder lab)
        {
            Vector3 size = new Vector3(0.8f, 0.8f, 1.2f);
            Vector3 at = new Vector3(SpawnerAt.X, SpawnerAt.Y, Ground(SpawnerAt.X, SpawnerAt.Y) + size.Z / 2f);
            SceneObjectGroup group = lab.Builder.Add(SpawnerName, RegionBuilder.Box(), size, at);
            RegionBuilder.Colour(group.RootPart, 0.4f, 0.8f, 0.4f);
            RegionBuilder.HoverText(group.RootPart, "Motion bots: starting", 180, 255, 180);
            lab.Builder.AddNotecardText(group.RootPart, BotsCard, BotsText());
            lab.Builder.AddScript(group.RootPart, "motion-bots");
            lab.Cite(BotsFeature, group, false,
                ("bots", Bots.Count),
                ("walking", Bots.Count(b => b.Mode == "walk")),
                ("flying", Bots.Count(b => b.Mode == "fly")),
                ("lowestAltitude", Math.Round(Bots.Min(b => b.Lowest), 1)),
                ("highestAltitude", Math.Round(Bots.Max(b => b.Highest), 1)),
                ("appearance", "the owner's: no outfit is named, so botCreateBot uses the owner's present appearance, or the stored one when the owner is not in the region"),
                ("course", Bots.Select(b => new
                {
                    name = b.FullName,
                    mode = b.Mode,
                    lowestAltitude = Math.Round(b.Lowest, 1),
                    highestAltitude = Math.Round(b.Highest, 1),
                    waypoints = b.Course.Select(p => new[] { Math.Round(p.X, 1), Math.Round(p.Y, 1), Math.Round(p.Z, 1) }).ToArray(),
                }).ToArray()));
        }

        // The control: a post on the ground with a touch dialog and a chat channel.
        private static void Control(LabBuilder lab)
        {
            Vector3 size = new Vector3(0.6f, 0.6f, 2.4f);
            Vector3 at = new Vector3(ControlAt.X, ControlAt.Y, Ground(ControlAt.X, ControlAt.Y) + size.Z / 2f);
            SceneObjectGroup group = lab.Builder.Add(ControlName, RegionBuilder.Box(), size, at);
            RegionBuilder.Colour(group.RootPart, 0.95f, 0.85f, 0.3f);
            RegionBuilder.HoverText(group.RootPart, "Motion control", 255, 255, 150);
            lab.Builder.AddScript(group.RootPart, "motion-control");
            lab.Cite(ControlFeature, group, false,
                ("chatChannel", ChatChannel),
                ("commands", new[] { "pause", "resume", "home", "report" }),
                ("controls", Bots.Count + Vehicles.Count + PhysicalPrims.Count));
        }
    }
}
