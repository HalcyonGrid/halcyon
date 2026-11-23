using System;
using System.IO;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>Writes a signature as JSON lines: the header, then one line per packet or marker. Every string is checked against the pattern of its slot first.</summary>
    internal static class SignatureWriter
    {
        public static void Write(SignatureFile file, TextWriter output)
        {
            throw new NotImplementedException();
        }

        public static string ToText(SignatureFile file)
        {
            throw new NotImplementedException();
        }

        /// <summary>True when the text is an alias or public-constant name of the closed set.</summary>
        public static bool IsAlias(string text)
        {
            throw new NotImplementedException();
        }
    }

    /// <summary>Reads a signature back (for <c>show</c> and, in stage B, the comparer).</summary>
    internal static class SignatureReader
    {
        public static SignatureFile Read(TextReader input)
        {
            throw new NotImplementedException();
        }
    }
}
