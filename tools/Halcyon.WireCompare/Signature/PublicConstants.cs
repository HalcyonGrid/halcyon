using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>
    /// The allowlist of public constants a signature writes as values: the null id, the viewer's built-in animations (by name) and the default textures. Everything else
    /// that is an id becomes an alias. An id is only ever looked up here, never printed: the output is the constant's name from this table.
    /// </summary>
    internal static partial class PublicConstants
    {
        // The default textures every viewer and the region know: the region's Constants.DefaultTexture and Util.BLANK_TEXTURE_UUID, and the script constants TEXTURE_PLYWOOD,
        // TEXTURE_BLANK, TEXTURE_TRANSPARENT and TEXTURE_MEDIA (src/Halcyon.Phlox/Compiler/DefaultConstants.cs).
        private static readonly KeyValuePair<string, string>[] TextureRows =
        {
            new("tex:plywood", "89556747-24cb-43ed-920b-47caed15465f"),
            new("tex:blank", "5748decc-f629-461c-9a36-a35a221fe21f"),
            new("tex:transparent", "8dcd4a48-2d37-4909-9f78-f7a9eb4ef903"),
            new("tex:media", "8b5fec65-8d8d-9dc5-cda8-8fdf2716e361"),
        };

        // Built in the static constructor: the order in which field initializers of a partial class's files run is not defined, and these read the two tables.
        private static readonly Dictionary<string, UUID> AnimationsByName;
        private static readonly Dictionary<UUID, string> NamesById;

        static PublicConstants()
        {
            AnimationsByName = BuildAnimations();
            NamesById = BuildNames();
        }

        /// <summary>Every built-in animation: name to id. The same table as the region's <c>bin/data/avataranimations.xml</c> (a test holds the two together).</summary>
        public static IReadOnlyDictionary<string, UUID> Animations => AnimationsByName;

        /// <summary>The name a public id is written as ("null", "anim:WALK", "tex:plywood"), or null when the id is not public.</summary>
        public static string NameOf(UUID id)
        {
            return NamesById.TryGetValue(id, out string name) ? name : null;
        }

        /// <summary>The id of a built-in animation, or the null id when the name is not one.</summary>
        public static UUID AnimationIdByName(string name)
        {
            return name != null && AnimationsByName.TryGetValue(name, out UUID id) ? id : UUID.Zero;
        }

        private static Dictionary<string, UUID> BuildAnimations()
        {
            Dictionary<string, UUID> map = new Dictionary<string, UUID>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> row in AnimationRows)
                map[row.Key] = new UUID(row.Value);
            return map;
        }

        private static Dictionary<UUID, string> BuildNames()
        {
            Dictionary<UUID, string> map = new Dictionary<UUID, string> { [UUID.Zero] = "null" };
            foreach (KeyValuePair<string, string> row in AnimationRows)
                map[new UUID(row.Value)] = "anim:" + row.Key;
            foreach (KeyValuePair<string, string> row in TextureRows)
                map[new UUID(row.Value)] = row.Key;
            return map;
        }
    }
}
