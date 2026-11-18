using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// A mesh asset made here, for the mesh platform of the world (checklist: rez and edit mesh): a ramp, a wedge that is one unit on a side before the prim's size scales it, 0 at the west edge and 1 at the
    /// east. The asset is in the format the viewers upload and Aperture serves: a binary LLSD header (a map of blocks: the four levels of detail, the convex hull and the physics mesh, each an offset and a
    /// size) followed by the blocks, each the zlib-compressed binary LLSD of its content. A face is the positions, normals and texture coordinates of its vertices as 16-bit integers over a domain, and its
    /// triangles as indices; the simulator's mesher (<c>Halcyon.Physics.Meshing.Meshmerizer</c>) reads the same layout back, and a test does so. The ramp is flat shaded (every triangle has its own vertices) and
    /// has one face, so a prim of it has one texture face.
    /// </summary>
    public static class RampMesh
    {
        // The wedge in a unit cube centred on the origin: a rectangle on the bottom, and a top edge on the east side.
        private static readonly Vector3[] Corners =
        {
            new Vector3(-0.5f, -0.5f, -0.5f), // 0 bottom, south-west
            new Vector3(0.5f, -0.5f, -0.5f),  // 1 bottom, south-east
            new Vector3(0.5f, 0.5f, -0.5f),   // 2 bottom, north-east
            new Vector3(-0.5f, 0.5f, -0.5f),  // 3 bottom, north-west
            new Vector3(0.5f, -0.5f, 0.5f),   // 4 top, south-east
            new Vector3(0.5f, 0.5f, 0.5f),    // 5 top, north-east
        };

        // Counter-clockwise seen from outside, so that the normals point out: the bottom, the east end, the slope, the south side, the north side.
        private static readonly int[][] Triangles =
        {
            new[] { 0, 3, 2 }, new[] { 0, 2, 1 },
            new[] { 1, 2, 5 }, new[] { 1, 5, 4 },
            new[] { 0, 4, 5 }, new[] { 0, 5, 3 },
            new[] { 0, 1, 4 },
            new[] { 3, 5, 2 },
        };

        private static readonly Vector3 Min = new Vector3(-0.5f, -0.5f, -0.5f), Max = new Vector3(0.5f, 0.5f, 0.5f);

        /// <summary>The number of triangles of the ramp.</summary>
        public static int TriangleCount { get { return Triangles.Length; } }

        /// <summary>The asset's bytes.</summary>
        public static byte[] Build()
        {
            byte[] visible = Block(Face(withNormalsAndTexture: true));
            byte[] physics = Block(Face(withNormalsAndTexture: false));
            byte[] hull = Compress(OSDParser.SerializeLLSDBinary(ConvexHull(), false));

            // Four levels of detail of one shape: the same block four times is four blocks of the same bytes, kept apart so that each is a block of its own.
            List<byte[]> blocks = new List<byte[]> { visible, visible, visible, visible, hull, physics };
            string[] names = { "lowest_lod", "low_lod", "medium_lod", "high_lod", "physics_convex", "physics_mesh" };

            OSDMap header = new OSDMap { ["version"] = OSD.FromInteger(1) };
            int offset = 0;
            for (int i = 0; i < blocks.Count; i++)
            {
                header[names[i]] = new OSDMap { ["offset"] = OSD.FromInteger(offset), ["size"] = OSD.FromInteger(blocks[i].Length) };
                offset += blocks[i].Length;
            }

            using (MemoryStream asset = new MemoryStream())
            {
                // The viewers' format has no "<? llsd/binary ?>" line before the header map.
                byte[] map = OSDParser.SerializeLLSDBinary(header, false);
                asset.Write(map, 0, map.Length);
                foreach (byte[] block in blocks)
                    asset.Write(block, 0, block.Length);
                return asset.ToArray();
            }
        }

        private static byte[] Block(OSDArray faces)
        {
            return Compress(OSDParser.SerializeLLSDBinary(faces, false));
        }

        private static byte[] Compress(byte[] data)
        {
            using (MemoryStream output = new MemoryStream())
            {
                // zlib (RFC 1950): a two-byte header, deflate, an Adler-32 checksum. The reader skips the two header bytes and inflates.
                using (ZLibStream zlib = new ZLibStream(output, CompressionLevel.Optimal, true))
                    zlib.Write(data, 0, data.Length);
                return output.ToArray();
            }
        }

        /// <summary>The ramp's one face: three vertices for each triangle, with the triangle's own normal.</summary>
        private static OSDArray Face(bool withNormalsAndTexture)
        {
            List<byte> positions = new List<byte>();
            List<byte> normals = new List<byte>();
            List<byte> texture = new List<byte>();
            List<byte> indices = new List<byte>();

            ushort next = 0;
            foreach (int[] triangle in Triangles)
            {
                Vector3 a = Corners[triangle[0]], b = Corners[triangle[1]], c = Corners[triangle[2]];
                Vector3 normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
                foreach (int corner in triangle)
                {
                    Vector3 p = Corners[corner];
                    Quantize(positions, (p.X - Min.X) / (Max.X - Min.X));
                    Quantize(positions, (p.Y - Min.Y) / (Max.Y - Min.Y));
                    Quantize(positions, (p.Z - Min.Z) / (Max.Z - Min.Z));
                    Quantize(normals, normal.X * 0.5f + 0.5f);
                    Quantize(normals, normal.Y * 0.5f + 0.5f);
                    Quantize(normals, normal.Z * 0.5f + 0.5f);

                    // Planar texture coordinates on the axis the triangle faces most.
                    float ax = Math.Abs(normal.X), ay = Math.Abs(normal.Y), az = Math.Abs(normal.Z);
                    float u = ax >= ay && ax >= az ? p.Y + 0.5f : p.X + 0.5f;
                    float v = az >= ax && az >= ay ? p.Y + 0.5f : p.Z + 0.5f;
                    Quantize(texture, u);
                    Quantize(texture, v);
                    indices.AddRange(BitConverter.GetBytes(next++));
                }
            }

            OSDMap face = new OSDMap
            {
                ["PositionDomain"] = new OSDMap { ["Min"] = OSD.FromVector3(Min), ["Max"] = OSD.FromVector3(Max) },
                ["Position"] = OSD.FromBinary(positions.ToArray()),
                ["TriangleList"] = OSD.FromBinary(indices.ToArray()),
            };
            if (withNormalsAndTexture)
            {
                face["Normal"] = OSD.FromBinary(normals.ToArray());
                face["TexCoord0Domain"] = new OSDMap { ["Min"] = OSD.FromVector2(new Vector2(0f, 0f)), ["Max"] = OSD.FromVector2(new Vector2(1f, 1f)) };
                face["TexCoord0"] = OSD.FromBinary(texture.ToArray());
            }
            return new OSDArray { face };
        }

        /// <summary>The ramp's convex hull: its six corners as one hull.</summary>
        private static OSDMap ConvexHull()
        {
            List<byte> positions = new List<byte>();
            foreach (Vector3 p in Corners)
            {
                Quantize(positions, (p.X - Min.X) / (Max.X - Min.X));
                Quantize(positions, (p.Y - Min.Y) / (Max.Y - Min.Y));
                Quantize(positions, (p.Z - Min.Z) / (Max.Z - Min.Z));
            }

            return new OSDMap
            {
                ["HullList"] = OSD.FromBinary(new[] { (byte)Corners.Length }),
                ["Positions"] = OSD.FromBinary(positions.ToArray()),
                ["BoundingVerts"] = OSD.FromBinary(positions.ToArray()),
                ["Min"] = OSD.FromVector3(Min),
                ["Max"] = OSD.FromVector3(Max),
            };
        }

        // A number from 0 to 1 as an unsigned 16-bit integer, little endian.
        private static void Quantize(List<byte> bytes, float zeroToOne)
        {
            ushort value = (ushort)Math.Round(Math.Clamp(zeroToOne, 0f, 1f) * 65535f);
            bytes.Add((byte)(value & 0xFF));
            bytes.Add((byte)(value >> 8));
        }
    }
}
