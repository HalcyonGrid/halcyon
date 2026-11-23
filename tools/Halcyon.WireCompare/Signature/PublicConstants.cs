using System;
using LibreMetaverse;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>The allowlist of public constants a signature writes as values: the null id, the viewer's built-in animations (by name) and the default textures.</summary>
    internal static class PublicConstants
    {
        /// <summary>The name a public id is written as ("null", "anim:WALK", "tex:plywood"), or null when the id is not public.</summary>
        public static string NameOf(UUID id)
        {
            throw new NotImplementedException();
        }

        /// <summary>Every built-in animation: name to id. The same table as the region's <c>bin/data/avataranimations.xml</c> (a test holds the two together).</summary>
        public static System.Collections.Generic.IReadOnlyDictionary<string, UUID> Animations => throw new NotImplementedException();

        /// <summary>The id of a built-in animation, or the null id when the name is not one.</summary>
        public static UUID AnimationIdByName(string name)
        {
            throw new NotImplementedException();
        }
    }
}
