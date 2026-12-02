using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The default textures of the grid the world uses: they come with every grid (<c>bin/assets/TexturesAssetSet</c> is stored in the asset server when the grid first starts), so the archives carry none.
    /// A test holds every identifier here to the asset set's file, name and all.
    /// </summary>
    public static class DefaultTextures
    {
        public static readonly UUID Plywood = new UUID("89556747-24cb-43ed-920b-47caed15465f");
        public static readonly UUID Bricks = new UUID("00000000-0000-2222-3333-100000001002");
        public static readonly UUID Cobbles = new UUID("00000000-0000-2222-3333-100000001008");
        public static readonly UUID Cedar = new UUID("00000000-0000-2222-3333-100000001005");
        public static readonly UUID Mahogany = new UUID("00000000-0000-2222-3333-100000001017");
        public static readonly UUID GraniteBlock = new UUID("00000000-0000-2222-3333-100000001012");
        public static readonly UUID GlassTile = new UUID("00000000-0000-2222-3333-100000001011");
        public static readonly UUID Mosaic = new UUID("00000000-0000-2222-3333-100000001019");
        public static readonly UUID Grass = new UUID("00000000-0000-2222-3333-100000001013");
        public static readonly UUID Steel = new UUID("00000000-0000-2222-3333-100000001036");
        public static readonly UUID Transparent = new UUID("8dcd4a48-2d37-4909-9f78-f7a9eb4ef903");

        /// <summary>Each identifier with the name the asset set gives it.</summary>
        public static IReadOnlyDictionary<UUID, string> Names { get; } = new Dictionary<UUID, string>
        {
            [Plywood] = "plywood",
            [Bricks] = "brick1_256",
            [Cobbles] = "cobbles",
            [Cedar] = "cedar",
            [Mahogany] = "mahogany",
            [GraniteBlock] = "graniteblock",
            [GlassTile] = "glasstile2",
            [Mosaic] = "mosaic02",
            [Grass] = "grass",
            [Steel] = "steel",
            [Transparent] = "Default Transparent Texture",
        };
    }
}
