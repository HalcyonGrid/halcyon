using LibreMetaverse;

namespace Halcyon.Framework.Materials
{
    /// <summary>
    /// One entry of a shape's PBR material list (handoff brief 17 stage a, ADR 0042 point 1): the material asset a face names. The list a shape holds has at most one entry per
    /// face and never a null asset; it is written as the viewer's extra parameter <c>0x80</c> (<see cref="PrimitiveBaseShape.RenderMaterialParamType"/>).
    /// </summary>
    public readonly struct GltfFaceMaterial
    {
        public GltfFaceMaterial(byte face, UUID asset)
        {
            Face = face;
            Asset = asset;
        }

        /// <summary>The face index, below <see cref="GltfOverride.MaxFaces"/>.</summary>
        public byte Face { get; }

        /// <summary>The material asset's id: never the null id.</summary>
        public UUID Asset { get; }
    }
}
