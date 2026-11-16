using System;

namespace Halcyon.Phlox.Compiler
{
    /// <summary>
    /// The <c>hal*</c> and <c>HAL_*</c> names (ADR phlox/0010). Every Halcyon-specific function <c>iwName</c> may also be
    /// written <c>halName</c>, and every constant <c>IW_NAME</c> as <c>HAL_NAME</c>. They are aliases in the compiler only:
    /// the symbol table and the bytecode generator resolve the new name to the same function entry (the same TableIndex)
    /// or the same constant value as the original, so the bytecode is identical whichever spelling a script uses, and the
    /// engine and the shim know only the <c>iw</c> names. The <c>iw</c> names keep working, with no warning.
    /// </summary>
    internal static class HalAliases
    {
        /// <summary>The <c>hal</c> alias of a system function name, or null if the function has none.</summary>
        public static string ForFunction(string name)
        {
            // iw followed by an upper-case letter: iwGiveMoney yes, a hypothetical "iwx" no
            if (name != null && name.Length > 2 && name.StartsWith("iw", StringComparison.Ordinal) && char.IsUpper(name[2]))
            {
                return "hal" + name.Substring(2);
            }

            return null;
        }

        /// <summary>The <c>HAL_</c> alias of a system constant name, or null if the constant has none.</summary>
        public static string ForConstant(string name)
        {
            if (name != null && name.Length > 3 && name.StartsWith("IW_", StringComparison.Ordinal))
            {
                return "HAL_" + name.Substring(3);
            }

            return null;
        }
    }
}
