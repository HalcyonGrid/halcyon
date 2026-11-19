using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The flat walk field of region B: a level, open rectangle (x 104 to 204, y 104 to 156; <see cref="TerrainModel.FieldMinX"/> and its neighbours) at the end of the border path, with a labelled row of
    /// things to walk into, one or more for each avatar check of <c>docs/physics-validation.md</c> (17 walking into things, 18 avatars and avatars, 19 riding). Every object is named
    /// <see cref="Prefix"/> and something, and its hover text says <c>Walk into me:</c> and what should happen. West to east, with the walking line at y = 128 (the border path's line):
    /// <list type="bullet">
    /// <item>x 104 to 114: the sign, the START disc (112, 130), the disc for two avatars (112, 124) and the bot partner box beside it (107, 124), whose script makes a second avatar for check 18;</item>
    /// <item>x 120 to 140: a wall (124, 140), a corner (124, 114 to 120), a doorway 1.2 m wide (136, 146) and one 0.6 m wide (136, 112);</item>
    /// <item>x 142 to 150: three small prims across the line (142, 122 to 130) and three steps, 0.2, 0.4 and 0.6 m high (148, 112 to 122);</item>
    /// <item>x 152 to 164: five round posts to weave between;</item>
    /// <item>x 173 to 184: the volume-detect box on the line (176, 128), the phantom box (176, 134), the gentle ramp (173 to 183, 150), and the two movers south of the line, the elevator (176, 118) and the slider (176, 110);</item>
    /// <item>x 186.8 to 201.2, y 123.8 to 136.2: the fenced pad of physical balls and crates, with one gate 2 m wide in the west side.</item>
    /// </list>
    /// The solid things stand on the ground and do not move by themselves; the physical ones start at rest on it and the fence keeps a pushed ball on the field.
    /// </summary>
    public static class WalkField
    {
        /// <summary>Every object of the field is named with this, so that a test or a tester can tell it from the rest.</summary>
        public const string Prefix = "Walk field: ";

        /// <summary>The line the border path and the walk follow.</summary>
        private const float Line = SeedWorld.PathY;

        // A thing for hover text colours: fixed things white-blue, physical orange, the phantom and the volume cyan, the movers green, the START spots green.
        private static readonly (byte r, byte g, byte b) Fixed = (210, 225, 255), Physical = (255, 200, 130), Ghost = (150, 240, 255), Mover = (170, 255, 170);

        internal static void Build(RegionBuilder b)
        {
            Start(b);
            Walls(b);
            SmallPrims(b);
            Steps(b);
            Weave(b);
            PhantomAndVolume(b);
            Movers(b);
            RampOfTheField(b);
            PhysicalPad(b);
        }

        /// <summary>The manifest's account of the field in <paramref name="region"/> (bounds, and every object with its name, prims, whether it is physical and its text), or null for a region that has none.</summary>
        public static object Manifest(BuiltRegion region)
        {
            List<SceneObjectGroup> field = region.Objects.Where(o => o.RootPart.Name.StartsWith(Prefix, StringComparison.Ordinal)).ToList();
            if (field.Count == 0)
                return null;

            return new
            {
                minX = TerrainModel.FieldMinX,
                maxX = TerrainModel.FieldMaxX,
                minY = TerrainModel.FieldMinY,
                maxY = TerrainModel.FieldMaxY,
                objects = field.Select(o => new
                {
                    name = o.RootPart.Name,
                    prims = o.GetParts().Count,
                    physical = (o.RootPart.ObjectFlags & (uint)PrimFlags.Physics) != 0,
                    text = o.RootPart.Text,
                }).ToArray(),
            };
        }

        // ---- shorthand ---------------------------------------------------------------------------------------

        // An object of the field standing on the ground at (x, y), of the given size, labelled with <label> and "Walk into me: " and what to expect.
        private static SceneObjectGroup Thing(RegionBuilder b, string name, PrimitiveBaseShape shape, Vector3 size, float x, float y, string expect, (byte r, byte g, byte b) colour, float lift = 0f)
        {
            SceneObjectGroup thing = b.Add(Prefix + name, shape, size, new Vector3(x, y, SeedWorld.OnGround(size.Z) + lift));
            Label(thing.RootPart, name, expect, colour);
            return thing;
        }

        private static void Label(SceneObjectPart part, string name, string expect, (byte r, byte g, byte b) colour)
        {
            string text = name + "\nWalk into me: " + expect;
            if (text.Length > 254)
                throw new InvalidOperationException("The hover text of " + name + " is " + text.Length + " characters: a part keeps 254");
            RegionBuilder.HoverText(part, text, colour.r, colour.g, colour.b);
        }

        // A prim of a linkset standing on the ground, centred at (x, y).
        private static SceneObjectPart LinkedBox(RegionBuilder b, SceneObjectGroup group, string name, Vector3 size, float x, float y)
        {
            return b.Link(group, name, RegionBuilder.Box(), size, new Vector3(x, y, SeedWorld.OnGround(size.Z)));
        }

        private static void Paint(SceneObjectPart part, UUID texture, float red, float green, float blue)
        {
            RegionBuilder.Texture(part, texture, f => f.RGBA = new Color4(red, green, blue, 1f));
        }

        // ---- the places ---------------------------------------------------------------------------------------

        private static void Start(RegionBuilder b)
        {
            SceneObjectGroup sign = Thing(b, "Sign", RegionBuilder.Box(), new Vector3(0.2f, 6f, 2.5f), 108f, 142f,
                "I am a plain wall. Start on the green START disc, walk east: walls, Doorway 1.2 m and 0.6 m, small prims, steps, weave posts, ramp, phantom and volume boxes, movers, then the fenced Physical balls and crates.",
                (255, 255, 255));
            RegionBuilder.Colour(sign.RootPart, 0.95f, 0.9f, 0.7f);

            SceneObjectGroup start = Thing(b, "START", Shapes.Cylinder(), new Vector3(3f, 3f, 0.1f), 112f, Line + 2f,
                "nothing happens: this is only the start. Stand here, check that the ground is flat and level, then walk east.", (150, 255, 150));
            RegionBuilder.Colour(start.RootPart, 0.2f, 0.85f, 0.3f);

            SceneObjectGroup pair = Thing(b, "Avatar pair spot", Shapes.Cylinder(), new Vector3(3f, 3f, 0.1f), 112f, Line - 4f,
                "stand here with another avatar and walk into it, and push it along. You should not pass through each other (check 18). Alone? Touch the Bot partner box beside it.", (150, 255, 150));
            RegionBuilder.Colour(pair.RootPart, 0.3f, 0.6f, 0.9f);

            BotPartner(b);
        }

        // The bot partner: a box 5 m west of the pair spot whose script (bot-partner) makes, drives and removes a second avatar for check 18, on a touch or on channel 7018. It is a control, not a thing to
        // walk into, so its hover text says how to use it. The script finds the spot 5 m east of the box.
        private static void BotPartner(RegionBuilder b)
        {
            SceneObjectGroup box = b.Add(Prefix + "Bot partner", RegionBuilder.Box(), new Vector3(0.6f, 0.6f, 1.2f), new Vector3(107f, Line - 4f, SeedWorld.OnGround(1.2f)));
            RegionBuilder.Colour(box.RootPart, 0.3f, 0.6f, 0.9f);
            RegionBuilder.HoverText(box.RootPart, "Bot partner (check 18): touch, or say /7018 make | walk at me | walk through | follow me | stand | remove", 150, 255, 150);
            b.AddScript(box.RootPart, "bot-partner");
        }

        // A wall, and a corner of two walls that meet.
        private static void Walls(RegionBuilder b)
        {
            SceneObjectGroup wall = Thing(b, "Wall", RegionBuilder.Box(), new Vector3(0.4f, 10f, 3f), 124f, 140f,
                "a solid wall 10 m long. You should stop at it without jitter, and not slide along it by yourself.", Fixed);
            Paint(wall.RootPart, DefaultTextures.Bricks, 1f, 1f, 1f);

            // The corner: a wall of 6 m going north from its south end, and another of 5 m going east from there.
            SceneObjectGroup corner = Thing(b, "Corner", RegionBuilder.Box(), new Vector3(0.4f, 6f, 3f), 124f, 117f,
                "two walls that meet at a corner. Walk into the inside corner, and along each wall into it. You should stop and not jitter or stick.", Fixed);
            Paint(corner.RootPart, DefaultTextures.Bricks, 1f, 1f, 1f);
            Paint(b.Link(corner, "Corner arm", RegionBuilder.Box(), new Vector3(5f, 0.4f, 3f), new Vector3(126.7f, 114.2f, SeedWorld.OnGround(3f))), DefaultTextures.Bricks, 1f, 1f, 1f);

            Doorway(b, "Doorway 1.2 m wide", 146f, 1.2f, "a doorway 1.2 m wide in a wall. You should walk through without catching an edge.");
            Doorway(b, "Doorway 0.6 m wide", 112f, 0.6f, "a doorway 0.6 m wide, about as wide as you are. Note whether you fit, and whether you jitter at the edges.");
        }

        // A wall of 8 m along y at x = 136 with a gap of the given width in the middle, centred at y: two boxes in one linkset (the south one is the root).
        private static void Doorway(RegionBuilder b, string name, float y, float gap, string expect)
        {
            const float length = 8f, thickness = 0.4f, height = 3f;
            float segment = (length - gap) / 2f;
            float offset = gap / 2f + segment / 2f;

            SceneObjectGroup door = Thing(b, name, RegionBuilder.Box(), new Vector3(thickness, segment, height), 136f, y - offset, expect, Fixed);
            Paint(door.RootPart, DefaultTextures.Cobbles, 1f, 1f, 1f);
            Paint(LinkedBox(b, door, "North segment", new Vector3(thickness, segment, height), 136f, y + offset), DefaultTextures.Cobbles, 1f, 1f, 1f);
        }

        // Three small prims across the walking line: a post as thin as a finger, a post 0.3 m across, a cube 0.2 m on a side.
        private static void SmallPrims(RegionBuilder b)
        {
            SceneObjectGroup thin = Thing(b, "Thin post 0.1 m", Shapes.Cylinder(), new Vector3(0.1f, 0.1f, 1.5f), 142f, Line - 6f,
                "a post as thin as a finger. You should be stopped by it, or slide round it smoothly.", Fixed);
            RegionBuilder.Colour(thin.RootPart, 0.9f, 0.5f, 0.2f);

            SceneObjectGroup post = Thing(b, "Post 0.3 m", Shapes.Cylinder(), new Vector3(0.3f, 0.3f, 2f), 142f, Line - 2f,
                "a post 0.3 m across. You should be stopped by it, or slide round it smoothly.", Fixed);
            RegionBuilder.Colour(post.RootPart, 0.9f, 0.5f, 0.2f);

            SceneObjectGroup cube = Thing(b, "Small cube 0.2 m", RegionBuilder.Box(), new Vector3(0.2f, 0.2f, 0.2f), 142f, Line + 2f,
                "a small solid cube, not physical. You may step up onto it, or be stopped by it: note which, and that it does not jitter.", Fixed);
            RegionBuilder.Colour(cube.RootPart, 0.9f, 0.5f, 0.2f);
        }

        // A curb 0.2 m high, a step 0.4 m (just under the 0.45 m an avatar climbs) and a step 0.6 m (over it).
        private static void Steps(RegionBuilder b)
        {
            (string name, float height, float y, string expect)[] steps =
            {
                ("Curb 0.2 m", 0.2f, 112f, "a curb 0.2 m high. You should step up onto it smoothly, and step down."),
                ("Step 0.4 m", 0.4f, 117f, "a step 0.4 m high, just under the 0.45 m an avatar climbs. You should step up onto it."),
                ("Step 0.6 m", 0.6f, 122f, "a step 0.6 m high, more than an avatar climbs. You should be stopped at its edge."),
            };
            foreach ((string name, float height, float y, string expect) in steps)
            {
                SceneObjectGroup step = Thing(b, name, RegionBuilder.Box(), new Vector3(1f, 3f, height), 148f, y, expect, Fixed);
                Paint(step.RootPart, DefaultTextures.GraniteBlock, 1f, 1f, 1f);
            }
        }

        // Five round posts in a row from west to east, on alternate sides of the walking line.
        private static void Weave(RegionBuilder b)
        {
            for (int i = 0; i < 5; i++)
            {
                SceneObjectGroup post = Thing(b, "Weave cylinder " + (i + 1), Shapes.Cylinder(), new Vector3(0.8f, 0.8f, 2.5f), 152f + 3f * i, Line + (i % 2 == 0 ? 1.5f : -1.5f),
                    "a round post, one of five. Weave between them, left and right of each. You should slide round without catching.", Fixed);
                Paint(post.RootPart, DefaultTextures.Cedar, 1f, 1f, 1f);
            }
        }

        // A phantom box (nothing stops you) and a volume-detect box (nothing stops you, and it says so in chat), on the walking line east of the weave.
        private static void PhantomAndVolume(RegionBuilder b)
        {
            SceneObjectGroup volume = Thing(b, "Volume-detect box", RegionBuilder.Box(), new Vector3(3f, 3f, 2.5f), 176f, Line,
                "a volume box. It does not stop you, and says in chat when you go in and when you come out.", Ghost);
            RegionBuilder.Colour(volume.RootPart, 0.4f, 0.9f, 1f, 0.35f);
            b.AddScript(volume.RootPart, "volume");

            SceneObjectGroup phantom = Thing(b, "Phantom box", RegionBuilder.Box(), new Vector3(3f, 3f, 2.5f), 176f, Line + 6f,
                "a phantom box. You should walk straight through it and nothing should stop you.", Ghost);
            RegionBuilder.Colour(phantom.RootPart, 0.9f, 0.4f, 1f, 0.35f);
            RegionBuilder.Phantom(phantom);
        }

        // An elevator that rises 3 m and a slider that moves 6 m east, both non-physical, moved by one script that reads the travel from the object's description.
        private static void Movers(RegionBuilder b)
        {
            SceneObjectGroup elevator = Thing(b, "Elevator", RegionBuilder.Box(), new Vector3(2.5f, 2.5f, 0.2f), 176f, Line - 10f,
                "a platform that rises 3 m, waits and sinks. Step on and stand still: it should lift you and bring you back down.", Mover);
            Paint(elevator.RootPart, DefaultTextures.Mosaic, 0.6f, 1f, 0.6f);
            elevator.RootPart.Description = "<0.0, 0.0, 3.0>";
            b.AddScript(elevator.RootPart, "mover");

            SceneObjectGroup slider = Thing(b, "Slider", RegionBuilder.Box(), new Vector3(2.5f, 2.5f, 0.2f), 176f, Line - 18f,
                "a platform that slides 6 m east and back. Step on and stand still: it does not carry you sideways, so you may be left behind.", Mover);
            Paint(slider.RootPart, DefaultTextures.Mosaic, 0.6f, 1f, 0.6f);
            slider.RootPart.Description = "<6.0, 0.0, 0.0>";
            b.AddScript(slider.RootPart, "mover");
        }

        // The ramp of the mesh ramp's mesh, stretched long and low: 10 m long, 3 m wide, 0.8 m high at its east end.
        private static void RampOfTheField(RegionBuilder b)
        {
            Thing(b, "Gentle ramp", SeedWorld.RampShape(b), new Vector3(10f, 3f, 0.8f), 178f, 150f,
                "a gentle ramp of about 5 degrees, rising 0.8 m to the east. You should walk up at full speed, stand on top and walk down.", Fixed);
        }

        // The fenced pad: x 187.2 to 200.8, y 124.2 to 135.8 inside a fence 1 m high and 0.4 m thick, with a gate 2 m wide in the west side at y 129 to 131.
        private static void PhysicalPad(RegionBuilder b)
        {
            const float height = 1f, thick = 0.4f;
            SceneObjectGroup fence = Thing(b, "Fence", RegionBuilder.Box(), new Vector3(13.6f, thick, height), 194f, 124f,
                "a low fence round the balls and crates, with one gate 2 m wide on the west side. It keeps a pushed ball on the field.", Fixed);
            Paint(fence.RootPart, DefaultTextures.Plywood, 0.8f, 0.8f, 0.8f);
            foreach ((string name, float sx, float sy, float x, float y) in new[]
            {
                ("North", 13.6f, thick, 194f, 136f),
                ("East", thick, 12.4f, 201f, 130f),
                ("West, south of the gate", thick, 5.2f, 187f, 126.4f),
                ("West, north of the gate", thick, 5.2f, 187f, 133.6f),
            })
                Paint(LinkedBox(b, fence, name, new Vector3(sx, sy, height), x, y), DefaultTextures.Plywood, 0.8f, 0.8f, 0.8f);

            // Light and heavy: the size and the material (plastic 5, metal 1; wood 3 is a part's own).
            Body(b, "Light ball", RegionBuilder.Sphere(), 0.4f, 191f, 132f, 5, 1f, 0.6f, 0.2f, null,
                "a light ball 0.4 m across. It should roll a few metres and stop, spinning as it goes.");
            Body(b, "Ball", RegionBuilder.Sphere(), 1f, 191f, 128f, 3, 0.95f, 0.5f, 0.1f, null,
                "a wooden ball 1 m across. It should roll a few metres and stop, spinning as it goes.");
            Body(b, "Heavy ball", RegionBuilder.Sphere(), 2f, 195f, 133f, 1, 0.6f, 0.6f, 0.65f, DefaultTextures.Steel,
                "a heavy metal ball 2 m across. It should hardly move when you walk into it.");
            Body(b, "Light crate", RegionBuilder.Box(), 0.5f, 195f, 128f, 5, 1f, 0.8f, 0.3f, null,
                "a light crate 0.5 m on a side. It should be pushed along and may tip over.");
            Body(b, "Heavy crate", RegionBuilder.Box(), 2f, 199f, 133f, 1, 0.6f, 0.6f, 0.65f, DefaultTextures.Steel,
                "a heavy metal crate 2 m on a side. It should hardly move when you walk into it.");

            // A stack of four crates 0.8 m on a side, one on the other.
            for (int i = 0; i < 4; i++)
                Body(b, "Crate stack " + (i + 1), RegionBuilder.Box(), 0.8f, 199f, 127f, 3, 0.3f, 0.5f + 0.1f * i, 0.9f - 0.1f * i, null,
                    i == 0 ? "the bottom crate of a stack of four. Push the stack: it should topple and the crates settle to rest."
                           : "crate " + (i + 1) + " of the stack of four. Push the stack: it should topple and the crates settle to rest.",
                    lift: 0.8f * i);
        }

        // A physical body of the pad: a cube or a sphere of the given size, resting on the ground (or on the one below it).
        private static void Body(RegionBuilder b, string name, PrimitiveBaseShape shape, float size, float x, float y, byte material, float red, float green, float blue, UUID? texture, string expect, float lift = 0f)
        {
            SceneObjectGroup body = Thing(b, name, shape, new Vector3(size, size, size), x, y, expect, Physical, lift);
            body.RootPart.Material = material;
            if (texture.HasValue)
                Paint(body.RootPart, texture.Value, red, green, blue);
            else
                RegionBuilder.Colour(body.RootPart, red, green, blue);
            RegionBuilder.Physical(body);
        }
    }
}
