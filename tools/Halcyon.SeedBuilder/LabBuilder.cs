using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// A thing the manifest cites: the feature it realises, the object (its root part's UUID), and the facts about it. Where the object stands, how big it is and which other lab regions it reaches are worked out from
    /// the object itself when the manifest is written (<see cref="LabManifest"/>), so the manifest cannot disagree with the archive.
    /// </summary>
    public sealed class LabRecord
    {
        /// <summary>The feature's name, <c>edge-kit/straight-crossing</c>, <c>plants/grove</c>.</summary>
        public string Feature { get; init; }

        /// <summary>The object (the group: its root part's identifier is the group's).</summary>
        public SceneObjectGroup Group { get; init; }

        /// <summary>True when the object is placed to reach another region: the manifest then says which.</summary>
        public bool Crossing { get; init; }

        /// <summary>More facts, in the order they are written: name and value.</summary>
        public IReadOnlyList<KeyValuePair<string, object>> Facts { get; init; }
    }

    /// <summary>A generated asset of a lab region, named in the manifest.</summary>
    public sealed record LabAsset(string Name, UUID Id, string Kind, int Width, int Height, int Bytes);

    /// <summary>A lab region being built: the shorthand builder, the ground it stands on, and the manifest's records.</summary>
    public sealed class LabBuilder
    {
        private readonly List<LabRecord> m_records = new List<LabRecord>();

        public LabBuilder(LabRegion region, ContentFiles content)
        {
            Region = region;
            Builder = new RegionBuilder(region.Name, content);
            Heights = LabTerrain.Heights(region);
        }

        public LabRegion Region { get; }

        public RegionBuilder Builder { get; }

        /// <summary>The region's land, <c>[x, y]</c>.</summary>
        public float[,] Heights { get; }

        public IReadOnlyList<LabRecord> Records { get { return m_records; } }

        private readonly List<LabAsset> m_assets = new List<LabAsset>();

        /// <summary>The generated assets the manifest names (textures, materials).</summary>
        public IReadOnlyList<LabAsset> NotedAssets { get { return m_assets; } }

        /// <summary>Names a generated asset in the manifest.</summary>
        public void NoteAsset(string name, UUID id, string kind, int width, int height, int bytes)
        {
            m_assets.Add(new LabAsset(name, id, kind, width, height, bytes));
        }

        /// <summary>The ground at a region-local position.</summary>
        public double Ground(double x, double y)
        {
            return LabTerrain.GroundAt(Heights, x, y);
        }

        /// <summary>Cites an object as the realisation of a feature.</summary>
        public LabRecord Cite(string feature, SceneObjectGroup group, bool crossing = false, params (string Name, object Value)[] facts)
        {
            LabRecord record = new LabRecord
            {
                Feature = feature,
                Group = group,
                Crossing = crossing,
                Facts = facts.Select(f => new KeyValuePair<string, object>(f.Name, f.Value)).ToArray(),
            };
            m_records.Add(record);
            return record;
        }

        /// <summary>An object of one prim at a place, cited.</summary>
        public SceneObjectGroup Put(string feature, string name, PrimitiveBaseShape shape, Vector3 size, Vector3 position, bool crossing = false, params (string Name, object Value)[] facts)
        {
            SceneObjectGroup group = Builder.Add(name, shape, size, position);
            Cite(feature, group, crossing, facts);
            return group;
        }

        /// <summary>A box at (x, y) whose centre is <paramref name="height"/> above the ground at that place plus <paramref name="lift"/>, with a colour; cited.</summary>
        public SceneObjectGroup BoxOnGround(string feature, string name, float x, float y, Vector3 size, float lift, float red, float green, float blue, bool crossing = false, params (string Name, object Value)[] facts)
        {
            float z = (float)Ground(x, y) + size.Z / 2f + lift;
            SceneObjectGroup box = Put(feature, name, RegionBuilder.Box(), size, new Vector3(x, y, z), crossing, facts);
            RegionBuilder.Colour(box.RootPart, red, green, blue);
            return box;
        }

        /// <summary>An object the manifest does not cite (a part of a linkset, scenery).</summary>
        public SceneObjectGroup Plain(string name, PrimitiveBaseShape shape, Vector3 size, Vector3 position)
        {
            return Builder.Add(name, shape, size, position);
        }

        /// <summary>The global position, in metres from the south-west corner of cell (1000, 1000), of a region-local point of this region.</summary>
        public Vector3 ToGlobal(Vector3 local)
        {
            return LabGeometry.ToGlobal(Region, local);
        }
    }

    /// <summary>Where objects reach, computed from the objects: used by the manifest and by the tests, so that both mean the same thing.</summary>
    public static class LabGeometry
    {
        /// <summary>The position in global metres (one cell is 256 m): x east, y north, from the south-west corner of cell (1000, 1000).</summary>
        public static Vector3 ToGlobal(LabRegion region, Vector3 local)
        {
            return new Vector3((region.CellX - 1000) * 256f + local.X, (region.CellY - 1000) * 256f + local.Y, local.Z);
        }

        /// <summary>The centre and the size of each part of the object, in the owner's region-local metres, as stored (no rotation: a root and its children stay as they were placed).</summary>
        public static IEnumerable<(Vector3 Centre, Vector3 Size)> Boxes(SceneObjectGroup group)
        {
            foreach (SceneObjectPart part in group.GetParts())
            {
                Vector3 centre = part.IsRootPart() ? part.GroupPosition : part.GroupPosition + part.OffsetPosition;
                yield return (centre, part.Scale);
            }
        }

        /// <summary>The lab regions (not the owner) that a box of the object reaches by its extent, in the order of the table; none for an object inside its owner.</summary>
        public static IReadOnlyList<LabRegion> Reaches(LabRegion owner, SceneObjectGroup group)
        {
            List<LabRegion> reached = new List<LabRegion>();
            foreach ((Vector3 centre, Vector3 size) in Boxes(group))
            {
                int minX = (int)Math.Floor((centre.X - size.X / 2.0) / 256.0), maxX = (int)Math.Floor((centre.X + size.X / 2.0 - 1e-6) / 256.0);
                int minY = (int)Math.Floor((centre.Y - size.Y / 2.0) / 256.0), maxY = (int)Math.Floor((centre.Y + size.Y / 2.0 - 1e-6) / 256.0);
                for (int cx = minX; cx <= maxX; cx++)
                    for (int cy = minY; cy <= maxY; cy++)
                    {
                        if (cx == 0 && cy == 0)
                            continue;
                        LabRegion other = LabWorld.At(owner.CellX + cx, owner.CellY + cy);
                        if (other != null && !reached.Contains(other))
                            reached.Add(other);
                    }
            }
            return reached.OrderBy(r => r.Number).ToArray();
        }

        /// <summary>The sides of the owner's region, east, west, north or south, that a box of the object crosses where no lab region is (nothing is drawn there).</summary>
        public static IReadOnlyList<LabSide> BeyondEdge(LabRegion owner, SceneObjectGroup group)
        {
            HashSet<LabSide> sides = new HashSet<LabSide>();
            foreach ((Vector3 centre, Vector3 size) in Boxes(group))
            {
                if (centre.X + size.X / 2.0 > 256.0 && LabWorld.At(owner.CellX + 1, owner.CellY) == null) sides.Add(LabSide.East);
                if (centre.X - size.X / 2.0 < 0.0 && LabWorld.At(owner.CellX - 1, owner.CellY) == null) sides.Add(LabSide.West);
                if (centre.Y + size.Y / 2.0 > 256.0 && LabWorld.At(owner.CellX, owner.CellY + 1) == null) sides.Add(LabSide.North);
                if (centre.Y - size.Y / 2.0 < 0.0 && LabWorld.At(owner.CellX, owner.CellY - 1) == null) sides.Add(LabSide.South);
            }
            return sides.OrderBy(s => (int)s).ToArray();
        }
    }
}
