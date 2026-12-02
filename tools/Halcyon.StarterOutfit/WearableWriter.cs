using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Halcyon.StarterOutfit
{
    /// <summary>Writes a wearable asset in the viewer's own text format, <c>LLWearable version 22</c>.</summary>
    public static class WearableWriter
    {
        /// <summary>The owner of the library: the creator and owner a library item's asset names (as the older starter wearables do).</summary>
        public static readonly string LibraryOwner = Halcyon.Framework.Communications.Cache.LibraryRootFolder.OwnerId.ToString();

        /// <summary>The viewer's own invisible texture: what a skin names for body paint it does not have (it is in the shipped texture asset set).</summary>
        public const string InvisibleTexture = "3a367d1c-bef1-6d43-7595-e88c1e3aadb3";

        /// <summary>The default iris texture (in the shipped texture asset set).</summary>
        public const string DefaultIris = "6522e74d-1660-4e7f-b601-6f48c1659a77";

        /// <summary>The default hair texture (in the shipped texture asset set).</summary>
        public const string DefaultHair = "7ca39b4c-bd19-4699-aff7-f93fd03d3e7b";

        /// <summary>
        /// The text of a wearable: the version line, the name, an empty description, the permissions (the library owner is creator and owner; everything may be done with it, as the
        /// inventory item's own permissions then limit it), no sale, the wearable type, the parameters in id order and the textures in slot order. Line feeds only.
        /// </summary>
        public static byte[] Write(string name, int type, IReadOnlyDictionary<int, double> parameters, IReadOnlyDictionary<int, string> textures)
        {
            StringBuilder s = new StringBuilder();
            s.Append("LLWearable version 22\n");
            s.Append(name).Append("\n\n");
            s.Append("\tpermissions 0\n\t{\n");
            s.Append("\t\tbase_mask\t7fffffff\n");
            s.Append("\t\towner_mask\t7fffffff\n");
            s.Append("\t\tgroup_mask\t00000000\n");
            s.Append("\t\teveryone_mask\t00000000\n");
            s.Append("\t\tnext_owner_mask\t0008e000\n");
            s.Append("\t\tcreator_id\t").Append(LibraryOwner).Append('\n');
            s.Append("\t\towner_id\t").Append(LibraryOwner).Append('\n');
            s.Append("\t\tlast_owner_id\t00000000-0000-0000-0000-000000000000\n");
            s.Append("\t\tgroup_id\t00000000-0000-0000-0000-000000000000\n");
            s.Append("\t}\n");
            s.Append("\tsale_info\t0\n\t{\n\t\tsale_type\tnot\n\t\tsale_price\t10\n\t}\n");
            s.Append("type ").Append(type.ToString(CultureInfo.InvariantCulture)).Append('\n');

            s.Append("parameters ").Append(parameters.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (KeyValuePair<int, double> p in parameters.OrderBy(p => p.Key))
                s.Append(p.Key.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(Number(p.Value)).Append('\n');

            s.Append("textures ").Append(textures.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (KeyValuePair<int, string> t in textures.OrderBy(t => t.Key))
                s.Append(t.Key.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(t.Value).Append('\n');

            return new UTF8Encoding(false).GetBytes(s.ToString());
        }

        /// <summary>A parameter value as the viewer reads it: invariant, at most four decimals, no exponent.</summary>
        public static string Number(double value)
        {
            string text = value.ToString("0.####", CultureInfo.InvariantCulture);
            return text == "-0" ? "0" : text;
        }
    }
}
