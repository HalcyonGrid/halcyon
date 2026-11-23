using System;
using System.Reflection;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>What may be written for a field of a LibreMetaverse message block, decided by its type and its name alone.</summary>
    internal static class FieldPolicy
    {
        public static FieldKind KindOf(FieldInfo field)
        {
            throw new NotImplementedException();
        }

        /// <summary>True when the field's value is never written, whatever its type (the denylist).</summary>
        public static bool IsDenied(string fieldName)
        {
            throw new NotImplementedException();
        }
    }
}
