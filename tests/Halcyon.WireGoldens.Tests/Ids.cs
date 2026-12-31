using LibreMetaverse;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>Ids and textures the goldens are made of: the same every run.</summary>
    internal static class Ids
    {
        public static UUID Id(int n)
        {
            return UUID.Parse("00000000-0000-4000-8000-" + n.ToString("x12"));
        }

        public static System.Guid Guid(int n)
        {
            return System.Guid.Parse("00000000-0000-4000-8000-" + n.ToString("x12"));
        }

        /// <summary>A texture entry with several faces: a default, and faces that differ in colour, texture, repeats, offsets, rotation, glow, bump, shiny, fullbright, media flag, mapping and material.</summary>
        public static Primitive.TextureEntry ManyFaces()
        {
            Primitive.TextureEntry entry = new Primitive.TextureEntry(Id(0x100));
            entry.DefaultTexture.RGBA = new Color4(1f, 1f, 1f, 1f);

            Primitive.TextureEntryFace face = entry.CreateFace(0);
            face.TextureID = Id(0x101);
            face.RGBA = new Color4(0.25f, 0.5f, 0.75f, 1f);
            face.RepeatU = 2f;
            face.RepeatV = 3f;
            face.OffsetU = 0.5f;
            face.OffsetV = -0.5f;
            face.Rotation = 1.5f;
            face.Glow = 0.25f;

            face = entry.CreateFace(1);
            face.TextureID = Id(0x102);
            face.RGBA = new Color4(1f, 0f, 0f, 0.5f);
            face.Bump = Bumpiness.Bark;
            face.Shiny = Shininess.High;
            face.Fullbright = true;

            face = entry.CreateFace(3);
            face.TextureID = Id(0x103);
            face.TexMapType = MappingType.Planar;
            face.MediaFlags = true;
            face.Bump = Bumpiness.Bricks;
            face.Shiny = Shininess.Low;
            face.MaterialID = Id(0x110);

            face = entry.CreateFace(7);
            face.TextureID = Id(0x104);
            face.RGBA = new Color4(0f, 1f, 0f, 1f);
            face.OffsetU = 1f;
            face.RenderMaterialID = Id(0x111);

            face = entry.CreateFace(44);
            face.TextureID = Id(0x105);
            face.Glow = 1f;

            return entry;
        }
    }
}
